using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantCustomerInvitation(DateTimeOffset StartsUtc, DateTimeOffset ExpiresUtc,
    DateTimeOffset ServerUtc, bool MayStartPayment);

/// <summary>Projects the latest invitation for the authenticated customer and exact branch; never releases a hold.</summary>
public sealed class RestaurantCustomerInvitationReader(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    public async Task<RestaurantCustomerInvitation?> ReadAsync(Guid customer, Guid branch, CancellationToken ct=default)
    {
        if (customer == Guid.Empty || branch == Guid.Empty) return null;
        var rows = await db.Database.SqlQuery<InvitationRow>($"""
            SELECT TOP(1) b.StartsUtc,
                CASE WHEN b.HoldExpiresUtc<i.ExpiresUtc THEN b.HoldExpiresUtc ELSE i.ExpiresUtc END AS ExpiresUtc,
                CAST(CASE WHEN e.State=2 AND e.IsOpen=1 AND i.State=1 AND i.IsActive=1 AND b.State=1
                    AND b.HoldExpiresUtc IS NOT NULL THEN 1 ELSE 0 END AS bit) AS IsHeld
            FROM v3.RestaurantWaitEntries e
            JOIN v3.RestaurantWaitInvitations i ON i.WaitEntryId=e.Id AND i.BranchId=e.BranchId
            JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=e.BranchId AND b.CustomerId=e.CustomerId
            WHERE e.CustomerId={customer} AND e.BranchId={branch} AND i.State IN(1,3)
              AND b.State IN(1,6)
              AND NOT EXISTS(SELECT 1 FROM v3.RestaurantWaitEntries later
                WHERE later.CustomerId=e.CustomerId AND later.BranchId=e.BranchId AND later.Priority>e.Priority)
            ORDER BY i.OfferedUtc DESC,i.Id
            """).ToListAsync(ct);
        var row = rows.SingleOrDefault();
        if (row is null) return null;
        var now = clock.GetUtcNow().ToUniversalTime();
        return new(row.StartsUtc,row.ExpiresUtc,now,row.IsHeld && now < row.ExpiresUtc);
    }

    private sealed record InvitationRow(DateTimeOffset StartsUtc, DateTimeOffset ExpiresUtc, bool IsHeld);
}
