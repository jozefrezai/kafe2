using System.Data;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Stored payment configuration metadata only. Never resolves a secret or contacts a provider.</summary>
internal static class Ui13ManagerGatewayConfiguration
{
    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapGet("/gateway-configuration", async (HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!http.Request.Cookies.TryGetValue(cookie, out var token)) return Results.Unauthorized();
            var q = http.Request.Query;
            var accessOnly = q.Count == 1 && q.TryGetValue("access", out var access) &&
                access.Count == 1 && access[0] == "";
            if (q.Count != 0 && !accessOnly) return Results.BadRequest();

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor)
                return Results.Unauthorized();
            var grants = from scope in db.Set<ScopedRoleAssignment>().AsNoTracking()
                         join permission in db.Set<RolePermission>() on scope.RoleId equals permission.RoleId
                         where scope.UserId == actor.UserId && permission.PermissionKey == "Integrations.Configure"
                         select scope;
            if (!await grants.AnyAsync(ct)) return Results.StatusCode(403);
            if (accessOnly)
            {
                await tx.CommitAsync(ct);
                return Results.NoContent();
            }

            var now = clock.GetUtcNow();
            var revisions = db.Set<IntegrationRevision>().AsNoTracking()
                .Where(r => r.Kind == IntegrationKind.Payment && r.EffectiveUtc <= now &&
                    (r.EnvironmentName == "Sandbox" || r.EnvironmentName == "Live"));
            var rows = await (from r in revisions
                let branchCity = db.Branches.Where(b => b.Id == r.BranchId).Select(b => (Guid?)b.CityId).FirstOrDefault()
                where grants.Any(g =>
                    (g.BranchId == null && g.CityId == null) ||
                    (r.BranchId != null && g.BranchId == r.BranchId) ||
                    (g.BranchId == null && g.CityId != null &&
                        (g.CityId == r.CityId || g.CityId == branchCity)))
                    && !revisions.Any(later => later.ProviderKey == r.ProviderKey &&
                        later.EnvironmentName == r.EnvironmentName && later.CityId == r.CityId &&
                        later.BranchId == r.BranchId && later.Revision > r.Revision)
                orderby r.EffectiveUtc descending, r.Id
                select new
                {
                    scope = r.BranchId != null ? "branch" : r.CityId != null ? "city" : "global",
                    area = r.BranchId != null
                        ? db.Branches.Where(b => b.Id == r.BranchId).Select(b => b.Name).FirstOrDefault()
                        : db.Cities.Where(c => c.Id == r.CityId).Select(c => c.Name).FirstOrDefault(),
                    sandbox = r.EnvironmentName == "Sandbox",
                    r.Revision,
                    r.Enabled
                }).Take(101).ToArrayAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(new { entries = rows.Take(100), truncated = rows.Length > 100 });
        });
    }
}
