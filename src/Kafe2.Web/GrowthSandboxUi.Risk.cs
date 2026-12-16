using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record RiskInput(string Action,Guid BranchId,Guid? Observation);
    internal static async Task<IResult> Risk(KafeDbContext core,Guid actor,string role,RiskInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        if(input.BranchId==Guid.Empty||input.Action is not ("list" or "review"))return Results.BadRequest();
        if(!await ExactBranchPermission(core,actor,input.BranchId,"Risk.Review",ct))
            return Results.NotFound();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.RiskMonitoring&&x.Enabled,ct))
            return Results.Conflict();
        var observations=db.Set<GrowthRiskObservation>().AsNoTracking().Where(r=>r.BranchId==input.BranchId);
        if(input.Action=="list")
        {
            var values=await observations.OrderBy(x=>x.ReviewedUtc.HasValue).ThenByDescending(x=>x.RecordedUtc)
                .Select(x=>new {x.Id,x.RuleKey,x.Severity,x.RecordedUtc,x.ReviewedUtc}).Take(45).ToListAsync(ct);
            return Results.Ok(new {preview=true,values,autoBlock=false});
        }
        if(input.Observation is not {} id||id==Guid.Empty)return Results.BadRequest();
        if(!await observations.AnyAsync(r=>r.Id==id,ct))return Results.NotFound();
        return await new SyntheticRiskReviewWriter(db,TimeProvider.System).ReviewAsync(actor,id,ct) ?
            Results.Ok(new {preview=true,reviewed=true,autoBlock=false}):Results.NotFound();
    }
    private static async Task<bool> ExactBranchPermission(KafeDbContext core,Guid actor,Guid branch,string permission,CancellationToken ct)=>
        await core.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
                SELECT 1 FROM dbo.Branches b JOIN dbo.ScopedRoleAssignments s ON s.UserId={actor}
                JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                WHERE b.Id={branch} AND p.PermissionKey={permission} AND
                  (s.BranchId=b.Id OR (s.BranchId IS NULL AND (s.CityId=b.CityId OR s.CityId IS NULL)))
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct)==1;
}

