using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum DirectHoldStatus { Held, Replayed, Conflict, Unavailable, Invalid }
public sealed record DirectHoldResult(DirectHoldStatus Status,Guid? Id=null);
public sealed record DirectHoldSelection(Guid Id,Guid BranchId,Guid OfferId,Guid SeatId,DateTimeOffset StartsUtc,int Party);

/// <summary>Claims a physical resource without creating an order or debiting any funds.</summary>
public sealed class CentralDirectHold(KafeDbContext db,TimeProvider time)
{
    public async Task<DirectHoldResult> HoldAsync(Guid customer,Guid key,Guid branch,Guid offer,
        DateTimeOffset appointment,int party,CancellationToken ct)
    {
        var now=time.GetUtcNow().ToUniversalTime();
        if(customer==Guid.Empty||key==Guid.Empty||branch==Guid.Empty||offer==Guid.Empty||party is <1 or >12||
            appointment.Offset!=TimeSpan.Zero||appointment<=DateTimeOffset.UnixEpoch)
            return new(DirectHoldStatus.Invalid);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(db,"AspNetUsers",customer,ct)) return new(DirectHoldStatus.Unavailable);

        var prior=(await db.Database.SqlQuery<DirectHoldSelection>($"""
            SELECT b.Id,b.BranchId,h.OfferId,b.SeatResourceId AS SeatId,b.StartsUtc,b.PartySize AS Party
            FROM v3.CentralDirectReservationHolds h JOIN dbo.Bookings b ON b.Id=h.BookingId
            WHERE h.CustomerId={customer} AND b.CustomerId={customer} AND h.RequestId={key}
            """).ToListAsync(ct)).SingleOrDefault();
        if(prior is not null)
            return prior.BranchId==branch && prior.OfferId==offer && prior.StartsUtc==appointment && prior.Party==party
                ?new(DirectHoldStatus.Replayed,prior.Id):new(DirectHoldStatus.Conflict);
        if(appointment<=now||appointment>now.AddDays(90))return new(DirectHoldStatus.Invalid);
        if(await db.Bookings.AnyAsync(x=>x.CustomerId==customer&&x.State==BookingState.Held,ct) ||
            !await BookingAllocation.Lock(db,"Branches",branch,ct) ||
            !await BookingAllocation.Lock(db,"BranchOffers",offer,ct))
            return new(DirectHoldStatus.Unavailable);
        var zoneId=await (from b in db.Branches join c in db.Cities on b.CityId equals c.Id
            where b.Id==branch select c.TimeZoneId).SingleOrDefaultAsync(ct);
        if(zoneId is null)return new(DirectHoldStatus.Unavailable);
        var local=DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(appointment,TimeZoneInfo.FindSystemTimeZoneById(zoneId)).DateTime);
        var candidates=(await new AvailabilityGridReader(db,time).ReadAsync(branch,offer,local,party,ct))
            ?.Slots.SingleOrDefault(x=>x.StartsUtc==appointment);
        if(candidates is null)return new(DirectHoldStatus.Unavailable);
        foreach(var choice in candidates.Tables)
        {
            if(!await BookingAllocation.Lock(db,"SeatResources",choice.SeatId,ct))continue;
            var seat=await db.SeatResources.AsNoTracking().SingleAsync(s=>s.Id==choice.SeatId,ct);
            if(seat.BranchId!=branch||seat.OnlineSeats<party)continue;
            var end=appointment.AddMinutes(seat.DefaultVisitMinutes);
            var blocked=end.AddMinutes(seat.CleanupMinutes);
            if(!await BookingAllocation.IsOpen(db,branch,appointment,end,ct) ||
                await BookingAllocation.HasConflict(db,branch,seat.Id,Guid.Empty,appointment,blocked,ct))continue;
            var expires=now.AddMinutes(10)<appointment?now.AddMinutes(10):appointment;
            if(expires<=time.GetUtcNow())return new(DirectHoldStatus.Unavailable);
            var id=Guid.NewGuid();
            db.Add(new Booking {Id=id,BranchId=branch,SeatResourceId=seat.Id,CustomerId=customer,PartySize=party,StartsUtc=appointment,
                VisitEndsUtc=end,BlocksUntilUtc=blocked,HoldExpiresUtc=expires,State=BookingState.Held});
            db.Add(new ScheduledJob {Id=Guid.NewGuid(), JobKey=$"checkout-hold-expiry:{id:N}",Kind="checkout-hold-expiry",
                TargetId=id,NextAttemptUtc=expires,State=JobState.Pending});
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT v3.CentralDirectReservationHolds(BookingId,CustomerId,OfferId,RequestId) VALUES({id},{customer},{offer},{key});
                """,ct);
            await tx.CommitAsync(ct);
            return new(DirectHoldStatus.Held,id);
        }
        return new(DirectHoldStatus.Unavailable);
    }

    public async Task<DirectHoldStatus> CancelAsync(Guid customer,Guid id,CancellationToken ct)
    {
        var scope=await FindAsync(customer,id,ct);
        if(scope is null)return DirectHoldStatus.Unavailable;
        var hasPayment=await db.Set<Purchase>().AnyAsync(p=>p.BookingId==id,ct);
        if(hasPayment)
        {
            // Sponsored orders keep the pre-existing coupon/refund workflow; never use the plain refund policy for them.
            var sponsored=(await db.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v2.SponsoredCheckoutSnapshots s JOIN dbo.Purchases p ON p.Id=s.PurchaseId
                WHERE p.BookingId={id}
                """).ToListAsync(ct)).Single();
            if(sponsored!=0)return DirectHoldStatus.Conflict;
            var result=await new ReservationTerminalWriter(db,time,ReservationTerminalPolicy.Default).CancelByCustomerAsync(customer,id,ct);
            return result.Outcome switch {
                ReservationTerminalOutcome.Recorded=>DirectHoldStatus.Held,
                ReservationTerminalOutcome.Replayed=>DirectHoldStatus.Replayed,
                ReservationTerminalOutcome.Forbidden or ReservationTerminalOutcome.Missing=>DirectHoldStatus.Unavailable,
                _=>DirectHoldStatus.Conflict
            };
        }
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(!await BookingAllocation.Lock(db,"AspNetUsers",customer,ct) ||
            !await BookingAllocation.Lock(db,"SeatResources",scope.SeatId,ct) ||
            !await BookingAllocation.Lock(db,"Bookings",id,ct))return DirectHoldStatus.Unavailable;
        var booking=await db.Bookings.SingleOrDefaultAsync(b=>b.Id==id&&b.CustomerId==customer&&b.SeatResourceId==scope.SeatId,ct);
        if(booking is null)return DirectHoldStatus.Unavailable;
        if(booking.State==BookingState.Cancelled)return DirectHoldStatus.Replayed;
        if(booking.State!=BookingState.Held || await db.Set<Purchase>().AnyAsync(p=>p.BookingId==id,ct))
            return DirectHoldStatus.Conflict;
        booking.State=BookingState.Cancelled;
        db.Add(new AuditRecord {Id=Guid.NewGuid(),ActorId=customer,BranchId=booking.BranchId,CorrelationId=id,
            TargetId=id,TargetKind="Booking",Action="CentralDirectHoldCancelled",RecordedUtc=time.GetUtcNow()});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return DirectHoldStatus.Held;
    }

    public async Task<DirectHoldSelection?> FindAsync(Guid customer,Guid id,CancellationToken ct) =>
        (await db.Database.SqlQuery<DirectHoldSelection>($"""
            SELECT b.Id,b.BranchId,h.OfferId,b.SeatResourceId AS SeatId,b.StartsUtc,b.PartySize AS Party
            FROM v3.CentralDirectReservationHolds h JOIN dbo.Bookings b ON b.Id=h.BookingId
            WHERE h.BookingId={id} AND h.CustomerId={customer} AND b.CustomerId={customer}
            """).ToListAsync(ct)).SingleOrDefault();
}