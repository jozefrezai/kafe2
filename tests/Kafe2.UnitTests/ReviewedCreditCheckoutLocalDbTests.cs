using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class ReviewedCreditCheckoutLocalDbTests
{
    [LocalDbFact]
    public async Task ChangedTotalDoesNotWriteAndExplicitRefreshStartsOneHoldForConcurrentRetries()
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
        offer.EndsAtLocal=new(16,0);offer.QuotaPerWindow=2;offer.DiscountBasisPoints=2000;
        seed.AddRange(new SeatResource {Id=Guid.NewGuid(),BranchId=branch.Id,Label="R2",Seats=4,OnlineSeats=4,
                DefaultVisitMinutes=60,CleanupMinutes=10},
            new OperatingHours {Id=Guid.NewGuid(),BranchId=branch.Id,Weekday=DayOfWeek.Monday,
                OpensAt=new(8,0),ClosesAt=new(17,0)});
        await seed.SaveChangesAsync();

        var request=new CheckoutStartRequest(Guid.NewGuid(),branch.Id,offer.Id,null,now.AddHours(2),2,
            PurchaseKind.PrepaidCredit,50_000,null,0);
        await using var invalid=Phase02SqlFixture.Context();
        var stale=new CheckoutStarter(invalid,clock);
        Assert.Equal(CheckoutStartOutcome.ReviewedPriceChanged,
            (await stale.StartReviewedCreditAsync(data.Other,request,45_000,now.AddMinutes(2))).Outcome);
        Assert.Equal(CheckoutStartOutcome.ReviewExpired,
            (await stale.StartReviewedCreditAsync(data.Other,request,40_000,now)).Outcome);
        Assert.Equal(0,await invalid.Set<PurchasePayment>().CountAsync(x=>x.RequestKey==request.RequestKey));
        Assert.False(await invalid.Bookings.AnyAsync(x=>x.BranchId==branch.Id && x.CustomerId==data.Other));

        var approved=request with{RequestKey=Guid.NewGuid()};
        await using var firstDb=Phase02SqlFixture.Context();
        await using var nextDb=Phase02SqlFixture.Context();
        var expires=now.AddMinutes(2);
        var results=await Task.WhenAll(new CheckoutStarter(firstDb,clock).StartReviewedCreditAsync(data.Other,approved,40_000,expires),
            new CheckoutStarter(nextDb,clock).StartReviewedCreditAsync(data.Other,approved,40_000,expires));
        var started=Assert.Single(results,x=>x.Outcome==CheckoutStartOutcome.Started);
        Assert.Equal(started.PaymentId,Assert.Single(results,x=>x.Outcome==CheckoutStartOutcome.Replayed).PaymentId);
        Assert.Equal(40_000,started.TotalRial);
        await using var verify=Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.ChangedRequest,
            (await new CheckoutStarter(verify,clock).StartReviewedCreditAsync(data.Other,approved,45_000,expires)).Outcome);
        var payment=await verify.Set<PurchasePayment>().SingleAsync(x=>x.RequestKey==approved.RequestKey);
        Assert.Equal(PaymentState.Created,payment.State);
        Assert.Equal(40_000,payment.TotalRial);
        Assert.Empty(await verify.Set<GatewayAttempt>().Where(x=>x.PaymentId==payment.Id).ToListAsync());
    }
}
