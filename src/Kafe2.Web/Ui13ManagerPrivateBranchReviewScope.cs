using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Local exact branch scopes for ratings and map readiness. No generic reader or writer changes.</summary>
internal static class Ui13ManagerPrivateBranchReviewScope
{
    internal const string Ratings="Ratings.Review",Map="Branch.MapApprove";
    private const string Exact="Latin1_General_100_BIN2";

    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor,string permission)
    {
        if(permission is not (Ratings or Map))throw new ArgumentException("Exact private branch review permission required.");
        var bytes=permission.Length*2;
        return (from b in db.Branches.AsNoTracking()
                from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
                where a.UserId==actor&&actor!=Guid.Empty&&EF.Functions.Collate(g.PermissionKey,Exact)==permission&&
                    EF.Functions.DataLength(g.PermissionKey)==bytes&&
                    ((a.BranchId==null&&a.CityId==null)||a.BranchId==b.Id||a.CityId==b.CityId)
                select b.Id).Distinct();
    }
    internal static Task<bool> CanReadAsync(KafeDbContext db,Guid actor,string permission,Guid[] touched,CancellationToken ct)=>
        touched.Length==0?Scope(db,actor,permission).AnyAsync(ct):
            MatchAsync(Scope(db,actor,permission).Where(id=>touched.Contains(id)),touched.Length,ct);
    private static async Task<bool> MatchAsync(IQueryable<Guid> scoped,int total,CancellationToken ct)=>await scoped.CountAsync(ct)==total;
    internal static bool Fresh(OrganizationSessionPrincipal? principal,TimeProvider clock)=>
        principal is not null&&principal.UserId!=Guid.Empty&&principal.ExpiresUtc>clock.GetUtcNow();
    internal static async Task<IResult?> FenceAsync(string? token,OrganizationSessionPrincipal initial,Guid[] touched,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid[],CancellationToken,Task<bool>> canRead,Func<IResult> denied,
        Action<DateTimeOffset> complete,CancellationToken ct)
    {
        var current=await authenticate(token,ct);
        if(!Fresh(current,clock)||current!.UserId!=initial.UserId||current.ExpiresUtc!=initial.ExpiresUtc)return Results.Unauthorized();
        if(!await canRead(current.UserId,touched,ct))return Fresh(current,clock)?denied():Results.Unauthorized();
        if(!Fresh(current,clock))return Results.Unauthorized();
        complete(current.ExpiresUtc);
        return null;
    }
}
