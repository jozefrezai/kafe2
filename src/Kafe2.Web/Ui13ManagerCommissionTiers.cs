using System.Globalization;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Shows the effective configured full-order schedule; never modifies or calculates financial results.</summary>
internal static class Ui13ManagerCommissionTiers
{
    internal const string Permission = "Commission.Configure";
    private const int BranchLimit = 100;
    private const int BandLimit = 64;

    internal static void Map(RouteGroupBuilder manager, string cookie)
    {
        var routes = manager.MapGroup("/commission-tiers");
        routes.MapGet("", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            string? search = null;
            var query = http.Request.Query;
            if (query.Count != 0)
            {
                if (query.Count != 1 || !query.TryGetValue("q", out var value) || value.Count != 1 ||
                    value[0] is not { Length: > 0 and <= 80 } raw || raw.Any(char.IsControl) ||
                    string.IsNullOrWhiteSpace(raw)) return Results.BadRequest();
                search = raw.Trim();
            }
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, Permission);
            var scoped = db.Branches.AsNoTracking().Where(b => allowed.Contains(b.Id));
            var matches = search is null ? scoped : scoped.Where(b => b.Name.Contains(search));
            var branches = await matches.OrderBy(b => b.Name).ThenBy(b => b.Id).Select(b => new { b.Id, b.Name })
                .Take(BranchLimit + 1).ToListAsync(ct);
            if (branches.Count == 0 && (search is null || !await scoped.AnyAsync(ct)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Ok(new { branches = branches.Take(BranchLimit), truncated = branches.Count > BranchLimit });
        });
        routes.MapGet("/{branchId:guid}", async (Guid branchId, HttpContext http, OrganizationSessions sessions,
            KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            var actor = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[cookie], OrganizationPortalRole.Manager, ct);
            if (actor is null) return Results.Unauthorized();
            if (http.Request.Query.Count != 0 || branchId == Guid.Empty) return Results.BadRequest();
            var allowed = new BranchAccessReader(db).ScopedBranchIds(actor.UserId, Permission);
            if (!await allowed.AnyAsync(ct)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            // Never disclose whether an out-of-scope branch exists.
            var branchName = await db.Branches.AsNoTracking().Where(b => b.Id == branchId && allowed.Contains(b.Id))
                .Select(b => b.Name).SingleOrDefaultAsync(ct);
            if (branchName is null) return Results.NotFound();
            var asOfUtc = clock.GetUtcNow();
            var current = db.Set<CommissionSchedule>().AsNoTracking().Where(s => s.BranchId == branchId &&
                allowed.Contains(s.BranchId) && s.EffectiveFromUtc <= asOfUtc && (s.EffectiveUntilUtc == null || s.EffectiveUntilUtc > asOfUtc));
            var schedules = await current.Select(s => s.Id).Take(2).ToListAsync(ct);
            IResult Output(string status, Band[]? bands = null) => Results.Ok(new { branchName, asOfUtc, status, bands });
            if (schedules.Count == 0) return Output("unconfigured");
            if (schedules.Count > 1) return Output("conflict");
            var bands = await (from tier in db.Set<CommissionTier>().AsNoTracking()
                join schedule in current on tier.ScheduleId equals schedule.Id
                where schedule.Id == schedules[0]
                orderby tier.MinimumRialInclusive
                select new MoneyBand(tier.MinimumRialInclusive, tier.MaximumRialInclusive, tier.RateBasisPoints))
                .Take(BandLimit + 1).ToArrayAsync(ct);
            if (bands.Length > BandLimit) return Output("unavailable");
            try { _ = CommissionBook.SelectFullOrderBand(bands, 0); }
            catch (ArgumentException) { return Output("invalid"); }
            return Output("configured", bands.Select(b => new Band(b.FromRial.ToString(CultureInfo.InvariantCulture),
                b.ThroughRial?.ToString(CultureInfo.InvariantCulture), b.BasisPoints)).ToArray());
        });
    }

    private sealed record Band(string MinimumRialInclusive, string? MaximumRialInclusive, int RateBasisPoints);
}
