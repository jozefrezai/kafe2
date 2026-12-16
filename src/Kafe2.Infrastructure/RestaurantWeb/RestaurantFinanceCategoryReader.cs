using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public enum FinanceCategoryReadStatus { Allowed, Forbidden }
public sealed record FinanceCategoryAmount(Guid? CategoryId,string? CategoryCode,string? CategoryName,
    int Kind,decimal AmountRial);
public sealed record FinanceCategoryReport(FinanceCategoryReadStatus Status,IReadOnlyList<FinanceCategoryAmount> Categories);

/// <summary>Operational read-only category split; never assigns a speculative category to historical money.</summary>
public sealed class RestaurantFinanceCategoryReader(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    public async Task<FinanceCategoryReport> ReadAsync(OrganizationSessionPrincipal? principal,
        DateTimeOffset from,DateTimeOffset to,FinanceScope scope,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if(from.Offset!=TimeSpan.Zero || to.Offset!=TimeSpan.Zero || to<=from || to-from>TimeSpan.FromDays(370))
            throw new ArgumentOutOfRangeException(nameof(to));
        if(!Enum.IsDefined(scope.Kind) || (scope.Kind==FinanceScopeKind.Platform && scope.EntityId is not null) ||
            (scope.Kind!=FinanceScopeKind.Platform && (scope.EntityId is null || scope.EntityId==Guid.Empty)))
            throw new ArgumentOutOfRangeException(nameof(scope));
        var now=clock.GetUtcNow();
        if(principal is null || principal.UserId==Guid.Empty || principal.ExpiresUtc<=now)
            return new(FinanceCategoryReadStatus.Forbidden,[]);

        var selector=(int)scope.Kind;
        var entity=scope.EntityId??Guid.Empty;
        var rows=await db.Database.SqlQuery<ScopeRow>($"""
            WITH Authorized AS (
              SELECT CAST(CASE WHEN EXISTS(
                SELECT 1 FROM dbo.AspNetUsers u
                JOIN dbo.ScopedRoleAssignments s ON s.UserId=u.Id
                JOIN dbo.RolePermissions rp ON rp.RoleId=s.RoleId AND rp.PermissionKey=N'Reports.Branch'
                WHERE u.Id={principal.UserId} AND u.TwoFactorEnabled=1 AND (u.LockoutEnd IS NULL OR u.LockoutEnd<={now})
                    AND ((s.BranchId IS NULL AND s.CityId IS NULL) OR
                         ({selector}=1 AND s.BranchId IS NULL AND s.CityId={entity}) OR
                         ({selector}=2 AND (s.BranchId={entity} OR
                            (s.BranchId IS NULL AND EXISTS (SELECT 1 FROM dbo.Branches b WHERE b.Id={entity} AND b.CityId=s.CityId)))))
                ) THEN 1 ELSE 0 END AS bit) AS IsAllowed
            ),
            Movement AS (
              SELECT f.CategoryId,CASE WHEN a.Kind=6 THEN 1 ELSE 2 END AS Kind,
                COALESCE(a.BranchId,p.BranchId,c.BranchId) AS BranchId,
                CONVERT(decimal(38,0),CASE WHEN (a.Kind=6 AND l.Side=2) OR (a.Kind=7 AND l.Side=1)
                    THEN l.AmountRial ELSE -l.AmountRial END) AS Amount
              FROM dbo.LedgerEntries l
              JOIN dbo.LedgerAccounts a ON a.Id=l.AccountId AND a.Kind IN(6,7)
              JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
              LEFT JOIN dbo.Purchases p ON p.Id=d.PurchaseId
              LEFT JOIN v3.FinanceLedgerClassifications f ON f.DocumentId=l.DocumentId AND f.LineNumber=l.LineNumber
              LEFT JOIN v3.FinanceCostCenters c ON c.Id=f.CostCenterId
              WHERE d.CreatedUtc>={from} AND d.CreatedUtc<{to}
              UNION ALL
              SELECT m.CategoryId,CONVERT(int,m.CategoryKind),c.BranchId,CONVERT(decimal(38,0),m.AmountRial)
              FROM v3.FinanceManualItems m
              JOIN v3.FinanceCostCenters c ON c.Id=m.CostCenterId
              WHERE m.State=2 AND m.OccurredUtc>={from} AND m.OccurredUtc<{to}
                  AND NOT EXISTS(SELECT 1 FROM v3.FinanceLedgerClassifications f WHERE f.ManualItemId=m.Id)
            ),
            CategoryTotals AS (
              SELECT m.CategoryId,m.Kind,CONVERT(decimal(28,0),SUM(m.Amount)) AmountRial
              FROM Movement m CROSS JOIN Authorized x LEFT JOIN dbo.Branches b ON b.Id=m.BranchId
              WHERE x.IsAllowed=1 AND ({selector}=0 OR ({selector}=1 AND b.CityId={entity}) OR
                      ({selector}=2 AND m.BranchId={entity}))
              GROUP BY m.CategoryId,m.Kind
            )
            SELECT x.IsAllowed,t.CategoryId,c.Code AS CategoryCode,c.Name AS CategoryName,t.Kind,t.AmountRial
            FROM Authorized x LEFT JOIN CategoryTotals t ON x.IsAllowed=1
            LEFT JOIN v3.FinanceCategories c ON c.Id=t.CategoryId AND c.Kind=t.Kind
            """).ToListAsync(ct);
        if(rows.Count==0 || !rows[0].IsAllowed) return new(FinanceCategoryReadStatus.Forbidden,[]);
        var categories=rows.Where(r=>r.Kind.HasValue)
            .Select(r=>new FinanceCategoryAmount(r.CategoryId,r.CategoryCode,r.CategoryName,r.Kind!.Value,r.AmountRial!.Value))
            .OrderBy(x=>x.Kind).ThenBy(x=>x.CategoryCode,StringComparer.Ordinal).ToArray();
        return new(FinanceCategoryReadStatus.Allowed,categories);
    }
    private sealed record ScopeRow(bool IsAllowed,Guid? CategoryId,string? CategoryCode,string? CategoryName,
        int? Kind,decimal? AmountRial);
}
