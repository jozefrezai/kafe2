using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum SyntheticPayoutState { Unknown, Failed, Paid }
public enum SettlementTransferOutcome { Missing, Invalid, Disputed, NotReady, InsufficientFunds, Sent, Unknown, Failed, Paid, Replayed, NeedsReview }
public sealed record SyntheticPayoutEvidence(string IdempotencyKey, long AmountRial, SyntheticPayoutState State,
    string? ProviderReference, DateTimeOffset ObservedUtc);

/// <summary>Simulates a payout request and inquiry. No network or bank transport is accessible here.</summary>
public sealed class SimulatedSettlementTransferWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<SettlementTransferOutcome> DispatchAsync(Guid id, CancellationToken ct = default)
    {
        EnsureFresh();
        var purchase = await FindPurchase(id, ct);
        if (purchase is null) return SettlementTransferOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", purchase.Value, ct))
            return SettlementTransferOutcome.Missing;
        var s = await db.Set<SettlementRequest>().SingleAsync(x => x.Id == id && x.PurchaseId == purchase, ct);
        if (s.State is SettlementState.Sent or SettlementState.Unknown or SettlementState.Paid)
            return SettlementTransferOutcome.Replayed; // Never send a second instruction for an uncertain payout.
        if (s.State != SettlementState.Queued || s.EligibleUtc > clock.GetUtcNow()) return SettlementTransferOutcome.NotReady;
        if (await db.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == purchase && c.Kind == CaseKind.Dispute &&
            c.State == ReviewState.Pending, ct)) return SettlementTransferOutcome.Disputed;
        if (!await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.SettlementFundingEvidence WHERE SettlementId={id}
            """).AnyAsync(x => x == 1, ct))
            return SettlementTransferOutcome.NotReady;
        var account = await Account(LedgerAccountKind.Bank, null, ct);
        if (account is not { } bank || !await BookingAllocation.Lock(db, "LedgerAccounts", bank, ct))
            return SettlementTransferOutcome.NeedsReview;
        var reserved = await db.Set<SettlementRequest>().Where(x => x.State == SettlementState.Sent || x.State == SettlementState.Unknown)
            .GroupBy(_ => 1).Select(g => g.Sum(x => (decimal)x.AmountRial)).SingleOrDefaultAsync(ct);
        if (await BankBalance(bank, ct) - reserved < s.AmountRial) return SettlementTransferOutcome.InsufficientFunds;
        s.State = SettlementState.Sent;
        s.SentUtc = clock.GetUtcNow();
        Event("settlement-simulated-sent", s, s.SentUtc.Value);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return SettlementTransferOutcome.Sent;
    }

    public async Task<SettlementTransferOutcome> ObserveInquiryAsync(Guid id, SyntheticPayoutEvidence reply,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reply);
        if (reply.ObservedUtc.Offset != TimeSpan.Zero || reply.ObservedUtc > clock.GetUtcNow() || !Enum.IsDefined(reply.State))
            return SettlementTransferOutcome.Invalid;
        EnsureFresh();
        var purchase = await FindPurchase(id, ct);
        if (purchase is null) return SettlementTransferOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", purchase.Value, ct)) return SettlementTransferOutcome.Missing;
        var s = await db.Set<SettlementRequest>().SingleAsync(x => x.Id == id && x.PurchaseId == purchase, ct);
        if (s.SentUtc is not { } sent || reply.ObservedUtc < sent) return SettlementTransferOutcome.NotReady;
        if (!StringComparer.Ordinal.Equals(s.IdempotencyKey, reply.IdempotencyKey) || reply.AmountRial != s.AmountRial)
            return SettlementTransferOutcome.Invalid;
        if (s.State == SettlementState.Paid)
            return reply.State == SyntheticPayoutState.Paid && s.BankReference == reply.ProviderReference
                ? SettlementTransferOutcome.Replayed : SettlementTransferOutcome.NeedsReview;
        if (reply.State == SyntheticPayoutState.Paid)
        {
            if (reply.ProviderReference is not { Length: >0 and <=160 } reference ||
                !reference.StartsWith("synthetic-payout-", StringComparison.Ordinal) ||
                !reference.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return SettlementTransferOutcome.Invalid;
            var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == purchase, ct);
            var bank = await Account(LedgerAccountKind.Bank, null, ct);
            var branch = await Account(LedgerAccountKind.BranchPayable, order.BranchId, ct);
            if (bank is null || branch is null) return SettlementTransferOutcome.NeedsReview;
            foreach (var account in new[] { bank.Value, branch.Value }.Order())
                if (!await BookingAllocation.Lock(db, "LedgerAccounts", account, ct)) return SettlementTransferOutcome.NeedsReview;
            if (await db.Set<SettlementRequest>().AnyAsync(x => x.Id != s.Id && x.BankReference == reference, ct))
                return SettlementTransferOutcome.NeedsReview;
            // A confirmed external transfer is recorded even if a dispute opened after sending.
            // That dispute is preserved for support; it must never cause a duplicate transfer.
            var liability = await db.Set<LedgerEntry>().Where(e => e.AccountId == branch.Value).GroupBy(_ => 1)
                .Select(g => g.Sum(e => e.Side == EntrySide.Credit ? (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
            if (liability < s.AmountRial || await BankBalance(bank.Value, ct) < s.AmountRial)
                return SettlementTransferOutcome.NeedsReview;
            var doc = new LedgerDocument { Id = Guid.NewGuid(), PurchaseId = order.Id, AdjustsDocumentId = s.ObligationDocumentId,
                CreatedUtc = clock.GetUtcNow(), EventKey = $"settlement-simulated-paid:{s.Id:N}" };
            db.AddRange(doc, new LedgerEntry { DocumentId = doc.Id, LineNumber = 1, AccountId = branch.Value,
                Side = EntrySide.Debit, AmountRial = s.AmountRial }, new LedgerEntry { DocumentId = doc.Id, LineNumber = 2,
                AccountId = bank.Value, Side = EntrySide.Credit, AmountRial = s.AmountRial });
            s.State = SettlementState.Paid; s.ConfirmedUtc = reply.ObservedUtc; s.BankReference = reference;
            Event("settlement-simulated-paid", s, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return SettlementTransferOutcome.Paid;
        }
        var state = reply.State == SyntheticPayoutState.Unknown ? SettlementState.Unknown : SettlementState.Failed;
        if (s.State == state || s.State == SettlementState.Failed) return SettlementTransferOutcome.Replayed;
        s.State = state;
        Event(state == SettlementState.Unknown ? "settlement-simulated-unknown" : "settlement-simulated-failed", s, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return state == SettlementState.Unknown ? SettlementTransferOutcome.Unknown : SettlementTransferOutcome.Failed;
    }

    private Task<Guid?> FindPurchase(Guid settlement, CancellationToken ct) => db.Set<SettlementRequest>().AsNoTracking()
        .Where(x => x.Id == settlement).Select(x => (Guid?)x.PurchaseId).SingleOrDefaultAsync(ct);
    private Task<Guid?> Account(LedgerAccountKind kind, Guid? branch, CancellationToken ct) =>
        db.Set<LedgerAccount>().Where(x => x.Kind == kind && x.BranchId == branch && x.CustomerId == null)
            .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
    private Task<decimal> BankBalance(Guid account, CancellationToken ct) => db.Set<LedgerEntry>()
        .Where(e => e.AccountId == account).GroupBy(_ => 1)
        .Select(g => g.Sum(e => e.Side == EntrySide.Debit ? (decimal)e.AmountRial : -(decimal)e.AmountRial)).SingleOrDefaultAsync(ct);
    private void Event(string name, SettlementRequest s, DateTimeOffset now) => db.Add(new OutboxEvent
    {
        Id = Guid.NewGuid(), EventKey = $"{name}:{s.Id:N}", ContractName = name, ContractVersion = 1,
        OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { SettlementId = s.Id, s.PurchaseId, s.AmountRial })
    });
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh settlement transfer context.");
    }
}
