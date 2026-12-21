using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>Resolves immutable version numbers inside the owner's exact hall. The publication writer still rechecks scope and expected live version in its transaction.</summary>
public sealed class RestaurantPlanRevisionPublication(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    private sealed record Version(Guid Id,int Revision);

    public async Task<RestaurantPlanChange> ChangeAsync(Guid owner, Guid branch, Guid hall, int targetRevision,
        int? expectedPublishedRevision, bool restore, CancellationToken ct = default)
    {
        if (targetRevision <= 0 || expectedPublishedRevision is <= 0) return RestaurantPlanChange.InvalidPlan;
        var matches = await db.Database.SqlQuery<Version>($"""
            SELECT p.Id,p.Revision FROM v3.RestaurantPlanVersions p
            JOIN dbo.Branches b ON b.Id=p.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE z.Type=2 AND z.OwnerId={owner} AND p.BranchId={branch} AND p.HallId={hall}
              AND (p.Revision={targetRevision} OR p.Revision={expectedPublishedRevision})
            """).ToListAsync(ct);
        var target = matches.SingleOrDefault(p=>p.Revision==targetRevision);
        if (target is null) return RestaurantPlanChange.PlanUnavailable;
        var expected = matches.SingleOrDefault(p=>p.Revision==expectedPublishedRevision);
        if (expectedPublishedRevision.HasValue && expected is null) return RestaurantPlanChange.VersionConflict;
        return await new RestaurantLayoutPublicationWriter(db,clock).ChangeAsync(owner,branch,hall,target.Id,expected?.Id,restore,ct);
    }
}
