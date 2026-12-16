using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum WaitInvitationConfirmation { Confirmed=1, Replayed, NotSettled, NeedsReview, Missing }

/// <summary>Closes an invitation only after authoritative checkout reconciliation, replayable after worker interruption.</summary>
public sealed class RestaurantWaitInvitationConfirmationWriter(KafeDbContext core)
{
    private sealed record Scope(Guid BranchId,Guid SeatId,Guid SourceHoldBookingId);

    public async Task<WaitInvitationConfirmation> ConfirmPaidAsync(Guid invitationId, CancellationToken ct=default)
    {
        if(invitationId==Guid.Empty) return WaitInvitationConfirmation.Missing;
        var scope=(await core.Database.SqlQuery<Scope>($"""
            SELECT BranchId,SeatId,SourceHoldBookingId FROM v3.RestaurantWaitInvitations WHERE Id={invitationId}
            """).ToListAsync(ct)).SingleOrDefault();
        if(scope is null) return WaitInvitationConfirmation.Missing;
        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(core,"Branches",scope.BranchId,ct) ||
            !await BookingAllocation.Lock(core,"SeatResources",scope.SeatId,ct) ||
            !await BookingAllocation.Lock(core,"Bookings",scope.SourceHoldBookingId,ct))
            return WaitInvitationConfirmation.Missing;
        var result=await core.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @active bit,@status tinyint,@entry uniqueidentifier,@expires datetimeoffset,@offered datetimeoffset,@settled datetimeoffset;
            SELECT @active=IsActive,@status=State,@entry=WaitEntryId,@expires=ExpiresUtc,@offered=OfferedUtc
              FROM v3.RestaurantWaitInvitations WITH(UPDLOCK,HOLDLOCK)
              WHERE Id={invitationId} AND BranchId={scope.BranchId} AND SourceHoldBookingId={scope.SourceHoldBookingId};
            IF @entry IS NULL BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF @status=2 BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF @active=0 BEGIN SELECT 4 AS [Value]; RETURN; END;

            SELECT @settled=l.CreatedUtc
              FROM dbo.Bookings b
              JOIN dbo.Purchases o ON o.BookingId=b.Id AND o.PayerId=b.CustomerId AND o.BranchId=b.BranchId
              JOIN dbo.PurchasePayments p ON p.PurchaseId=o.Id AND p.RequestedById=o.PayerId AND p.State=3 AND p.IsOnsiteIncrease=0
              JOIN dbo.LedgerDocuments l ON l.PurchaseId=o.Id
                AND l.EventKey=CONCAT('checkout:initial:',LOWER(REPLACE(CONVERT(varchar(36),p.Id),'-','')))
              WHERE b.Id={scope.SourceHoldBookingId} AND b.BranchId={scope.BranchId} AND b.State=2;
            IF @settled IS NULL BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @settled < @offered OR @settled >= @expires
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            UPDATE v3.RestaurantWaitEntries SET State=5,IsOpen=0,ClosedUtc=@settled
                WHERE Id=@entry AND BranchId={scope.BranchId} AND State=2 AND IsOpen=1;
            IF @@ROWCOUNT<>1 BEGIN SELECT 4 AS [Value]; RETURN; END;
            UPDATE v3.RestaurantWaitInvitations SET State=2,IsActive=0,ClosedUtc=@settled,FinalBookingId=SourceHoldBookingId
                WHERE Id={invitationId} AND State=1 AND IsActive=1;
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        if(result.Single()==1) await tx.CommitAsync(ct);
        return (WaitInvitationConfirmation)result.Single();
    }
}


