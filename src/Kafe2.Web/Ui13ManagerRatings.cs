using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Private ratings are visible only to a manager with the existing branch review permission.</summary>
internal static class Ui13ManagerRatings
{
    private const string Permission = "Ratings.Review";
    private const int PageSize = 100;

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var ratings = manager.MapGroup("/ratings");
        ratings.MapGet("/branches", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, Permission);
            var branches = await db.Branches.AsNoTracking().Where(b => allowed.Contains(b.Id))
                .OrderBy(b => b.Name).ThenBy(b => b.Id).Select(b => new { b.Id, b.Name })
                .Take(PageSize + 1).ToListAsync(ct);
            return branches.Count == 0 ? Results.StatusCode(StatusCodes.Status403Forbidden) :
                Results.Ok(new { branches = branches.Take(PageSize), truncated = branches.Count > PageSize });
        });
        ratings.MapGet("/branches/{branchId:guid}", async (Guid branchId, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            if (branchId == Guid.Empty) return Results.NotFound();
            var filters = http.Request.Query;
            int? stars = null;
            var valid = filters.Keys.All(k => string.Equals(k, "stars", StringComparison.OrdinalIgnoreCase));
            if (filters.TryGetValue("stars", out var selected))
            {
                if (selected.Count == 1 && selected[0] is { Length: 1 } text && text[0] is >= '1' and <= '5')
                    stars = text[0] - '0';
                else valid = false;
            }
            if (!valid)
                return await new BranchAccessReader(db).HasScopedPermissionAsync(actor.UserId, branchId, Permission, ct)
                    ? Results.BadRequest() : Results.NotFound();
            var rows = await new CustomerEngagementWriter(db, clock).ReviewCommentsAsync(actor.UserId, branchId, stars, ct);
            // The existing writer authorizes each branch. Strip all rating/visit/customer identifiers.
            return rows is null ? Results.NotFound() : Results.Ok(new { ratings = rows.Select(r => new { r.Stars, comment = r.PrivateComment }) });
        });
    }
}
