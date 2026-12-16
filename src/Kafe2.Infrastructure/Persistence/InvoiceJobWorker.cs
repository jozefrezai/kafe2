using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum InvoiceJobOutcome { NoDueJob, ReminderRecorded, Finalized, AlreadyHandled, Disputed, Retrying, NeedsReview, LeaseLost }

/// <summary>Processes persisted invoice work. Writes an outbox record, never a live SMS or bank payout.</summary>
public sealed class InvoiceJobWorker(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    private const int MaxAttempts = 6;
    public Task<InvoiceJobOutcome> RunOneAsync(CancellationToken ct = default) => RunAsync(null, ct);

    public Task<InvoiceJobOutcome> RunForInvoiceAsync(Guid invoice, CancellationToken ct = default) => RunAsync(invoice, ct);

    private async Task<InvoiceJobOutcome> RunAsync(Guid? invoice, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var due = db.Set<ScheduledJob>().Where(j => (j.Kind == "invoice-reminder" || j.Kind == "invoice-auto-accept") &&
            (invoice == null || j.TargetId == invoice) && j.NextAttemptUtc <= now && (j.State == JobState.Pending || j.State == JobState.Leased && j.LeaseExpiresUtc <= now));
        var job = await due.AsNoTracking().OrderBy(j => j.NextAttemptUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(ct);
        if (job is null) return InvoiceJobOutcome.NoDueJob;
        var current = due.Where(j => j.Id == job.Id && j.Attempts == job.Attempts);
        if (job.Attempts >= MaxAttempts) return await Finish(current, JobState.AttentionRequired, job.NextAttemptUtc, ct)
            ? InvoiceJobOutcome.NeedsReview : InvoiceJobOutcome.LeaseLost;
        var token = Guid.NewGuid();
        var until = now.AddMinutes(2);
        if (await current.ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.Leased)
                .SetProperty(j => j.LeaseToken, (Guid?)token).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)until)
                .SetProperty(j => j.Attempts, j => j.Attempts + 1), ct) != 1)
            return InvoiceJobOutcome.LeaseLost;

        var target = await db.Set<PurchaseInvoice>().AsNoTracking().Where(i => i.Id == job.TargetId)
            .Select(i => (Guid?)i.PurchaseId).SingleOrDefaultAsync(ct);
        InvoiceJobOutcome result;
        if (target is null) result = InvoiceJobOutcome.NeedsReview;
        else if (job.Kind == "invoice-reminder") result = await RemindAsync(target.Value, job.TargetId, ct);
        else result = await FinalizeAsync(target.Value, job.TargetId, ct);

        var state = result switch
        {
            InvoiceJobOutcome.Retrying when job.Attempts + 1 < MaxAttempts => JobState.Pending,
            InvoiceJobOutcome.Retrying or InvoiceJobOutcome.NeedsReview => JobState.AttentionRequired,
            _ => JobState.Completed
        };
        var next = state == JobState.Pending ? clock.GetUtcNow().AddMinutes(5) : job.NextAttemptUtc;
        if (!await Finish(db.Set<ScheduledJob>().Where(j => j.Id == job.Id && j.LeaseToken == token &&
            j.State == JobState.Leased), state, next, ct)) return InvoiceJobOutcome.LeaseLost;
        return state == JobState.AttentionRequired ? InvoiceJobOutcome.NeedsReview : result;
    }

    private static async Task<bool> Finish(IQueryable<ScheduledJob> query, JobState state, DateTimeOffset next, CancellationToken ct) =>
        await query.ExecuteUpdateAsync(b => b.SetProperty(j => j.State, state).SetProperty(j => j.NextAttemptUtc, next)
            .SetProperty(j => j.LeaseToken, (Guid?)null).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct) == 1;

    private async Task<InvoiceJobOutcome> RemindAsync(Guid purchase, Guid invoice, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", purchase, ct)) return InvoiceJobOutcome.NeedsReview;
        var i = await db.Set<PurchaseInvoice>().AsNoTracking().SingleAsync(i => i.Id == invoice && i.PurchaseId == purchase, ct);
        if (i.State == InvoiceState.Disputed || await db.Set<PurchaseCase>().AnyAsync(c => c.PurchaseId == purchase &&
            c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending, ct))
            return InvoiceJobOutcome.Disputed;
        var now = clock.GetUtcNow();
        if (i.State != InvoiceState.Issued || now >= i.AutoAcceptAtUtc) return InvoiceJobOutcome.AlreadyHandled;
        var eventKey = $"invoice-reminder:{invoice:N}";
        if (await db.Set<OutboxEvent>().AnyAsync(e => e.EventKey == eventKey, ct)) return InvoiceJobOutcome.AlreadyHandled;
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), ContractName = "invoice-reminder", ContractVersion = 1,
            EventKey = eventKey, OccurredUtc = now, PayloadJson = JsonSerializer.Serialize(new { PurchaseId = purchase, InvoiceId = invoice }) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return InvoiceJobOutcome.ReminderRecorded;
    }

    private async Task<InvoiceJobOutcome> FinalizeAsync(Guid purchase, Guid invoice, CancellationToken ct)
    {
        await using var transition = await factory.CreateDbContextAsync(ct);
        var accepted = await new InvoiceLifecycleWriter(transition, clock).AutoAcceptAsync(purchase, invoice, ct);
        if (accepted == InvoiceTransition.HeldByDispute) return InvoiceJobOutcome.Disputed;
        if (accepted == InvoiceTransition.TooEarly) return InvoiceJobOutcome.Retrying;
        if (accepted == InvoiceTransition.Closed) return InvoiceJobOutcome.AlreadyHandled;
        if (accepted is not (InvoiceTransition.Recorded or InvoiceTransition.Replayed)) return InvoiceJobOutcome.NeedsReview;
        await using var finance = await factory.CreateDbContextAsync(ct);
        var posted = await new OrderFinalizationWriter(finance, clock).PostFinalInvoiceAsync(invoice, ct);
        return posted.Outcome switch
        {
            OrderClosingOutcome.Posted => InvoiceJobOutcome.Finalized,
            OrderClosingOutcome.Replayed => InvoiceJobOutcome.AlreadyHandled,
            OrderClosingOutcome.HeldByDispute => InvoiceJobOutcome.Disputed,
            OrderClosingOutcome.PaymentPending or OrderClosingOutcome.FinanceSetupMissing => InvoiceJobOutcome.Retrying,
            _ => InvoiceJobOutcome.NeedsReview
        };
    }
}
