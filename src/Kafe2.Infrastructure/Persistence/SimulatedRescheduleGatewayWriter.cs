using System.Data;
using Kafe2.Application.Finance;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum RescheduleGatewayOutcome { Missing, Ignored, Pending, NeedsReview, Declined, Recorded, Replayed, Moved, WalletCredited }
internal sealed class RescheduleGatewayRow
{
    public Guid Id { get; set; }
    public Guid OriginalBookingId { get; set; }
    public Guid RequestId { get; set; }
    public Guid PurchaseId { get; set; }
    public Guid PayerId { get; set; }
    public long ExpectedRial { get; set; }
    public DateTimeOffset StartedUtc { get; set; }
    public int State { get; set; }
    public string? ProviderReference { get; set; }
    public DateTimeOffset? ObservedUtc { get; set; }
    public int? Disposition { get; set; }
    public Guid? DocumentId { get; set; }
}

internal static class SimulatedRescheduleReceipt
{
    internal const string Provider = "synthetic-reschedule";
    internal const string Merchant = "synthetic-cafe";
    internal static Task<RescheduleGatewayRow?> Find(KafeDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<RescheduleGatewayRow>($"""
            SELECT * FROM dbo.RescheduleGatewayReceipts WHERE Id={id}
            """).SingleOrDefaultAsync(ct);

    internal static Task<RescheduleGatewayRow?> FindForQuote(KafeDbContext db, Guid originalId, Guid request, CancellationToken ct) =>
        db.Database.SqlQuery<RescheduleGatewayRow>($"""
            SELECT * FROM dbo.RescheduleGatewayReceipts WHERE OriginalBookingId={originalId} AND RequestId={request}
            """).SingleOrDefaultAsync(ct);

    internal static Task<bool> IsPending(KafeDbContext db, Guid purchaseId, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.RescheduleGatewayReceipts
            WHERE PurchaseId={purchaseId} AND State IN(2,3) AND Disposition IS NULL
            """).AnyAsync(n => n > 0, ct);
}

/// <summary>Operational test seam only. Accepts authenticated inquiry results; no provider connection, controller or bank credentials.</summary>
public sealed class SimulatedRescheduleGatewayWriter(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    public async Task<RescheduleGatewayOutcome> ObserveInquiryAsync(Guid id, VerifiedBankReply? inquiry, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "RescheduleGatewayReceipts", id, ct)) return RescheduleGatewayOutcome.Missing;
        var a = (await SimulatedRescheduleReceipt.Find(db, id, ct))!;
        var expected = new PaymentExpectation(SimulatedRescheduleReceipt.Provider, a.Id.ToString("N"),
            SimulatedRescheduleReceipt.Merchant, a.ExpectedRial, GatewayMoneyUnit.Rial, (PaymentState)a.State, a.ProviderReference);
        var decision = PaymentVerificationPolicy.Decide(expected, inquiry);
        switch (decision)
        {
            case PaymentVerificationDecision.Ignore: return RescheduleGatewayOutcome.Ignored;
            case PaymentVerificationDecision.WaitForInquiry: return RescheduleGatewayOutcome.Pending;
            case PaymentVerificationDecision.ManualReview: return RescheduleGatewayOutcome.NeedsReview;
            case PaymentVerificationDecision.AlreadyConfirmed: return RescheduleGatewayOutcome.Replayed;
            case PaymentVerificationDecision.DeclineAndRelease:
                if (a.State == (int)PaymentState.Declined) return RescheduleGatewayOutcome.Replayed;
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE dbo.RescheduleGatewayReceipts SET State=4 WHERE Id={id}
                    """, ct);
                await tx.CommitAsync(ct);
                return RescheduleGatewayOutcome.Declined;
            case PaymentVerificationDecision.ConfirmOnce:
                var now = clock.GetUtcNow();
                if (now < a.StartedUtc || inquiry!.ProviderReference is not { Length: >0 and <=160 } reference)
                    return RescheduleGatewayOutcome.NeedsReview;
                try
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE dbo.RescheduleGatewayReceipts SET State=3,ProviderReference={reference},ObservedUtc={now}
                        WHERE Id={id}
                        """, ct);
                }
                catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
                {
                    return RescheduleGatewayOutcome.NeedsReview;
                }
                await tx.CommitAsync(ct);
                return RescheduleGatewayOutcome.Recorded;
            default: throw new ArgumentOutOfRangeException();
        }
    }

    public async Task<RescheduleGatewayOutcome> ReconcileAsync(Guid id, CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var a = await SimulatedRescheduleReceipt.Find(db, id, ct);
        if (a is null) return RescheduleGatewayOutcome.Missing;
        if (a.Disposition is not null) return RescheduleGatewayOutcome.Replayed;
        if (a.State == (int)PaymentState.Declined) return RescheduleGatewayOutcome.Declined;
        if (a.State != (int)PaymentState.Received || a.ObservedUtc is null) return RescheduleGatewayOutcome.Pending;
        var moved = await new RescheduleQuoteWriter(db, clock).ApplyGatewayAsync(a.PayerId, a.OriginalBookingId, a.RequestId,
            a.ExpectedRial, id, ct);
        if (moved.Outcome == RescheduleQuoteOutcome.Moved) return RescheduleGatewayOutcome.Moved;
        if (moved.Outcome == RescheduleQuoteOutcome.Replayed) return RescheduleGatewayOutcome.Replayed;
        if (moved.Outcome is not (RescheduleQuoteOutcome.Expired or RescheduleQuoteOutcome.Changed or RescheduleQuoteOutcome.Forbidden))
            return RescheduleGatewayOutcome.NeedsReview;

        await using var refund = await factory.CreateDbContextAsync(ct);
        await using var tx = await refund.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(refund, "Purchases", a.PurchaseId, ct) ||
            !await BookingAllocation.Lock(refund, "RescheduleGatewayReceipts", id, ct))
            return RescheduleGatewayOutcome.NeedsReview;
        a = (await SimulatedRescheduleReceipt.Find(refund, id, ct))!;
        if (a.Disposition is not null) return RescheduleGatewayOutcome.Replayed;
        if (a.State != (int)PaymentState.Received || a.ObservedUtc is null) return RescheduleGatewayOutcome.Pending;
        var wallet = await refund.Set<LedgerAccount>().Where(x => x.Kind == LedgerAccountKind.CustomerWallet && x.CustomerId == a.PayerId)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        var clearing = await refund.Set<LedgerAccount>().Where(x => x.Kind == LedgerAccountKind.GatewayClearing &&
            x.CustomerId == null && x.BranchId == null).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (wallet is null || clearing is null) return RescheduleGatewayOutcome.NeedsReview;
        foreach (var account in new[] { wallet.Value, clearing.Value }.Order())
            if (!await BookingAllocation.Lock(refund, "LedgerAccounts", account, ct)) return RescheduleGatewayOutcome.NeedsReview;
        var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = a.PurchaseId, CreatedUtc = clock.GetUtcNow(),
            EventKey = $"reschedule-gateway-unusable:{a.Id:N}" };
        refund.AddRange(doc,
            new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = clearing.Value, Side = EntrySide.Debit, AmountRial = a.ExpectedRial },
            new LedgerEntry { DocumentId = doc.Id, LineNumber = 2, AccountId = wallet.Value, Side = EntrySide.Credit, AmountRial = a.ExpectedRial });
        await refund.SaveChangesAsync(ct);
        await refund.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.RescheduleGatewayReceipts SET Disposition=2,DocumentId={doc.Id} WHERE Id={id}
            """, ct);
        await tx.CommitAsync(ct);
        return RescheduleGatewayOutcome.WalletCredited;
    }
}
