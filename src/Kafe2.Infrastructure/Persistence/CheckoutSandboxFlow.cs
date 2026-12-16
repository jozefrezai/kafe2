using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum SandboxCheckoutOutcome { Disabled, Missing, Forbidden, NotReady, Ready, Verified, Declined, Awaiting, Reconciled, NeedsReview }
public sealed record SandboxCheckoutResult(SandboxCheckoutOutcome Outcome, Guid? AttemptId = null, long AmountRial = 0,
    CheckoutReconciliationOutcome? Reconciliation = null);

/// <summary>Runs the same receipt and journal flow as checkout, only on freshly named LocalDB test/demo databases.</summary>
public sealed class CheckoutSandboxFlow(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Provider = "synthetic-checkout";
    internal const string Merchant = "synthetic-checkout-merchant";

    public async Task<SandboxCheckoutResult> BeginAsync(Guid payer, Guid paymentId, CancellationToken ct = default)
    {
        if (payer == Guid.Empty || paymentId == Guid.Empty) return new(SandboxCheckoutOutcome.Missing);
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!IsSandbox(db)) return new(SandboxCheckoutOutcome.Disabled);
        var target = await (from paymentRow in db.Set<PurchasePayment>().AsNoTracking()
            join o in db.Set<Purchase>().AsNoTracking() on paymentRow.PurchaseId equals o.Id
            where paymentRow.Id == paymentId && !paymentRow.IsOnsiteIncrease select new { o.BookingId, o.PayerId }).SingleOrDefaultAsync(ct);
        if (target is null) return new(SandboxCheckoutOutcome.Missing);
        if (target.PayerId != payer) return new(SandboxCheckoutOutcome.Forbidden);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Bookings", target.BookingId, ct) ||
            !await BookingAllocation.Lock(db, "PurchasePayments", paymentId, ct))
            return new(SandboxCheckoutOutcome.Missing);
        var b = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == target.BookingId, ct);
        var p = await db.Set<PurchasePayment>().SingleAsync(p => p.Id == paymentId, ct);
        if (p.RequestedById != payer || b.CustomerId != payer) return new(SandboxCheckoutOutcome.Forbidden);
        var prior = await db.Set<GatewayAttempt>().AsNoTracking().Where(a => a.PaymentId == paymentId).Take(2).ToListAsync(ct);
        if (prior.Count > 1 || prior.Any(a => a.ProviderCode != Provider)) return new(SandboxCheckoutOutcome.NotReady);
        if (prior.Count == 1) return new(SandboxCheckoutOutcome.Ready, prior[0].Id, p.GatewayRial);
        var now = clock.GetUtcNow();
        if (p.State != PaymentState.Created || p.GatewayRial <= 0 || b.State != BookingState.Held ||
            b.HoldExpiresUtc is not { } end || end <= now) return new(SandboxCheckoutOutcome.NotReady);
        var a = new GatewayAttempt { Id = Guid.NewGuid(), PaymentId = paymentId, ProviderCode = Provider,
            RequestReference = paymentId.ToString("N"), State = PaymentState.Verifying, StartedUtc = now };
        p.State = PaymentState.Verifying;
        db.Add(a);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(SandboxCheckoutOutcome.Ready, a.Id, p.GatewayRial);
    }

    public async Task<SandboxCheckoutResult> RespondAsync(Guid payer, Guid attemptId, BankReplyKind kind, CancellationToken ct = default)
    {
        if (payer == Guid.Empty || attemptId == Guid.Empty || !Enum.IsDefined(kind)) return new(SandboxCheckoutOutcome.Missing);
        await using var db = await factory.CreateDbContextAsync(ct);
        if (!IsSandbox(db)) return new(SandboxCheckoutOutcome.Disabled);
        var x = await (from a in db.Set<GatewayAttempt>().AsNoTracking()
            join p in db.Set<PurchasePayment>().AsNoTracking() on a.PaymentId equals p.Id
            where a.Id == attemptId && a.ProviderCode == Provider && !p.IsOnsiteIncrease
            select new { a.PaymentId, a.RequestReference, p.RequestedById, p.GatewayRial }).SingleOrDefaultAsync(ct);
        if (x is null) return new(SandboxCheckoutOutcome.Missing);
        if (x.RequestedById != payer) return new(SandboxCheckoutOutcome.Forbidden);
        var inquiry = new VerifiedBankReply(Provider, x.RequestReference, Merchant, kind,
            kind == BankReplyKind.Received ? new GatewayAmount(x.GatewayRial, GatewayMoneyUnit.Rial) : null,
            kind == BankReplyKind.Received ? "synthetic-checkout-" + x.PaymentId.ToString("N") : null);
        var verified = await new GatewayReceiptWriter(db, clock).ApplyInquiryAsync(attemptId,
            new TrustedGatewayConfiguration(Provider, Merchant, GatewayMoneyUnit.Rial), inquiry, ct);
        if (verified == ReceiptWriteOutcome.AwaitInquiry) return new(SandboxCheckoutOutcome.Awaiting, attemptId, x.GatewayRial);
        if (verified == ReceiptWriteOutcome.DefinitivelyDeclined || verified == ReceiptWriteOutcome.Replayed && kind == BankReplyKind.Declined)
            return new(SandboxCheckoutOutcome.Declined, attemptId, x.GatewayRial);
        if (verified is not (ReceiptWriteOutcome.ReceiptedOnce or ReceiptWriteOutcome.Replayed) || kind != BankReplyKind.Received)
            return new(SandboxCheckoutOutcome.NeedsReview, attemptId, x.GatewayRial);
        await using var journal = await factory.CreateDbContextAsync(ct);
        if (!IsSandbox(journal)) return new(SandboxCheckoutOutcome.Disabled);
        var result = await new CheckoutReconciliationWriter(journal, clock).ReconcileInitialAsync(x.PaymentId, ct);
        return new(result.Outcome is CheckoutReconciliationOutcome.Confirmed or CheckoutReconciliationOutcome.RefundedAfterRelease or
            CheckoutReconciliationOutcome.Replayed ? SandboxCheckoutOutcome.Reconciled : SandboxCheckoutOutcome.NeedsReview,
            attemptId, x.GatewayRial, result.Outcome);
    }

    internal static bool IsSandbox(KafeDbContext db)
    {
        if (!db.Database.IsSqlServer() || db.Database.GetDbConnection() is not SqlConnection sql) return false;
        var options = new SqlConnectionStringBuilder(sql.ConnectionString);
        return options.IntegratedSecurity && options.DataSource.Equals(@"(localdb)\MSSQLLocalDB", StringComparison.OrdinalIgnoreCase) &&
            Regex.IsMatch(options.InitialCatalog, @"\AKafe2_(Test_Phase01|Demo)_[a-f0-9]{12}\z", RegexOptions.CultureInvariant) &&
            string.IsNullOrEmpty(options.AttachDBFilename);
    }
}