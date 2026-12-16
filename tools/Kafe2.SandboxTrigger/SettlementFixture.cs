using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static class SettlementFixture
{
    internal static async Task<int> RunAsync(KafeDbContext db, Guid invoiceId)
    {
        var proofBase = await (from i in db.Set<PurchaseInvoice>().AsNoTracking()
            join o in db.Set<Purchase>().AsNoTracking() on i.PurchaseId equals o.Id
            where i.Id == invoiceId && i.State == InvoiceState.Accepted && i.FinalizedAtUtc != null
            select new { i.FinalizedAtUtc, o.PayableRial, o.PurchasedUtc }).SingleOrDefaultAsync();
        if (proofBase is null) return 3;
        var clock = new LocalClock(proofBase.FinalizedAtUtc!.Value.ToUniversalTime().AddMinutes(2));
        var order = await new OrderFinalizationWriter(db, clock).PostFinalInvoiceAsync(invoiceId);
        if (order.Outcome is not (OrderClosingOutcome.Posted or OrderClosingOutcome.Replayed))
        { Console.Error.WriteLine($"Sandbox closing rejected: {order.Outcome}"); return 4; }
        db.ChangeTracker.Clear();
        var writer = new SettlementQueueWriter(db, clock);
        var before = await writer.QueueWithSimulatedProofAsync(invoiceId, null);
        if (before.Outcome is not SettlementQueueOutcome.AwaitFunding)
        { Console.Error.WriteLine($"No-proof result was {before.Outcome}"); return 5; }
        var proof = new SimulatedTreasuryProof("synthetic-clearing-ui-" + invoiceId.ToString("N"),
            proofBase.PayableRial, proofBase.PurchasedUtc.ToUniversalTime());
        var result = await writer.QueueWithSimulatedProofAsync(invoiceId, proof);
        if (result.Outcome is not (SettlementQueueOutcome.Queued or SettlementQueueOutcome.Replayed) || result.AmountRial <= 0)
        { Console.Error.WriteLine($"Simulated queue result was {result.Outcome}"); return 6; }
        db.ChangeTracker.Clear();
        var replay = await writer.QueueWithSimulatedProofAsync(invoiceId, proof);
        if (replay.Outcome != SettlementQueueOutcome.Replayed || replay.SettlementId != result.SettlementId)
        { Console.Error.WriteLine("Simulated queue did not replay safely."); return 7; }
        Console.WriteLine($"SYNTHETIC_SETTLEMENT {result.SettlementId:D} {result.AmountRial}");
        return 0;
    }
    private sealed class LocalClock(DateTimeOffset t) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => t;
    }
}