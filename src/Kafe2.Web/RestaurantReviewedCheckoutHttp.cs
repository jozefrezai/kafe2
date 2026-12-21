using System.Text.Json;
using System.Text.Json.Serialization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Web.Api;

/// <summary>Isolated pre-payment proof. Never calls a payment provider.</summary>
public static class RestaurantReviewedCheckoutHttp
{
    public const string Path = RestaurantOfferCardHttp.Path + "/confirm";
    private const int BodyLimit = 2048;
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 2,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false
    };
    private sealed record Confirmation([property:JsonRequired] string Receipt);

    public static void MapLocalRestaurantReviewedCheckout(this IEndpointRouteBuilder endpoints, Guid branch)
    {
        if (branch == Guid.Empty) throw new ArgumentException("Expected a server-selected restaurant.");
        endpoints.MapPost(Path, async (HttpContext http, KafeDbContext core, TimeProvider clock,
            IDataProtectionProvider protection, IHostEnvironment host, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            if (!host.IsEnvironment("Phase11PlanProof") || !RestaurantPlanDraftHttp.IsPrivateRequest(http) ||
                http.Request.Query.Count != 0) return Results.NotFound();
            if (http.Request.Headers.Origin.Count != 1 ||
                !string.Equals(http.Request.Headers.Origin[0], "https://" + http.Request.Host.Value,StringComparison.Ordinal))
                return Results.StatusCode(403);
            var actor = await CustomerSessions.AuthenticateStoredAsync(core,clock,
                http.Request.Cookies[RestaurantCustomerWaitHttp.CookieName],ct);
            if (actor is null) return Results.Unauthorized();
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(415);
            if (http.Request.ContentLength > BodyLimit) return Results.StatusCode(413);
            var body = new byte[BodyLimit+1];
            var count = await http.Request.Body.ReadAtLeastAsync(body,body.Length,false,ct);
            if (count > BodyLimit) return Results.StatusCode(413);
            Confirmation? input;
            try { input = JsonSerializer.Deserialize<Confirmation>(body.AsSpan(0,count), Wire); }
            catch (JsonException) { return Results.BadRequest(); }
            if (input is null || string.IsNullOrEmpty(input.Receipt)) return Results.BadRequest();
            var reviewed = new RestaurantOfferReviewReceipt(protection,clock).Read(actor,branch,input.Receipt);
            if (reviewed is null) return Results.Conflict(new { code="review_unavailable" });
            var request = new CheckoutStartRequest(reviewed.RequestKey,branch,reviewed.OfferId,null,
                reviewed.StartsUtc,reviewed.Guests,PurchaseKind.PrepaidCredit,reviewed.CreditRial,null,0);
            var result = await new CheckoutStarter(core,clock)
                .StartReviewedCreditAsync(actor.CustomerId,request,reviewed.ReviewedTotalRial,reviewed.ExpiresUtc,ct);
            return result.Outcome switch
            {
                CheckoutStartOutcome.Started => Results.Json(new { status="held",result.TotalRial },statusCode:201),
                CheckoutStartOutcome.Replayed => Results.Json(new { status="held",result.TotalRial }),
                CheckoutStartOutcome.ReviewedPriceChanged => Results.Conflict(new { code="price_changed" }),
                CheckoutStartOutcome.ReviewExpired => Results.Conflict(new { code="review_unavailable" }),
                CheckoutStartOutcome.FinanceSetupMissing => Results.StatusCode(503),
                _ => Results.Conflict(new { code="offer_unavailable" })
            };
        });
    }
}
