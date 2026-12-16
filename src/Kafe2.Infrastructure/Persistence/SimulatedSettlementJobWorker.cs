using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum SettlementJobOutcome { NoDueJob, Processed, Waiting, NeedsReview, LeaseLost }

/// <summary>Durable worker for sandbox dispatch. It does not create, confirm, or send an actual bank transfer.</summary>
public sealed class SimulatedSettlementJobWorker(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Kind = "settlement-sandbox-dispatch";
    public async Task<SettlementJobOutcome> RunOneAsync(Guid? settlementId = null, CancellationToken ct = default)
    {
        await using var control = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var due = control.Set<ScheduledJob>().Where(j => j.Kind == Kind && (!settlementId.HasValue || j.TargetId == settlementId) &&
            j.NextAttemptUtc <= now && (j.State == JobState.Pending || j.State == JobState.Leased && j.LeaseExpiresUtc <= now));
        var job = await due.AsNoTracking().OrderBy(j => j.NextAttemptUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(ct);
        if (job is null) return SettlementJobOutcome.NoDueJob;
        var lease = Guid.NewGuid();
        var expires = now.AddMinutes(2);
        if (await due.Where(j => j.Id == job.Id && j.Attempts == job.Attempts)
            .ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.Leased).SetProperty(j => j.LeaseToken, (Guid?)lease)
                .SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)expires).SetProperty(j => j.Attempts, j => j.Attempts + 1), ct) != 1)
            return SettlementJobOutcome.LeaseLost;

        var settlement = await control.Set<SettlementRequest>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == job.TargetId, ct);
        var result = SettlementTransferOutcome.Missing;
        // A 48-hour overdue request needs attention; it is not silently discarded or considered paid.
        if (settlement is not null && now < settlement.EligibleUtc.AddHours(48))
        {
            await using var action = await factory.CreateDbContextAsync(ct);
            result = await new SimulatedSettlementTransferWriter(action, clock).DispatchAsync(job.TargetId, ct);
        }
        var state = result switch
        {
            SettlementTransferOutcome.Sent or SettlementTransferOutcome.Replayed => JobState.Completed,
            SettlementTransferOutcome.Disputed or SettlementTransferOutcome.InsufficientFunds or SettlementTransferOutcome.NotReady
                 => JobState.Pending,
            _ => JobState.AttentionRequired
        };
        var wait = result == SettlementTransferOutcome.Disputed ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(10);
        var next = state == JobState.Pending ? now.Add(wait) : job.NextAttemptUtc;
        if (await control.Set<ScheduledJob>().Where(j => j.Id == job.Id && j.LeaseToken == lease && j.State == JobState.Leased)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, state).SetProperty(j => j.NextAttemptUtc, next)
                .SetProperty(j => j.LeaseToken, (Guid?)null).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct) != 1)
            return SettlementJobOutcome.LeaseLost;
        return state switch
        {
            JobState.Completed => SettlementJobOutcome.Processed,
            JobState.Pending => SettlementJobOutcome.Waiting,
            _ => SettlementJobOutcome.NeedsReview
        };
    }
}
