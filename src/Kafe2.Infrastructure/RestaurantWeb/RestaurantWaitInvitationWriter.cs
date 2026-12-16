using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum WaitInvitationResult { Offered, NoneEligible, Retry, TableUnavailable, NotRestaurant }
public sealed record WaitInvitationOffer(WaitInvitationResult Result, Guid? InvitationId=null, Guid? BookingHoldId=null);

/// <summary>Internal dispatch. A returned invitation holds the same resource that ordinary checkout locks.</summary>
public sealed class RestaurantWaitInvitationWriter(KafeDbContext core, TimeProvider time, int? invitationMinutes = null)
{
    private sealed record Candidate(Guid Id, Guid CustomerId, short PartySize);

    public async Task<WaitInvitationOffer> TryOfferAsync(Guid branchId, Guid seatId, DateTimeOffset appointment,
        CancellationToken ct=default)
    {
        if(invitationMinutes is <1 or >30) throw new InvalidOperationException("Set trusted invitation duration.");
        if(core.Database.CurrentTransaction is not null || core.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Dispatch requires a fresh context.");
        var now=time.GetUtcNow().ToUniversalTime();
        if(branchId==Guid.Empty || seatId==Guid.Empty || appointment.Offset!=TimeSpan.Zero ||
            appointment<=now || appointment>now.AddDays(90)) return new(WaitInvitationResult.TableUnavailable);



        // Optimistically read candidate, then reselect after taking locks in the same order as checkout.
        async Task<Candidate?> FirstEligible() =>
            (await core.Database.SqlQuery<Candidate>($"""
                SELECT TOP(1) e.Id,e.CustomerId,e.PartySize
                FROM v3.RestaurantWaitEntries e
                JOIN dbo.SeatResources r ON r.Id={seatId} AND r.BranchId=e.BranchId
                WHERE e.BranchId={branchId} AND e.State=1 AND e.IsOpen=1
                  AND e.WindowStartUtc<={appointment} AND {appointment}<e.WindowEndUtc
                  AND e.PartySize<=r.OnlineSeats
                  AND NOT EXISTS(SELECT 1 FROM dbo.Bookings b WHERE b.CustomerId=e.CustomerId AND b.State=1)
                ORDER BY e.RegisteredUtc,e.Priority
                """).ToListAsync(ct)).SingleOrDefault();

        var initial=await FirstEligible();
        await using var tx=await core.Database.BeginTransactionAsync(ct);
        if(initial is not null && !await BookingAllocation.Lock(core,"AspNetUsers",initial.CustomerId,ct))
            return new(WaitInvitationResult.Retry);
        if(!await BookingAllocation.Lock(core,"Branches",branchId,ct) ||
            (await new PublicBranchReader(core).FindAsync(branchId,ct)) is not {Kind:VenueType.Restaurant})
            return new(WaitInvitationResult.NotRestaurant);
        var configured=invitationMinutes ?? (await core.Database.SqlQuery<int>($"""
            SELECT TOP(1) InvitationMinutes AS [Value] FROM v3.RestaurantQueuePolicies
            WHERE BranchId={branchId} ORDER BY Revision DESC
            """).ToListAsync(ct)).SingleOrDefault(RestaurantQueuePolicy.Default.InvitationMinutes);
        var expires=now.AddMinutes(configured);
        if(appointment<expires) expires=appointment;
        if(!await BookingAllocation.Lock(core,"SeatResources",seatId,ct))
            return new(WaitInvitationResult.TableUnavailable);
        var seat=await core.SeatResources.AsNoTracking().SingleAsync(s=>s.Id==seatId,ct);
        if(seat.BranchId!=branchId || seat.OnlineSeats<1 ||
            (await core.Database.SqlQuery<int>($"""
                SELECT COUNT(*) AS [Value] FROM v3.RestaurantWaitInvitations WHERE SeatId={seatId} AND IsActive=1
                """).ToListAsync(ct)).Single()!=0)
            return new(WaitInvitationResult.TableUnavailable);
        var candidate=await FirstEligible();
        if(candidate?.Id!=initial?.Id) return new(WaitInvitationResult.Retry);
        if(candidate is null) return new(WaitInvitationResult.NoneEligible);

        var visitEnd=appointment.AddMinutes(seat.DefaultVisitMinutes);
        var cleanupEnd=visitEnd.AddMinutes(seat.CleanupMinutes);
        if(!await BookingAllocation.IsOpen(core,branchId,appointment,visitEnd,ct) ||
            await BookingAllocation.HasConflict(core,branchId,seatId,Guid.Empty,appointment,cleanupEnd,ct))
            return new(WaitInvitationResult.TableUnavailable);
        var hold=new Booking { Id=Guid.NewGuid(),CustomerId=candidate.CustomerId,BranchId=branchId,SeatResourceId=seatId,
            PartySize=candidate.PartySize,StartsUtc=appointment,VisitEndsUtc=visitEnd,BlocksUntilUtc=cleanupEnd,
            HoldExpiresUtc=expires,State=BookingState.Held };
        core.Add(hold);
        await core.SaveChangesAsync(ct);
        var invitation=Guid.NewGuid();
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE v3.RestaurantWaitEntries SET State=2 WHERE Id={candidate.Id} AND BranchId={branchId} AND State=1 AND IsOpen=1;
            INSERT v3.RestaurantWaitInvitations(Id,BranchId,WaitEntryId,SeatId,SourceHoldBookingId,OfferedUtc,ExpiresUtc,State,IsActive)
                VALUES({invitation},{branchId},{candidate.Id},{seatId},{hold.Id},{now},{expires},1,1);
            """,ct);
        core.Add(new ScheduledJob { Id=Guid.NewGuid(), JobKey=$"restaurant-wait-expiry:{invitation:N}",
            Kind=RestaurantWaitInvitationJob.Kind, TargetId=invitation, NextAttemptUtc=expires, State=JobState.Pending });
        await core.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(WaitInvitationResult.Offered,invitation,hold.Id);
    }
}


