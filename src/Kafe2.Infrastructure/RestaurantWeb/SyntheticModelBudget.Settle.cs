using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed partial class SyntheticModelBudget
{
    // Unknown outcome is charged at the reserved upper bound, not released for reuse.
    public async Task<SyntheticBudgetDecision> SettleAsync(Guid branch,Guid reservation,int? measuredUnits,long? measuredRial,
        SandboxModelOutcome outcome,byte? error,CancellationToken ct=default)
    {
        RequireFixture(db);
        if(branch==Guid.Empty || reservation==Guid.Empty || measuredUnits<0 || measuredRial<0 ||
            measuredUnits.HasValue!=measuredRial.HasValue || !Enum.IsDefined(outcome) ||
            (outcome==SandboxModelOutcome.Succeeded ? error is not null : error is not (>=1 and <=8)))
            return SyntheticBudgetDecision.Invalid;
        var now=time.GetUtcNow().ToUniversalTime();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var value=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branch},@id uniqueidentifier={reservation},
                @rial bigint={measuredRial},@units int={measuredUnits},@finished datetimeoffset={now},
                @outcome tinyint={(byte)outcome},@error tinyint={error},@usedR bigint,@usedU int,@day date,
                @revision uniqueidentifier,@from datetimeoffset,@old datetimeoffset,@retention smallint,@max bigint;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches WITH(UPDLOCK,HOLDLOCK) WHERE Id=@branch)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            SELECT @usedR=a.ReservedRial,@usedU=a.ReservedUnits,@day=a.UtcDay,
                @revision=a.ProviderRevisionId,@from=COALESCE(a.DispatchClaimedUtc,a.ReservedUtc),@old=a.SettledUtc,
                @retention=r.RetentionDays,@max=r.MaxRialPerCall
                FROM v3.SandboxModelBudgetReservations a JOIN v3.ModelProviderRevisions r ON r.Id=a.ProviderRevisionId
                WHERE a.BranchId=@branch AND a.Id=@id;
            IF @revision IS NULL BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @old IS NOT NULL BEGIN SELECT 2 AS [Value]; RETURN; END;
            IF @rial>@usedR OR @units>@usedU BEGIN SELECT 3 AS [Value]; RETURN; END;
            SET @rial=COALESCE(@rial,@usedR);
            SET @units=COALESCE(@units,@usedU);
            IF @finished<@from SET @finished=@from;
            UPDATE v3.ModelUsageDays SET ReservedRial-=@usedR,ReservedUnits-=@usedU,SpentRial+=@rial,UsedUnits+=@units
                WHERE ProviderRevisionId=@revision AND UtcDay=@day;
            INSERT v3.ModelAttemptEvents(Id,ProviderRevisionId,RequestKey,UtcDay,RecordedUtc,DeleteAfterUtc,RetentionDays,
                MaxRialPerCall,Units,CostRial,Outcome,ErrorCode)
                VALUES(NEWID(),@revision,@id,@day,@from,DATEADD(day,@retention,@from),@retention,@max,@units,@rial,@outcome,@error);
            UPDATE v3.SandboxModelBudgetReservations SET SettledUtc=@finished WHERE Id=@id;
            SELECT 5 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SyntheticBudgetDecision)value.Single();
    }
}