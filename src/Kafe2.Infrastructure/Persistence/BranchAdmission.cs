using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum BranchDecisionKind { AcceptAsOwner = 1, ApproveMap, ApproveBusiness, RejectBusiness, RequestCorrections }
public enum BranchDecisionOutcome { Changed, Unchanged, Missing, Forbidden, PrerequisiteMissing, Invalid, Stale }

/// <summary>Separates owner acceptance, map review, and admission to the public marketplace.</summary>
public sealed class BranchAdmission(KafeDbContext db, TimeProvider clock)
{
    private sealed record DecisionEvidence(ReviewState Expected, string ReasonCode);

    public Task<BranchDecisionOutcome> DecideAsync(Guid authenticatedActor, Guid branchId, BranchDecisionKind decision,
        CancellationToken ct = default) => DecideCoreAsync(authenticatedActor, branchId, decision, null, ct);

    public Task<BranchDecisionOutcome> DecideBusinessAsync(Guid authenticatedActor, Guid branchId, BranchDecisionKind decision,
        ReviewState expected, string reasonCode, CancellationToken ct = default)
    {
        if (decision is not (BranchDecisionKind.ApproveBusiness or BranchDecisionKind.RejectBusiness or BranchDecisionKind.RequestCorrections) ||
            !Enum.IsDefined(expected) || reasonCode is not { Length: >0 and <=96 } ||
            reasonCode.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))
            return Task.FromResult(BranchDecisionOutcome.Invalid);
        return DecideCoreAsync(authenticatedActor, branchId, decision, new(expected, reasonCode), ct);
    }

    private async Task<BranchDecisionOutcome> DecideCoreAsync(Guid authenticatedActor, Guid branchId, BranchDecisionKind decision,
        DecisionEvidence? evidence, CancellationToken ct)
    {
        if (authenticatedActor == Guid.Empty || branchId == Guid.Empty || !Enum.IsDefined(decision))
            return BranchDecisionOutcome.Invalid;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for branch admission.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockBranchAsync(branchId, ct)) return BranchDecisionOutcome.Missing;
        var branch = await db.Branches.SingleAsync(b => b.Id == branchId, ct);
        var business = await db.Businesses.AsNoTracking().SingleAsync(b => b.Id == branch.BusinessId, ct);
        var access = new BranchAccessReader(db);
        switch (decision)
        {
            case BranchDecisionKind.AcceptAsOwner:
                if (business.OwnerId != authenticatedActor) return BranchDecisionOutcome.Forbidden;
                if (branch.OwnerAcceptance == ReviewState.Accepted) return BranchDecisionOutcome.Unchanged;
                branch.OwnerAcceptance = ReviewState.Accepted;
                break;
            case BranchDecisionKind.ApproveMap:
                if (!await access.HasScopedPermissionAsync(authenticatedActor, branchId, "Branch.MapApprove", ct) &&
                    !(business.RecruitedById == authenticatedActor &&
                    await access.HasScopedPermissionAsync(authenticatedActor, branchId, "Branch.MapMarketer", ct)))
                    return BranchDecisionOutcome.Forbidden;
                if (!HasValidLocation(branch)) return BranchDecisionOutcome.PrerequisiteMissing;
                if (branch.MapReview == ReviewState.Accepted) return BranchDecisionOutcome.Unchanged;
                branch.MapReview = ReviewState.Accepted;
                break;
            default:
                if (!await access.HasScopedPermissionAsync(authenticatedActor, branchId, "Branch.Admission", ct))
                    return BranchDecisionOutcome.Forbidden;
                var state = decision switch
                {
                    BranchDecisionKind.ApproveBusiness => ReviewState.Accepted,
                    BranchDecisionKind.RejectBusiness => ReviewState.Rejected,
                    _ => ReviewState.NeedsChanges
                };
                if (evidence is not null && branch.BusinessReview != evidence.Expected)
                    return branch.BusinessReview == state ? BranchDecisionOutcome.Unchanged : BranchDecisionOutcome.Stale;
                if (state == ReviewState.Accepted &&
                    (!HasValidLocation(branch) || branch.OwnerAcceptance != ReviewState.Accepted || branch.MapReview != ReviewState.Accepted ||
                    !await db.Users.AnyAsync(u => u.Id == business.OwnerId && u.PhoneNumberConfirmed && u.PhoneNumber != null, ct) ||
                    !await db.Set<BranchVerification>().AnyAsync(v => v.BranchId == branchId && v.OwnerLegalName != "" &&
                        v.PostalCode != "" && v.VenueImageKey != "" && v.NationalIdCiphertext != "" && v.IbanCiphertext != "", ct) ||
                     !await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.BranchEvidence WHERE BranchId={branchId}")
                        .AnyAsync(count => count == 2, ct)))
                    return BranchDecisionOutcome.PrerequisiteMissing;
                if (branch.BusinessReview == state) return BranchDecisionOutcome.Unchanged;
                branch.BusinessReview = state;
                break;
        }
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = authenticatedActor, BranchId = branchId,
            CorrelationId = Guid.NewGuid(), TargetKind = "Branch", TargetId = branchId, Action = decision.ToString(),
            ReasonCode = evidence?.ReasonCode, RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return BranchDecisionOutcome.Changed;
    }

    // Do not change reviews, bookings or payments when pausing discovery and new sales.
    public async Task<BranchDecisionOutcome> SetSuspensionAsync(Guid actor, Guid branchId, bool suspended, bool expected,
        string reasonCode, CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branchId == Guid.Empty || suspended == expected ||
            !(suspended ? reasonCode is "temporary-review" or "operations-paused" : reasonCode == "operations-resumed"))
            return BranchDecisionOutcome.Invalid;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for branch suspension.");

        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await LockBranchAsync(branchId, ct)) return BranchDecisionOutcome.Missing;
        if (!await new BranchAccessReader(db).HasScopedPermissionAsync(actor, branchId, "Branch.Admission", ct))
            return BranchDecisionOutcome.Forbidden;
        var branch = await db.Branches.SingleAsync(b => b.Id == branchId, ct);
        if (branch.IsSuspended == suspended) return BranchDecisionOutcome.Unchanged;
        if (suspended && (branch.BusinessReview != ReviewState.Accepted || branch.OwnerAcceptance != ReviewState.Accepted ||
            branch.MapReview != ReviewState.Accepted || !HasValidLocation(branch))) return BranchDecisionOutcome.PrerequisiteMissing;
        branch.IsSuspended = suspended;
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branchId, CorrelationId = Guid.NewGuid(),
            TargetKind = "Branch", TargetId = branchId, Action = suspended ? "SuspendBranch" : "ResumeBranch",
            ReasonCode = reasonCode, RecordedUtc = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return BranchDecisionOutcome.Changed;
    }

    private static bool HasValidLocation(Branch branch) =>
        branch.Latitude is >= -90 and <= 90 && branch.Longitude is >= -180 and <= 180;

    private async Task<bool> LockBranchAsync(Guid id, CancellationToken ct)
    {
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = "SELECT Id FROM dbo.Branches WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;";
        var p=cmd.CreateParameter();
        p.ParameterName="@id"; p.DbType=DbType.Guid; p.Value=id;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
}

