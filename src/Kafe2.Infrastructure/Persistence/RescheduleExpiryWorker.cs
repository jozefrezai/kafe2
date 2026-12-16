using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum RescheduleExpiryRun { NoDueJob, Completed, Retrying, NeedsReview, LeaseLost }

/// <summary>Processes at most one due staged destination. A crash leaves a reclaimable lease.</summary>
public sealed class RescheduleExpiryWorker(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Kind = "reschedule-hold-expiry";
    private const int MaximumAttempts = 5;

    public Task<RescheduleExpiryRun> RunOneAsync(CancellationToken ct = default) => RunAsync(Kind, null, ct);

    public Task<RescheduleExpiryRun> RunCheckoutOneAsync(Guid? bookingId = null, CancellationToken ct = default) =>
        RunAsync("checkout-hold-expiry", bookingId, ct);

    private async Task<RescheduleExpiryRun> RunAsync(string kind, Guid? bookingId, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var due = db.Set<ScheduledJob>().Where(j => j.Kind == kind && (bookingId == null || j.TargetId == bookingId) && j.NextAttemptUtc <= now &&
            (j.State == JobState.Pending || (j.State == JobState.Leased && j.LeaseExpiresUtc <= now)));
        var target = await due.AsNoTracking().OrderBy(j => j.NextAttemptUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(ct);
        if (target is null) return RescheduleExpiryRun.NoDueJob;
        var selected = due.Where(j => j.Id == target.Id && j.Attempts == target.Attempts);
        if (target.Attempts >= MaximumAttempts)
            return await selected.ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.AttentionRequired)
                .SetProperty(j => j.LeaseToken, (Guid?)null).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct) == 1
                ? RescheduleExpiryRun.NeedsReview : RescheduleExpiryRun.LeaseLost;

        var token = Guid.NewGuid();
        var leaseUntil = now.AddMinutes(2);
        if (await selected.ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.Leased)
                .SetProperty(j => j.LeaseToken, (Guid?)token).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)leaseUntil)
                .SetProperty(j => j.Attempts, j => j.Attempts + 1), ct) != 1)
            return RescheduleExpiryRun.LeaseLost;
        // Never allow this job kind to expire a normal checkout or the original paid booking.
        var linked = kind == Kind ? await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.RescheduleHolds WHERE TargetBookingId={target.TargetId}
            """).SingleAsync(ct) : await db.Set<Purchase>().CountAsync(p => p.BookingId == target.TargetId, ct);
        HoldExpiryOutcome expired = HoldExpiryOutcome.Missing;
        if (linked == 1)
        {
            await using var jobDb = await factory.CreateDbContextAsync(ct);
            expired = await new HoldExpiryWriter(jobDb, clock).TryExpireAsync(target.TargetId, ct);
        }

        var state = expired switch
        {
            HoldExpiryOutcome.Expired or HoldExpiryOutcome.AlreadyExpired => JobState.Completed,
            HoldExpiryOutcome.NotDue or HoldExpiryOutcome.AwaitBankInquiry or HoldExpiryOutcome.AwaitFundsReconciliation or
                HoldExpiryOutcome.AwaitWalletRelease when target.Attempts + 1 < MaximumAttempts => JobState.Pending,
            _ => JobState.AttentionRequired
        };
        var next = state == JobState.Pending ? clock.GetUtcNow().AddMinutes(1) : target.NextAttemptUtc;
        if (await db.Set<ScheduledJob>().Where(j => j.Id == target.Id && j.State == JobState.Leased && j.LeaseToken == token)
            .ExecuteUpdateAsync(b => b.SetProperty(j => j.State, state).SetProperty(j => j.NextAttemptUtc, next)
                .SetProperty(j => j.LeaseToken, (Guid?)null).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct) != 1)
            return RescheduleExpiryRun.LeaseLost;
        return state switch
        {
            JobState.Completed => RescheduleExpiryRun.Completed,
            JobState.Pending => RescheduleExpiryRun.Retrying,
            _ => RescheduleExpiryRun.NeedsReview
        };
    }
}
