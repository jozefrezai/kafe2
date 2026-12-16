using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum SandboxRouteWrite { Saved=1, Conflict, Forbidden, Invalid }
public sealed record SandboxRouteVersion(int Revision,string Model,byte Priority,long DailyUnits,Guid PromptRevisionId);

/// <summary>Owner settings for the synthetic local adapter only; no remote credentials or transport.</summary>
public sealed class SandboxRestaurantRouteSettings(KafeRestaurantWebDbContext db, TimeProvider clock)
{
    public async Task<SandboxRouteWrite> SaveAsync(OrganizationSessionPrincipal? actor,int expected,
        RestaurantModelRouteDraft draft,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now) return SandboxRouteWrite.Forbidden;
        if(expected<0 || draft.Provider!=RestaurantModelProvider.LocalOllama ||
           RestaurantModelRoutingCatalog.Plan(draft) is null || draft.Model.Contains('@'))
            return SandboxRouteWrite.Invalid;
        var purpose=(byte)draft.Purpose;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var rows=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={draft.BranchId}, @actor uniqueidentifier={actor.UserId},
                @purpose tinyint={purpose}, @prompt uniqueidentifier={draft.PromptRevisionId}, @latest int=0;
            IF NOT EXISTS (SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z WITH(HOLDLOCK) ON z.Id=b.BusinessId
                JOIN dbo.AspNetUsers u WITH(HOLDLOCK) ON z.OwnerId=u.Id
                WHERE b.Id=@branch AND z.Type=2 AND u.Id=@actor AND u.TwoFactorEnabled=1
                    AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                    AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF NOT EXISTS (SELECT 1 FROM v3.ModelPromptVersions WITH(HOLDLOCK) WHERE Purpose=@purpose AND Id=@prompt)
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            SELECT TOP(1) @latest=Revision FROM v3.ModelProviderRevisions
                WHERE BranchId=@branch AND Purpose=@purpose AND ProviderCode='ollama' ORDER BY Revision DESC;
            IF @latest<>{expected} OR @latest=2147483647 BEGIN SELECT 2 AS [Value]; RETURN; END;
            INSERT v3.ModelProviderRevisions(Id,BranchId,Purpose,ProviderCode,ModelCode,Revision,Priority,PromptVersionId,
                SecretSlotId,DailyRialCap,DailyUnitCap,MaxRialPerCall,RetentionDays,SandboxOnly)
                VALUES({Guid.NewGuid()},@branch,@purpose,'ollama',{draft.Model},@latest+1,{draft.Priority},@prompt,
                    NULL,0,{draft.DailyUnits},0,30,1);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SandboxRouteWrite)rows.Single();
    }

    public async Task<SandboxRouteVersion?> ReadAsync(OrganizationSessionPrincipal? actor,Guid branch,
        RestaurantModelPurpose purpose,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(actor is null || actor.UserId==Guid.Empty || actor.ExpiresUtc<=now || branch==Guid.Empty || !Enum.IsDefined(purpose))
            return null;
        return await db.Database.SqlQuery<SandboxRouteVersion>($"""
            SELECT TOP(1) r.Revision,r.ModelCode AS Model,r.Priority,r.DailyUnitCap AS DailyUnits,r.PromptVersionId AS PromptRevisionId
            FROM v3.ModelProviderRevisions r
            JOIN dbo.Branches b ON b.Id=r.BranchId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id=z.OwnerId
            WHERE r.BranchId={branch} AND r.Purpose={(byte)purpose} AND r.ProviderCode='ollama'
                AND r.Revision=(SELECT MAX(latest.Revision) FROM v3.ModelProviderRevisions latest
                    WHERE latest.BranchId=r.BranchId AND latest.Purpose=r.Purpose AND latest.ProviderCode=r.ProviderCode)
                AND r.SandboxOnly=1 AND r.SecretSlotId IS NULL AND r.DailyRialCap=0 AND r.MaxRialPerCall=0
                AND z.Type=2 AND u.Id={actor.UserId} AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                AND b.BusinessReview=1 AND b.OwnerAcceptance=1 AND b.MapReview=1
            ORDER BY r.Revision DESC
            """).FirstOrDefaultAsync(ct);
    }
}
