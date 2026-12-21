using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Scoped status of branch location review. Never returns raw locations or changes a review.</summary>
internal static class Ui13ManagerMapReadiness
{
    // Same exact authority checked by BranchAdmission for a manager's map-approval action.
    private const string Permission = "Branch.MapApprove";
    private const int PageSize = 100;

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var routes = manager.MapGroup("/map-readiness");
        routes.MapGet("/access", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, cookie, ct) is not { } actor) return Results.Unauthorized();
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            return await Scope(db, actor.UserId).AnyAsync(ct) ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
        });
        routes.MapGet("", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            if (await Authenticate(http, sessions, cookie, ct) is not { } actor) return Results.Unauthorized();
            var allowed = Scope(db, actor.UserId);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var filters = http.Request.Query;
            if (filters.Keys.Any(key => !string.Equals(key, "q", StringComparison.OrdinalIgnoreCase))) return Results.BadRequest();
            var scoped = db.Branches.AsNoTracking().Where(branch => allowed.Contains(branch.Id));
            if (filters.TryGetValue("q", out var value))
            {
                if (value.Count != 1 || value[0] is not { Length: > 0 and <= 80 } raw ||
                    raw.Any(char.IsControl) || string.IsNullOrWhiteSpace(raw)) return Results.BadRequest();
                var search = raw.Trim();
                scoped = scoped.Where(branch => branch.Name.Contains(search));
            }
            var rows = await scoped
                .OrderBy(b => b.Name).ThenBy(b => b.Id)
                .Select(b => new { branchName = b.Name, b.MapReview,
                    hasValidCoordinates = b.Latitude.HasValue && b.Longitude.HasValue &&
                        b.Latitude.Value >= -90 && b.Latitude.Value <= 90 && b.Longitude.Value >= -180 && b.Longitude.Value <= 180 })
                .Take(PageSize + 1).ToListAsync(ct);
            return Results.Ok(new { branches = rows.Take(PageSize).Select(row => new
            {
                row.branchName,
                mapStatus = row.MapReview switch
                {
                    ReviewState.Pending => "pending", ReviewState.Accepted => "accepted",
                    ReviewState.Rejected => "rejected", ReviewState.NeedsChanges => "needsChanges", _ => "unknown"
                },
                row.hasValidCoordinates
            }), truncated = rows.Count > PageSize });
        });
    }

    private static Task<OrganizationSessionPrincipal?> Authenticate(HttpContext http, OrganizationSessions sessions,
        string cookie, CancellationToken ct) =>
        sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);

    private static IQueryable<Guid> Scope(KafeDbContext db, Guid actor) =>
        new BranchAccessReader(db).ScopedBranchIds(actor, Permission);
}
