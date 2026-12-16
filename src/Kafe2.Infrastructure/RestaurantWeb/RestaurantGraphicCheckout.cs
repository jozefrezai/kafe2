using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

/// <summary>A branch-scoped layout selection, never a new capacity or price ledger.</summary>
public sealed class RestaurantGraphicCheckout(KafeRestaurantWebDbContext layout, CheckoutStarter checkout)
{
    public async Task<CheckoutStarted> StartAsync(Guid authenticatedCustomerId, Guid planId, CheckoutStartRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (authenticatedCustomerId == Guid.Empty || planId == Guid.Empty ||
            request.SelectedSeatId is not Guid seatId || seatId == Guid.Empty)
            return new(CheckoutStartOutcome.Invalid);

        var matches = await layout.Database.SqlQuery<int>($"""
            SELECT 1 AS [Value]
            FROM v3.RestaurantSeatPlacements p
            JOIN v3.RestaurantPlanVersions v ON v.Id=p.PlanVersionId AND v.BranchId=p.BranchId
            JOIN dbo.Branches b ON b.Id=p.BranchId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId
            WHERE p.PlanVersionId={planId} AND p.BranchId={request.BranchId} AND p.SeatId={seatId}
                AND v.State=2 AND z.Type=2
            """).ToListAsync(cancellationToken);
        if (matches.Count != 1) return new(CheckoutStartOutcome.OfferUnavailable);
        // Capacity, prices, seat contention and authoritative financial checks remain in V1 checkout.
        return await checkout.StartAsync(authenticatedCustomerId, request, cancellationToken);
    }
}

