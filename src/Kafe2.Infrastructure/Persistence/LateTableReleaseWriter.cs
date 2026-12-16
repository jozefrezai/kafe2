using System.Data;
using System.Text.Json;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum LateTableOutcome { Missing, Closed, TooEarly, Released, Replayed }
/// <summary>Releases only expired arrival capacity. Payment and the customer's absence status stay unchanged.</summary>
public sealed class LateTableReleaseWriter(KafeDbContext db, TimeProvider clock)
{
    internal const string Kind = "booking-table-release";

    internal static IQueryable<Guid> ReleasedSlots(KafeDbContext db) => db.Database.SqlQuery<Guid>($"""
        SELECT BookingId AS [Value] FROM dbo.LateTableRelease WHERE ReclaimedUtc IS NULL
        """);

    internal static Task<int> ReclaimAsync(KafeDbContext db, Guid booking, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.LateTableRelease SET ReclaimedUtc={now}
            WHERE BookingId={booking} AND ReclaimedUtc IS NULL AND ReleasedUtc<={now}
            """, ct);

    public async Task<LateTableOutcome> TryReleaseAsync(Guid id, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh late-table context.");
        var seat = await db.Bookings.AsNoTracking().Where(b => b.Id == id).Select(b => (Guid?)b.SeatResourceId).SingleOrDefaultAsync(ct);
        if (seat is null) return LateTableOutcome.Missing;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "SeatResources", seat.Value, ct) ||
            !await BookingAllocation.Lock(db, "Bookings", id, ct)) return LateTableOutcome.Missing;
        var b = await db.Bookings.AsNoTracking().SingleAsync(b => b.Id == id, ct);
        if (b.SeatResourceId != seat.Value) return LateTableOutcome.TooEarly; // Re-read the new seat on retry.
        if (b.State != BookingState.Confirmed || await db.Set<Visit>().AnyAsync(v => v.BookingId == id, ct))
            return LateTableOutcome.Closed;
        var snapshot = await db.Set<Purchase>().AsNoTracking().Where(p => p.BookingId == id)
            .Select(p => p.PolicySnapshotJson).SingleOrDefaultAsync(ct);
        if (snapshot is null) return LateTableOutcome.Closed;
        var deadlines = ReservationTerminalPolicy.Default.Timing;
        using (var json = JsonDocument.Parse(snapshot))
            if (json.RootElement.ValueKind == JsonValueKind.Object &&
                json.RootElement.TryGetProperty("TerminalPolicy", out var saved) &&
                saved.Deserialize<ReservationTerminalPolicy>() is { } frozen && frozen.Valid())
                deadlines = frozen.Timing;
        var extension = await db.Set<BookingExtension>().Where(e => e.BookingId == id && e.State == ReviewState.Accepted)
            .Select(e => (DateTimeOffset?)e.RequestedUntilUtc).MaxAsync(ct);
        var due = b.StartsUtc.AddMinutes(deadlines.ReleaseMinutes);
        if (extension is { } until && until > due) due = until;
        var now = clock.GetUtcNow();
        if (now < due) return LateTableOutcome.TooEarly;
        if (await ReleasedSlots(db).AnyAsync(key => key == id, ct)) return LateTableOutcome.Replayed;
        var version = await db.Database.SqlQuery<int>($"""
            SELECT ReleaseCount AS [Value] FROM dbo.LateTableRelease WHERE BookingId={id}
            """).SingleOrDefaultAsync(ct);
        var next = checked(version + 1);
        if (version == 0) await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LateTableRelease (BookingId,ReleasedUtc,ReleaseCount) VALUES ({id},{now},{next})
            """, ct);
        else await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.LateTableRelease SET ReleasedUtc={now},ReclaimedUtc=NULL,ReleaseCount={next} WHERE BookingId={id}
            """, ct);
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = $"booking-table-released:{id:N}:{next}",
            ContractName = "booking-table-released", ContractVersion = 1, OccurredUtc = now,
            PayloadJson = JsonSerializer.Serialize(new { BookingId = id }) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return LateTableOutcome.Released;
    }
}