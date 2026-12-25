using System.Data;
using System.Text.Json;
using Kafe2.Application.Finance;
using Kafe2.Application.Fulfillment;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum RescheduleOutcome { Invalid, Missing, Forbidden, StateChanged, OfferUnavailable, CapacityUnavailable,
    PaymentUnconfirmed, RequiresRepricing, Moved, Replayed, DestinationHeld, DestinationExpired }
public readonly record struct RescheduleResult(RescheduleOutcome Outcome, long? DifferenceRial = null, Guid? DestinationHoldId = null, DateTimeOffset? ExpiresUtc = null);
public sealed record RescheduleRequest(Guid RequestId, Guid BookingId, DateTimeOffset ExpectedStartUtc,
    DateTimeOffset NewStartUtc, Guid DestinationSeatId, Guid? DestinationOfferId = null);

/// <summary>Applies equal-price moves within the original prepaid offer. Other quotes cannot release the old allocation.</summary>
public sealed class BookingRescheduleWriter(KafeDbContext db, TimeProvider clock, CheckoutPolicy? settings = null,
    VisitDeadlines? deadlines = null)
{
    public Task<RescheduleResult> MoveAsync(Guid customer, RescheduleRequest r, CancellationToken ct = default) =>
        EvaluateAsync(customer, r, false, ct);

    // Stage never changes the original booking or any balance.
    public Task<RescheduleResult> StageAsync(Guid customer, RescheduleRequest r, CancellationToken ct = default) =>
        EvaluateAsync(customer, r, true, ct);

    private async Task<RescheduleResult> EvaluateAsync(Guid customer, RescheduleRequest r, bool stage, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(r);
        var policy = settings ?? new();
        var visitPolicy = deadlines ?? new();
        if (policy.HoldMinutes is < 1 or > 120 || policy.AdvanceBookingDays is < 1 or > 365 || policy.MinimumDiscountBasisPoints is < 1 or >= 10_000 ||
            visitPolicy.ReservedMinutes < 0 || visitPolicy.ReleaseMinutes <= visitPolicy.ReservedMinutes ||
            visitPolicy.NoShowMinutes <= visitPolicy.ReleaseMinutes || visitPolicy.NoShowMinutes > 360)
            throw new InvalidOperationException("Invalid reschedule policy.");
        if (customer == Guid.Empty || r.BookingId == Guid.Empty || r.RequestId == Guid.Empty ||
            r.DestinationSeatId == Guid.Empty || r.DestinationOfferId == Guid.Empty ||
            r.NewStartUtc.Offset != TimeSpan.Zero || r.ExpectedStartUtc.Offset != TimeSpan.Zero)
            return new(RescheduleOutcome.Invalid);
        if (db.Database.CurrentTransaction is not null || db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh reschedule context.");

        var initial = await (from b in db.Bookings.AsNoTracking() join p in db.Set<Purchase>().AsNoTracking()
            on b.Id equals p.BookingId where b.Id == r.BookingId
            select new { b.BranchId, b.SeatResourceId, p.OfferId, PurchaseId = p.Id }).SingleOrDefaultAsync(ct);
        if (initial is null) return new(RescheduleOutcome.Missing);
        var targetOffer = r.DestinationOfferId ?? initial.OfferId;
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (!await BookingAllocation.Lock(db, "AspNetUsers", customer, ct)) return new(RescheduleOutcome.Forbidden);
        if (!await BookingAllocation.Lock(db, "Branches", initial.BranchId, ct))
            return new(RescheduleOutcome.Missing);
        if (!await BookingAllocation.Lock(db, "BranchOffers", targetOffer, ct))
            return new(RescheduleOutcome.OfferUnavailable);
        foreach (var seatId in new[] { initial.SeatResourceId, r.DestinationSeatId }.Distinct().Order())
            if (!await BookingAllocation.Lock(db, "SeatResources", seatId, ct))
                return new(RescheduleOutcome.CapacityUnavailable);
        if (!await BookingAllocation.Lock(db, "Bookings", r.BookingId, ct) ||
            !await BookingAllocation.Lock(db, "Purchases", initial.PurchaseId, ct))
            return new(RescheduleOutcome.Missing);
        var booking = await db.Bookings.SingleAsync(b => b.Id == r.BookingId, ct);
        if (booking.CustomerId != customer) return new(RescheduleOutcome.Forbidden);
        var payload = JsonSerializer.Serialize(new { BookingId = booking.Id, CustomerId = customer, r.ExpectedStartUtc,
            r.NewStartUtc, r.DestinationSeatId, OfferId = targetOffer });
        var eventKey = $"booking-rescheduled:{booking.Id:N}:{r.RequestId:N}";
        var earlier = await db.Set<OutboxEvent>().AsNoTracking().Where(e => e.EventKey == eventKey)
            .Select(e => e.PayloadJson).SingleOrDefaultAsync(ct);
        if (earlier is not null) return new(earlier == payload ? RescheduleOutcome.Replayed : RescheduleOutcome.StateChanged);
        var now = clock.GetUtcNow();
        var staged = await db.Database.SqlQuery<StoredRescheduleHold>($"""
            SELECT h.TargetBookingId, h.QuoteJson, h.DifferenceRial, b.HoldExpiresUtc, b.State
            FROM dbo.RescheduleHolds h JOIN dbo.Bookings b ON b.Id=h.TargetBookingId
            WHERE h.OriginalBookingId={booking.Id} AND h.RequestId={r.RequestId}
            """).SingleOrDefaultAsync(ct);
        if (staged is not null) return staged.QuoteJson != payload ? new(RescheduleOutcome.StateChanged)
            : staged.State == (int)BookingState.Held && staged.HoldExpiresUtc > now
                ? new(RescheduleOutcome.DestinationHeld, staged.DifferenceRial, staged.TargetBookingId, staged.HoldExpiresUtc)
                : new(RescheduleOutcome.DestinationExpired, staged.DifferenceRial, staged.TargetBookingId, staged.HoldExpiresUtc);
        if (await db.Bookings.AnyAsync(b => b.CustomerId == customer && b.State == BookingState.Held, ct))
            return new(RescheduleOutcome.CapacityUnavailable);
        if (booking.BranchId != initial.BranchId || booking.SeatResourceId != initial.SeatResourceId ||
            booking.StartsUtc != r.ExpectedStartUtc || booking.State != BookingState.Confirmed || now >= booking.StartsUtc ||
            await db.Set<BookingExtension>().AnyAsync(e => e.BookingId == booking.Id && (e.State == ReviewState.Accepted || e.State == ReviewState.Pending), ct) ||
            await db.Set<BookingTransfer>().AnyAsync(e => e.BookingId == booking.Id && e.State == ReviewState.Pending, ct))
            return new(RescheduleOutcome.StateChanged);
        if (r.NewStartUtc <= now || r.NewStartUtc > now.AddDays(policy.AdvanceBookingDays) ||
            (r.NewStartUtc == booking.StartsUtc && r.DestinationSeatId == booking.SeatResourceId))
            return new(RescheduleOutcome.Invalid);
        var purchase = await db.Set<Purchase>().AsNoTracking().SingleAsync(p => p.Id == initial.PurchaseId, ct);
        if (await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.RescheduleApplied WHERE PurchaseId={purchase.Id}").SingleAsync(ct) != 0 ||
            purchase.Kind is not (PurchaseKind.PrepaidCredit or PurchaseKind.Preorder) || purchase.OfferId != initial.OfferId ||
            purchase.BranchId != booking.BranchId || await db.Set<PurchaseInvoice>().AnyAsync(i => i.PurchaseId == purchase.Id, ct) ||
            await db.Set<PurchaseCase>().AnyAsync(i => i.PurchaseId == purchase.Id && i.State == ReviewState.Pending, ct))
            return new(RescheduleOutcome.StateChanged);
        var payments = await db.Set<PurchasePayment>().AsNoTracking().Where(p => p.PurchaseId == purchase.Id).Take(2).ToListAsync(ct);
        if (payments.Count != 1 || payments[0].IsOnsiteIncrease || payments[0].State != PaymentState.Received ||
            payments[0].RequestedById != purchase.PayerId || payments[0].TotalRial != purchase.PayableRial)
            return new(RescheduleOutcome.PaymentUnconfirmed);
        var zeroDue=purchase.PayableRial==0;
        // Preserve the established positive-payment proof contract; only the
        // new genuinely zero-value path consumes the non-financial proof.
        if(zeroDue
            ?!await InitialCheckoutEvidence.IsConfirmedAsync(db,purchase,payments[0],ct)
            :!await db.Set<LedgerDocument>().AnyAsync(d=>d.PurchaseId==purchase.Id&&d.EventKey==$"checkout:initial:{payments[0].Id:N}",ct))
            return new(RescheduleOutcome.PaymentUnconfirmed);
        // A no-money proof permits only an equivalent move on the original
        // full-discount offer. Paid<->free or other offer changes require a
        // separately designed, verified transition; never invent a journal.
        if(zeroDue&&(!InitialCheckoutEvidence.IsExactZeroDue(purchase,payments[0])||targetOffer!=initial.OfferId))
            return new(RescheduleOutcome.OfferUnavailable);

        if (await new PublicBranchReader(db).FindAsync(booking.BranchId, ct) is null)
            return new(RescheduleOutcome.OfferUnavailable);
        var offer = await db.Set<BranchOffer>().AsNoTracking().SingleOrDefaultAsync(o => o.Id == targetOffer &&
            o.BranchId == booking.BranchId && o.OwnerApproval == ReviewState.Accepted &&
            o.ManagerApproval == ReviewState.Accepted && o.StoppedUtc == null, ct);
        if (offer is null || offer.DiscountBasisPoints < 1 ||
            (zeroDue ? offer.DiscountBasisPoints != 10_000 : offer.DiscountBasisPoints >= 10_000))
            return new(RescheduleOutcome.OfferUnavailable);
        // Keep the already-paid offer's agreed terms; a different offer or changed terms use today's floor.
        if (targetOffer != initial.OfferId || offer.DiscountBasisPoints != purchase.DiscountBasisPoints)
        {
            var globalFloor = (await new GlobalOfferFloorStore(db, clock).ReadForMutationAsync(ct)).MinimumBasisPoints;
            var effectiveFloor = settings is null ? globalFloor : Math.Max(policy.MinimumDiscountBasisPoints, globalFloor);
            if (offer.DiscountBasisPoints < effectiveFloor) return new(RescheduleOutcome.OfferUnavailable);
        }

        var zoneId = await (from b in db.Branches join c in db.Cities on b.CityId equals c.Id
            where b.Id == booking.BranchId select c.TimeZoneId).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var window = OfferWindow(zone, r.NewStartUtc, offer);
        if (window is not { } slot) return new(RescheduleOutcome.OfferUnavailable);
        var taken = await CountOfferAllocations(db, offer.Id, slot.Start, slot.End, booking.Id, ct);
        if (taken >= offer.QuotaPerWindow) return new(RescheduleOutcome.CapacityUnavailable);

        var seat = await db.SeatResources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == r.DestinationSeatId &&
            s.BranchId == booking.BranchId && s.OnlineSeats >= booking.PartySize, ct);
        if (seat is null || seat.DefaultVisitMinutes <= 0 || seat.CleanupMinutes < 0) return new(RescheduleOutcome.CapacityUnavailable);
        var minimum = seat.MinimumKind switch
        {
            MinimumKind.None => 0m, MinimumKind.PerTable => seat.MinimumRial,
            MinimumKind.PerGuest => (decimal)seat.MinimumRial * booking.PartySize, _ => decimal.MaxValue
        };
        var end = r.NewStartUtc.AddMinutes(seat.DefaultVisitMinutes);
        var blocks = end.AddMinutes(seat.CleanupMinutes);
        if (purchase.NominalRial < minimum ||
            !await BookingAllocation.IsOpen(db, booking.BranchId, r.NewStartUtc, end, ct) ||
            await BookingAllocation.HasConflict(db, booking.BranchId, seat.Id, booking.Id, r.NewStartUtc, blocks, ct))
            return new(RescheduleOutcome.CapacityUnavailable);

        if (!await PreorderRescheduleCheck.IsAvailableAsync(db, purchase, r.NewStartUtc, now, ct))
            return new(RescheduleOutcome.OfferUnavailable);
        var quotedPayable = PriceAndRefundPolicy.ApplyDiscount(purchase.NominalRial, offer.DiscountBasisPoints);
        if (zeroDue ? quotedPayable != 0 : quotedPayable == 0) return new(RescheduleOutcome.Invalid);
        var delta = quotedPayable - purchase.PayableRial;
        // A quote is not a hold, settlement, or permission to release. Snapshot and old allocation stay intact.
        if (delta != 0 || offer.Id != purchase.OfferId || offer.DiscountBasisPoints != purchase.DiscountBasisPoints)
        {
            if (!stage) return new(RescheduleOutcome.RequiresRepricing, delta);
            if (purchase.PayerId != customer) return new(RescheduleOutcome.Forbidden);
            var expires = new[] { now.AddMinutes(policy.HoldMinutes), booking.StartsUtc, r.NewStartUtc }.Min();
            var shadow = new Booking { Id = Guid.NewGuid(), BranchId = booking.BranchId,
                SeatResourceId = seat.Id, CustomerId = customer, PartySize = booking.PartySize, State = BookingState.Held,
                StartsUtc = r.NewStartUtc, VisitEndsUtc = end, BlocksUntilUtc = blocks, HoldExpiresUtc = expires };
            db.AddRange(shadow, new ScheduledJob { Id = Guid.NewGuid(), JobKey = $"reschedule-hold-expiry:{shadow.Id:N}",
                Kind = "reschedule-hold-expiry", TargetId = shadow.Id, NextAttemptUtc = expires, State = JobState.Pending });
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.RescheduleHolds (OriginalBookingId, RequestId, TargetBookingId, TargetOfferId, DifferenceRial, QuoteJson)
                VALUES ({booking.Id}, {r.RequestId}, {shadow.Id}, {offer.Id}, {delta}, {payload})
                """, ct);
            var newPayable = checked(purchase.PayableRial + delta);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.RescheduleFinancialQuotes (OriginalBookingId,RequestId,PurchaseId,SourcePaymentId,
                  SourceVersion,TargetVersion,OfferVersion,NominalRial,OldPayableRial,NewPayableRial,NewDiscountBasisPoints)
                VALUES ({booking.Id},{r.RequestId},{purchase.Id},{payments[0].Id},{booking.Version},{shadow.Version},
                  {offer.Version},{purchase.NominalRial},{purchase.PayableRial},{newPayable},{offer.DiscountBasisPoints})
                """, ct);
            await tx.CommitAsync(ct);
            return new(RescheduleOutcome.DestinationHeld, delta, shadow.Id, expires);
        }
        if (stage) return new(RescheduleOutcome.Invalid); // No financial transition is needed for an equivalent move.

        booking.SeatResourceId = seat.Id;
        booking.StartsUtc = r.NewStartUtc;
        booking.VisitEndsUtc = end;
        booking.BlocksUntilUtc = blocks;
        await LateTableReleaseWriter.ReclaimAsync(db, booking.Id, now, ct);
        await NoShowJobWorker.ShiftAsync(db, booking.Id, booking.StartsUtc, purchase.PolicySnapshotJson, null, ct);
        var activeCodes = await db.Set<EntryCredential>().Where(code => code.BookingId == booking.Id && code.InvalidatedUtc == null &&
            code.ExpiresUtc > now).ToListAsync(ct);
        foreach (var code in activeCodes) code.ExpiresUtc = r.NewStartUtc.AddMinutes(visitPolicy.NoShowMinutes);
        db.Add(new OutboxEvent { Id = Guid.NewGuid(), EventKey = eventKey, ContractName = "booking-rescheduled",
            ContractVersion = 1, OccurredUtc = now, PayloadJson = payload });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(RescheduleOutcome.Moved, 0);
    }

    private sealed class StoredRescheduleHold
    {
        public Guid TargetBookingId { get; set; }
        public string QuoteJson { get; set; } = "";
        public long DifferenceRial { get; set; }
        public DateTimeOffset? HoldExpiresUtc { get; set; }
        public int State { get; set; }
    }

    // The branch offer lock must be held by the caller so checkout and a move cannot spend the same quota.
    internal static Task<int> CountOfferAllocations(KafeDbContext db, Guid offer, DateTimeOffset from,
        DateTimeOffset until, Guid excludeOriginal, CancellationToken ct) => db.Database.SqlQuery<int>($"""
        SELECT (
          SELECT COUNT(*) FROM dbo.Purchases p JOIN dbo.Bookings b ON b.Id=p.BookingId
          LEFT JOIN dbo.RescheduleApplied a ON a.PurchaseId=p.Id
          WHERE COALESCE(a.TargetOfferId,p.OfferId)={offer} AND b.Id<>{excludeOriginal}
            AND b.State IN (1,2,3) AND b.StartsUtc>={from} AND b.StartsUtc<{until}
        ) + (
          SELECT COUNT(*) FROM dbo.RescheduleHolds h JOIN dbo.Bookings b ON b.Id=h.TargetBookingId
          WHERE h.TargetOfferId={offer} AND b.State={(int)BookingState.Held} AND b.StartsUtc>={from} AND b.StartsUtc<{until}
        ) AS [Value]
        """).SingleAsync(ct);

    private static (DateTimeOffset Start, DateTimeOffset End)? OfferWindow(TimeZoneInfo zone, DateTimeOffset arrival, BranchOffer offer)
    {
        var local = TimeZoneInfo.ConvertTime(arrival, zone).DateTime;
        var date = DateOnly.FromDateTime(local);
        foreach (var day in new[] { date, date.AddDays(-1) })
        {
            if (day < offer.FirstLocalDate || day > offer.LastLocalDate) continue;
            var from = day.ToDateTime(offer.StartsAtLocal);
            var until = (offer.EndsAtLocal <= offer.StartsAtLocal ? day.AddDays(1) : day).ToDateTime(offer.EndsAtLocal);
            if (local >= from && local < until && !zone.IsAmbiguousTime(from) && !zone.IsAmbiguousTime(until) &&
                !zone.IsInvalidTime(from) && !zone.IsInvalidTime(until))
                return (new(TimeZoneInfo.ConvertTimeToUtc(from, zone)), new(TimeZoneInfo.ConvertTimeToUtc(until, zone)));
        }
        return null;
    }
}
