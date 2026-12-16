using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum NoticePumpOutcome { NoWork, Materialized, Acknowledged, InvalidEvent }

/// <summary>Restart-safe consumer of local outbox rows. This never sends email, push, or SMS.</summary>
public sealed class OperationalNoticePump(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Consumer = "local-notice:v1";
    public async Task<NoticePumpOutcome> RunOneAsync(Guid? specific = null, CancellationToken ct = default)
    {
        await using var selection = await factory.CreateDbContextAsync(ct);
        var evt = await selection.Set<OutboxEvent>().AsNoTracking()
            .Where(e => (!specific.HasValue || e.Id == specific) && e.OccurredUtc <= clock.GetUtcNow() &&
                (e.ContractName == "onsite-increase-funded" || e.ContractName == "booking-funded" ||
                 e.ContractName == "reservation-terminal" || e.ContractName == "invoice-issued" ||
                 e.ContractName == "invoice-reminder" || e.ContractName == "invoice-accepted") &&
                !selection.Set<InboxReceipt>().Any(r => r.Consumer == Consumer && r.EventKey == e.EventKey))
            .OrderBy(e => e.OccurredUtc).ThenBy(e => e.Id).FirstOrDefaultAsync(ct);
        if (evt is null) return NoticePumpOutcome.NoWork;
        await using var delivery = await factory.CreateDbContextAsync(ct);
        var outcome = await new OperationalNotices(delivery, clock).MaterializeAsync(evt.Id, ct);
        if (outcome is OperationalNoticeOutcome.Missing or OperationalNoticeOutcome.Unsupported)
            return NoticePumpOutcome.InvalidEvent;
        selection.Add(new InboxReceipt { Consumer = Consumer, EventKey = evt.EventKey, ReceivedUtc = clock.GetUtcNow() });
        try { await selection.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return NoticePumpOutcome.Acknowledged; }
        return outcome == OperationalNoticeOutcome.Recorded ? NoticePumpOutcome.Materialized : NoticePumpOutcome.Acknowledged;
    }
}
