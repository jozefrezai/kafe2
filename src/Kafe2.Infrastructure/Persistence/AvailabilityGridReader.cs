using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record AvailableTable(Guid SeatId, string Label, int Seats, long MinimumRial);
public sealed record AvailableReservationSlot(DateTimeOffset StartsUtc, IReadOnlyList<AvailableTable> Tables);
public sealed record PublicReservationDay(DateOnly LocalDate, string TimeZone, IReadOnlyList<AvailableReservationSlot> Slots);

/// <summary>Public preview only. Checkout rechecks prices and claims capacity in its own transaction.</summary>
public sealed class AvailabilityGridReader(KafeDbContext db, TimeProvider clock)
{
    public async Task<PublicReservationDay?> ReadAsync(Guid branchId, Guid offerId, DateOnly localDay, int party,
        CancellationToken ct = default)
    {
        if (branchId == Guid.Empty || offerId == Guid.Empty || party is <1 or >100 ||
            await new PublicBranchReader(db).FindAsync(branchId, ct) is null) return null;
        var zoneId = await (from branch in db.Branches join city in db.Cities on branch.CityId equals city.Id
            where branch.Id == branchId select city.TimeZoneId).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        if (localDay < today || localDay > today.AddDays(90)) return null;
        var minimumFloor = (await new GlobalOfferFloorStore(db, clock).ReadAsync(ct)).MinimumBasisPoints;
        var offer = await db.Set<BranchOffer>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == offerId && o.BranchId == branchId &&
            o.ManagerApproval == ReviewState.Accepted && o.OwnerApproval == ReviewState.Accepted && o.StoppedUtc == null &&
            o.DiscountBasisPoints >= minimumFloor && o.DiscountBasisPoints < 10_000, ct);
        if (offer is null) return null;
        var seats = await db.SeatResources.AsNoTracking().Where(s => s.BranchId == branchId && s.OnlineSeats >= party)
            .OrderBy(s => s.Seats).ThenBy(s => s.Id).Take(201).ToListAsync(ct);
        if (seats.Count > 200) return null;
        var hour = await db.Set<OperatingHours>().AsNoTracking().Where(h => h.BranchId == branchId &&
            (h.Weekday == localDay.DayOfWeek || h.Weekday == localDay.AddDays(-1).DayOfWeek)).ToListAsync(ct);
        var from = Utc(zone, localDay.ToDateTime(TimeOnly.MinValue));
        var end = Utc(zone, localDay.AddDays(1).ToDateTime(TimeOnly.MinValue));
        if (from is null || end is null) return null;
        var latestEnd = end.Value.AddMinutes(seats.Count == 0 ? 0 : seats.Max(s => (long)s.DefaultVisitMinutes + s.CleanupMinutes));
        var released = LateTableReleaseWriter.ReleasedSlots(db);
        var busy = await db.Bookings.AsNoTracking().Where(b => b.BranchId == branchId &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed && !released.Contains(b.Id) || b.State == BookingState.Arrived) &&
            b.StartsUtc < latestEnd && from.Value < b.BlocksUntilUtc)
            .Select(b => new { Seat=b.SeatResourceId, From=b.StartsUtc, To=b.BlocksUntilUtc }).Take(4001).ToListAsync(ct);
        var occupancy = await db.Set<SeatOccupancy>().AsNoTracking().Where(b => b.BranchId == branchId &&
            b.StartsUtc < latestEnd && from.Value < b.EndsUtc).Select(b => new { Seat=b.SeatResourceId, From=b.StartsUtc, To=b.EndsUtc })
            .Take(4001).ToListAsync(ct);
        var closures = await db.Set<BranchClosure>().AsNoTracking().Where(b => b.BranchId == branchId &&
            b.StartsUtc < latestEnd && from.Value < b.EndsUtc).Take(401).ToListAsync(ct);
        if (busy.Count > 4000 || occupancy.Count > 4000 || closures.Count > 400) return null;
        var blocks = busy.Concat(occupancy).ToLookup(x => x.Seat);

        var windows = new List<(DateTimeOffset From, DateTimeOffset To)>();
        foreach (var day in new[] { localDay, localDay.AddDays(-1) })
        {
            if (day < offer.FirstLocalDate || day > offer.LastLocalDate) continue;
            var start = Utc(zone, day.ToDateTime(offer.StartsAtLocal));
            var limit = Utc(zone, (offer.EndsAtLocal <= offer.StartsAtLocal ? day.AddDays(1) : day).ToDateTime(offer.EndsAtLocal));
            if (start is not { } x || limit is not { } y) continue;
            if (await BookingRescheduleWriter.CountOfferAllocations(db, offer.Id, x, y, Guid.Empty, ct) < offer.QuotaPerWindow)
                windows.Add((x, y));
        }
        var result = new List<AvailableReservationSlot>();
        for (var minute = 0; minute < 24 * 60; minute += 15)
        {
            var localStart = localDay.ToDateTime(TimeOnly.MinValue).AddMinutes(minute);
            var utc = Utc(zone, localStart);
            if (utc is not { } start || start <= now || !windows.Any(w => w.From <= start && start < w.To)) continue;
            var possible = new List<AvailableTable>();
            foreach (var seat in seats)
            {
                var visitEnd = start.AddMinutes(seat.DefaultVisitMinutes);
                var blockedUntil = visitEnd.AddMinutes(seat.CleanupMinutes);
                var localEnd = TimeZoneInfo.ConvertTime(visitEnd, zone).DateTime;
                if (!new[] { localDay, localDay.AddDays(-1) }.Any(d => hour.Any(h => h.Weekday == d.DayOfWeek &&
                    d.ToDateTime(h.OpensAt) <= localStart &&
                    localEnd <= (h.ClosesAt <= h.OpensAt ? d.AddDays(1) : d).ToDateTime(h.ClosesAt)))) continue;
                if (blocks[seat.Id].Any(x => x.From < blockedUntil && start < x.To) ||
                    closures.Any(x => (!x.SeatResourceId.HasValue || x.SeatResourceId == seat.Id) &&
                        x.StartsUtc < blockedUntil && start < x.EndsUtc)) continue;
                var minimum = seat.MinimumKind switch
                { MinimumKind.PerGuest => (decimal)seat.MinimumRial * party, MinimumKind.PerTable => seat.MinimumRial, _ => 0 };
                if (minimum <= long.MaxValue) possible.Add(new(seat.Id, seat.Label, seat.OnlineSeats, (long)minimum));
            }
            if (possible.Count > 0) result.Add(new(start, possible));
        }
        return new(localDay, zoneId, result);
    }
    private static DateTimeOffset? Utc(TimeZoneInfo zone, DateTime local) =>
        zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local) ? null : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone));
}
