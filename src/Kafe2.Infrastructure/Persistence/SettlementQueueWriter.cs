using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum SettlementQueueOutcome { Missing, Invalid, AwaitFunding, AwaitInvoice, Disputed, FundingMismatch, NoBranchShare, Queued, Replayed }
public sealed record SettlementQueueResult(SettlementQueueOutcome Outcome, Guid? SettlementId = null, long AmountRial = 0);
public sealed record SimulatedTreasuryProof(string Reference, long FundedRial, DateTimeOffset FundsAvailableUtc);

/// <summary>Internal sandbox: queue only after matching confirmed funds and the immutable closing journal. No transfer call.</summary>
public sealed class SettlementQueueWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<SettlementQueueResult> QueueWithSimulatedProofAsync(Guid invoiceId, SimulatedTreasuryProof? evidence,
        CancellationToken ct = default)
    {
        if (invoiceId == Guid.Empty) return new(SettlementQueueOutcome.Invalid);
        if (evidence is not null && (string.IsNullOrWhiteSpace(evidence.Reference) || evidence.Reference.Length > 96 ||
            !evidence.Reference.StartsWith("synthetic-clearing-", StringComparison.Ordinal) ||
            !evidence.Reference.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') || evidence.FundedRial <= 0 ||
            evidence.FundsAvailableUtc.Offset != TimeSpan.Zero))
            return new(SettlementQueueOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh settlement context.");

        var id = await db.Set<PurchaseInvoice>().AsNoTracking().Where(i => i.Id == invoiceId)
            .Select(i => (Guid?)i.PurchaseId).SingleOrDefaultAsync(ct);
        if (id is null) return new(SettlementQueueOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", id.Value, ct)) return new(SettlementQueueOutcome.Missing);
        if (await db.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == id && c.Kind == CaseKind.Dispute &&
                c.State == ReviewState.Pending, ct))
            return new(SettlementQueueOutcome.Disputed);
        var invoice = await db.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(i => i.Id == invoiceId, ct);
        if (invoice.State == InvoiceState.Disputed) return new(SettlementQueueOutcome.Disputed);
        var now = clock.GetUtcNow();
        if (invoice.State != InvoiceState.Accepted || invoice.FinalizedAtUtc is not { } finalized || now < finalized)
            return new(SettlementQueueOutcome.AwaitInvoice);
        var order = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == id, ct);
        var journal = await db.Set<LedgerDocument>().AsNoTracking().SingleOrDefaultAsync(d => d.PurchaseId == id &&
            d.EventKey == $"invoice:close:{invoiceId:N}", ct);
        if (journal is null) return new(SettlementQueueOutcome.AwaitInvoice);
        var lines = await (from line in db.Set<LedgerEntry>().AsNoTracking()
            join account in db.Set<LedgerAccount>().AsNoTracking() on line.AccountId equals account.Id
            where line.DocumentId == journal.Id
            select new { line.AmountRial, line.Side, account.Kind, account.BranchId }).ToListAsync(ct);
        var debit = lines.Where(l => l.Kind == LedgerAccountKind.OrderPrepayment && l.Side == EntrySide.Debit).ToArray();
        var payable = lines.Where(l => l.Kind == LedgerAccountKind.BranchPayable && l.Side == EntrySide.Credit).ToArray();
        if (debit.Length != 1 || payable.Length > 1 || payable.Any(l => l.BranchId != order.BranchId) ||
            lines.Where(l => l.Side == EntrySide.Debit).Sum(l => (decimal)l.AmountRial) !=
            lines.Where(l => l.Side == EntrySide.Credit).Sum(l => (decimal)l.AmountRial))
            return new(SettlementQueueOutcome.FundingMismatch);
        if (payable.Length == 0) return new(SettlementQueueOutcome.NoBranchShare);
        if (evidence is null || evidence.FundsAvailableUtc > now) return new(SettlementQueueOutcome.AwaitFunding);
        if (evidence.FundedRial != debit[0].AmountRial || evidence.FundsAvailableUtc < order.PurchasedUtc)
            return new(SettlementQueueOutcome.FundingMismatch);
        var previous = await db.Set<SettlementRequest>().AsNoTracking().SingleOrDefaultAsync(s => s.ObligationDocumentId == journal.Id, ct);
        if (previous is not null)
        {
            var match = await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM dbo.SettlementFundingEvidence
                WHERE SettlementId={previous.Id} AND BankProofReference={evidence.Reference}
                AND FundedRial={evidence.FundedRial} AND FundsAvailableUtc={evidence.FundsAvailableUtc}
                """).AnyAsync(x => x == 1, ct);
            return match ? new(SettlementQueueOutcome.Replayed, previous.Id, previous.AmountRial)
                : new(SettlementQueueOutcome.FundingMismatch);
        }
        var job = new SettlementRequest { Id = Guid.NewGuid(), ObligationDocumentId = journal.Id, PurchaseId = order.Id,
            AmountRial = payable[0].AmountRial, IdempotencyKey = $"settlement:{journal.Id:N}", State = SettlementState.Queued,
            EligibleUtc = evidence.FundsAvailableUtc > finalized ? evidence.FundsAvailableUtc : finalized };
        db.AddRange(job, new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"settlement-sandbox-dispatch:{job.Id:N}",
            Kind = SimulatedSettlementJobWorker.Kind, State = JobState.Pending, TargetId = job.Id, NextAttemptUtc = job.EligibleUtc },
            new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"settlement-queued:{job.Id:N}",
            ContractName = "settlement-queued", ContractVersion = 1, OccurredUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { SettlementId = job.Id, job.PurchaseId, job.AmountRial }) });
        await db.SaveChangesAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.SettlementFundingEvidence (SettlementId,BankProofReference,FundedRial,FundsAvailableUtc)
                VALUES ({job.Id},{evidence.Reference},{evidence.FundedRial},{evidence.FundsAvailableUtc})
                """, ct);
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 2601 or 2627)
        {
            return new(SettlementQueueOutcome.FundingMismatch);
        }
        await tx.CommitAsync(ct);
        return new(SettlementQueueOutcome.Queued, job.Id, job.AmountRial);
    }
}