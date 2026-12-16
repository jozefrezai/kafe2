using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class Phase08ExactAdsProbe
{
    internal static async Task Run()
    {
        var f = new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open() => f.CreateDbContext([]);
        await using var db = Open();
        var branches = await db.Database.SqlQueryRaw<Scope>(
            "SELECT Id AS BranchId,CityId FROM dbo.Branches ORDER BY CityId,Id").ToListAsync();
        if (branches.Select(b => b.CityId).Distinct().Count() != 2)
            throw new InvalidOperationException("Run the isolated, populated two-city acceptance scenario.");
        var impressionsCity = branches.First();
        var clicksCity = branches.First(b => b.CityId != impressionsCity.CityId);
        var owner = (await db.Database.SqlQueryRaw<Guid>(
            "SELECT TOP(1) Id AS [Value] FROM dbo.AspNetUsers ORDER BY Id").ToListAsync()).Single();
        var t = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
        var flag = await db.FeatureActivations.SingleAsync(x => x.Feature == GrowthFeature.Advertising);
        flag.Enabled = true; flag.ChangedUtc = t.AddHours(-2); flag.ChangedByUserId = owner; flag.Revision++;
        var cpm = Campaign(impressionsCity, AdvertisingBilling.ImpressionsPerThousand, 1_000_000, 2_000_000);
        var cpc = Campaign(clicksCity, AdvertisingBilling.Click, 20_000, 40_000);
        var firstUnit = Event(cpm, t); var secondUnit = Event(cpm, t.AddSeconds(5));
        var clickOne = Event(cpc, t); var clickTwo = Event(cpc, t.AddMinutes(2));
        var rejected = Event(cpc, t);
        var endBoundary = Event(cpc, t.AddHours(1));
        var wrongWindow = Event(cpm, t.AddHours(1));
        var tooMany = Event(cpc, t.AddMinutes(3));
        db.AddRange(firstUnit, secondUnit, clickOne, clickTwo, rejected, endBoundary, wrongWindow, tooMany);
        PreseedViews(999, t.AddSeconds(-1));
        await db.SaveChangesAsync();

        Equal(SyntheticAdBillOutcome.OutsideWindow, (await Bill(endBoundary)).Outcome);
        Equal(SyntheticAdBillOutcome.OutsideWindow, (await Bill(wrongWindow)).Outcome);
        Equal(SyntheticAdBillOutcome.Unverified, (await Bill(rejected, false)).Outcome);
        Equal(new SyntheticAdBillResult(SyntheticAdBillOutcome.Charged, 1_000_000), await Bill(firstUnit));
        PreseedViews(999, t.AddSeconds(2));
        await db.SaveChangesAsync();
        Equal(new SyntheticAdBillResult(SyntheticAdBillOutcome.Charged, 1_000_000), await Bill(secondUnit));

        var replays = await Task.WhenAll(Bill(clickOne), Bill(clickOne));
        Equal(1,replays.Count(x=>x.Outcome==SyntheticAdBillOutcome.Charged && x.Rial==20_000));
        Equal(1,replays.Count(x=>x.Outcome==SyntheticAdBillOutcome.Replay && x.Rial==20_000));
        Equal(new SyntheticAdBillResult(SyntheticAdBillOutcome.Charged,20_000), await Bill(clickTwo));
        Equal(SyntheticAdBillOutcome.Budget, (await Bill(tooMany)).Outcome);

        await using var report=Open();
        await Match(cpm.Id,2_000,2_000_000);
        await Match(cpc.Id,2,40_000);
        Equal(0L,await report.Set<AdvertisingEvent>().AsNoTracking()
            .Where(x=>x.Id==rejected.Id||x.Id==endBoundary.Id||x.Id==wrongWindow.Id||x.Id==tooMany.Id).SumAsync(x=>x.BillableRial));
        var loadA=Campaign(impressionsCity,AdvertisingBilling.Click,20_000,480_000);
        var loadB=Campaign(clicksCity,AdvertisingBilling.Click,20_000,480_000);
        var writes=Enumerable.Range(0,48).Select(i=>Event(i%2==0?loadA:loadB,t.AddMinutes(2))).ToArray();
        db.AddRange(writes);
        await db.SaveChangesAsync();
        var writeTimings=new List<double>();
        var timer=System.Diagnostics.Stopwatch.StartNew();
        foreach(var group in writes.Chunk(6))
        {
            var results=await Task.WhenAll(group.Select(async item=>{
                var watch=System.Diagnostics.Stopwatch.StartNew();
                var result=await Bill(item);
                watch.Stop();
                Equal(new SyntheticAdBillResult(SyntheticAdBillOutcome.Charged,20_000),result);
                return watch.Elapsed.TotalMilliseconds;
            }));
            writeTimings.AddRange(results);
        }
        timer.Stop();
        writeTimings.Sort();
        await Match(loadA.Id,24,480_000);
        await Match(loadB.Id,24,480_000);
        Console.WriteLine(FormattableString.Invariant($"Validated ad event writes: n=48 concurrency=6 errors=0 p50={writeTimings[23]:F2}ms p95={writeTimings[45]:F2}ms elapsed={timer.Elapsed.TotalMilliseconds:F2}ms. No production provider or balance."));
        flag.Enabled=false; flag.ChangedUtc=t.AddHours(2); flag.Revision++;
        await db.SaveChangesAsync();
        Console.WriteLine("PASS: verified exact CPM 2000000 rial and CPC 40000 rial in two separate city fixtures; totals match billed event rows. Invalid, out-of-window and over-budget events cost zero; replay cannot charge twice.");

        AdvertisingFlight Campaign(Scope scope, AdvertisingBilling mode, long rate, long budget)
        {
            var place=new AdvertisingPlacement { Id=Guid.NewGuid(),CityId=scope.CityId,Code="p08-"+Guid.NewGuid().ToString("N"),Enabled=true };
            var tariff=new AdvertisingTariff { Id=Guid.NewGuid(),PlacementId=place.Id,Billing=mode,Revision=1,UnitPriceRial=rate,AttributionMinutes=60,EffectiveFromUtc=t.AddHours(-2) };
            var flight=new AdvertisingFlight { Id=Guid.NewGuid(),TariffId=tariff.Id,BranchId=scope.BranchId,StartsUtc=t.AddHours(-1),EndsUtc=t.AddHours(1),BudgetRial=budget,Enabled=true };
            db.AddRange(place,tariff,flight);
            return flight;
        }
        void PreseedViews(int count, DateTimeOffset at)
        {
            for(var i=0;i<count;i++)
            {
                var evt=Event(cpm,at);
                evt.Validation=AdvertisingValidation.Valid;
                db.Add(evt);
            }
        }
        static AdvertisingEvent Event(AdvertisingFlight flight, DateTimeOffset at) => new()
        {
            Id=Guid.NewGuid(),FlightId=flight.Id,EventKey="p08-"+Guid.NewGuid().ToString("N"),
            Validation=AdvertisingValidation.Pending,SeenUtc=at
        };
        async Task<SyntheticAdBillResult> Bill(AdvertisingEvent item,bool verified=true)
        {
            await using var writer=Open();
            return await new SyntheticAdvertisingBillWriter(writer).RecordValidatedAsync(item.Id,verified);
        }
        async Task Match(Guid id,int count,long expected)
        {
            var events=report.Set<AdvertisingEvent>().AsNoTracking().Where(x=>x.FlightId==id&&x.Validation==AdvertisingValidation.Valid);
            Equal(count,await events.CountAsync());
            Equal(expected,await events.SumAsync(x=>x.BillableRial));
            Equal(expected,await report.Set<AdvertisingFlight>().AsNoTracking().Where(x=>x.Id==id).Select(x=>x.SpentRial).SingleAsync());
        }
    }
    private sealed class Scope { public Guid BranchId {get;set;} public Guid CityId {get;set;} }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}; got {actual}");
    }
}
