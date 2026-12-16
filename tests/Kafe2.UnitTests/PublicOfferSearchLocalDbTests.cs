using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class PublicOfferSearchLocalDbTests
{
    [LocalDbFact]
    public async Task OvernightOfferIsShownOnlyBeforeItsEndAndStoppedOfferIsNotShown()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var branch = await seed.Branches.FindAsync(data.Branch);
        Assert.NotNull(branch);
        branch.Name = "Synthetic Overnight Search";
        branch.Latitude = 28.9m; branch.Longitude = 50.84m;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        var anchor = new DateOnly(2026, 12, 14);
        var valid = new BranchOffer { Id = Guid.NewGuid(), BranchId = branch.Id, DraftedById = data.Owner,
            DiscountBasisPoints = 2200, FirstLocalDate = anchor, LastLocalDate = anchor, StartsAtLocal = new(23,0), EndsAtLocal = new(2,0),
            QuotaPerWindow = 5, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted };
        var stopped = new BranchOffer { Id = Guid.NewGuid(), BranchId = branch.Id, DraftedById = data.Owner,
            DiscountBasisPoints = 4500, FirstLocalDate = anchor, LastLocalDate = anchor, StartsAtLocal = new(23,0), EndsAtLocal = new(2,0),
            QuotaPerWindow = 5, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted, StoppedUtc = Phase02SqlFixture.Noon };
        seed.AddRange(valid, stopped);
        await seed.SaveChangesAsync();
        var midnightLater = new DateTimeOffset(2026, 12, 14, 21, 30, 0, TimeSpan.Zero); // 01:00 next day, Tehran.
        var query = new OfferSearch(branch.CityId, "Overnight", OfferSort.Distance, 28.9m, 50.84m);
        var one = Assert.Single(await new PublicOfferSearch(seed, new Phase02SqlFixture.FixedClock(midnightLater)).BrowseAsync(query));
        Assert.Equal(valid.Id, one.OfferId);
        Assert.Equal(2200, one.DiscountBasisPoints);
        Assert.Equal(0d, one.DistanceKilometers!.Value, 6);
        Assert.Empty(await new PublicOfferSearch(seed, new Phase02SqlFixture.FixedClock(midnightLater.AddHours(1))).BrowseAsync(query));
        Assert.Empty(await new PublicOfferSearch(seed, new Phase02SqlFixture.FixedClock(midnightLater)).BrowseAsync(query with { MinDiscountBasisPoints = 2400 }));
    }
}
