using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Preview only. Authenticated branch staff recording remains a separate contract.
    private static void MapVisitCredentials(RouteGroupBuilder routes, Func<HttpContext, Guid> customer)
    {
        routes.MapGet("/reservations/{reservationId}/check-in-code", async (string reservationId,
            HttpContext http, KafeDbContext db, TimeProvider clock, VisitCredentialHasher hasher,
            PreviewVisitCodeDeriver derivation, CancellationToken ct) =>
        {
            var values = http.Request.Query["kind"];
            if (!Guid.TryParseExact(reservationId, "D", out var id) || id == Guid.Empty ||
                http.Request.Query.Count != 1 || values.Count != 1 ||
                values[0] is not ("pin" or "qr")) return Error(400, "invalid_request");
            var wanted = values[0] == "pin" ? EntryCredentialKind.ShortCode : EntryCredentialKind.Qr;
            var actor = customer(http);
            var exists = await db.Bookings.AsNoTracking().AnyAsync(b => b.Id == id && b.CustomerId == actor, ct);
            if (!exists) return Error(404, "not_found");
            var now = clock.GetUtcNow();
            var active = await (from booking in db.Bookings.AsNoTracking()
                                join code in db.Set<EntryCredential>().AsNoTracking() on booking.Id equals code.BookingId
                                where booking.Id == id && booking.CustomerId == actor &&
                                    booking.State == BookingState.Confirmed && code.Kind == wanted &&
                                    code.InvalidatedUtc == null && code.ExpiresUtc > now
                                select new { code.Id, code.SecretDigest, code.ExpiresUtc }).SingleOrDefaultAsync(ct);
            if (active is null || !PreviewVisitCodeDeriver.IsDerivedRow(active.Id)) return Error(409, "visit_credentials_unavailable");

            var value = derivation.Derive(id, wanted, active.Id);
            var digest = hasher.Digest(id, wanted, value);
            if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.ASCII.GetBytes(digest), System.Text.Encoding.ASCII.GetBytes(active.SecretDigest)))
                return Error(409, "visit_credentials_unavailable");

            return Results.Ok(new { bookingId = id, kind = values[0], value, expiresAt = active.ExpiresUtc });
        });


        routes.MapPost("/reservations/{reservationId}/visit-credentials", async (string reservationId,
            HttpContext http, KafeDbContext db, TimeProvider clock, VisitCredentialHasher hasher, PreviewVisitCodeDeriver derivation, CancellationToken ct) =>
        {
            if (!Guid.TryParseExact(reservationId, "D", out var id) || id == Guid.Empty ||
                (await ReadFields(http.Request, ct))?.Count != 0)
                return Error(400, "invalid_request");

            // The caller cannot supply a deadline, booker's ID, proof of payment, or forced rotation.
            var outcome = await new VisitCredentialIssueWriter(db, clock, hasher, derivation)
                .IssueAsync(customer(http), id, new VisitDeadlines(), replace: false, ct);
            return outcome.Outcome switch
            {
                VisitCredentialIssueOutcome.Issued => Results.Json(new { pin = outcome.Pin, qr = outcome.Qr }, statusCode: 201),
                VisitCredentialIssueOutcome.Missing or VisitCredentialIssueOutcome.Forbidden => Error(404, "not_found"),
                VisitCredentialIssueOutcome.TooLate => Error(409, "visit_credentials_unavailable"),
                VisitCredentialIssueOutcome.AlreadyIssued => Error(409, "visit_credentials_already_issued"),
                _ => Error(400, "invalid_request")
            };
        });
    }
}
