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

    public static IQueryable<Guid> Scope(KafeDbContext db,Guid actor) =>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where actor!=Guid.Empty&&assignment.UserId==actor&&
             EF.Functions.Collate(grant.PermissionKey,"Latin1_General_100_BIN2")==Permission&&
             EF.Functions.DataLength(grant.PermissionKey)==Permission.Length*2&&
             (assignment.BranchId==null||assignment.CityId==null)&&
             ((assignment.BranchId==null&&assignment.CityId==null)||assignment.BranchId==branch.Id||assignment.CityId==branch.CityId)
         select branch.Id).Distinct();

    public static bool SameContext(OrganizationSessions? sessions,KafeDbContext db)=>sessions?.UsesContext(db)==true;

    public static bool Fresh(OrganizationSessionPrincipal? actor,DateTimeOffset now) =>
        actor is not null&&actor.UserId!=Guid.Empty&&actor.ExpiresUtc>now;

    public static bool SameFresh(OrganizationSessionPrincipal? actor,OrganizationSessionPrincipal? current,DateTimeOffset now) =>
        Fresh(actor,now)&&Fresh(current,now)&&current!.UserId==actor!.UserId&&current.ExpiresUtc==actor.ExpiresUtc;

    public async Task<CommissionScheduleWriteResult> WriteAsync(OrganizationSessions sessions,string? bearer,
        OrganizationPortalRole portal,CommissionScheduleWriteRequest input,CancellationToken ct=default)
    {
        if(portal is not(OrganizationPortalRole.Manager or OrganizationPortalRole.Marketer))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(!OrganizationSessions.IsPortalBearer(bearer,portal))
            return new(CommissionScheduleWriteOutcome.Unauthorized);
        if(input.BranchId==Guid.Empty||input.RequestId==Guid.Empty||input.ExpectedRevision is <0 or >=int.MaxValue||
            input.Bands is not {Length:>=1 and <=MaxBands})return new(CommissionScheduleWriteOutcome.Invalid);
        var bands=input.Bands.OrderBy(x=>x.FromRial).ToArray();
        try{_=CommissionBook.SelectFullOrderBand(bands,0);}
        catch(ArgumentException){return new(CommissionScheduleWriteOutcome.Invalid);}
        if(!SameContext(sessions,db))return new(CommissionScheduleWriteOutcome.Unauthorized);
        if(!db.Database.IsSqlServer()||System.Transactions.Transaction.Current is not null||db.Database.CurrentTransaction is not null||
            db.Database.CreateExecutionStrategy().RetriesOnFailure||db.Database.GetDbConnection().State!=ConnectionState.Closed||db.ChangeTracker.Entries().Any())
            throw new InvalidOperationException("Use a fresh commission policy version context.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var actor=await sessions.AuthenticateForPortalAsync(bearer,portal,ct);
        if(!Fresh(actor,clock.GetUtcNow())||
            !await BookingAllocation.Lock(db,"AspNetUsers",actor!.UserId,ct)||!Fresh(actor,clock.GetUtcNow()))
            return new(CommissionScheduleWriteOutcome.Unauthorized);
        async Task<CommissionScheduleWriteOutcome?> Fence()
        {
            var current=await sessions.AuthenticateForPortalAsync(bearer,portal,ct);
            if(!SameFresh(actor!,current,clock.GetUtcNow()))return CommissionScheduleWriteOutcome.Unauthorized;
            var allowed=await Scope(db,actor!.UserId).AnyAsync(id=>id==input.BranchId,ct);
            if(!Fresh(actor,clock.GetUtcNow()))return CommissionScheduleWriteOutcome.Unauthorized;
            return allowed?null:CommissionScheduleWriteOutcome.Forbidden;
        }
        // Scope check comes before locking the branch, to avoid revealing or
        // operating on out-of-scope records.
        if(!await Scope(db,actor!.UserId).AnyAsync(id=>id==input.BranchId,ct))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(!await BookingAllocation.Lock(db,"Branches",input.BranchId,ct))
            return new(CommissionScheduleWriteOutcome.Forbidden);
        if(await Fence() is {} denied)return new(denied);
        var prior=await db.Set<AuditRecord>().AsNoTracking()
            .Where(a=>a.ActorId==actor!.UserId&&a.CorrelationId==input.RequestId&&a.Action=="CommissionScheduleConfigured"&&a.TargetKind=="CommissionSchedule")
            .Take(2).ToArrayAsync(ct);
        if(prior.Length>0){
            if(prior.Length!=1||prior[0].BranchId!=input.BranchId||
                !string.Equals(prior[0].Action,"CommissionScheduleConfigured",StringComparison.Ordinal)||
                !string.Equals(prior[0].TargetKind,"CommissionSchedule",StringComparison.Ordinal))return new(CommissionScheduleWriteOutcome.Conflict);
            var schedule=await db.Set<CommissionSchedule>().AsNoTracking().SingleOrDefaultAsync(s=>s.Id==prior[0].TargetId&&s.BranchId==input.BranchId,ct);
            if(schedule is null||schedule.Revision!=input.ExpectedRevision+1)return new(CommissionScheduleWriteOutcome.Conflict);
            var saved=await db.Set<CommissionTier>().AsNoTracking().Where(t=>t.ScheduleId==schedule.Id)
                .OrderBy(t=>t.MinimumRialInclusive).Select(t=>new MoneyBand(t.MinimumRialInclusive,t.MaximumRialInclusive,t.RateBasisPoints))
                .Take(MaxBands+1).ToArrayAsync(ct);
            if(await Fence() is {} replayDenied)return new(replayDenied);
            await tx.RollbackAsync(ct);
            await tx.DisposeAsync();
            if(!Fresh(actor,clock.GetUtcNow()))return new(CommissionScheduleWriteOutcome.Unauthorized);
            return saved.SequenceEqual(bands)?new(CommissionScheduleWriteOutcome.Replayed,schedule.Id,schedule.Revision):
                new(CommissionScheduleWriteOutcome.Conflict);
        }
        var now=clock.GetUtcNow();
        if(!Fresh(actor,now)||now.Offset!=TimeSpan.Zero)return new(CommissionScheduleWriteOutcome.Unauthorized);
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
        db.Add(new AuditRecord{Id=Guid.NewGuid(),ActorId=actor!.UserId,BranchId=input.BranchId,TargetId=version.Id,
            TargetKind="CommissionSchedule",Action="CommissionScheduleConfigured",CorrelationId=input.RequestId,RecordedUtc=now});
        await db.SaveChangesAsync(ct);
        if(await Fence() is {} finalDenied)return new(finalDenied);
        if(!Fresh(actor,clock.GetUtcNow()))return new(CommissionScheduleWriteOutcome.Unauthorized);
        await tx.CommitAsync(ct);
        return new(CommissionScheduleWriteOutcome.Created,version.Id,version.Revision);
    }
}
