using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record MarketerAttributedSummary(int AttributedOrders,decimal AttributedIncomeRial,decimal AttributedExpenseRial,
    decimal GrantedAwardsRial,decimal PaidPreviewRial)
{
    // Do not deduct grants twice or aggregate this across marketers: one order may lawfully belong to two programs.
    public decimal AttributedLedgerMarginRial=>AttributedIncomeRial-AttributedExpenseRial;
}

/// <summary>Internal analytic attribution, not an actual payout or a write to the accounting ledger.</summary>
public sealed class RestaurantMarketerReportReader(KafeRestaurantWebDbContext db)
{
    public async Task<MarketerAttributedSummary> ReadAsync(Guid authorizedMarketerId,Guid authorizedBranchId,
        DateTimeOffset fromUtc,DateTimeOffset untilUtc,CancellationToken ct=default)
    {
        if(authorizedMarketerId==Guid.Empty || authorizedBranchId==Guid.Empty || fromUtc.Offset!=TimeSpan.Zero ||
            untilUtc.Offset!=TimeSpan.Zero || untilUtc<=fromUtc || (untilUtc-fromUtc).TotalDays>367)
            throw new ArgumentOutOfRangeException(nameof(fromUtc));
        var rows=await db.Database.SqlQuery<MarketerAttributedSummary>($"""
            WITH Eligible AS (
               SELECT a.Id,a.PurchaseId,a.GrantedRial,a.RecordedUtc
               FROM v2.MarketerRewardEvents a
               JOIN v2.MarketerRewardPeriods p ON p.Id=a.PeriodId AND p.ProgramId=a.ProgramId AND p.MarketerId=a.BeneficiaryId
               JOIN dbo.Purchases o ON o.Id=a.PurchaseId AND o.BranchId=p.BranchId
               WHERE a.BeneficiaryId={authorizedMarketerId} AND p.BranchId={authorizedBranchId} AND a.RecordedUtc<{untilUtc}
            ),
            Awards AS(
               SELECT COALESCE(SUM(CONVERT(decimal(38,0),e.GrantedRial)),0) GrantedRial
               FROM Eligible e WHERE e.RecordedUtc>={fromUtc}
            ),
            PreviewPaid AS(
               SELECT COALESCE(SUM(CONVERT(decimal(38,0),e.GrantedRial)),0) PreviewRial
               FROM Eligible e CROSS APPLY(SELECT TOP(1) d.State,d.RecordedUtc FROM v2.MarketerPayoutPreviewEvents d
                    WHERE d.AwardId=e.Id AND d.RecordedUtc<{untilUtc} ORDER BY d.Revision DESC) last
               WHERE last.State=2 AND last.RecordedUtc>={fromUtc}
            ),
            Posted AS(
               SELECT d.PurchaseId,a.Kind,l.Side,l.AmountRial FROM dbo.LedgerDocuments d
               JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId
               WHERE d.CreatedUtc>={fromUtc} AND d.CreatedUtc<{untilUtc} AND a.Kind IN(6,7)
                  AND EXISTS(SELECT 1 FROM Eligible e WHERE e.PurchaseId=d.PurchaseId)
            )
            SELECT COUNT(DISTINCT p.PurchaseId) AS AttributedOrders,
              CONVERT(decimal(28,0),COALESCE(SUM(CASE WHEN p.Kind=6 THEN CONVERT(decimal(38,0), CASE WHEN p.Side=2 THEN p.AmountRial ELSE -p.AmountRial END) ELSE 0 END),0)) AttributedIncomeRial,
              CONVERT(decimal(28,0),COALESCE(SUM(CASE WHEN p.Kind=7 THEN CONVERT(decimal(38,0), CASE WHEN p.Side=1 THEN p.AmountRial ELSE -p.AmountRial END) ELSE 0 END),0)) AttributedExpenseRial,
              CONVERT(decimal(28,0),(SELECT GrantedRial FROM Awards)) GrantedAwardsRial,
              CONVERT(decimal(28,0),(SELECT PreviewRial FROM PreviewPaid)) PaidPreviewRial
            FROM Posted p
            """).ToListAsync(ct);
        return rows.Single();
    }
}


