using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

internal static partial class GrowthSandboxUi
{
    internal sealed class ClubGoalRow
    {
        public Guid BranchId { get; set; }
        public string Code { get; set; } = "";
        public int Kind { get; set; }
        public int VisitTarget { get; set; }
        public long SpendRial { get; set; }
        public int IdleDays { get; set; }
        public int Count { get; set; }
        public long NetRial { get; set; }
        public DateTimeOffset? PreviousUtc { get; set; }
        public DateTimeOffset UntilUtc { get; set; }
    }

    private static async Task<IReadOnlyList<object>> ClubGoals(KafeDbContext core,KafeGrowthDbContext db,Guid customer,DateTimeOffset now,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<ClubGoalRow>($"""
            SELECT TOP(25) p.BranchId,p.Code,s.Kind,s.VisitTarget,s.SpendRial,s.IdleDays,
                   COUNT(CASE WHEN closed.OccurredUtc>=s.PeriodFromUtc AND closed.NetRial>0 THEN 1 END) AS Count,
                   CONVERT(bigint,COALESCE(SUM(CASE WHEN closed.OccurredUtc>=s.PeriodFromUtc THEN closed.NetRial ELSE 0 END),0)) AS NetRial,
                   MAX(CASE WHEN closed.NetRial>0 THEN closed.OccurredUtc END) AS PreviousUtc, s.PeriodUntilUtc AS UntilUtc
            FROM v2.BranchClubMilestoneSettings s
              JOIN v2.RewardPrograms p ON p.Id=s.ProgramId AND p.Kind=2 AND p.Enabled=1 AND p.BranchId IS NOT NULL
              JOIN v2.RewardPolicyVersions v ON v.Id=s.PolicyId AND v.ProgramId=p.Id
              OUTER APPLY (
                SELECT e.OccurredUtc, o.Id, SUM(CONVERT(decimal(38,0),l.AmountRial)) AS NetRial
                FROM dbo.Purchases o JOIN dbo.Bookings b ON b.Id=o.BookingId
                JOIN dbo.PurchaseInvoices i ON i.PurchaseId=o.Id AND i.State=2 AND i.FinalizedAtUtc IS NOT NULL
                JOIN dbo.LedgerDocuments d ON d.PurchaseId=o.Id AND d.EventKey=CONCAT('invoice:close:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                JOIN dbo.OutboxEvents e ON e.EventKey=CONCAT('order-finance-closed:',LOWER(REPLACE(CONVERT(varchar(36),i.Id),'-','')))
                  AND e.ContractName='order-finance-closed' AND e.ContractVersion=1
                JOIN dbo.LedgerEntries l ON l.DocumentId=d.Id AND l.Side=2
                JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(5,6)
                WHERE o.BranchId=p.BranchId AND b.CustomerId={customer} AND e.OccurredUtc<={now}
                    AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseCases c WHERE c.PurchaseId=o.Id AND c.Kind=2 AND c.State=0)
                GROUP BY o.Id,e.OccurredUtc
              ) closed
            WHERE s.PeriodFromUtc<={now} AND s.PeriodUntilUtc>{now}
              AND v.EffectiveFromUtc<={now} AND (v.EffectiveUntilUtc IS NULL OR v.EffectiveUntilUtc>{now})
            GROUP BY p.Id,p.BranchId,p.Code,s.Kind,s.VisitTarget,s.SpendRial,s.IdleDays,s.PeriodUntilUtc
            ORDER BY p.Code
            """).ToListAsync(ct);
        var visible=new List<object>();
        var reader=new PublicBranchReader(core);
        foreach(var rule in rows)
        {
            var venue=await reader.FindAsync(rule.BranchId,ct);
            if(venue is null)continue;
            visible.Add(new {branch=venue.Name,rule.Kind,rule.VisitTarget,rule.SpendRial,rule.IdleDays,
                visits=rule.Count,netRial=rule.NetRial,rule.PreviousUtc,rule.UntilUtc});
        }
        return visible;
    }
}
