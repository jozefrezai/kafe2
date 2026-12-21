using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kafe2.Web.Api;

/// <summary>Explicit customer referral. Only mounted in the isolated local proof host.</summary>
public static class RestaurantOfferSupportHttp
{
    public const string Path = RestaurantOfferCardHttp.Path + "/support";
    public const string Subject = "راهنمای پیشنهاد رستوران";
    private const int BodyLimit = 4096;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false
    };
    private sealed record Referral([property:JsonRequired] Guid RequestKey, [property:JsonRequired] string Message);

    public static void MapLocalRestaurantOfferSupport(this IEndpointRouteBuilder endpoints, Guid branch)
    {
        if (branch == Guid.Empty) throw new ArgumentException("Expected a server-selected restaurant.");
        endpoints.MapMethods(Path, ["GET", "POST"], async (HttpContext http, KafeDbContext core,
            KafeRestaurantWebDbContext db, TimeProvider clock, IDataProtectionProvider protection, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (!RestaurantPlanDraftHttp.IsPrivateRequest(http) || http.Request.Query.Count != 0)
                return Results.NotFound();
            var write = HttpMethods.IsPost(http.Request.Method);
            if (write && (http.Request.Headers.Origin.Count != 1 ||
                !string.Equals(http.Request.Headers.Origin[0], "https://" + http.Request.Host.Value, StringComparison.Ordinal)))
                return Results.StatusCode(403);
            var actor = await CustomerSessions.AuthenticateStoredAsync(core, clock,
                http.Request.Cookies[RestaurantCustomerWaitHttp.CookieName], ct);
            if (actor is null) return Results.Unauthorized();
            if (await new RestaurantWaitEntryEligibility(db, clock).ReadAsync(branch, ct) is null)
                return Results.NotFound();
            var support = new CentralEncryptedSupport(core, db, protection, clock);
            if (!write)
                return await support.ListAsync(actor.CustomerId, 1, null, ct) is null
                    ? Results.NotFound() : Results.NoContent();

            if (!http.Request.HasJsonContentType()) return Results.StatusCode(415);
            if (http.Request.ContentLength > BodyLimit) return Results.StatusCode(413);
            var body = new byte[BodyLimit+1];
            var count = await http.Request.Body.ReadAtLeastAsync(body, body.Length, false, ct);
            if (count > BodyLimit) return Results.StatusCode(413);
            Referral? input;
            try { input = JsonSerializer.Deserialize<Referral>(body.AsSpan(0,count), Wire); }
            catch (JsonException) { return Results.BadRequest(); }
            if (input is null || input.RequestKey == Guid.Empty || string.IsNullOrWhiteSpace(input.Message) ||
                input.Message.Length > 500 || input.Message.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                return Results.BadRequest();
            return (await support.OpenAsync(actor.CustomerId, input.RequestKey, Subject, input.Message.Trim(), null, ct)).Status switch
            {
                CentralTicketStatus.Recorded => Results.Json(new { status = "recorded" }, statusCode: 201),
                CentralTicketStatus.Replay => Results.Json(new { status = "recorded" }),
                CentralTicketStatus.Conflict => Results.Conflict(),
                _ => Results.NotFound()
            };
        });
    }
}
