using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum WaitInvitationExpiry { Closed, NotDue, Missing, AlreadyClosed, AwaitPayment, NeedsReconciliation }

/// <summary>Releases capacity only through the original expiry guard; unfinished payments keep the invitation blocked.</summary>
public sealed class RestaurantWaitInvitationExpiryWriter(KafeDbContext core, TimeProvider time)
{
    private sealed record Invitation(Guid BranchId, Guid SourceHoldBookingId, bool IsActive, DateTimeOffset ExpiresUtc);

    public async Task<WaitInvitationExpiry> TryExpireAsync(Guid invitationId,CancellationToken ct=default)
    {
        if(invitationId==Guid.Empty) return WaitInvitationExpiry.Missing;
        var invitation=(await core.Database.SqlQuery<Invitation>($"""
            SELECT BranchId,SourceHoldBookingId,IsActive,ExpiresUtc
            FROM v3.RestaurantWaitInvitations WHERE Id={invitationId}
            """).ToListAsync(ct)).SingleOrDefault();
        if(invitation is null) return WaitInvitationExpiry.Missing;
        if(!invitation.IsActive) return WaitInvitationExpiry.AlreadyClosed;
        var now=time.GetUtcNow().ToUniversalTime();
        if(invitation.ExpiresUtc>now) return WaitInvitationExpiry.NotDue;
        var coreResult=await new HoldExpiryWriter(core,time).TryExpireAsync(invitation.SourceHoldBookingId,ct);
        if(coreResult==HoldExpiryOutcome.NotDue) return WaitInvitationExpiry.NotDue;
        if(coreResult is HoldExpiryOutcome.AwaitBankInquiry or HoldExpiryOutcome.AwaitFundsReconciliation or HoldExpiryOutcome.AwaitWalletRelease)
            return WaitInvitationExpiry.AwaitPayment;
        if(coreResult is not (HoldExpiryOutcome.Expired or HoldExpiryOutcome.AlreadyExpired))
            return WaitInvitationExpiry.NeedsReconciliation;
        // Crash before this second commit is safe: retry observes the already-expired core hold and closes the invitation.
        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(core,"Branches",invitation.BranchId,ct)) return WaitInvitationExpiry.NeedsReconciliation;
        var rows=await core.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @entry uniqueidentifier;
            SELECT @entry=i.WaitEntryId FROM v3.RestaurantWaitInvitations i WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=i.BranchId
                WHERE i.Id={invitationId} AND i.IsActive=1 AND i.ExpiresUtc<={now}
                    AND i.BranchId={invitation.BranchId} AND b.State=6;
            IF @entry IS NULL BEGIN SELECT 0 AS [Value]; RETURN; END;
            UPDATE v3.RestaurantWaitInvitations SET State=3,IsActive=0,ClosedUtc={now}
                WHERE Id={invitationId};
            UPDATE v3.RestaurantWaitEntries SET State=4,IsOpen=0,ClosedUtc={now}
                WHERE Id=@entry AND BranchId={invitation.BranchId} AND State=2 AND IsOpen=1;
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return rows.Single()==1 ? WaitInvitationExpiry.Closed : WaitInvitationExpiry.AlreadyClosed;
    }
}

