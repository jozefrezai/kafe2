using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum WaitInvitationJobResult { NoDueJob, Completed, Retrying, NeedsReview, LeaseLost }

/// <summary>Processes at most one due invitation. Leases and idempotent downstream state make interruptions safe.</summary>
public sealed class RestaurantWaitInvitationJob(IDbContextFactory<KafeDbContext> factory, TimeProvider time, int? invitationMinutes = null)
{
    internal const string Kind = "restaurant-wait-expiry";
    private const int Limit=12;

    public async Task<WaitInvitationJobResult> RunOneAsync(CancellationToken ct=default)
    {
        if(invitationMinutes is <1 or >30) throw new InvalidOperationException("Set trusted invitation duration.");
        await using var core=await factory.CreateDbContextAsync(ct);
        var now=time.GetUtcNow().ToUniversalTime();
        var due=core.Set<ScheduledJob>().Where(j=>j.Kind==Kind && j.NextAttemptUtc<=now &&
            (j.State==JobState.Pending || j.State==JobState.Leased && j.LeaseExpiresUtc<=now));
        var target=await due.AsNoTracking().OrderBy(j=>j.NextAttemptUtc).ThenBy(j=>j.Id).FirstOrDefaultAsync(ct);
        if(target is null) return WaitInvitationJobResult.NoDueJob;
        var selected=due.Where(j=>j.Id==target.Id && j.Attempts==target.Attempts);
        if(target.Attempts>=Limit)
            return await selected.ExecuteUpdateAsync(b=>b.SetProperty(j=>j.State,JobState.AttentionRequired)
                .SetProperty(j=>j.LeaseToken,(Guid?)null).SetProperty(j=>j.LeaseExpiresUtc,(DateTimeOffset?)null),ct)==1
                ? WaitInvitationJobResult.NeedsReview : WaitInvitationJobResult.LeaseLost;
        var token=Guid.NewGuid();
        if(await selected.ExecuteUpdateAsync(b=>b.SetProperty(j=>j.State,JobState.Leased)
            .SetProperty(j=>j.LeaseToken,(Guid?)token).SetProperty(j=>j.LeaseExpiresUtc,(DateTimeOffset?)now.AddMinutes(2))
            .SetProperty(j=>j.Attempts,j=>j.Attempts+1),ct)!=1) return WaitInvitationJobResult.LeaseLost;

        var outcome=await CloseAndOfferAsync(target.TargetId,ct);
        var next=outcome==JobState.Pending ? time.GetUtcNow().AddMinutes(1) : target.NextAttemptUtc;
        if(await core.Set<ScheduledJob>().Where(j=>j.Id==target.Id && j.State==JobState.Leased && j.LeaseToken==token)
            .ExecuteUpdateAsync(b=>b.SetProperty(j=>j.State,outcome).SetProperty(j=>j.NextAttemptUtc,next)
                .SetProperty(j=>j.LeaseToken,(Guid?)null).SetProperty(j=>j.LeaseExpiresUtc,(DateTimeOffset?)null),ct)!=1)
            return WaitInvitationJobResult.LeaseLost;
        return outcome switch { JobState.Completed=>WaitInvitationJobResult.Completed, JobState.Pending=>WaitInvitationJobResult.Retrying,
            _=>WaitInvitationJobResult.NeedsReview };
    }

    private sealed record Scope(Guid BranchId,Guid SeatId,DateTimeOffset StartsUtc,byte State);

    private async Task<JobState> CloseAndOfferAsync(Guid invite, CancellationToken ct)
    {
        await using var confirmed=await factory.CreateDbContextAsync(ct);
        var confirmation=await new RestaurantWaitInvitationConfirmationWriter(confirmed).ConfirmPaidAsync(invite,ct);
        if(confirmation is WaitInvitationConfirmation.Confirmed or WaitInvitationConfirmation.Replayed) return JobState.Completed;
        if(confirmation is WaitInvitationConfirmation.Missing) return JobState.AttentionRequired;
        await using var expiry=await factory.CreateDbContextAsync(ct);
        var closed=await new RestaurantWaitInvitationExpiryWriter(expiry,time).TryExpireAsync(invite,ct);
        if(closed is WaitInvitationExpiry.NotDue or WaitInvitationExpiry.AwaitPayment) return JobState.Pending;
        if(closed is not (WaitInvitationExpiry.Closed or WaitInvitationExpiry.AlreadyClosed)) return JobState.AttentionRequired;
        var scope=(await expiry.Database.SqlQuery<Scope>($"""
            SELECT i.BranchId,i.SeatId,b.StartsUtc,i.State FROM v3.RestaurantWaitInvitations i
            JOIN dbo.Bookings b ON b.Id=i.SourceHoldBookingId AND b.BranchId=i.BranchId
            WHERE i.Id={invite}
            """).ToListAsync(ct)).SingleOrDefault();
        if(scope is null) return JobState.AttentionRequired;
        if(scope.State==2) return JobState.Completed;
        if(scope.State!=3) return JobState.AttentionRequired;
        if(scope.StartsUtc<=time.GetUtcNow()) return JobState.Completed;
        await using var dispatch=await factory.CreateDbContextAsync(ct);
        var next=await new RestaurantWaitInvitationWriter(dispatch,time,invitationMinutes)
            .TryOfferAsync(scope.BranchId,scope.SeatId,scope.StartsUtc,ct);
        return next.Result==WaitInvitationResult.Retry ? JobState.Pending : JobState.Completed;
    }
}

