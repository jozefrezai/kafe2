using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class V1LastTableAcceptanceLocalDbTests
{
    [LocalDbFact]
    public async Task TwentyIndependentCheckoutsCannotOversellOneTable()
    {
        await using var db=Phase02SqlFixture.Context();
        var seed=await Phase02SqlFixture.AddOrderAsync(db);
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        var branch=(await db.Branches.FindAsync(seed.Branch))!;
        branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
        branch.Latitude=28.9m; branch.Longitude=50.8m;
        var offer=await db.Set<BranchOffer>().SingleAsync(x=>x.BranchId==seed.Branch);
        offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;
        offer.QuotaPerWindow=40;
        var seat=await db.SeatResources.SingleAsync(x=>x.BranchId==seed.Branch);
        var category=new MenuCategory {Id=Guid.NewGuid(),BranchId=seed.Branch,Name="Synthetic T04-03"};
        var item=new MenuItem {Id=Guid.NewGuid(),BranchId=seed.Branch,CategoryId=category.Id,Kind=MenuItemKind.Product,
            Name="Synthetic slow dish",IsActive=true,PreparationMinutes=60};
        var variant=new MenuVariant {Id=Guid.NewGuid(),BranchId=seed.Branch,ItemId=item.Id,SizeName="Regular",StockOnHand=40};
        db.AddRange(category,item,variant,new MenuVariantPrice {Id=Guid.NewGuid(),VariantId=variant.Id,
            PriceRial=100_000,EffectiveFromUtc=now.AddDays(-1)},
            new OperatingHours {Id=Guid.NewGuid(),BranchId=seed.Branch,Weekday=now.DayOfWeek,OpensAt=new(8,0),ClosesAt=new(21,0)});
        var parties=Enumerable.Range(0,20).Select(_=>new KafeUser {Id=Guid.NewGuid()}).ToArray();
        db.AddRange(parties);
        await db.SaveChangesAsync();

        var start=now.AddHours(2);
        var request=new CheckoutStartRequest(Guid.NewGuid(),seed.Branch,offer.Id,seat.Id,start,2,
            PurchaseKind.Preorder,0,[new CheckoutItem(variant.Id,1)],0);
        await using(var tooSoon=Phase02SqlFixture.Context())
            Assert.Equal(CheckoutStartOutcome.Invalid,(await new CheckoutStarter(tooSoon,
                new Phase02SqlFixture.FixedClock(start.AddMinutes(-30))).StartAsync(seed.Other,request)).Outcome);
        var after=start.AddHours(2);
        await using(var walkIn=Phase02SqlFixture.Context())
            Assert.Equal(CalendarWriteOutcome.Recorded,await new CapacityCalendarWriter(walkIn,clock)
                .BlockAsync(seed.Owner,new CalendarBlock(Guid.NewGuid(),seed.Branch,seat.Id,after,after.AddHours(1),OccupancyKind.WalkIn)));
        await using(var blocked=Phase02SqlFixture.Context())
            Assert.Equal(CheckoutStartOutcome.CapacityUnavailable,(await new CheckoutStarter(blocked,clock)
                .StartAsync(seed.Other,request with {StartsUtc=after,RequestKey=Guid.NewGuid()})).Outcome);
        var begin=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissions=parties.Select(async customer=>
        {
            await begin.Task;
            await using var local=Phase02SqlFixture.Context();
            return await new CheckoutStarter(local,clock).StartAsync(customer.Id,request with {RequestKey=Guid.NewGuid()});
        }).ToArray();
        begin.SetResult();
        var result=await Task.WhenAll(submissions);
        var winner=Assert.Single(result,x=>x.Outcome==CheckoutStartOutcome.Started);
        Assert.Equal(19,result.Count(x=>x.Outcome==CheckoutStartOutcome.CapacityUnavailable));
        await using(var conflict=Phase02SqlFixture.Context())
            Assert.Equal(CalendarWriteOutcome.Collision,await new CapacityCalendarWriter(conflict,clock)
                .BlockAsync(seed.Owner,new CalendarBlock(Guid.NewGuid(),seed.Branch,seat.Id,start,start.AddMinutes(30),OccupancyKind.WalkIn)));
        await using var check=Phase02SqlFixture.Context();
        var overlap=await check.Bookings.AsNoTracking().Where(x=>x.SeatResourceId==seat.Id&&x.StartsUtc<start.AddHours(1)&&
            x.BlocksUntilUtc>start&&(x.State==BookingState.Held||x.State==BookingState.Confirmed)).ToListAsync();
        Assert.Equal(winner.BookingId,Assert.Single(overlap).Id);
        Assert.Equal(1,await check.Set<SeatOccupancy>().CountAsync(x=>x.SeatResourceId==seat.Id&&x.Kind==OccupancyKind.WalkIn));
        Assert.Equal(40,(await check.Set<MenuVariant>().FindAsync(variant.Id))!.StockOnHand);
    }
}

