using System.Text.Json;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Kafe2.UnitTests;

[Collection("Checkout serial ledger fixtures")]
public sealed class OrderFinalizationLocalDbTests
{
    [LocalDbFact]
    public async Task FinalInvoicePostsOneBalancedSplitAndUsesCurrentBeneficiaryWithoutPayingBank()
    {
        await using var seed = Phase02SqlFixture.Context();
        var order = await Phase02SqlFixture.AddOrderAsync(seed);
        var now = Phase02SqlFixture.Noon;
        var booking = (await seed.Bookings.FindAsync(order.Booking))!;
        booking.State = BookingState.Held; booking.HoldExpiresUtc = now.AddMinutes(10);
        booking.StartsUtc = now.AddHours(1); booking.VisitEndsUtc = booking.BlocksUntilUtc = now.AddHours(2);
        var purchase = (await seed.Set<Purchase>().FindAsync(order.Purchase))!;
        purchase.PolicySnapshotJson = JsonSerializer.Serialize(new { CommissionBands = new[] { new MoneyBand(0, null, 800) } });
        var gateway = await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x => x.Kind == LedgerAccountKind.GatewayClearing);
        if (gateway is null) seed.Add(new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.GatewayClearing });
        var clearing = await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x => x.Kind == LedgerAccountKind.OrderPrepayment);
        if (clearing is null) seed.Add(clearing = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.OrderPrepayment });
        var site = await seed.Set<LedgerAccount>().SingleOrDefaultAsync(x => x.Kind == LedgerAccountKind.PlatformRevenue);
        if (site is null) seed.Add(site = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.PlatformRevenue });
        var branch = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.BranchPayable, BranchId = order.Branch };
        var wallet = new LedgerAccount { Id = Guid.NewGuid(), Kind = LedgerAccountKind.CustomerWallet, CustomerId = order.Other };
        var pay = new PurchasePayment { Id = Guid.NewGuid(), PurchaseId = purchase.Id, RequestedById = order.Customer,
            RequestKey = Guid.NewGuid(), NominalRial = 100_000, DiscountBasisPoints = 1000, TotalRial = 90_000,
            GatewayRial = 90_000, State = PaymentState.Verifying };
        seed.AddRange(branch, wallet, pay, new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = pay.Id,
            ProviderCode = "fake-funded", RequestReference = Guid.NewGuid().ToString("N"), ProviderReference = Guid.NewGuid().ToString("N"),
            StartedUtc = now.AddMinutes(-1), FundsReceivedUtc = now, State = PaymentState.Received });
        await seed.SaveChangesAsync();

        await using var checkout = Phase02SqlFixture.Context();
        Assert.Equal(CheckoutReconciliationOutcome.Confirmed, (await new CheckoutReconciliationWriter(checkout,
            new Phase02SqlFixture.FixedClock(now)).ReconcileInitialAsync(pay.Id)).Outcome);

        await using var arrive = Phase02SqlFixture.Context();
        var live = (await arrive.Bookings.FindAsync(order.Booking))!;
        live.CustomerId = order.Other; // accepted handover is tested separately through BookingTransferWriter
        live.State = BookingState.Arrived;
        var credential = new EntryCredential { Id = Guid.NewGuid(), BookingId = live.Id, Kind = EntryCredentialKind.ShortCode,
            SecretDigest = "synthetic-fixture-not-a-secret", ExpiresUtc = now.AddHours(2), InvalidatedUtc = now.AddHours(1) };
        var invoice = (await arrive.Set<PurchaseInvoice>().FindAsync(order.Invoice))!;
        invoice.NominalRial = 60_000;
        invoice.State = InvoiceState.Accepted; invoice.FinalizedAtUtc = now.AddHours(2);
        var dispute = new PurchaseCase { Id = Guid.NewGuid(), PurchaseId = purchase.Id, InvoiceId = invoice.Id,
            RequestedById = order.Other, Kind = CaseKind.Dispute, State = ReviewState.Pending,
            PrivateReason = "synthetic invoice inquiry", OpenedUtc = now.AddHours(2) };
        arrive.AddRange(credential, new Visit { Id = Guid.NewGuid(), BookingId = live.Id, EntryCredentialId = credential.Id,
            ArrivedUtc = now.AddHours(1) }, dispute);
        await arrive.SaveChangesAsync();
        var clock = new Phase02SqlFixture.FixedClock(now.AddHours(2).AddMinutes(1));
        await using var paused = Phase02SqlFixture.Context();
        Assert.Equal(OrderClosingOutcome.HeldByDispute,(await new OrderFinalizationWriter(paused,clock).PostFinalInvoiceAsync(invoice.Id)).Outcome);

        dispute.State = ReviewState.Rejected; dispute.ResolvedUtc = clock.GetUtcNow();
        await arrive.SaveChangesAsync();
        await using var l = Phase02SqlFixture.Context();
        await using var r = Phase02SqlFixture.Context();
        var results = await Task.WhenAll(new OrderFinalizationWriter(l,clock).PostFinalInvoiceAsync(invoice.Id),
            new OrderFinalizationWriter(r,clock).PostFinalInvoiceAsync(invoice.Id));
        var posted = Assert.Single(results,x=>x.Outcome==OrderClosingOutcome.Posted);
        Assert.Equal(posted.DocumentId, Assert.Single(results,x=>x.Outcome==OrderClosingOutcome.Replayed).DocumentId);
        Assert.Equal(36_000,posted.Split!.Value.WalletReturnRial);
        Assert.Equal(4320,posted.Split.Value.PlatformRial);
        Assert.Equal(49_680,posted.Split.Value.BranchRial);

        await using var check = Phase02SqlFixture.Context();
        var entries = await check.Set<LedgerEntry>().Where(x=>x.DocumentId==posted.DocumentId).ToListAsync();
        Assert.Equal(90_000, Assert.Single(entries,x=>x.Side==EntrySide.Debit && x.AccountId==clearing.Id).AmountRial);
        Assert.Equal(90_000, entries.Where(x=>x.Side==EntrySide.Credit).Sum(x=>x.AmountRial));
        Assert.Equal(36_000, Assert.Single(entries,x=>x.AccountId==wallet.Id).AmountRial);
        var refund=await check.Set<PaymentRefund>().SingleAsync(x=>x.PaymentId==pay.Id);
        Assert.Equal(wallet.Id,refund.BeneficiaryWalletId);
        Assert.False(await check.Set<SettlementRequest>().AnyAsync(x=>x.PurchaseId==purchase.Id));
    }
}
