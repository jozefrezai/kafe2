using System.Data.Common;
using Kafe2.Infrastructure.Persistence;

namespace Kafe2.Web;

internal static class Ui13MarketerCommissionRecords
{
    internal static void Map(RouteGroupBuilder marketer,string cookie)
    {
        marketer.MapGet("/commission-records",(OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,HttpContext http,CancellationToken ct)=>
            ListAsync(http,http.Request.Cookies[cookie],clock,(token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Marketer,stop),
                new MarketerCommissionRecordsReader(db,clock).ReadBranchesAsync,ct));
        marketer.MapGet("/commission-records/{branchId:guid}",(Guid branchId,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,HttpContext http,CancellationToken ct)=>
            DetailAsync(http,branchId,http.Request.Cookies[cookie],clock,(token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Marketer,stop),
                new MarketerCommissionRecordsReader(db,clock).ReadAsync,ct));
    }
    private static IResult? Guard(HttpContext http,string? token)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        return string.IsNullOrEmpty(token)?Results.Unauthorized():null;
    }
    private static bool Current(OrganizationSessionPrincipal? original,OrganizationSessionPrincipal? current,TimeProvider clock)=>
        original is not null&&current is not null&&original.UserId!=Guid.Empty&&current.UserId==original.UserId&&
        current.ExpiresUtc==original.ExpiresUtc&&current.ExpiresUtc>clock.GetUtcNow();
    internal static async Task<IResult> ListAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,string?,CancellationToken,Task<MarketerCommissionBranches?>> read,CancellationToken ct)
    {
        if(Guard(http,token) is { } blocked)return blocked;
        string? search=null;var q=http.Request.Query;
        if(q.Count!=0)
        {
            if(q.Count!=1||!q.TryGetValue("q",out var values)||values.Count!=1||
                values[0] is not {Length:>0 and <=80} raw||string.IsNullOrWhiteSpace(raw)||raw.Any(char.IsControl))return Results.BadRequest();
            search=raw.Trim();
        }
        try
        {
            var actor=await authenticate(token,ct);
            if(!Current(actor,actor,clock))return Results.Unauthorized();
            var value=await read(actor!.UserId,search,ct);
            if(!Current(actor,await authenticate(token,ct),clock))return Results.Unauthorized();
            return value is null?Results.StatusCode(403):Results.Ok(value);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
    internal static async Task<IResult> DetailAsync(HttpContext http,Guid branch,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid,CancellationToken,Task<MarketerCommissionRecord?>> read,CancellationToken ct)
    {
        if(Guard(http,token) is { } blocked)return blocked;
        if(branch==Guid.Empty||http.Request.Query.Count!=0)return Results.BadRequest();
        try
        {
            var actor=await authenticate(token,ct);
            if(!Current(actor,actor,clock))return Results.Unauthorized();
            var value=await read(actor!.UserId,branch,ct);
            if(!Current(actor,await authenticate(token,ct),clock))return Results.Unauthorized();
            return value is null?Results.NotFound():value.BranchId!=branch?PortalAvailability.Unavailable():Results.Ok(value);
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
    }
}
