using System.Data;
using System.Security.Cryptography;
using System.Text;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantManagerDraftInput(int ExpectedRevision,string Model,string BasePrompt,
    long DailyUnits,long DailyRial,long MonthlyRial,long PerCallRial);
public sealed record RestaurantManagerDraft(int Revision,string Model,string BasePrompt,
    long DailyUnits,long DailyRial,long MonthlyRial,long PerCallRial);
public sealed record RestaurantManagerDraftView(bool Locked,RestaurantManagerDraft? Draft);

/// <summary>Persists planning-only revisions in the isolated fixture. It never writes credentials or authorizes use.</summary>
public sealed class RestaurantManagerModelDraftWriter(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    internal const byte PlanningOnly=0;
    private static bool ValidProvider(RestaurantModelProvider provider)=>provider is >= RestaurantModelProvider.OpenAi and <= RestaurantModelProvider.OpenRouter;
    private sealed record Latest(int Revision,byte State,string Model,string BasePrompt,long DailyUnits,
        long DailyRial,long MonthlyRial,long PerCallRial,bool HasSecret);
    public async Task<RestaurantManagerDraftView?> ReadAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelProvider provider,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(!ValidProvider(provider))return null;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        if(!await RestaurantManagerModelUsageReader.CanReadAsync(db,actor,branch,now,ct)) return null;
        var latest=await db.Database.SqlQuery<Latest>($"""
            SELECT TOP(1) Revision,State,CASE WHEN State=0 AND Envelope IS NULL THEN Model ELSE '' END AS Model,
                CASE WHEN State=0 AND Envelope IS NULL THEN Prompt ELSE '' END AS BasePrompt,
                DailyUnits,DailyRial,MonthlyRial,PerCallRial,CONVERT(bit,CASE WHEN Envelope IS NULL THEN 0 ELSE 1 END) HasSecret
            FROM v3.OperationalModelRoutes
            WHERE BranchId={branch} AND Purpose={(byte)RestaurantModelPurpose.Discovery} AND Provider={(byte)provider}
            ORDER BY Revision DESC
            """).FirstOrDefaultAsync(ct);
        await tx.CommitAsync(ct);
        if(latest is null)return new(false,null);
        if(latest.State!=PlanningOnly||latest.HasSecret)return new(true,null);
        return new(false,new(latest.Revision,latest.Model,latest.BasePrompt,latest.DailyUnits,latest.DailyRial,
            latest.MonthlyRial,latest.PerCallRial));
    }

    public async Task<SandboxRouteWrite> SaveAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelProvider provider,RestaurantManagerDraftInput input,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow().ToUniversalTime();
        if(!ValidProvider(provider)||input.ExpectedRevision is <0 or int.MaxValue||
            !RestaurantModelRequestRehearsal.ValidText(input.BasePrompt,4096)) return SandboxRouteWrite.Invalid;
        var slot=Guid.NewGuid();
        var prompt=Guid.NewGuid();
        var id=Guid.NewGuid();
        // Validate the same provider/model syntax without sending or storing an account or a credential.
        var shape=new RestaurantModelRouteDraft(branch,RestaurantModelPurpose.Discovery,provider,input.Model,prompt,slot,
            provider==RestaurantModelProvider.CloudflareWorkersAi?new string('0',32):null,10,
            input.DailyUnits,input.DailyRial,input.MonthlyRial,input.PerCallRial);
        if(RestaurantModelRoutingCatalog.Plan(shape) is null)return SandboxRouteWrite.Invalid;
        var digest=SHA256.HashData(Encoding.UTF8.GetBytes(input.BasePrompt));
        var purpose=(byte)shape.Purpose;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        if(!await RestaurantManagerModelUsageReader.CanReadAsync(db,actor,branch,now,ct))return SandboxRouteWrite.Forbidden;
        var outcome=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @revision int=0,@state tinyint=0,@hasSecret bit=0,@promptRev int=0;
            SELECT TOP(1) @revision=Revision,@state=State,@hasSecret=CASE WHEN Envelope IS NULL THEN 0 ELSE 1 END
            FROM v3.OperationalModelRoutes WITH(UPDLOCK,HOLDLOCK)
            WHERE BranchId={branch} AND Purpose={purpose} AND Provider={(byte)provider} ORDER BY Revision DESC;
            IF @revision<>{input.ExpectedRevision} OR @state<>0 OR @hasSecret=1
                BEGIN SELECT 2 AS [Value]; RETURN; END;
            SELECT @promptRev=COALESCE(MAX(Revision),0) FROM v3.ModelPromptVersions WITH(UPDLOCK,HOLDLOCK) WHERE Purpose={purpose};
            IF @promptRev=2147483647 BEGIN SELECT 2 AS [Value]; RETURN; END;
            INSERT v3.ModelPromptVersions(Id,Purpose,Revision,TemplateArtifactId,TemplateDigest,CreatedUtc)
                VALUES({prompt},{purpose},@promptRev+1,{id},{digest},{now});
            INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,
                Prompt,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,SlotId,LocatorId)
                VALUES({id},{branch},{purpose},{(byte)provider},@revision+1,0,{shape.Model},{prompt},{input.BasePrompt},
                    {shape.Priority},{shape.DailyUnits},{shape.DailyRial},{shape.MonthlyRial},{shape.PerCallRial},{slot},NEWID());
            INSERT dbo.AuditRecords(Id,ActorId,BranchId,CorrelationId,Action,TargetKind,TargetId,RecordedUtc)
                VALUES(NEWID(),{actor!.UserId},{branch},NEWID(),'ManagerModelPlanDrafted','ModelRouteDraft',{id},{now});
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SandboxRouteWrite)outcome.Single();
    }
}
