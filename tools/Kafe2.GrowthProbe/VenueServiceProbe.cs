using Kafe2.Infrastructure.Growth;
using Microsoft.EntityFrameworkCore;

internal static class VenueServiceProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var target=Open();
        var purchase=(await target.Database.SqlQueryRaw<Order>("""
            SELECT TOP(1) p.Id AS PurchaseId,p.PayerId AS CustomerId,p.BranchId,b.HoldExpiresUtc AS ExpiresUtc
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
            WHERE b.State=1 AND b.HoldExpiresUtc IS NOT NULL AND b.StartsUtc>b.HoldExpiresUtc
            ORDER BY b.HoldExpiresUtc,p.Id
            """).ToListAsync()).Single();
        var stamp=purchase.ExpiresUtc.AddMinutes(-3);
        var clock=new Clock(stamp);
        var service=new OptionalVenueService {Id=Guid.NewGuid(),BranchId=purchase.BranchId,
            Code="qa-"+Guid.NewGuid().ToString("N"),Name="Synthetic service",Enabled=true};
        var price=new OptionalServiceTerms {Id=Guid.NewGuid(),ServiceId=service.Id,Revision=1,PriceRial=2345,
            MinimumLeadMinutes=1,CapacityPerWindow=1,EffectiveFromUtc=stamp.AddDays(-1)};
        var feature=await target.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.OptionalServices);
        feature.Enabled=true;feature.Revision++;feature.ChangedUtc=stamp.AddMinutes(-1);feature.ChangedByUserId=purchase.CustomerId;
        target.AddRange(service,price);await target.SaveChangesAsync();

        await using(var invalid=Open())
            Equal(SyntheticVenueServiceOutcome.Ineligible,(await new SyntheticVenueServiceWriter(invalid,clock)
                .SelectAsync(purchase.PurchaseId,service.Id,purchase.CustomerId,Guid.NewGuid(),false,1,2345,1)).Outcome);
        await using(var stale=Open())
            Equal(SyntheticVenueServiceOutcome.QuoteChanged,(await new SyntheticVenueServiceWriter(stale,clock)
                .SelectAsync(purchase.PurchaseId,service.Id,purchase.CustomerId,Guid.NewGuid(),true,1,1000,1)).Outcome);
        var requests=new[]{Guid.NewGuid(),Guid.NewGuid()};
        await using var a=Open();await using var b=Open();
        var results=await Task.WhenAll(new SyntheticVenueServiceWriter(a,clock).SelectAsync(purchase.PurchaseId,service.Id,purchase.CustomerId,requests[0],true,1,2345,1),
            new SyntheticVenueServiceWriter(b,clock).SelectAsync(purchase.PurchaseId,service.Id,purchase.CustomerId,requests[1],true,1,2345,1));
        Equal(1,results.Count(r=>r.Outcome==SyntheticVenueServiceOutcome.Selected));
        Equal(1,results.Count(r=>r.Outcome==SyntheticVenueServiceOutcome.Capacity));
        var index=Array.FindIndex(results,x=>x.Outcome==SyntheticVenueServiceOutcome.Selected);
        await using(var replay=Open())
            Equal(SyntheticVenueServiceOutcome.Replayed,(await new SyntheticVenueServiceWriter(replay,clock)
                .SelectAsync(purchase.PurchaseId,service.Id,purchase.CustomerId,requests[index],true,1,2345,1)).Outcome);
        var selected=await target.Set<OptionalServiceSelection>().AsNoTracking().SingleAsync(s=>s.ServiceId==service.Id);
        Equal(2345L,selected.UnitPriceRial);
        Equal(requests[index],selected.ConsentRequestId);
        feature.Enabled=false;feature.ChangedUtc=stamp.AddMinutes(1);feature.Revision++;await target.SaveChangesAsync();
        Console.WriteLine("PASS: missing consent and stale price rejected; last service selected once with exact frozen price; replay kept the consent record.");
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow()=>now; }
    private sealed class Order
    {
        public Guid PurchaseId {get;set;} public Guid CustomerId {get;set;} public Guid BranchId {get;set;}
        public DateTimeOffset ExpiresUtc {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

