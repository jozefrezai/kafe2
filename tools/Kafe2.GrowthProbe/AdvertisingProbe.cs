using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class AdvertisingProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var db=Open();
        var branch=(await db.Database.SqlQueryRaw<Scope>("SELECT TOP(1) CityId,Id AS BranchId FROM dbo.Branches ORDER BY Id").ToListAsync()).Single();
        var owner=await db.Database.SqlQueryRaw<Guid>("SELECT TOP(1) Id AS [Value] FROM dbo.AspNetUsers ORDER BY Id").SingleAsync();
        var t=new DateTimeOffset(2026,12,14,9,0,0,TimeSpan.Zero);
        var flag=await db.FeatureActivations.SingleAsync(f=>f.Feature==GrowthFeature.Advertising);
        flag.Enabled=true;flag.ChangedByUserId=owner;flag.ChangedUtc=t.AddHours(-2);flag.Revision++;
        var place=new AdvertisingPlacement {Id=Guid.NewGuid(),CityId=branch.CityId,Code="qa-"+Guid.NewGuid().ToString("N"),Enabled=true};
        var price=Tariff(AdvertisingBilling.Click);
        var cpmPrice=Tariff(AdvertisingBilling.ImpressionsPerThousand);
        var clicks=Flight(price);
        var impressions=Flight(cpmPrice);
        var accepted=Event(clicks,"click-one");
        var second=Event(clicks,"click-two");
        var invalid=Event(clicks,"invalid");
        var show1=Event(impressions,"thousandth");
        var show2=Event(impressions,"thousand-and-one");
        db.AddRange(place,price,cpmPrice,clicks,impressions,accepted,second,invalid,show1,show2);
        foreach(var n in Enumerable.Range(1,999))
        {
            var previous=Event(impressions,"fixture-view-"+n);
            previous.Validation=AdvertisingValidation.Valid;
            db.Add(previous);
        }
        await db.SaveChangesAsync();

        await using(var first=Open())
            Equal(SyntheticAdBillOutcome.Unverified,(await new SyntheticAdvertisingBillWriter(first).RecordValidatedAsync(invalid.Id,false)).Outcome);
        await using var a=Open();await using var b=Open();
        var same=await Task.WhenAll(new SyntheticAdvertisingBillWriter(a).RecordValidatedAsync(accepted.Id,true),
            new SyntheticAdvertisingBillWriter(b).RecordValidatedAsync(accepted.Id,true));
        Equal(1,same.Count(x=>x.Outcome==SyntheticAdBillOutcome.Charged));
        Equal(1,same.Count(x=>x.Outcome==SyntheticAdBillOutcome.Replay));
        await using(var noBudget=Open())
            Equal(SyntheticAdBillOutcome.Budget,(await new SyntheticAdvertisingBillWriter(noBudget).RecordValidatedAsync(second.Id,true)).Outcome);
        await using(var threshold=Open())
            Equal(SyntheticAdBillOutcome.Charged,(await new SyntheticAdvertisingBillWriter(threshold).RecordValidatedAsync(show1.Id,true)).Outcome);
        await using(var beyond=Open())
            Equal(SyntheticAdBillOutcome.RecordedWithoutCharge,(await new SyntheticAdvertisingBillWriter(beyond).RecordValidatedAsync(show2.Id,true)).Outcome);
        Equal(1000L,(await db.Set<AdvertisingFlight>().AsNoTracking().SingleAsync(f=>f.Id==clicks.Id)).SpentRial);
        Equal(1000L,(await db.Set<AdvertisingFlight>().AsNoTracking().SingleAsync(f=>f.Id==impressions.Id)).SpentRial);
        Equal(0L,(await db.Set<AdvertisingEvent>().AsNoTracking().SingleAsync(x=>x.Id==invalid.Id)).BillableRial);
        flag.Enabled=false;flag.ChangedUtc=t.AddHours(1);flag.Revision++;
        await db.SaveChangesAsync();
        Console.WriteLine("PASS: duplicate click charged once; invalid click costs zero; campaign protects the budget; 1000th impression alone crosses the unit boundary.");

        AdvertisingTariff Tariff(AdvertisingBilling b)=>new() {Id=Guid.NewGuid(),PlacementId=place.Id,Billing=b,Revision=1,
            UnitPriceRial=1000,AttributionMinutes=60,EffectiveFromUtc=t.AddHours(-2)};
        AdvertisingFlight Flight(AdvertisingTariff p)=>new() {Id=Guid.NewGuid(),TariffId=p.Id,BranchId=branch.BranchId,
            StartsUtc=t.AddHours(-1),EndsUtc=t.AddHours(1),BudgetRial=1000,Enabled=true};
        AdvertisingEvent Event(AdvertisingFlight f,string key)=>new() {Id=Guid.NewGuid(),FlightId=f.Id,EventKey=key+"-"+Guid.NewGuid().ToString("N"),
            Validation=AdvertisingValidation.Pending,SeenUtc=t};
    }

    private sealed class Scope { public Guid CityId {get;set;} public Guid BranchId {get;set;} }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

