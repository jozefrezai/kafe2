using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record PublicBranch(Guid Id, Guid CityId, string Name, string Address, decimal Latitude, decimal Longitude, VenueType Kind);

/// <summary>Public endpoint projection: no owner IDs, verification fields, contacts or other private metadata.</summary>
public sealed class PublicBranchReader(KafeDbContext db)
{
    public Task<PublicBranch?> FindAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        (from branch in db.Branches.AsNoTracking()
         join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
         where branch.Id == branchId && !branch.IsSuspended && branch.BusinessReview == ReviewState.Accepted
             && branch.OwnerAcceptance == ReviewState.Accepted && branch.MapReview == ReviewState.Accepted
             && branch.Latitude.HasValue && branch.Longitude.HasValue
         select new PublicBranch(branch.Id, branch.CityId, branch.Name, branch.Address,
             branch.Latitude!.Value, branch.Longitude!.Value, business.Type)).SingleOrDefaultAsync(cancellationToken);
}
