using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class HoldExpiryLocalDbTests
{
    [LocalDbFact]
    public async Task ExpiryRequiresDefinitiveBankOutcomeAndIsAppliedOnlyOnce()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var now = Phase02SqlFixture.Noon;
        var booking = await seed.Bookings.FindAsync(data.Booking);
        Assert.NotNull(booking);
        booking.State = BookingState.Held;
        booking.HoldExpiresUtc = now.AddMinutes(5);
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = data.Purchase,
            RequestedById = data.Customer, RequestKey = Guid.NewGuid(), NominalRial = 100_000,
            TotalRial = 90_000, GatewayRial = 90_000, State = PaymentState.Uncertain };
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = payment.Id, ProviderCode = "stub",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = now, State = PaymentState.Uncertain };
        seed.AddRange(payment, attempt);
        await seed.SaveChangesAsync();

        await using var early = Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.NotDue, await new HoldExpiryWriter(early, new Phase02SqlFixture.FixedClock(now.AddMinutes(4)))
            .TryExpireAsync(data.Booking));
        var due = new Phase02SqlFixture.FixedClock(now.AddMinutes(5));
        await using var pending = Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.AwaitBankInquiry, await new HoldExpiryWriter(pending, due).TryExpireAsync(data.Booking));

        payment.State = attempt.State = PaymentState.Declined; // confirmed synthetic bank response fixture
        await seed.SaveChangesAsync();
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var outcomes = await Task.WhenAll(new HoldExpiryWriter(left, due).TryExpireAsync(data.Booking),
            new HoldExpiryWriter(right, due).TryExpireAsync(data.Booking));
        Assert.Single(outcomes, x => x == HoldExpiryOutcome.Expired);
        Assert.Single(outcomes, x => x == HoldExpiryOutcome.AlreadyExpired);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(BookingState.Expired, (await check.Bookings.FindAsync(data.Booking))!.State);
        Assert.Equal(1, await check.Set<OutboxEvent>().CountAsync(x => x.EventKey == $"booking-hold-expired:{data.Booking:N}"));
    }

    [LocalDbFact]
    public async Task VerifiedBankFundsPreventReleaseOfTheTable()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var now = Phase02SqlFixture.Noon;
        var booking = await seed.Bookings.FindAsync(data.Booking);
        Assert.NotNull(booking);
        booking.State = BookingState.Held;
        booking.HoldExpiresUtc = now.AddMinutes(-1);
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = data.Purchase, RequestedById = data.Customer,
            RequestKey = Guid.NewGuid(), NominalRial = 100_000, TotalRial = 90_000, GatewayRial = 90_000, State = PaymentState.Verifying };
        seed.AddRange(payment, new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = payment.Id, ProviderCode = "stub",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = now.AddMinutes(-10), FundsReceivedUtc = now,
            State = PaymentState.Received });
        await seed.SaveChangesAsync();
        await using var expire = Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.AwaitFundsReconciliation, await new HoldExpiryWriter(expire, new Phase02SqlFixture.FixedClock(now))
            .TryExpireAsync(data.Booking));
        Assert.False(await expire.Set<OutboxEvent>().AnyAsync(x => x.EventKey == $"booking-hold-expired:{data.Booking:N}"));
    }
}
