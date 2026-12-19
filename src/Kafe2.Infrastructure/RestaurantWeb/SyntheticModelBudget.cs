using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Text.RegularExpressions;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum SyntheticBudgetDecision { Reserved=1, Duplicate, Invalid, BudgetExceeded, Settled, DispatchClaimed }
public sealed record SyntheticBudgetClaim(SyntheticBudgetDecision Decision,Guid ReservationId);

/// <summary>Pre-authorizes only fabricated model calls. Persists counters, never requests, prompts or replies.</summary>
public sealed partial class SyntheticModelBudget(KafeRestaurantWebDbContext db,TimeProvider time,TrustedModelBudget budget)
{
    internal static void RequireFixture(KafeRestaurantWebDbContext database)
    {
        if(database.Database.GetDbConnection() is not SqlConnection c)
            throw new InvalidOperationException("Synthetic model needs an isolated LocalDB.");
        var cs=new SqlConnectionStringBuilder(c.ConnectionString);
        if(!OperatingSystem.IsWindows() || !cs.IntegratedSecurity ||
            !StringComparer.OrdinalIgnoreCase.Equals(cs.DataSource,@"(localdb)\MSSQLLocalDB") ||
            !Regex.IsMatch(cs.InitialCatalog,@"\AKafe2_Demo_[a-f0-9]{12}\z") || cs.AttachDBFilename.Length!=0 ||
            cs.InitialCatalog!=Environment.GetEnvironmentVariable("KAFE2_V3_WEB_LOCALDB"))
            throw new InvalidOperationException("Synthetic model refused a database outside the selected test clone.");
    }

    public async Task<SyntheticBudgetClaim> ReserveAsync(Guid branch,byte purpose,Guid revision,Guid request,byte attempt,
        int units,long rial,CancellationToken ct=default)
    {
        RequireFixture(db);
        if(branch==Guid.Empty || revision==Guid.Empty || request==Guid.Empty || purpose is <1 or >3 ||
            attempt is <1 or >2 || units is <1 or >1_000_000_000 || rial is <0 or >1_000_000_000_000 ||
            budget.MonthlyRial is <0 or >1_000_000_000_000 || budget.MonthlyUnits is <1 or >1_000_000_000)
            return new(SyntheticBudgetDecision.Invalid,Guid.Empty);
        var now=time.GetUtcNow().ToUniversalTime();
        var day=DateOnly.FromDateTime(now.UtcDateTime);
        var month=new DateOnly(now.Year,now.Month,1);
        var next=month.AddMonths(1);
        var id=Guid.NewGuid();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var value=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @branch uniqueidentifier={branch},@revision uniqueidentifier={revision},@purpose tinyint={purpose},
                @key uniqueidentifier={request},@attempt tinyint={attempt},@units int={units},@rial bigint={rial},
                @day date={day},@month date={month},@next date={next},@now datetimeoffset={now},
                @dailyR bigint,@dailyU bigint,@perCall bigint,@provider varchar(40),@version int;
            IF NOT EXISTS(SELECT 1 FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Businesses z ON z.Id=b.BusinessId WHERE b.Id=@branch AND z.Type=2)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF EXISTS(SELECT 1 FROM v3.SandboxModelBudgetReservations
                WHERE BranchId=@branch AND Purpose=@purpose AND RequestId=@key AND AttemptNo=@attempt)
                BEGIN SELECT 2 AS [Value]; RETURN; END;
            SELECT @dailyR=DailyRialCap,@dailyU=DailyUnitCap,@perCall=MaxRialPerCall,@provider=ProviderCode,@version=Revision
                FROM v3.ModelProviderRevisions
                WHERE Id=@revision AND BranchId=@branch AND Purpose=@purpose AND SandboxOnly=1 AND SecretSlotId IS NULL AND (ProviderCode<>'ollama' OR (DailyRialCap=0 AND MaxRialPerCall=0));
            IF @dailyR IS NULL OR @version<>(SELECT MAX(Revision) FROM v3.ModelProviderRevisions
                WHERE BranchId=@branch AND Purpose=@purpose AND ProviderCode=@provider)
                BEGIN SELECT 3 AS [Value]; RETURN; END;
            IF @rial>@perCall OR @units>@dailyU OR @rial>{budget.MonthlyRial} OR @units>{budget.MonthlyUnits}
                OR EXISTS(SELECT 1 FROM v3.ModelUsageDays d JOIN v3.ModelProviderRevisions r ON r.Id=d.ProviderRevisionId
                    WHERE r.BranchId=@branch AND r.Purpose=@purpose AND r.ProviderCode=@provider AND d.UtcDay=@day
                    HAVING SUM(CONVERT(decimal(38,0),d.SpentRial)+d.ReservedRial)+@rial>@dailyR
                        OR SUM(CONVERT(decimal(38,0),d.UsedUnits)+d.ReservedUnits)+@units>@dailyU)
                OR EXISTS(SELECT 1 FROM v3.ModelUsageDays d JOIN v3.ModelProviderRevisions r ON r.Id=d.ProviderRevisionId
                WHERE r.BranchId=@branch AND r.Purpose=@purpose AND d.UtcDay>=@month AND d.UtcDay<@next
                HAVING SUM(CONVERT(decimal(38,0),d.SpentRial)+d.ReservedRial)+@rial>{budget.MonthlyRial}
                    OR SUM(CONVERT(decimal(38,0),d.UsedUnits)+d.ReservedUnits)+@units>{budget.MonthlyUnits})
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            IF NOT EXISTS(SELECT 1 FROM v3.ModelUsageDays WHERE ProviderRevisionId=@revision AND UtcDay=@day)
                INSERT v3.ModelUsageDays(ProviderRevisionId,UtcDay,DailyRialCap,DailyUnitCap,ReservedRial,SpentRial,ReservedUnits,UsedUnits)
                    VALUES(@revision,@day,@dailyR,@dailyU,0,0,0,0);
            UPDATE v3.ModelUsageDays SET ReservedRial+=@rial,ReservedUnits+=@units
                WHERE ProviderRevisionId=@revision AND UtcDay=@day;
            INSERT v3.SandboxModelBudgetReservations(Id,BranchId,Purpose,RequestId,AttemptNo,ProviderRevisionId,
                UtcDay,ReservedUtc,ReservedRial,ReservedUnits)
                VALUES({id},@branch,@purpose,@key,@attempt,@revision,@day,@now,@rial,@units);
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new((SyntheticBudgetDecision)value.Single(),value.Single()==1?id:Guid.Empty);
    }
}