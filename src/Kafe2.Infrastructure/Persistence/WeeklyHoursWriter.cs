using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record WeeklyOpening(DayOfWeek Day, TimeOnly Opens, TimeOnly Closes);

/// <summary>Changes recurring opening hours without retroactively invalidating active allocations.</summary>
public sealed class WeeklyHoursWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<CalendarWriteOutcome> ReplaceAsync(Guid actor, Guid branchId, IReadOnlyList<WeeklyOpening> windows,
        CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branchId == Guid.Empty || windows is null || windows.Count > 42)
            return CalendarWriteOutcome.Invalid;
        var proposed = windows.ToArray();
        if (proposed.Any(w => w is null || !Enum.IsDefined(w.Day) || w.Opens == w.Closes))
            return CalendarWriteOutcome.Invalid;
        const long week = 7 * TimeSpan.TicksPerDay;
        var absolute = proposed.Select(w => (
            from: (int)w.Day * TimeSpan.TicksPerDay + w.Opens.Ticks,
            to: (int)w.Day * TimeSpan.TicksPerDay + w.Closes.Ticks + (w.Closes <= w.Opens ? TimeSpan.TicksPerDay : 0L)))
            .OrderBy(x => x.from).ToArray();
        for (int i = 1; i < absolute.Length; i++)
            if (absolute[i].from < absolute[i - 1].to) return CalendarWriteOutcome.Invalid;
        if (absolute.Length > 0 && absolute[^1].to > week + absolute[0].from)
            return CalendarWriteOutcome.Invalid;

        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh weekly hours context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Branches", branchId, ct)) return CalendarWriteOutcome.Missing;
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, branchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, branchId, "Capacity.Edit", ct))
            return CalendarWriteOutcome.Forbidden;
        var existing = await db.Set<OperatingHours>().Where(h => h.BranchId == branchId).ToListAsync(ct);
        var original = existing.Select(x => new WeeklyOpening(x.Weekday, x.OpensAt, x.ClosesAt)).ToHashSet();
        if (original.SetEquals(proposed)) return CalendarWriteOutcome.Replayed;

        var zoneId = await (from branch in db.Branches join city in db.Cities on branch.CityId equals city.Id
            where branch.Id == branchId select city.TimeZoneId).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var now = clock.GetUtcNow();
        var seats = await db.SeatResources.AsNoTracking().Where(s => s.BranchId == branchId).Select(s => s.Id).Take(201).ToListAsync(ct);
        if (seats.Count > 200) return CalendarWriteOutcome.Invalid;
        foreach (var seat in seats.Order())
            if (!await BookingAllocation.Lock(db, "SeatResources", seat, ct)) return CalendarWriteOutcome.Missing;
        var reservations = await db.Bookings.AsNoTracking().Where(b => b.BranchId == branchId && b.VisitEndsUtc > now &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed || b.State == BookingState.Arrived))
            .Select(b => new { b.StartsUtc, b.VisitEndsUtc }).Take(4001).ToListAsync(ct);
        if (reservations.Count > 4000) return CalendarWriteOutcome.Collision; // safe operator review, never skip controlled records
        foreach (var booking in reservations)
        {
            var start = TimeZoneInfo.ConvertTime(booking.StartsUtc, zone).DateTime;
            var end = TimeZoneInfo.ConvertTime(booking.VisitEndsUtc, zone).DateTime;
            var day = DateOnly.FromDateTime(start);
            if (!new[] { day, day.AddDays(-1) }.Any(d => proposed.Any(w => w.Day == d.DayOfWeek &&
                d.ToDateTime(w.Opens) <= start && end <= (w.Closes <= w.Opens ? d.AddDays(1) : d).ToDateTime(w.Closes))))
                return CalendarWriteOutcome.Collision;
        }

        // Preserve unchanged rows; delete only superseded windows in this branch.
        var desired = proposed.ToHashSet();
        db.RemoveRange(existing.Where(x => !desired.Contains(new(x.Weekday, x.OpensAt, x.ClosesAt))));
        // The current index is on branch, weekday and opening time. Remove replaced keys before insertion.
        await db.SaveChangesAsync(ct);
        db.AddRange(proposed.Where(w => !original.Contains(w)).Select(w => new OperatingHours
        { Id = Guid.NewGuid(), BranchId = branchId, Weekday = w.Day, OpensAt = w.Opens, ClosesAt = w.Closes }));
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = branchId, TargetId = branchId,
            TargetKind = "Branch", Action = "WeeklyHoursChanged", CorrelationId = Guid.NewGuid(), RecordedUtc = now });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return CalendarWriteOutcome.Recorded;
    }
}
