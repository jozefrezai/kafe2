using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Financial proof for paid orders, or a separately recorded non-financial proof for a genuine 100% claim.</summary>
public static class InitialCheckoutEvidence
{
    public static bool IsExactZeroDue(Purchase order, PurchasePayment payment) =>
        order.Id != Guid.Empty && order.BookingId != Guid.Empty && order.PayerId != Guid.Empty &&
        payment.Id != Guid.Empty && payment.PurchaseId == order.Id &&
        payment.RequestedById == order.PayerId && !payment.IsOnsiteIncrease &&
        payment.State == PaymentState.Received && order.NominalRial > 0 &&
        order.DiscountBasisPoints == 10_000 && payment.DiscountBasisPoints == 10_000 &&
        payment.NominalRial == order.NominalRial && order.PayableRial == 0 &&
        payment.TotalRial == 0 && payment.WalletRial == 0 && payment.GatewayRial == 0;

    // This does not confer any authorization to create a claim. Callers must lock and
    // authorize their own booking/purchase before using it. No fake journal is accepted.
    public static async Task<bool> IsConfirmedAsync(KafeDbContext db, Purchase order, PurchasePayment payment,
        CancellationToken ct = default)
    {
        if (payment.PurchaseId != order.Id || payment.RequestedById != order.PayerId ||
            payment.IsOnsiteIncrease || payment.State != PaymentState.Received ||
            payment.TotalRial != order.PayableRial || payment.NominalRial != order.NominalRial ||
            payment.DiscountBasisPoints != order.DiscountBasisPoints ||
            payment.WalletRial < 0 || payment.GatewayRial < 0 ||
            (decimal)payment.WalletRial + payment.GatewayRial != payment.TotalRial) return false;
        var journal = await db.Set<LedgerDocument>().AsNoTracking().AnyAsync(d => d.PurchaseId == order.Id &&
            d.EventKey == $"checkout:initial:{payment.Id:N}", ct);
        if (payment.TotalRial > 0)
            return payment.DiscountBasisPoints is >= 0 and < 10_000 && journal;
        if (!IsExactZeroDue(order,payment) || journal ||
            await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==order.Id,ct)) return false;
        if (!await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ZeroDueCheckoutProofs
            WHERE PaymentId={payment.Id} AND PurchaseId={order.Id} AND BookingId={order.BookingId}
            """).AnyAsync(x => x == 1, ct)) return false;
        return !await db.Set<GatewayAttempt>().AnyAsync(x => x.PaymentId == payment.Id, ct) &&
            !await db.Set<WalletHold>().AnyAsync(x => x.PaymentId == payment.Id, ct) &&
            !await db.Set<PaymentRefund>().AnyAsync(x => x.PaymentId == payment.Id, ct);
    }
}
