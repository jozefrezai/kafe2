using System.Data;
using System.Text.Json;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Kafe2.Infrastructure.Persistence;

public enum ExtensionOutcome { Invalid, Missing, Forbidden, WindowClosed, Pending, Replayed, Conflict, Approved, Declined }
public readonly record struct ExtensionResult(ExtensionOutcome Outcome, Guid? RequestId = null);

public sealed record ArrivalExtensionPolicy(VisitDeadlines Deadlines, int MaximumMinutesFromStart = 90);

public sealed class BookingExtensionWriter(KafeDbContext db, TimeProvider clock, ArrivalExtensionPolicy? settings = null)
{
    private readonly ArrivalExtensionPolicy policy = settings ?? new(new());

    public async Task<ExtensionResult> RequestAsync(Guid customerId, Guid bookingId, DateTimeOffset untilUtc,
        CancellationToken ct = default)
    {
        if (customerId == Guid.Empty || bookingId == Guid.Empty || untilUtc.Offset != TimeSpan.Zero)
            return new(ExtensionOutcome.Invalid);
        EnsureFresh();
        var key = await FindAllocation(bookingId, ct);
        if (key is null) return new(ExtensionOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var b = await LockAllocation(key, bookingId, ct);
        if (b is null) return new(ExtensionOutcome.Conflict);
        if (b.CustomerId != customerId) return new(ExtensionOutcome.Forbidden);
        var now = clock.GetUtcNow();
        if (!await CanExtend(b, now, untilUtc, ct)) return new(ExtensionOutcome.WindowClosed);
        var existing = await db.Set<BookingExtension>().Where(e => e.BookingId == bookingId && e.State == ReviewState.Pending)
            .SingleOrDefaultAsync(ct);
        if (existing is not null) return existing.RequestedUntilUtc == untilUtc
            ? new(ExtensionOutcome.Replayed, existing.Id) : new(ExtensionOutcome.Conflict);
        var extension = new BookingExtension { Id = Guid.NewGuid(), BookingId = b.Id, State = ReviewState.Pending,
            RequestedUntilUtc = untilUtc };
        db.Add(extension);
        Event("booking-extension-requested", extension, customerId, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ExtensionOutcome.Pending, extension.Id);
    }

    public async Task<ExtensionResult> DecideAsync(Guid ownerId, Guid bookingId, Guid requestId, bool approve,
        CancellationToken ct = default)
    {
        if (ownerId == Guid.Empty || bookingId == Guid.Empty || requestId == Guid.Empty)
            return new(ExtensionOutcome.Invalid);
        EnsureFresh();
        var key = await FindAllocation(bookingId, ct);
        if (key is null) return new(ExtensionOutcome.Missing);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        var b = await LockAllocation(key, bookingId, ct);
        if (b is null) return new(ExtensionOutcome.Conflict);
        if (!await new BranchAccessReader(db).CanOwnerReadAsync(ownerId, b.BranchId, ct))
            return new(ExtensionOutcome.Forbidden);
        var e = await db.Set<BookingExtension>().SingleOrDefaultAsync(e => e.Id == requestId && e.BookingId == bookingId, ct);
        if (e is null) return new(ExtensionOutcome.Missing);
        if (e.State != ReviewState.Pending) return e.State == (approve ? ReviewState.Accepted : ReviewState.Rejected)
            ? new(ExtensionOutcome.Replayed, e.Id) : new(ExtensionOutcome.Conflict);
        var now = clock.GetUtcNow();
        if (approve)
        {
            if (!await CanExtend(b, now, e.RequestedUntilUtc, ct) ||
                !await db.Set<OutboxEvent>().AnyAsync(x => x.EventKey == $"booking-extension-requested:{e.Id:N}" &&
                    x.PayloadJson == RequestPayload(e, b.CustomerId), ct))
                return new(ExtensionOutcome.WindowClosed);
            var visitEnd = e.RequestedUntilUtc > b.VisitEndsUtc ? e.RequestedUntilUtc : b.VisitEndsUtc;
            var end = visitEnd + (b.BlocksUntilUtc - b.VisitEndsUtc);
            var from = b.StartsUtc > now ? b.StartsUtc : now;
            if (!await BookingAllocation.IsOpen(db, b.BranchId, from, visitEnd, ct) ||
                await BookingAllocation.HasConflict(db, b.BranchId, b.SeatResourceId, b.Id, from, end, ct))
                return new(ExtensionOutcome.Conflict);
            await LateTableReleaseWriter.ReclaimAsync(db, bookingId, now, ct);
            b.VisitEndsUtc = visitEnd;
            b.BlocksUntilUtc = end;
            var snapshot = await db.Set<Purchase>().AsNoTracking().Where(p => p.BookingId == bookingId)
                .Select(p => p.PolicySnapshotJson).SingleOrDefaultAsync(ct);
            if (snapshot is not null)
                await NoShowJobWorker.ShiftAsync(db, bookingId, b.StartsUtc, snapshot, e.RequestedUntilUtc, ct);
            var active = await db.Set<EntryCredential>().Where(code => code.BookingId == bookingId &&
                 code.InvalidatedUtc == null && code.ExpiresUtc > now && code.ExpiresUtc < e.RequestedUntilUtc).ToListAsync(ct);
            foreach (var code in active) code.ExpiresUtc = e.RequestedUntilUtc;
        }
        e.State = approve ? ReviewState.Accepted : ReviewState.Rejected;
        e.DecidedById = ownerId;
        Event(approve ? "booking-extension-approved" : "booking-extension-declined", e, ownerId, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(approve ? ExtensionOutcome.Approved : ExtensionOutcome.Declined, e.Id);
    }

    private async Task<bool> CanExtend(Booking b, DateTimeOffset now, DateTimeOffset until, CancellationToken ct)
    {
        var deadlines = policy.Deadlines;
        if (policy.MaximumMinutesFromStart < deadlines.NoShowMinutes || policy.MaximumMinutesFromStart > 360)
            throw new InvalidOperationException("Invalid extension policy.");
        if (b.State != BookingState.Confirmed || until <= now || until <= b.StartsUtc.AddMinutes(deadlines.ReleaseMinutes) ||
            until > b.StartsUtc.AddMinutes(policy.MaximumMinutesFromStart) ||
            await db.Set<Visit>().AnyAsync(v => v.BookingId == b.Id, ct)) return false;
        var last = await db.Set<BookingExtension>().Where(e => e.BookingId == b.Id && e.State == ReviewState.Accepted)
            .Select(e => (DateTimeOffset?)e.RequestedUntilUtc).MaxAsync(ct);
        return (last is null || last < until) &&
            new VisitAndInvoiceTiming(clock).GetVisitDecision(b.StartsUtc, deadlines, false, last).Stage != VisitStage.NoShow;
    }
    private sealed record Allocation(Guid Branch, Guid Seat);
    private Task<Allocation?> FindAllocation(Guid id, CancellationToken ct) => db.Bookings.AsNoTracking().Where(b => b.Id == id)
        .Select(b => new Allocation(b.BranchId, b.SeatResourceId)).SingleOrDefaultAsync(ct);
    private async Task<Booking?> LockAllocation(Allocation key, Guid id, CancellationToken ct) =>
        await BookingAllocation.Lock(db, "Branches", key.Branch, ct) &&
        await BookingAllocation.Lock(db, "SeatResources", key.Seat, ct) &&
        await BookingAllocation.Lock(db, "Bookings", id, ct)
            ? await db.Bookings.SingleOrDefaultAsync(b => b.Id == id && b.BranchId == key.Branch && b.SeatResourceId == key.Seat, ct)
            : null;
    private static string RequestPayload(BookingExtension e, Guid actor) =>
        JsonSerializer.Serialize(new { e.BookingId, ExtensionId = e.Id, ActorId = actor, e.RequestedUntilUtc });
    private void Event(string kind, BookingExtension e, Guid actor, DateTimeOffset now) => db.Add(new OutboxEvent
    {
        Id = Guid.NewGuid(), EventKey = $"{kind}:{e.Id:N}", ContractName = kind, ContractVersion = 1,
        OccurredUtc = now, PayloadJson = RequestPayload(e, actor)
    });
    private void EnsureFresh()
    {
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh extension context.");
    }
}

internal static class BookingAllocation
{
    internal static async Task<bool> Lock(KafeDbContext db, string relation, Guid id, CancellationToken ct)
    {
        var table = relation switch
        {
            "AspNetUsers" => "dbo.AspNetUsers", "Branches" => "dbo.Branches", "SeatResources" => "dbo.SeatResources",
            "Bookings" => "dbo.Bookings", "BranchOffers" => "dbo.BranchOffers", "Purchases" => "dbo.Purchases", "PurchasePayments" => "dbo.PurchasePayments", "LedgerAccounts" => "dbo.LedgerAccounts", "RescheduleGatewayReceipts" => "dbo.RescheduleGatewayReceipts", "MenuVariants" => "dbo.MenuVariants",
            _ => throw new ArgumentOutOfRangeException(nameof(relation))
        };
        await using var cmd = db.Database.GetDbConnection().CreateCommand();
        cmd.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        cmd.CommandText = $"SELECT Id FROM {table} WITH (UPDLOCK,HOLDLOCK) WHERE Id=@id;";
        var p = cmd.CreateParameter();
        p.ParameterName = "@id"; p.DbType = DbType.Guid; p.Value = id;
        cmd.Parameters.Add(p);
        return await cmd.ExecuteScalarAsync(ct) is Guid;
    }
    internal static async Task<bool> HasConflict(KafeDbContext db, Guid branch, Guid seat, Guid except,
        DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var released = LateTableReleaseWriter.ReleasedSlots(db);
        return await db.Bookings.AnyAsync(b => b.Id != except && b.BranchId == branch && b.SeatResourceId == seat &&
            b.StartsUtc < until && from < b.BlocksUntilUtc &&
            (b.State == BookingState.Held || b.State == BookingState.Confirmed && !released.Contains(b.Id) || b.State == BookingState.Arrived), ct) ||
        await db.Set<BranchClosure>().AnyAsync(b => b.BranchId == branch && (b.SeatResourceId == null || b.SeatResourceId == seat)
            && b.StartsUtc < until && from < b.EndsUtc, ct) ||
        await db.Set<SeatOccupancy>().AnyAsync(b => b.BranchId == branch && b.SeatResourceId == seat &&
            b.StartsUtc < until && from < b.EndsUtc, ct);

    }
    internal static async Task<bool> IsOpen(KafeDbContext db, Guid branch, DateTimeOffset from, DateTimeOffset until, CancellationToken ct)
    {
        var zoneId = await (from b in db.Branches join c in db.Cities on b.CityId equals c.Id
            where b.Id == branch select c.TimeZoneId).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        return LocalHoursCover(await db.Set<OperatingHours>().AsNoTracking().Where(h => h.BranchId == branch).ToListAsync(ct),
            TimeZoneInfo.ConvertTime(from, zone).DateTime, TimeZoneInfo.ConvertTime(until, zone).DateTime);
    }
    private static bool LocalHoursCover(List<OperatingHours> hours, DateTime start, DateTime end)
    {
        var date = DateOnly.FromDateTime(start);
        return hours.Any(h => new[] { date, date.AddDays(-1) }.Any(d => d.DayOfWeek == h.Weekday &&
            d.ToDateTime(h.OpensAt) <= start &&
            (h.ClosesAt <= h.OpensAt ? d.AddDays(1) : d).ToDateTime(h.ClosesAt) >= end));
    }
}
