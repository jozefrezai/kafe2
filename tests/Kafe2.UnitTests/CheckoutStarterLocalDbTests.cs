using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class CheckoutStarterLocalDbTests
{
    [LocalDbFact]
    public async Task ComputesMenuServerSideAndCreatesOneHoldForRetriedRequest()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var now = clock.GetUtcNow();
        var heldStart = now.AddMinutes(90);
        var branch = (await seed.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.8m;
        var offer = await seed.Set<BranchOffer>().SingleAsync(x => x.BranchId == branch.Id);
        offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
        offer.EndsAtLocal = new TimeOnly(16,0); offer.QuotaPerWindow=2; // Existing confirmed fixture already consumes one slot.
        var seat = await seed.SeatResources.SingleAsync(x => x.BranchId == branch.Id);
        seat.MinimumKind = MinimumKind.PerGuest; seat.MinimumRial = 10_000;

        var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = branch.Id, Name="Synthetic" };
        var item = new MenuItem { Id = Guid.NewGuid(), BranchId = branch.Id, CategoryId = category.Id,
            Kind = MenuItemKind.Product, Name="Synthetic food", IsActive=true, PreparationMinutes=20 };
        var variant = new MenuVariant { Id=Guid.NewGuid(), BranchId=branch.Id, ItemId=item.Id, SizeName="Medium", StockOnHand=8 };
        var addOn = new MenuAddOn { Id=Guid.NewGuid(), BranchId=branch.Id, ItemId=item.Id, Name="Synthetic add-on", PriceRial=3000, Active=true };
        seed.AddRange(category,item,variant,addOn,
            new MenuVariantPrice { Id=Guid.NewGuid(),VariantId=variant.Id, PriceRial=10_000,EffectiveFromUtc=now.AddDays(-1) },
            new OperatingHours { Id=Guid.NewGuid(),BranchId=branch.Id,Weekday=DayOfWeek.Monday,OpensAt=new(8,0),ClosesAt=new(17,0) });
        await seed.SaveChangesAsync();

        var input = new CheckoutStartRequest(Guid.NewGuid(), branch.Id, offer.Id, seat.Id, heldStart, 2,
            PurchaseKind.Preorder, 0, [new CheckoutItem(variant.Id, 2, [addOn.Id])], 0);
        await using var cannotAfford = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.WalletInsufficient, (await new CheckoutStarter(cannotAfford,clock)
            .StartAsync(data.Other,input with { WalletRequestedRial=1000 })).Outcome);
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var responses = await Task.WhenAll(new CheckoutStarter(left,clock).StartAsync(data.Other,input),
            new CheckoutStarter(right,clock).StartAsync(data.Other,input));
        var first = Assert.Single(responses, x=>x.Outcome==CheckoutStartOutcome.Started);
        Assert.Equal(first.BookingId, Assert.Single(responses,x=>x.Outcome==CheckoutStartOutcome.Replayed).BookingId);
        Assert.Equal(23_400, first.TotalRial);
        Assert.Equal(first.TotalRial, first.GatewayRial);

        await using var changed = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.ChangedRequest, (await new CheckoutStarter(changed,clock)
            .StartAsync(data.Other,input with { Guests=1 })).Outcome);
        var booked = await changed.Bookings.FindAsync(first.BookingId);
        Assert.NotNull(booked);
        Assert.Equal(BookingState.Held, booked.State);
        Assert.Equal(now.AddMinutes(10), booked.HoldExpiresUtc);
        var storedOrder = await changed.Set<Purchase>().SingleAsync(x => x.BookingId == first.BookingId);
        var line = await changed.Set<PurchaseLine>().SingleAsync(x=>x.PurchaseId==storedOrder.Id);
        Assert.Equal(13_000, line.UnitRial);
        Assert.Equal(2, line.Quantity);
        Assert.Contains("PriceRevision", line.OptionsSnapshotJson);
        Assert.Equal(1, await changed.Set<PurchasePayment>().CountAsync(x=>x.PurchaseId==storedOrder.Id));

        Assert.Contains("TerminalPolicy", storedOrder.PolicySnapshotJson);
        var factory = new FixtureFactory();
        Assert.Equal(RescheduleExpiryRun.NoDueJob, await new RescheduleExpiryWorker(factory,
            new Phase02SqlFixture.FixedClock(now.AddMinutes(10).AddSeconds(-1))).RunCheckoutOneAsync(booked.Id));
        var after = new Phase02SqlFixture.FixedClock(now.AddMinutes(10));
        var worker = new RescheduleExpiryWorker(factory, after);
        var expired = await Task.WhenAll(worker.RunCheckoutOneAsync(booked.Id), worker.RunCheckoutOneAsync(booked.Id));
        Assert.Single(expired, x => x == RescheduleExpiryRun.Completed);
        await using var verify = Phase02SqlFixture.Context();
        Assert.Equal(BookingState.Expired, (await verify.Bookings.FindAsync(booked.Id))!.State);
        Assert.Equal(1, await verify.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"booking-hold-expired:{booked.Id:N}"));
    }

    [LocalDbFact]
    public async Task SimpleReservationChoosesAvailableTableAndRejectsCrossBranchSeat()
    {
        await using var seed=Phase02SqlFixture.Context();
        var data=await Phase02SqlFixture.AddOrderAsync(seed);
        var now=Phase02SqlFixture.Noon;
        var clock=new Phase02SqlFixture.FixedClock(now);
        var branch=(await seed.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview=branch.OwnerAcceptance=branch.MapReview=ReviewState.Accepted;
        branch.Latitude=28.9m;branch.Longitude=50.8m;
        var offer=await seed.Set<BranchOffer>().SingleAsync(x=>x.BranchId==branch.Id);
        offer.OwnerApproval=offer.ManagerApproval=ReviewState.Accepted;
        offer.EndsAtLocal=new(16,0); offer.QuotaPerWindow=2; // Existing confirmed fixture already consumes one slot.
        var original=await seed.SeatResources.SingleAsync(x=>x.BranchId==branch.Id);
        var alternate=new SeatResource { Id=Guid.NewGuid(),BranchId=branch.Id,Label="Z2",Seats=4,OnlineSeats=4,
            DefaultVisitMinutes=60,CleanupMinutes=10 };
        var separate=await Phase02SqlFixture.AddOrderAsync(seed);
        var outOfScope=await seed.SeatResources.SingleAsync(x=>x.BranchId==separate.Branch);
        seed.AddRange(alternate,new OperatingHours {Id=Guid.NewGuid(),BranchId=branch.Id,Weekday=DayOfWeek.Monday,
            OpensAt=new(8,0),ClosesAt=new(17,0)},
            new SeatOccupancy { Id=Guid.NewGuid(),BranchId=branch.Id,SeatResourceId=original.Id,Kind=OccupancyKind.WalkIn,
                StartsUtc=now.AddHours(1),EndsUtc=now.AddHours(3) });
        await seed.SaveChangesAsync();
        var request=new CheckoutStartRequest(Guid.NewGuid(),branch.Id,offer.Id,outOfScope.Id,now.AddHours(2),2,
            PurchaseKind.PrepaidCredit,50_000,null,0);
        await using var outside=Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.CapacityUnavailable,(await new CheckoutStarter(outside,clock)
            .StartAsync(data.Other,request)).Outcome);
        await using var simple=Phase02SqlFixture.Context();
        var result=await new CheckoutStarter(simple,clock).StartAsync(data.Other,request with { SelectedSeatId=null });
        Assert.Equal(CheckoutStartOutcome.Started,result.Outcome);
        Assert.Equal(alternate.Id,result.SeatId);
        Assert.Equal(45_000,result.TotalRial);
        await using var quota=Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.CapacityUnavailable,(await new CheckoutStarter(quota,clock)
            .StartAsync(separate.Other,request with {RequestKey=Guid.NewGuid(),SelectedSeatId=null})).Outcome);
    }

    private sealed class FixtureFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() => Phase02SqlFixture.Context();
    }
}