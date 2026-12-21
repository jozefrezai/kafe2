using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed partial class SyntheticModelBudget
{
    // One claim per isolated reservation, including across connections and application restarts.
    public async Task<SyntheticBudgetDecision> ClaimDispatchAsync(Guid branch,byte purpose,Guid revision,
        Guid request,Guid reservation,CancellationToken ct=default)
    {
        RequireFixture(db);
        if(branch==Guid.Empty || revision==Guid.Empty || request==Guid.Empty ||
            reservation==Guid.Empty || purpose is <1 or >3)
            return SyntheticBudgetDecision.Invalid;
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var value=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branch},@revision uniqueidentifier={revision},@purpose tinyint={purpose},
                @key uniqueidentifier={request},@id uniqueidentifier={reservation},@now datetimeoffset={now};
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id=@branch AND z.Type=2)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF EXISTS (SELECT 1 FROM v3.SandboxModelBudgetReservations
                WHERE Id=@id AND BranchId=@branch AND Purpose=@purpose AND RequestId=@key AND ProviderRevisionId=@revision
                    AND (DispatchClaimedUtc IS NOT NULL OR SettledUtc IS NOT NULL))
                BEGIN SELECT 2 AS [Value]; RETURN; END;
            UPDATE a SET DispatchClaimedUtc=@now
            FROM v3.SandboxModelBudgetReservations a
            JOIN v3.ModelProviderRevisions r ON r.Id=a.ProviderRevisionId AND r.BranchId=a.BranchId AND r.Purpose=a.Purpose
            WHERE a.Id=@id AND a.BranchId=@branch AND a.Purpose=@purpose AND a.RequestId=@key AND a.ProviderRevisionId=@revision
                AND a.DispatchClaimedUtc IS NULL AND a.SettledUtc IS NULL
                AND @now>=a.ReservedUtc AND @now<=DATEADD(second,30,a.ReservedUtc)
                AND r.SandboxOnly=1 AND r.SecretSlotId IS NULL
                AND (r.ProviderCode<>'ollama' OR (r.DailyRialCap=0 AND r.MaxRialPerCall=0))
                AND NOT EXISTS (SELECT 1 FROM v3.ModelProviderRevisions n WITH(UPDLOCK,HOLDLOCK)
                    WHERE n.BranchId=r.BranchId AND n.Purpose=r.Purpose AND n.ProviderCode=r.ProviderCode AND n.Revision>r.Revision);
            SELECT CASE WHEN @@ROWCOUNT=1 THEN 6 ELSE 3 END AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SyntheticBudgetDecision)value.Single();
    }
}

