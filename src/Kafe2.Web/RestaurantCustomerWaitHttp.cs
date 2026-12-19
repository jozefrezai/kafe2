using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kafe2.Web.Api;

/// <summary>Local preview only. A waitlist entry is not a reservation or payment.</summary>
public static class RestaurantCustomerWaitHttp
{
    public const string Path = "/customer-plan/wait";
    public const string WithdrawPath = Path + "/withdraw";
    public const string CookieName = "__Host-kafe2-customer-wait";
    private const int BodyLimit = 1024;
    private static readonly JsonSerializerOptions Wire = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 3
    };

    private sealed record Entry(
        [property:JsonPropertyName("requestKey"),JsonRequired] Guid RequestKey,
        [property:JsonPropertyName("fromLocal"),JsonRequired] string FromLocal,
        [property:JsonPropertyName("toLocal"),JsonRequired] string ToLocal,
        [property:JsonPropertyName("partySize"),JsonRequired] short PartySize);

    private sealed record Withdrawal([property:JsonPropertyName("entryId"),JsonRequired] Guid EntryId);

    public static void MapLocalCustomerWait(this IEndpointRouteBuilder endpoints, Guid branch)
    {
        if (branch == Guid.Empty) throw new ArgumentException("Expected a server-selected restaurant branch.");
        foreach (var route in new[]{Path,WithdrawPath})
        endpoints.MapMethods(route, route == Path ? ["GET","POST"] : ["POST"], async (HttpContext http, KafeDbContext core,
            KafeRestaurantWebDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (!RestaurantPlanDraftHttp.IsPrivateRequest(http) || http.Request.Query.Count != 0)
                return Results.NotFound();
            var write = HttpMethods.IsPost(http.Request.Method);
            if (write && (http.Request.Headers.Origin.Count != 1 ||
                !string.Equals(http.Request.Headers.Origin[0], "https://" + http.Request.Host.Value, StringComparison.Ordinal)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            var options = await new RestaurantWaitEntryEligibility(db, clock).ReadAsync(branch, ct);
            if (options is null || !TimeZoneInfo.TryFindSystemTimeZoneById(options.TimeZoneId, out var zone))
                return Results.NotFound();
            var actor = await CustomerSessions.AuthenticateStoredAsync(core, clock, http.Request.Cookies[CookieName], ct);
            if (!write)
                return Results.Json(new
                {
                    signedIn = actor is not null,
                    options.TimeZoneId, options.MaximumParty, options.AdvanceDays, options.MaximumWindowMinutes,
                    waiting = actor is null ? null : await new RestaurantCustomerWaitStatusReader(db,clock).ReadAsync(actor.CustomerId,branch,ct),
                    invitation = actor is null ? null : await new RestaurantCustomerInvitationReader(db,clock).ReadAsync(actor.CustomerId,branch,ct)
                });
            if (actor is null) return Results.Unauthorized();
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (http.Request.ContentLength > BodyLimit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var buffer = new byte[BodyLimit + 1];
            var count = await http.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, ct);
            if (count > BodyLimit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            if (http.Request.Path == WithdrawPath)
            {
                Withdrawal? command;
                try { command = JsonSerializer.Deserialize<Withdrawal>(buffer.AsSpan(0,count), Wire); }
                catch (JsonException) { return Error(400, "invalid"); }
                if (command is null || command.EntryId == Guid.Empty) return Error(400, "invalid");
                return await new RestaurantWaitRegistrationWriter(db,clock)
                    .WithdrawWaitingAsync(actor.CustomerId,branch,command.EntryId,ct)
                    ? Results.NoContent() : Error(409, "not_waiting");
            }
            Entry? entry;
            try { entry = JsonSerializer.Deserialize<Entry>(buffer.AsSpan(0,count), Wire); }
            catch (JsonException) { return Error(400, "invalid"); }
            if (entry is null || !TryUtc(entry.FromLocal, zone, out var from) || !TryUtc(entry.ToLocal, zone, out var to))
                return Error(400, "invalid");

            return (await new RestaurantWaitRegistrationWriter(db, clock)
                .JoinAsync(actor.CustomerId, branch, new(entry.RequestKey, from, to, entry.PartySize), ct)) switch
            {
                WaitRegistrationStatus.Joined => Results.Json(new { status = "joined" }, statusCode: 201),
                WaitRegistrationStatus.Replayed => Results.Json(new { status = "replayed" }),
                WaitRegistrationStatus.ChangedRequest => Error(409, "changed_request"),
                WaitRegistrationStatus.AlreadyWaiting => Error(409, "already_waiting"),
                WaitRegistrationStatus.Full => Error(409, "full"),
                WaitRegistrationStatus.NotAvailable => Error(409, "not_available"),
                WaitRegistrationStatus.Invalid => Error(400, "invalid"),
                _ => throw new InvalidOperationException("Unknown wait registration outcome.")
            };
        });
    }

    private static IResult Error(int status, string code) => Results.Json(new { code }, statusCode: status);

    private static bool TryUtc(string? raw, TimeZoneInfo zone, out DateTimeOffset utc)
    {
        utc = default;
        if (!DateTime.TryParseExact(raw, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var local) || local.Year is < 2000 or > 9998 ||
            zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return false;
        utc = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        return true;
    }
}
