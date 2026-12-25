using System.Data.Common;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13OwnerSettlements
{
    internal static void Map(RouteGroupBuilder area,string cookie)
    {
        area.MapGet("/branches/{branchId:guid}/settlements",(Guid branchId,OrganizationSessions sessions,KafeDbContext db,
            TimeProvider clock,HttpContext http,CancellationToken ct)=>
                HandleAsync(http,branchId,http.Request.Cookies[cookie],clock,
                    (token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Owner,stop),
                    new OwnerSettlementReader(db,clock).ReadAsync,ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,Guid branch,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid,CancellationToken,Task<OwnerSettlementPage?>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        if(branch==Guid.Empty||http.Request.Query.Count!=0)return Results.BadRequest();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.UserId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var page=await read(actor.UserId,branch,ct);
            var current=await authenticate(token,ct);
            if(current is null||current.UserId!=actor.UserId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())
                return Results.Unauthorized();
            return page is null?Results.NotFound():page.BranchId!=branch?PortalAvailability.Unavailable():Results.Ok(page);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
