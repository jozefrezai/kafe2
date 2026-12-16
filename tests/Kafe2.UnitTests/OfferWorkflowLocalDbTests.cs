using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class OfferWorkflowLocalDbTests
{
    [LocalDbFact]
    public async Task ScopedDrafterCannotPublishAndManagerCanOnlyReviewAfterOwner()
    {
        await using var seed = Phase02SqlFixture.Context();
        var order = await Phase02SqlFixture.AddOrderAsync(seed);
        var marketer = new KafeUser { Id = Guid.NewGuid() };
        var manager = new KafeUser { Id = Guid.NewGuid() };
        var writeRole = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        var reviewRole = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        seed.AddRange(marketer, manager, writeRole, reviewRole,
            new Permission { Key = "Offers.Draft" }, new Permission { Key = "Offers.Review" },
            new RolePermission { RoleId = writeRole.Id, PermissionKey = "Offers.Draft" },
            new RolePermission { RoleId = reviewRole.Id, PermissionKey = "Offers.Review" },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = marketer.Id, RoleId = writeRole.Id, BranchId = order.Branch },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = manager.Id, RoleId = reviewRole.Id, BranchId = order.Branch });
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var localDate = DateOnly.FromDateTime(Phase02SqlFixture.Noon.UtcDateTime);
        var draft = new OfferDraft(order.Branch, localDate, localDate.AddDays(2), new(8,0), new(12,0), 1700, 6);
        var limits = new OfferLimits(1000, 4500);

        await using var invalid = Phase02SqlFixture.Context();
        Assert.Equal(OfferWriteOutcome.Invalid, (await new OfferWorkflow(invalid, clock)
            .DraftAsync(marketer.Id, draft with { DiscountBasisPoints = 999 }, limits)).Outcome);
        await using var drafts = Phase02SqlFixture.Context();
        var create = await new OfferWorkflow(drafts, clock).DraftAsync(marketer.Id, draft, limits);
        Assert.Equal(OfferWriteOutcome.Created, create.Outcome);
        var offerId = create.OfferId!.Value;

        async Task<OfferWriteOutcome> Review(Guid by, ManagerOfferCommand decision)
        {
            await using var db = Phase02SqlFixture.Context();
            return await new OfferWorkflow(db, clock).ManagerReviewAsync(by, offerId, decision);
        }
        Assert.Equal(OfferWriteOutcome.Forbidden, await Review(marketer.Id, ManagerOfferCommand.Approve));
        Assert.Equal(OfferWriteOutcome.OutOfOrder, await Review(manager.Id, ManagerOfferCommand.Approve));
        await using var owner = Phase02SqlFixture.Context();
        Assert.Equal(OfferWriteOutcome.Updated, await new OfferWorkflow(owner, clock).OwnerReviewAsync(order.Owner, offerId, true));
        Assert.Equal(OfferWriteOutcome.Updated, await Review(manager.Id, ManagerOfferCommand.Approve));
        Assert.Equal(OfferWriteOutcome.Updated, await Review(manager.Id, ManagerOfferCommand.Stop));
        Assert.Equal(OfferWriteOutcome.Unchanged, await Review(manager.Id, ManagerOfferCommand.Stop));
        await using var read = Phase02SqlFixture.Context();
        var final = await read.Set<BranchOffer>().SingleAsync(x => x.Id == offerId);
        Assert.Equal(draft.DiscountBasisPoints, final.DiscountBasisPoints);
        Assert.Equal(draft.QuotaPerWindow, final.QuotaPerWindow);
        Assert.NotNull(final.StoppedUtc);
        Assert.Equal(4, await read.Set<AuditRecord>().CountAsync(x => x.TargetId == offerId));
        Assert.True(await read.Set<Purchase>().AnyAsync(x => x.Id == order.Purchase));
    }
}
