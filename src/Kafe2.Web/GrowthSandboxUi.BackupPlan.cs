using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record BackupPlanInput(int ExpectedRevision,int CadenceHours,int RetentionDays);
    private sealed class BackupPlanRow
    {
        public int Revision{get; init;}
        public int CadenceHours{get; init;}
        public int RetentionDays{get; init;}
    }
    private static Task<int> BackupPermission(KafeGrowthDbContext db,Guid actor,string permission,CancellationToken ct)=>
        db.Database.SqlQuery<int>($"""
            SELECT CASE WHEN EXISTS(
              SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON s.RoleId=p.RoleId
               WHERE s.UserId={actor} AND p.PermissionKey={permission} AND s.CityId IS NULL AND s.BranchId IS NULL
            ) THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct);

    private static async Task<BackupPlanRow> ReadBackupPlan(KafeGrowthDbContext db,CancellationToken ct)=>
        await db.Database.SqlQueryRaw<BackupPlanRow>("SELECT TOP(1) Revision,CadenceHours,RetentionDays FROM v2.BackupPlanPreview ORDER BY Revision DESC")
            .SingleOrDefaultAsync(ct)??new BackupPlanRow{Revision=0,CadenceHours=24,RetentionDays=30};

    internal static async Task<IResult> SaveBackupPlan(KafeDbContext core,Guid actor,string role,BackupPlanInput input,CancellationToken ct)
    {
        if(role!="Manager")return Results.StatusCode(403);
        await using var db=Open(core);
        if(await BackupPermission(db,actor,"Maintenance.Backup.Read",ct)!=1||
           await BackupPermission(db,actor,"Maintenance.Backup.Configure",ct)!=1)return Results.StatusCode(403);
        if(input.ExpectedRevision<0||input.CadenceHours is not (24 or 48 or 72 or 168)||input.RetentionDays is <7 or >90)
            return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @result int;
            EXEC @result=sys.sp_getapplock @Resource='kafe2:growth:backup-plan-preview',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=5000;
            IF @result<0 THROW 51494,'Preview plan lock unavailable',1;
            """,ct);
        var plan=await ReadBackupPlan(db,ct);
        if(input.ExpectedRevision!=plan.Revision)return Results.Conflict(new { plan.Revision });
        var unchanged=plan.Revision>0&&plan.CadenceHours==input.CadenceHours&&plan.RetentionDays==input.RetentionDays;
        var revision=unchanged?plan.Revision:checked(plan.Revision+1);
        if(!unchanged)await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO v2.BackupPlanPreview(Revision,CadenceHours,RetentionDays,SavedBy,SavedUtc)
            VALUES({revision},{input.CadenceHours},{input.RetentionDays},{actor},{TimeProvider.System.GetUtcNow()})
            """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new {preview=true,revision,input.CadenceHours,input.RetentionDays,unchanged,autoExecution=false});
    }
}
