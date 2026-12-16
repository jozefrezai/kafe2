using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed class RestaurantWaitInvitationCheckout(KafeDbContext db, TimeProvider time)
{
    private sealed record HeldTable(Guid BranchId, Guid SeatId, short PartySize, DateTimeOffset StartsUtc);

    // Non-owners and missing invitations both return null. Read historical scope for an exact retry;
    // CheckoutStarter independently checks the live hold when no matching payment already exists.
    public async Task<CheckoutStarted?> StartAsync(Guid customer, Guid invitation, Guid request,
        Guid offer, long requestedCreditRial, long requestedWalletRial, CancellationToken ct)
    {
        if (customer == Guid.Empty || invitation == Guid.Empty || request == Guid.Empty || offer == Guid.Empty ||
            requestedCreditRial is < 1 or > 1_000_000_000 || requestedWalletRial is < 0 or > 1_000_000_000)
            return new(CheckoutStartOutcome.Invalid);
        var scope = (await db.Database.SqlQuery<HeldTable>($"""
            SELECT i.BranchId,i.SeatId,e.PartySize,b.StartsUtc
            FROM v3.RestaurantWaitInvitations i
            JOIN v3.RestaurantWaitEntries e ON e.Id=i.WaitEntryId AND e.BranchId=i.BranchId
            JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=i.BranchId
            WHERE i.Id={invitation} AND e.CustomerId={customer} AND b.CustomerId={customer}
            """).ToListAsync(ct)).SingleOrDefault();
        if (scope is null) return null;
        return await new CheckoutStarter(db,time).StartWaitInvitationAsync(customer,invitation,
            new(request,scope.BranchId,offer,scope.SeatId,scope.StartsUtc.ToUniversalTime(),
                scope.PartySize,PurchaseKind.PrepaidCredit,requestedCreditRial,null,requestedWalletRial),ct);
    }
}
