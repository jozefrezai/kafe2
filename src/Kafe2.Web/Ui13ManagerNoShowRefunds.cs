using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Operational queue preview only; no refund action, customer detail, or amount is exposed.</summary>
internal static class Ui13ManagerNoShowRefunds
{
    private const int PageSize = 100;

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var routes = manager.MapGroup("/no-show-refunds");
        routes.MapGet("/access", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            return await Scope(db, actor.UserId).AnyAsync(ct) ? Results.NoContent() : Results.StatusCode(StatusCodes.Status403Forbidden);
        });
        routes.MapGet("", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            var allowed = Scope(db, actor.UserId);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var filters = http.Request.Query;
            if (filters.Keys.Any(key => !new[] { "status", "q", "from", "through" }.Contains(key, StringComparer.OrdinalIgnoreCase)))
                return Results.BadRequest();
            ReviewState? state = null;
            if (filters.TryGetValue("status", out var selected))
            {
                if (selected.Count != 1) return Results.BadRequest();
                state = selected[0] switch
                {
                    "pending" => ReviewState.Pending,
                    "accepted" => ReviewState.Accepted,
                    "rejected" => ReviewState.Rejected,
                    _ => null
                };
                if (state is null) return Results.BadRequest();
            }
            string? branchSearch = null;
            if (filters.TryGetValue("q", out var value))
            {
                if (value.Count != 1 || value[0] is not { Length: > 0 and <= 80 } raw ||
                    raw.Any(char.IsControl) || string.IsNullOrWhiteSpace(raw)) return Results.BadRequest();
                branchSearch = raw.Trim();
            }

            if (!Ui13ManagerPersianDateWindow.TryRead(filters, out var startUtc, out var endUtc)) return Results.BadRequest();

            var scoped = from refund in db.Set<PurchaseCase>().AsNoTracking()
                join purchase in db.Set<Purchase>().AsNoTracking() on refund.PurchaseId equals purchase.Id
                join branch in db.Branches.AsNoTracking() on purchase.BranchId equals branch.Id
                where refund.Kind == CaseKind.NoShowRefund && allowed.Contains(branch.Id) &&
                      (refund.State == ReviewState.Pending || refund.State == ReviewState.Accepted || refund.State == ReviewState.Rejected)
                select new { branchName = branch.Name, refund.Id, refund.State, refund.OpenedUtc, refund.ResolvedUtc };
            if (state is { } exact) scoped = scoped.Where(x => x.State == exact);
            if (branchSearch is { } search) scoped = scoped.Where(x => x.branchName.Contains(search));
            if (startUtc is { } inclusive && endUtc is { } exclusive)
                scoped = scoped.Where(x => x.OpenedUtc >= inclusive && x.OpenedUtc < exclusive);
            var results = await scoped.OrderByDescending(x => x.State == ReviewState.Pending)
                .ThenByDescending(x => x.OpenedUtc).ThenBy(x => x.Id).Take(PageSize + 1)
                .Select(x => new { x.branchName, x.State, x.OpenedUtc, x.ResolvedUtc }).ToListAsync(ct);
            return Results.Ok(new { cases = results.Take(PageSize), truncated = results.Count > PageSize });
        });
    }

    private static IQueryable<Guid> Scope(KafeDbContext db, Guid actor) =>
        new BranchAccessReader(db).ScopedBranchIds(actor, NoShowRefundWriter.Permission);
}
