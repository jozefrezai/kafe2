using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OfferWriteOutcome { Created, Updated, Missing, Forbidden, Invalid, OutOfOrder, Unchanged, Conflict, Unauthorized }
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

    public Task<OfferWriteOutcome> ManagerReviewAsync(Guid actor, Guid offerId, ManagerOfferCommand command,
        CancellationToken ct = default) =>
        ManagerReviewCoreAsync(actor, offerId, command, null, null, null, ct);

    public Task<OfferWriteOutcome> ApproveFromManagerQueueAsync(Guid actor, Guid offerId, byte[] expectedVersion,
        DateOnly localToday, TimeOnly localTime, int minimumDiscount, CancellationToken ct = default) =>
        expectedVersion is not { Length: 8 } || offerId == Guid.Empty || minimumDiscount is < 1 or > 10_000
            ? Task.FromResult(OfferWriteOutcome.Invalid)
            : ManagerReviewCoreAsync(actor, offerId, ManagerOfferCommand.Approve, expectedVersion, localToday, localTime, ct, minimumDiscount);

    public Task<OfferWriteOutcome> ApproveFromManagerQueueWithGlobalFloorAsync(Guid actor, Guid offerId, byte[] expectedVersion,
        DateOnly localToday, TimeOnly localTime, CancellationToken ct = default) =>
        expectedVersion is not { Length: 8 } || offerId == Guid.Empty
            ? Task.FromResult(OfferWriteOutcome.Invalid)
            : ManagerReviewCoreAsync(actor, offerId, ManagerOfferCommand.Approve, expectedVersion, localToday, localTime, ct, useGlobalFloor: true);

    public Task<OfferWriteOutcome> RejectFromManagerQueueAsync(Guid actor, Guid offerId, byte[] expectedVersion,
        DateOnly localToday, CancellationToken ct = default) =>
        expectedVersion is not { Length: 8 } || offerId == Guid.Empty
            ? Task.FromResult(OfferWriteOutcome.Invalid)
            : ManagerReviewCoreAsync(actor, offerId, ManagerOfferCommand.Reject, expectedVersion, localToday, null, ct);

    public Task<OfferWriteOutcome> StopFromManagerQueueAsync(Guid actor, Guid offerId, byte[] expectedVersion,
        DateOnly localToday, TimeOnly localTime, CancellationToken ct = default) =>
        expectedVersion is not { Length: 8 } || offerId == Guid.Empty
            ? Task.FromResult(OfferWriteOutcome.Invalid)
            : ManagerReviewCoreAsync(actor, offerId, ManagerOfferCommand.Stop, expectedVersion, localToday, localTime, ct);

    private sealed record PortalGuard(OrganizationSessions Sessions, string Bearer, OrganizationSessionPrincipal Principal);
    private async Task<bool> SamePortalAsync(PortalGuard guard,CancellationToken ct) =>
        await guard.Sessions.AuthenticateForPortalAsync(guard.Bearer,OrganizationPortalRole.Manager,ct) is {} latest &&
        latest==guard.Principal && latest.ExpiresUtc>clock.GetUtcNow();

    // Normal queue only: the scoped server principal must remain current through commit.
    public Task<OfferWriteOutcome> ReviewForManagerPortalAsync(OrganizationSessions sessions,string? bearer,
        OrganizationSessionPrincipal actor,Guid offerId,byte[] expectedVersion,ManagerOfferCommand command,CancellationToken ct=default)
    {
        if(!sessions.UsesContext(db)||!OrganizationSessions.IsPortalBearer(bearer,OrganizationPortalRole.Manager)||
            actor.UserId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())
            return Task.FromResult(OfferWriteOutcome.Unauthorized);
        if(offerId==Guid.Empty||expectedVersion is not {Length:8}||!Enum.IsDefined(command))
            return Task.FromResult(OfferWriteOutcome.Invalid);
        return ManagerReviewCoreAsync(actor.UserId,offerId,command,expectedVersion.ToArray(),null,null,ct,
            useGlobalFloor:command==ManagerOfferCommand.Approve,guard:new(sessions,bearer!,actor));
    }

    private static (DateOnly Date,TimeOnly Time) BushehrNow(DateTimeOffset utc)
    {
        var local=TimeZoneInfo.ConvertTime(utc,TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran")).DateTime;
        return(DateOnly.FromDateTime(local),TimeOnly.FromDateTime(local));
    }

    internal static bool ManagerWindowAllows(ManagerOfferCommand command,DateOnly last,TimeOnly starts,
        TimeOnly ends,DateOnly? localToday,TimeOnly? localTime)
    {
        var overnightTail=command==ManagerOfferCommand.Stop&&localToday is {} today&&localTime is {} time&&
            today>DateOnly.MinValue&&last==today.AddDays(-1)&&starts>ends&&time<ends;
        var finishedToday=command==ManagerOfferCommand.Approve&&last==localToday&&starts<ends&&localTime>=ends;
        return !(finishedToday||(!overnightTail&&last<localToday));
    }

    private async Task<OfferWriteOutcome> ManagerReviewCoreAsync(Guid actor, Guid offerId, ManagerOfferCommand command,
        byte[]? expectedVersion, DateOnly? localToday, TimeOnly? localTime, CancellationToken ct,
        int? minimumDiscount = null, bool useGlobalFloor = false, PortalGuard? guard=null)
    {
        EnsureFresh();
        if (!Enum.IsDefined(command)) return OfferWriteOutcome.Invalid;
        await using var tx = useGlobalFloor || guard is not null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct) : null;
        if (useGlobalFloor)
            minimumDiscount = (await new GlobalOfferFloorStore(db, clock).ReadForMutationAsync(ct)).MinimumBasisPoints;
        if(guard is not null && !await SamePortalAsync(guard,ct)) return OfferWriteOutcome.Unauthorized;
        var offer = await db.Set<BranchOffer>().SingleOrDefaultAsync(x => x.Id == offerId, ct);
        if (offer is null) return OfferWriteOutcome.Missing;
        var access = new BranchAccessReader(db);
        var allowed = expectedVersion is not null
            ? await access.ExactOfferReviewBranchIds(actor).AnyAsync(id => id == offer.BranchId, ct)
            : await access.HasScopedPermissionAsync(actor, offer.BranchId, "Offers.Review", ct);
        if (!allowed) return OfferWriteOutcome.Forbidden;

        var originalLast=offer.LastLocalDate;
        var originalStarts=offer.StartsAtLocal;
        var originalEnds=offer.EndsAtLocal;
        var originalBranch=offer.BranchId;
        if(guard is not null){
            var now=clock.GetUtcNow();
            if(guard.Principal.ExpiresUtc<=now)return OfferWriteOutcome.Unauthorized;
            var local=BushehrNow(now);localToday=local.Date;localTime=local.Time;
        }
        // The normal queue acts on exactly the row last seen by this reviewer.
        if (expectedVersion is not null)
        {
            var stopping = command == ManagerOfferCommand.Stop;
            if (!offer.Version.AsSpan().SequenceEqual(expectedVersion) ||
                !ManagerWindowAllows(command,originalLast,originalStarts,originalEnds,localToday,localTime) || offer.StoppedUtc is not null ||
                offer.OwnerApproval != ReviewState.Accepted ||
                offer.ManagerApproval != (stopping ? ReviewState.Accepted : ReviewState.Pending))
                return OfferWriteOutcome.Conflict;
        }

        // A 100% submission is valid business input; do not make it public until normal checkout can confirm zero due.
        if (minimumDiscount is int floor && !PublicOfferPublicationPolicy.CanPublish(floor,offer.DiscountBasisPoints))
            return OfferWriteOutcome.Invalid;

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
        var outcome = await CommitAsync(ct);
        if(outcome==OfferWriteOutcome.Updated && guard is not null){
            if(!await access.ExactOfferReviewBranchIds(actor).AnyAsync(id=>id==originalBranch,ct))return OfferWriteOutcome.Forbidden;
            if(!await SamePortalAsync(guard,ct))return OfferWriteOutcome.Unauthorized;
            var now=clock.GetUtcNow();
            if(guard.Principal.ExpiresUtc<=now)return OfferWriteOutcome.Unauthorized;
            var local=BushehrNow(now);
            if(!ManagerWindowAllows(command,originalLast,originalStarts,originalEnds,local.Date,local.Time))return OfferWriteOutcome.Conflict;
        }
        if (tx is not null && outcome == OfferWriteOutcome.Updated) await tx.CommitAsync(ct);
        return outcome;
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
