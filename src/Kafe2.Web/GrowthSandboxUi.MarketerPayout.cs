using System.Data;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed record MarketerPayoutInput(string Action,Guid? Award,Guid? Request,int? Revision,string? Decision);
    private sealed class PayoutRow
    {
        public Guid Id {get;set;}
        public string BranchName {get;set;}="";
        public int AwardKind {get;set;}
        public long GrantedRial {get;set;}
        public DateTimeOffset RecordedUtc {get;set;}
        public int State {get;set;}
        public int Revision {get;set;}
        public DateTimeOffset? ChangedUtc {get;set;}
    }
    private sealed class PayoutRevision
    {
        public int Revision {get;set;}
        public int State {get;set;}
    }
    internal static async Task<IResult> MarketerPayout(KafeDbContext core,Guid user,string role,MarketerPayoutInput input,CancellationToken ct)
    {
        if(role is not ("Manager" or "Marketer")||role!="Manager"&&input.Action!="list")
            return Results.StatusCode(403);
        if(input.Action is not ("list" or "transition"))return Results.BadRequest();
        await using var db=Open(core);
        if(!await db.FeatureActivations.AsNoTracking().AnyAsync(x=>x.Feature==GrowthFeature.MarketerRewards&&x.Enabled,ct))
            return Results.Conflict(new {reason="Disabled"});
        if(input.Action=="list")
        {
            var rows=await db.Database.SqlQuery<PayoutRow>($"""
                SELECT TOP(80) award.Id,b.Name AS BranchName,award.AwardKind,award.GrantedRial,award.RecordedUtc,
                   COALESCE(last.State,0) AS State, COALESCE(last.Revision,0) AS Revision,last.RecordedUtc AS ChangedUtc
                FROM v2.MarketerRewardEvents award
                JOIN v2.MarketerRewardPeriods period ON period.Id=award.PeriodId
                JOIN dbo.Branches b ON b.Id=period.BranchId
                OUTER APPLY(SELECT TOP(1) State,Revision,RecordedUtc FROM v2.MarketerPayoutPreviewEvents a
                    WHERE a.AwardId=award.Id ORDER BY a.Revision DESC) last
                WHERE ({role}='Marketer' AND award.BeneficiaryId={user}) OR ({role}='Manager' AND EXISTS(
                     SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON s.RoleId=p.RoleId
                      WHERE s.UserId={user} AND p.PermissionKey='Finance.MarketerPayout.Preview'
                      AND ((s.BranchId IS NULL AND (s.CityId IS NULL OR s.CityId=b.CityId)) OR s.BranchId=b.Id)
                ))
                ORDER BY award.RecordedUtc DESC,award.Id
                """).ToListAsync(ct);
            return Results.Ok(new{preview=true,bankConnected=false,rows});
        }
        var state=input.Decision switch {"review"=>1,"simulate-paid"=>2,"simulate-failed"=>3,_=>0};
        if(input.Award is not {} id||id==Guid.Empty||input.Request is not {} request||request==Guid.Empty||
            input.Revision is not >=0||state==0)return Results.BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
        var locked=await db.Database.SqlQuery<Guid>($"""
            SELECT award.Id AS [Value] FROM v2.MarketerRewardEvents award WITH(UPDLOCK,HOLDLOCK)
             JOIN v2.MarketerRewardPeriods period ON period.Id=award.PeriodId JOIN dbo.Branches b ON b.Id=period.BranchId
             WHERE award.Id={id} AND EXISTS(SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON s.RoleId=p.RoleId
               WHERE s.UserId={user} AND p.PermissionKey='Finance.MarketerPayout.Preview'
                AND ((s.BranchId IS NULL AND (s.CityId IS NULL OR s.CityId=b.CityId)) OR s.BranchId=b.Id))
            """).SingleOrDefaultAsync(ct);
        if(locked!=id)return Results.NotFound();
        var replay=await db.Database.SqlQuery<PayoutRevision>($"""
            SELECT Revision,State FROM v2.MarketerPayoutPreviewEvents WHERE AwardId={id} AND RequestId={request} AND ReviewedBy={user}
            """).SingleOrDefaultAsync(ct);
        if(replay is not null)return replay.State==state&&replay.Revision==input.Revision+1
            ?Results.Ok(new{preview=true,replay=true,replay.Revision,replay.State,movedMoney=false})
            :Results.Conflict(new{reason="RequestChanged"});
        if(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM v2.MarketerPayoutPreviewEvents WHERE AwardId={id} AND RequestId={request}
            """).SingleAsync(ct)>0)return Results.Conflict(new{reason="DuplicateRequest"});
        var last=await db.Database.SqlQuery<PayoutRevision>($"""
            SELECT TOP(1) Revision,State FROM v2.MarketerPayoutPreviewEvents WHERE AwardId={id} ORDER BY Revision DESC
            """).SingleOrDefaultAsync(ct);
        var current=last?.State??0;var revision=last?.Revision??0;
        if(input.Revision!=revision||revision>=int.MaxValue||!((current is 0 or 3)&&state==1||current==1&&(state is 2 or 3)))
            return Results.Conflict(new{reason="StateChanged",revision,current});
        var next=revision+1;var now=TimeProvider.System.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT v2.MarketerPayoutPreviewEvents(AwardId,Revision,RequestId,State,ReviewedBy,RecordedUtc)
            VALUES({id},{next},{request},{state},{user},{now})
            """,ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new{preview=true,revision=next,state,movedMoney=false});
    }
}
