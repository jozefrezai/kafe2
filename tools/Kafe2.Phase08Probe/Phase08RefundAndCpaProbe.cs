using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

internal static class Phase08RefundAndCpaProbe
{
    internal static async Task Correct(GiftCredit gift,Guid closing,DateTimeOffset t)
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Growth()=>f.CreateDbContext([]);
        await using var target=Growth();
        KafeDbContext Core()=>new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(target.Database.GetConnectionString()).Options);
        await using var seed=Core();
        var purchase=gift.PurchaseId??throw new InvalidOperationException("Gift needs a purchase");
        var payment=await seed.Set<PurchasePayment>().AsNoTracking().SingleAsync(p=>p.PurchaseId==purchase&&!p.IsOnsiteIncrease&&p.State==PaymentState.Received);
        if(payment.GatewayRial!=10_000_000)throw new InvalidOperationException("Unexpected original funding amount");
        var expense=await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.RefundExpense);
        if(expense is null)seed.Add(expense=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.RefundExpense});
        var wallet=await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x=>x.Kind==LedgerAccountKind.CustomerWallet&&x.CustomerId==gift.BeneficiaryId);
        if(wallet is null)seed.Add(wallet=new LedgerAccount {Id=Guid.NewGuid(),Kind=LedgerAccountKind.CustomerWallet,CustomerId=gift.BeneficiaryId});
        var actual=new LedgerDocument {Id=Guid.NewGuid(),PurchaseId=purchase,AdjustsDocumentId=closing,EventKey=$"fixture:phase08:refund:{purchase:N}",CreatedUtc=t};
        const long refund=5_000_000;
        seed.AddRange(actual,new LedgerEntry{DocumentId=actual.Id,LineNumber=1,AccountId=expense.Id,Side=EntrySide.Debit,AmountRial=refund},
            new LedgerEntry{DocumentId=actual.Id,LineNumber=2,AccountId=wallet.Id,Side=EntrySide.Credit,AmountRial=refund},
            new PaymentRefund {Id=Guid.NewGuid(),PaymentId=payment.Id,DocumentId=actual.Id,Source=FundingSource.Gateway,
                BeneficiaryWalletId=wallet.Id,EventKey=actual.EventKey,AmountRial=refund});
        await seed.SaveChangesAsync();
        var paid=(await new CustomerWalletReader(seed).ReadAsync(gift.BeneficiaryId))!.BalanceRial;
        var docs=await seed.Set<LedgerDocument>().CountAsync();
        Equal(SyntheticGiftCorrectionOutcome.Unverified,(await Reconcile(Guid.NewGuid())).Outcome);
        var both=await Task.WhenAll(Reconcile(actual.Id),Reconcile(actual.Id));
        Equal(1,both.Count(x=>x.Outcome==SyntheticGiftCorrectionOutcome.Corrected&&x.ReversedRial==100_000));
        Equal(1,both.Count(x=>x.Outcome==SyntheticGiftCorrectionOutcome.Replayed&&x.ReversedRial==100_000));
        var after=await target.Set<GiftCredit>().AsNoTracking().SingleAsync(x=>x.Id==gift.Id);
        Equal(200_000L,after.IssuedRial); Equal(100_000L,after.AvailableRial);
        Equal(1,await target.Set<GiftCreditMovement>().CountAsync(x=>x.CreditId==gift.Id&&x.Kind==GiftMovementKind.Revoke&&x.AmountRial==100_000));
        await using var proof=Core();
        Equal(paid,(await new CustomerWalletReader(proof).ReadAsync(gift.BeneficiaryId))!.BalanceRial);
        Equal(docs,await proof.Set<LedgerDocument>().CountAsync());
        Console.WriteLine("PASS: verified half refund reversed exactly 100000 rial of the promotional gift once; original issued credit and already-posted paid wallet balance unchanged.");
        async Task<SyntheticGiftCorrectionResult> Reconcile(Guid doc)
        {await using var w=Growth();return await new SyntheticGiftAwardCorrectionWriter(w,new Clock(t)).ReconcileAsync(gift.Id,doc);}
    }

    internal static async Task Advertise(Guid cancelledBooking, Guid goodOutbox, Guid goodPurchase, Guid branch, DateTimeOffset closed, Guid actor)
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Growth()=>f.CreateDbContext([]);
        await using var db=Growth();
        var bad=await db.Database.SqlQuery<Cancelled>($"""
            SELECT p.Id AS PurchaseId,b.BranchId,o.Id AS EventId,o.OccurredUtc AS At
            FROM dbo.Bookings b JOIN dbo.Purchases p ON p.BookingId=b.Id
            JOIN dbo.OutboxEvents o ON TRY_CONVERT(uniqueidentifier,JSON_VALUE(o.PayloadJson,'$.BookingId'))=b.Id
            WHERE b.Id={cancelledBooking} AND EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=1)
               AND o.ContractName='reservation-terminal'
            """).SingleAsync();
        Equal(branch,bad.BranchId);
        var city=await db.Database.SqlQuery<Guid>($"SELECT CityId AS [Value] FROM dbo.Branches WHERE Id={branch}").SingleAsync();
        var from=(bad.At<closed?bad.At:closed).AddHours(-1);
        var to=(bad.At>closed?bad.At:closed).AddHours(1);
        var flag=await db.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Advertising);
        flag.Enabled=true; flag.Revision++; flag.ChangedUtc=from; flag.ChangedByUserId=actor;
        var place=new AdvertisingPlacement {Id=Guid.NewGuid(),CityId=city,Code="p08-cpa-"+Guid.NewGuid().ToString("N"),Enabled=true};
        var tariff=new AdvertisingTariff {Id=Guid.NewGuid(),PlacementId=place.Id,Billing=AdvertisingBilling.Purchase,Revision=1,UnitPriceRial=10_000,AttributionMinutes=30,EffectiveFromUtc=from};
        var flight=new AdvertisingFlight {Id=Guid.NewGuid(),TariffId=tariff.Id,BranchId=branch,StartsUtc=from,EndsUtc=to,BudgetRial=20_000,Enabled=true};
        var clickAtCancel=Event(null,bad.At.AddMinutes(-1));
        var clickAtSale=Event(null,closed.AddMinutes(-1));
        var fromCancellation=Event(bad.PurchaseId,bad.At);
        var borrowedClose=Event(bad.PurchaseId,closed);
        var completed=Event(goodPurchase,closed);
        var repeated=Event(goodPurchase,closed);
        db.AddRange(place,tariff,flight,clickAtCancel,clickAtSale,fromCancellation,borrowedClose,completed,repeated);
        await db.SaveChangesAsync();
        Equal(SyntheticAdBillOutcome.RecordedWithoutCharge,(await Click(clickAtCancel.Id)).Outcome);
        Equal(SyntheticAdBillOutcome.RecordedWithoutCharge,(await Click(clickAtSale.Id)).Outcome);
        Equal(SyntheticAdBillOutcome.Unverified,(await Claim(fromCancellation.Id,clickAtCancel.Id,bad.EventId)).Outcome);
        Equal(SyntheticAdBillOutcome.Unverified,(await Claim(borrowedClose.Id,clickAtSale.Id,goodOutbox)).Outcome);
        Equal(0L,await db.Set<AdvertisingFlight>().AsNoTracking().Where(x=>x.Id==flight.Id).Select(x=>x.SpentRial).SingleAsync());
        var costs=await Task.WhenAll(Claim(completed.Id,clickAtSale.Id,goodOutbox),Claim(repeated.Id,clickAtSale.Id,goodOutbox));
        Equal(1,costs.Count(x=>x.Outcome==SyntheticAdBillOutcome.Charged&&x.Rial==10_000));
        Equal(1,costs.Count(x=>x.Outcome==SyntheticAdBillOutcome.Replay&&x.Rial==10_000));
        Equal(0L,await db.Set<AdvertisingEvent>().AsNoTracking().Where(x=>x.FlightId==flight.Id&&x.PurchaseId==bad.PurchaseId).SumAsync(x=>x.BillableRial));
        Equal(10_000L,await db.Set<AdvertisingFlight>().AsNoTracking().Where(x=>x.Id==flight.Id).Select(x=>x.SpentRial).SingleAsync());
        Console.WriteLine("PASS: actual cancelled fixture booking with two otherwise eligible clicks incurred zero CPA, even using a different accepted sale from the same cafe. Real finalized fixture sale charged only once.");
        AdvertisingEvent Event(Guid? purchase,DateTimeOffset t)=>new(){Id=Guid.NewGuid(),FlightId=flight.Id,PurchaseId=purchase,
            EventKey=$"p08:{Guid.NewGuid():N}",SeenUtc=t,Validation=AdvertisingValidation.Pending};
        async Task<SyntheticAdBillResult> Click(Guid id){await using var w=Growth();return await new SyntheticAttributedAdvertisingWriter(w).RecordClickAsync(id,true);}
        async Task<SyntheticAdBillResult> Claim(Guid id,Guid click,Guid o){await using var w=Growth();return await new SyntheticAttributedAdvertisingWriter(w).RecordSaleAsync(id,click,o);}
    }
    private sealed class Cancelled
    {public Guid PurchaseId{get;set;} public Guid BranchId{get;set;} public Guid EventId{get;set;} public DateTimeOffset At{get;set;}}
    private sealed class Clock(DateTimeOffset t):TimeProvider {public override DateTimeOffset GetUtcNow()=>t;}
    private static void Equal<T>(T was,T actual){if(!EqualityComparer<T>.Default.Equals(was,actual))throw new InvalidOperationException($"Expected {was}; got {actual}");}
}
