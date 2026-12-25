using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record CustomerFavoritePublic(Guid BranchId,string Name,VenueType Kind);
public sealed class CustomerFavoritesReader(KafeDbContext db)
{
    internal static IQueryable<CustomerFavoritePublic> Query(KafeDbContext db,Guid customer,int take) =>
        (from favorite in db.Set<FavoriteBranch>().AsNoTracking()
         join branch in db.Branches.AsNoTracking() on favorite.BranchId equals branch.Id
         join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
         where favorite.CustomerId==customer && !branch.IsSuspended && branch.BusinessReview==ReviewState.Accepted &&
             branch.OwnerAcceptance==ReviewState.Accepted && branch.MapReview==ReviewState.Accepted &&
             branch.Latitude.HasValue && branch.Longitude.HasValue
         orderby favorite.AddedUtc descending, favorite.BranchId
         select new CustomerFavoritePublic(branch.Id,branch.Name,business.Type)).Take(take);

    public async Task<IReadOnlyList<CustomerFavoritePublic>?> ReadAsync(Guid customer,int take,CancellationToken ct)
    {
        if(customer==Guid.Empty||take is <1 or >26)return null;
        return await Query(db,customer,take).ToListAsync(ct);
    }
}
