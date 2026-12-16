using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum CalendarWriteOutcome { Invalid, Missing, Forbidden, Collision, ChangedRequest, Recorded, Replayed }
public sealed record CalendarBlock(Guid Id, Guid BranchId, Guid? SeatId, DateTimeOffset StartsUtc, DateTimeOffset EndsUtc,
    OccupancyKind? Kind = null);

/// <summary>Owner calendar writes share seat locks with checkout. Existing bookings are never silently cancelled.</summary>
public sealed class CapacityCalendarWriter(KafeDbContext db, TimeProvider clock)
{
    public async Task<CalendarWriteOutcome> BlockAsync(Guid actor, CalendarBlock r, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(r);
        var now = clock.GetUtcNow();
        if (actor == Guid.Empty || r.Id == Guid.Empty || r.BranchId == Guid.Empty || r.SeatId == Guid.Empty ||
            r.Kind is { } kind && (!Enum.IsDefined(kind) || r.SeatId is null) ||
            r.StartsUtc.Offset != TimeSpan.Zero || r.EndsUtc.Offset != TimeSpan.Zero || r.EndsUtc <= r.StartsUtc ||
            r.EndsUtc - r.StartsUtc > TimeSpan.FromDays(7))
            return CalendarWriteOutcome.Invalid;
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh calendar context.");
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Branches", r.BranchId, ct)) return CalendarWriteOutcome.Missing;
        var access = new BranchAccessReader(db);
        if (!await access.CanOwnerReadAsync(actor, r.BranchId, ct) &&
            !await access.HasScopedPermissionAsync(actor, r.BranchId, "Capacity.Edit", ct))
            return CalendarWriteOutcome.Forbidden;

        var oldClosure = await db.Set<BranchClosure>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == r.Id, ct);
        var oldOccupancy = await db.Set<SeatOccupancy>().AsNoTracking().SingleOrDefaultAsync(c => c.Id == r.Id, ct);
        if (oldClosure is not null || oldOccupancy is not null)
        {
            var same = oldClosure is not null && r.Kind is null && oldClosure.BranchId == r.BranchId &&
                oldClosure.SeatResourceId == r.SeatId && oldClosure.StartsUtc == r.StartsUtc && oldClosure.EndsUtc == r.EndsUtc ||
                oldOccupancy is not null && oldOccupancy.BranchId == r.BranchId && oldOccupancy.Kind == r.Kind &&
                oldOccupancy.SeatResourceId == r.SeatId && oldOccupancy.StartsUtc == r.StartsUtc && oldOccupancy.EndsUtc == r.EndsUtc;
            return same ? CalendarWriteOutcome.Replayed : CalendarWriteOutcome.ChangedRequest;
        }
        if (r.StartsUtc < now.AddMinutes(-5) || r.StartsUtc > now.AddDays(365) || r.EndsUtc <= now)
            return CalendarWriteOutcome.Invalid;
        var seatIds = await db.SeatResources.AsNoTracking().Where(s => s.BranchId == r.BranchId &&
            (!r.SeatId.HasValue || s.Id == r.SeatId)).Select(s => s.Id).Take(201).ToListAsync(ct);
        if (r.SeatId.HasValue && seatIds.Count == 0) return CalendarWriteOutcome.Missing;
        if (seatIds.Count > 200) return CalendarWriteOutcome.Invalid;
        foreach (var seat in seatIds.Order())
            if (!await BookingAllocation.Lock(db, "SeatResources", seat, ct)) return CalendarWriteOutcome.Missing;
        if (await db.Bookings.AnyAsync(b => b.BranchId == r.BranchId && (!r.SeatId.HasValue || b.SeatResourceId == r.SeatId) &&
            b.StartsUtc < r.EndsUtc && r.StartsUtc < b.BlocksUntilUtc &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed || b.State == BookingState.Arrived), ct) ||
            await db.Set<BranchClosure>().AnyAsync(c => c.BranchId == r.BranchId &&
                (!r.SeatId.HasValue || !c.SeatResourceId.HasValue || c.SeatResourceId == r.SeatId) &&
                c.StartsUtc < r.EndsUtc && r.StartsUtc < c.EndsUtc, ct) ||
            await db.Set<SeatOccupancy>().AnyAsync(c => c.BranchId == r.BranchId &&
                (!r.SeatId.HasValue || c.SeatResourceId == r.SeatId) && c.StartsUtc < r.EndsUtc && r.StartsUtc < c.EndsUtc, ct))
            return CalendarWriteOutcome.Collision;

        if (r.Kind is { } occupancy)
            db.Add(new SeatOccupancy { Id = r.Id, BranchId = r.BranchId, SeatResourceId = r.SeatId!.Value,
                Kind = occupancy, StartsUtc = r.StartsUtc, EndsUtc = r.EndsUtc });
        else
            db.Add(new BranchClosure { Id = r.Id, BranchId = r.BranchId, SeatResourceId = r.SeatId,
                StartsUtc = r.StartsUtc, EndsUtc = r.EndsUtc });
        db.Add(new AuditRecord { Id = Guid.NewGuid(), ActorId = actor, BranchId = r.BranchId, TargetId = r.Id,
            TargetKind = r.Kind is null ? "BranchClosure" : "SeatOccupancy", CorrelationId = r.Id,
            Action = r.Kind is null ? "CapacityClosureRecorded" : "CapacityOccupancyRecorded", RecordedUtc = now });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException e) when (e.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 })
        { return CalendarWriteOutcome.ChangedRequest; }
        await tx.CommitAsync(ct);
        return CalendarWriteOutcome.Recorded;
    }
}
