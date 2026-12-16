using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Called only inside MapPreview. The organization token is never interchangeable with a customer Bearer.
    private static void MapStaffVisitPreview(WebApplication app)
    {
        var limits = PartitionedRateLimiter.Create<Guid, Guid>(actor =>
            RateLimitPartition.GetFixedWindowLimiter(actor, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12, Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
            }));
        app.Lifetime.ApplicationStopped.Register(limits.Dispose);
        app.MapPost("/api/v1/staff/check-ins", async (HttpContext http, KafeDbContext db, TimeProvider clock,
            VisitCredentialHasher hasher, OrganizationSessions sessions, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!Equals(http.Connection.RemoteIpAddress, IPAddress.Loopback) ||
                !string.Equals(http.Request.Host.Host, "127.0.0.1", StringComparison.Ordinal))
                return Error(403, "forbidden");

            var headers = http.Request.Headers.Authorization;
            if (headers.Count != 1 || !AuthenticationHeaderValue.TryParse(headers[0], out var header) ||
                !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
                await sessions.AuthenticateAsync(header.Parameter, ct) is not { } staff)
            {
                http.Response.Headers.WWWAuthenticate = "Bearer";
                return Error(401, "unauthenticated");
            }
            using var permit = limits.AttemptAcquire(staff.UserId);
            if (!permit.IsAcquired)
                return Error(429, "check_in_rate_limited");

            var key = http.Request.Headers["Idempotency-Key"];
            if (key.Count != 1 || key[0] is not { Length: >=16 and <=128 } submission ||
                submission.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
                return Error(400, "invalid_request");

            var fields = await ReadFields(http.Request, ct);
            if (fields?.Count != 3 ||
                !fields.TryGetValue("reservationId", out var reservation) || reservation.ValueKind != JsonValueKind.String ||
                !Guid.TryParseExact(reservation.GetString(), "D", out var bookingId) || bookingId == Guid.Empty ||
                !fields.TryGetValue("kind", out var k) || k.ValueKind != JsonValueKind.String ||
                !fields.TryGetValue("value", out var val) || val.ValueKind != JsonValueKind.String)
                return Error(400, "invalid_request");
            var kind = k.GetString() switch { "pin" => EntryCredentialKind.ShortCode, "qr" => EntryCredentialKind.Qr, _ => (EntryCredentialKind?)null };
            var value = val.GetString()!;
            if (kind is null) return Error(400, "invalid_request");
            string digest;
            try { digest = hasher.Digest(bookingId, kind.Value, value); }
            catch (ArgumentException) { return Error(400, "invalid_request"); }
            var branch = await db.Bookings.AsNoTracking().Where(b => b.Id == bookingId)
                .Select(b => (Guid?)b.BranchId).SingleOrDefaultAsync(ct);
            if (branch is null) return Error(404, "not_found");

            var result = await new VisitEntryWriter(db, clock, hasher)
                .RecordAsync(staff.UserId, branch.Value, bookingId, kind.Value, value, new VisitDeadlines(), ct);
            if (result is EntryOutcome.Missing or EntryOutcome.Forbidden) return Error(404, "not_found");
            if (result is not (EntryOutcome.Recorded or EntryOutcome.AlreadyRecorded))
                return Error(409, "check_in_unavailable");

            // The writer deduplicates on the booking. Only possession of the original consumed
            // credential is allowed to see the idempotent result on a follow-up scan.
            var arrived = await (from visit in db.Set<Visit>().AsNoTracking()
                join used in db.Set<EntryCredential>().AsNoTracking() on visit.EntryCredentialId equals used.Id
                where visit.BookingId == bookingId
                select new { visit.ArrivedUtc, used.SecretDigest, used.Kind }).SingleOrDefaultAsync(ct);
            if (arrived is null || arrived.Kind != kind.Value || arrived.SecretDigest.Length != 64 ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(arrived.SecretDigest), Convert.FromHexString(digest)))
                return Error(409, "check_in_unavailable");

            return Results.Ok(new { reservationId = bookingId, checkedInAt = arrived.ArrivedUtc, state = "arrived" });
        });
    }
}
