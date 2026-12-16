using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class AttributedAdsProbe
{
    internal static async Task Run()
    {
        var f=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>f.CreateDbContext([]);
        await using var target=Open();
        var sale=(await target.Database.SqlQueryRaw<Sale>("""
            SELECT TOP(1) o.Id AS EventId,o.OccurredUtc AS ClosedUtc,p.Id AS PurchaseId,p.BranchId,b.CityId,p.PayerId
            FROM dbo.OutboxEvents o JOIN dbo.Purchases p ON p.Id=TRY_CONVERT(uniqueidentifier,JSON_VALUE(o.PayloadJson,'$.PurchaseId'))
            JOIN dbo.Branches b ON b.Id=p.BranchId
            WHERE o.ContractName='order-finance-closed' AND o.ContractVersion=1 AND
              NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=p.Id AND c.Kind=2 AND c.State=0)
            ORDER BY o.OccurredUtc,o.Id
            """).ToListAsync()).Single();
        var t=sale.ClosedUtc;
        var place=new AdvertisingPlacement {Id=Guid.NewGuid(),CityId=sale.CityId,Code="qa-"+Guid.NewGuid().ToString("N"),Enabled=true};
        var price=new AdvertisingTariff {Id=Guid.NewGuid(),PlacementId=place.Id,Billing=AdvertisingBilling.Purchase,Revision=1,
            UnitPriceRial=1000,AttributionMinutes=30,EffectiveFromUtc=t.AddHours(-2)};
        var flight=new AdvertisingFlight {Id=Guid.NewGuid(),TariffId=price.Id,BranchId=sale.BranchId,StartsUtc=t.AddHours(-1),EndsUtc=t.AddHours(1),BudgetRial=1000,Enabled=true};
        var click=Event(null,t.AddMinutes(-15));
        var oldClick=Event(null,t.AddMinutes(-45));
        var expired=Event(sale.PurchaseId,t);
        var eligible1=Event(sale.PurchaseId,t);
        var eligible2=Event(sale.PurchaseId,t);
        var flag=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Advertising);
        flag.Enabled=true;flag.Revision++;flag.ChangedUtc=t.AddHours(-2);flag.ChangedByUserId=sale.PayerId;
        target.AddRange(place,price,flight,click,oldClick,expired,eligible1,eligible2);await target.SaveChangesAsync();

        await using(var mark=Open())
            Equal(SyntheticAdBillOutcome.RecordedWithoutCharge,(await new SyntheticAttributedAdvertisingWriter(mark).RecordClickAsync(click.Id,true)).Outcome);
        await using(var markOld=Open())
            Equal(SyntheticAdBillOutcome.RecordedWithoutCharge,(await new SyntheticAttributedAdvertisingWriter(markOld).RecordClickAsync(oldClick.Id,true)).Outcome);
        await using(var late=Open())
            Equal(SyntheticAdBillOutcome.Unverified,(await new SyntheticAttributedAdvertisingWriter(late).RecordSaleAsync(expired.Id,oldClick.Id,sale.EventId)).Outcome);
        await using(var noReceipt=Open())
            Equal(SyntheticAdBillOutcome.Unverified,(await new SyntheticAttributedAdvertisingWriter(noReceipt).RecordSaleAsync(expired.Id,click.Id,Guid.NewGuid())).Outcome);
        await using var a=Open();await using var b=Open();
        var decisions=await Task.WhenAll(new SyntheticAttributedAdvertisingWriter(a).RecordSaleAsync(eligible1.Id,click.Id,sale.EventId),
            new SyntheticAttributedAdvertisingWriter(b).RecordSaleAsync(eligible2.Id,click.Id,sale.EventId));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticAdBillOutcome.Charged));
        Equal(1,decisions.Count(x=>x.Outcome==SyntheticAdBillOutcome.Replay));
        Equal(1,await target.Set<AdvertisingEvent>().CountAsync(e=>e.FlightId==flight.Id&&e.BillableRial>0));
        Equal(1000L,(await target.Set<AdvertisingFlight>().AsNoTracking().SingleAsync(x=>x.Id==flight.Id)).SpentRial);
        flag.Enabled=false;flag.Revision++;flag.ChangedUtc=t.AddMinutes(1);await target.SaveChangesAsync();
        Console.WriteLine("PASS: verified click and finalized sale matched, old/missing attribution rejected, two claims for one purchase resulted in one synthetic CPA cost.");

        AdvertisingEvent Event(Guid? purchase,DateTimeOffset time)=>new()
        {Id=Guid.NewGuid(),FlightId=flight.Id,PurchaseId=purchase,EventKey="qa:"+Guid.NewGuid().ToString("N"),
            Validation=AdvertisingValidation.Pending,SeenUtc=time};
    }

    private sealed class Sale
    {
        public Guid EventId {get;set;} public DateTimeOffset ClosedUtc {get;set;} public Guid PurchaseId {get;set;}
        public Guid BranchId {get;set;} public Guid CityId {get;set;} public Guid PayerId {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

