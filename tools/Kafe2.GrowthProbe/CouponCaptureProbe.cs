using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class CouponCaptureProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        KafeDbContext V1()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        var order=(await target.Database.SqlQueryRaw<Order>("""
            SELECT TOP(1) p.Id AS PurchaseId,p.PayerId AS CustomerId,p.BranchId,br.CityId,b.HoldExpiresUtc AS ExpiresUtc,
              f.Id AS PaymentId,p.PayableRial
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
            JOIN dbo.Branches br ON br.Id=p.BranchId JOIN dbo.PurchasePayments f ON f.PurchaseId=p.Id
            WHERE b.State=1 AND b.HoldExpiresUtc IS NOT NULL AND p.PayableRial>2000 AND f.State=1 AND f.WalletRial=0
               AND f.IsOnsiteIncrease=0 AND NOT EXISTS(SELECT 1 FROM dbo.GatewayAttempts a WHERE a.PaymentId=f.Id)
               AND NOT EXISTS(SELECT 1 FROM v2.OptionalServiceSelections s WHERE s.PurchaseId=p.Id)
            ORDER BY b.HoldExpiresUtc,p.Id
            """).ToListAsync()).Single();
        var now=order.ExpiresUtc.AddMinutes(-3);
        var clock=new Clock(now);
        var campaign=new CouponCampaign {Id=Guid.NewGuid(),CityId=order.CityId,Code=Guid.NewGuid().ToString("N"),
            StartsUtc=now.AddHours(-1),EndsUtc=now.AddHours(1),FixedDiscountRial=1000,PlatformFundingBasisPoints=6000,
            BranchFundingBasisPoints=4000,TotalLimit=1,PerCustomerLimit=1,BudgetRial=1000,Enabled=true};
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Coupons);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=now.AddMinutes(-1);flag.ChangedByUserId=order.CustomerId;
        target.Add(campaign);await target.SaveChangesAsync();

        Guid hold;
        await using(var reserve=Open())
        {
            var result=await new SyntheticCouponHoldWriter(reserve,clock).ReserveAsync(campaign.Id,order.PurchaseId,order.CustomerId,Guid.NewGuid());
            Equal(SyntheticCouponOutcome.Held,result.Outcome);
            Equal(order.PayableRial-1000,result.Quote!.Value.CustomerRial);
            hold=result.ReservationId!.Value;
        }
        await using(var unverified=Open())
            Equal(SyntheticCouponOutcome.AwaitPaymentStatus,(await new SyntheticCouponCaptureWriter(unverified,clock)
                .CaptureAsync(hold,Guid.NewGuid())).Outcome);
        await using var basis=V1();
        var payment=await basis.Set<PurchasePayment>().FindAsync(order.PaymentId)??throw new InvalidOperationException();
        // Synthetic V2 checkout projection; the production V1 payment path is not invoked or changed.
        payment.TotalRial-=1000;
        payment.GatewayRial=payment.TotalRial;
        payment.State=PaymentState.Verifying;
        var attempt=new GatewayAttempt {Id=Guid.NewGuid(),PaymentId=payment.Id,ProviderCode="fixture-coupon",State=PaymentState.Verifying,
            RequestReference=Guid.NewGuid().ToString("N"),StartedUtc=now};
        basis.Add(attempt);await basis.SaveChangesAsync();
        var paid=new Clock(now.AddMinutes(1));
        await using(var intake=V1())
        {
            var trusted=new TrustedGatewayConfiguration("fixture-coupon","synthetic-cafe",GatewayMoneyUnit.Rial);
            var proof=new VerifiedBankReply("fixture-coupon",attempt.RequestReference,trusted.MerchantPublicId,
                BankReplyKind.Received,new(payment.TotalRial,GatewayMoneyUnit.Rial),"fake-"+Guid.NewGuid().ToString("N"));
            Equal(ReceiptWriteOutcome.ReceiptedOnce,await new GatewayReceiptWriter(intake,paid).ApplyInquiryAsync(attempt.Id,trusted,proof));
        }
        // Balanced synthetic funding evidence. Coupon capture must not create another financial posting.
        payment.State=PaymentState.Received;
        var incoming=await basis.Set<LedgerAccount>().SingleAsync(a=>a.Kind==LedgerAccountKind.GatewayClearing);
        var escrow=await basis.Set<LedgerAccount>().SingleAsync(a=>a.Kind==LedgerAccountKind.OrderPrepayment);
        var journal=new LedgerDocument {Id=Guid.NewGuid(),EventKey=$"checkout:initial:{payment.Id:N}",PurchaseId=order.PurchaseId,CreatedUtc=paid.GetUtcNow()};
        basis.AddRange(journal,new LedgerEntry{DocumentId=journal.Id,LineNumber=1,AccountId=incoming.Id,Side=EntrySide.Debit,AmountRial=payment.TotalRial},
            new LedgerEntry{DocumentId=journal.Id,LineNumber=2,AccountId=escrow.Id,Side=EntrySide.Credit,AmountRial=payment.TotalRial});
        await basis.SaveChangesAsync();

        await using var x=Open();await using var y=Open();
        var outcomes=await Task.WhenAll(new SyntheticCouponCaptureWriter(x,paid).CaptureAsync(hold,attempt.Id),
            new SyntheticCouponCaptureWriter(y,paid).CaptureAsync(hold,attempt.Id));
        Equal(1,outcomes.Count(z=>z.Outcome==SyntheticCouponOutcome.Captured));
        Equal(1,outcomes.Count(z=>z.Outcome==SyntheticCouponOutcome.Replayed));
        var state=await target.Set<CouponCampaign>().AsNoTracking().SingleAsync(c=>c.Id==campaign.Id);
        Equal(1,state.UsedCount);Equal(0,state.ReservedCount);Equal(1000L,state.SpentRial);Equal(0L,state.HeldBudgetRial);
        Equal(1,await basis.Set<LedgerDocument>().CountAsync(d=>d.EventKey==journal.EventKey));
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=paid.GetUtcNow();await target.SaveChangesAsync();
        Console.WriteLine("PASS: verified exact synthetic net payment captured coupon capacity and sponsor budget once; receipt pending rejected; no duplicate journal.");
    }
    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Order
    {
        public Guid PurchaseId {get;set;} public Guid CustomerId {get;set;} public Guid BranchId {get;set;}
        public Guid CityId {get;set;} public DateTimeOffset ExpiresUtc {get;set;} public Guid PaymentId {get;set;} public long PayableRial {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

