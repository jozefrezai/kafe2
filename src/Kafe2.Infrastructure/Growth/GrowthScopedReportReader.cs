using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.Growth;

public sealed class ScopedGrowthBranchReport
{
    public Guid BranchId { get; set; }
    public string Name { get; set; } = "";
    public long Bookings { get; set; }
    public decimal BranchCreditRial { get; set; }
    public decimal BranchDebitRial { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public long ScopeBranches { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public long ScopeBookings { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public decimal ScopeCreditRial { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public decimal ScopeDebitRial { get; set; }
}
/// <summary>Aggregates only branches in the authenticated actor's authorized scope. Does not expose customer records.</summary>
public sealed class GrowthScopedReportReader(KafeGrowthDbContext db,TimeProvider clock)
{
    public async Task<IReadOnlyList<ScopedGrowthBranchReport>> ReadAsync(Guid authenticatedActor,Guid cityId,
        DateTimeOffset fromInclusive,DateTimeOffset untilExclusive,int count=100,CancellationToken ct=default)
    {
        if(authenticatedActor==Guid.Empty||cityId==Guid.Empty||fromInclusive.Offset!=TimeSpan.Zero||untilExclusive.Offset!=TimeSpan.Zero||
            untilExclusive<=fromInclusive||untilExclusive-fromInclusive>TimeSpan.FromDays(366)||count is <1 or >100)
            return [];
        var now=clock.GetUtcNow();
        return await db.Database.SqlQuery<ScopedGrowthBranchReport>($"""
            SELECT TOP({count}) b.Id AS BranchId,b.Name,
              q.Bookings, COUNT_BIG(*) OVER() AS ScopeBranches, SUM(q.Bookings) OVER() AS ScopeBookings,
              COALESCE(s.BranchCreditRial,0) AS BranchCreditRial,COALESCE(s.BranchDebitRial,0) AS BranchDebitRial,
              SUM(COALESCE(s.BranchCreditRial,0)) OVER() AS ScopeCreditRial,
              SUM(COALESCE(s.BranchDebitRial,0)) OVER() AS ScopeDebitRial
            FROM dbo.Branches b JOIN dbo.Businesses business ON business.Id=b.BusinessId
            CROSS APPLY (
                SELECT COUNT_BIG(*) AS Bookings FROM dbo.Bookings q WHERE q.BranchId=b.Id
                    AND q.StartsUtc>={fromInclusive} AND q.StartsUtc<{untilExclusive}
            ) q
            OUTER APPLY (
               SELECT SUM(CASE WHEN l.Side=2 THEN CONVERT(decimal(38,0),l.AmountRial) ELSE 0 END) AS BranchCreditRial,
                      SUM(CASE WHEN l.Side=1 THEN CONVERT(decimal(38,0),l.AmountRial) ELSE 0 END) AS BranchDebitRial
               FROM dbo.LedgerAccounts a JOIN dbo.LedgerEntries l ON l.AccountId=a.Id
               JOIN dbo.LedgerDocuments d ON d.Id=l.DocumentId
               WHERE a.Kind=5 AND a.BranchId=b.Id AND d.CreatedUtc>={fromInclusive} AND d.CreatedUtc<{untilExclusive}
            ) s
            WHERE b.CityId={cityId} AND (
                business.OwnerId={authenticatedActor} OR EXISTS (
                    SELECT 1 FROM v2.BranchGeoProfiles profile
                    JOIN v2.RegionalManagerScopes scope ON scope.AreaId=profile.AreaId
                    JOIN v2.LocalAreas area ON area.Id=scope.AreaId AND area.CityId=profile.CityId
                    WHERE profile.BranchId=b.Id AND profile.CityId=b.CityId AND scope.ManagerId={authenticatedActor}
                         AND area.Enabled=1 AND scope.GrantedUtc<={now} AND (scope.RevokedUtc IS NULL OR scope.RevokedUtc>{now})
                ) OR EXISTS (
                    SELECT 1 FROM dbo.ScopedRoleAssignments g JOIN dbo.RolePermissions p ON p.RoleId=g.RoleId
                    WHERE g.UserId={authenticatedActor} AND p.PermissionKey='Reports.Growth'
                    AND ((g.BranchId IS NULL AND (g.CityId IS NULL OR g.CityId=b.CityId)) OR g.BranchId=b.Id)
                )
            )
            ORDER BY b.Name,b.Id
            """).ToListAsync(ct);
    }
}

