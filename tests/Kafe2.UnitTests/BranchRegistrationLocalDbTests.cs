using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class BranchRegistrationLocalDbTests
{
    [LocalDbFact]
    public async Task VerifiedOwnerCanOpenDraftAndScopedMarketerCannotPublishOrCrossCities()
    {
        await using var seed = Phase02SqlFixture.Context();
        var owner = new KafeUser { Id = Guid.NewGuid(), PhoneNumberConfirmed = true, PhoneNumber = "+000000000001" };
        var marketer = new KafeUser { Id = Guid.NewGuid() };
        var unknown = new KafeUser { Id = Guid.NewGuid() };
        var city = new City { Id = Guid.NewGuid(), Name = "Synthetic registration city" };
        var remote = new City { Id = Guid.NewGuid(), Name = "Synthetic other city" };
        var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
        seed.AddRange(owner, marketer, unknown, city, remote, role, new Permission { Key = "Branch.RegisterMarketer" },
            new RolePermission { RoleId = role.Id, PermissionKey = "Branch.RegisterMarketer" },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = marketer.Id, RoleId = role.Id, CityId = city.Id });
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        var r = new BranchRegistrationRequest(Guid.NewGuid(), owner.Id, city.Id, VenueType.Cafe, "Synthetic cafe",
            "Synthetic address", 28.9m, 50.8m);
        await using var unauthorized = Phase02SqlFixture.Context();
        Assert.Equal(BranchRegistrationOutcome.Forbidden, (await new BranchRegistrationWriter(unauthorized, clock)
            .RegisterAsync(unknown.Id, r)).Outcome);
        await using var foreign = Phase02SqlFixture.Context();
        Assert.Equal(BranchRegistrationOutcome.Forbidden, (await new BranchRegistrationWriter(foreign, clock)
            .RegisterAsync(marketer.Id, r with { CityId = remote.Id })).Outcome);
        await using var l = Phase02SqlFixture.Context();
        await using var rr = Phase02SqlFixture.Context();
        var responses = await Task.WhenAll(new BranchRegistrationWriter(l, clock).RegisterAsync(marketer.Id, r),
            new BranchRegistrationWriter(rr, clock).RegisterAsync(marketer.Id, r));
        var created = Assert.Single(responses, x => x.Outcome == BranchRegistrationOutcome.Created);
        Assert.Equal(created.BranchId, Assert.Single(responses, x => x.Outcome == BranchRegistrationOutcome.Replayed).BranchId);
        await using var check = Phase02SqlFixture.Context();
        var original = (await check.Branches.FindAsync(created.BranchId))!;
        Assert.Equal(ReviewState.Pending, original.OwnerAcceptance);
        Assert.Equal(ReviewState.Pending, original.MapReview);
        Assert.Null(await new PublicBranchReader(check).FindAsync(original.Id));
        await using var self = Phase02SqlFixture.Context();
        var own = await new BranchRegistrationWriter(self, clock).RegisterAsync(owner.Id, r with { RequestId = Guid.NewGuid(), Latitude = null, Longitude = null });
        Assert.Equal(BranchRegistrationOutcome.Created, own.Outcome);
        await using var verify = Phase02SqlFixture.Context();
        Assert.Equal(ReviewState.Accepted, (await verify.Branches.FindAsync(own.BranchId))!.OwnerAcceptance);
        Assert.Null(await new PublicBranchReader(verify).FindAsync(own.BranchId!.Value));
    }
}
