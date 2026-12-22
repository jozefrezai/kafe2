using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum FloorWrite { Invalid, Forbidden, Stale, Unchanged, Appended, Replayed, ChangedRequest }
public readonly record struct FloorWriteResult(FloorWrite Status, GlobalOfferFloor? Value = null);

public sealed class GlobalOfferFloorStore(KafeDbContext db, TimeProvider clock)
{
    private sealed record Row(int Revision, int MinimumBasisPoints);

    public async Task<GlobalOfferFloor> ReadAsync(CancellationToken ct = default)
    {
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT Revision, MinimumBasisPoints FROM dbo.GlobalOfferFloorRevisions
            """).OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct);
        return row is null ? GlobalOfferFloor.Initial : new(row.Revision, row.MinimumBasisPoints);
    }

    // Caller must supply the authenticated principal and portal, never values from the request body.
    public async Task<FloorWriteResult> AppendAsync(OrganizationSessionPrincipal actor, OrganizationPortalRole portal,
        Guid requestId, int expectedRevision, decimal percent, CancellationToken ct = default)
    {
        if (portal != OrganizationPortalRole.Manager || actor.UserId == Guid.Empty)
            return new(FloorWrite.Forbidden);
        if (requestId == Guid.Empty || expectedRevision < 0) return new(FloorWrite.Invalid);
        if (db.Database.CurrentTransaction != null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh floor writer context.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @rc int;
            EXEC @rc = sys.sp_getapplock @Resource='Kafe2:GlobalOfferFloor', @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=5000;
            IF @rc < 0 THROW 51003, 'Offer floor lock unavailable.', 1;
            """, ct);
        var access = await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                            join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
                            where a.UserId == actor.UserId && a.CityId == null && a.BranchId == null &&
                                g.PermissionKey == GlobalOfferFloor.Permission
                            select new { Assignment = a, Grant = g }).FirstOrDefaultAsync(ct);
        if (access is null || access.Grant.PermissionKey != GlobalOfferFloor.Permission ||
            actor.ExpiresUtc <= clock.GetUtcNow()) return new(FloorWrite.Forbidden);

        var prior = await db.Database.SqlQuery<Row>($"""
            SELECT Revision, MinimumBasisPoints FROM dbo.GlobalOfferFloorRevisions
            WHERE ChangedById={actor.UserId} AND RequestId={requestId}
            """).SingleOrDefaultAsync(ct);
        if (prior is not null)
            return prior.Revision - 1 == expectedRevision && prior.MinimumBasisPoints / 100m == percent
                ? new(FloorWrite.Replayed, new GlobalOfferFloor(prior.Revision, prior.MinimumBasisPoints))
                : new(FloorWrite.ChangedRequest);

        var current = await ReadAsync(ct);
        var plan = current.Plan(actor.UserId, portal, access.Assignment, access.Grant, expectedRevision, percent);
        if (plan.Result == FloorChange.Forbidden) return new(FloorWrite.Forbidden);
        if (plan.Result == FloorChange.Stale) return new(FloorWrite.Stale, current);
        if (plan.Result == FloorChange.Unchanged) return new(FloorWrite.Unchanged, current);
        if (plan.Result != FloorChange.Append || plan.Next is not { } next) return new(FloorWrite.Invalid);

        var now = clock.GetUtcNow();
        if (actor.ExpiresUtc <= now) return new(FloorWrite.Forbidden);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.GlobalOfferFloorRevisions (Revision,MinimumBasisPoints,ChangedById,RequestId,RecordedUtc)
            VALUES ({next.Revision},{next.MinimumBasisPoints},{actor.UserId},{requestId},{now})
            """, ct);
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor.UserId, CorrelationId = requestId,
            Action = "GlobalOfferFloorChanged", TargetKind = "GlobalOfferFloorRevision",
            TargetId = requestId, RecordedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(FloorWrite.Appended, next);
    }
}
