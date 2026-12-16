using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantFinanceTotals(
    decimal IncomeRial, decimal ExpenseRial, decimal BankInRial, decimal BankOutRial,
    decimal WalletLiabilityRial, decimal BranchLiabilityRial, decimal OrderPrepaymentLiabilityRial)
{
    public decimal ProfitRial => IncomeRial-ExpenseRial;
    public decimal BankNetRial => BankInRial-BankOutRial;
}

public static class RestaurantBreakEven
{
    // Fixed costs and the variable cost share must be established separately, not inferred from net profit.
    public static decimal? RevenueRial(decimal? fixedCostRial, decimal? observedRevenueRial, decimal? observedVariableCostRial)
    {
        if(fixedCostRial is not >=0 || observedRevenueRial is not >0 || observedVariableCostRial is not >=0
            || observedVariableCostRial >= observedRevenueRial) return null;
        return decimal.Ceiling(fixedCostRial.Value/(1-observedVariableCostRial.Value/observedRevenueRial.Value));
    }
}

/// <summary>Internal platform-wide projection. The caller must enforce finance permission before invocation.</summary>
public sealed class RestaurantFinancePeriodReader(KafeRestaurantWebDbContext db)
{
    public async Task<RestaurantFinanceTotals?> ReadEstablishedMonthAsync(Guid period, CancellationToken ct=default)
    {
        if(period==Guid.Empty) return null;
        var rows=await db.Database.SqlQuery<RestaurantFinanceTotals>($"""
            SELECT CONVERT(decimal(28,0),COALESCE(p.IncomeRial,0)) AS IncomeRial,
                   CONVERT(decimal(28,0),COALESCE(p.ExpenseRial,0)) AS ExpenseRial,
                   CONVERT(decimal(28,0),COALESCE(b.InflowRial,0)) AS BankInRial,
                   CONVERT(decimal(28,0),COALESCE(b.OutflowRial,0)) AS BankOutRial,
                   CONVERT(decimal(28,0),COALESCE(li.WalletRial,0)) AS WalletLiabilityRial,
                   CONVERT(decimal(28,0),COALESCE(li.BranchRial,0)) AS BranchLiabilityRial,
                   CONVERT(decimal(28,0),COALESCE(li.PrepaymentRial,0)) AS OrderPrepaymentLiabilityRial
            FROM v3.FinancePeriods f
            OUTER APPLY(SELECT SUM(IncomeRial) IncomeRial,SUM(ExpenseRial) ExpenseRial
                FROM v3.FinanceProfitLoss x WHERE x.PeriodId=f.Id) p
            LEFT JOIN v3.FinanceBankCashFlow b ON b.PeriodId=f.Id
            OUTER APPLY(SELECT SUM(CASE WHEN AccountKind=3 THEN BalanceRial ELSE 0 END) WalletRial,
                SUM(CASE WHEN AccountKind=5 THEN BalanceRial ELSE 0 END) BranchRial,
                SUM(CASE WHEN AccountKind=8 THEN BalanceRial ELSE 0 END) PrepaymentRial
                FROM v3.FinanceLiabilities l WHERE l.PeriodId=f.Id) li
            WHERE f.Id={period}
            """).ToListAsync(ct);
        return rows.SingleOrDefault();
    }
}



