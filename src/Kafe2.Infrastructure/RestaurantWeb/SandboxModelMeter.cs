using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum SandboxModelMeterStatus { Recorded=1, Replayed, Changed, UnknownProvider, BudgetExceeded, Invalid }
public enum SandboxModelOutcome : byte { Succeeded=1, Unavailable, InvalidOutput, Rejected }
public sealed record SandboxModelAttempt(Guid RequestId,int Units,long SimulatedRial,SandboxModelOutcome Outcome,byte? ErrorCode);
public sealed record TrustedModelBudget(long MonthlyRial,long MonthlyUnits);

/// <summary>Accounts for synthetic outcomes only. No credentials, user text, model output or network traffic enter this service.</summary>
public sealed class SandboxModelMeter(KafeRestaurantWebDbContext db, TimeProvider time, TrustedModelBudget budget)
{
    public async Task<SandboxModelMeterStatus> RecordAsync(Guid branch,byte purpose,Guid revision,SandboxModelAttempt attempt,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if(budget.MonthlyRial is <0 or >1_000_000_000_000 || budget.MonthlyUnits is <1 or >1_000_000_000)
            throw new InvalidOperationException("Set a trusted monthly model budget.");
        if(db.Database.GetDbConnection() is not SqlConnection connection)
            throw new InvalidOperationException("Synthetic model meter requires isolated SQL Server LocalDB.");
        var cs=new SqlConnectionStringBuilder(connection.ConnectionString);
        if(!cs.IntegratedSecurity || !StringComparer.OrdinalIgnoreCase.Equals(cs.DataSource,@"(localdb)\MSSQLLocalDB")
            || !Regex.IsMatch(cs.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z") || cs.AttachDBFilename.Length!=0)
            throw new InvalidOperationException("Synthetic model meter refuses non-fixture databases.");
        if(branch==Guid.Empty || revision==Guid.Empty || purpose is <1 or >3 || attempt.RequestId==Guid.Empty || attempt.Units<0 ||
            attempt.SimulatedRial<0 || !Enum.IsDefined(attempt.Outcome) ||
            (attempt.Outcome==SandboxModelOutcome.Succeeded ? attempt.ErrorCode is not null : attempt.ErrorCode is not (>=1 and <=8)))
            return SandboxModelMeterStatus.Invalid;
        var now=time.GetUtcNow().ToUniversalTime();
        var month=new DateOnly(now.Year,now.Month,1);
        var until=month.AddMonths(1);
        var day=DateOnly.FromDateTime(now.UtcDateTime);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var r=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branch},@revision uniqueidentifier={revision},@purpose tinyint={purpose},
                @key uniqueidentifier={attempt.RequestId},@units int={attempt.Units},@amount bigint={attempt.SimulatedRial},
                @today date={day},@month date={month},@until date={until},@now datetimeoffset={now},
                @outcome tinyint={(byte)attempt.Outcome},@error tinyint={attempt.ErrorCode},
                @capR bigint,@capU bigint,@perCall bigint,@retention smallint,@provider varchar(40),@version int;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id=@branch AND z.Type=2)
                BEGIN SELECT 4 AS [Value]; RETURN; END;

            SELECT @capR=DailyRialCap,@capU=DailyUnitCap,@perCall=MaxRialPerCall,@retention=RetentionDays,@provider=ProviderCode,@version=Revision
                FROM v3.ModelProviderRevisions WITH(UPDLOCK,HOLDLOCK)
                WHERE Id=@revision AND BranchId=@branch AND Purpose=@purpose AND SandboxOnly=1 AND SecretSlotId IS NULL AND (ProviderCode<>'ollama' OR (DailyRialCap=0 AND MaxRialPerCall=0));
            IF @capU IS NULL BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.ModelAttemptEvents e JOIN v3.ModelProviderRevisions v ON v.Id=e.ProviderRevisionId
                WHERE v.BranchId=@branch AND v.Purpose=@purpose AND e.RequestKey=@key)
                BEGIN
                    SELECT CASE WHEN COUNT(*)=1 AND MAX(CASE WHEN e.ProviderRevisionId=@revision AND e.Units=@units
                         AND e.CostRial=@amount AND e.Outcome=@outcome AND ISNULL(e.ErrorCode,0)=ISNULL(@error,0)
                         THEN 1 ELSE 0 END)=1 THEN 2 ELSE 3 END AS [Value]
                    FROM v3.ModelAttemptEvents e JOIN v3.ModelProviderRevisions v ON v.Id=e.ProviderRevisionId
                    WHERE v.BranchId=@branch AND v.Purpose=@purpose AND e.RequestKey=@key;
                    RETURN;
                END;
            IF @amount>@perCall OR @units>@capU BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF @version<>(SELECT MAX(Revision) FROM v3.ModelProviderRevisions
                WHERE BranchId=@branch AND Purpose=@purpose AND ProviderCode=@provider)
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.ModelUsageDays d JOIN v3.ModelProviderRevisions v ON v.Id=d.ProviderRevisionId
                WHERE v.BranchId=@branch AND v.Purpose=@purpose AND v.ProviderCode=@provider AND d.UtcDay=@today
                HAVING SUM(CONVERT(decimal(38,0),d.SpentRial)+d.ReservedRial)+@amount>@capR
                    OR SUM(CONVERT(decimal(38,0),d.UsedUnits)+d.ReservedUnits)+@units>@capU)
                BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.ModelUsageDays d JOIN v3.ModelProviderRevisions v ON v.Id=d.ProviderRevisionId
                WHERE v.BranchId=@branch AND v.Purpose=@purpose AND d.UtcDay>=@month AND d.UtcDay<@until
                HAVING SUM(CONVERT(decimal(38,0),d.SpentRial)+d.ReservedRial)+@amount>{budget.MonthlyRial}
                    OR SUM(CONVERT(decimal(38,0),d.UsedUnits)+d.ReservedUnits)+@units>{budget.MonthlyUnits})
                OR @amount>{budget.MonthlyRial} OR @units>{budget.MonthlyUnits}
                BEGIN SELECT 5 AS [Value]; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM v3.ModelUsageDays WHERE ProviderRevisionId=@revision AND UtcDay=@today)
                INSERT v3.ModelUsageDays(ProviderRevisionId,UtcDay,DailyRialCap,DailyUnitCap,ReservedRial,SpentRial,ReservedUnits,UsedUnits)
                VALUES(@revision,@today,@capR,@capU,0,0,0,0);
            UPDATE v3.ModelUsageDays SET SpentRial=SpentRial+@amount,UsedUnits=UsedUnits+@units
                WHERE ProviderRevisionId=@revision AND UtcDay=@today;
            INSERT v3.ModelAttemptEvents(Id,ProviderRevisionId,RequestKey,UtcDay,RecordedUtc,DeleteAfterUtc,RetentionDays,MaxRialPerCall,Units,CostRial,Outcome,ErrorCode)
                VALUES({Guid.NewGuid()},@revision,@key,@today,@now,DATEADD(day,@retention,@now),@retention,@perCall,@units,@amount,@outcome,@error);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (SandboxModelMeterStatus)r.Single();
    }
}

