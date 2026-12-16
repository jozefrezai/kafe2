using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class SandboxScheduledJobSweepTests
{
    [LocalDbFact]
    public async Task RestartReclaimsExpiredLeaseWithoutReleasingTheTableTwice()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var booking = (await seed.Bookings.FindAsync(data.Booking))!;
        var start = Phase02SqlFixture.Noon.AddDays(-40);
        booking.StartsUtc = start;
        booking.VisitEndsUtc = booking.BlocksUntilUtc = start.AddHours(1);
        var job = new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"booking-table-release:{booking.Id:N}",
            TargetId = booking.Id, Kind = "booking-table-release", State = JobState.Leased, Attempts = 1,
            NextAttemptUtc = start.AddMinutes(30), LeaseToken = Guid.NewGuid(), LeaseExpiresUtc = start.AddMinutes(32) };
        seed.Add(job);
        await seed.SaveChangesAsync();

        var oldHost = new SandboxScheduledJobSweep(new FixtureFactory(), new Phase02SqlFixture.FixedClock(start.AddMinutes(31)));
        Assert.Equal(NoShowJobOutcome.NoWork, (await oldHost.RunOnceAsync()).VisitDeadline);
        var restartedHost = new SandboxScheduledJobSweep(new FixtureFactory(), new Phase02SqlFixture.FixedClock(start.AddMinutes(32)));
        Assert.Equal(NoShowJobOutcome.Completed, (await restartedHost.RunOnceAsync()).VisitDeadline);
        Assert.Equal(NoShowJobOutcome.NoWork, (await restartedHost.RunOnceAsync()).VisitDeadline);
        await using var read = Phase02SqlFixture.Context();
        var after = (await read.Set<ScheduledJob>().FindAsync(job.Id))!;
        Assert.Equal(JobState.Completed, after.State);
        Assert.Equal(2, after.Attempts);
        Assert.Null(after.LeaseToken);
        Assert.Equal(BookingState.Confirmed, (await read.Bookings.FindAsync(booking.Id))!.State);
        Assert.Equal(1, await read.Set<OutboxEvent>().CountAsync(e => e.EventKey.StartsWith($"booking-table-released:{booking.Id:N}:")));
    }

    [Fact]
    public async Task SweepRejectsNonSandboxBeforeAttemptingSql()
    {
        var sweep = new SandboxScheduledJobSweep(new UnapprovedFactory(), TimeProvider.System);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await sweep.RunOnceAsync());
        Assert.Contains("isolated", error.Message);
    }

    private sealed class FixtureFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() => Phase02SqlFixture.Context();
    }

    private sealed class UnapprovedFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(
                @"Server=(localdb)\MSSQLLocalDB;Database=NotAKafeTest;Integrated Security=true").Options);
    }
}
