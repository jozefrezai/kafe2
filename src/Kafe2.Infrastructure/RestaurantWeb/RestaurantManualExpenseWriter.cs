using System.Data;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum ManualExpenseResult { Recorded=1, Replayed, Forbidden, Invalid, NoOpenPeriod, Conflict }
public sealed record ManualExpenseInput(Guid RequestKey,Guid Category,Guid CostCenter,DateTime LocalOccurrence,long Rial);

/// <summary>Records only a pending expense. Does not approve, book a ledger entry, debit a balance, or pay.</summary>
public sealed class RestaurantManualExpenseWriter(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    public const string PermissionKey="Finance.Expenses.Record";
    private sealed record Scope(string TimeZoneId);

    public async Task<ManualExpenseResult> RecordAsync(OrganizationSessionPrincipal? principal,Guid branch,
        ManualExpenseInput input,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(input);
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow().ToUniversalTime();
        if(principal is null || principal.UserId==Guid.Empty || principal.ExpiresUtc<=now || branch==Guid.Empty)
            return ManualExpenseResult.Forbidden;
        if(input.RequestKey==Guid.Empty || input.Category==Guid.Empty || input.CostCenter==Guid.Empty ||
            input.Rial is <1 or >1_000_000_000_000 || input.LocalOccurrence.Kind!=DateTimeKind.Unspecified ||
            input.LocalOccurrence.Year<2000 || input.LocalOccurrence.Year>9998 ||
            input.LocalOccurrence.Ticks%TimeSpan.TicksPerMinute!=0) return ManualExpenseResult.Invalid;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var scope=await db.Database.SqlQuery<Scope>($"""
            SELECT c.TimeZoneId FROM dbo.Branches b WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.Cities c ON c.Id=b.CityId JOIN dbo.Businesses z ON z.Id=b.BusinessId
                JOIN dbo.AspNetUsers u ON u.Id={principal.UserId}
            WHERE b.Id={branch} AND z.Type=2 AND u.TwoFactorEnabled=1 AND
                (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND EXISTS(
                    SELECT 1 FROM dbo.ScopedRoleAssignments s JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                    WHERE s.UserId=u.Id AND p.PermissionKey={PermissionKey} AND
                        ((s.BranchId IS NULL AND s.CityId IS NULL) OR s.BranchId=b.Id OR s.CityId=b.CityId))
            """).SingleOrDefaultAsync(ct);
        if(scope is null) return ManualExpenseResult.Forbidden;
        if(!TimeZoneInfo.TryFindSystemTimeZoneById(scope.TimeZoneId,out var zone) ||
            zone.IsInvalidTime(input.LocalOccurrence)||zone.IsAmbiguousTime(input.LocalOccurrence))
            return ManualExpenseResult.Invalid;
        var occurrence=new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(input.LocalOccurrence,zone));
        if(occurrence>now)return ManualExpenseResult.Invalid;
        var id=Guid.NewGuid();
        var result=await db.Database.SqlQuery<int>($"""
            SET NOCOUNT ON;
            DECLARE @period uniqueidentifier=NULL;
            IF EXISTS (SELECT 1 FROM v3.FinanceManualItems WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={input.RequestKey})
            BEGIN
                SELECT CASE WHEN EXISTS(
                    SELECT 1 FROM v3.FinanceManualItems m
                    JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
                    WHERE m.RequestId={input.RequestKey} AND m.RecordedBy={principal.UserId}
                      AND m.CategoryId={input.Category} AND m.CategoryKind=2 AND m.CostCenterId={input.CostCenter}
                      AND c.BranchId={branch} AND m.OccurredUtc={occurrence} AND m.AmountRial={input.Rial}
                ) THEN 2 ELSE 6 END AS [Value];
                RETURN;
            END;
            IF NOT EXISTS(SELECT 1 FROM v3.FinanceCategories WHERE Id={input.Category} AND Kind=2) OR
                NOT EXISTS(SELECT 1 FROM v3.FinanceCostCenters WHERE Id={input.CostCenter} AND BranchId={branch})
                BEGIN SELECT 4 AS [Value]; RETURN; END;
            SELECT @period=Id FROM v3.FinancePeriods WITH(HOLDLOCK)
                WHERE Closed=0 AND StartsUtc<={occurrence} AND EndsUtc>{occurrence};
            IF @period IS NULL BEGIN SELECT 5 AS [Value]; RETURN; END;
            INSERT v3.FinanceManualItems(Id,RequestId,PeriodId,CategoryId,CategoryKind,CostCenterId,
                RecordedBy,OccurredUtc,AmountRial,State)
                VALUES({id},{input.RequestKey},@period,{input.Category},2,{input.CostCenter},
                    {principal.UserId},{occurrence},{input.Rial},1);
            INSERT dbo.AuditRecords(Id,ActorId,BranchId,CorrelationId,Action,TargetKind,TargetId,RecordedUtc)
                VALUES(NEWID(),{principal.UserId},{branch},{input.RequestKey},'ManualExpenseRecorded','FinanceManualItem',{id},{now});
            SELECT 1 AS [Value];
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return (ManualExpenseResult)result.Single();
    }
}
