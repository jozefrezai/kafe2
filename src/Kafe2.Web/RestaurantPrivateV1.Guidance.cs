using System.Globalization;
using System.Text.Json;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;

namespace Kafe2.Web.Api;

public static partial class RestaurantPrivateV1
{
    // Private loopback only. No fallback to a paid or network provider.
    private static void MapPurchaseGuidance(RouteGroupBuilder routes)
    {
        routes.MapPost("/discovery/purchase-guidance",async (HttpContext http,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
        {
            var fields=await ReadFields(http.Request,ct,maxBytes:1536);
            if(http.Request.Query.Count!=0 || fields?.Count!=5 ||
               !fields.TryGetValue("phrase",out var p) || p.ValueKind!=JsonValueKind.String ||
               p.GetString() is not {Length:>0 and <=120} phrase ||
               !fields.TryGetValue("cityId",out var c) || c.ValueKind!=JsonValueKind.String ||
               !c.TryGetGuid(out var city) || city==Guid.Empty ||
               !fields.TryGetValue("localDate",out var d) || d.ValueKind!=JsonValueKind.String ||
               !DateOnly.TryParseExact(d.GetString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ||
               !fields.TryGetValue("startsUtc",out var s) || s.ValueKind!=JsonValueKind.String ||
               !s.TryGetDateTimeOffset(out var start) || start.Offset!=TimeSpan.Zero ||
               !fields.TryGetValue("preferredCreditRial",out var a) || a.ValueKind!=JsonValueKind.Number ||
               !a.TryGetInt64(out var credit) || credit is <1 or >1_000_000_000)
                return Error(400,"invalid_request");
            // Requested credit and budget are inputs to a suggestion, not a financial quote or authority.
            var result=await new RestaurantPurchaseGuide(db,clock).FindAsync(phrase,city,date,start,credit,ct);
            return Results.Ok(new {state=result.State switch {
                    PurchaseGuidanceState.Options=>"options",PurchaseGuidanceState.NothingVerified=>"nothing_verified",_=>"clarify"
                },result.NextStep,result.Offers});
        });
    }
}
