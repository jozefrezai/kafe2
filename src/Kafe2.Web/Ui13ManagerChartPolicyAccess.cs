using Kafe2.Infrastructure.Persistence;
using Kafe2.Domain.Trading;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Separate capability probe, not a chart policy reader or writer.</summary>
internal static class Ui13ManagerChartPolicyAccess
{
    internal const string Permission = "Reports.ChartPolicy.Configure";

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        manager.MapGet("/reports/chart-policy/access", async Task<IResult>
            (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            var allowed = await (from a in db.Set<ScopedRoleAssignment>().AsNoTracking()
                join p in db.Set<RolePermission>().AsNoTracking() on a.RoleId equals p.RoleId
                where a.UserId == actor.UserId && a.CityId == null && a.BranchId == null && p.PermissionKey == Permission
                select a.Id).AnyAsync(ct);
            if (!allowed) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            return Results.NoContent();
        });
    }
}

