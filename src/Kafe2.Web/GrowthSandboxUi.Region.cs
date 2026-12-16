using System.Data;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record RegionInput(string Action,Guid? CityId,string? Name,string? Zone,string? Slug,int? Kind,decimal? Lat,decimal? Lon);
    internal static async Task<IResult> Region(KafeDbContext core,Guid actor,string role,RegionInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.Action is not ("list" or "city" or "area"))return Results.BadRequest();
        await using var db=Open(core);
        var global=await db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey='Regions.Configure' AND s.CityId IS NULL AND s.BranchId IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
        if(input.Action=="city")
        {
            if(!global)return Results.StatusCode(403);
            var outcome=await new SyntheticCityDirectoryWriter(core).CreateAsync(actor,input.Name??"",input.Zone??"",ct);
            return outcome.Outcome switch {
                SyntheticCityOutcome.Created or SyntheticCityOutcome.Replayed=>Results.Ok(new {preview=true,id=outcome.CityId,status=outcome.Outcome.ToString()}),
                SyntheticCityOutcome.Forbidden=>Results.StatusCode(403),
                _=>Results.BadRequest()
            };
        }
        var allowed=await (from s in core.Set<Kafe2.Domain.Trading.ScopedRoleAssignment>().AsNoTracking()
            join p in core.Set<Kafe2.Domain.Trading.RolePermission>().AsNoTracking() on s.RoleId equals p.RoleId
            where s.UserId==actor&&p.PermissionKey=="Regions.Configure"&&s.BranchId==null&&s.CityId!=null
            select s.CityId!.Value).Distinct().Take(100).ToListAsync(ct);
        if(!global&&allowed.Count==0)return Results.StatusCode(403);
        if(input.Action=="list")
        {
            var cities=await core.Cities.AsNoTracking().Where(c=>global||allowed.Contains(c.Id)).OrderBy(c=>c.Name)
                .Select(x=>new {x.Id,x.Name,x.TimeZoneId}).Take(100).ToListAsync(ct);
            var ids=cities.Select(x=>x.Id).ToArray();
            var areas=await db.Set<LocalArea>().AsNoTracking().Where(a=>ids.Contains(a.CityId))
                .OrderBy(x=>x.Name).Select(a=>new {a.Id,a.CityId,a.Name,a.Slug,a.Kind,a.Enabled,coordinate=a.BoundaryGeoJson!=null})
                .Take(100).ToListAsync(ct);
            return Results.Ok(new {preview=true,global,cities,areas});
        }
        if(input.CityId is not {} city||city==Guid.Empty)return Results.BadRequest();
        if(!global&&!allowed.Contains(city))return Results.NotFound();
        var name=(input.Name??"").Trim().Normalize(NormalizationForm.FormKC);
        var slug=(input.Slug??"").Trim().ToLowerInvariant();
        if(name.Length is <2 or >100||name.Any(char.IsControl)||!Regex.IsMatch(slug,@"\A[a-z0-9][a-z0-9-]{1,61}[a-z0-9]\z")||
            input.Kind is not (1 or 2 or 3)||input.Lat is not {} lat||input.Lon is not {} lon||lat is < -90 or > 90||lon is < -180 or > 180)
            return Results.BadRequest();
        if(!await core.Cities.AsNoTracking().AnyAsync(x=>x.Id==city,ct))return Results.NotFound();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var lockKey="kafe2:growth:area:"+city.ToString("N")+":"+slug;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource={lockKey},@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            IF @result<0 THROW 51494,'Area lock unavailable',1;
            """,ct);
        var geo=JsonSerializer.Serialize(new {type="Point",coordinates=new[]{lon,lat}});
        var prior=await db.Set<LocalArea>().AsNoTracking().SingleOrDefaultAsync(x=>x.CityId==city&&x.Slug==slug,ct);
        if(prior is not null)return prior.Name==name&&prior.Kind==(LocalAreaKind)input.Kind.Value&&prior.BoundaryGeoJson==geo ?
            Results.Ok(new {preview=true,id=prior.Id,status="Replayed"}):Results.Conflict();
        var row=new LocalArea {Id=Guid.NewGuid(),CityId=city,Name=name,Slug=slug,Kind=(LocalAreaKind)input.Kind.Value,
            BoundaryGeoJson=geo,Enabled=true};
        db.Add(row);await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,id=row.Id,status="Created"});
    }
}

