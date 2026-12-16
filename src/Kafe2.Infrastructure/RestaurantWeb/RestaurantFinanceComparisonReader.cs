using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum FinanceScopeKind { Platform=0, City=1, Branch=2 }
public sealed record FinanceScope(FinanceScopeKind Kind, Guid? EntityId=null);
public sealed record FinanceRangeAmount(decimal IncomeRial, decimal ExpenseRial, decimal BankInRial, decimal BankOutRial,
    decimal? WalletLiabilityRial, decimal? BranchLiabilityRial, decimal? OrderPrepaymentLiabilityRial)
{
    public decimal ProfitRial=>IncomeRial-ExpenseRial;
    public decimal BankNetRial=>BankInRial-BankOutRial;
}

public sealed record FinanceComparison(DateTimeOffset StartsUtc, DateTimeOffset EndsUtc,
    DateTimeOffset PriorStartsUtc, FinanceRangeAmount Current, FinanceRangeAmount Previous);

/// <summary>Internal read-only reporting. Caller authorizes the role and scope; authorization is not inferred from filters.</summary>
public sealed class RestaurantFinanceComparisonReader(KafeRestaurantWebDbContext db, TimeZoneInfo reportingZone)
{
    public Task<FinanceComparison> CompareDayAsync(DateOnly localDay, FinanceScope scope, CancellationToken ct=default)
        => CompareAsync(localDay.AddDays(-1),localDay,localDay.AddDays(1),scope,ct);

    public Task<FinanceComparison> ComparePersianMonthAsync(int year,int month,FinanceScope scope,CancellationToken ct=default)
    {
        if(year is <1301 or >1599) throw new ArgumentOutOfRangeException(nameof(year));
        if(month is <1 or >12) throw new ArgumentOutOfRangeException(nameof(month));
        var cal=new PersianCalendar();
        DateOnly First(int y,int m)=>DateOnly.FromDateTime(cal.ToDateTime(y,m,1,0,0,0,0));
        var previous=month==1 ? First(year-1,12) : First(year,month-1);
        var next=month==12 ? First(year+1,1) : First(year,month+1);
        return CompareAsync(previous,First(year,month),next,scope,ct);
    }


    public Task<FinanceComparison> ComparePersianYearAsync(int year, FinanceScope scope, CancellationToken ct=default)
    {
        if(year is <1301 or >1599) throw new ArgumentOutOfRangeException(nameof(year));
        var cal=new PersianCalendar();
        DateOnly NewYear(int y)=>DateOnly.FromDateTime(cal.ToDateTime(y,1,1,0,0,0,0));
        return CompareAsync(NewYear(year-1),NewYear(year),NewYear(year+1),scope,ct);
    }

