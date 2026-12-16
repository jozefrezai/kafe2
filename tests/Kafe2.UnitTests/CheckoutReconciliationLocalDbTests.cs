using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[CollectionDefinition("Checkout serial ledger fixtures", DisableParallelization = true)]
public sealed class CheckoutSerialLedgerFixtures { }

[Collection("Checkout serial ledger fixtures")]
public sealed class CheckoutReconciliationLocalDbTests
{
    private static async Task<(Phase02SqlFixture.Bundle Data, Guid PaymentId, Guid WalletId, Guid SeatId, Guid GatewayId, Guid ClearingId)>
        Arrange(KafeDbContext db, bool released)
    {
        var data = await Phase02SqlFixture.AddOrderAsync(db);
        var now = Phase02SqlFixture.Noon;
        var booking = await db.Bookings.FindAsync(data.Booking) ?? throw new InvalidOperationException();
        booking.StartsUtc = now.AddHours(1);
        booking.VisitEndsUtc = now.AddHours(2);
        booking.BlocksUntilUtc = now.AddHours(2);
        booking.HoldExpiresUtc = now.AddMinutes(released ? -1 : 5);
        booking.State = released ? BookingState.Expired : BookingState.Held;
        var gateway = await db.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.GatewayClearing);
        if (gateway is null) db.Add(gateway = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.GatewayClearing });
        var clearing = await db.Set<LedgerAccount>().SingleOrDefaultAsync(a => a.Kind == LedgerAccountKind.OrderPrepayment);
        if (clearing is null) db.Add(clearing = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.OrderPrepayment });
        var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = data.Customer };
        var payment = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = data.Purchase, RequestedById = data.Customer,
            RequestKey = Guid.NewGuid(), NominalRial = 100_000, DiscountBasisPoints = 1000, TotalRial = 90_000,
            WalletRial = 35_000, GatewayRial = 55_000, State = PaymentState.Verifying };
        var deposit = new LedgerDocument { Id = Guid.NewGuid(), EventKey = "fixture:checkout:initialwallet:" + payment.Id.ToString("N"),
            CreatedUtc = now.AddDays(-1) };
        db.AddRange(wallet, payment, deposit,
            new LedgerEntry { DocumentId=deposit.Id, LineNumber=1, AccountId=gateway.Id, Side=EntrySide.Debit, AmountRial=100_000 },
            new LedgerEntry { DocumentId=deposit.Id, LineNumber=2, AccountId=wallet.Id, Side=EntrySide.Credit, AmountRial=100_000 },
            new WalletHold { Id=Guid.NewGuid(), PaymentId=payment.Id, WalletAccountId=wallet.Id, AmountRial=35_000, ExpiresUtc=now.AddMinutes(5) });
        await db.SaveChangesAsync();
        return (data, payment.Id, wallet.Id, booking.SeatResourceId, gateway.Id, clearing.Id);
    }

    private sealed class FixtureFactory : IDbContextFactory<KafeDbContext>
    {
        public KafeDbContext CreateDbContext() => Phase02SqlFixture.Context();
    }

    [LocalDbFact]
    public async Task RestartAfterReceiptPostsTheInitialPaymentExactlyOnce()
    {
        await using var seed = Phase02SqlFixture.Context();
        var x = await Arrange(seed, false);
        var now = Phase02SqlFixture.Noon;
        var clock = new Phase02SqlFixture.FixedClock(now);
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = x.PaymentId, ProviderCode = "fixture-resume",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = now.AddSeconds(-1), State = PaymentState.Verifying };
        seed.Add(attempt);
        await seed.SaveChangesAsync();
        var config = new TrustedGatewayConfiguration(attempt.ProviderCode, "fixture-merchant", GatewayMoneyUnit.Rial);
        var proof = new VerifiedBankReply(attempt.ProviderCode, attempt.RequestReference, config.MerchantPublicId,
            BankReplyKind.Received, new(55_000, GatewayMoneyUnit.Rial), Guid.NewGuid().ToString("N"));
        // End the receipt writer before any journal posting to model process loss.
        await using (var old = Phase02SqlFixture.Context())
            Assert.Equal(ReceiptWriteOutcome.ReceiptedOnce, await new GatewayReceiptWriter(old, clock)
                .ApplyInquiryAsync(attempt.Id, config, proof));

        await using var check = Phase02SqlFixture.Context();
        var evt = await check.Set<OutboxEvent>().SingleAsync(e => e.EventKey == $"gateway-funds-observed:{attempt.Id:N}");
        Assert.False(await check.Set<LedgerDocument>().AnyAsync(d => d.PurchaseId == x.Data.Purchase));
        var runs = await Task.WhenAll(new InitialGatewayReceiptPump(new FixtureFactory(), clock).RunOneAsync(evt.Id),
            new InitialGatewayReceiptPump(new FixtureFactory(), clock).RunOneAsync(evt.Id));
        Assert.Contains(runs, r => r is InitialReceiptPumpOutcome.Posted or InitialReceiptPumpOutcome.AlreadyPosted);
        Assert.Equal(InitialReceiptPumpOutcome.NoWork, await new InitialGatewayReceiptPump(new FixtureFactory(), clock).RunOneAsync(evt.Id));
        Assert.Equal(BookingState.Confirmed, (await check.Bookings.FindAsync(x.Data.Booking))!.State);
        Assert.Equal(1, await check.Set<LedgerDocument>().CountAsync(d => d.EventKey == $"checkout:initial:{x.PaymentId:N}"));
        Assert.Equal(1, await check.Set<InboxReceipt>().CountAsync(r => r.EventKey == evt.EventKey));
    }

    private static GatewayAttempt Paid(Guid paymentId) => new()
    {
        Id = Guid.NewGuid(), PaymentId = paymentId, ProviderCode = "fixture-bank-2", RequestReference = Guid.NewGuid().ToString("N"),
        ProviderReference = Guid.NewGuid().ToString("N"), StartedUtc = Phase02SqlFixture.Noon.AddMinutes(-1),
        FundsReceivedUtc = Phase02SqlFixture.Noon, State = PaymentState.Received
    };

    [LocalDbFact]
    public async Task MixedCheckoutPostsOneBalancedJournalAndConfirmsBookingExactlyOnce()
    {
        await using var seed = Phase02SqlFixture.Context();
        var x = await Arrange(seed, false);
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon);
        await using var walletRead = Phase02SqlFixture.Context();
        var funds = await new CustomerWalletReader(walletRead).ReadAsync(x.Data.Customer);
        Assert.Equal(100_000, funds!.BalanceRial);
        Assert.Equal(35_000, funds.ReservedRial);
        Assert.Equal(65_000, funds.AvailableRial);
        Assert.Empty((await new CustomerWalletReader(walletRead).ReadAsync(x.Data.Other))!.Recent);
        await using var waiting = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutReconciliationOutcome.AwaitBankFunds,
            (await new CheckoutReconciliationWriter(waiting, clock).ReconcileInitialAsync(x.PaymentId)).Outcome);
        seed.Add(Paid(x.PaymentId));
        await seed.SaveChangesAsync();
        await using var left = Phase02SqlFixture.Context();
        await using var right = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new CheckoutReconciliationWriter(left, clock).ReconcileInitialAsync(x.PaymentId),
            new CheckoutReconciliationWriter(right, clock).ReconcileInitialAsync(x.PaymentId));
        var success = Assert.Single(results, r => r.Outcome == CheckoutReconciliationOutcome.Confirmed);
        Assert.Equal(success.JournalId, Assert.Single(results, r => r.Outcome == CheckoutReconciliationOutcome.Replayed).JournalId);
        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(BookingState.Confirmed, (await check.Bookings.FindAsync(x.Data.Booking))!.State);
        Assert.Equal(PaymentState.Received, (await check.Set<PurchasePayment>().FindAsync(x.PaymentId))!.State);
        var lines = await check.Set<LedgerEntry>().Where(e => e.DocumentId == success.JournalId).ToListAsync();
        Assert.Equal(3, lines.Count);
        Assert.Equal(90_000, lines.Where(e => e.Side == EntrySide.Debit).Sum(e => e.AmountRial));
        Assert.Equal(90_000, Assert.Single(lines, e => e.AccountId == x.ClearingId && e.Side == EntrySide.Credit).AmountRial);
        Assert.Equal(success.JournalId, (await check.Set<WalletHold>().SingleAsync(h => h.PaymentId == x.PaymentId)).ResolutionDocumentId);
        Assert.False(await check.Set<PaymentRefund>().AnyAsync(p => p.PaymentId == x.PaymentId));
        var after = await new CustomerWalletReader(check).ReadAsync(x.Data.Customer);
        Assert.Equal(65_000, after!.BalanceRial);
        Assert.Equal(0, after.ReservedRial);
        Assert.Equal(65_000, after.AvailableRial);
    }

    [LocalDbFact]
    public async Task VerifiedPaymentAtExactExpiryNeverReleasesCapacityOrPostsTwice()
    {
        await using var seed = Phase02SqlFixture.Context();
        var x = await Arrange(seed, false);
        var clock = new Phase02SqlFixture.FixedClock(Phase02SqlFixture.Noon.AddMinutes(5));
        var attempt = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = x.PaymentId, ProviderCode = "fixture-race",
            RequestReference = Guid.NewGuid().ToString("N"), StartedUtc = Phase02SqlFixture.Noon, State = PaymentState.Verifying };
        seed.Add(attempt);
        await seed.SaveChangesAsync();

        var config = new TrustedGatewayConfiguration(attempt.ProviderCode, "fixture-merchant",
            GatewayMoneyUnit.Rial);
        var proof = new VerifiedBankReply(attempt.ProviderCode, attempt.RequestReference, config.MerchantPublicId,
            BankReplyKind.Received, new(55_000, GatewayMoneyUnit.Rial), Guid.NewGuid().ToString("N"));
        await using var expiry = Phase02SqlFixture.Context();
        await using var bank = Phase02SqlFixture.Context();
        var expire = new HoldExpiryWriter(expiry, clock).TryExpireAsync(x.Data.Booking);
        var receipt = new GatewayReceiptWriter(bank, clock).ApplyInquiryAsync(attempt.Id, config, proof);
        await Task.WhenAll(expire, receipt);
        Assert.Contains(await expire, new[] { HoldExpiryOutcome.AwaitBankInquiry, HoldExpiryOutcome.AwaitFundsReconciliation });
        Assert.Equal(ReceiptWriteOutcome.ReceiptedOnce, await receipt);
        await using var first = Phase02SqlFixture.Context();
        await using var second = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new CheckoutReconciliationWriter(first, clock).ReconcileInitialAsync(x.PaymentId),
            new CheckoutReconciliationWriter(second, clock).ReconcileInitialAsync(x.PaymentId));
        var confirmed = Assert.Single(results, r => r.Outcome == CheckoutReconciliationOutcome.Confirmed);
        Assert.Equal(confirmed.JournalId, Assert.Single(results, r => r.Outcome == CheckoutReconciliationOutcome.Replayed).JournalId);

        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(BookingState.Confirmed, (await check.Bookings.FindAsync(x.Data.Booking))!.State);
        Assert.False(await check.Set<OutboxEvent>().AnyAsync(e => e.EventKey == $"booking-hold-expired:{x.Data.Booking:N}"));
        Assert.Equal(1, await check.Set<LedgerDocument>().CountAsync(d => d.EventKey == $"checkout:initial:{x.PaymentId:N}"));
        Assert.False(await check.Set<PaymentRefund>().AnyAsync(r => r.PaymentId == x.PaymentId));
    }

    [LocalDbFact]
    public async Task LatenessAfterReleaseRefundsOnlyBankShareWithoutTakingNewBooking()
    {
        await using var seed = Phase02SqlFixture.Context();
        var x = await Arrange(seed, true);
        var now = Phase02SqlFixture.Noon;
        var replacement = new Booking { Id=Guid.NewGuid(), BranchId=x.Data.Branch, SeatResourceId=x.SeatId,
            CustomerId=x.Data.Other, PartySize=2, StartsUtc=now.AddHours(1), VisitEndsUtc=now.AddHours(2),
            BlocksUntilUtc=now.AddHours(2), State=BookingState.Confirmed };
        seed.AddRange(Paid(x.PaymentId), replacement);
        await seed.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(now);
        await using var l = Phase02SqlFixture.Context();
        await using var r = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new CheckoutReconciliationWriter(l, clock).ReconcileInitialAsync(x.PaymentId),
            new CheckoutReconciliationWriter(r, clock).ReconcileInitialAsync(x.PaymentId));
        var refunded = Assert.Single(results, o => o.Outcome == CheckoutReconciliationOutcome.RefundedAfterRelease);
        Assert.Equal(refunded.JournalId, Assert.Single(results, o => o.Outcome == CheckoutReconciliationOutcome.Replayed).JournalId);

        await using var check = Phase02SqlFixture.Context();
        Assert.Equal(BookingState.Confirmed, (await check.Bookings.FindAsync(replacement.Id))!.State);
        Assert.Equal(BookingState.Expired, (await check.Bookings.FindAsync(x.Data.Booking))!.State);
        var refund = await check.Set<PaymentRefund>().SingleAsync(p => p.PaymentId == x.PaymentId);
        Assert.Equal(55_000, refund.AmountRial);
        Assert.Equal(FundingSource.Gateway, refund.Source);
        Assert.Equal(x.WalletId, refund.BeneficiaryWalletId);
        Assert.Equal(refunded.JournalId, (await check.Set<WalletHold>().SingleAsync(h => h.PaymentId == x.PaymentId)).ResolutionDocumentId);
        var lines = await check.Set<LedgerEntry>().Where(e => e.DocumentId == refunded.JournalId).ToListAsync();
        Assert.Equal(2, lines.Count);
        Assert.Equal(55_000, Assert.Single(lines, e => e.AccountId == x.WalletId && e.Side == EntrySide.Credit).AmountRial);
        Assert.Equal(55_000, Assert.Single(lines, e => e.AccountId == x.GatewayId && e.Side == EntrySide.Debit).AmountRial);
    }
}
