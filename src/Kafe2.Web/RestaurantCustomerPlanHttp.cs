using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Kafe2.Web.Api;

/// <summary>Orientation view for a host-selected approved restaurant hall; never a reservation or live table count.</summary>
public static class RestaurantCustomerPlanHttp
{
    public const string LayoutPath="/customer-plan/layout";

    public static void MapLocalCustomerPlan(this IEndpointRouteBuilder endpoints, Guid branch, Guid hall)
    {
        if(branch==Guid.Empty||hall==Guid.Empty)throw new ArgumentException("Expected a server-selected restaurant hall.");
        endpoints.MapGet(LayoutPath,async (HttpContext http,KafeRestaurantWebDbContext db,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            if(!RestaurantPlanDraftHttp.IsPrivateRequest(http)||http.Request.Query.Count!=0)return Results.NotFound();
            var view=await new RestaurantCustomerPlanReader(db).ReadAsync(branch,hall,ct);
            return view is null ? Results.NotFound() : Results.Json(view);
        });
    }
}
