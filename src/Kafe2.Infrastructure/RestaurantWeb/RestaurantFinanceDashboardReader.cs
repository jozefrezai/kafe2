using System.Data;
using System.Globalization;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantFinanceDetailLine(Guid DocumentId,int LineNumber,DateTimeOffset OccurredUtc,string Source,
    int Kind,decimal SignedRial,string? CategoryName,string? CenterName);
public sealed record RestaurantFinanceDetail(IReadOnlyList<RestaurantFinanceDetailLine> Rows,bool Truncated);

public sealed record RestaurantReconciliationSummary(long ImportedLines,long MatchedLines,decimal UnmatchedNetRial);
public sealed record RestaurantFinanceCenter(Guid Id,string Name);
public sealed record RestaurantFinanceDashboard(int Year,int Month,bool Platform,bool CanViewPlatform,
    FinanceComparison Comparison,IReadOnlyList<FinanceCategoryAmount> Categories,RestaurantReconciliationSummary? Reconciliation,
    IReadOnlyList<RestaurantFinanceCenter> Centers,bool CentersTruncated);

/// <summary>Scoped profit and cash move separately from end-of-period liabilities. No bank identifiers or transactions leave the read model.</summary>
public sealed class RestaurantFinanceDashboardReader(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    private sealed record Scope(string TimeZoneId,bool CanViewPlatform);
    public async Task<RestaurantFinanceDashboard?> ReadAsync(OrganizationSessionPrincipal? principal,Guid branch,
        bool platform,int? year,int? month,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(principal is null||principal.UserId==Guid.Empty||principal.ExpiresUtc<=now||branch==Guid.Empty||
            year.HasValue!=month.HasValue||year is <1301 or >1599||month is <1 or >12)return null;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        var access=await db.Database.SqlQuery<Scope>($"""
            SELECT c.TimeZoneId,CONVERT(bit,MAX(CASE WHEN s.BranchId IS NULL AND s.CityId IS NULL THEN 1 ELSE 0 END)) CanViewPlatform
            FROM dbo.Branches b JOIN dbo.Cities c ON c.Id=b.CityId JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id={principal.UserId} JOIN dbo.ScopedRoleAssignments s ON s.UserId=u.Id
            JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId AND p.PermissionKey='Reports.Branch'
            WHERE b.Id={branch} AND z.Type=2 AND u.TwoFactorEnabled=1 AND
              (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND
              ((s.BranchId IS NULL AND s.CityId IS NULL) OR s.BranchId=b.Id OR (s.BranchId IS NULL AND s.CityId=b.CityId))
            GROUP BY c.TimeZoneId
            """).SingleOrDefaultAsync(ct);
        if(access is null || platform&&!access.CanViewPlatform ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(platform?"Asia/Tehran":access.TimeZoneId,out var zone))return null;
        var local=TimeZoneInfo.ConvertTime(now,zone).DateTime;
        var calendar=new PersianCalendar();
        var y=year??calendar.GetYear(local);
        var m=month??calendar.GetMonth(local);
        var scope=platform?new FinanceScope(FinanceScopeKind.Platform):new FinanceScope(FinanceScopeKind.Branch,branch);
        var comparison=await new RestaurantFinanceComparisonReader(db,zone)
            .ComparePersianMonthAsync(y,m,scope,ct);
        var categories=await new RestaurantFinanceCategoryReader(db,clock)
            .ReadAsync(principal,comparison.StartsUtc,comparison.EndsUtc,scope,ct);
        if(categories.Status!=FinanceCategoryReadStatus.Allowed)return null;
        RestaurantReconciliationSummary? reconciliation=null;
        if(platform)
        {
            reconciliation=await db.Database.SqlQuery<RestaurantReconciliationSummary>($"""
                SELECT COUNT_BIG(*) ImportedLines,COUNT_BIG(x.BankLineId) MatchedLines,
                    CONVERT(decimal(28,0),COALESCE(SUM(CASE WHEN x.BankLineId IS NULL
                        THEN CONVERT(decimal(38,0),b.AmountRialSigned) END),0)) UnmatchedNetRial
                FROM v3.FinanceBankLines b LEFT JOIN v3.FinanceBankMatches x ON x.BankLineId=b.Id
                WHERE b.BookedUtc>={comparison.StartsUtc} AND b.BookedUtc<{comparison.EndsUtc}
                """).SingleAsync(ct);
        }
        var centers=await db.Database.SqlQuery<RestaurantFinanceCenter>($"""
            SELECT TOP (501) Id,Name FROM v3.FinanceCostCenters
            WHERE {platform}=1 OR BranchId={branch} ORDER BY Name,Code
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(y,m,platform,access.CanViewPlatform,comparison,categories.Categories,reconciliation,
            centers.Take(500).ToArray(),centers.Count>500);
    }

    public async Task<RestaurantFinanceDetail?> ReadDetailsAsync(OrganizationSessionPrincipal? principal,Guid branch,
        bool platform,int year,int month,Guid? center,CancellationToken ct=default)
    {
        if(center==Guid.Empty)return null;
        var report=await ReadAsync(principal,branch,platform,year,month,ct);
        if(report is null||principal is null)return null;
        var now=clock.GetUtcNow();
        var starts=report.Comparison.StartsUtc;
        var ends=report.Comparison.EndsUtc;
        var rows=await db.Database.SqlQuery<RestaurantFinanceDetailLine>($"""
            WITH Authorized AS (
              SELECT CONVERT(bit,CASE WHEN EXISTS(
                SELECT 1 FROM dbo.AspNetUsers u
                JOIN dbo.ScopedRoleAssignments s ON s.UserId=u.Id
                JOIN dbo.RolePermissions rp ON rp.RoleId=s.RoleId AND rp.PermissionKey=N'Reports.Branch'
                JOIN dbo.Branches b ON b.Id={branch}
                WHERE u.Id={principal.UserId} AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                    AND ((s.BranchId IS NULL AND s.CityId IS NULL) OR ({platform}=0 AND
                        (s.BranchId=b.Id OR (s.BranchId IS NULL AND s.CityId=b.CityId))))
              ) THEN 1 ELSE 0 END) Allowed
            ), Movements AS (
              SELECT d.Id DocumentId,l.LineNumber,d.CreatedUtc OccurredUtc,'ledger' Source,
                CASE WHEN a.Kind=6 THEN 1 WHEN a.Kind=7 THEN 2 ELSE 3 END Kind,
                CONVERT(decimal(28,0),CASE WHEN (a.Kind=6 AND l.Side=2) OR (a.Kind IN(7,2) AND l.Side=1)
                    THEN l.AmountRial ELSE -l.AmountRial END) SignedRial,
                category.Name CategoryName,c.Name CenterName,c.Id CenterId,COALESCE(a.BranchId,p.BranchId,c.BranchId) BranchId
              FROM dbo.LedgerEntries l JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(2,6,7)
              JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
              LEFT JOIN dbo.Purchases p ON p.Id=d.PurchaseId
              LEFT JOIN v3.FinanceLedgerClassifications f ON f.DocumentId=l.DocumentId AND f.LineNumber=l.LineNumber
              LEFT JOIN v3.FinanceCostCenters c ON c.Id=f.CostCenterId
              LEFT JOIN v3.FinanceCategories category ON category.Id=f.CategoryId
              WHERE d.CreatedUtc>={starts} AND d.CreatedUtc<{ends}
              UNION ALL
              SELECT m.Id,1,m.OccurredUtc,'manual',CONVERT(int,m.CategoryKind),CONVERT(decimal(28,0),m.AmountRial),
                category.Name,c.Name,c.Id,c.BranchId
              FROM v3.FinanceManualItems m JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
              JOIN v3.FinanceCategories category ON category.Id=m.CategoryId
              WHERE m.State=2 AND m.OccurredUtc>={starts} AND m.OccurredUtc<{ends}
                AND NOT EXISTS(SELECT 1 FROM v3.FinanceLedgerClassifications f WHERE f.ManualItemId=m.Id)
            )
            SELECT TOP (81) m.DocumentId,m.LineNumber,m.OccurredUtc,m.Source,m.Kind,m.SignedRial,m.CategoryName,m.CenterName
            FROM Movements m CROSS JOIN Authorized x
            WHERE x.Allowed=1 AND ({platform}=1 OR m.BranchId={branch}) AND ({center} IS NULL OR m.CenterId={center})
            ORDER BY m.OccurredUtc DESC,m.DocumentId,m.LineNumber
            """).ToListAsync(ct);
        return new(rows.Take(80).ToArray(),rows.Count>80);
    }

}
