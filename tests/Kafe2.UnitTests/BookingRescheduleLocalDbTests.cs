using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class BookingRescheduleLocalDbTests
{
    [LocalDbFact]
    public async Task PaidFiveToSixMovesOnceAndStillHasTheSamePayerAndOrder()
    {
        var data = await ArrangeAsync(true);
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat);
        await using var denied = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.Forbidden, (await new BookingRescheduleWriter(denied, Clock)
            .MoveAsync(data.Bundle.Other, r)).Outcome);
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new BookingRescheduleWriter(left, Clock).MoveAsync(data.Bundle.Customer, r),
            new BookingRescheduleWriter(right, Clock).MoveAsync(data.Bundle.Customer, r));
        Assert.Single(results, x => x.Outcome == RescheduleOutcome.Moved);
        Assert.Single(results, x => x.Outcome == RescheduleOutcome.Replayed);
        await using var check = Phase02SqlFixture.Context();
        var b = (await check.Bookings.FindAsync(data.Bundle.Booking))!;
        Assert.Equal(New, b.StartsUtc);
        var due = await check.Set<ScheduledJob>().Where(j => j.TargetId == data.Bundle.Booking &&
            (j.Kind == "booking-table-release" || j.Kind == "booking-no-show")).ToDictionaryAsync(j => j.Kind);
        Assert.Equal(New.AddMinutes(30), due["booking-table-release"].NextAttemptUtc);
        Assert.Equal(New.AddMinutes(60), due["booking-no-show"].NextAttemptUtc);
        Assert.Equal(New.AddMinutes(65), b.BlocksUntilUtc);
        Assert.Equal(data.Bundle.Customer, (await check.Set<Purchase>().FindAsync(data.Bundle.Purchase))!.PayerId);
        Assert.Equal(90_000, (await check.Set<Purchase>().FindAsync(data.Bundle.Purchase))!.PayableRial);
        Assert.Equal(1, await check.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"booking-rescheduled:{b.Id:N}:{r.RequestId:N}"));
    }

    [LocalDbFact]
    public async Task BlockedCapacityOrDifferentPriceDoesNotReleaseFive()
    {
        var data = await ArrangeAsync(true);
        await using var setup = Phase02SqlFixture.Context();
        var purchase = (await setup.Set<Purchase>().FindAsync(data.Bundle.Purchase))!;
        var alternative = new BranchOffer { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch, DraftedById = data.Bundle.Owner,
            DiscountBasisPoints = 2000, FirstLocalDate = DateOnly.FromDateTime(Old.UtcDateTime),
            LastLocalDate = DateOnly.FromDateTime(Old.UtcDateTime), StartsAtLocal = new(8, 0), EndsAtLocal = new(23, 0),
            QuotaPerWindow = 2, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted };
        setup.Add(alternative);
        await setup.SaveChangesAsync();
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat, alternative.Id);
        await using var quoted = Phase02SqlFixture.Context();
        var quote = await new BookingRescheduleWriter(quoted, Clock).MoveAsync(data.Bundle.Customer, r);
        Assert.Equal(RescheduleOutcome.RequiresRepricing, quote.Outcome);
        Assert.Equal(-10_000, quote.DifferenceRial);
        var conflicting = new SeatOccupancy { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch, SeatResourceId = data.Seat,
            Kind = OccupancyKind.WalkIn, StartsUtc = New, EndsUtc = New.AddHours(1) };
        setup.Add(conflicting);
        await setup.SaveChangesAsync();
        await using var conflict = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.CapacityUnavailable, (await new BookingRescheduleWriter(conflict, Clock)
            .MoveAsync(data.Bundle.Customer, r with { DestinationOfferId = null })).Outcome);
        await using var check = Phase02SqlFixture.Context();
        var b = (await check.Bookings.FindAsync(data.Bundle.Booking))!;
        Assert.Equal(Old, b.StartsUtc);
        Assert.Equal(BookingState.Confirmed, b.State);
        Assert.Equal(purchase.OfferId, (await check.Set<Purchase>().FindAsync(purchase.Id))!.OfferId);
        Assert.False(await check.Set<OutboxEvent>().AnyAsync(e => e.EventKey == $"booking-rescheduled:{b.Id:N}:{r.RequestId:N}"));
    }

    [LocalDbFact]
    public async Task ConfirmedStatusAloneCannotMoveWithoutConfirmedFunds()
    {
        var data = await ArrangeAsync(false);
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat);
        await using var edit = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.PaymentUnconfirmed, (await new BookingRescheduleWriter(edit, Clock)
            .MoveAsync(data.Bundle.Customer, r)).Outcome);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(Old, (await check.Bookings.FindAsync(data.Bundle.Booking))!.StartsUtc);
    }


    [LocalDbFact]
    public async Task RepricedDestinationIsHeldExactlyOnceAndExpiryLeavesOriginalAndMoneyAlone()
    {
        var data = await ArrangeAsync(true);
        var otherOffer = new BranchOffer { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch,
            DraftedById = data.Bundle.Owner, DiscountBasisPoints = 2000, FirstLocalDate = DateOnly.FromDateTime(Old.UtcDateTime),
            LastLocalDate = DateOnly.FromDateTime(Old.UtcDateTime), StartsAtLocal = new(8, 0), EndsAtLocal = new(23, 0),
            QuotaPerWindow = 1, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted };
        await using (var seed = Phase02SqlFixture.Context())
        {
            seed.Add(otherOffer);
            await seed.SaveChangesAsync();
        }
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat, otherOffer.Id);
        await using var a = Phase02SqlFixture.Context();
        await using var b = Phase02SqlFixture.Context();
        var staged = await Task.WhenAll(new BookingRescheduleWriter(a, Clock).StageAsync(data.Bundle.Customer, r),
            new BookingRescheduleWriter(b, Clock).StageAsync(data.Bundle.Customer, r));
        Assert.All(staged, x => { Assert.Equal(RescheduleOutcome.DestinationHeld, x.Outcome); Assert.Equal(-10_000, x.DifferenceRial); });
        var id = staged[0].DestinationHoldId!.Value;
        Assert.Equal(id, staged[1].DestinationHoldId);
        Assert.Equal(Clock.GetUtcNow().AddMinutes(10), staged[1].ExpiresUtc);
        await using var outsider = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Forbidden, (await new RescheduleQuoteWriter(outsider, Clock)
            .AcceptAsync(data.Bundle.Other, r.BookingId, r.RequestId, -10_000)).Outcome);
        await using var wrong = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Changed, (await new RescheduleQuoteWriter(wrong, Clock)
            .AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, +10_000)).Outcome);
        await using var q1 = Phase02SqlFixture.Context();
        await using var q2 = Phase02SqlFixture.Context();
        var quotes = await Task.WhenAll(new RescheduleQuoteWriter(q1, Clock).AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000),
            new RescheduleQuoteWriter(q2, Clock).AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000));
        Assert.Single(quotes, x => x.Outcome == RescheduleQuoteOutcome.Accepted);
        Assert.Single(quotes, x => x.Outcome == RescheduleQuoteOutcome.Replayed);
        Assert.All(quotes, x => { Assert.Equal(90_000, x.OldPayableRial); Assert.Equal(80_000, x.NewPayableRial);
            Assert.Equal(RescheduleDifferenceAction.CreditWallet, x.Action); Assert.Equal(id, x.DestinationId); });
        await using var competing = Phase02SqlFixture.Context();
        var conflict = await new CheckoutStarter(competing, Clock).StartAsync(data.Bundle.Other,
            new(Guid.NewGuid(), data.Bundle.Branch, otherOffer.Id, data.Seat, New.AddHours(1).AddMinutes(5), 2,
                PurchaseKind.PrepaidCredit, 100_000, null, 0));
        Assert.Equal(CheckoutStartOutcome.CapacityUnavailable, conflict.Outcome);
        await using var mid = Phase02SqlFixture.Context();
        Assert.Equal(Old, (await mid.Bookings.FindAsync(data.Bundle.Booking))!.StartsUtc);
        Assert.Equal(BookingState.Held, (await mid.Bookings.FindAsync(id))!.State);
        Assert.False(await mid.Set<Purchase>().AnyAsync(p => p.BookingId == id));
        Assert.Equal(1, await mid.Set<LedgerDocument>().CountAsync(p => p.PurchaseId == data.Bundle.Purchase));
        Assert.Equal(staged[0].ExpiresUtc, (await mid.Set<ScheduledJob>()
            .SingleAsync(j => j.TargetId == id && j.Kind == "reschedule-hold-expiry")).NextAttemptUtc);
        await using var notDue = Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.NotDue, await new HoldExpiryWriter(notDue, Clock).TryExpireAsync(id));
        var later = new Phase02SqlFixture.FixedClock(Clock.GetUtcNow().AddMinutes(10));
        var workerFactory = new FixtureFactory();
        Assert.Equal(RescheduleExpiryRun.NoDueJob, await new RescheduleExpiryWorker(workerFactory, Clock).RunOneAsync());
        // Simulate process loss after leasing the job, before touching the destination.
        await using (var interrupted = Phase02SqlFixture.Context())
        {
            var job = await interrupted.Set<ScheduledJob>().SingleAsync(j => j.TargetId == id);
            job.State = JobState.Leased; job.Attempts = 1; job.LeaseToken = Guid.NewGuid();
            job.LeaseExpiresUtc = later.GetUtcNow().AddSeconds(-1);
            await interrupted.SaveChangesAsync();
        }
        var workers = await Task.WhenAll(new RescheduleExpiryWorker(workerFactory, later).RunOneAsync(),
            new RescheduleExpiryWorker(workerFactory, later).RunOneAsync());
        Assert.Single(workers, result => result == RescheduleExpiryRun.Completed);
        Assert.All(workers.Where(result => result != RescheduleExpiryRun.Completed),
            result => Assert.Contains(result, new[] { RescheduleExpiryRun.LeaseLost, RescheduleExpiryRun.NoDueJob }));
        await using var expiredQuote = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Expired, (await new RescheduleQuoteWriter(expiredQuote, later)
            .AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000)).Outcome);
        await using var again = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.DestinationExpired, (await new BookingRescheduleWriter(again, later)
            .StageAsync(data.Bundle.Customer, r)).Outcome);
        await using var verify = Phase02SqlFixture.Context();
        var jobAfter = await verify.Set<ScheduledJob>().SingleAsync(j => j.TargetId == id);
        Assert.Equal(JobState.Completed, jobAfter.State);
        Assert.Equal(2, jobAfter.Attempts);
        Assert.Equal(1, await verify.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"booking-hold-expired:{id:N}"));
        var original = (await verify.Bookings.FindAsync(data.Bundle.Booking))!;
        Assert.Equal(Old, original.StartsUtc);
        Assert.Equal(BookingState.Confirmed, original.State);
        Assert.Equal(1, await verify.Set<LedgerDocument>().CountAsync(p => p.PurchaseId == data.Bundle.Purchase));
        await using var open = Phase02SqlFixture.Context();
        var released = await new CheckoutStarter(open, later).StartAsync(data.Bundle.Other,
            new(Guid.NewGuid(), data.Bundle.Branch, otherOffer.Id, data.Seat, New.AddHours(1).AddMinutes(5), 2,
                PurchaseKind.PrepaidCredit, 100_000, null, 0));
        Assert.Equal(CheckoutStartOutcome.Started, released.Outcome);
    }

    [LocalDbFact]
    public async Task MoreExpensiveDestinationRequiresCollectionAndStoppedOfferInvalidatesConsent()
    {
        var data = await ArrangeAsync(true, 2000);
        var offer = new BranchOffer { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch,
            DraftedById = data.Bundle.Owner, DiscountBasisPoints = 1000, FirstLocalDate = DateOnly.FromDateTime(Old.UtcDateTime),
            LastLocalDate = DateOnly.FromDateTime(Old.UtcDateTime), StartsAtLocal = new(8, 0), EndsAtLocal = new(23, 0),
            QuotaPerWindow = 1, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted };
        await using var setup = Phase02SqlFixture.Context();
        setup.Add(offer);
        await setup.SaveChangesAsync();
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat, offer.Id);
        await using var start = Phase02SqlFixture.Context();
        var hold = await new BookingRescheduleWriter(start, Clock).StageAsync(data.Bundle.Customer, r);
        Assert.Equal(RescheduleOutcome.DestinationHeld, hold.Outcome);
        await using var consent = Phase02SqlFixture.Context();
        var accepted = await new RescheduleQuoteWriter(consent, Clock).AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, 10_000);
        Assert.Equal(RescheduleQuoteOutcome.Accepted, accepted.Outcome);
        Assert.Equal(RescheduleDifferenceAction.Collect, accepted.Action);
        Assert.Equal(80_000, accepted.OldPayableRial);
        Assert.Equal(90_000, accepted.NewPayableRial);
        offer.StoppedUtc = Clock.GetUtcNow();
        await setup.SaveChangesAsync();
        await using var replay = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Changed, (await new RescheduleQuoteWriter(replay, Clock)
            .AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, 10_000)).Outcome);
        Assert.Equal(Old, (await replay.Bookings.FindAsync(data.Bundle.Booking))!.StartsUtc);
        Assert.Equal(1, await replay.Set<LedgerDocument>().CountAsync(d => d.PurchaseId == data.Bundle.Purchase));
    }


    [LocalDbFact]
    public async Task RepricedWalletCreditMovesOnceAndInvoiceUsesTheNewAmountOnly()
    {
        var data = await ArrangeAsync(true);
        var (r, walletId) = await WalletScenario(data, 2000);
        await using var q = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Accepted, (await new RescheduleQuoteWriter(q, Clock)
            .AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000)).Outcome);
        await using var l = Phase02SqlFixture.Context();
        await using var rr = Phase02SqlFixture.Context();
        var moved = await Task.WhenAll(new RescheduleQuoteWriter(l, Clock).ApplyWalletAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000),
            new RescheduleQuoteWriter(rr, Clock).ApplyWalletAsync(data.Bundle.Customer, r.BookingId, r.RequestId, -10_000));
        Assert.Single(moved, x => x.Outcome == RescheduleQuoteOutcome.Moved);
        Assert.Single(moved, x => x.Outcome == RescheduleQuoteOutcome.Replayed);
        await using var verify = Phase02SqlFixture.Context();
        var booking = (await verify.Bookings.FindAsync(data.Bundle.Booking))!;
        Assert.Equal(New, booking.StartsUtc);
        Assert.Equal(90_000, (await verify.Set<Purchase>().FindAsync(data.Bundle.Purchase))!.PayableRial);
        Assert.Equal(10_000, await verify.Set<LedgerEntry>().Where(e => e.AccountId == walletId && e.Side == EntrySide.Credit).SumAsync(e => e.AmountRial));
        var site = await verify.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue);
        if (site is null) verify.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
        verify.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = data.Bundle.Branch });
        booking.State = BookingState.Arrived;
        var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = booking.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-only", ExpiresUtc = New.AddHours(1), InvalidatedUtc = New };
        var invoice = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = data.Bundle.Purchase, Revision = 1,
            IssuedById = data.Bundle.Owner, NominalRial = 60_000, State = InvoiceState.Accepted,
            IssuedUtc = New.AddHours(1), AutoAcceptAtUtc = New.AddHours(13), FinalizedAtUtc = New.AddHours(1) };
        verify.AddRange(invoice, entry, new Visit { Id = Guid.NewGuid(), BookingId = booking.Id, EntryCredentialId = entry.Id, ArrivedUtc = New });
        await verify.SaveChangesAsync();
        await using var close = Phase02SqlFixture.Context();
        var result = await new OrderFinalizationWriter(close, new Phase02SqlFixture.FixedClock(New.AddHours(1))).PostFinalInvoiceAsync(invoice.Id);
        Assert.Equal(OrderClosingOutcome.Posted, result.Outcome);
        Assert.Equal(80_000, result.Split!.Value.PaidRial);
        Assert.Equal(32_000, result.Split!.Value.WalletReturnRial);
    }

    [LocalDbFact]
    public async Task RepricedWalletDebitRequiresAvailableCreditAndKeepsOriginalUntilSuccessful()
    {
        var data = await ArrangeAsync(true, 2000);
        var (r, walletId) = await WalletScenario(data, 1000);
        await using var q = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Accepted, (await new RescheduleQuoteWriter(q, Clock)
            .AcceptAsync(data.Bundle.Customer, r.BookingId, r.RequestId, 10_000)).Outcome);
        await using var empty = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.WalletInsufficient, (await new RescheduleQuoteWriter(empty, Clock)
            .ApplyWalletAsync(data.Bundle.Customer, r.BookingId, r.RequestId, 10_000)).Outcome);
        await using var seed = Phase02SqlFixture.Context();
        Assert.Equal(Old, (await seed.Bookings.FindAsync(data.Bundle.Booking))!.StartsUtc);
        var gateway = await seed.Set<LedgerAccount>().SingleAsync(a => a.Kind == LedgerAccountKind.GatewayClearing);
        var deposit = new LedgerDocument { Id = Guid.NewGuid(), EventKey = "fixture-wallet-reschedule:" + Guid.NewGuid().ToString("N"),
            CreatedUtc = Clock.GetUtcNow() };
        seed.AddRange(deposit,
            new LedgerEntry { DocumentId = deposit.Id, LineNumber = 1, AccountId = gateway.Id, AmountRial = 10_000, Side = EntrySide.Debit },
            new LedgerEntry { DocumentId = deposit.Id, LineNumber = 2, AccountId = walletId, AmountRial = 10_000, Side = EntrySide.Credit });
        await seed.SaveChangesAsync();
        await using var post = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Moved, (await new RescheduleQuoteWriter(post, Clock)
            .ApplyWalletAsync(data.Bundle.Customer, r.BookingId, r.RequestId, 10_000)).Outcome);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(New, (await check.Bookings.FindAsync(data.Bundle.Booking))!.StartsUtc);
        Assert.Equal(10_000, await check.Set<LedgerEntry>().Where(e => e.AccountId == walletId && e.Side == EntrySide.Debit).SumAsync(e => e.AmountRial));
    }

    private static async Task<(RescheduleRequest Request, Guid Wallet)> WalletScenario(
        (Phase02SqlFixture.Bundle Bundle, Guid Seat) data, int newDiscount)
    {
        var offer = new BranchOffer { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch, DraftedById = data.Bundle.Owner,
            DiscountBasisPoints = newDiscount, FirstLocalDate = DateOnly.FromDateTime(Old.UtcDateTime),
            LastLocalDate = DateOnly.FromDateTime(Old.UtcDateTime), StartsAtLocal = new(8, 0), EndsAtLocal = new(23, 0),
            QuotaPerWindow = 1, OwnerApproval = ReviewState.Accepted, ManagerApproval = ReviewState.Accepted };
        await using var setup = Phase02SqlFixture.Context();
        var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Bundle.Customer };
        var order = (await setup.Set<Purchase>().FindAsync(data.Bundle.Purchase))!;
        order.PolicySnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { CommissionBands = new[] { new MoneyBand(0, null, 800) } });
        setup.AddRange(offer, wallet);
        await setup.SaveChangesAsync();
        var r = new RescheduleRequest(Guid.NewGuid(), data.Bundle.Booking, Old, New, data.Seat, offer.Id);
        await using var staging = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleOutcome.DestinationHeld, (await new BookingRescheduleWriter(staging, Clock)
            .StageAsync(data.Bundle.Customer, r)).Outcome);
        return (r, wallet.Id);
    }


    [LocalDbFact]
    public async Task SimulatedGatewayMovesOnlyForVerifiedAmountAndIdenticalResponsesDoNotDuplicate()
    {
        var data = await ArrangeAsync(true, 2000);
        var (r, walletId) = await WalletScenario(data, 1000);
        var attempt = await BeginSimulated(data.Bundle.Customer, r);
        var worker = new SimulatedRescheduleGatewayWriter(new FixtureFactory(), Clock);
        Assert.Equal(RescheduleGatewayOutcome.Pending, await worker.ReconcileAsync(attempt));
        Assert.Equal(RescheduleGatewayOutcome.NeedsReview,
            await worker.ObserveInquiryAsync(attempt, Reply(attempt, BankReplyKind.Received, 1000, GatewayMoneyUnit.Toman)));
        await using var stopped = Phase02SqlFixture.Context();
        Assert.Equal(Old, (await stopped.Bookings.FindAsync(r.BookingId))!.StartsUtc);
        var response = Reply(attempt, BankReplyKind.Received);
        Assert.Equal(RescheduleGatewayOutcome.Recorded, await worker.ObserveInquiryAsync(attempt, response));
        Assert.Equal(RescheduleGatewayOutcome.Replayed, await worker.ObserveInquiryAsync(attempt, response));
        var results = await Task.WhenAll(worker.ReconcileAsync(attempt), worker.ReconcileAsync(attempt));
        Assert.Single(results, x => x == RescheduleGatewayOutcome.Moved);
        Assert.Single(results, x => x == RescheduleGatewayOutcome.Replayed);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(New, (await check.Bookings.FindAsync(r.BookingId))!.StartsUtc);
        Assert.Equal(1, await check.Set<LedgerDocument>().CountAsync(d => d.EventKey.StartsWith("reschedule-gateway:") &&
            d.PurchaseId == data.Bundle.Purchase));
        Assert.False(await check.Set<LedgerEntry>().AnyAsync(e => e.AccountId == walletId));
    }

    [LocalDbFact]
    public async Task SimulatedDeclineAndLateSuccessKeepTheOldBookingAndCreditWalletOnce()
    {
        var data = await ArrangeAsync(true, 2000);
        var (r, walletId) = await WalletScenario(data, 1000);
        var attempt = await BeginSimulated(data.Bundle.Customer, r);
        var late = new Phase02SqlFixture.FixedClock(Clock.GetUtcNow().AddMinutes(11));
        var worker = new SimulatedRescheduleGatewayWriter(new FixtureFactory(), late);
        await using var before = Phase02SqlFixture.Context();
        var dest = await before.Bookings.AsNoTracking().SingleAsync(b => b.CustomerId == data.Bundle.Customer && b.State == BookingState.Held);
        Assert.Equal(HoldExpiryOutcome.AwaitBankInquiry, await new HoldExpiryWriter(before, late).TryExpireAsync(dest.Id));
        Assert.Equal(RescheduleGatewayOutcome.Declined, await worker.ObserveInquiryAsync(attempt, Reply(attempt, BankReplyKind.Declined)));
        Assert.Equal(RescheduleGatewayOutcome.Declined, await worker.ReconcileAsync(attempt));
        await using var released = Phase02SqlFixture.Context();
        Assert.Equal(HoldExpiryOutcome.Expired, await new HoldExpiryWriter(released, late).TryExpireAsync(dest.Id));
        Assert.Equal(RescheduleGatewayOutcome.Recorded, await worker.ObserveInquiryAsync(attempt, Reply(attempt, BankReplyKind.Received)));
        var results = await Task.WhenAll(worker.ReconcileAsync(attempt), worker.ReconcileAsync(attempt));
        Assert.Single(results, x => x == RescheduleGatewayOutcome.WalletCredited);
        Assert.Single(results, x => x == RescheduleGatewayOutcome.Replayed);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(Old, (await check.Bookings.FindAsync(r.BookingId))!.StartsUtc);
        Assert.Equal(BookingState.Expired, (await check.Bookings.FindAsync(dest.Id))!.State);
        Assert.Equal(10_000, Assert.Single(await check.Set<LedgerEntry>().Where(e => e.AccountId == walletId && e.Side == EntrySide.Credit).ToListAsync()).AmountRial);
        Assert.False(await check.Set<LedgerDocument>().AnyAsync(d => d.EventKey.StartsWith("reschedule-gateway:") &&
            d.PurchaseId == data.Bundle.Purchase));
    }

    private static VerifiedBankReply Reply(Guid id, BankReplyKind kind, long rial = 10_000, GatewayMoneyUnit unit = GatewayMoneyUnit.Rial) =>
        new("synthetic-reschedule", id.ToString("N"), "synthetic-cafe", kind,
            kind == BankReplyKind.Received ? new(rial, unit) : null,
            kind == BankReplyKind.Received ? "fake-" + id.ToString("N") : null);

    private static async Task<Guid> BeginSimulated(Guid customer, RescheduleRequest r)
    {
        await using var accept = Phase02SqlFixture.Context();
        Assert.Equal(RescheduleQuoteOutcome.Accepted, (await new RescheduleQuoteWriter(accept, Clock)
            .AcceptAsync(customer, r.BookingId, r.RequestId, 10_000)).Outcome);
        await using var begin = Phase02SqlFixture.Context();
        var started = await new RescheduleQuoteWriter(begin, Clock).BeginSimulatedGatewayAsync(customer, r.BookingId, r.RequestId, 10_000);
        Assert.Equal(RescheduleQuoteOutcome.GatewayStarted, started.Outcome);
        return started.GatewayPaymentId!.Value;
    }


    [LocalDbFact]
    public async Task OnsiteIncreaseRequiresCheckedInCustomerAndPostsOnlyAfterVerifiedPayment()
    {
        var data = await ArrangeAsync(true);
        var arrives = new Phase02SqlFixture.FixedClock(Old.AddMinutes(5));
        var request = Guid.NewGuid();
        var policy = new OnsiteIncreasePolicy(true, 1, 25_000, 30, 2000);
        await using var before = Phase02SqlFixture.Context();
        Assert.Equal(OnsiteIncreaseOutcome.WindowClosed, (await new OnsiteIncreaseWriter(before, arrives, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, request, 20_000)).Outcome);
        await using var seed = Phase02SqlFixture.Context();
        var b = (await seed.Bookings.FindAsync(data.Bundle.Booking))!;
        b.State = BookingState.Arrived;
        var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = b.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-arrival", ExpiresUtc = Old.AddHours(1), InvalidatedUtc = Old };
        seed.AddRange(entry, new Visit { Id = Guid.NewGuid(), BookingId = b.Id, EntryCredentialId = entry.Id, ArrivedUtc = Old });
        await seed.SaveChangesAsync();

        await using var owner = Phase02SqlFixture.Context();
        Assert.Equal(OnsiteIncreaseOutcome.Forbidden, (await new OnsiteIncreaseWriter(owner, arrives, policy)
            .StartAsync(data.Bundle.Owner, data.Bundle.Purchase, request, 20_000)).Outcome);
        await using var limit = Phase02SqlFixture.Context();
        Assert.Equal(OnsiteIncreaseOutcome.LimitReached, (await new OnsiteIncreaseWriter(limit, arrives, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, request, 27_000)).Outcome);
        await using var open = Phase02SqlFixture.Context();
        var intent = await new OnsiteIncreaseWriter(open, arrives, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, request, 20_000);
        Assert.Equal(OnsiteIncreaseOutcome.Started, intent.Outcome);
        Assert.Equal(16_000, intent.GatewayRial);
        await using var noBank = Phase02SqlFixture.Context();
        Assert.Equal(OnsiteIncreaseOutcome.AwaitBank, (await new OnsiteIncreaseWriter(noBank, arrives, policy)
            .ReconcileAsync(intent.PaymentId!.Value)).Outcome);
        await using var bank = Phase02SqlFixture.Context();
        var response = new VerifiedBankReply("synthetic-onsite", intent.PaymentId!.Value.ToString("N"), "synthetic-cafe",
            BankReplyKind.Received, new GatewayAmount(16_000, GatewayMoneyUnit.Rial), "fake-onsite-" + request.ToString("N"));
        Assert.Equal(ReceiptWriteOutcome.ReceiptedOnce, await new GatewayReceiptWriter(bank, arrives)
            .ApplyInquiryAsync(intent.AttemptId!.Value, new("synthetic-onsite", "synthetic-cafe", GatewayMoneyUnit.Rial), response));
        await using var later = Phase02SqlFixture.Context();
        var receipt = await later.Set<OutboxEvent>().AsNoTracking().SingleAsync(e => e.EventKey == $"gateway-funds-observed:{intent.AttemptId:N}");
        // The bank accepted the increase before its configured deadline; the worker started later.
        var resumedClock = new Phase02SqlFixture.FixedClock(Old.AddMinutes(31));
        var results = await Task.WhenAll(new InitialGatewayReceiptPump(new FixtureFactory(), resumedClock).RunOneAsync(receipt.Id),
            new InitialGatewayReceiptPump(new FixtureFactory(), resumedClock).RunOneAsync(receipt.Id));
        Assert.Contains(results, x => x is InitialReceiptPumpOutcome.Posted or InitialReceiptPumpOutcome.AlreadyPosted);
        Assert.Equal(1, await later.Set<LedgerDocument>().CountAsync(d => d.EventKey == $"checkout:increase:{intent.PaymentId:N}"));
        Assert.Equal(OnsiteIncreaseOutcome.LimitReached, (await new OnsiteIncreaseWriter(later, arrives, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, Guid.NewGuid(), 5_000)).Outcome);
        Assert.Equal(1, await later.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"onsite-increase-funded:{intent.PaymentId:N}"));
        Assert.Equal(90_000, (await later.Set<Purchase>().FindAsync(data.Bundle.Purchase))!.PayableRial);

        var invoice = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = data.Bundle.Purchase, Revision = 1,
            IssuedById = data.Bundle.Owner, NominalRial = 60_000, State = InvoiceState.Accepted,
            IssuedUtc = arrives.GetUtcNow(), AutoAcceptAtUtc = arrives.GetUtcNow().AddHours(12), FinalizedAtUtc = arrives.GetUtcNow() };
        var order = (await later.Set<Purchase>().FindAsync(data.Bundle.Purchase))!;
        order.PolicySnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { CommissionBands = new[] { new MoneyBand(0, null, 800) } });
        if (!await later.Set<LedgerAccount>().AnyAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue))
            later.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
        later.AddRange(invoice, new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = data.Bundle.Branch },
            new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Bundle.Customer });
        await later.SaveChangesAsync();
        await using var sealedWindow = Phase02SqlFixture.Context();
        Assert.Equal(OnsiteIncreaseOutcome.WindowClosed, (await new OnsiteIncreaseWriter(sealedWindow, arrives, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, Guid.NewGuid(), 5_000)).Outcome);
        await using var final = Phase02SqlFixture.Context();
        var closed = await new OrderFinalizationWriter(final, arrives).PostFinalInvoiceAsync(invoice.Id);
        Assert.Equal(OrderClosingOutcome.Posted, closed.Outcome);
        Assert.Equal(106_000, closed.Split!.Value.PaidRial);
        Assert.Equal(53_000, closed.Split!.Value.WalletReturnRial);
    }


    [LocalDbFact]
    public async Task OnsiteIncreaseReceiptedAfterTheWindowCreditsThePayerAndDoesNotInflateOrder()
    {
        var data = await ArrangeAsync(true);
        var request = Guid.NewGuid();
        var early = new Phase02SqlFixture.FixedClock(Old.AddMinutes(5));
        var late = new Phase02SqlFixture.FixedClock(Old.AddMinutes(31));
        var policy = new OnsiteIncreasePolicy(true, 2, 25_000, 30);
        await using var seed = Phase02SqlFixture.Context();
        var b = (await seed.Bookings.FindAsync(data.Bundle.Booking))!;
        b.State = BookingState.Arrived;
        var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = b.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-arrival", ExpiresUtc = Old.AddHours(1), InvalidatedUtc = Old };
        var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Bundle.Customer };
        seed.AddRange(entry, wallet, new Visit { Id = Guid.NewGuid(), BookingId = b.Id, EntryCredentialId = entry.Id, ArrivedUtc = Old });
        await seed.SaveChangesAsync();
        await using var open = Phase02SqlFixture.Context();
        var intent = await new OnsiteIncreaseWriter(open, early, policy)
            .StartAsync(data.Bundle.Customer, data.Bundle.Purchase, request, 20_000);
        Assert.Equal(OnsiteIncreaseOutcome.Started, intent.Outcome);
        var response = new VerifiedBankReply("synthetic-onsite", intent.PaymentId!.Value.ToString("N"), "synthetic-cafe",
            BankReplyKind.Received, new GatewayAmount(18_000, GatewayMoneyUnit.Rial), "fake-onsite-late-" + request.ToString("N"));
        await using var observation = Phase02SqlFixture.Context();
        Assert.Equal(ReceiptWriteOutcome.ReceiptedOnce, await new GatewayReceiptWriter(observation, late)
            .ApplyInquiryAsync(intent.AttemptId!.Value, new("synthetic-onsite", "synthetic-cafe", GatewayMoneyUnit.Rial), response));
        await using var l = Phase02SqlFixture.Context();
        await using var r = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new OnsiteIncreaseWriter(l, late, policy).ReconcileAsync(intent.PaymentId.Value),
            new OnsiteIncreaseWriter(r, late, policy).ReconcileAsync(intent.PaymentId.Value));
        Assert.Single(results, x => x.Outcome == OnsiteIncreaseOutcome.WalletCredited);
        Assert.Single(results, x => x.Outcome == OnsiteIncreaseOutcome.Replayed);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(PaymentState.Reversed, (await check.Set<PurchasePayment>().FindAsync(intent.PaymentId))!.State);
        Assert.Equal(18_000, Assert.Single(await check.Set<LedgerEntry>().Where(e => e.AccountId == wallet.Id).ToListAsync()).AmountRial);
        Assert.False(await check.Set<OutboxEvent>().AnyAsync(e => e.EventKey == $"onsite-increase-funded:{intent.PaymentId:N}"));
    }


    [LocalDbFact]
    public async Task InvoiceWorkerUsesVirtualThirtyMinutesAndTwelveHoursThenPostsOnlyOnce()
    {
        var data = await ArrangeAsync(true);
        var issuedAt = Old.AddMinutes(40);
        var issuedClock = new Phase02SqlFixture.FixedClock(issuedAt);
        var factory = new FixtureFactory();
        await using var seed = Phase02SqlFixture.Context();
        var b = (await seed.Bookings.FindAsync(data.Bundle.Booking))!;
        b.State = BookingState.Arrived;
        var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = b.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-arrival", ExpiresUtc = Old.AddHours(1), InvalidatedUtc = Old };
        var order = (await seed.Set<Purchase>().FindAsync(data.Bundle.Purchase))!;
        order.PolicySnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { CommissionBands = new[] { new MoneyBand(0, null, 800) } });
        if (!await seed.Set<LedgerAccount>().AnyAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue))
            seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
        seed.AddRange(entry, new Visit { Id = Guid.NewGuid(), BookingId = b.Id, EntryCredentialId = entry.Id, ArrivedUtc = Old },
            new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = data.Bundle.Branch },
            new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Bundle.Customer });
        await seed.SaveChangesAsync();
        await using var issue = Phase02SqlFixture.Context();
        var invoice = await new InvoiceIssueWriter(issue, issuedClock).IssueAsync(data.Bundle.Owner, data.Bundle.Purchase,
            Guid.NewGuid(), 60_000, false, new Kafe2.Application.Fulfillment.InvoiceDeadlines());
        Assert.Equal(InvoiceIssueOutcome.Issued, invoice.Outcome);
        Assert.Equal(InvoiceJobOutcome.NoDueJob, await new InvoiceJobWorker(factory,
            new Phase02SqlFixture.FixedClock(issuedAt.AddMinutes(29).AddSeconds(59))).RunForInvoiceAsync(invoice.InvoiceId!.Value));
        var reminder = new InvoiceJobWorker(factory, new Phase02SqlFixture.FixedClock(issuedAt.AddMinutes(30)));
        var reminders = await Task.WhenAll(reminder.RunForInvoiceAsync(invoice.InvoiceId!.Value), reminder.RunForInvoiceAsync(invoice.InvoiceId!.Value));
        Assert.Single(reminders, x => x == InvoiceJobOutcome.ReminderRecorded);
        Assert.Equal(InvoiceJobOutcome.NoDueJob, await new InvoiceJobWorker(factory,
            new Phase02SqlFixture.FixedClock(issuedAt.AddHours(12).AddSeconds(-1))).RunForInvoiceAsync(invoice.InvoiceId!.Value));
        var closure = new InvoiceJobWorker(factory, new Phase02SqlFixture.FixedClock(issuedAt.AddHours(12)));
        var posts = await Task.WhenAll(closure.RunForInvoiceAsync(invoice.InvoiceId!.Value), closure.RunForInvoiceAsync(invoice.InvoiceId!.Value));
        Assert.Single(posts, x => x == InvoiceJobOutcome.Finalized);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(1, await check.Set<OutboxEvent>().CountAsync(e => e.EventKey == $"invoice-reminder:{invoice.InvoiceId:N}"));
        Assert.Equal(1, await check.Set<LedgerDocument>().CountAsync(e => e.EventKey == $"invoice:close:{invoice.InvoiceId:N}"));
        Assert.Equal(2, await check.Set<ScheduledJob>().CountAsync(j => j.TargetId == invoice.InvoiceId && j.State == JobState.Completed));

        var fundingAt = new Phase02SqlFixture.FixedClock(issuedAt.AddHours(13));
        var proof = new SimulatedTreasuryProof("synthetic-clearing-" + Guid.NewGuid().ToString("N"),
            90_000, fundingAt.GetUtcNow());
        await using var missingFunds = Phase02SqlFixture.Context();
        Assert.Equal(SettlementQueueOutcome.AwaitFunding, (await new SettlementQueueWriter(missingFunds, fundingAt)
            .QueueWithSimulatedProofAsync(invoice.InvoiceId!.Value, null)).Outcome);
        await using var wrong = Phase02SqlFixture.Context();
        Assert.Equal(SettlementQueueOutcome.FundingMismatch, (await new SettlementQueueWriter(wrong, fundingAt)
            .QueueWithSimulatedProofAsync(invoice.InvoiceId!.Value, proof with { FundedRial = 80_000 })).Outcome);
        await using var q1 = Phase02SqlFixture.Context();
        await using var q2 = Phase02SqlFixture.Context();
        var queue = await Task.WhenAll(new SettlementQueueWriter(q1, fundingAt).QueueWithSimulatedProofAsync(invoice.InvoiceId!.Value, proof),
            new SettlementQueueWriter(q2, fundingAt).QueueWithSimulatedProofAsync(invoice.InvoiceId!.Value, proof));
        var settlement = Assert.Single(queue, x => x.Outcome == SettlementQueueOutcome.Queued);
        Assert.Equal(settlement.SettlementId, Assert.Single(queue, x => x.Outcome == SettlementQueueOutcome.Replayed).SettlementId);
        Assert.Equal(49_680, settlement.AmountRial);
        var queued = (await check.Set<SettlementRequest>().FindAsync(settlement.SettlementId))!;
        Assert.Equal(SettlementState.Queued, queued.State);
        Assert.Null(queued.ConfirmedUtc);
        Assert.Equal(proof.FundsAvailableUtc, queued.EligibleUtc);
        check.Add(new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = data.Bundle.Purchase, InvoiceId = invoice.InvoiceId,
            RequestedById = data.Bundle.Customer, Kind = CaseKind.Dispute, State = ReviewState.Pending,
            OpenedUtc = fundingAt.GetUtcNow(), PrivateReason = "synthetic hold" });
        await check.SaveChangesAsync();
        await using var disputed = Phase02SqlFixture.Context();
        Assert.Equal(SettlementQueueOutcome.Disputed, (await new SettlementQueueWriter(disputed, fundingAt)
            .QueueWithSimulatedProofAsync(invoice.InvoiceId.Value, proof)).Outcome);

        var settlementId = settlement.SettlementId!.Value;
        Assert.Equal(SettlementJobOutcome.Waiting, await new SimulatedSettlementJobWorker(factory, fundingAt).RunOneAsync(settlementId));
        Assert.Equal(SettlementJobOutcome.NoDueJob, await new SimulatedSettlementJobWorker(factory, fundingAt).RunOneAsync(settlementId));
        var dispute = await check.Set<PurchaseCase>().SingleAsync(c => c.PurchaseId == order.Id);
        dispute.State = ReviewState.Rejected;
        dispute.ResolvedUtc = fundingAt.GetUtcNow();
        var treasury = await check.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.Bank);
        if (treasury is null) check.Add(treasury = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.Bank });
        var gateway = await check.Set<LedgerAccount>().SingleAsync(a => a.Kind == LedgerAccountKind.GatewayClearing);
        var funding = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = order.Id,
            EventKey = "fixture-bank-clearing:" + Guid.NewGuid().ToString("N"), CreatedUtc = fundingAt.GetUtcNow() };
        check.AddRange(funding, new LedgerEntry { DocumentId = funding.Id, LineNumber = 1, AccountId = treasury.Id,
            Side = EntrySide.Debit, AmountRial = 90_000 }, new LedgerEntry { DocumentId = funding.Id, LineNumber = 2,
            AccountId = gateway.Id, Side = EntrySide.Credit, AmountRial = 90_000 });
        await check.SaveChangesAsync();
        var dispatchClock = new Phase02SqlFixture.FixedClock(fundingAt.GetUtcNow().AddMinutes(30));
        var jobResults = await Task.WhenAll(new SimulatedSettlementJobWorker(factory, dispatchClock).RunOneAsync(settlementId),
            new SimulatedSettlementJobWorker(factory, dispatchClock).RunOneAsync(settlementId));
        Assert.Single(jobResults, x => x == SettlementJobOutcome.Processed);
        var unknown = new SyntheticPayoutEvidence(queued.IdempotencyKey, queued.AmountRial, SyntheticPayoutState.Unknown,
            null, dispatchClock.GetUtcNow());
        await using var noReply = Phase02SqlFixture.Context();
        Assert.Equal(SettlementTransferOutcome.Unknown, await new SimulatedSettlementTransferWriter(noReply, dispatchClock).ObserveInquiryAsync(settlementId, unknown));
        await using var retry = Phase02SqlFixture.Context();
        Assert.Equal(SettlementTransferOutcome.Replayed, await new SimulatedSettlementTransferWriter(retry, dispatchClock).DispatchAsync(settlementId));
        var receipt = unknown with { State = SyntheticPayoutState.Paid, ProviderReference = "synthetic-payout-" + settlementId.ToString("N") };
        await using var wrongReceipt = Phase02SqlFixture.Context();
        Assert.Equal(SettlementTransferOutcome.Invalid, await new SimulatedSettlementTransferWriter(wrongReceipt, dispatchClock)
            .ObserveInquiryAsync(settlementId, receipt with { AmountRial = receipt.AmountRial + 1 }));
        await using var one = Phase02SqlFixture.Context();
        await using var two = Phase02SqlFixture.Context();
        var transfers = await Task.WhenAll(new SimulatedSettlementTransferWriter(one, dispatchClock).ObserveInquiryAsync(settlementId, receipt),
            new SimulatedSettlementTransferWriter(two, dispatchClock).ObserveInquiryAsync(settlementId, receipt));
        Assert.Single(transfers, x => x == SettlementTransferOutcome.Paid);
        Assert.Single(transfers, x => x == SettlementTransferOutcome.Replayed);
        await using var resultDb = Phase02SqlFixture.Context();
        Assert.Equal(SettlementState.Paid, (await resultDb.Set<SettlementRequest>().FindAsync(settlementId))!.State);
        Assert.Equal(1, await resultDb.Set<LedgerDocument>().CountAsync(d => d.EventKey == $"settlement-simulated-paid:{settlementId:N}"));
    }


    [LocalDbFact]
    public async Task CancellationKeepsUnallocatedPenaltyAndNoShowHasNoAutomaticWalletCredit()
    {
        var customer = await ArrangeAsync(true);
        var branch = await ArrangeAsync(true);
        var noShow = await ArrangeAsync(true, 2000, 6_250_000);
        await using var seed = Phase02SqlFixture.Context();
        foreach (var group in new[] { customer, branch, noShow })
        {
            seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = group.Bundle.Customer });
            seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = group.Bundle.Branch });
        }
        if (!await seed.Set<LedgerAccount>().AnyAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue))
            seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
        await seed.SaveChangesAsync();
        var oldPolicy = new ReservationTerminalPolicy(new(10_000, 9000, 7000, 5000), new());
        var bought = (await seed.Set<Purchase>().FindAsync(customer.Bundle.Purchase))!;
        bought.PolicySnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { TerminalPolicy = oldPolicy });
        await seed.SaveChangesAsync();
        var policy = new ReservationTerminalPolicy(new(1000, 1000, 1000, 1000), new());
        var before = new Phase02SqlFixture.FixedClock(Old.AddHours(-2));
        await using var a = Phase02SqlFixture.Context();
        var cancelled = await new ReservationTerminalWriter(a, before, policy)
            .CancelByCustomerAsync(customer.Bundle.Customer, customer.Bundle.Booking);
        Assert.Equal(ReservationTerminalOutcome.Recorded, cancelled.Outcome);
        Assert.Equal(63_000, cancelled.WalletRial);
        await using var b = Phase02SqlFixture.Context();
        var full = await new ReservationTerminalWriter(b, before, policy)
            .CancelByBranchAsync(branch.Bundle.Owner, branch.Bundle.Booking, "Synthetic closure");
        Assert.Equal(ReservationTerminalOutcome.Recorded, full.Outcome);
        Assert.Equal(90_000, full.WalletRial);
        await using var early = Phase02SqlFixture.Context();
        Assert.Equal(ReservationTerminalOutcome.TooEarly, (await new ReservationTerminalWriter(early,
            new Phase02SqlFixture.FixedClock(Old.AddMinutes(59)), policy).ApplyNoShowAsync(noShow.Bundle.Booking)).Outcome);
        var due = new Phase02SqlFixture.FixedClock(Old.AddMinutes(60));
        Assert.Equal(NoShowJobOutcome.Completed, await new NoShowJobWorker(new FixtureFactory(),
            new Phase02SqlFixture.FixedClock(Old.AddMinutes(30))).RunOneAsync(noShow.Bundle.Booking));
        var worker = new NoShowJobWorker(new FixtureFactory(), due);
        var results = await Task.WhenAll(worker.RunOneAsync(noShow.Bundle.Booking), worker.RunOneAsync(noShow.Bundle.Booking));
        Assert.Single(results, x => x == NoShowJobOutcome.Completed);
        Assert.Equal(NoShowJobOutcome.NoWork, await new NoShowJobWorker(new FixtureFactory(), due).RunOneAsync(noShow.Bundle.Booking));
        await using var check = Phase02SqlFixture.Context();
        var absent = await check.Set<LedgerDocument>().SingleAsync(d => d.PurchaseId == noShow.Bundle.Purchase &&
            d.EventKey.StartsWith($"reservation-terminal:{(int)ReservationTerminalKind.NoShow}:"));
        Assert.Equal(BookingState.NoShow, (await check.Bookings.FindAsync(noShow.Bundle.Booking))!.State);
        var lines = await (from e in check.Set<LedgerEntry>() join acc in check.Set<LedgerAccount>() on e.AccountId equals acc.Id
            where e.DocumentId == absent.Id && e.Side == EntrySide.Credit select new { acc.Kind,e.AmountRial }).ToListAsync();
        Assert.Equal(1_000_000, Assert.Single(lines,x => x.Kind == LedgerAccountKind.BranchPayable).AmountRial);
        Assert.Equal(4_000_000, Assert.Single(lines,x => x.Kind == LedgerAccountKind.PlatformRevenue).AmountRial);
        Assert.DoesNotContain(lines,x => x.Kind == LedgerAccountKind.CustomerWallet);

        var manager = new KafeUser { Id = Guid.NewGuid() };
        var role = new Microsoft.AspNetCore.Identity.IdentityRole<Guid> { Id = Guid.NewGuid() };
        const string permission = "Finance.NoShowRefund";
        check.AddRange(manager, role, new Permission { Key = permission }, new RolePermission { RoleId = role.Id, PermissionKey = permission },
            new ScopedRoleAssignment { Id = Guid.NewGuid(), BranchId = noShow.Bundle.Branch, RoleId = role.Id, UserId = manager.Id });
        await check.SaveChangesAsync();
        var differentJournal = await check.Set<LedgerDocument>().AsNoTracking()
            .SingleAsync(d => d.PurchaseId == noShow.Bundle.Purchase && d.EventKey.StartsWith("checkout:initial:"));
        async Task PointTermsAt(Guid document) => Assert.Equal(1, await check.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NoShowTerms SET DocumentId={document} WHERE PurchaseId={noShow.Bundle.Purchase}"));
        await PointTermsAt(differentJournal.Id);
        await using (var inconsistent = Phase02SqlFixture.Context())
        {
            var refusal = await new NoShowRefundWriter(inconsistent, due)
                .RequestAsync(noShow.Bundle.Customer, noShow.Bundle.Booking, "Synthetic request");
            Assert.Equal(NoShowRefundOutcome.Ineligible, refusal.Outcome);
            Assert.Null(refusal.CaseId);
            Assert.False(await inconsistent.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == noShow.Bundle.Purchase &&
                c.Kind == CaseKind.NoShowRefund));
        }
        await PointTermsAt(absent.Id);
        await using var asked = Phase02SqlFixture.Context();
        var claim = await new NoShowRefundWriter(asked, due).RequestAsync(noShow.Bundle.Customer, noShow.Bundle.Booking, "Synthetic request");
        Assert.Equal(NoShowRefundOutcome.Requested, claim.Outcome);
        await using var venue = Phase02SqlFixture.Context();
        Assert.Equal(NoShowRefundOutcome.Forbidden, (await new NoShowRefundWriter(venue, due).DecideAsync(noShow.Bundle.Owner,
            claim.CaseId!.Value, true)).Outcome);
        // A SQL default CI collation may accept case or padding aliases in the grant FK.
        // Confirm the aliases actually persist exactly, then deny the writer before any case or ledger mutation.
        Assert.Equal(1, await check.Database.SqlQueryRaw<int>(
            "SELECT CASE WHEN CONVERT(nvarchar(128),DATABASEPROPERTYEX(DB_NAME(),'Collation'))=N'SQL_Latin1_General_CP1_CI_AS' AND N'A'=N'a' AND N'A'=N'A ' THEN 1 ELSE 0 END AS [Value]").SingleAsync());
        foreach (var grantCase in new[] {
            (Key: permission.ToLowerInvariant(), Branch: noShow.Bundle.Branch),
            (Key: permission.ToUpperInvariant(), Branch: noShow.Bundle.Branch),
            (Key: permission + " ", Branch: noShow.Bundle.Branch),
            (Key: permission + "  ", Branch: noShow.Bundle.Branch),
            (Key: permission, Branch: branch.Bundle.Branch) })
        {
            var alias = new KafeUser { Id = Guid.NewGuid() };
            var aliasRole = new Microsoft.AspNetCore.Identity.IdentityRole<Guid> { Id = Guid.NewGuid() };
            check.AddRange(alias, aliasRole, new RolePermission { RoleId = aliasRole.Id, PermissionKey = grantCase.Key },
                new ScopedRoleAssignment { Id = Guid.NewGuid(), BranchId = grantCase.Branch, RoleId = aliasRole.Id, UserId = alias.Id });
            await check.SaveChangesAsync();
            Assert.Equal(grantCase.Key, await check.Set<RolePermission>().AsNoTracking()
                .Where(g => g.RoleId == aliasRole.Id).Select(g => g.PermissionKey).SingleAsync());
            foreach (var approve in new[] { true, false })
            {
                await using var denied = Phase02SqlFixture.Context();
                var result = await new NoShowRefundWriter(denied, due).DecideAsync(alias.Id, claim.CaseId!.Value, approve);
                Assert.Equal(NoShowRefundOutcome.Forbidden, result.Outcome);
                Assert.Equal(0, result.WalletRial);
                var unchanged = await denied.Set<PurchaseCase>().AsNoTracking().SingleAsync(c => c.Id == claim.CaseId.Value);
                Assert.Equal(ReviewState.Pending, unchanged.State);
                Assert.Null(unchanged.DecidedById);
                Assert.Null(unchanged.ResolvedUtc);
                Assert.False(await denied.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == noShow.Bundle.Purchase && d.AdjustsDocumentId != null));
                Assert.False(await denied.Set<AuditRecord>().AnyAsync(r => r.CorrelationId == claim.CaseId.Value &&
                    (r.Action == "NoShowRefundApproved" || r.Action == "NoShowRefundRejected")));
                var approvedKey = $"no-show-refund-approved:{claim.CaseId.Value:N}";
                var rejectedKey = $"no-show-refund-rejected:{claim.CaseId.Value:N}";
                Assert.False(await denied.Set<OutboxEvent>().AnyAsync(e => e.EventKey == approvedKey || e.EventKey == rejectedKey));
            }
        }
        await PointTermsAt(differentJournal.Id);
        foreach (var approve in new[] { true, false })
        {
            await using var inconsistent = Phase02SqlFixture.Context();
            var refusal = await new NoShowRefundWriter(inconsistent, due).DecideAsync(manager.Id, claim.CaseId!.Value, approve);
            Assert.Equal(NoShowRefundOutcome.Ineligible, refusal.Outcome);
            Assert.Equal(0, refusal.WalletRial);
            Assert.Equal(ReviewState.Pending, (await inconsistent.Set<PurchaseCase>().AsNoTracking()
                .SingleAsync(c => c.Id == claim.CaseId.Value)).State);
            Assert.False(await inconsistent.Set<LedgerDocument>().AnyAsync(d =>
                d.PurchaseId == noShow.Bundle.Purchase && d.AdjustsDocumentId != null));
        }
        await PointTermsAt(absent.Id);
        await using var m1 = Phase02SqlFixture.Context();
        await using var m2 = Phase02SqlFixture.Context();
        var managers = await Task.WhenAll(new NoShowRefundWriter(m1, due).DecideAsync(manager.Id, claim.CaseId!.Value, true),
            new NoShowRefundWriter(m2, due).DecideAsync(manager.Id, claim.CaseId!.Value, true));
        Assert.Equal(2_500_000, Assert.Single(managers,x => x.Outcome == NoShowRefundOutcome.Approved).WalletRial);
        Assert.Single(managers,x => x.Outcome == NoShowRefundOutcome.Replayed);
        await using var audit = Phase02SqlFixture.Context();
        Assert.Equal(1, await audit.Set<LedgerDocument>().CountAsync(d => d.AdjustsDocumentId == absent.Id));
    }


    [LocalDbFact]
    public async Task CustomerEngagementKeepsCommentsAndTicketsPrivate()
    {
        var data = await ArrangeAsync(true);
        var now = new Phase02SqlFixture.FixedClock(Old.AddMinutes(2));
        await using var seed = Phase02SqlFixture.Context();
        var booking = (await seed.Bookings.FindAsync(data.Bundle.Booking))!;
        booking.State = BookingState.Arrived;
        var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = booking.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-only", ExpiresUtc = Old.AddHours(1), InvalidatedUtc = Old };
        var visit = new Visit { Id = Guid.NewGuid(), BookingId = booking.Id, EntryCredentialId = entry.Id, ArrivedUtc = Old };
        var manager = new KafeUser { Id = Guid.NewGuid() };
        var role = new Microsoft.AspNetCore.Identity.IdentityRole<Guid> { Id = Guid.NewGuid() };
        const string key = "Ratings.Review";
        seed.AddRange(entry, visit, manager, role, new Permission { Key = key },
            new RolePermission { RoleId = role.Id, PermissionKey = key }, new ScopedRoleAssignment
            { Id = Guid.NewGuid(), BranchId = data.Bundle.Branch, RoleId = role.Id, UserId = manager.Id });
        await seed.SaveChangesAsync();

        await using var mine = Phase02SqlFixture.Context();
        Assert.Equal(EngagementOutcome.Saved, await new CustomerEngagementWriter(mine, now)
            .SetFavoriteAsync(data.Bundle.Customer, data.Bundle.Branch, true));
        await using var other = Phase02SqlFixture.Context();
        var otherWork = new CustomerEngagementWriter(other, now);
        Assert.Empty(await otherWork.ListFavoritesAsync(data.Bundle.Other));
        Assert.Equal(data.Bundle.Branch, Assert.Single(await otherWork.ListFavoritesAsync(data.Bundle.Customer)));
        Assert.Equal(EngagementOutcome.Forbidden, await otherWork.RateAsync(data.Bundle.Other, visit.Id, 1, null));
        await using var rating = Phase02SqlFixture.Context();
        Assert.Equal(EngagementOutcome.Saved, await new CustomerEngagementWriter(rating, now)
            .RateAsync(data.Bundle.Customer, visit.Id, 5, "comment only for management"));
        await using var read = Phase02SqlFixture.Context();
        var service = new CustomerEngagementWriter(read, now);
        Assert.Equal(new PublicStarSummary(1, 5), await service.PublicStarsAsync(data.Bundle.Branch));
        Assert.Null(await service.ReviewCommentsAsync(data.Bundle.Owner, data.Bundle.Branch));
        Assert.Equal("comment only for management", Assert.Single((await service.ReviewCommentsAsync(manager.Id, data.Bundle.Branch))!).PrivateComment);
        var ticket = Guid.NewGuid();
        await using var support = Phase02SqlFixture.Context();
        Assert.Equal(EngagementOutcome.Saved, await new CustomerEngagementWriter(support, now)
            .OpenTicketAsync(data.Bundle.Customer, ticket, data.Bundle.Purchase, "Synthetic question", "Private issue"));
        await using var listing = Phase02SqlFixture.Context();
        var supportView = new CustomerEngagementWriter(listing, now);
        Assert.Empty(await supportView.ListOwnTicketsAsync(data.Bundle.Other));
        Assert.Equal(ticket, Assert.Single(await supportView.ListOwnTicketsAsync(data.Bundle.Customer)).Id);
    }

    private sealed class FixtureFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() => Phase02SqlFixture.Context();
    }

    [LocalDbFact]
    public async Task ExactProductExamplesPostAndBalanceThePersistedLedger()
    {
        foreach (var example in new[]
        {
            (Nominal: 4_000_000L, Discount: 2500, Increases: Array.Empty<(long Nominal, int Discount)>(),
                Consumed: 3_000_000L, Wallet: 750_000L, Site: 225_000L, Branch: 2_025_000L),
            (Nominal: 5_000_000L, Discount: 2000, Increases: new[] {(3_000_000L, 2000), (2_000_000L, 2000)},
                Consumed: 10_000_000L, Wallet: 0L, Site: 640_000L, Branch: 7_360_000L),
            (Nominal: 10_000_000L, Discount: 2000, Increases: new[] {(5_000_000L, 2000), (5_000_000L, 2000)},
                Consumed: 20_000_000L, Wallet: 0L, Site: 1_280_000L, Branch: 14_720_000L)
        })
        {
            var data = (await ArrangeAsync(true, example.Discount, example.Nominal)).Bundle;
            await using var seed = Phase02SqlFixture.Context();
            var order = (await seed.Set<Purchase>().FindAsync(data.Purchase))!;
            MoneyBand[] bands = example.Wallet > 0 ? [new(0, null, 1000)] :
                example.Nominal == 5_000_000L ? [new(0, 5_000_000, 1000), new(5_000_001, 10_000_000, 800),
                    new(10_000_001, null, 600)] : [new(0, null, 800)];
            order.PolicySnapshotJson = System.Text.Json.JsonSerializer.Serialize(new { CommissionBands = bands });
            var gateway = await seed.Set<LedgerAccount>().SingleAsync(a => a.Kind == LedgerAccountKind.GatewayClearing);
            var escrow = await seed.Set<LedgerAccount>().SingleAsync(a => a.Kind == LedgerAccountKind.OrderPrepayment);
            var site = await seed.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.PlatformRevenue);
            if (site is null) seed.Add(site = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
            var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Customer };
            var branch = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = data.Branch };
            seed.AddRange(wallet, branch);
            var booking = (await seed.Bookings.FindAsync(data.Booking))!;
            booking.State = BookingState.Arrived;
            var at = Old.AddMinutes(2);
            var entry = new EntryCredential { Id = Guid.NewGuid(), BookingId = booking.Id, Kind = EntryCredentialKind.ShortCode,
                SecretDigest = "synthetic-only", ExpiresUtc = Old.AddHours(1), InvalidatedUtc = Old };
            var invoice = new PurchaseInvoice { Id = Guid.NewGuid(), PurchaseId = data.Purchase, Revision = 1, IssuedById = data.Owner,
                NominalRial = example.Consumed, State = InvoiceState.Accepted, IssuedUtc = at, AutoAcceptAtUtc = at.AddHours(12), FinalizedAtUtc = at };
            seed.AddRange(invoice, entry, new Visit { Id = Guid.NewGuid(), BookingId = booking.Id, EntryCredentialId = entry.Id, ArrivedUtc = Old });
            foreach (var (amount, discount) in example.Increases)
            {
                var payable = PriceAndRefundPolicy.ApplyDiscount(amount, discount);
                // A fixture of already confirmed increases; the real increase/receipt flow is tested separately.
                var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = data.Purchase, RequestedById = data.Customer,
                    RequestKey = Guid.NewGuid(), IsOnsiteIncrease = true, NominalRial = amount, DiscountBasisPoints = discount,
                    GatewayRial = payable, TotalRial = payable, State = PaymentState.Received };
                var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = data.Purchase,
                    EventKey = $"checkout:increase:{payment.Id:N}", CreatedUtc = at.AddSeconds(-1) };
                seed.AddRange(payment, doc,
                    new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = gateway.Id, Side = EntrySide.Debit, AmountRial = payable },
                    new LedgerEntry { DocumentId = doc.Id, LineNumber = 2, AccountId = escrow.Id, Side = EntrySide.Credit, AmountRial = payable });
            }
            await seed.SaveChangesAsync();
            var clock = new Phase02SqlFixture.FixedClock(at);
            await using var write = Phase02SqlFixture.Context();
            var result = await new OrderFinalizationWriter(write, clock).PostFinalInvoiceAsync(invoice.Id);
            Assert.Equal(OrderClosingOutcome.Posted, result.Outcome);
            await using var replay = Phase02SqlFixture.Context();
            Assert.Equal(OrderClosingOutcome.Replayed, (await new OrderFinalizationWriter(replay, clock).PostFinalInvoiceAsync(invoice.Id)).Outcome);
            var lines = await replay.Set<LedgerEntry>().Where(e => e.DocumentId == result.DocumentId).ToListAsync();
            Assert.Equal(example.Branch, Assert.Single(lines, e => e.AccountId == branch.Id && e.Side == EntrySide.Credit).AmountRial);
            Assert.Equal(example.Site, Assert.Single(lines, e => e.AccountId == site.Id && e.Side == EntrySide.Credit).AmountRial);
            Assert.Equal(example.Wallet, lines.Where(e => e.AccountId == wallet.Id && e.Side == EntrySide.Credit).Sum(e => e.AmountRial));
            Assert.Equal(lines.Where(e => e.Side == EntrySide.Debit).Sum(e => e.AmountRial),
                lines.Where(e => e.Side == EntrySide.Credit).Sum(e => e.AmountRial));
        }
    }

    private static readonly DateTimeOffset Old = Phase02SqlFixture.Noon.AddHours(5);
    private static readonly DateTimeOffset New = Old.AddHours(1);
    private static readonly Phase02SqlFixture.FixedClock Clock = new(Phase02SqlFixture.Noon);
    private static async Task<(Phase02SqlFixture.Bundle Bundle, Guid Seat)> ArrangeAsync(bool fund, int discount = 1000, long nominal = 100_000)
    {
        await using var db = Phase02SqlFixture.Context();
        var data = await Phase02SqlFixture.AddOrderAsync(db);
        var b = (await db.Bookings.FindAsync(data.Booking))!;
        b.StartsUtc = Old; b.VisitEndsUtc = Old.AddHours(1); b.BlocksUntilUtc = Old.AddMinutes(65);
        var seat = (await db.SeatResources.FindAsync(b.SeatResourceId))!;
        seat.CleanupMinutes = 5;
        var branch = (await db.Branches.FindAsync(data.Branch))!;
        branch.BusinessReview = branch.OwnerAcceptance = branch.MapReview = ReviewState.Accepted;
        branch.Latitude = 28.9m; branch.Longitude = 50.8m;
        var p = (await db.Set<Purchase>().FindAsync(data.Purchase))!;
        var offer = (await db.Set<BranchOffer>().FindAsync(p.OfferId))!;
        offer.OwnerApproval = offer.ManagerApproval = ReviewState.Accepted;
        offer.DiscountBasisPoints = p.DiscountBasisPoints = discount;
        p.NominalRial = nominal;
        p.PayableRial = PriceAndRefundPolicy.ApplyDiscount(nominal, discount);
        db.Remove((await db.Set<PurchaseInvoice>().FindAsync(data.Invoice))!);
        db.Add(new OperatingHours { Id = Guid.NewGuid(), BranchId = data.Branch, Weekday = Old.DayOfWeek,
            OpensAt = new(8, 0), ClosesAt = new(23, 0) });
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = data.Purchase, RequestedById = data.Customer,
            RequestKey = Guid.NewGuid(), NominalRial = p.NominalRial, DiscountBasisPoints = discount, TotalRial = p.PayableRial,
            GatewayRial = p.PayableRial, State = PaymentState.Verifying };
        db.Add(payment);
        if (fund)
        {
            b.State = BookingState.Held; b.HoldExpiresUtc = Clock.GetUtcNow().AddMinutes(5);
            foreach (var kind in new[] { LedgerAccountKind.GatewayClearing, LedgerAccountKind.OrderPrepayment })
                if (!await db.Set<LedgerAccount>().AnyAsync(a => a.Kind == kind))
                    db.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = kind });
            db.Add(new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = payment.Id, ProviderCode = "synthetic",
                RequestReference = Guid.NewGuid().ToString("N"), ProviderReference = Guid.NewGuid().ToString("N"),
                StartedUtc = Clock.GetUtcNow().AddMinutes(-1), FundsReceivedUtc = Clock.GetUtcNow(), State = PaymentState.Received });
        }
        await db.SaveChangesAsync();
        if (fund)
        {
            await using var pay = Phase02SqlFixture.Context();
            Assert.Equal(CheckoutReconciliationOutcome.Confirmed,
                (await new CheckoutReconciliationWriter(pay, Clock).ReconcileInitialAsync(payment.Id)).Outcome);
        }
        return (data, seat.Id);
    }
}
