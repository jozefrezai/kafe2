using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record CentralOrderItems(Guid Id,Guid ReservationId,string Mode,long TotalRial,long WalletRial,long GatewayRial,string Status);
public sealed record CentralOrderPage(IReadOnlyList<CentralOrderItems> Items,string? NextCursor);

public sealed class CentralOrderReader(KafeDbContext db)
{
    public async Task<CentralOrderItems?> FindForReservationAsync(Guid payer,Guid reservation,CancellationToken ct)
    {
        var row=await Orders(payer).SingleOrDefaultAsync(x=>x.ReservationId==reservation,ct);
        return row?.Public();
    }

    public async Task<CentralOrderItems?> FindAsync(Guid payer,Guid order,CancellationToken ct=default)
    {
        if(payer==Guid.Empty || order==Guid.Empty) return null;
        var row=await Orders(payer).SingleOrDefaultAsync(x=>x.Id==order,ct);
        return row?.Public();
    }

    public async Task<CentralOrderPage?> ListAsync(Guid payer,int limit,string? cursor,CancellationToken ct=default)
    {
        if(payer==Guid.Empty || limit is <1 or >100) return null;
        var q=Orders(payer);
        if(cursor is not null)
        {
            if(!Guid.TryParseExact(cursor,"N",out var id) || id==Guid.Empty)return null;
            var mark=await q.Where(x=>x.Id==id).Select(x=>new {x.PurchasedUtc,x.Id}).SingleOrDefaultAsync(ct);
            if(mark is null)return null;
            q=q.Where(x=>x.PurchasedUtc<mark.PurchasedUtc || (x.PurchasedUtc==mark.PurchasedUtc && x.Id.CompareTo(mark.Id)<0));
        }
        var rows=await q.OrderByDescending(x=>x.PurchasedUtc).ThenByDescending(x=>x.Id).Take(limit+1).ToListAsync(ct);
        return new(rows.Take(limit).Select(x=>x.Public()).ToArray(),rows.Count>limit ? rows[limit-1].Id.ToString("N") : null);
    }

    private IQueryable<OrderRow> Orders(Guid payer) =>
        from purchase in db.Set<Purchase>().AsNoTracking()
        join book in db.Bookings.AsNoTracking() on purchase.BookingId equals book.Id
        join payment in db.Set<PurchasePayment>().AsNoTracking() on purchase.Id equals payment.PurchaseId
        where purchase.PayerId==payer && payment.RequestedById==payer && !payment.IsOnsiteIncrease && book.BranchId==purchase.BranchId
        select new OrderRow
        {
            Id=purchase.Id,ReservationId=book.Id,Kind=purchase.Kind,PurchasedUtc=purchase.PurchasedUtc,
            Book=book.State,Payment=payment.State,TotalRial=payment.TotalRial,WalletRial=payment.WalletRial,GatewayRial=payment.GatewayRial,
            IsDisputed=db.Set<PurchaseCase>().Any(c=>c.PurchaseId==purchase.Id && c.Kind==CaseKind.Dispute && c.State==ReviewState.Pending),
            IsFinalized=db.Set<PurchaseInvoice>().Any(i=>i.PurchaseId==purchase.Id && i.State==InvoiceState.Accepted && i.FinalizedAtUtc!=null)
        };

    private sealed record OrderRow
    {
        public Guid Id {get;init;}
        public Guid ReservationId {get;init;}
        public PurchaseKind Kind {get;init;}
        public DateTimeOffset PurchasedUtc {get;init;}
        public BookingState Book {get;init;}
        public PaymentState Payment {get;init;}
        public long TotalRial {get;init;}
        public long WalletRial {get;init;}
        public long GatewayRial {get;init;}
        public bool IsDisputed {get;init;}
        public bool IsFinalized {get;init;}
        public CentralOrderItems Public()=>new(Id,ReservationId,Kind==PurchaseKind.PrepaidCredit?"credit":"preorder",
            TotalRial,WalletRial,GatewayRial,
            Book is BookingState.Cancelled or BookingState.Expired || Payment is PaymentState.Declined or PaymentState.Reversed?"cancelled":
            IsDisputed?"disputed":IsFinalized || Book==BookingState.NoShow?"closed":
            Payment==PaymentState.Received && Book is (BookingState.Confirmed or BookingState.Arrived or BookingState.Transferred)
                ?"confirmed":"awaiting_payment");
    }
}