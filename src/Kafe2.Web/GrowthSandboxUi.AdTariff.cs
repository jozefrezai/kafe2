using System.Data;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record AdTariffInput(string Action,string? Code,int? Billing,long? UnitRial,int? Attributions,DateTimeOffset? From,bool Confirmed);
    internal static async Task<IResult> AdTariff(KafeDbContext core,Guid actor,string role,Guid city,AdTariffInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.Action is not ("list" or "preview" or "save"))return Results.BadRequest();
        await using var db=Open(core);
        if(await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Advertising.Configure' AND s.BranchId IS NULL
                  AND (s.CityId IS NULL OR s.CityId={city})) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)!=1)return Results.StatusCode(403);
        var places=db.Set<AdvertisingPlacement>();
        var tariffs=db.Set<AdvertisingTariff>();
        var now=TimeProvider.System.GetUtcNow();
        if(input.Action=="list"){
            var rates=await(from placement in places.AsNoTracking() join t in tariffs.AsNoTracking() on placement.Id equals t.PlacementId
                where placement.CityId==city orderby placement.Code,t.Billing,t.Revision descending
                select new {placement.Code,t.Billing,t.Revision,t.UnitPriceRial,t.AttributionMinutes,t.EffectiveFromUtc,t.EffectiveUntilUtc})
                .Take(85).ToListAsync(ct);
            return Results.Ok(new {preview=true,rates});
        }
        var code=input.Code?.Trim().ToLowerInvariant()??"";
        if(!Regex.IsMatch(code,@"\A[a-z][a-z0-9-]{2,27}\z",RegexOptions.CultureInvariant)||
            input.Billing is not (1 or 2 or 3 or 4)||input.UnitRial is not (>0 and <=100_000_000)||
            input.Attributions is not (>=1 and <=10080)||input.From is not { } t0||t0.UtcDateTime<now.UtcDateTime||
            t0-now>TimeSpan.FromDays(90))return Results.BadRequest();
        var start=t0.ToUniversalTime();
        var mode=(AdvertisingBilling)input.Billing.Value;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var lockKey="kafe2:growth:tariff:"+city.ToString("N")+":"+code;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @r int;
            EXEC @r=sys.sp_getapplock @Resource={lockKey},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            IF @r<0 THROW 51497,'Tariff lock unavailable',1;
            """,ct);
        var p=await places.SingleOrDefaultAsync(x=>x.CityId==city&&x.Code==code,ct);
        var prior=p is null?null:await tariffs.Where(x=>x.PlacementId==p.Id&&x.Billing==mode)
            .OrderByDescending(x=>x.Revision).FirstOrDefaultAsync(ct);
        var reserved=prior is not null&&await db.Set<AdvertisingFlight>().AsNoTracking().AnyAsync(x=>x.TariffId==prior.Id&&x.Enabled&&x.EndsUtc>start,ct);
        if(reserved||prior is not null&&(prior.EffectiveFromUtc>=start||prior.EffectiveUntilUtc is not null))return Results.Conflict();
        if(input.Action=="preview")return Results.Ok(new {preview=true,old=prior?.UnitPriceRial,proposed=input.UnitRial,
            change=input.UnitRial.Value-(prior?.UnitPriceRial??0),billing=mode,effectiveFrom=start});
        if(!input.Confirmed)return Results.BadRequest();
        if(p is null){p=new AdvertisingPlacement {Id=Guid.NewGuid(),CityId=city,Code=code,Enabled=true};places.Add(p);}
        if(prior is not null){prior.EffectiveUntilUtc=start;await db.SaveChangesAsync(ct);}
        var row=new AdvertisingTariff {Id=Guid.NewGuid(),PlacementId=p.Id,Billing=mode,
            Revision=checked((prior?.Revision??0)+1),UnitPriceRial=input.UnitRial.Value,AttributionMinutes=input.Attributions.Value,
            EffectiveFromUtc=start};
        tariffs.Add(row);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,id=row.Id,row.Revision,row.UnitPriceRial,effectiveFrom=start});
    }
}

