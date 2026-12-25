using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Scoped status of branch location review. Never returns raw locations or changes a review.</summary>
internal static class Ui13ManagerMapReadiness
{
    private const string Permission=Ui13ManagerPrivateBranchReviewScope.Map;
    private const int PageSize=100;
    internal sealed record Row(Guid BranchId,string BranchName,ReviewState MapReview,bool HasValidCoordinates);
    internal static IQueryable<Row> Query(KafeDbContext db,Guid actor,string? search)
    {
        var allowed=Ui13ManagerPrivateBranchReviewScope.Scope(db,actor,Permission);
        var scoped=db.Branches.AsNoTracking().Where(b=>allowed.Contains(b.Id));
        if(search is not null)scoped=scoped.Where(b=>b.Name.Contains(search));
        return scoped.OrderBy(b=>b.Name).ThenBy(b=>b.Id).Take(PageSize+1).Select(b=>new Row(b.Id,b.Name,b.MapReview,
            b.Latitude.HasValue&&b.Longitude.HasValue&&b.Latitude.Value>=-90&&b.Latitude.Value<=90&&b.Longitude.Value>=-180&&b.Longitude.Value<=180));
    }
    internal static void Map(RouteGroupBuilder manager,string cookie)
    {
        var routes=manager.MapGroup("/map-readiness");
        routes.MapGet("/access",(HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleAsync(http,http.Request.Cookies[cookie],clock,true,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,ids,inner)=>Ui13ManagerPrivateBranchReviewScope.CanReadAsync(db,actor,Permission,ids,inner),
                    (actor,q,inner)=>Query(db,actor,q).ToArrayAsync(inner),complete,stop),ct));
        routes.MapGet("",(HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleAsync(http,http.Request.Cookies[cookie],clock,false,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,ids,inner)=>Ui13ManagerPrivateBranchReviewScope.CanReadAsync(db,actor,Permission,ids,inner),
                    (actor,q,inner)=>Query(db,actor,q).ToArrayAsync(inner),complete,stop),ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,bool accessOnly,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid[],CancellationToken,Task<bool>> canRead,
        Func<Guid,string?,CancellationToken,Task<Row[]>> read,Action<DateTimeOffset> complete,CancellationToken ct)
    {
        var actor=await authenticate(token,ct);
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        if(accessOnly&&http.Request.Query.Count!=0)return Results.BadRequest();
        if(!await canRead(actor!.UserId,[],ct))return Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock)?Results.StatusCode(403):Results.Unauthorized();
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        Row[] rows=[];
        if(!accessOnly)
        {
            var filters=http.Request.Query;
            if(filters.Keys.Any(k=>!string.Equals(k,"q",StringComparison.OrdinalIgnoreCase)))return Results.BadRequest();
            string? search=null;
            if(filters.TryGetValue("q",out var value))
            {
                if(value.Count!=1||value[0] is not {Length:>0 and <=80} raw||raw.Any(char.IsControl)||string.IsNullOrWhiteSpace(raw))return Results.BadRequest();
                search=raw.Trim();
            }
            rows=await read(actor.UserId,search,ct);
            if(rows.Length>PageSize+1||rows.Any(r=>r.BranchId==Guid.Empty)||rows.Select(r=>r.BranchId).Distinct().Count()!=rows.Length)return PortalAvailability.Unavailable();
        }
        var denied=await Ui13ManagerPrivateBranchReviewScope.FenceAsync(token,actor,rows.Select(r=>r.BranchId).ToArray(),clock,authenticate,canRead,()=>Results.StatusCode(403),complete,ct);
        if(denied is not null)return denied;
        if(accessOnly)return Results.NoContent();
        return Results.Ok(new{branches=rows.Take(PageSize).Select(r=>new
        {
            branchName=r.BranchName,
            mapStatus=r.MapReview switch{ReviewState.Pending=>"pending",ReviewState.Accepted=>"accepted",ReviewState.Rejected=>"rejected",ReviewState.NeedsChanges=>"needsChanges",_=>"unknown"},
            hasValidCoordinates=r.HasValidCoordinates
        }).ToArray(),truncated=rows.Length>PageSize});
    }
}
