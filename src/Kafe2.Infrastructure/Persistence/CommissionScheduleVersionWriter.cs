using System.Data;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public enum CommissionScheduleWriteOutcome { Invalid, Unauthorized, Forbidden, Conflict, Created, Replayed }
public sealed record CommissionScheduleWriteResult(CommissionScheduleWriteOutcome Outcome,Guid? ScheduleId=null,int? Revision=null);
public sealed record CommissionScheduleWriteRequest(Guid BranchId,Guid RequestId,int ExpectedRevision,MoneyBand[]? Bands);

/// <summary>Versioned configured commission policy for new purchases only.
/// Old tier rows and the purchase snapshots are never rewritten. Keep behind
/// the manager/marketer SQL acceptance gate before public wiring.</summary>
public sealed class CommissionScheduleVersionWriter(KafeDbContext db,TimeProvider clock)
{
    public const string Permission="Commission.Configure";
    private const int MaxBands=64;

    public async Task<CommissionScheduleWriteResult> WriteAsync(OrganizationSessions sessions,string? bearer,
        OrganizationPortalRole portal,CommissionScheduleWriteRequest input,CancellationToken ct=default)
    {
        if(portal is not(OrganizationPortalRole.Manager or OrganizationPortalRole.Marketer))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(bearer is not {Length:64}||!bearer.All(char.IsAsciiHexDigit))
            return new(CommissionScheduleWriteOutcome.Unauthorized);
        if(input.BranchId==Guid.Empty||input.RequestId==Guid.Empty||input.ExpectedRevision is <0 or >=int.MaxValue||
            input.Bands is not {Length:>=1 and <=MaxBands})return new(CommissionScheduleWriteOutcome.Invalid);
        var bands=input.Bands.OrderBy(x=>x.FromRial).ToArray();
        try{_=CommissionBook.SelectFullOrderBand(bands,0);}
        catch(ArgumentException){return new(CommissionScheduleWriteOutcome.Invalid);}
        if(db.Database.CurrentTransaction is not null||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh commission policy version context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(await sessions.AuthenticateForPortalAsync(bearer,portal,ct) is not {} actor||
            !await BookingAllocation.Lock(db,"AspNetUsers",actor.UserId,ct))
            return new(CommissionScheduleWriteOutcome.Unauthorized);
        var access=new BranchAccessReader(db);
        // Scope check comes before locking the branch, to avoid revealing or
        // operating on out-of-scope records.
        if(!await access.HasScopedPermissionAsync(actor.UserId,input.BranchId,Permission,ct))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(!await BookingAllocation.Lock(db,"Branches",input.BranchId,ct))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(await sessions.AuthenticateForPortalAsync(bearer,portal,ct) is not {} current||current.UserId!=actor.UserId)
            return new(CommissionScheduleWriteOutcome.Unauthorized);
        if(!await access.HasScopedPermissionAsync(actor.UserId,input.BranchId,Permission,ct))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        var prior=await db.Set<AuditRecord>().AsNoTracking()
            .Where(a=>a.ActorId==actor.UserId&&a.CorrelationId==input.RequestId&&a.Action=="CommissionScheduleConfigured"&&a.TargetKind=="CommissionSchedule")
            .Take(2).ToArrayAsync(ct);
        if(prior.Length>0){
            if(prior.Length!=1||prior[0].BranchId!=input.BranchId)return new(CommissionScheduleWriteOutcome.Conflict);
            var schedule=await db.Set<CommissionSchedule>().AsNoTracking().SingleOrDefaultAsync(s=>s.Id==prior[0].TargetId&&s.BranchId==input.BranchId,ct);
            if(schedule is null||schedule.Revision!=input.ExpectedRevision+1)return new(CommissionScheduleWriteOutcome.Conflict);
            var saved=await db.Set<CommissionTier>().AsNoTracking().Where(t=>t.ScheduleId==schedule.Id)
                .OrderBy(t=>t.MinimumRialInclusive).Select(t=>new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints))
                .ToArrayAsync(ct);
            return saved.SequenceEqual(bands)?new(CommissionScheduleWriteOutcome.Replayed,schedule.Id,schedule.Revision):
                new(CommissionScheduleWriteOutcome.Conflict);
        }
        var now=clock.GetUtcNow();
        if(current.ExpiresUtc<=now)return new(CommissionScheduleWriteOutcome.Unauthorized);
        var schedules=db.Set<CommissionSchedule>().Where(s=>s.BranchId==input.BranchId);
        if(await schedules.AnyAsync(s=>s.EffectiveFromUtc>now,ct))return new(CommissionScheduleWriteOutcome.Conflict);
        var active=await schedules.Where(s=>s.EffectiveFromUtc<=now&&(s.EffectiveUntilUtc==null||s.EffectiveUntilUtc>now))
            .Take(2).ToArrayAsync(ct);
        var latest=await schedules.Select(s=>(int?)s.Revision).MaxAsync(ct)??0;
        if(latest!=input.ExpectedRevision||active.Length>1||
            (active.Length==0&&latest!=0)||
            (active.Length==1&&(active[0].Revision!=latest||active[0].EffectiveFromUtc>=now)))
            return new(CommissionScheduleWriteOutcome.Conflict);
        if(active.Length==1)active[0].EffectiveUntilUtc=now;
        var version=new CommissionSchedule{Id=Guid.NewGuid(),BranchId=input.BranchId,
            Revision=latest+1,EffectiveFromUtc=now};
        db.Add(version);
        db.AddRange(bands.Select(b=>new CommissionTier{Id=Guid.NewGuid(),ScheduleId=version.Id,
            MinimumRialInclusive=b.FromRial,MaximumRialInclusive=b.ThroughRial,RateBasisPoints=b.BasisPoints}));
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=actor.UserId,BranchId=input.BranchId,TargetId=version.Id,
            TargetKind="CommissionSchedule",Action="CommissionScheduleConfigured",CorrelationId=input.RequestId,RecordedUtc=now});
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(CommissionScheduleWriteOutcome.Created,version.Id,version.Revision);
    }
}
