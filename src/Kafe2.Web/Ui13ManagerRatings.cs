using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Private ratings are visible only to a manager with the existing exact branch review permission.</summary>
internal static class Ui13ManagerRatings
{
    private const string Permission=Ui13ManagerPrivateBranchReviewScope.Ratings;
    private const int PageSize=100;
    internal sealed record BranchItem(Guid Id,string Name);
    internal sealed record RatingItem(int Stars,string? Comment);
    internal static IQueryable<BranchItem> BranchQuery(KafeDbContext db,Guid actor)
    {
        var allowed=Ui13ManagerPrivateBranchReviewScope.Scope(db,actor,Permission);
        return db.Branches.AsNoTracking().Where(b=>allowed.Contains(b.Id))
            .OrderBy(b=>b.Name).ThenBy(b=>b.Id).Take(PageSize+1).Select(b=>new BranchItem(b.Id,b.Name));
    }
    internal static IQueryable<RatingItem> RatingsQuery(KafeDbContext db,Guid actor,Guid branch,int? stars)
    {
        if(stars is <1 or >5)throw new ArgumentOutOfRangeException(nameof(stars));
        var allowed=Ui13ManagerPrivateBranchReviewScope.Scope(db,actor,Permission);
        // Keep the authoritative existing visit→booking relationship and order/cap. Unlike the
        // old two-statement writer preview, the actual private-comment SELECT itself has exact scope.
        return (from rating in db.Set<VisitRating>().AsNoTracking()
                join visit in db.Set<Visit>().AsNoTracking() on rating.VisitId equals visit.Id
                join booking in db.Bookings.AsNoTracking() on visit.BookingId equals booking.Id
                where booking.BranchId==branch&&allowed.Contains(booking.BranchId)&&(!stars.HasValue||rating.Stars==stars.Value)
                orderby visit.ArrivedUtc descending,rating.Id
                select new RatingItem(rating.Stars,rating.ManagerOnlyComment)).Take(PageSize);
    }

    internal static void Map(RouteGroupBuilder manager,string cookie)
    {
        var ratings=manager.MapGroup("/ratings");
        ratings.MapGet("/branches",(HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleBranchesAsync(http,http.Request.Cookies[cookie],clock,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,ids,inner)=>Ui13ManagerPrivateBranchReviewScope.CanReadAsync(db,actor,Permission,ids,inner),
                    (actor,inner)=>BranchQuery(db,actor).ToArrayAsync(inner),complete,stop),ct));
        ratings.MapGet("/branches/{branchId:guid}",(Guid branchId,HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
            Ui13ManagerQueueReadSnapshot.RunAsync(http,http.Request.Cookies[cookie],db,clock,
                (complete,stop)=>HandleRatingsAsync(http,http.Request.Cookies[cookie],branchId,clock,
                    (token,inner)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,inner),
                    (actor,ids,inner)=>Ui13ManagerPrivateBranchReviewScope.CanReadAsync(db,actor,Permission,ids,inner),
                    (actor,branch,stars,inner)=>RatingsQuery(db,actor,branch,stars).ToArrayAsync(inner),complete,stop),ct));
    }

    internal static async Task<IResult> HandleBranchesAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid[],CancellationToken,Task<bool>> canRead,
        Func<Guid,CancellationToken,Task<BranchItem[]>> read,Action<DateTimeOffset> complete,CancellationToken ct)
    {
        var actor=await authenticate(token,ct);
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        if(http.Request.Query.Count!=0)return Results.BadRequest();
        var rows=await read(actor!.UserId,ct);
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        if(rows.Length>PageSize+1||rows.Any(r=>r.Id==Guid.Empty)||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length)
            return PortalAvailability.Unavailable();
        if(rows.Length==0)return Results.StatusCode(403);
        // Truncation includes the 101st branch; protect sentinel as well as exposed branch IDs.
        var denied=await Ui13ManagerPrivateBranchReviewScope.FenceAsync(token,actor,rows.Select(r=>r.Id).ToArray(),clock,
            authenticate,canRead,()=>Results.StatusCode(403),complete,ct);
        return denied??Results.Ok(new{branches=rows.Take(PageSize).Select(r=>new{r.Id,r.Name}).ToArray(),truncated=rows.Length>PageSize});
    }

    internal static async Task<IResult> HandleRatingsAsync(HttpContext http,string? token,Guid branchId,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid[],CancellationToken,Task<bool>> canRead,
        Func<Guid,Guid,int?,CancellationToken,Task<RatingItem[]>> read,Action<DateTimeOffset> complete,CancellationToken ct)
    {
        var actor=await authenticate(token,ct);
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        if(branchId==Guid.Empty)return Results.NotFound();
        // Preserve the existing not-found response for inaccessible branches, including invalid filters.
        if(!await canRead(actor!.UserId,[branchId],ct))return Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock)?Results.NotFound():Results.Unauthorized();
        if(!Ui13ManagerPrivateBranchReviewScope.Fresh(actor,clock))return Results.Unauthorized();
        var filters=http.Request.Query;
        int? stars=null;
        if(filters.Keys.Any(k=>!string.Equals(k,"stars",StringComparison.OrdinalIgnoreCase)))return Results.BadRequest();
        if(filters.TryGetValue("stars",out var selected))
        {
            if(selected.Count!=1||selected[0] is not {Length:1} text||text[0] is <'1' or >'5')return Results.BadRequest();
            stars=text[0]-'0';
        }
        var rows=await read(actor.UserId,branchId,stars,ct);
        if(rows.Length>PageSize||rows.Any(r=>r.Stars is <1 or >5||stars.HasValue&&r.Stars!=stars))return PortalAvailability.Unavailable();
        var denied=await Ui13ManagerPrivateBranchReviewScope.FenceAsync(token,actor,[branchId],clock,authenticate,canRead,()=>Results.NotFound(),complete,ct);
        return denied??Results.Ok(new{ratings=rows.Select(r=>new{r.Stars,comment=r.Comment}).ToArray()});
    }
}
