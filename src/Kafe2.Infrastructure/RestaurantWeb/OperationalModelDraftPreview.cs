using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record OperationalModelDraftInput(int ExpectedRevision,string Model,Guid PromptRevisionId,
    byte Priority,long DailyUnits,long DailyRial,long MonthlyRial,long PerCallRial,string? CloudflareAccount);
public sealed record OperationalPendingRevision(int Revision,string Model,Guid PromptRevisionId,byte Priority,
    long DailyUnits,long DailyRial,long MonthlyRial,long PerCallRial);
public enum OperationalRouteRehearsal { NotFound, Conflict, Compatible, Incompatible }

// Private fixture bridge. A rehearsal cannot write a credential, verification receipt or runnable revision.
public sealed class OperationalModelDraftPreview(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    private const string FixturePrompt="Use the local contract sample only. Do not execute actions.";
    private sealed record DraftRow(int Revision,string Model,Guid PromptRevisionId,byte Priority,long DailyUnits,
        long DailyRial,long MonthlyRial,long PerCallRial,string? CloudflareAccount,Guid SlotId,byte State);

    public async Task<SandboxRouteWrite> StageAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelPurpose purpose,RestaurantModelProvider provider,OperationalModelDraftInput input,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now)return SandboxRouteWrite.Forbidden;
        var slot=Guid.NewGuid();
        var draft=new RestaurantModelRouteDraft(branch,purpose,provider,input.Model,input.PromptRevisionId,slot,
            input.CloudflareAccount,input.Priority,input.DailyUnits,input.DailyRial,input.MonthlyRial,input.PerCallRial);
        if(input.ExpectedRevision<0 || provider==RestaurantModelProvider.LocalOllama ||
            RestaurantModelRoutingCatalog.Plan(draft) is null)return SandboxRouteWrite.Invalid;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var rows=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @latest int=0;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
                JOIN dbo.AspNetUsers u WITH(HOLDLOCK) ON u.Id=z.OwnerId
                WHERE b.Id={branch} AND z.Type=2 AND u.Id={actor.UserId} AND u.TwoFactorEnabled=1 AND
                    (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND
                    b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF NOT EXISTS (SELECT 1 FROM v3.ModelPromptVersions p WITH(HOLDLOCK)
                WHERE p.Purpose={(byte)purpose} AND p.Id={input.PromptRevisionId})
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            SELECT TOP(1) @latest=Revision FROM v3.OperationalModelRoutes WITH(UPDLOCK,HOLDLOCK)
                WHERE BranchId={branch} AND Purpose={(byte)purpose} AND Provider={(byte)provider} ORDER BY Revision DESC;
            IF @latest<>{input.ExpectedRevision} OR @latest=2147483647
                BEGIN SELECT 2 AS [Value]; RETURN; END;
            INSERT v3.OperationalModelRoutes(Id,BranchId,Purpose,Provider,Revision,State,Model,PromptRevisionId,
                Prompt,Priority,DailyUnits,DailyRial,MonthlyRial,PerCallRial,CloudflareAccount,SlotId,LocatorId)
            VALUES(NEWID(),{branch},{(byte)purpose},{(byte)provider},@latest+1,1,{draft.Model},{draft.PromptRevisionId},
                {FixturePrompt},{draft.Priority},{draft.DailyUnits},{draft.DailyRial},{draft.MonthlyRial},{draft.PerCallRial},
                {draft.CloudflareAccount},{slot},NEWID());
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SandboxRouteWrite)rows.Single();
    }

    private async Task<DraftRow?> ReadOwnedAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelPurpose purpose,RestaurantModelProvider provider,CancellationToken ct)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now || branch==Guid.Empty ||
            !Enum.IsDefined(purpose) || !Enum.IsDefined(provider) || provider==RestaurantModelProvider.LocalOllama)return null;
        return await db.Database.SqlQuery<DraftRow>($"""
            SELECT TOP(1) r.Revision,r.Model,r.PromptRevisionId,r.Priority,r.DailyUnits,r.DailyRial,r.MonthlyRial,
                r.PerCallRial,r.CloudflareAccount,r.SlotId,r.State
            FROM v3.OperationalModelRoutes r JOIN dbo.Branches b ON b.Id=r.BranchId
            JOIN dbo.Businesses z ON z.Id=b.BusinessId JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE r.BranchId={branch} AND r.Purpose={(byte)purpose} AND r.Provider={(byte)provider} AND
                z.Type=2 AND u.Id={actor.UserId} AND u.TwoFactorEnabled=1 AND
                (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND
                b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1 ORDER BY r.Revision DESC
            """).FirstOrDefaultAsync(ct);
    }

    public async Task<OperationalPendingRevision?> ReadAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelPurpose purpose,RestaurantModelProvider provider,CancellationToken ct=default)
    {
        var row=await ReadOwnedAsync(actor,branch,purpose,provider,ct);
        return row is {State:1}?new(row.Revision,row.Model,row.PromptRevisionId,row.Priority,row.DailyUnits,
            row.DailyRial,row.MonthlyRial,row.PerCallRial):null;
    }

    public async Task<OperationalRouteRehearsal> RehearseAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelPurpose purpose,RestaurantModelProvider provider,int expected,CancellationToken ct=default)
    {
        var row=await ReadOwnedAsync(actor,branch,purpose,provider,ct);
        if(row is not {State:1})return OperationalRouteRehearsal.NotFound;
        if(row.Revision!=expected)return OperationalRouteRehearsal.Conflict;
        var draft=new RestaurantModelRouteDraft(branch,purpose,provider,row.Model,row.PromptRevisionId,row.SlotId,
            row.CloudflareAccount,row.Priority,row.DailyUnits,row.DailyRial,row.MonthlyRial,row.PerCallRial);
        if(RestaurantModelRoutingCatalog.Plan(draft) is not { } plan || row.DailyUnits<32)
            return OperationalRouteRehearsal.Incompatible;
        using var wire=new RestaurantModelFixtureHandler([new(plan.Address,200,"application/json",
            """{"choices":[{"index":0,"message":{"role":"assistant","content":"fixture"},"finish_reason":"stop"}],"usage":{"total_tokens":8}}"""u8.ToArray(),
            TimeSpan.Zero)]);
        var result=await RestaurantModelHttpRehearsal.RunAsync(wire,plan,branch,purpose,row.PromptRevisionId,
             FixturePrompt,"contract sample",8,32,TimeSpan.FromSeconds(1),ct);
        return result.State==RestaurantTextEnvelopeState.Text ? OperationalRouteRehearsal.Compatible:OperationalRouteRehearsal.Incompatible;
    }
}
