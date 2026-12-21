using System.Globalization;
using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Read-only global observation of new customer account events, not a reconstruction of past signups.</summary>
internal static class Ui13CustomerGrowthReport
{
    internal const string Permission = "Reports.CustomerGrowth";
    private const string Exact = "Latin1_General_100_BIN2";

    internal static Task<bool> GlobalGrant(KafeDbContext db, Guid id, CancellationToken ct) =>
        (from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId == id && assignment.BranchId == null && assignment.CityId == null &&
             grant.PermissionKey == Permission
         select assignment.Id).AnyAsync(ct);

    internal static void Map(RouteGroupBuilder manager, string managerCookie) =>
        manager.MapGet("/reports/customer-growth", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, CancellationToken ct) =>
        {
            var principal = await sessions.AuthenticateForPortalAsync(http.Request.Cookies[managerCookie], OrganizationPortalRole.Manager, ct);
            if (principal is null) return Results.Unauthorized();
            if (!await GlobalGrant(db, principal.UserId, ct))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var q = http.Request.Query;
            var export = q.TryGetValue("format", out var format);
            if ((export && (format.Count != 1 || format[0] is not ("xlsx" or "print"))) ||
                q.Count != (export ? 3 : 2) || q["from"].Count != 1 || q["through"].Count != 1 ||
                !DateOnly.TryParseExact(q["from"][0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
                !DateOnly.TryParseExact(q["through"][0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var through) ||
                from.Year < 1900 || through.Year > 9998 || through < from || through.DayNumber - from.DayNumber >= 31)
                return Results.BadRequest();

            var start = Ui13ManagerReports.ToUtc(from);
            var end = Ui13ManagerReports.ToUtc(through.AddDays(1));
            if (start is null || end is null) return Results.BadRequest();

            var priorFrom = from.AddDays(-(through.DayNumber - from.DayNumber + 1));
            var priorStart = priorFrom.Year >= 1900 ? Ui13ManagerReports.ToUtc(priorFrom) : null;
            var lowerBound = priorStart ?? start.Value;
            var kind = CustomerSessions.RegistrationAuditKind;
            var action = CustomerSessions.RegistrationAuditAction;
            var lengthKind = kind.Length * 2;  // Audit schema uses nvarchar; reject SQL's space-padded equality.
            var lengthAction = action.Length * 2;
            var firstSeen = db.Set<AuditRecord>().AsNoTracking().Where(a => a.BranchId == null &&
                    a.ActorId == null && a.ReasonCode == null && a.TargetId != Guid.Empty && a.RecordedUtc < end.Value &&
                    EF.Functions.Collate(a.TargetKind, Exact) == kind && EF.Functions.DataLength(a.TargetKind) == lengthKind &&
                    EF.Functions.Collate(a.Action, Exact) == action && EF.Functions.DataLength(a.Action) == lengthAction)
                .GroupBy(a => a.TargetId).Select(group => group.Min(row => row.RecordedUtc));
            var observed = await firstSeen.Where(utc => utc >= lowerBound)
                .GroupBy(utc => DateOnly.FromDateTime(EF.Functions.AtTimeZone(utc, "Iran Standard Time").Date))
                .Select(group => new { date = group.Key, recorded = group.LongCount() })
                .OrderBy(x => x.date).ToListAsync(ct);
            var firstDay = priorStart.HasValue ? priorFrom : from;
            if (observed.Any(day => day.date < firstDay || day.date > through))
                return Results.Problem("The growth reporting time zone is inconsistent.");
            var days = observed.Where(x => x.date >= from).ToArray();
            var priorDays = observed.Where(x => x.date < from).ToArray();
            var previous = priorStart.HasValue ? new
            {
                from = priorFrom,
                through = from.AddDays(-1),
                recordedTotal = priorDays.Length == 0 ? (long?)null : priorDays.Sum(x => x.recorded)
            } : null;
            if (export && format[0] == "print")
            {
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                return Results.Content(GrowthReportExport.CustomerGrowthPrintHtml(from, through,
                    days.Select(d => (d.date, d.recorded)).ToArray(), previous?.from, previous?.recordedTotal),
                    "text/html; charset=utf-8");
            }
            if (export)
                return Results.File(GrowthReportExport.CustomerGrowthXlsx(from, through,
                    days.Select(d => (d.date, d.recorded)).ToArray(), previous?.from, previous?.recordedTotal),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "customer-growth.xlsx");
            return Results.Ok(new { from, through, timeZone = "Asia/Tehran", coverage = "recordedEventsOnly",
                recordedTotal = days.Length == 0 ? (long?)null : days.Sum(x => x.recorded), daily = days, previous });
        });
}
