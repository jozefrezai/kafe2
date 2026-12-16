using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum BranchEvidenceKind { NationalCardPhoto = 1, BusinessLicensePhoto = 2 }
public enum BranchEvidenceOutcome { Invalid, Missing, Forbidden, NotPrivate, RequiresReopening, Saved, Replayed }
public sealed record BranchEvidenceReference(int Kind, Guid AssetId, DateTimeOffset StoredUtc);

// Implemented by trusted media storage, not by accepting a file name or URL from a browser.
public interface IBranchEvidenceAssetCatalog
{
    Task<bool> IsVerifiedPrivateImageAsync(Guid owner, Guid asset, BranchEvidenceKind kind, CancellationToken ct);
}

public sealed class BranchEvidenceWriter(KafeDbContext db, TimeProvider clock, IBranchEvidenceAssetCatalog assets)
{
    public async Task<BranchEvidenceOutcome> StoreAsync(Guid owner, Guid branchId, BranchEvidenceKind kind, Guid assetId,
        CancellationToken ct = default)
    {
        if (owner == Guid.Empty || branchId == Guid.Empty || assetId == Guid.Empty || !Enum.IsDefined(kind))
            return BranchEvidenceOutcome.Invalid;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Branches", branchId, ct)) return BranchEvidenceOutcome.Missing;
        if (!await new BranchAccessReader(db).CanOwnerReadAsync(owner, branchId, ct))
            return BranchEvidenceOutcome.Forbidden;
        var branch = await db.Branches.AsNoTracking().SingleAsync(b => b.Id == branchId, ct);
        if (branch.BusinessReview == ReviewState.Accepted) return BranchEvidenceOutcome.RequiresReopening;
        if (!await assets.IsVerifiedPrivateImageAsync(owner, assetId, kind, ct))
            return BranchEvidenceOutcome.NotPrivate;
        var existing = await db.Database.SqlQuery<BranchEvidenceReference>($"""
            SELECT Kind,AssetId,StoredUtc FROM dbo.BranchEvidence WHERE BranchId={branchId} AND Kind={(int)kind}
            """).SingleOrDefaultAsync(ct);
        if (existing?.AssetId == assetId) return BranchEvidenceOutcome.Replayed;
        var now = clock.GetUtcNow();
        try
        {
            if (existing is null)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.BranchEvidence (BranchId,Kind,AssetId,StoredUtc) VALUES ({branchId},{(int)kind},{assetId},{now})
                    """, ct);
            else await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.BranchEvidence SET AssetId={assetId},StoredUtc={now} WHERE BranchId={branchId} AND Kind={(int)kind}
                """, ct);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        { return BranchEvidenceOutcome.NotPrivate; }
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = owner, BranchId = branchId, TargetKind = "BranchEvidence",
            TargetId = branchId, CorrelationId = Guid.NewGuid(), Action = "BranchEvidenceStored", RecordedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return BranchEvidenceOutcome.Saved;
    }

    public async Task<IReadOnlyList<BranchEvidenceReference>?> ReadPrivateAsync(Guid actor, Guid branchId, CancellationToken ct = default)
    {
        var access = new BranchAccessReader(db);
        if (actor == Guid.Empty || !await access.CanOwnerReadAsync(actor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, branchId, "Branch.Admission", ct))
            return null;
        return await db.Database.SqlQuery<BranchEvidenceReference>($"""
            SELECT Kind,AssetId,StoredUtc FROM dbo.BranchEvidence WHERE BranchId={branchId}
            """).OrderBy(d => d.Kind).ToListAsync(ct);
    }
}