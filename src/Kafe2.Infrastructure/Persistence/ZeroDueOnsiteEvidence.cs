using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

/// <summary>Separate proof of a genuine no-money onsite increase after an approved no-money initial claim.</summary>
public static class ZeroDueOnsiteEvidence
{
    public static bool IsExact(Purchase order,PurchasePayment payment)=>
        order.Id!=Guid.Empty&&order.BookingId!=Guid.Empty&&order.PayerId!=Guid.Empty&&
        order.NominalRial>0&&order.PayableRial==0&&order.DiscountBasisPoints==10_000&&payment.PurchaseId==order.Id&&
        payment.Id!=Guid.Empty&&payment.RequestedById==order.PayerId&&payment.IsOnsiteIncrease&&
        payment.State==PaymentState.Received&&payment.NominalRial>0&&payment.DiscountBasisPoints==10_000&&
        payment.TotalRial==0&&payment.WalletRial==0&&payment.GatewayRial==0;

    public static async Task<bool> IsConfirmedAsync(KafeDbContext db,Purchase order,PurchasePayment payment,
        CancellationToken ct=default)
    {
        if(!IsExact(order,payment))return false;
        if(!await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ZeroDueOnsiteProofs
            WHERE PaymentId={payment.Id} AND PurchaseId={order.Id} AND BookingId={order.BookingId}
            """).AnyAsync(x=>x==1,ct))return false;
        return !await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==order.Id&&d.EventKey==$"checkout:increase:{payment.Id:N}",ct)&&
            !await db.Set<GatewayAttempt>().AnyAsync(a=>a.PaymentId==payment.Id,ct)&&
            !await db.Set<WalletHold>().AnyAsync(h=>h.PaymentId==payment.Id,ct)&&
            !await db.Set<PaymentRefund>().AnyAsync(r=>r.PaymentId==payment.Id,ct);
    }
}
