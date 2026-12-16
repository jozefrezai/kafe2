using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantInvitationNotice(Guid InvitationId, Guid BranchId, Guid SeatId,
    short PartySize, DateTimeOffset StartsUtc, DateTimeOffset ExpiresUtc);

/// <summary>First-party inbox projection. It performs no external sends and never returns another customer's notices.</summary>
public sealed class RestaurantWaitInvitationInbox(KafeRestaurantWebDbContext db, TimeProvider time)
{
    public async Task<IReadOnlyList<RestaurantInvitationNotice>> ReadAvailableAsync(Guid customer, CancellationToken ct=default)
    {
        if(customer==Guid.Empty) return [];
        var now=time.GetUtcNow().ToUniversalTime();
        return await db.Database.SqlQuery<RestaurantInvitationNotice>($"""
            SELECT TOP(30) i.Id AS InvitationId,i.BranchId,i.SeatId,e.PartySize,b.StartsUtc,i.ExpiresUtc
            FROM v3.RestaurantWaitInvitations i
            JOIN v3.RestaurantWaitEntries e ON e.Id=i.WaitEntryId AND e.BranchId=i.BranchId
            JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=i.BranchId
            WHERE e.CustomerId={customer} AND b.CustomerId={customer} AND e.State=2 AND e.IsOpen=1
                AND i.IsActive=1 AND i.State=1 AND i.ExpiresUtc>{now} AND b.State=1 AND b.HoldExpiresUtc>{now}
            ORDER BY i.ExpiresUtc,i.Id
            """).ToListAsync(ct);
    }
}

