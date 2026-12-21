using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantExpenseOption(Guid Id,string Name);
public sealed record RestaurantExpenseLine(string Source,string Category,string CostCenter,DateTimeOffset OccurredAt,
    long SignedRial,string Status,Guid? ReviewItem);
public sealed record RestaurantExpenseWorkspace(bool CanRecord,string TimeZoneId,RestaurantExpenseOption[] Categories,
    RestaurantExpenseOption[] CostCenters,RestaurantExpenseLine[] Recent);

/// <summary>Latest scoped expenses; recent list is not a total or an accounting statement.</summary>
public sealed class RestaurantExpenseWorkspaceReader(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    private sealed record Scope(string TimeZoneId,bool CanRecord,bool CanReport,bool CanReview);
    public async Task<RestaurantExpenseWorkspace?> ReadAsync(OrganizationSessionPrincipal? principal,Guid branch,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(principal is null||principal.UserId==Guid.Empty||principal.ExpiresUtc<=now||branch==Guid.Empty)return null;
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var scope=await db.Database.SqlQuery<Scope>($"""
            SELECT c.TimeZoneId,
                CONVERT(bit,MAX(CASE WHEN p.PermissionKey={RestaurantManualExpenseWriter.PermissionKey} THEN 1 ELSE 0 END)) CanRecord,
                CONVERT(bit,MAX(CASE WHEN p.PermissionKey='Reports.Branch' THEN 1 ELSE 0 END)) CanReport,
                CONVERT(bit,MAX(CASE WHEN p.PermissionKey={RestaurantManualExpenseReviewer.PermissionKey} THEN 1 ELSE 0 END)) CanReview
            FROM dbo.Branches b JOIN dbo.Cities c ON c.Id=b.CityId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id={principal.UserId}
            JOIN dbo.ScopedRoleAssignments s ON s.UserId=u.Id
            JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
            WHERE b.Id={branch} AND z.Type=2 AND u.TwoFactorEnabled=1 AND
              (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND
              ((s.BranchId IS NULL AND s.CityId IS NULL) OR s.BranchId=b.Id OR s.CityId=b.CityId)
            GROUP BY c.TimeZoneId
            """).SingleOrDefaultAsync(ct);
        if(scope is null||(!scope.CanRecord&&!scope.CanReport)||!TimeZoneInfo.TryFindSystemTimeZoneById(scope.TimeZoneId,out var zone))
            return null;
        var categories=scope.CanRecord?await db.Database.SqlQuery<RestaurantExpenseOption>($"""
            SELECT TOP(80) Id,Name FROM v3.FinanceCategories WHERE Kind=2 ORDER BY Code,Id
            """).ToListAsync(ct):[];
        var centers=scope.CanRecord?await db.Database.SqlQuery<RestaurantExpenseOption>($"""
            SELECT TOP(80) Id,Name FROM v3.FinanceCostCenters WHERE BranchId={branch} ORDER BY Code,Id
            """).ToListAsync(ct):[];
        var data=await db.Database.SqlQuery<RestaurantExpenseLine>($"""
            SELECT TOP(40) Source,Category,CostCenter,OccurredUtc AS OccurredAt,SignedRial,Status,ReviewItem FROM (
                SELECT 'manual' AS Source,k.Name AS Category,c.Name AS CostCenter,m.OccurredUtc,
                    m.AmountRial AS SignedRial, CASE m.State WHEN 1 THEN 'pending' WHEN 2 THEN 'approved' ELSE 'rejected' END Status,
                    CASE WHEN {scope.CanReview}=1 AND m.RecordedBy<>{principal.UserId} AND m.State=1
                        AND p.Closed=0 THEN m.Id END ReviewItem,
                    m.Id AS SortId,0 AS SortLine
                FROM v3.FinanceManualItems m JOIN v3.FinanceCategories k ON k.Id=m.CategoryId
                JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
                JOIN v3.FinancePeriods p ON p.Id=m.PeriodId
                WHERE c.BranchId={branch} AND m.CategoryKind=2 AND
                  ({scope.CanReport}=1 OR m.RecordedBy={principal.UserId}) AND
                  NOT EXISTS(SELECT 1 FROM v3.FinanceLedgerClassifications f WHERE f.ManualItemId=m.Id)
                UNION ALL
                SELECT 'automatic' AS Source,COALESCE(k.Name,N'دسته‌بندی نشده') AS Category,
                    COALESCE(c.Name,N'بدون مرکز هزینه') AS CostCenter,d.CreatedUtc,
                    CASE WHEN l.Side=1 THEN l.AmountRial ELSE -l.AmountRial END,'posted',CAST(NULL AS uniqueidentifier),d.Id,l.LineNumber
                FROM dbo.LedgerEntries l JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind=7
                LEFT JOIN dbo.Purchases p ON p.Id=d.PurchaseId
                LEFT JOIN v3.FinanceLedgerClassifications f ON f.DocumentId=l.DocumentId AND f.LineNumber=l.LineNumber
                LEFT JOIN v3.FinanceCategories k ON k.Id=f.CategoryId AND k.Kind=2
                LEFT JOIN v3.FinanceCostCenters c ON c.Id=f.CostCenterId AND c.BranchId={branch}
                WHERE {scope.CanReport}=1 AND COALESCE(a.BranchId,p.BranchId)={branch} AND
                    (p.BranchId IS NULL OR p.BranchId={branch})
            ) x ORDER BY OccurredUtc DESC,SortId,SortLine
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(scope.CanRecord,zone.Id,categories.ToArray(),centers.ToArray(),
            data.Select(line=>line with{OccurredAt=TimeZoneInfo.ConvertTime(line.OccurredAt,zone)}).ToArray());
    }
}
