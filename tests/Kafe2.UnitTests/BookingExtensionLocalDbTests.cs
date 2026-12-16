using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class BookingExtensionLocalDbTests
{
    [LocalDbFact]
    public async Task OwnerCannotExtendIntoNextBookingAndOriginalRemains()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var noon = Phase02SqlFixture.Noon;
        var original = (await seed.Bookings.FindAsync(data.Booking))!;
        var next = new Booking { Id = Guid.NewGuid(), BranchId = data.Branch, SeatResourceId = original.SeatResourceId,
            CustomerId = data.Other, PartySize = 2, StartsUtc = noon.AddMinutes(70), VisitEndsUtc = noon.AddMinutes(130),
            BlocksUntilUtc = noon.AddMinutes(130), State = BookingState.Confirmed };
        seed.AddRange(next, Hours(data.Branch));
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(noon.AddMinutes(15));
        await using var strangerRequest = Phase02SqlFixture.Context();
        Assert.Equal(ExtensionOutcome.Forbidden, (await new BookingExtensionWriter(strangerRequest, clock)
            .RequestAsync(data.Other, data.Booking, noon.AddMinutes(80))).Outcome);
        await using var request = Phase02SqlFixture.Context();
        var id = (await new BookingExtensionWriter(request, clock).RequestAsync(data.Customer, data.Booking, noon.AddMinutes(80))).RequestId!.Value;
        await using var strangerDecide = Phase02SqlFixture.Context();
        Assert.Equal(ExtensionOutcome.Forbidden, (await new BookingExtensionWriter(strangerDecide, clock)
            .DecideAsync(data.Other, data.Booking, id, true)).Outcome);
        await using var own = Phase02SqlFixture.Context();
        Assert.Equal(ExtensionOutcome.Conflict, (await new BookingExtensionWriter(own, clock)
            .DecideAsync(data.Owner, data.Booking, id, true)).Outcome);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(noon.AddHours(1), (await check.Bookings.FindAsync(data.Booking))!.BlocksUntilUtc);
        Assert.Equal(noon.AddMinutes(70), (await check.Bookings.FindAsync(next.Id))!.StartsUtc);
        Assert.Equal(ReviewState.Pending, (await check.Set<BookingExtension>().FindAsync(id))!.State);
        Assert.False(await check.Set<OutboxEvent>().AnyAsync(e => e.EventKey == $"booking-extension-approved:{id:N}"));
    }

    [LocalDbFact]
    public async Task TwoApprovalsOnlyExtendOnceWithCleanupAndKeepCredential()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var noon = Phase02SqlFixture.Noon;
        var original = (await seed.Bookings.FindAsync(data.Booking))!;
        original.BlocksUntilUtc = noon.AddMinutes(65);
        var code = new EntryCredential { Id = Guid.NewGuid(), BookingId = data.Booking,
            Kind = EntryCredentialKind.ShortCode, SecretDigest = new string('A', 64), ExpiresUtc = noon.AddMinutes(60) };
        var adjacent = new Booking { Id = Guid.NewGuid(), BranchId = data.Branch, SeatResourceId = original.SeatResourceId,
            CustomerId = data.Other, PartySize = 2, StartsUtc = noon.AddMinutes(85), VisitEndsUtc = noon.AddMinutes(145),
            BlocksUntilUtc = noon.AddMinutes(150), State = BookingState.Confirmed };
        seed.AddRange(code, Hours(data.Branch), adjacent);
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(noon.AddMinutes(20));
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var ask = await Task.WhenAll(new BookingExtensionWriter(first, clock).RequestAsync(data.Customer, data.Booking, noon.AddMinutes(80)),
            new BookingExtensionWriter(second, clock).RequestAsync(data.Customer, data.Booking, noon.AddMinutes(80)));
        var id = Assert.Single(ask, o => o.Outcome == ExtensionOutcome.Pending).RequestId!.Value;
        Assert.Equal(id, Assert.Single(ask, o => o.Outcome == ExtensionOutcome.Replayed).RequestId);
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var result = await Task.WhenAll(new BookingExtensionWriter(left, clock).DecideAsync(data.Owner, data.Booking, id, true),
            new BookingExtensionWriter(right, clock).DecideAsync(data.Owner, data.Booking, id, true));
        Assert.Single(result, o => o.Outcome == ExtensionOutcome.Approved);
        Assert.Single(result, o => o.Outcome == ExtensionOutcome.Replayed);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(noon.AddMinutes(85), (await check.Bookings.FindAsync(data.Booking))!.BlocksUntilUtc);
        Assert.Equal(noon.AddMinutes(80), (await check.Set<EntryCredential>().FindAsync(code.Id))!.ExpiresUtc);
        var due = await check.Set<ScheduledJob>().Where(j => j.TargetId == data.Booking &&
            (j.Kind == "booking-table-release" || j.Kind == "booking-no-show")).ToListAsync();
        Assert.Equal(2, due.Count);
        Assert.All(due, j => { Assert.Equal(noon.AddMinutes(80), j.NextAttemptUtc); Assert.Equal(JobState.Pending, j.State); });
        await using var earlier = Phase02SqlFixture.Context();
        Assert.Equal(LateTableOutcome.TooEarly, await new LateTableReleaseWriter(earlier,
            new Phase02SqlFixture.FixedClock(noon.AddMinutes(79))).TryReleaseAsync(data.Booking));
        Assert.Equal(1, await check.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"booking-extension-approved:{id:N}"));
    }

    private static OperatingHours Hours(Guid branch) => new() { Id = Guid.NewGuid(), BranchId = branch,
        Weekday = Phase02SqlFixture.Noon.DayOfWeek, OpensAt = new(8, 0), ClosesAt = new(22, 0) };
}
