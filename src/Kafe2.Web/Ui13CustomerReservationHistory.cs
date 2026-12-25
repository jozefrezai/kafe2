using System.Data.Common;
using System.Globalization;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;

namespace Kafe2.Web;

/// <summary>Ordinary customer portal read only. No sandbox token fallback or financial/booking mutations.</summary>
internal static class Ui13CustomerReservationHistory
{
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<CustomerSessionPrincipal?>> authenticate,
        Func<Guid,int,string?,CancellationToken,Task<CentralReservationHistoryPage?>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        try
        {
            var principal=await authenticate(token,ct);
            if(principal is null||principal.CustomerId==Guid.Empty||principal.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var query=http.Request.Query;
            if(query.Any(x=>x.Value.Count!=1||x.Key is not ("limit" or "cursor")))return Results.BadRequest();
            var limit=CentralReservationHistoryReader.MaximumPageSize;
            if(query.ContainsKey("limit")&&(!int.TryParse(query["limit"][0],NumberStyles.None,CultureInfo.InvariantCulture,out limit)||
                limit is <1 or >CentralReservationHistoryReader.MaximumPageSize))return Results.BadRequest();
            string? cursor=null;
            if(query.ContainsKey("cursor"))
            {
                cursor=query["cursor"][0];
                if(!Guid.TryParseExact(cursor,"N",out var marker)||marker==Guid.Empty)return Results.BadRequest();
            }
            // The actor is only from the validated customer session. A supplied actor/owner/payer query is rejected above.
            var page=await read(principal.CustomerId,limit,cursor,ct);
            // Reauthenticate the same cookie token after the bounded read. Revocation or a changed
            // principal/session expiry during a potentially slow read must never expose its rows.
            var current=await authenticate(token,ct);
            if(current is null||current.CustomerId!=principal.CustomerId||current.ExpiresUtc!=principal.ExpiresUtc||
                current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            return page is null?Results.BadRequest():Results.Ok(page);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
