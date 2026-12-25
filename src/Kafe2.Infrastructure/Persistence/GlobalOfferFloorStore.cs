using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum FloorWrite { Invalid, Forbidden, Stale, Unchanged, Appended, Replayed, ChangedRequest, Unauthorized }
public readonly record struct FloorWriteResult(FloorWrite Status, GlobalOfferFloor? Value = null);

public sealed class GlobalOfferFloorStore(KafeDbContext db, TimeProvider clock)
{
    private sealed record Row(int Revision, int MinimumBasisPoints);
    private sealed record FloorGrant(ScopedRoleAssignment Assignment, RolePermission Grant);

    // Reuse the same global, exact-key query for readers and writers. SQL's default
    // collation can match case aliases, and even BIN2 ignores trailing padding.
    private IQueryable<FloorGrant> ExactGlobalGrants(Guid actor) =>
        from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
        join g in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals g.RoleId
        where a.UserId == actor && a.CityId == null && a.BranchId == null
            && EF.Functions.Collate(g.PermissionKey, "Latin1_General_100_BIN2") == GlobalOfferFloor.Permission
            && EF.Functions.DataLength(g.PermissionKey) == GlobalOfferFloor.Permission.Length * 2
        select new FloorGrant(a, g);

    // Capability only: call with authenticated actor from the current manager session.
    public Task<bool> HasExactGlobalGrantAsync(Guid actor, CancellationToken ct = default) =>
        actor == Guid.Empty ? Task.FromResult(false) : ExactGlobalGrants(actor).AnyAsync(ct);

    public async Task<GlobalOfferFloor> ReadAsync(CancellationToken ct = default)
    {
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT Revision, MinimumBasisPoints FROM dbo.GlobalOfferFloorRevisions
            """).OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct);
        return row is null ? GlobalOfferFloor.Initial : new(row.Revision, row.MinimumBasisPoints);
    }

    // Hold policy stable until the caller commits its new offer or purchase.
    public async Task<GlobalOfferFloor> ReadForMutationAsync(CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The floor reader requires a transaction.");
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @rc int;
            EXEC @rc = sys.sp_getapplock @Resource='Kafe2:GlobalOfferFloor', @LockMode='Shared',
                @LockOwner='Transaction', @LockTimeout=5000;
            IF @rc < 0 THROW 51003, 'Offer floor lock unavailable.', 1;
            """, ct);
        return await ReadAsync(ct);
    }

    // Caller must supply the authenticated principal and portal, never values from the request body.
    public Task<FloorWriteResult> AppendAsync(OrganizationSessionPrincipal actor, OrganizationPortalRole portal,
        Guid requestId, int expectedRevision, decimal percent, CancellationToken ct = default)
        => portal != OrganizationPortalRole.Manager || actor.UserId == Guid.Empty
            ? Task.FromResult(new FloorWriteResult(FloorWrite.Forbidden))
            : AppendCoreAsync(_ => Task.FromResult<OrganizationSessionPrincipal?>(actor), portal,
                requestId, expectedRevision, percent, ct);

    // Revalidate the session inside the transaction that changes the policy.
    public Task<FloorWriteResult> AppendForManagerAsync(OrganizationSessions sessions, string? bearer,
        Guid requestId, int expectedRevision, decimal percent, CancellationToken ct = default)
        => !OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager)
            ? Task.FromResult(new FloorWriteResult(FloorWrite.Unauthorized))
            : AppendCoreAsync(token => sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, token),
                OrganizationPortalRole.Manager, requestId, expectedRevision, percent, ct);

    private async Task<FloorWriteResult> AppendCoreAsync(
        Func<CancellationToken, Task<OrganizationSessionPrincipal?>> authenticate, OrganizationPortalRole portal,
        Guid requestId, int expectedRevision, decimal percent, CancellationToken ct)
    {
        if (requestId == Guid.Empty || expectedRevision < 0 || percent is <= 0 or > 100 ||
            decimal.Round(percent, 2) != percent) return new(FloorWrite.Invalid);
        if (db.Database.CurrentTransaction != null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh floor writer context.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        if (await authenticate(ct) is not { } actor) return new(FloorWrite.Unauthorized);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @rc int;
            EXEC @rc = sys.sp_getapplock @Resource='Kafe2:GlobalOfferFloor', @LockMode='Exclusive',
                @LockOwner='Transaction', @LockTimeout=5000;
            IF @rc < 0 THROW 51003, 'Offer floor lock unavailable.', 1;
            """, ct);
        var access = await ExactGlobalGrants(actor.UserId).FirstOrDefaultAsync(ct);
        if (access is null || access.Grant.PermissionKey != GlobalOfferFloor.Permission ||
            actor.ExpiresUtc <= clock.GetUtcNow()) return new(FloorWrite.Forbidden);

        var prior = await db.Database.SqlQuery<Row>($"""
            SELECT Revision, MinimumBasisPoints FROM dbo.GlobalOfferFloorRevisions
            WHERE ChangedById={actor.UserId} AND RequestId={requestId}
            """).SingleOrDefaultAsync(ct);
        if (actor.ExpiresUtc <= clock.GetUtcNow()) return new(FloorWrite.Forbidden);
        if (prior is not null)
            return prior.Revision - 1 == expectedRevision && prior.MinimumBasisPoints / 100m == percent
                ? new(FloorWrite.Replayed, new GlobalOfferFloor(prior.Revision, prior.MinimumBasisPoints))
                : new(FloorWrite.ChangedRequest);

        var current = await ReadAsync(ct);
        if (actor.ExpiresUtc <= clock.GetUtcNow()) return new(FloorWrite.Forbidden);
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
        // If the session expired during I/O, disposing the transaction rolls back
        // both the revision and its audit. Never report a refusal after committing.
        if (actor.ExpiresUtc <= clock.GetUtcNow()) return new(FloorWrite.Forbidden);
        await tx.CommitAsync(ct);
        return new(FloorWrite.Appended, next);
    }
}
