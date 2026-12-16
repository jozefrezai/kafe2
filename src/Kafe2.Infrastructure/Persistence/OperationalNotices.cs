using System.Data;
using System.Text.Json;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum OperationalNoticeOutcome { Missing, Unsupported, Recorded, Replayed }
public sealed record OwnOperationalNotice(Guid Id, string Template, DateTimeOffset DueUtc, NotificationState State);
public sealed record BranchDailyOperations(int Bookings, int Arrivals, int Cancelled, int NoShows, int OpenDisputes, long PaidSettlementRial);

public sealed class OperationalNotices(KafeDbContext db, TimeProvider clock)
{
    public async Task<OperationalNoticeOutcome> MaterializeAsync(Guid outboxId, CancellationToken ct = default)
    {
        if (outboxId == Guid.Empty) return OperationalNoticeOutcome.Missing;
        var evt = await db.Set<OutboxEvent>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == outboxId, ct);
        if (evt is null) return OperationalNoticeOutcome.Missing;
        var owner = evt.ContractName == "onsite-increase-funded";
        var isReservation = evt.ContractName is "booking-funded" or "reservation-terminal";
        if (!owner && !isReservation && evt.ContractName is not ("invoice-issued" or "invoice-reminder" or "invoice-accepted"))
            return OperationalNoticeOutcome.Unsupported;
        using var payload = JsonDocument.Parse(evt.PayloadJson);
        var p = payload.RootElement;
        Guid? id = p.TryGetProperty("PurchaseId", out var purchase) && purchase.ValueKind == JsonValueKind.String &&
            purchase.TryGetGuid(out var found) ? found : null;
        if (id is null && isReservation && p.TryGetProperty("BookingId", out var booking) &&
            booking.ValueKind == JsonValueKind.String && booking.TryGetGuid(out var bookingId))
            id = await db.Set<Purchase>().AsNoTracking().Where(x => x.BookingId == bookingId).Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
        if (id is null) return OperationalNoticeOutcome.Unsupported;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "Purchases", id.Value, ct)) return OperationalNoticeOutcome.Missing;
        var recipient = await (from o in db.Set<Purchase>()
            join b in db.Bookings on o.BookingId equals b.Id
            join branch in db.Branches on o.BranchId equals branch.Id
            join business in db.Businesses on branch.BusinessId equals business.Id
            where o.Id == id && b.BranchId == branch.Id select owner ? (Guid?)business.OwnerId : b.CustomerId).SingleOrDefaultAsync(ct);
        if (recipient is null) return OperationalNoticeOutcome.Missing;
        var template = evt.ContractName;
        if (await db.Set<UserNotification>().AnyAsync(n => n.RecipientId == recipient && n.EventKey == evt.EventKey &&
            n.TemplateKey == template, ct)) return OperationalNoticeOutcome.Replayed;
        db.Add(new UserNotification { Id = Guid.NewGuid(), RecipientId = recipient.Value, EventKey = evt.EventKey,
            TemplateKey = template, DueUtc = clock.GetUtcNow(), State = NotificationState.Pending });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return OperationalNoticeOutcome.Recorded;
    }

    public Task<List<OwnOperationalNotice>> ReadOwnAsync(Guid user, CancellationToken ct = default) =>
        db.Set<UserNotification>().AsNoTracking().Where(n => n.RecipientId == user)
            .OrderByDescending(n => n.DueUtc).ThenBy(n => n.Id)
            .Select(n => new OwnOperationalNotice(n.Id, n.TemplateKey, n.DueUtc, n.State)).Take(100).ToListAsync(ct);
}

public sealed class BranchOperationsReader(KafeDbContext db)
{
    public async Task<BranchDailyOperations?> ReadAsync(Guid actor, Guid branch, DateTimeOffset fromUtc, DateTimeOffset until,
        CancellationToken ct = default)
    {
        if (actor == Guid.Empty || branch == Guid.Empty || fromUtc.Offset != TimeSpan.Zero || until.Offset != TimeSpan.Zero ||
            until <= fromUtc || until - fromUtc > TimeSpan.FromDays(31)) return null;
        var scope = new BranchAccessReader(db);
        if (!await scope.CanOwnerReadAsync(actor, branch, ct) && !await scope.HasScopedPermissionAsync(actor, branch, "Reports.Branch", ct))
            return null;
        var states = await db.Bookings.AsNoTracking().Where(b => b.BranchId == branch && b.StartsUtc >= fromUtc && b.StartsUtc < until)
            .GroupBy(b => b.State).Select(g => new { State = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.State, x => x.Count, ct);
        var disputes = await (from c in db.Set<PurchaseCase>().AsNoTracking()
            join p in db.Set<Purchase>().AsNoTracking() on c.PurchaseId equals p.Id
            where p.BranchId == branch && c.OpenedUtc >= fromUtc && c.OpenedUtc < until &&
                c.Kind == CaseKind.Dispute && c.State == ReviewState.Pending select c.Id).CountAsync(ct);
        var paid = await (from s in db.Set<SettlementRequest>().AsNoTracking()
            join p in db.Set<Purchase>().AsNoTracking() on s.PurchaseId equals p.Id
            where p.BranchId == branch && s.State == SettlementState.Paid && s.ConfirmedUtc >= fromUtc && s.ConfirmedUtc < until
            select (decimal)s.AmountRial).SumAsync(ct);
        return new(states.Values.Sum(), states.GetValueOrDefault(BookingState.Arrived), states.GetValueOrDefault(BookingState.Cancelled),
            states.GetValueOrDefault(BookingState.NoShow), disputes, checked((long)paid));
    }
}
