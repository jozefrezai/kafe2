using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum InitialReceiptPumpOutcome { NoWork, Deferred, Posted, AlreadyPosted, Ignored }

/// <summary>Replays durable checkout and increase receipts. The writers revalidate bank attempts and balance each journal.</summary>
public sealed class InitialGatewayReceiptPump(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Consumer = "gateway-reconciliation:v2";
    private const int Page = 20;
    // A window of unresolved older receipts must not starve newer receipts.
    private int deferredOffset;
    public async Task<InitialReceiptPumpOutcome> RunOneAsync(Guid? specific = null, CancellationToken ct = default)
    {
        await using var selection = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var skip = specific.HasValue ? 0 : Volatile.Read(ref deferredOffset);
        var due = await selection.Set<OutboxEvent>().AsNoTracking()
            .Where(e => (!specific.HasValue || e.Id == specific) && e.OccurredUtc <= now &&
                e.ContractName == "gateway-funds-observed" && !selection.Set<InboxReceipt>()
                    .Any(r => r.Consumer == Consumer && r.EventKey == e.EventKey))
            .OrderBy(e => e.OccurredUtc).ThenBy(e => e.Id).Skip(skip).Take(Page).ToListAsync(ct);
        foreach (var e in due)
        {
            var id = PaymentReference(e);
            var outcome = InitialReceiptPumpOutcome.Ignored;
            var payment = id is { } pair ? await (from a in selection.Set<GatewayAttempt>() join p in selection.Set<PurchasePayment>()
                on a.PaymentId equals p.Id where a.Id == pair.Attempt && p.Id == pair.Payment &&
                a.State == PaymentState.Received && a.FundsReceivedUtc != null
                select new { p.Id, p.IsOnsiteIncrease, p.PurchaseId, p.TotalRial }).SingleOrDefaultAsync(ct) : null;
            if (payment?.IsOnsiteIncrease == true)
            {
                if (await OnsiteIncreaseWriter.ReadFrozenMinutes(selection, payment.Id, payment.PurchaseId, payment.TotalRial, ct)
                    is not (>= 1 and <= 720)) continue; // An unsupported legacy or malformed snapshot cannot drive a payment.
                await using var db = await factory.CreateDbContextAsync(ct);
                var increase = await new OnsiteIncreaseWriter(db, clock, new()).ReconcileAsync(payment.Id, ct);
                if (increase.Outcome is OnsiteIncreaseOutcome.Posted or OnsiteIncreaseOutcome.WalletCredited)
                    outcome = InitialReceiptPumpOutcome.Posted;
                else if (increase.Outcome == OnsiteIncreaseOutcome.Replayed) outcome = InitialReceiptPumpOutcome.AlreadyPosted;
                else continue;
            }
            else if (payment is not null)
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                var result = await new CheckoutReconciliationWriter(db, clock).ReconcileInitialAsync(payment.Id, ct);
                switch (result.Outcome)
                {
                    case CheckoutReconciliationOutcome.Confirmed:
                    case CheckoutReconciliationOutcome.RefundedAfterRelease:
                        outcome = InitialReceiptPumpOutcome.Posted;
                        break;
                    case CheckoutReconciliationOutcome.Replayed:
                        outcome = InitialReceiptPumpOutcome.AlreadyPosted;
                        break;
                    default:
                        continue; // Remains durable for retry/review. No acknowledgement or new debit.
                }
            }
            selection.Add(new InboxReceipt { Consumer = Consumer, EventKey = e.EventKey, ReceivedUtc = now });
            try { await selection.SaveChangesAsync(ct); }
            catch (DbUpdateException x) when (x.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
            { return InitialReceiptPumpOutcome.AlreadyPosted; }
            return outcome;
        }
        if (!specific.HasValue)
            Interlocked.Exchange(ref deferredOffset, due.Count < Page || skip >= int.MaxValue - Page ? 0 : skip + Page);
        return due.Count == 0 ? InitialReceiptPumpOutcome.NoWork : InitialReceiptPumpOutcome.Deferred;
    }

    private static (Guid Attempt, Guid Payment)? PaymentReference(OutboxEvent e)
    {
        if (e.ContractVersion != 1) return null;
        try
        {
            using var json = JsonDocument.Parse(e.PayloadJson);
            var doc = json.RootElement;
            if (doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty("AttemptId", out var a) &&
                a.ValueKind == JsonValueKind.String && a.TryGetGuid(out var attempt) && attempt != Guid.Empty &&
                doc.TryGetProperty("PaymentId", out var p) && p.ValueKind == JsonValueKind.String &&
                p.TryGetGuid(out var payment) && payment != Guid.Empty && e.EventKey == $"gateway-funds-observed:{attempt:N}")
                return (attempt, payment);
        }
        catch (JsonException) { }
        return null;
    }
}