    private async Task<FinanceComparison> CompareAsync(DateOnly previous,DateOnly from, DateOnly to, FinanceScope scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if(!Enum.IsDefined(scope.Kind) || (scope.Kind==FinanceScopeKind.Platform && scope.EntityId is not null) ||
            (scope.Kind!=FinanceScopeKind.Platform && (scope.EntityId is null || scope.EntityId==Guid.Empty)))
            throw new ArgumentOutOfRangeException(nameof(scope));
        DateTimeOffset ToUtc(DateOnly day)=>new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue),reportingZone));
        var p=ToUtc(previous);var f=ToUtc(from);var t=ToUtc(to);
        var selector=(int)scope.Kind;var key=scope.EntityId ?? Guid.Empty;

        var rows=await db.Database.SqlQuery<RangeRow>($"""
            WITH Bounds AS (
                SELECT CAST(0 AS int) RowNo,{p} StartUtc,{f} EndUtc
                UNION ALL SELECT CAST(1 AS int),{f},{t}
            ),
            Movement AS (
                SELECT d.CreatedUtc OccurredUtc,COALESCE(a.BranchId,o.BranchId,c.BranchId) BranchId,
                    a.Kind EntryKind,l.Side,CONVERT(decimal(38,0),l.AmountRial) Amount
                FROM dbo.LedgerEntries l
                JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
                LEFT JOIN dbo.Purchases o ON o.Id=d.PurchaseId
                LEFT JOIN v3.FinanceLedgerClassifications f ON f.DocumentId=l.DocumentId AND f.LineNumber=l.LineNumber
                LEFT JOIN v3.FinanceCostCenters c ON c.Id=f.CostCenterId
                WHERE a.Kind IN(2,6,7) AND d.CreatedUtc>={p} AND d.CreatedUtc<{t}
                UNION ALL
                SELECT m.OccurredUtc,c.BranchId,CASE WHEN m.CategoryKind=1 THEN 6 ELSE 7 END,
                    CASE WHEN m.CategoryKind=1 THEN 2 ELSE 1 END,CONVERT(decimal(38,0),m.AmountRial)
                FROM v3.FinanceManualItems m JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
                WHERE m.State=2 AND m.OccurredUtc>={p} AND m.OccurredUtc<{t}
                  AND NOT EXISTS(SELECT 1 FROM v3.FinanceLedgerClassifications f WHERE f.ManualItemId=m.Id)
            ),
            Eligible AS (
                SELECT m.* FROM Movement m LEFT JOIN dbo.Branches b ON b.Id=m.BranchId
                WHERE {selector}=0 OR ({selector}=1 AND b.CityId={key}) OR ({selector}=2 AND m.BranchId={key})
            ),
            PeriodMovement AS (
                SELECT b.RowNo,
                    SUM(CASE WHEN m.EntryKind=6 THEN CASE WHEN m.Side=2 THEN m.Amount ELSE -m.Amount END ELSE 0 END) IncomeRial,
                    SUM(CASE WHEN m.EntryKind=7 THEN CASE WHEN m.Side=1 THEN m.Amount ELSE -m.Amount END ELSE 0 END) ExpenseRial,
                    SUM(CASE WHEN m.EntryKind=2 AND m.Side=1 THEN m.Amount ELSE 0 END) BankInRial,
                    SUM(CASE WHEN m.EntryKind=2 AND m.Side=2 THEN m.Amount ELSE 0 END) BankOutRial
                FROM Bounds b LEFT JOIN Eligible m ON m.OccurredUtc>=b.StartUtc AND m.OccurredUtc<b.EndUtc
                GROUP BY b.RowNo
            ),
            Liability AS (
                SELECT b.RowNo,a.Kind,
                  SUM(CONVERT(decimal(38,0),CASE WHEN l.Side=2 THEN l.AmountRial ELSE -l.AmountRial END)) BalanceRial
                FROM Bounds b JOIN dbo.LedgerDocuments d ON d.CreatedUtc<b.EndUtc
                JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
                WHERE {selector}=0 AND a.Kind IN(3,5,8)
                GROUP BY b.RowNo,a.Kind
            )
            SELECT m.RowNo,CONVERT(decimal(28,0),m.IncomeRial) IncomeRial,CONVERT(decimal(28,0),m.ExpenseRial) ExpenseRial,
                   CONVERT(decimal(28,0),m.BankInRial) BankInRial,CONVERT(decimal(28,0),m.BankOutRial) BankOutRial,
                   CASE WHEN {selector}=0 THEN CONVERT(decimal(28,0),COALESCE(w.BalanceRial,0)) END WalletLiabilityRial,
                   CASE WHEN {selector}=0 THEN CONVERT(decimal(28,0),COALESCE(c.BalanceRial,0)) END BranchLiabilityRial,
                   CASE WHEN {selector}=0 THEN CONVERT(decimal(28,0),COALESCE(o.BalanceRial,0)) END OrderPrepaymentLiabilityRial
            FROM PeriodMovement m LEFT JOIN Liability w ON w.RowNo=m.RowNo AND w.Kind=3
            LEFT JOIN Liability c ON c.RowNo=m.RowNo AND c.Kind=5
            LEFT JOIN Liability o ON o.RowNo=m.RowNo AND o.Kind=8
            """).ToListAsync(ct);
        return new(f,t,p,rows.Single(x=>x.RowNo==1).Total(),rows.Single(x=>x.RowNo==0).Total());
    }

    private sealed record RangeRow(int RowNo,decimal IncomeRial,decimal ExpenseRial,decimal BankInRial,decimal BankOutRial,
        decimal? WalletLiabilityRial,decimal? BranchLiabilityRial,decimal? OrderPrepaymentLiabilityRial)
    {
        public FinanceRangeAmount Total()=>new(IncomeRial,ExpenseRial,BankInRial,BankOutRial,WalletLiabilityRial,
            BranchLiabilityRial,OrderPrepaymentLiabilityRial);
    }
}

