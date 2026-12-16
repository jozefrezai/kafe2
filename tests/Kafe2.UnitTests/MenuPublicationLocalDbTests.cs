using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class MenuPublicationLocalDbTests
{
    [LocalDbFact]
    public async Task MenuRequiresOwnerAndEffectivePriceBeforePublicExposure()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var branch = (await seed.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.8m;
        var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = data.Branch, Name = "Synthetic category" };
        var item = new MenuItem { Id = Guid.NewGuid(), BranchId = data.Branch, CategoryId = category.Id, Name = "Synthetic item", Kind = MenuItemKind.Product };
        var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = data.Branch, ItemId = item.Id, SizeName = "Synthetic size" };
        seed.AddRange(category, item, variant);
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        await using var denied = Phase02SqlFixture.Context();
        Assert.Equal(MenuPublishOutcome.Forbidden, await new MenuPublicationWriter(denied, clock)
            .SetPublishedAsync(data.Other, data.Branch, item.Id, true));
        await using var blank = Phase02SqlFixture.Context();
        Assert.Equal(MenuPublishOutcome.PrerequisiteMissing, await new MenuPublicationWriter(blank, clock)
            .SetPublishedAsync(data.Owner, data.Branch, item.Id, true));
        await using var price = Phase02SqlFixture.Context();
        Assert.Equal(PriceWriteOutcome.Recorded, (await new VersionedMenuPrices(price, clock)
            .AppendAsync(data.Owner, data.Branch, variant.Id, 125_000, clock.GetUtcNow(), 1000)).Outcome);
        await using var writer = Phase02SqlFixture.Context();
        Assert.Equal(MenuPublishOutcome.Changed, await new MenuPublicationWriter(writer, clock)
            .SetPublishedAsync(data.Owner, data.Branch, item.Id, true));
        await using var reader = Phase02SqlFixture.Context();
        Assert.Equal(125_000, Assert.Single(await new VersionedMenuPrices(reader, clock).PublicMenuAsync(data.Branch)).PriceRial);
        await using var hide = Phase02SqlFixture.Context();
        Assert.Equal(MenuPublishOutcome.Changed, await new MenuPublicationWriter(hide, clock)
            .SetPublishedAsync(data.Owner, data.Branch, item.Id, false));
        Assert.Empty(await new VersionedMenuPrices(reader, clock).PublicMenuAsync(data.Branch));
        Assert.Equal(1, await reader.Set<MenuVariantPrice>().CountAsync(p => p.VariantId == variant.Id));
    }
}
