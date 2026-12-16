using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

internal static class Phase02SqlFixture
{
    internal static readonly DateTimeOffset Noon = new(2026, 12, 14, 8, 30, 0, TimeSpan.Zero);
    internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
    internal static KafeDbContext Context()
    {
        var name = Environment.GetEnvironmentVariable("KAFE2_TEST_DATABASE");
        if (name is null || !System.Text.RegularExpressions.Regex.IsMatch(name, "^Kafe2_Test_Phase01_[a-f0-9]{12}$"))
            throw new InvalidOperationException("Only a dedicated test database is allowed.");
        var cs = new SqlConnectionStringBuilder { DataSource = @"(localdb)\MSSQLLocalDB", InitialCatalog = name,
            IntegratedSecurity = true, ConnectTimeout = 10 };
        return new KafeDbContext(new DbContextOptionsBuilder<KafeDbContext>().UseSqlServer(cs.ConnectionString).Options);
    }
    internal sealed record Bundle(Guid Branch, Guid Owner, Guid Customer, Guid Other, Guid Booking, Guid Purchase, Guid Invoice);
    internal static async Task<Bundle> AddOrderAsync(KafeDbContext db)
    {
        var owner = new KafeUser { Id = Guid.NewGuid() };
        var customer = new KafeUser { Id = Guid.NewGuid() };
        var other = new KafeUser { Id = Guid.NewGuid() };
        var city = new City { Id = Guid.NewGuid(), Name = "Synthetic" };
        var business = new Business { Id = Guid.NewGuid(), OwnerId = owner.Id, Type = VenueType.Cafe };
        var branch = new Branch { Id = Guid.NewGuid(), BusinessId = business.Id, CityId = city.Id };
        var seat = new SeatResource { Id = Guid.NewGuid(), BranchId = branch.Id, Label = "Synthetic Seat",
            Seats = 2, OnlineSeats = 2, DefaultVisitMinutes = 60 };
        var offer = new BranchOffer { Id = Guid.NewGuid(), BranchId = branch.Id, DraftedById = owner.Id,
            DiscountBasisPoints = 1000, FirstLocalDate = DateOnly.FromDateTime(Noon.UtcDateTime),
            LastLocalDate = DateOnly.FromDateTime(Noon.UtcDateTime), StartsAtLocal = new(8,0), EndsAtLocal = new(23,0),
            QuotaPerWindow = 1 };
        var schedule = new CommissionSchedule { Id = Guid.NewGuid(), BranchId = branch.Id, Revision = 1, EffectiveFromUtc = Noon };
        var booking = new Booking { Id = Guid.NewGuid(), BranchId = branch.Id, SeatResourceId = seat.Id,
            CustomerId = customer.Id, PartySize = 2, StartsUtc = Noon, VisitEndsUtc = Noon.AddHours(1),
            BlocksUntilUtc = Noon.AddHours(1), State = BookingState.Confirmed };
        var purchase = new Purchase { Id = Guid.NewGuid(), BookingId = booking.Id, PayerId = customer.Id,
            BranchId = branch.Id, OfferId = offer.Id, CommissionScheduleId = schedule.Id,
            Kind = PurchaseKind.PrepaidCredit, NominalRial = 100_000, PayableRial = 90_000, DiscountBasisPoints = 1000,
            PurchasedUtc = Noon.AddDays(-1) };
        var invoice = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = purchase.Id,
            Revision = 1, IssuedById = owner.Id, NominalRial = 100_000, State = InvoiceState.Issued,
            IssuedUtc = Noon.AddHours(1), AutoAcceptAtUtc = Noon.AddHours(13) };
        db.AddRange(owner, customer, other, city, business, branch, seat, offer, schedule, booking, purchase, invoice,
            new CommissionTier { Id=Guid.NewGuid(),ScheduleId=schedule.Id,MinimumRialInclusive=0,RateBasisPoints=800 });
        await db.SaveChangesAsync();
        return new(branch.Id, owner.Id, customer.Id, other.Id, booking.Id, purchase.Id, invoice.Id);
    }
}

public sealed class InvoiceLifecycleLocalDbTests
{
    [LocalDbFact]
    public async Task DisputedInvoiceCannotAcceptAndRepeatedDisputeDoesNotDuplicateEvents()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var before = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon.AddHours(2));
        var after = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon.AddHours(14));
        await using var unauthorized = Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.Forbidden, await new InvoiceLifecycleWriter(unauthorized, before)
            .AcceptAsync(data.Purchase, data.Invoice, data.Other));
        await using var early = Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.TooEarly, await new InvoiceLifecycleWriter(early, before).AutoAcceptAsync(data.Purchase, data.Invoice));
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(
            new InvoiceLifecycleWriter(first, before).DisputeAsync(data.Purchase, data.Invoice, data.Customer, "synthetic private dispute"),
            new InvoiceLifecycleWriter(second, before).DisputeAsync(data.Purchase, data.Invoice, data.Customer, "synthetic private dispute"));
        Assert.Single(results, x => x == InvoiceTransition.Recorded);
        Assert.Single(results, x => x == InvoiceTransition.Replayed);
        await using var delayed = Phase02SqlFixture.Context();
        Assert.Equal(InvoiceTransition.HeldByDispute, await new InvoiceLifecycleWriter(delayed, after).AutoAcceptAsync(data.Purchase, data.Invoice));
        Assert.Equal(1, await delayed.Set<PurchaseCase>().CountAsync(x => x.PurchaseId == data.Purchase));
        var evt = await delayed.Set<OutboxEvent>().SingleAsync(x => x.EventKey == $"invoice-disputed:{data.Invoice:N}");
        Assert.DoesNotContain("synthetic private dispute", evt.PayloadJson);
        Assert.False(await delayed.Set<OutboxEvent>().AnyAsync(x => x.EventKey == $"invoice-accepted:{data.Invoice:N}"));
    }

    [LocalDbFact]
    public async Task TwoAutomaticAcceptsCreateOneFinalInvoiceEvent()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var after = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon.AddHours(13));
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new InvoiceLifecycleWriter(first, after).AutoAcceptAsync(data.Purchase, data.Invoice),
            new InvoiceLifecycleWriter(second, after).AutoAcceptAsync(data.Purchase, data.Invoice));
        Assert.Single(results, x => x == InvoiceTransition.Recorded);
        Assert.Single(results, x => x == InvoiceTransition.Replayed);
        await using var verified = Phase02SqlFixture.Context();
        var invoice = await verified.Set<PurchaseInvoice>().SingleAsync(x => x.Id == data.Invoice);
        Assert.Equal(InvoiceState.Accepted, invoice.State);
        Assert.Equal(after.GetUtcNow(), invoice.FinalizedAtUtc);
        Assert.Equal(1, await verified.Set<OutboxEvent>().CountAsync(x => x.EventKey == $"invoice-accepted:{data.Invoice:N}"));
    }
}

