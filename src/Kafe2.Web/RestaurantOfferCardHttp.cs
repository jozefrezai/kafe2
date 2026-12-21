using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web.Api;

/// <summary>Local restaurant browser adapter for read-only catalog recommendations; not the public API.</summary>
public static class RestaurantOfferCardHttp
{
    public const string Path = "/customer-plan/offer-guide";
    public const string RecheckPath = Path + "/recheck";
    private const int BodyLimit = 1024;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 2,
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false
    };

    private sealed record GuideInput([property:JsonRequired] string Phrase,
        [property:JsonRequired] string VisitLocal, [property:JsonRequired] long PreferredCreditToman,
        Guid? OfferId);

    public static void MapLocalRestaurantOfferGuide(this IEndpointRouteBuilder endpoints, Guid branch)
    {
        if (branch == Guid.Empty) throw new ArgumentException("Expected a server-selected restaurant.");
        var concurrentQueries = new SemaphoreSlim(4);
        foreach(var route in new[]{Path, RecheckPath})
        endpoints.MapMethods(route, route==Path ? ["GET","POST"] : ["POST"], async (HttpContext http, KafeDbContext core,
            KafeRestaurantWebDbContext db, TimeProvider clock, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (!RestaurantPlanDraftHttp.IsPrivateRequest(http) || http.Request.Query.Count != 0)
                return Results.NotFound();
            var ask = HttpMethods.IsPost(http.Request.Method);
            var recheck = route==RecheckPath;
            if (ask && (http.Request.Headers.Origin.Count != 1 ||
                !string.Equals(http.Request.Headers.Origin[0],"https://"+http.Request.Host.Value,StringComparison.Ordinal)))
                return Results.StatusCode(403);
            GuideInput? input = null;
            if (ask)
            {
                if (!http.Request.HasJsonContentType()) return Results.StatusCode(415);
                if (http.Request.ContentLength > BodyLimit) return Results.StatusCode(413);
                var body = new byte[BodyLimit+1];
                var length = await http.Request.Body.ReadAtLeastAsync(body,body.Length,false,ct);
                if (length > BodyLimit) return Results.StatusCode(413);
                try { input = JsonSerializer.Deserialize<GuideInput>(body.AsSpan(0,length),Wire); }
                catch (JsonException) { return Results.BadRequest(); }
                if (input is null || string.IsNullOrWhiteSpace(input.Phrase) || input.Phrase.Length>120 ||
                    input.PreferredCreditToman is <1 or >100_000_000 ||
                    (recheck ? input.OfferId is null || input.OfferId==Guid.Empty : input.OfferId is not null))
                    return Results.BadRequest();
            }
            if (!concurrentQueries.Wait(0)) return Results.StatusCode(429);
            try
            {
                var policy = await new RestaurantWaitEntryEligibility(db,clock).ReadAsync(branch,ct);
                if (policy is null || !TimeZoneInfo.TryFindSystemTimeZoneById(policy.TimeZoneId,out var zone))
                    return Results.NotFound();
                if (input is null)
                    return Results.Json(new {timeZone=policy.TimeZoneId});
                if (!DateTime.TryParseExact(input.VisitLocal,"yyyy-MM-dd'T'HH:mm",CultureInfo.InvariantCulture,
                        DateTimeStyles.None,out var visit) || visit.Year is <2000 or >9998 || visit.Minute % 15 != 0 ||
                    zone.IsAmbiguousTime(visit) || zone.IsInvalidTime(visit)) return Results.BadRequest();
                var start = new DateTimeOffset(visit,zone.GetUtcOffset(visit)).ToUniversalTime();
                var checkedAt = clock.GetUtcNow().ToUniversalTime();
                if (start<=checkedAt || start>checkedAt.AddDays(90)) return Results.BadRequest();
                var city = await core.Branches.AsNoTracking().Where(b=>b.Id==branch).Select(b=>b.CityId).SingleOrDefaultAsync(ct);
                if (city==Guid.Empty) return Results.NotFound();
                var result = await new RestaurantPurchaseGuide(core,clock).FindAsync(input.Phrase,city,
                    DateOnly.FromDateTime(visit),start,checked(input.PreferredCreditToman*10L),ct);
                if (recheck)
                {
                    if(result.Offers.SingleOrDefault(x=>x.OfferId==input.OfferId) is not { } current)
                        return Results.Conflict(new {code="offer_changed"});
                    // A private review note is not a quoted price lock and does not begin a purchase.
                    var actor = await CustomerSessions.AuthenticateStoredAsync(core,clock,
                        http.Request.Cookies[RestaurantCustomerWaitHttp.CookieName],ct);
                    var reviewReceipt = actor is not null && result.VerifiedPartySize is int guests
                        ? new RestaurantOfferReviewReceipt(protection,clock)
                            .Issue(actor,branch,current,guests,checked(input.PreferredCreditToman*10L))
                        : null;
                    return Results.Json(new {state="options",checkedAtUtc=checkedAt,timeZone=policy.TimeZoneId,
                        offers=new[]{current},reviewReceipt});
                }
                var state = result.State switch
                {
                    PurchaseGuidanceState.Options=>"options",
                    PurchaseGuidanceState.NothingVerified=>"nothing_verified",
                    _=>"clarify"
                };
                return Results.Json(new { state,checkedAtUtc=checkedAt,timeZone=policy.TimeZoneId,result.Offers });
            }
            catch (DbException) { return Results.StatusCode(503); }
            finally { concurrentQueries.Release(); }
        });
    }
}
