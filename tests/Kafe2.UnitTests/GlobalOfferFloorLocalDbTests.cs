using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class GlobalOfferFloorLocalDbTests
{
    [LocalDbFact]
    public async Task ChangedFloorGatesNewOrdersButPreservesReplayAndPriorSnapshot()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Requires disposable Windows LocalDB.");
        var name = "Kafe2_Test_Phase01_" + Guid.NewGuid().ToString("N")[..12];
        var connection = $@"Server=(localdb)\MSSQLLocalDB;Database={name};Integrated Security=true;Connect Timeout=10";
        KafeDbContext Context() => new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(connection).Options);
        await using var seed = Context();
        Assert.False(await seed.Database.CanConnectAsync(), "Only a fresh synthetic database may be used.");
        try
        {
            await seed.Database.MigrateAsync();
            var data = await Phase02SqlFixture.AddOrderAsync(seed);
            var now = Phase02SqlFixture.Noon;
            var clock = new Phase02SqlFixture.FixedClock(now);
            var branch = (await seed.Branches.FindAsync(data.Branch))!;
            branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
            branch.Latitude = 28.9m; branch.Longitude = 50.8m;
            var offer = await seed.Set<BranchOffer>().SingleAsync(x => x.BranchId == branch.Id);
            offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
            offer.QuotaPerWindow = 10;
            var seat = await seed.SeatResources.SingleAsync(x => x.BranchId == branch.Id);
            var manager = new KafeUser { Id = Guid.NewGuid() };
            var role = new IdentityRole<Guid> { Id = Guid.NewGuid() };
            if (!await seed.Set<Permission>().AnyAsync(x => x.Key == GlobalOfferFloor.Permission))
                seed.Add(new Permission { Key = GlobalOfferFloor.Permission });
            seed.AddRange(manager, role,
                new RolePermission { RoleId = role.Id, PermissionKey = GlobalOfferFloor.Permission },
                new ScopedRoleAssignment { Id = Guid.NewGuid(), UserId = manager.Id, RoleId = role.Id },
                new OperatingHours { Id = Guid.NewGuid(), BranchId = branch.Id, Weekday = now.DayOfWeek,
                    OpensAt = new(8,0), ClosesAt = new(23,0) });
            await seed.SaveChangesAsync();

            var request = new CheckoutStartRequest(Guid.NewGuid(), branch.Id, offer.Id, seat.Id,
                now.AddHours(2), 2, PurchaseKind.PrepaidCredit, 100_000, [], 0);
            await using var first = Context();
            var old = await new CheckoutStarter(first, clock).StartAsync(data.Other, request);
            Assert.Equal(CheckoutStartOutcome.Started, old.Outcome);
            Assert.Equal(90_000, old.TotalRial);

            var actor = new OrganizationSessionPrincipal(manager.Id, now.AddHours(1));
            await using var change = Context();
            var raised = await new GlobalOfferFloorStore(change, clock).AppendAsync(actor, OrganizationPortalRole.Manager,
                Guid.NewGuid(), 0, 12.75m);
            Assert.Equal(FloorWrite.Appended, raised.Status);
            await using var search = Context();
            Assert.Empty(await new PublicOfferSearch(search, clock).BrowseAsync(new OfferSearch(branch.CityId,null,
                OfferSort.Discount,null,null), default));
            await using var retry = Context();
            var replay = await new CheckoutStarter(retry, clock).StartAsync(data.Other, request);
            Assert.Equal(CheckoutStartOutcome.Replayed, replay.Outcome);
            Assert.Equal(old.BookingId, replay.BookingId);
            var newRequest = request with { RequestKey = Guid.NewGuid(), StartsUtc = now.AddHours(4) };
            await using var blocked = Context();
            Assert.Equal(CheckoutStartOutcome.OfferUnavailable,
                (await new CheckoutStarter(blocked, clock).StartAsync(data.Customer, newRequest)).Outcome);

            // The same old request can still replay; an entirely new paid order reads the new floor.
            await using var lower = Context();
            var lowered = await new GlobalOfferFloorStore(lower, clock).AppendAsync(actor, OrganizationPortalRole.Manager,
                Guid.NewGuid(), 1, 5m);
            Assert.Equal(FloorWrite.Appended, lowered.Status);
            await using var second = Context();
            var next = await new CheckoutStarter(second, clock).StartAsync(data.Customer, newRequest);
            Assert.Equal(CheckoutStartOutcome.Started, next.Outcome);
            await using var verify = Context();
            foreach (var (bookingId, revision, effective) in new[]{ (old.BookingId,0,1000), (next.BookingId,2,500) })
            {
                var purchase = await verify.Set<Purchase>().SingleAsync(x => x.BookingId == bookingId);
                Assert.Equal(90_000, purchase.PayableRial);
                using var snapshot = JsonDocument.Parse(purchase.PolicySnapshotJson);
                Assert.Equal(revision, snapshot.RootElement.GetProperty("GlobalOfferFloorRevision").GetInt32());
                Assert.Equal(effective, snapshot.RootElement.GetProperty("EffectiveMinimumDiscountBasisPoints").GetInt32());
            }
        }
        finally
        {
            // Name is generated above, never received from an external configuration.
            await seed.Database.EnsureDeletedAsync();
        }
    }
}
