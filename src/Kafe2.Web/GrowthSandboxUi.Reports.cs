using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    private sealed class AllowedReportCity { public Guid Id {get;set;} public string Name {get;set;}=""; }
    internal static async Task<IResult> CompareReports(KafeDbContext core,Guid actor,string role,Guid? city,
        DateTimeOffset? from,DateTimeOffset? until,bool compare,CancellationToken ct)
    {
        if(role is not ("Manager" or "Owner"))return Results.StatusCode(403);
        if(city==Guid.Empty)return Results.BadRequest();
        await using var db=Open(core);
        var now=TimeProvider.System.GetUtcNow();
        var end=until?.ToUniversalTime()??now;
        var start=from?.ToUniversalTime()??end.AddDays(-30);
        if(end<=start||end-start>TimeSpan.FromDays(90)||start<DateTimeOffset.UnixEpoch)return Results.BadRequest();
        var cities=await db.Database.SqlQuery<AllowedReportCity>($"""
            SELECT TOP(80) c.Id,c.Name
            FROM dbo.Cities c WHERE EXISTS(
                SELECT 1 FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
                WHERE b.CityId=c.Id AND (
                   z.OwnerId={actor} OR EXISTS(
                      SELECT 1 FROM v2.BranchGeoProfiles profile
                      JOIN v2.RegionalManagerScopes s ON s.AreaId=profile.AreaId
                      JOIN v2.LocalAreas a ON a.Id=s.AreaId AND a.CityId=profile.CityId
                      WHERE profile.BranchId=b.Id AND profile.CityId=b.CityId AND s.ManagerId={actor}
                          AND a.Enabled=1 AND s.GrantedUtc<={now} AND (s.RevokedUtc IS NULL OR s.RevokedUtc>{now})
                   ) OR EXISTS(
                     SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                      WHERE s.UserId={actor} AND p.PermissionKey='Reports.Growth'
                        AND ((s.BranchId IS NULL AND (s.CityId IS NULL OR s.CityId=b.CityId)) OR s.BranchId=b.Id)
                   ))
            ) ORDER BY c.Name,c.Id
            """).ToListAsync(ct);
        if(city.HasValue&&!cities.Any(c=>c.Id==city))return Results.NotFound();
        var chosen=city??cities.FirstOrDefault()?.Id;
        if(!chosen.HasValue)return Results.Ok(new { preview=true,cities,city=chosen,rows=Array.Empty<object>(),past=Array.Empty<object>(),heat=Array.Empty<object>() });
        var reader=new GrowthScopedReportReader(db,TimeProvider.System);
        var rows=await reader.ReadAsync(actor,chosen.Value,start,end,80,ct);
        var priorStart=start-(end-start);
        var past=compare?await reader.ReadAsync(actor,chosen.Value,priorStart,start,80,ct):[];
        IReadOnlyList<DemandHeatCell> heat;
        try{heat=await new GrowthDemandAnalysisReader(db,TimeProvider.System).ReadAsync(actor,chosen.Value,start,end,5,ct);}
        catch(InvalidOperationException e) when(e.Message.StartsWith("Split the date range",StringComparison.Ordinal)){return Results.StatusCode(422);}
        return Results.Ok(new {preview=true,cities,city=chosen,start,end,comparisonStart=compare?(DateTimeOffset?)priorStart:null,
            rows,past,heat=heat.Take(200),minimumHeatCell=5});
    }
}

