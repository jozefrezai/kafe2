using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class VersionedMenuPricesLocalDbTests
{
    [LocalDbFact]
    public async Task OwnerChangesPriceByAppendingAndGuestSeesOnlyEffectivePublicPrice()
    {
        await using var seed = Phase02SqlFixture.Context();
        var order = await Phase02SqlFixture.AddOrderAsync(seed);
        var branch = await seed.Branches.FindAsync(order.Branch);
        Assert.NotNull(branch);
        var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = order.Branch, Name = "Synthetic" };
        var item = new MenuItem { Id = Guid.NewGuid(), BranchId = order.Branch, CategoryId = category.Id,
            Name = "Synthetic drink", Kind = MenuItemKind.Product, IsActive = true };
        var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = order.Branch, ItemId = item.Id,
            SizeName = "Medium", StockOnHand = 2 };
        var snapshot = new PurchaseLine { Id = Guid.NewGuid(), PurchaseId = order.Purchase, MenuVariantId = variant.Id,
            DescriptionSnapshot = item.Name, Quantity = 1, UnitRial = 1000 };
        seed.AddRange(category, item, variant, snapshot);
        await seed.SaveChangesAsync();
        var now = Phase02SqlFixture.Noon;
        var start = new Phase02SqlFixture.FixedClock(now);
        await using var rejected = Phase02SqlFixture.Context();
        Assert.Equal(PriceWriteOutcome.Forbidden, (await new VersionedMenuPrices(rejected, start)
            .AppendAsync(order.Other, order.Branch, variant.Id, 1000, now, 1000)).Outcome);
        await using var first = Phase02SqlFixture.Context();
        var firstPrice = await new VersionedMenuPrices(first, start).AppendAsync(order.Owner, order.Branch, variant.Id, 1000, now, 1000);
        Assert.Equal(PriceWriteOutcome.Recorded, firstPrice.Outcome);
        Assert.Empty(await new VersionedMenuPrices(seed, start).PublicMenuAsync(order.Branch));
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.84m;
        await seed.SaveChangesAsync();
        await using var later = Phase02SqlFixture.Context();
        var secondPrice = await new VersionedMenuPrices(later, start).AppendAsync(order.Owner, order.Branch, variant.Id, 1200, now.AddMinutes(15), 1000);
        Assert.True(secondPrice.IncreasedAboveThreshold);
        await using var replay = Phase02SqlFixture.Context();
        var again = await new VersionedMenuPrices(replay, start).AppendAsync(order.Owner, order.Branch, variant.Id, 1200, now.AddMinutes(15), 1000);
        Assert.Equal(PriceWriteOutcome.Replayed, again.Outcome);
        Assert.Equal(secondPrice.RevisionId, again.RevisionId);
        Assert.Equal(1000, Assert.Single(await new VersionedMenuPrices(seed, start).PublicMenuAsync(order.Branch)).PriceRial);
        Assert.Equal(1200, Assert.Single(await new VersionedMenuPrices(seed, new Phase02SqlFixture.FixedClock(now.AddMinutes(15)))
            .PublicMenuAsync(order.Branch)).PriceRial);
        await using var read = Phase02SqlFixture.Context();
        Assert.Equal(1000, (await read.Set<PurchaseLine>().SingleAsync(x => x.Id == snapshot.Id)).UnitRial);
        Assert.Equal(2, await read.Set<MenuVariantPrice>().CountAsync(x => x.VariantId == variant.Id));
        Assert.Equal("PRICE_JUMP", (await read.Set<AuditRecord>().SingleAsync(x => x.CorrelationId == secondPrice.RevisionId)).ReasonCode);
    }
}
