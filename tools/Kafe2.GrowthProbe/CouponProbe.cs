using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class CouponProbe
{
    internal static async Task Run()
    {
        var factory=new KafeGrowthDesignFactory();
        KafeGrowthDbContext Open()=>factory.CreateDbContext([]);
        await using var setup=Open();
        var candidates=await setup.Database.SqlQueryRaw<OpenOrder>("""
            SELECT p.Id AS PurchaseId,p.PayerId AS CustomerId,b.Id AS BookingId,br.CityId,b.HoldExpiresUtc AS ExpiresUtc
            FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId JOIN dbo.Branches br ON br.Id=p.BranchId
            WHERE b.State=1 AND b.HoldExpiresUtc IS NOT NULL AND p.PayableRial>=1000
                AND EXISTS (SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId=p.Id AND f.State=1)
                AND NOT EXISTS (SELECT 1 FROM dbo.PurchasePayments f WHERE f.PurchaseId=p.Id AND f.State<>1)
                AND NOT EXISTS (SELECT 1 FROM dbo.GatewayAttempts a JOIN dbo.PurchasePayments f ON f.Id=a.PaymentId WHERE f.PurchaseId=p.Id)
            ORDER BY b.HoldExpiresUtc,p.Id
            """).ToListAsync();
        var pair=candidates.GroupBy(p=>p.CityId).Select(g=>g.DistinctBy(x=>x.CustomerId).Take(2).ToArray()).First(x=>x.Length==2);
        var city=pair[0].CityId;
        var now=pair.Min(x=>x.ExpiresUtc).AddMinutes(-4);
        var clock=new FixtureClock(now);
        var campaign=new CouponCampaign {Id=Guid.NewGuid(),CityId=city,Code=Guid.NewGuid().ToString("N"),
            StartsUtc=now.AddHours(-1),EndsUtc=now.AddHours(1),FixedDiscountRial=1000,PlatformFundingBasisPoints=6000,
            BranchFundingBasisPoints=4000,TotalLimit=1,PerCustomerLimit=1,BudgetRial=1000,Enabled=true};
        var f=await setup.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Coupons);
        f.Enabled=true; f.Revision++; f.ChangedUtc=now.AddMinutes(-1); f.ChangedByUserId=pair[0].CustomerId;
        setup.Add(campaign); await setup.SaveChangesAsync();

        var requestIds=new[]{Guid.NewGuid(),Guid.NewGuid()};
        await using var a=Open();await using var b=Open();
        var both=await Task.WhenAll(new SyntheticCouponHoldWriter(a,clock).ReserveAsync(campaign.Id,pair[0].PurchaseId,pair[0].CustomerId,requestIds[0]),
            new SyntheticCouponHoldWriter(b,clock).ReserveAsync(campaign.Id,pair[1].PurchaseId,pair[1].CustomerId,requestIds[1]));
        Equal(1,both.Count(x=>x.Outcome==SyntheticCouponOutcome.Held));
        Equal(1,both.Count(x=>x.Outcome==SyntheticCouponOutcome.Capacity));
        var index=Array.FindIndex(both,x=>x.Outcome==SyntheticCouponOutcome.Held);
        var winner=pair[index];var reservation=both[index].ReservationId!.Value;
        Equal(600L,both[index].Quote!.Value.SiteRial);
        Equal(400L,both[index].Quote!.Value.BranchRial);
        await using(var again=Open())
            Equal(SyntheticCouponOutcome.Replayed,(await new SyntheticCouponHoldWriter(again,clock)
                .ReserveAsync(campaign.Id,winner.PurchaseId,winner.CustomerId,requestIds[index])).Outcome);
        await using(var pending=Open())
            Equal(SyntheticCouponOutcome.AwaitPaymentStatus,(await new SyntheticCouponHoldWriter(pending,clock)
                .ReleaseDeclinedAsync(reservation)).Outcome);
        var expires=new FixtureClock(winner.ExpiresUtc);
        await using(var old=new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>()
            .UseSqlServer(setup.Database.GetConnectionString()).Options))
            Equal(HoldExpiryOutcome.Expired,await new HoldExpiryWriter(old,expires).TryExpireAsync(winner.BookingId));
        await using(var release=Open())
            Equal(SyntheticCouponOutcome.Released,(await new SyntheticCouponHoldWriter(release,expires).ReleaseDeclinedAsync(reservation)).Outcome);
        await using(var duplicate=Open())
            Equal(SyntheticCouponOutcome.Replayed,(await new SyntheticCouponHoldWriter(duplicate,expires).ReleaseDeclinedAsync(reservation)).Outcome);
        await using var result=Open();
        var counters=await result.Set<CouponCampaign>().AsNoTracking().SingleAsync(x=>x.Id==campaign.Id);
        Equal(0,counters.ReservedCount);Equal(0,counters.UsedCount);Equal(0L,counters.HeldBudgetRial);
        Equal(1,await result.Set<CouponReservation>().CountAsync(x=>x.CouponId==campaign.Id&&x.State==CouponReservationState.Released));
        // Disable the fixture flag after testing; no production site reads this disposable database.
        var off=await result.FeatureActivations.SingleAsync(x=>x.Feature==GrowthFeature.Coupons);
        off.Enabled=false; off.Revision++; off.ChangedUtc=expires.GetUtcNow(); await result.SaveChangesAsync();
        Console.WriteLine("PASS: real coupon writer, one winner for two simultaneous orders, 60/40 funding, no early release, one definitive release, no money movement.");
    }

    private sealed class FixtureClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>now;
    }
    private sealed class OpenOrder
    {
        public Guid PurchaseId {get;set;}
        public Guid CustomerId {get;set;}
        public Guid BookingId {get;set;}
        public Guid CityId {get;set;}
        public DateTimeOffset ExpiresUtc {get;set;}
    }
    private static void Equal<T>(T expected,T actual)
    {
        if(!EqualityComparer<T>.Default.Equals(expected,actual))throw new InvalidOperationException($"Expected {expected}, got {actual}");
    }
}

