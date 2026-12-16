using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record CentralReservation(Guid Id,Guid BranchId,Guid OfferId,DateTime StartsUtc,int Party,string Status,DateTime? HoldExpiresAt);
public sealed record CentralPayment(Guid Id,Guid OrderId,long AmountRial,string Status,string? RedirectUrl=null);
public sealed record CentralPaymentTarget(Guid Id,long GatewayRial);

public sealed class CentralReservationPaymentReader(KafeDbContext db,TimeProvider clock)
{
    public async Task<CentralReservation?> ReservationAsync(Guid customer,Guid id,CancellationToken ct)
    {
        if(customer==Guid.Empty||id==Guid.Empty)return null;
        var directOffer=(await db.Database.SqlQuery<Guid>($"""
            SELECT OfferId AS [Value] FROM v3.CentralDirectReservationHolds WHERE BookingId={id} AND CustomerId={customer}
            """).ToListAsync(ct)).SingleOrDefault();
        var x=await (from b in db.Bookings.AsNoTracking()
            join o in db.Set<Purchase>().AsNoTracking() on b.Id equals o.BookingId into orders
            from o in orders.DefaultIfEmpty()
            where b.Id==id&&b.CustomerId==customer && (o!=null?b.BranchId==o.BranchId:directOffer!=Guid.Empty)
            select new {b.Id,b.BranchId,OfferId=o==null?directOffer:o.OfferId,b.StartsUtc,b.PartySize,b.State,b.HoldExpiresUtc,
                Closed=o!=null && db.Set<PurchaseInvoice>().Any(i=>i.PurchaseId==o.Id && i.State==InvoiceState.Accepted && i.FinalizedAtUtc!=null)}
            ).SingleOrDefaultAsync(ct);
        if(x is null)return null;
        var status=x.State switch
        {
            BookingState.Held when x.HoldExpiresUtc>clock.GetUtcNow()=>"held",
            BookingState.Held or BookingState.Expired=>"expired",
            BookingState.Confirmed=>"confirmed",
            BookingState.Arrived when x.Closed=>"completed",
            BookingState.Arrived=>"arrived",
            BookingState.NoShow=>"no_show",
            _=>"cancelled"
        };
        return new(x.Id,x.BranchId,x.OfferId,x.StartsUtc.UtcDateTime,x.PartySize,status,
            status=="held"?x.HoldExpiresUtc?.UtcDateTime:null);
    }

    private IQueryable<PaymentRow> Owned(Guid payer) =>
        from p in db.Set<PurchasePayment>().AsNoTracking()
        join o in db.Set<Purchase>().AsNoTracking() on p.PurchaseId equals o.Id
        join b in db.Bookings.AsNoTracking() on o.BookingId equals b.Id
        where o.PayerId==payer && p.RequestedById==payer && b.BranchId==o.BranchId && !p.IsOnsiteIncrease
        select new PaymentRow {Id=p.Id,OrderId=o.Id,HoldExpiresUtc=b.HoldExpiresUtc,Payment=p.State,Booking=b.State,GatewayRial=p.GatewayRial};

    public Task<CentralPaymentTarget?> InitialPaymentAsync(Guid payer,Guid order,CancellationToken ct) =>
        Owned(payer).Where(x=>x.OrderId==order).Select(x=>new CentralPaymentTarget(x.Id,x.GatewayRial)).SingleOrDefaultAsync(ct);

    public async Task<CentralPayment?> PaymentAsync(Guid payer,Guid id,CancellationToken ct)
    {
        if(payer==Guid.Empty||id==Guid.Empty)return null;
        var p=await Owned(payer).SingleOrDefaultAsync(x=>x.Id==id,ct);
        if(p is null)return null;
        // A receipt still being reconciled is not a confirmed customer payment.
        var status=p.Payment switch
        {
            PaymentState.Uncertain=>"unknown",
            PaymentState.Declined or PaymentState.Reversed=>"declined",
            PaymentState.Received when p.Booking is BookingState.Confirmed or BookingState.Arrived or BookingState.Transferred=>"confirmed",
            PaymentState.Verifying or PaymentState.Received=>"processing",
            _ when p.Booking==BookingState.Expired || (p.Booking==BookingState.Held && p.HoldExpiresUtc<=clock.GetUtcNow())=>"expired",
            _=>"awaiting"
        };
        return new(p.Id,p.OrderId,p.GatewayRial,status);
    }

    private sealed class PaymentRow
    {
        public Guid Id {get;init;}
        public Guid OrderId {get;init;}
        public DateTimeOffset? HoldExpiresUtc {get;init;}
        public PaymentState Payment {get;init;}
        public BookingState Booking {get;init;}
        public long GatewayRial {get;init;}
    }
}