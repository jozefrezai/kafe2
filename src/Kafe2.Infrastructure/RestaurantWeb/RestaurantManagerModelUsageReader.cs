using System.Data;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Infrastructure.RestaurantWeb;

public sealed record RestaurantManagerModelUsage(string Provider,long UsedUnits,long ReservedUnits,
    long SimulatedSpentRial,long SimulatedReservedRial);
public sealed record RestaurantManagerModelReport(DateOnly UtcDay,RestaurantManagerModelUsage[] Usage);

/// <summary>Scoped manager report of the isolated model meter, not a provider bill or a live-activation control.</summary>
public sealed class RestaurantManagerModelUsageReader(KafeRestaurantWebDbContext db,TimeProvider clock)
{
    public async Task<RestaurantManagerModelReport?> ReadAsync(OrganizationSessionPrincipal? principal,
        Guid branch,RestaurantModelPurpose purpose,CancellationToken ct=default)
    {
        SyntheticModelBudget.RequireFixture(db);
        var now=clock.GetUtcNow();
        if(principal is null || principal.UserId==Guid.Empty || principal.ExpiresUtc<=now ||
            branch==Guid.Empty || !Enum.IsDefined(purpose)) return null;
        var day=DateOnly.FromDateTime(now.UtcDateTime);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead,ct);
        if(!await CanReadAsync(db,principal,branch,now,ct)) return null;
        var rows=await db.Database.SqlQuery<RestaurantManagerModelUsage>($"""
            SELECT r.ProviderCode AS Provider,SUM(d.UsedUnits) UsedUnits,SUM(d.ReservedUnits) ReservedUnits,
                SUM(d.SpentRial) SimulatedSpentRial,SUM(d.ReservedRial) SimulatedReservedRial
            FROM v3.ModelUsageDays d JOIN v3.ModelProviderRevisions r ON r.Id=d.ProviderRevisionId
            WHERE r.BranchId={branch} AND r.Purpose={(byte)purpose} AND d.UtcDay={day}
                AND r.SandboxOnly=1 AND r.SecretSlotId IS NULL AND
                r.ProviderCode IN ('openai','gemini','cloudflare-workers-ai','nvidia','openrouter','ollama')
            GROUP BY r.ProviderCode
            """).ToListAsync(ct);
        await tx.CommitAsync(ct);
        return new(day,rows.OrderBy(r=>r.Provider,StringComparer.Ordinal).ToArray());
    }

    internal static async Task<bool> CanReadAsync(KafeRestaurantWebDbContext db,OrganizationSessionPrincipal? principal,
        Guid branch,DateTimeOffset now,CancellationToken ct)
    {
        if(principal is null || principal.UserId==Guid.Empty || principal.ExpiresUtc<=now || branch==Guid.Empty)return false;
        return await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.Branches b JOIN dbo.Businesses z ON z.Id=b.BusinessId
            JOIN dbo.AspNetUsers u ON u.Id={principal.UserId}
            WHERE b.Id={branch} AND z.Type=2 AND u.TwoFactorEnabled=1 AND
              (u.LockoutEnd IS NULL OR u.LockoutEnd<={now}) AND
              (SELECT COUNT(DISTINCT p.PermissionKey) FROM dbo.ScopedRoleAssignments s
                JOIN dbo.RolePermissions p ON p.RoleId=s.RoleId
                WHERE s.UserId=u.Id AND p.PermissionKey IN ('Integrations.Configure','Reports.Branch')
                  AND ((s.BranchId IS NULL AND s.CityId IS NULL) OR s.BranchId=b.Id OR s.CityId=b.CityId))=2
            """).SingleAsync(ct)==1;
    }
}
