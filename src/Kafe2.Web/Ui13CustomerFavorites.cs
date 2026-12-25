using System.Data.Common;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13CustomerFavorites
{
    internal const int Maximum=25;
    internal sealed record Item(Guid BranchId,string Name,string Kind);
    internal sealed record View(IReadOnlyList<Item> Items,bool HasMore);
    internal static View? Project(IReadOnlyList<CustomerFavoritePublic> rows)
    {
        if(rows.Count>Maximum+1)return null;
        var ids=new HashSet<Guid>();
        var items=new List<Item>();
        foreach(var row in rows)
        {
            if(row is null||row.BranchId==Guid.Empty||!ids.Add(row.BranchId)||string.IsNullOrWhiteSpace(row.Name)||
                row.Name.Length>160||row.Name!=row.Name.Trim()||row.Name.Any(c=>char.IsControl(c)||
                    c is '\u061c' or '\u200e' or '\u200f' or >= '\u2028' and <= '\u202e' or >= '\u2066' and <= '\u2069' or '\ufeff')||
                row.Kind is not(VenueType.Cafe or VenueType.Restaurant))return null;
            if(items.Count<Maximum)items.Add(new(row.BranchId,row.Name,row.Kind==VenueType.Cafe?"cafe":"restaurant"));
        }
        return new(items,rows.Count>Maximum);
    }
    internal static void Map(RouteGroupBuilder routes,string cookie)
    {
        routes.MapGet("/favorites",(CustomerSessions sessions,KafeDbContext db,TimeProvider clock,HttpContext http,CancellationToken ct)=>
            HandleAsync(http,http.Request.Cookies[cookie],clock,sessions.AuthenticateAsync,new CustomerFavoritesReader(db).ReadAsync,ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<CustomerSessionPrincipal?>> authenticate,
        Func<Guid,int,CancellationToken,Task<IReadOnlyList<CustomerFavoritePublic>?>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        if(http.Request.Query.Count!=0)return Results.BadRequest();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.CustomerId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var value=await read(actor.CustomerId,Maximum+1,ct);
            var current=await authenticate(token,ct);
            if(current is null||current.CustomerId!=actor.CustomerId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(value is null||Project(value) is not { } view)return PortalAvailability.Unavailable();
            return Results.Ok(view);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        catch(OverflowException){return PortalAvailability.Unavailable();}
    }
}
