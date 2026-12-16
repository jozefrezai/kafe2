using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum NoShowJobOutcome { NoWork, Completed, Waiting, NeedsReview, LeaseLost }

/// <summary>Rerunnable scheduled no-show processing. The writer validates the actual frozen deadline and any extension.</summary>
public sealed class NoShowJobWorker(IDbContextFactory<KafeDbContext> factory, TimeProvider clock)
{
    internal const string Kind = "booking-no-show";
    // The caller holds the booking lock; update both jobs in the same commit as the booking.
    internal static async Task ShiftAsync(KafeDbContext db, Guid booking, DateTimeOffset start, string snapshot,
        DateTimeOffset? extension, CancellationToken ct)
    {
        var deadlines = ReservationTerminalPolicy.Default.Timing;
        using (var json = System.Text.Json.JsonDocument.Parse(snapshot))
            if (json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                json.RootElement.TryGetProperty("TerminalPolicy", out var saved) &&
                System.Text.Json.JsonSerializer.Deserialize<ReservationTerminalPolicy>(saved) is { } frozen && frozen.Valid())
                deadlines = frozen.Timing;
        foreach (var (kind, minutes) in new[] { (LateTableReleaseWriter.Kind, deadlines.ReleaseMinutes), (Kind, deadlines.NoShowMinutes) })
        {
            var next = start.AddMinutes(minutes);
            if (extension is { } extended && extended > next) next = extended;
            var key = $"{kind}:{booking:N}";
            var changed = await db.Set<ScheduledJob>().Where(j => j.JobKey == key && j.TargetId == booking)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.NextAttemptUtc, next).SetProperty(j => j.State, JobState.Pending)
                    .SetProperty(j => j.Attempts, 0).SetProperty(j => j.LeaseToken, (Guid?)null)
                    .SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct);
            if (changed == 0) db.Add(new ScheduledJob { Id = Guid.NewGuid(), JobKey = key, TargetId = booking,
                Kind = kind, NextAttemptUtc = next, State = JobState.Pending });
        }
    }

    public async Task<NoShowJobOutcome> RunOneAsync(Guid? bookingId = null, CancellationToken ct = default)
    {
        await using var control = await factory.CreateDbContextAsync(ct);
        var now = clock.GetUtcNow();
        var due = control.Set<ScheduledJob>().Where(j => (j.Kind == Kind || j.Kind == LateTableReleaseWriter.Kind) && (!bookingId.HasValue || j.TargetId == bookingId) &&
            j.NextAttemptUtc <= now && (j.State == JobState.Pending || j.State == JobState.Leased && j.LeaseExpiresUtc <= now));
        var job = await due.AsNoTracking().OrderBy(j => j.NextAttemptUtc).ThenBy(j => j.Id).FirstOrDefaultAsync(ct);
        if (job is null) return NoShowJobOutcome.NoWork;
        var lease = Guid.NewGuid(); var until = now.AddMinutes(2);
        if (await due.Where(j => j.Id == job.Id && j.Attempts == job.Attempts)
            .ExecuteUpdateAsync(b => b.SetProperty(j => j.State, JobState.Leased).SetProperty(j => j.LeaseToken, (Guid?)lease)
                .SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)until).SetProperty(j => j.Attempts, j => j.Attempts + 1), ct) != 1)
            return NoShowJobOutcome.LeaseLost;
        await using var pending = await factory.CreateDbContextAsync(ct);
        JobState state;
        if (job.Kind == LateTableReleaseWriter.Kind)
            state = (await new LateTableReleaseWriter(pending, clock).TryReleaseAsync(job.TargetId, ct)) switch
            {
                LateTableOutcome.Released or LateTableOutcome.Replayed or LateTableOutcome.Closed => JobState.Completed,
                LateTableOutcome.TooEarly => JobState.Pending,
                _ => JobState.AttentionRequired
            };
        else state = (await new ReservationTerminalWriter(pending, clock, ReservationTerminalPolicy.Default)
            .ApplyNoShowAsync(job.TargetId, ct)).Outcome switch
        {
            ReservationTerminalOutcome.Recorded or ReservationTerminalOutcome.Replayed or ReservationTerminalOutcome.Closed => JobState.Completed,
            ReservationTerminalOutcome.TooEarly => JobState.Pending,
            ReservationTerminalOutcome.NeedsReview when job.Attempts < 6 => JobState.Pending,
            _ => JobState.AttentionRequired
        };
        var next = state == JobState.Pending ? now.AddMinutes(5) : job.NextAttemptUtc;
        if (await control.Set<ScheduledJob>().Where(j => j.Id == job.Id && j.State == JobState.Leased && j.LeaseToken == lease)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.State, state).SetProperty(j => j.NextAttemptUtc, next)
                .SetProperty(j => j.LeaseToken, (Guid?)null).SetProperty(j => j.LeaseExpiresUtc, (DateTimeOffset?)null), ct) != 1)
            return NoShowJobOutcome.LeaseLost;
        return state switch { JobState.Completed => NoShowJobOutcome.Completed, JobState.Pending => NoShowJobOutcome.Waiting,
            _ => NoShowJobOutcome.NeedsReview };
    }
}
