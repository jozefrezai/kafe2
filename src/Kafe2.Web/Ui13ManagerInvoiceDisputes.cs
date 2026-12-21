using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Scoped status of invoice disputes; does not change cases, invoices or finances.</summary>
internal static class Ui13ManagerInvoiceDisputes
{
    private const int PageSize = 100;

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var routes = manager.MapGroup("/invoice-disputes");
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
            var filters = http.Request.Query;
            if (filters.Keys.Any(key => !new[] { "status", "q", "from", "through" }.Contains(key, StringComparer.OrdinalIgnoreCase)))
                return Results.BadRequest();
            var status = filters["status"];
            if (filters.ContainsKey("status") && (status.Count != 1 ||
                status[0] is not ("pending" or "needsReview" or "resolved" or "rejected" or "unknown")))
                return Results.BadRequest();
            var allowed = Scope(db, actor.UserId);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);

            string? branchSearch = null;
            if (filters.TryGetValue("q", out var names))
            {
                if (names.Count != 1 || names[0] is not { Length: > 0 and <= 80 } raw ||
                    raw.Any(char.IsControl) || string.IsNullOrWhiteSpace(raw)) return Results.BadRequest();
                branchSearch = raw.Trim();
            }

            if (!Ui13ManagerPersianDateWindow.TryRead(filters, out var startUtc, out var endUtc)) return Results.BadRequest();

            // A resolved case remains linked to its historical invoice, not the replacement invoice.
            var invoices = db.Set<PurchaseInvoice>().AsNoTracking();
            var query = from dispute in db.Set<PurchaseCase>().AsNoTracking()
                join purchase in db.Set<Purchase>().AsNoTracking() on dispute.PurchaseId equals purchase.Id
                join invoice in invoices on new { dispute.PurchaseId, dispute.InvoiceId }
                    equals new { invoice.PurchaseId, InvoiceId = (Guid?)invoice.Id }
                join branch in db.Branches.AsNoTracking() on purchase.BranchId equals branch.Id
                where dispute.Kind == CaseKind.Dispute && allowed.Contains(branch.Id)
                select new
                {
                    branchName = branch.Name, dispute.Id, dispute.State, dispute.OpenedUtc, dispute.ResolvedUtc,
                    isCurrentDisputed = invoice.State == InvoiceState.Disputed && invoice.FinalizedAtUtc == null &&
                        !invoices.Any(later => later.PurchaseId == invoice.PurchaseId && later.Revision > invoice.Revision)
                };
            // Apply the displayed classification to the scoped query before the cap.
            query = status.Count == 0 ? query : status[0] switch
            {
                "pending" => query.Where(x => x.State == ReviewState.Pending && x.isCurrentDisputed),
                "needsReview" => query.Where(x => x.State == ReviewState.Pending && !x.isCurrentDisputed),
                "resolved" => query.Where(x => x.State == ReviewState.Accepted),
                "rejected" => query.Where(x => x.State == ReviewState.Rejected),
                _ => query.Where(x => x.State != ReviewState.Pending && x.State != ReviewState.Accepted && x.State != ReviewState.Rejected)
            };
            if (branchSearch is { } search) query = query.Where(row => row.branchName.Contains(search));
            if (startUtc is { } inclusive && endUtc is { } exclusive)
                query = query.Where(row => row.OpenedUtc >= inclusive && row.OpenedUtc < exclusive);
            var rows = await query.OrderByDescending(row => row.State == ReviewState.Pending)
                .ThenByDescending(row => row.OpenedUtc).ThenBy(row => row.Id).Take(PageSize + 1).ToListAsync(ct);
            return Results.Ok(new { cases = rows.Take(PageSize).Select(r => new
            {
                r.branchName, status = r.State switch
                {
                    ReviewState.Pending => r.isCurrentDisputed ? "pending" : "needsReview",
                    ReviewState.Accepted => "resolved",
                    ReviewState.Rejected => "rejected",
                    _ => "unknown"
                },
                r.OpenedUtc, r.ResolvedUtc
            }), truncated = rows.Count > PageSize });
        });
    }

    private static IQueryable<Guid> Scope(KafeDbContext db, Guid actor) =>
        new BranchAccessReader(db).ScopedBranchIds(actor, InvoiceIssueWriter.ResolvePermission);
}
