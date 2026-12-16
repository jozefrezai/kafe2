using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class SponsoredGrowthLocalDbTheoryAttribute : TheoryAttribute
{
    public SponsoredGrowthLocalDbTheoryAttribute()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("KAFE2_TEST_SPONSORED")!="isolated"||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KAFE2_TEST_DATABASE")))
            Skip="Requires the independently migrated synthetic V1+V2 database.";
    }
}

[Collection("Checkout serial ledger fixtures")]
public sealed class SponsoredCheckoutSnapshotTests
{
    private sealed class Factory : IDbContextFactory<KafeDbContext> { public KafeDbContext CreateDbContext()=>Phase02SqlFixture.Context(); }
    [SponsoredGrowthLocalDbTheory]
    [InlineData(false,false,false,false)]
    [InlineData(true,false,false,false)]
    [InlineData(true,true,false,false)]
    [InlineData(true,false,true,false)]
    [InlineData(false,false,true,true)]
    public async Task Atomic_funding_snapshot_uses_one_hold_and_preserves_legacy_payment(bool decline,bool expire,bool atomic,bool withService)
    {
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        await using var core=Phase02SqlFixture.Context();
        var bundle=await Phase02SqlFixture.AddOrderAsync(core);
        var b=(await core.Branches.FindAsync(bundle.Branch))!;
        b.BusinessReview=b.OwnerAcceptance=b.MapReview=ReviewState.Accepted;
        b.Latitude=28.92m;b.Longitude=50.84m;
        var offer=await core.Set<BranchOffer>().SingleAsync(o=>o.BranchId==b.Id);
        offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;offer.QuotaPerWindow=4;
        var seat=await core.SeatResources.SingleAsync(s=>s.BranchId==b.Id);
        var spare=new SeatResource {Id=Guid.NewGuid(),BranchId=b.Id,Label="Synthetic coupon reuse seat",Seats=2,OnlineSeats=2,DefaultVisitMinutes=60};
        core.Add(spare);
        core.Add(new OperatingHours {Id=Guid.NewGuid(),BranchId=b.Id,Weekday=DayOfWeek.Monday,OpensAt=new(8,0),ClosesAt=new(22,0)});
        await core.SaveChangesAsync();
        await using var checkout=Phase02SqlFixture.Context();
        var started=await new CheckoutStarter(checkout,clock).StartAsync(bundle.Other,new(Guid.NewGuid(),b.Id,offer.Id,seat.Id,
            now.AddMinutes(90),2,PurchaseKind.PrepaidCredit,100000,null,0));
        Assert.Equal(CheckoutStartOutcome.Started,started.Outcome);
        var purchase=await checkout.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.BookingId==started.BookingId);
        Assert.Equal(90000,purchase.PayableRial);
        KafeGrowthDbContext Growth()=>new KafeGrowthDesignFactory().CreateDbContext([]);
        Guid campaign;
        await using(var seed=Growth()){
            await seed.Database.ExecuteSqlInterpolatedAsync($"""
              UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc={now},ChangedByUserId={bundle.Owner} WHERE Feature=8;
              """);
            campaign=Guid.NewGuid();
            seed.Add(new CouponCampaign {Id=campaign,CityId=b.CityId,BranchId=b.Id,Code=Guid.NewGuid().ToString("N").ToUpperInvariant(),
                StartsUtc=now.AddHours(-1),EndsUtc=now.AddHours(2),FixedDiscountRial=10000,PlatformFundingBasisPoints=6000,
                BranchFundingBasisPoints=4000,MinimumOrderRial=10000,TotalLimit=3,PerCustomerLimit=1,BudgetRial=40000,Enabled=true,Stackable=true});
            await seed.SaveChangesAsync();
        }
        var gross=withService?99000:90000;
        var due=gross-10000;
        var serviceId=Guid.NewGuid();
        var serviceTerms=Guid.NewGuid();
        var consent=Guid.NewGuid();
        async Task<SyntheticVenueServiceResult> Select(Guid actor,Guid request,bool accepted,long price=10000)
        {
            await using var q=Growth();
            return await new SyntheticVenueServiceWriter(q,clock).SelectAsync(purchase.Id,serviceId,actor,request,accepted,1,price,1);
        }
        if(withService)
        {
            await using(var q=Growth())
            {
                await q.Database.ExecuteSqlInterpolatedAsync($"""
                  UPDATE v2.FeatureActivations SET Enabled=1,Revision=1,ChangedUtc={now},ChangedByUserId={bundle.Owner}
                  WHERE Feature={(int)GrowthFeature.OptionalServices};
                  """);
                q.Add(new OptionalVenueService{Id=serviceId,BranchId=b.Id,Code="SYNTHETIC",Name="Synthetic service",Enabled=true});
                q.Add(new OptionalServiceTerms{Id=serviceTerms,ServiceId=serviceId,Revision=1,PriceRial=10000,
                    EffectiveFromUtc=now.AddMinutes(-60),CapacityPerWindow=3,MinimumLeadMinutes=0});
                await q.SaveChangesAsync();
            }
            // Real customer-flow preparation keeps the service and coupon inside one transaction.
            // A stale final total must roll both back after the service actually was selected.
            await using(var combined=Growth())
            {
                var wrong=await new SponsoredTestCheckoutCoordinator(combined,clock).PrepareAsync(
                    purchase.Id,campaign,bundle.Other,Guid.NewGuid(),due+1,service:new(serviceId,true,1,10000));
                Assert.Equal(SponsoredTestPreparation.Changed,wrong.Outcome);
                Assert.False(await combined.Set<OptionalServiceSelection>().AnyAsync(x=>x.PurchaseId==purchase.Id));
                Assert.False(await combined.Set<CouponReservation>().AnyAsync(x=>x.PurchaseId==purchase.Id));
            }
            Assert.Equal(SyntheticVenueServiceOutcome.Ineligible,(await Select(bundle.Other,consent,false)).Outcome);
            Assert.Equal(SyntheticVenueServiceOutcome.Forbidden,(await Select(bundle.Customer,consent,true)).Outcome);
            Assert.Equal(SyntheticVenueServiceOutcome.QuoteChanged,(await Select(bundle.Other,consent,true,10001)).Outcome);
            Assert.Equal(SyntheticVenueServiceOutcome.Selected,(await Select(bundle.Other,consent,true)).Outcome);
        }
        var requestId=Guid.NewGuid();
        async Task<SponsoredTestPreparationResult> Prepare(Guid actor,long amount)
        {
            await using var q=Growth();
            return await new SponsoredTestCheckoutCoordinator(q,clock).PrepareAsync(purchase.Id,campaign,actor,requestId,amount);
        }
        Assert.Equal(SponsoredTestPreparation.Unavailable,(await Prepare(bundle.Customer,due)).Outcome);
        Assert.Equal(SponsoredTestPreparation.Changed,(await Prepare(bundle.Other,due+1)).Outcome);
        await using(var rolledBack=Growth())
        {
            Assert.Equal(0,await rolledBack.Set<CouponReservation>().CountAsync(h=>h.PurchaseId==purchase.Id));
            var untouched=await rolledBack.Set<CouponCampaign>().SingleAsync(c=>c.Id==campaign);
            Assert.Equal(0,untouched.HeldBudgetRial);
            Assert.Equal(0,untouched.ReservedCount);
            Assert.Equal(0,await rolledBack.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchase.Id}
                """).SingleAsync());
        }
        if(atomic)
        {
            var concurrent=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Prepare(bundle.Other,due)));
            Assert.Single(concurrent,v=>v.Outcome==SponsoredTestPreparation.Prepared);
            Assert.Equal(3,concurrent.Count(v=>v.Outcome==SponsoredTestPreparation.Replayed));
            Assert.All(concurrent,v=>Assert.Equal(due,v.Funding?.CustomerDue));
        }
        if(withService)
        {
            Assert.Equal(SyntheticVenueServiceOutcome.Replayed,(await Select(bundle.Other,consent,true)).Outcome);
            Assert.Equal(SyntheticVenueServiceOutcome.QuoteChanged,(await Select(bundle.Other,Guid.NewGuid(),true)).Outcome);
        }
        SyntheticCouponResult held;
        await using(var reserve=Growth())
            held=await new SyntheticCouponHoldWriter(reserve,clock).ReserveAsync(campaign,purchase.Id,bundle.Other,requestId);
        Assert.Equal(atomic?SyntheticCouponOutcome.Replayed:SyntheticCouponOutcome.Held,held.Outcome);
        Assert.NotNull(held.ReservationId);
        await using(var wrong=Growth())
            Assert.Equal(SponsoredFreezeOutcome.Missing,(await new SponsoredCheckoutSnapshotWriter(wrong,clock)
                .FreezeAsync(purchase.Id,held.ReservationId.Value,bundle.Customer)).Outcome);
        var otherCampaign=Guid.NewGuid();
        await using(var seeded=Growth())
        {
            seeded.Add(new CouponCampaign{Id=otherCampaign,CityId=b.CityId,BranchId=b.Id,Code=Guid.NewGuid().ToString("N").ToUpperInvariant(),
                StartsUtc=now.AddHours(-1),EndsUtc=now.AddHours(2),FixedDiscountRial=5000,PlatformFundingBasisPoints=10000,
                BranchFundingBasisPoints=0,MinimumOrderRial=10000,TotalLimit=3,PerCustomerLimit=1,BudgetRial=40000,Enabled=true,Stackable=true});
            await seeded.SaveChangesAsync();
        }
        SyntheticCouponResult otherHold;
        await using(var doubleCode=Growth())
            otherHold=await new SyntheticCouponHoldWriter(doubleCode,clock).ReserveAsync(otherCampaign,purchase.Id,bundle.Other,Guid.NewGuid());
        Assert.Equal(SyntheticCouponOutcome.Held,otherHold.Outcome);
        await using(var doubleCode=Growth())
        {
            Assert.Equal(SponsoredFreezeOutcome.Conflict,(await new SponsoredCheckoutSnapshotWriter(doubleCode,clock)
                .FreezeAsync(purchase.Id,held.ReservationId.Value,bundle.Other)).Outcome);
            Assert.Equal(atomic?1:0,await doubleCode.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchase.Id}
                """).SingleAsync());
            await doubleCode.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE v2.CouponReservations SET State=3,CompletedUtc={now} WHERE Id={otherHold.ReservationId};
                UPDATE v2.CouponCampaigns SET HeldBudgetRial=0,ReservedCount=0 WHERE Id={otherCampaign};
                """);
        }
        var tasks=Enumerable.Range(0,5).Select(async _=>{
            await using var db=Growth();
            return await new SponsoredCheckoutSnapshotWriter(db,clock).FreezeAsync(purchase.Id,held.ReservationId.Value,bundle.Other);
        }).ToArray();
        var results=await Task.WhenAll(tasks);
        Assert.Equal(atomic?0:1,results.Count(x=>x.Outcome==SponsoredFreezeOutcome.Ready));
        Assert.Equal(atomic?5:4,results.Count(x=>x.Outcome==SponsoredFreezeOutcome.Replayed));
        Assert.All(results,x=>Assert.Equal(new SponsoredFunding(gross,0,due,6000,4000),x.Funding));
        await using(var verify=Growth()){
            Assert.Equal(SponsoredFreezeOutcome.Conflict,(await new SponsoredCheckoutSnapshotWriter(verify,clock)
                .FreezeAsync(purchase.Id,Guid.NewGuid(),bundle.Other)).Outcome);
            Assert.Equal(1,await verify.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredCheckoutSnapshots WHERE PurchaseId={purchase.Id}
                """).SingleAsync());
        }
        async Task<SponsoredTestOrder?> View(Guid actor,TimeProvider instant)
        {
            await using var model=Growth();
            return await new SponsoredTestOrderReader(model,instant).FindAsync(purchase.Id,actor);
        }
        Assert.Null(await View(bundle.Customer,clock));
        var pending=await View(bundle.Other,clock);
        Assert.NotNull(pending);
        Assert.True(pending.IsSynthetic);
        Assert.Equal(SponsoredTestOrderState.AwaitingProof,pending.State);
        Assert.Equal(due,pending.CustomerDueRial);
        Assert.Equal(10000,pending.SponsorRial);
        Assert.Null(pending.CalculatedRefundRial);
        var e=new SponsoredCaptureEvidence(purchase.Id,bundle.Other,started.PaymentId!.Value,held.ReservationId.Value,
            SponsoredProviderStatus.Verified,Guid.NewGuid(),now,0,due,6000,4000);
        async Task<SandboxSponsorPost> Record(SponsoredCaptureEvidence x,TimeProvider t)
        {
            await using var growth=Growth();
            return await new SponsoredSandboxSettlementWriter(growth,t).RecordAsync(x);
        }
        Assert.Equal(SandboxSponsorPost.Waiting,await Record(e with {Status=SponsoredProviderStatus.Unknown,Receipt=null,ConfirmedUtc=null},clock));
        Assert.Equal(SandboxSponsorPost.NeedsReview,await Record(e with {Gateway=90000},clock));
        if(withService)
        {
            // Prove the settlement guard detects a late/stray storage row even if it did not arrive via the selection service.
            var late=Guid.NewGuid();
            await using(var tamper=Growth())
            {
                tamper.Add(new OptionalServiceSelection{Id=late,CustomerId=bundle.Other,PurchaseId=purchase.Id,
                   ServiceId=serviceId,TermsId=serviceTerms,ConsentRequestId=Guid.NewGuid(),ConsentVersion=1,
                   AcceptedUtc=now.AddSeconds(1),StartsUtc=now.AddMinutes(90),Quantity=1,UnitPriceRial=10000});
                await tamper.SaveChangesAsync();
            }
            Assert.Equal(SandboxSponsorPost.NeedsReview,await Record(e,clock));
            await using(var cleanup=Growth())
                Assert.Equal(1,await cleanup.Set<OptionalServiceSelection>().Where(x=>x.Id==late&&x.PurchaseId==purchase.Id).ExecuteDeleteAsync());
        }
        var deadline=now.AddMinutes(10);
        Assert.Equal(SandboxSponsorPost.Late,await Record(e with {ConfirmedUtc=deadline},new Phase02SqlFixture.FixedClock(deadline)));
        Assert.Equal(SponsoredTestOrderState.HoldExpired,(await View(bundle.Other,new Phase02SqlFixture.FixedClock(deadline)))!.State);
        SyntheticCouponResult lateHold;
        await using(var lateCode=Growth())
            lateHold=await new SyntheticCouponHoldWriter(lateCode,clock).ReserveAsync(otherCampaign,purchase.Id,bundle.Other,Guid.NewGuid());
        Assert.Equal(SyntheticCouponOutcome.Held,lateHold.Outcome);
        Assert.Equal(SandboxSponsorPost.NeedsReview,await Record(e,clock));
        await using(var clear=Growth())
            await clear.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE v2.CouponReservations SET State=3,CompletedUtc={now} WHERE Id={lateHold.ReservationId};
                UPDATE v2.CouponCampaigns SET HeldBudgetRial=0,ReservedCount=0 WHERE Id={otherCampaign};
                """);
        if(expire)
        {
            var expiry=new Phase02SqlFixture.FixedClock(now.AddMinutes(11));
            async Task<SponsoredTestExpiryOutcome> Cleanup(TimeProvider at)
            {
                await using var g=Growth();
                return await new SponsoredTestExpiryWriter(g,at).RunAsync(purchase.Id);
            }
            Assert.Equal(SponsoredTestExpiryOutcome.Waiting,await Cleanup(clock));
            Assert.Equal(SponsoredTestExpiryOutcome.Waiting,await Cleanup(expiry));
            Assert.Equal(RescheduleExpiryRun.Completed,await new RescheduleExpiryWorker(new Factory(),expiry)
                .RunCheckoutOneAsync(started.BookingId!.Value));
            var outcomes=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Cleanup(expiry)));
            Assert.Single(outcomes,v=>v==SponsoredTestExpiryOutcome.Released);
            Assert.Equal(2,outcomes.Count(v=>v==SponsoredTestExpiryOutcome.Replayed));
        }
        else
        {
        var submitted=decline?e with {Status=SponsoredProviderStatus.Declined,Receipt=null,ConfirmedUtc=null,Wallet=0,Gateway=0}:e;
        var jobs=Enumerable.Range(0,3).Select(_=>Record(submitted,clock)).ToArray();
        var payouts=await Task.WhenAll(jobs);
        Assert.Single(payouts,v=>v==(decline?SandboxSponsorPost.Released:SandboxSponsorPost.Posted));
        Assert.Equal(2,payouts.Count(v=>v==SandboxSponsorPost.Replayed));
        }
        Assert.Equal(decline?SponsoredTestOrderState.Released:SponsoredTestOrderState.CaptureRecorded,
            (await View(bundle.Other,clock))!.State);
        await using(var state=Growth())
        {
            var coupon=await state.Set<CouponCampaign>().AsNoTracking().SingleAsync(c=>c.Id==campaign);
            Assert.Equal(0,coupon.ReservedCount);
            Assert.Equal(0,coupon.HeldBudgetRial);
            Assert.Equal(decline?0:1,coupon.UsedCount);
            Assert.Equal(decline?0:10000,coupon.SpentRial);
            Assert.Equal(decline?0:1,await state.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredSettlementSandbox WHERE PurchaseId={purchase.Id}
                """).SingleAsync());
        }

        if(!decline)
        {
            await using(var wrong=Growth())Assert.Equal(SponsoredSandboxCancellationOutcome.Missing,
                (await new SponsoredSandboxCancellationWriter(wrong,clock).CancelAsync(purchase.Id,bundle.Customer)).Outcome);
            var later=new Phase02SqlFixture.FixedClock(now.AddMinutes(1));
            var cancels=Enumerable.Range(0,3).Select(async _=>{
                await using var g=Growth();
                return await new SponsoredSandboxCancellationWriter(g,later).CancelAsync(purchase.Id,bundle.Other);
            }).ToArray();
            var cancelled=await Task.WhenAll(cancels);
            Assert.Single(cancelled,x=>x.Outcome==SponsoredSandboxCancellationOutcome.Cancelled);
            Assert.Equal(2,cancelled.Count(x=>x.Outcome==SponsoredSandboxCancellationOutcome.Replayed));
            Assert.All(cancelled,x=>{
                Assert.Equal(due/2,x.Quote!.CustomerWalletRial);
                Assert.Equal(6000,x.Quote.SiteBudgetRial);
                Assert.Equal(4000,x.Quote.BranchBudgetRial);
                Assert.True(x.Quote.CouponReusable);
            });
            var finalView=await View(bundle.Other,later);
            Assert.Equal(SponsoredTestOrderState.CancellationRecorded,finalView!.State);
            Assert.Equal(due/2,finalView.CalculatedRefundRial);
            Assert.True(finalView.CouponReusableAtCancellation);
            Assert.Null(await View(bundle.Customer,later));
            await using(var restored=Growth()){
                var restoredCoupon=await restored.Set<CouponCampaign>().AsNoTracking().SingleAsync(c=>c.Id==campaign);
                Assert.Equal(0,restoredCoupon.UsedCount);
                Assert.Equal(0,restoredCoupon.SpentRial);
                Assert.Equal(1,await restored.Database.SqlQuery<int>($"""
                    SELECT COUNT(*) AS [Value] FROM v2.SponsoredCancellationSandbox WHERE PurchaseId={purchase.Id}
                    """).SingleAsync());
            }
            var afterExpiry=new Phase02SqlFixture.FixedClock(now.AddMinutes(11));
            Assert.Equal(RescheduleExpiryRun.Completed,await new RescheduleExpiryWorker(new Factory(),afterExpiry)
                .RunCheckoutOneAsync(started.BookingId!.Value));
            await using var another=Phase02SqlFixture.Context();
            var next=await new CheckoutStarter(another,afterExpiry).StartAsync(bundle.Other,new(Guid.NewGuid(),b.Id,offer.Id,spare.Id,
                now.AddMinutes(90),2,PurchaseKind.PrepaidCredit,100000,null,0));
            Assert.Equal(CheckoutStartOutcome.Started,next.Outcome);
            var newPurchase=await another.Set<Purchase>().AsNoTracking().SingleAsync(p=>p.BookingId==next.BookingId);
            await using var again=Growth();
            Assert.Equal(SyntheticCouponOutcome.Held,(await new SyntheticCouponHoldWriter(again,afterExpiry)
                .ReserveAsync(campaign,newPurchase.Id,bundle.Other,Guid.NewGuid())).Outcome);
        }

        await using var original=Phase02SqlFixture.Context();
        Assert.Equal(90000,(await original.Set<Purchase>().FindAsync(purchase.Id))!.PayableRial);
        var payment=await original.Set<PurchasePayment>().SingleAsync(x=>x.PurchaseId==purchase.Id);
        Assert.Equal(90000,payment.TotalRial);
        Assert.Equal(decline&&!expire?PaymentState.Created:PaymentState.Declined,payment.State);
        Assert.False(await original.Set<GatewayAttempt>().AnyAsync(x=>x.PaymentId==payment.Id));
        Assert.False(await original.Set<LedgerDocument>().AnyAsync(x=>x.PurchaseId==purchase.Id));
    }
}

