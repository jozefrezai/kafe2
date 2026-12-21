using System.Data;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Shows existing branch-specific delegations without listing accounts or changing access.</summary>
internal static class Ui13ManagerMarketerAssignments
{
    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        Ui13ManagerMarketerDelegation.Map(manager, cookie);
        manager.MapGet("/marketer-assignments", async (HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            if (!http.Request.IsHttps) return PortalAvailability.Unavailable();
            if (!http.Request.Cookies.TryGetValue(cookie, out var token)) return Results.Unauthorized();
            var q = http.Request.Query;
            var access = q.Count == 1 && q.TryGetValue("access", out var supplied) && supplied.Count == 1 && supplied[0] == "";
            var prefix = "";
            if (q.Count != 0 && !access)
            {
                if (q.Count != 1 || !q.TryGetValue("branch", out var names) || names.Count != 1 ||
                    names[0] is not { Length: <= 80 } raw || raw.Any(char.IsControl) ||
                    (prefix = raw.Trim()).Length == 0) return Results.BadRequest();
            }

            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (await sessions.AuthenticateForPortalAsync(token, OrganizationPortalRole.Manager, ct) is not { } actor)
                return Results.Unauthorized();
            var scope = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, "Roles.AssignMarketer");
            var branches = from branch in db.Branches.AsNoTracking()
                           join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                           where business.Type == VenueType.Cafe && scope.Contains(branch.Id)
                           select branch;
            if (!await branches.AnyAsync(ct)) return Results.StatusCode(403);
            if (access) { await tx.CommitAsync(ct); return Results.NoContent(); }

            var matching = prefix.Length == 0 ? branches : branches.Where(b => b.Name.StartsWith(prefix));
            var page = await matching.OrderBy(b => b.Name).ThenBy(b => b.Id)
                .Select(b => new { b.Id, b.Name, b.CityId }).Take(101).ToArrayAsync(ct);
            var ids = page.Take(100).Select(b => b.Id).ToArray();
            var grants = from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
                         select new { assignment.UserId, assignment.BranchId, assignment.CityId, grant.PermissionKey };
            var counts = await (from branch in branches
                join grant in grants on (Guid?)branch.Id equals grant.BranchId
                where ids.Contains(branch.Id) && (grant.PermissionKey == "Offers.Draft" || grant.PermissionKey == "Commission.Configure") &&
                    grants.Any(eligible => eligible.UserId == grant.UserId && eligible.PermissionKey == "Branch.RegisterMarketer" &&
                        ((eligible.CityId == null && eligible.BranchId == null) ||
                          eligible.CityId == branch.CityId || eligible.BranchId == branch.Id))
                select new { BranchId = branch.Id, grant.UserId, grant.PermissionKey })
                .Distinct().GroupBy(x => new { x.BranchId, x.PermissionKey })
                .Select(g => new { g.Key.BranchId, g.Key.PermissionKey, Count = g.Count() }).ToArrayAsync(ct);
            await tx.CommitAsync(ct);

            var totals = counts.ToDictionary(x => (x.BranchId, x.PermissionKey), x => x.Count);
            return Results.Ok(new { branches = page.Take(100).Select(b => new
            {
                b.Id, b.Name,
                draft = totals.GetValueOrDefault((b.Id, "Offers.Draft")),
                commission = totals.GetValueOrDefault((b.Id, "Commission.Configure"))
            }), truncated = page.Length > 100 });
        });
    }
}
