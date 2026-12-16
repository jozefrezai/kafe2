using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class CapacityCalendarLocalDbTests
{
    [LocalDbFact]
    public async Task OwnerClosuresDoNotBumpReservationsAndOnlyOneCheckoutCanConsumeLastItem()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now);
        var branch = (await seed.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.8m;
        var offer = await seed.Set<BranchOffer>().SingleAsync(o => o.BranchId == branch.Id);
        offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
        offer.QuotaPerWindow = 8;
        var seat = await seed.SeatResources.SingleAsync(s => s.BranchId == branch.Id);
        var alternate = new SeatResource { Id = Guid.NewGuid(), BranchId = branch.Id, Label = "Other synthetic seat",
            Seats = 2, OnlineSeats = 2, DefaultVisitMinutes = 60 };
        var shopper = new KafeUser { Id = Guid.NewGuid() };
        var category = new MenuCategory { Id = Guid.NewGuid(), BranchId = branch.Id, Name = "Synthetic" };
        var item = new MenuItem { Id = Guid.NewGuid(), BranchId = branch.Id, CategoryId = category.Id, Kind = MenuItemKind.Bundle,
            Name = "One synthetic bundle", IsActive = true, PreparationMinutes = 10 };
        var variant = new MenuVariant { Id = Guid.NewGuid(), BranchId = branch.Id, ItemId = item.Id, SizeName = "Small" };
        var component = new MenuItem { Id = Guid.NewGuid(), BranchId = branch.Id, CategoryId = category.Id, Kind = MenuItemKind.Product,
            Name = "One synthetic serving", IsActive = true, PreparationMinutes = 20 };
        var componentVariant = new MenuVariant { Id = Guid.NewGuid(), BranchId = branch.Id, ItemId = component.Id,
            SizeName = "Component", StockOnHand = 1 };
        var wallet1 = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Other };
        var wallet2 = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = shopper.Id };
        foreach (var kind in new[] { LedgerAccountKind.GatewayClearing, LedgerAccountKind.OrderPrepayment })
            if (!await seed.Set<LedgerAccount>().AnyAsync(a => a.Kind == kind))
                seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = kind });
        seed.AddRange(alternate, shopper, category, item, variant, wallet1, wallet2, component, componentVariant, new MenuBundlePart { BranchId = branch.Id, BundleItemId = item.Id, VariantId = componentVariant.Id, Quantity = 1 },
            new MenuVariantPrice { Id = Guid.NewGuid(), VariantId = variant.Id, PriceRial = 100_000, EffectiveFromUtc = now.AddDays(-1) },
            new MenuServingWindow { Id = Guid.NewGuid(), BranchId = branch.Id, ItemId = item.Id, Weekday = now.DayOfWeek,
                FromLocal = new(13, 0), UntilLocal = new(16, 0) },
            new OperatingHours { Id = Guid.NewGuid(), BranchId = branch.Id, Weekday = now.DayOfWeek, OpensAt = new(8, 0), ClosesAt = new(22, 0) });
        await seed.SaveChangesAsync();

        var close = new CalendarBlock(Guid.NewGuid(), branch.Id, null, now, now.AddMinutes(40));
        await using var conflict = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Collision, await new CapacityCalendarWriter(conflict, clock).BlockAsync(data.Owner, close));
        await using var foreign = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Forbidden, await new CapacityCalendarWriter(foreign, clock).BlockAsync(data.Other, close));
        var walkIn = new CalendarBlock(Guid.NewGuid(), branch.Id, seat.Id, now.AddHours(1), now.AddHours(2), OccupancyKind.WalkIn);
        await using var occupied = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Recorded, await new CapacityCalendarWriter(occupied, clock).BlockAsync(data.Owner, walkIn));
        await using var replayed = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Replayed, await new CapacityCalendarWriter(replayed, clock).BlockAsync(data.Owner, walkIn));

        var r = new CheckoutStartRequest(Guid.NewGuid(), branch.Id, offer.Id, seat.Id, now.AddHours(2), 2,
            PurchaseKind.Preorder, 0, [new CheckoutItem(variant.Id, 1)], 0);
        await using var calendar = Phase02SqlFixture.Context();
        var preview = await new AvailabilityGridReader(calendar, clock).ReadAsync(branch.Id, offer.Id, DateOnly.FromDateTime(now.DateTime), 2);
        Assert.NotNull(preview);
        Assert.Equal(alternate.Id, Assert.Single(Assert.Single(preview!.Slots,
            x => x.StartsUtc == now.AddMinutes(90)).Tables).SeatId);
        Assert.Empty((await new AvailabilityGridReader(calendar, clock).ReadAsync(branch.Id, offer.Id,
            DateOnly.FromDateTime(now.DateTime), 20))!.Slots);
        await using var wrongTime = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.Invalid, (await new CheckoutStarter(wrongTime, clock)
            .StartAsync(data.Other, r with { StartsUtc = now.AddHours(5) })).Outcome);
        await using var l = Phase02SqlFixture.Context();
        var a = await new CheckoutStarter(l, clock).StartAsync(data.Other, r);
        await using var rr = Phase02SqlFixture.Context();
        var b = await new CheckoutStarter(rr, clock).StartAsync(shopper.Id, r with { SelectedSeatId = alternate.Id, RequestKey = Guid.NewGuid() });
        Assert.Equal(CheckoutStartOutcome.Started, a.Outcome);
        Assert.Equal(CheckoutStartOutcome.Started, b.Outcome);
        var bank = new CheckoutSandboxFlow(new LocalFactory(), clock);
        var attemptA = await bank.BeginAsync(data.Other, a.PaymentId!.Value);
        var attemptB = await bank.BeginAsync(shopper.Id, b.PaymentId!.Value);
        Assert.Equal(SandboxCheckoutOutcome.Ready, attemptA.Outcome);
        Assert.Equal(SandboxCheckoutOutcome.Ready, attemptB.Outcome);
        Assert.Equal(SandboxCheckoutOutcome.Forbidden, (await bank.RespondAsync(shopper.Id, attemptA.AttemptId!.Value, BankReplyKind.Received)).Outcome);
        var results = await Task.WhenAll(bank.RespondAsync(data.Other, attemptA.AttemptId.Value, BankReplyKind.Received),
            bank.RespondAsync(shopper.Id, attemptB.AttemptId!.Value, BankReplyKind.Received));
        Assert.Single(results, x => x.Reconciliation == CheckoutReconciliationOutcome.Confirmed);
        Assert.Single(results, x => x.Reconciliation == CheckoutReconciliationOutcome.RefundedAfterRelease);
        await using var checkedDb = Phase02SqlFixture.Context();
        Assert.Equal(0, (await checkedDb.Set<MenuVariant>().FindAsync(componentVariant.Id))!.StockOnHand);
        var wallets = new[] { wallet1.Id, wallet2.Id };
        Assert.Equal(90_000, await checkedDb.Set<LedgerEntry>().Where(e => wallets.Contains(e.AccountId) && e.Side == EntrySide.Credit)
            .SumAsync(e => e.AmountRial));

        var paidBooking = (await checkedDb.Bookings.AsNoTracking().Where(x => x.Id == a.BookingId || x.Id == b.BookingId)
            .SingleAsync(x => x.State == BookingState.Confirmed));
        var paid = paidBooking.Id == a.BookingId ? a.PaymentId!.Value : b.PaymentId!.Value;
        var evt = await checkedDb.Set<OutboxEvent>().AsNoTracking().SingleAsync(e => e.EventKey == $"booking-funded:{paid:N}");
        // Persist notice but simulate stopping before storing the consumer's acknowledgement.
        await using var stopped = Phase02SqlFixture.Context();
        Assert.Equal(OperationalNoticeOutcome.Recorded, await new OperationalNotices(stopped, clock).MaterializeAsync(evt.Id));
        var resumed = new OperationalNoticePump(new LocalFactory(), clock);
        Assert.Equal(NoticePumpOutcome.Acknowledged, await resumed.RunOneAsync(evt.Id));
        Assert.Equal(NoticePumpOutcome.NoWork, await new OperationalNoticePump(new LocalFactory(), clock).RunOneAsync(evt.Id));
        var listed = await new OperationalNotices(checkedDb, clock).ReadOwnAsync(paidBooking.CustomerId);
        Assert.Equal("booking-funded", Assert.Single(listed).Template);
        Assert.Empty(await new OperationalNotices(checkedDb, clock).ReadOwnAsync(data.Owner));
        var summary = await new BranchOperationsReader(checkedDb).ReadAsync(data.Owner, branch.Id, now, now.AddDays(1));
        Assert.Equal(3, summary!.Bookings);
        Assert.Null(await new BranchOperationsReader(checkedDb).ReadAsync(shopper.Id, branch.Id, now, now.AddDays(1)));
        await using var outsideService = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.OfferUnavailable, (await new BookingRescheduleWriter(outsideService, clock)
            .MoveAsync(paidBooking.CustomerId, new(Guid.NewGuid(), paidBooking.Id, paidBooking.StartsUtc,
                now.AddHours(5), paidBooking.SeatResourceId))).Outcome);
        await using var movePreorder = Phase02SqlFixture.Context();
        var movedAt = paidBooking.StartsUtc.AddMinutes(30);
        Assert.Equal(RescheduleOutcome.Moved, (await new BookingRescheduleWriter(movePreorder, clock)
            .MoveAsync(paidBooking.CustomerId, new(Guid.NewGuid(), paidBooking.Id, paidBooking.StartsUtc,
                movedAt, paidBooking.SeatResourceId))).Outcome);
        await using var confirmPreorder = Phase02SqlFixture.Context();
        Assert.Equal(0, (await confirmPreorder.Set<MenuVariant>().FindAsync(componentVariant.Id))!.StockOnHand);
        var repricedAt = movedAt.AddMinutes(15);
        var quoteRequest = new RescheduleRequest(Guid.NewGuid(), paidBooking.Id, movedAt, repricedAt, paidBooking.SeatResourceId);
        await using var reoffer = Phase02SqlFixture.Context();
        (await reoffer.Set<BranchOffer>().FindAsync(offer.Id))!.DiscountBasisPoints = 2000;
        await reoffer.SaveChangesAsync();
        await using var stage = Phase02SqlFixture.Context();
        var staged = await new BookingRescheduleWriter(stage, clock).StageAsync(paidBooking.CustomerId, quoteRequest);
        Assert.Equal(RescheduleOutcome.DestinationHeld, staged.Outcome);
        Assert.Equal(-10_000, staged.DifferenceRial);
        await using var pending = Phase02SqlFixture.Context();
        Assert.Equal(movedAt, (await pending.Bookings.FindAsync(paidBooking.Id))!.StartsUtc);
        await using var accept = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Accepted, (await new RescheduleQuoteWriter(accept, clock).AcceptAsync(
            paidBooking.CustomerId, paidBooking.Id, quoteRequest.RequestId, -10_000)).Outcome);
        await using var apply = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Moved, (await new RescheduleQuoteWriter(apply, clock).ApplyWalletAsync(
            paidBooking.CustomerId, paidBooking.Id, quoteRequest.RequestId, -10_000)).Outcome);
        await using var changed = Phase02SqlFixture.Context();
        Assert.Equal(repricedAt, (await changed.Bookings.FindAsync(paidBooking.Id))!.StartsUtc);
        Assert.Equal(0, (await changed.Set<MenuVariant>().FindAsync(componentVariant.Id))!.StockOnHand);
        var buyerWallet = await changed.Set<LedgerAccount>().SingleAsync(a => a.Kind == LedgerAccountKind.CustomerWallet &&
            a.CustomerId == paidBooking.CustomerId);
        Assert.Equal(10_000, await changed.Set<LedgerEntry>().Where(e => e.AccountId == buyerWallet.Id && e.Side == EntrySide.Credit)
            .SumAsync(e => e.AmountRial));
        var visitClock = new Phase02SqlFixture.FixedClock(repricedAt.AddMinutes(2));
        var digest = new VisitCredentialHasher(Enumerable.Repeat((byte)81, 32).ToArray());
        var policy = new Kafe2.Application.Fulfillment.VisitDeadlines();
        await using var issue = Phase02SqlFixture.Context();
        var code = await new VisitCredentialIssueWriter(issue, visitClock, digest).IssueAsync(paidBooking.CustomerId, paidBooking.Id, policy, false);
        Assert.Equal(VisitCredentialIssueOutcome.Issued, code.Outcome);
        await using var duplicate = Phase02SqlFixture.Context();
        Assert.Equal(VisitCredentialIssueOutcome.AlreadyIssued, (await new VisitCredentialIssueWriter(duplicate, visitClock, digest)
            .IssueAsync(paidBooking.CustomerId, paidBooking.Id, policy, false)).Outcome);
        await using var entry = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.Recorded, await new VisitEntryWriter(entry, visitClock, digest)
            .RecordAsync(data.Owner, branch.Id, paidBooking.Id, EntryCredentialKind.ShortCode, code.Pin!, policy));
        await using var reused = Phase02SqlFixture.Context();
        Assert.Equal(EntryOutcome.AlreadyRecorded, await new VisitEntryWriter(reused, visitClock, digest)
            .RecordAsync(data.Owner, branch.Id, paidBooking.Id, EntryCredentialKind.Qr, code.Qr!, policy));
    }

    [LocalDbFact]
    public async Task WeeklyHoursProtectExistingBookingsAndCatchOvernightOverlap()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now.AddHours(-2));
        await using var overlap = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Invalid, await new WeeklyHoursWriter(overlap, clock).ReplaceAsync(data.Owner, data.Branch,
            [new(DayOfWeek.Saturday, new(23,0), new(1,0)), new(DayOfWeek.Sunday, new(0,0), new(3,0))]));
        await using var closed = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Collision, await new WeeklyHoursWriter(closed, clock).ReplaceAsync(data.Owner, data.Branch,
            [new(now.DayOfWeek, new(13,0), new(22,0))]));
        await using var valid = Phase02SqlFixture.Context();
        var overnight = new WeeklyOpening(now.DayOfWeek, new(11,0), new(2,0));
        Assert.Equal(CalendarWriteOutcome.Recorded, await new WeeklyHoursWriter(valid, clock).ReplaceAsync(data.Owner, data.Branch,
            [overnight]));
        await using var repeat = Phase02SqlFixture.Context();
        Assert.Equal(CalendarWriteOutcome.Replayed, await new WeeklyHoursWriter(repeat, clock).ReplaceAsync(data.Owner, data.Branch,
            [overnight]));
        Assert.Equal(BookingState.Confirmed, (await repeat.Bookings.FindAsync(data.Booking))!.State);
    }


    [LocalDbFact]
    public async Task ThirtyMinuteReleaseLetsNewCustomerBookWithoutMarkingOldCustomerAbsent()
    {
        await using var seed = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(seed);
        var branch = (await seed.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.8m;
        var offer = await seed.Set<BranchOffer>().SingleAsync(o => o.BranchId == branch.Id);
        offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
        offer.QuotaPerWindow = 8;
        var original = (await seed.Bookings.FindAsync(data.Booking))!;
        var start = Phase02SqlFixture.Noon;
        var key = new VisitCredentialHasher(Enumerable.Repeat((byte)73, 32).ToArray());
        const string pin = "159357";
        seed.AddRange(new OperatingHours { Id = Guid.NewGuid(), BranchId = branch.Id, Weekday = start.DayOfWeek,
            OpensAt = new(8,0), ClosesAt = new(22,0) }, new EntryCredential { Id = Guid.NewGuid(), BookingId = original.Id,
            Kind = EntryCredentialKind.ShortCode, SecretDigest = key.Digest(original.Id, EntryCredentialKind.ShortCode, pin),
            ExpiresUtc = start.AddHours(1) });
        await seed.SaveChangesAsync();

        var early = new Phase02SqlFixture.FixedClock(start.AddMinutes(29).AddSeconds(59));
        var request = new CheckoutStartRequest(Guid.NewGuid(), branch.Id, offer.Id, original.SeatResourceId,
            start.AddMinutes(45), 2, PurchaseKind.PrepaidCredit, 100_000, null, 0);
        await using var checkEarly = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.CapacityUnavailable, (await new CheckoutStarter(checkEarly, early)
            .StartAsync(data.Other, request)).Outcome);
        await using var wait = Phase02SqlFixture.Context();
        Assert.Equal(LateTableOutcome.TooEarly, await new LateTableReleaseWriter(wait, early).TryReleaseAsync(original.Id));
        var due = new Phase02SqlFixture.FixedClock(start.AddMinutes(30));
        await using var release = Phase02SqlFixture.Context();
        Assert.Equal(LateTableOutcome.Released, await new LateTableReleaseWriter(release, due).TryReleaseAsync(original.Id));
        Assert.Equal(BookingState.Confirmed, (await release.Bookings.FindAsync(original.Id))!.State);
        Assert.False(await release.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == data.Purchase));
        await using var newer = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutStartOutcome.Started, (await new CheckoutStarter(newer, due).StartAsync(data.Other, request)).Outcome);
        await using var visitor = Phase02SqlFixture.Context();
        var arrival = await new VisitEntryWriter(visitor, new Phase02SqlFixture.FixedClock(start.AddMinutes(45)), key)
            .RecordAsync(data.Owner, branch.Id, original.Id, EntryCredentialKind.ShortCode, pin, new Kafe2.Application.Fulfillment.VisitDeadlines());
        Assert.Equal(EntryOutcome.TimingOrCapacity, arrival);
    }
    private sealed class LocalFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() => Phase02SqlFixture.Context();
    }
}