using System.Globalization;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Persistence;

public sealed record MarketerCommissionBranch(Guid Id,string Name);
public sealed record MarketerCommissionBranches(IReadOnlyList<MarketerCommissionBranch> Branches,bool Truncated);
public sealed record MarketerCommissionBand(string MinimumRialInclusive,string? MaximumRialInclusive,int RateBasisPoints);
public sealed record MarketerCommissionRecord(Guid BranchId,DateTime AsOfUtc,string Status,int? Revision,IReadOnlyList<MarketerCommissionBand> Bands);

/// <summary>Read-only currently configured platform commission policy, not marketer earnings or payout.
/// Uses exactly the existing Commission.Configure permission and its global/city/branch semantics.</summary>
public sealed class MarketerCommissionRecordsReader(KafeDbContext db,TimeProvider clock)
{
    internal const int BranchLimit=100,BandLimit=64;
    internal sealed record Schedule(Guid Id,int Revision);
    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor)=>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join permission in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals permission.RoleId
         where assignment.UserId==actor&&
             EF.Functions.Collate(permission.PermissionKey,"Latin1_General_100_BIN2")==CommissionScheduleVersionWriter.Permission&&
             EF.Functions.DataLength(permission.PermissionKey)==40&&
             ((assignment.BranchId==null&&assignment.CityId==null)||assignment.BranchId==branch.Id||assignment.CityId==branch.CityId)
         select branch.Id).Distinct();
    internal static IQueryable<MarketerCommissionBranch> Branches(KafeDbContext db,IQueryable<Guid> scoped,string? search)
    {
        var query=db.Branches.AsNoTracking().Where(b=>scoped.Contains(b.Id));
        if(search is not null)query=query.Where(b=>b.Name.Contains(search));
        return query.OrderBy(b=>b.Name).ThenBy(b=>b.Id).Select(b=>new MarketerCommissionBranch(b.Id,b.Name)).Take(BranchLimit+1);
    }
    internal static IQueryable<CommissionSchedule> Active(KafeDbContext db,IQueryable<Guid> scoped,Guid branch,DateTimeOffset asOf)=>
        db.Set<CommissionSchedule>().AsNoTracking().Where(s=>s.BranchId==branch&&scoped.Contains(s.BranchId)&&
            s.EffectiveFromUtc<=asOf&&(s.EffectiveUntilUtc==null||s.EffectiveUntilUtc>asOf));
    internal static IQueryable<MoneyBand> Bands(KafeDbContext db,IQueryable<CommissionSchedule> active,Guid schedule)=>
        (from tier in db.Set<CommissionTier>().AsNoTracking()
         join s in active on tier.ScheduleId equals s.Id
         where s.Id==schedule orderby tier.MinimumRialInclusive
         select new MoneyBand(tier.MinimumRialInclusive,tier.MaximumRialInclusive,tier.RateBasisPoints)).Take(BandLimit+1);
    internal static bool ValidName(string? name)=>!string.IsNullOrWhiteSpace(name)&&name.Length<=160&&name==name.Trim()&&
        !name.Any(c=>char.IsControl(c)||c is >= '\u2028' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u200E' or '\u200F' or '\u061C' or '\uFEFF');
    internal static MarketerCommissionBranches FinishBranches(IReadOnlyList<MarketerCommissionBranch> rows,IReadOnlySet<Guid> stillAllowed)
    {
        if(rows.Count>BranchLimit+1)throw new InvalidOperationException("Unbounded branch result.");
        var safe=rows.Take(BranchLimit).Where(x=>stillAllowed.Contains(x.Id)).ToArray();
        if(safe.Any(x=>x.Id==Guid.Empty||!ValidName(x.Name))||safe.Select(x=>x.Id).Distinct().Count()!=safe.Length)
            throw new InvalidOperationException("Invalid branch projection.");
        return new(safe,rows.Count>BranchLimit);
    }
    internal static MarketerCommissionRecord FinishDetail(Guid branch,DateTimeOffset asOf,IReadOnlyList<Schedule> schedules,IReadOnlyList<MoneyBand> bands)
    {
        MarketerCommissionRecord Empty(string reason)=>new(branch,asOf.UtcDateTime,reason,null,[]);
        if(branch==Guid.Empty||asOf==default||schedules.Count>2||bands.Count>BandLimit+1)return Empty("unavailable");
        if(schedules.Count==0)return Empty("unconfigured");
        if(schedules.Count!=1)return Empty("conflict");
        if(schedules[0].Id==Guid.Empty||schedules[0].Revision<=0||bands.Count>BandLimit)return Empty("unavailable");
        try{_=CommissionBook.SelectFullOrderBand(bands,0);}
        catch(ArgumentException){return Empty("invalid");}
        return new(branch,asOf.UtcDateTime,"configured",schedules[0].Revision,
            bands.Select(b=>new MarketerCommissionBand(b.FromRial.ToString(CultureInfo.InvariantCulture),
                b.ThroughRial?.ToString(CultureInfo.InvariantCulture),b.BasisPoints)).ToArray());
    }
    public async Task<MarketerCommissionBranches?> ReadBranchesAsync(Guid actor,string? search,CancellationToken ct=default)
    {
        if(actor==Guid.Empty)return null;
        var scope=Scope(db,actor);
        if(!await scope.AnyAsync(ct))return null;
        var rows=await Branches(db,scope,search).ToListAsync(ct);
        var ids=rows.Take(BranchLimit).Select(x=>x.Id).ToArray();
        var current=ids.Length==0?new List<Guid>():await scope.Where(id=>ids.Contains(id)).ToListAsync(ct);
        if(!await scope.AnyAsync(ct))return null;
        return FinishBranches(rows,current.ToHashSet());
    }
    public async Task<MarketerCommissionRecord?> ReadAsync(Guid actor,Guid branch,CancellationToken ct=default)
    {
        if(actor==Guid.Empty||branch==Guid.Empty)return null;
        var scope=Scope(db,actor);
        if(!await scope.ContainsAsync(branch,ct))return null;
        var asOf=clock.GetUtcNow().ToUniversalTime();
        var active=Active(db,scope,branch,asOf);
        var schedules=await active.OrderBy(s=>s.Id).Select(s=>new Schedule(s.Id,s.Revision)).Take(2).ToListAsync(ct);
        MoneyBand[] bands=schedules.Count==1?await Bands(db,active,schedules[0].Id).ToArrayAsync(ct):[];
        // Recheck the grant and exact active schedule identity at the same report instant.
        // Narrow the loss-of-grant/data race without claiming absolute TOCTOU elimination.
        if(!await scope.ContainsAsync(branch,ct))return null;
        var current=await active.OrderBy(s=>s.Id).Select(s=>new Schedule(s.Id,s.Revision)).Take(2).ToListAsync(ct);
        if(!current.SequenceEqual(schedules))return new(branch,asOf.UtcDateTime,"unavailable",null,[]);
        return FinishDetail(branch,asOf,schedules,bands);
    }
}
