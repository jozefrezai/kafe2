using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Run with the authenticated actor identifier from the application, never a client-supplied identity.</summary>
public sealed class BranchAccessReader(KafeDbContext db)
{
    public Task<bool> CanOwnerReadAsync(Guid actorId, Guid branchId, CancellationToken ct = default) =>
        (from branch in db.Branches
         join business in db.Businesses on branch.BusinessId equals business.Id
         where branch.Id == branchId && business.OwnerId == actorId
         select branch.Id).AnyAsync(ct);

    public IQueryable<Guid> ScopedBranchIds(Guid actorId, params string[] permissionKeys) =>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId == actorId && permissionKeys.Contains(grant.PermissionKey)
             && ((assignment.BranchId == null && assignment.CityId == null)
                 || assignment.BranchId == branch.Id
                 || assignment.CityId == branch.CityId)
         select branch.Id).Distinct();

    // Normal manager queue must not accept case or padding aliases from a SQL collation.
    public IQueryable<Guid> ExactOfferReviewBranchIds(Guid actorId)
    {
        const string permission = "Offers.Review";
        return (from branch in db.Branches.AsNoTracking()
                from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
                where actorId != Guid.Empty && assignment.UserId == actorId
                    && EF.Functions.Collate(grant.PermissionKey, "Latin1_General_100_BIN2") == permission
                    && EF.Functions.DataLength(grant.PermissionKey) == permission.Length * 2
                    && ((assignment.BranchId == null && assignment.CityId == null)
                        || assignment.BranchId == branch.Id
                        || assignment.CityId == branch.CityId)
                select branch.Id).Distinct();
    }

    public Task<bool> HasScopedPermissionAsync(Guid actorId, Guid branchId, string permissionKey, CancellationToken ct = default) =>
        (from branch in db.Branches
         from assignment in db.Set<ScopedRoleAssignment>()
         join grant in db.Set<RolePermission>() on assignment.RoleId equals grant.RoleId
         where branch.Id == branchId && assignment.UserId == actorId && grant.PermissionKey == permissionKey
             && ((assignment.BranchId == null && assignment.CityId == null)
                 || assignment.BranchId == branch.Id
                 || assignment.CityId == branch.CityId)
         select assignment.Id).AnyAsync(ct);
}
