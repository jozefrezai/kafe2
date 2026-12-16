using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OfferWriteOutcome { Created, Updated, Missing, Forbidden, Invalid, OutOfOrder, Unchanged, Conflict }
public enum ManagerOfferCommand { Approve = 1, Reject, Stop }
public readonly record struct OfferDraft(Guid BranchId, DateOnly FirstLocalDate, DateOnly LastLocalDate,
    TimeOnly StartsAtLocal, TimeOnly EndsAtLocal, int DiscountBasisPoints, int QuotaPerWindow);
public readonly record struct OfferLimits(int MinimumBasisPoints, int MaximumBasisPoints);
public readonly record struct CreatedOffer(OfferWriteOutcome Outcome, Guid? OfferId);

/// <summary>Accepts user identity from authenticated server context; the manager transition takes no editable offer fields.</summary>
public sealed class OfferWorkflow(KafeDbContext db, TimeProvider clock)
{
    public async Task<CreatedOffer> DraftAsync(Guid actor, OfferDraft draft, OfferLimits limits, CancellationToken ct = default)
    {
        EnsureFresh();
        if (actor == Guid.Empty || draft.BranchId == Guid.Empty || limits.MinimumBasisPoints is < 1 or > 10_000 ||
            limits.MaximumBasisPoints < limits.MinimumBasisPoints || limits.MaximumBasisPoints > 10_000 ||
            draft.DiscountBasisPoints < limits.MinimumBasisPoints || draft.DiscountBasisPoints > limits.MaximumBasisPoints ||
            draft.FirstLocalDate > draft.LastLocalDate || draft.StartsAtLocal == draft.EndsAtLocal || draft.QuotaPerWindow <= 0)
            return new(OfferWriteOutcome.Invalid, null);

        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, draft.BranchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, draft.BranchId, "Offers.Draft", ct))
            return new(OfferWriteOutcome.Forbidden, null);
        var id = Guid.NewGuid();
        db.Add(new BranchOffer
        {
            Id = id, BranchId = draft.BranchId, DraftedById = actor, FirstLocalDate = draft.FirstLocalDate,
            LastLocalDate = draft.LastLocalDate, StartsAtLocal = draft.StartsAtLocal, EndsAtLocal = draft.EndsAtLocal,
            DiscountBasisPoints = draft.DiscountBasisPoints, QuotaPerWindow = draft.QuotaPerWindow,
            OwnerApproval = ReviewState.Pending, ManagerApproval = ReviewState.Pending
        });
        Note(actor, draft.BranchId, id, "OfferDrafted");
        await db.SaveChangesAsync(ct);
        return new(OfferWriteOutcome.Created, id);
    }

    public async Task<OfferWriteOutcome> OwnerReviewAsync(Guid actor, Guid offerId, bool approve, CancellationToken ct = default)
    {
        EnsureFresh();
        var offer = await db.Set<BranchOffer>().SingleOrDefaultAsync(x => x.Id == offerId, ct);
        if (offer is null) return OfferWriteOutcome.Missing;
        if (!await new BranchAccessReader(db).CanOwnerReadAsync(actor, offer.BranchId, ct))
            return OfferWriteOutcome.Forbidden;
        var target = approve ? ReviewState.Accepted : ReviewState.Rejected;
        if (offer.OwnerApproval == target) return OfferWriteOutcome.Unchanged;
        if (offer.StoppedUtc is not null || offer.OwnerApproval != ReviewState.Pending ||
            offer.ManagerApproval != ReviewState.Pending)
            return OfferWriteOutcome.OutOfOrder;
        offer.OwnerApproval = target;
        Note(actor, offer.BranchId, offer.Id, approve ? "OfferOwnerAccepted" : "OfferOwnerRejected");
        return await CommitAsync(ct);
    }

    public async Task<OfferWriteOutcome> ManagerReviewAsync(Guid actor, Guid offerId, ManagerOfferCommand command,
        CancellationToken ct = default)
    {
        EnsureFresh();
        if (!Enum.IsDefined(command)) return OfferWriteOutcome.Invalid;
        var offer = await db.Set<BranchOffer>().SingleOrDefaultAsync(x => x.Id == offerId, ct);
        if (offer is null) return OfferWriteOutcome.Missing;
        if (!await new BranchAccessReader(db).HasScopedPermissionAsync(actor, offer.BranchId, "Offers.Review", ct))
            return OfferWriteOutcome.Forbidden;

        if (command == ManagerOfferCommand.Stop)
        {
            if (offer.StoppedUtc is not null) return OfferWriteOutcome.Unchanged;
            if (offer.ManagerApproval != ReviewState.Accepted) return OfferWriteOutcome.OutOfOrder;
            // Stops new purchase eligibility; existing orders and payments are not edited or cancelled.
            offer.StoppedUtc = clock.GetUtcNow();
            Note(actor, offer.BranchId, offer.Id, "OfferStopped");
        }
        else
        {
            var target = command == ManagerOfferCommand.Approve ? ReviewState.Accepted : ReviewState.Rejected;
            if (offer.ManagerApproval == target) return OfferWriteOutcome.Unchanged;
            if (offer.StoppedUtc is not null || offer.OwnerApproval != ReviewState.Accepted ||
                offer.ManagerApproval != ReviewState.Pending)
                return OfferWriteOutcome.OutOfOrder;
            offer.ManagerApproval = target;
            Note(actor, offer.BranchId, offer.Id, command == ManagerOfferCommand.Approve ? "OfferApproved" : "OfferRejected");
        }
        return await CommitAsync(ct);
    }

    private void Note(Guid actor, Guid branch, Guid offer, string action) =>
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branch, CorrelationId = Guid.NewGuid(),
            TargetId = offer, TargetKind = "BranchOffer", Action = action, RecordedUtc = clock.GetUtcNow() });

    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh context for each offer command.");
    }

    private async Task<OfferWriteOutcome> CommitAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); return OfferWriteOutcome.Updated; }
        catch (DbUpdateConcurrencyException) { return OfferWriteOutcome.Conflict; }
    }
}
