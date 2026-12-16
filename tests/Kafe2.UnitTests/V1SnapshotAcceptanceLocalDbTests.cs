using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class V1SnapshotAcceptanceLocalDbTests
{
    [LocalDbFact]
    public async Task ExactlyTenPercentIsAllowedAndNewPriceAndRateDoNotRewriteOrder()
    {
        await using var db=Phase02SqlFixture.Context();
        var seed=await Phase02SqlFixture.AddOrderAsync(db);
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        var branch=(await db.Branches.FindAsync(seed.Branch))!;
        branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
        branch.Latitude=28.9m; branch.Longitude=50.8m;
        var reviewer=new KafeUser {Id=Guid.NewGuid()};
        var role=new IdentityRole<Guid> {Id=Guid.NewGuid()};
        if(!await db.Set<Permission>().AnyAsync(x=>x.Key=="Offers.Review"))
            db.Add(new Permission {Key="Offers.Review"});
        var category=new MenuCategory {Id=Guid.NewGuid(),BranchId=seed.Branch,Name="Synthetic T04-01"};
        var item=new MenuItem {Id=Guid.NewGuid(),BranchId=seed.Branch,CategoryId=category.Id,Kind=MenuItemKind.Product,Name="Synthetic dish",IsActive=true};
        var variant=new MenuVariant {Id=Guid.NewGuid(),BranchId=seed.Branch,ItemId=item.Id,SizeName="Regular",StockOnHand=10};
        db.AddRange(reviewer,role,new RolePermission {RoleId=role.Id,PermissionKey="Offers.Review"},
            new ScopedRoleAssignment {Id=Guid.NewGuid(),BranchId=seed.Branch,UserId=reviewer.Id,RoleId=role.Id},
            category,item,variant,new OperatingHours {Id=Guid.NewGuid(),BranchId=seed.Branch,Weekday=now.DayOfWeek,OpensAt=new(8,0),ClosesAt=new(22,0)});
        await db.SaveChangesAsync();

        var day=DateOnly.FromDateTime(now.DateTime);
        var draft=new OfferDraft(seed.Branch,day,day,new(8,0),new(22,0),1000,10);
        var limit=new OfferLimits(1000,8000);
        await using var wrong=Phase02SqlFixture.Context();
        Assert.Equal(OfferWriteOutcome.Invalid,(await new OfferWorkflow(wrong,clock).DraftAsync(seed.Owner,draft with {DiscountBasisPoints=900},limit)).Outcome);
        await using var allowed=Phase02SqlFixture.Context();
        var success=await new OfferWorkflow(allowed,clock).DraftAsync(seed.Owner,draft,limit);
        Assert.Equal(OfferWriteOutcome.Created,success.Outcome);
        await using var a=Phase02SqlFixture.Context();
        Assert.Equal(OfferWriteOutcome.Updated,await new OfferWorkflow(a,clock).OwnerReviewAsync(seed.Owner,success.OfferId!.Value,true));
        await using var b=Phase02SqlFixture.Context();
        Assert.Equal(OfferWriteOutcome.Updated,await new OfferWorkflow(b,clock).ManagerReviewAsync(reviewer.Id,success.OfferId.Value,ManagerOfferCommand.Approve));
        await using var p1=Phase02SqlFixture.Context();
        Assert.Equal(PriceWriteOutcome.Recorded,(await new VersionedMenuPrices(p1,clock).AppendAsync(seed.Owner,seed.Branch,variant.Id,100_000,now,1_000)).Outcome);
        var request=new CheckoutStartRequest(Guid.NewGuid(),seed.Branch,success.OfferId.Value,null,now.AddHours(2),2,
            PurchaseKind.Preorder,0,[new CheckoutItem(variant.Id,1)],0);
        await using var first=Phase02SqlFixture.Context();
        var old=await new CheckoutStarter(first,clock).StartAsync(seed.Other,request);
        Assert.Equal(CheckoutStartOutcome.Started,old.Outcome);
        Assert.Equal(90_000,old.TotalRial);
        var later=now.AddMinutes(2);
        await using var p2=Phase02SqlFixture.Context();
        Assert.Equal(PriceWriteOutcome.Recorded,(await new VersionedMenuPrices(p2,clock).AppendAsync(seed.Owner,seed.Branch,variant.Id,130_000,later,1_000)).Outcome);
        // Add an alternate effective schedule as a fixture. The portal authorization of writes is tested separately.
        await using var rates=Phase02SqlFixture.Context();
        var prior=await rates.Set<CommissionSchedule>().SingleAsync(x=>x.BranchId==seed.Branch);
        prior.EffectiveUntilUtc=later;
        await rates.SaveChangesAsync();
        var fresh=new CommissionSchedule {Id=Guid.NewGuid(),BranchId=seed.Branch,Revision=2,EffectiveFromUtc=later};
        rates.AddRange(fresh,new CommissionTier {Id=Guid.NewGuid(),ScheduleId=fresh.Id,MinimumRialInclusive=0,RateBasisPoints=1200});
        await rates.SaveChangesAsync();
        await using var second=Phase02SqlFixture.Context();
        var next=await new CheckoutStarter(second,new Phase02SqlFixture.FixedClock(later))
            .StartAsync(seed.Customer,request with {RequestKey=Guid.NewGuid(),StartsUtc=now.AddHours(4)});
        Assert.Equal(CheckoutStartOutcome.Started,next.Outcome);
        Assert.Equal(117_000,next.TotalRial);
        await using var verify=Phase02SqlFixture.Context();
        foreach(var (id,price,total,schedule,rate) in new[]{
            (old.BookingId,100_000L,90_000L,prior.Id,800),
            (next.BookingId,130_000L,117_000L,fresh.Id,1200)})
        {
            var order=await verify.Set<Purchase>().SingleAsync(x=>x.BookingId==id);
            Assert.Equal(1000,order.DiscountBasisPoints);
            Assert.Equal(schedule,order.CommissionScheduleId);
            Assert.Equal(total,order.PayableRial);
            Assert.Equal(price,(await verify.Set<PurchaseLine>().SingleAsync(x=>x.PurchaseId==order.Id)).UnitRial);
            using var snapshot=JsonDocument.Parse(order.PolicySnapshotJson);
            Assert.Equal(rate,snapshot.RootElement.GetProperty("CommissionBands")[0].GetProperty("BasisPoints").GetInt32());
        }
    }
}

