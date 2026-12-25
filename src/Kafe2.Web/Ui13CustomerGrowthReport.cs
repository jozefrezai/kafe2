using System.Data.Common;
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
        GlobalGrantQuery(db,id).AnyAsync(ct);
    internal static IQueryable<Guid> GlobalGrantQuery(KafeDbContext db,Guid id) =>
        from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId == id && assignment.BranchId == null && assignment.CityId == null &&
             EF.Functions.Collate(grant.PermissionKey, Exact) == Permission &&
             EF.Functions.DataLength(grant.PermissionKey) == Permission.Length * 2
         select assignment.Id;

    internal sealed record ObservedDay(DateOnly Date,long Recorded);
    internal static void Map(RouteGroupBuilder manager, string managerCookie) =>
        manager.MapGet("/reports/customer-growth", (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
            HandleAsync(http,http.Request.Cookies[managerCookie],clock,
                (token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,stop),
                (actor,stop)=>GlobalGrant(db,actor,stop),
                (lower,end,stop)=>ReadAsync(db,lower,end,stop),ct));

    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,CancellationToken,Task<bool>> hasGrant,
        Func<DateTimeOffset,DateTimeOffset,CancellationToken,Task<ObservedDay[]>> read,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))
            return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        try
        {
            var principal=await authenticate(token,ct);
            if(principal is null||principal.UserId==Guid.Empty||principal.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!await hasGrant(principal.UserId,ct))return Results.StatusCode(403);
            if(principal.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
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
            var observed=await read(lowerBound,end.Value,ct);
            var firstDay = priorStart.HasValue ? priorFrom : from;
            if (observed.Length > 62 || observed.Any(day => day.Date < firstDay || day.Date > through || day.Recorded <= 0) ||
                observed.Select(day=>day.Date).Distinct().Count()!=observed.Length || !observed.Select(day=>day.Date).SequenceEqual(observed.Select(day=>day.Date).Order()))
                return PortalAvailability.Unavailable();
            var days = observed.Where(x => x.Date >= from).ToArray();
            var priorDays = observed.Where(x => x.Date < from).ToArray();
            var previous = priorStart.HasValue ? new
            {
                from = priorFrom,
                through = from.AddDays(-1),
                recordedTotal = priorDays.Length == 0 ? (long?)null : priorDays.Sum(x => x.Recorded)
            } : null;
            // Prepare the bounded response first, but do not disclose any data until both the
            // exact session and global permission have been reconfirmed after the read/export.
            IResult result;
            if (export && format[0] == "print")
                result=Results.Content(GrowthReportExport.CustomerGrowthPrintHtml(from, through,
                    days.Select(d => (d.Date, d.Recorded)).ToArray(), previous?.from, previous?.recordedTotal),
                    "text/html; charset=utf-8");
            else if (export)
                result=Results.File(GrowthReportExport.CustomerGrowthXlsx(from, through,
                    days.Select(d => (d.Date, d.Recorded)).ToArray(), previous?.from, previous?.recordedTotal),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "customer-growth.xlsx");
            else
                result=Results.Ok(new { from, through, timeZone = "Asia/Tehran", coverage = "recordedEventsOnly",
                    recordedTotal = days.Length == 0 ? (long?)null : days.Sum(x => x.Recorded), daily = days.Select(d=>new {date=d.Date,recorded=d.Recorded}), previous });
            var current=await authenticate(token,ct);
            if(current is null||current.UserId!=principal.UserId||current.ExpiresUtc!=principal.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!await hasGrant(current.UserId,ct))return Results.StatusCode(403);
            if(current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(export&&format[0]=="print")
            {
                http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
            }
            return result;
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        catch(OverflowException){return PortalAvailability.Unavailable();}
    }

    internal static IQueryable<ObservedDay> Query(KafeDbContext db,DateTimeOffset lowerBound,DateTimeOffset end)
    {
            var kind = CustomerSessions.RegistrationAuditKind;
            var action = CustomerSessions.RegistrationAuditAction;
            var lengthKind = kind.Length * 2;  // Audit schema uses nvarchar; reject SQL's space-padded equality.
            var lengthAction = action.Length * 2;
            var firstSeen = db.Set<AuditRecord>().AsNoTracking().Where(a => a.BranchId == null &&
                    a.ActorId == null && a.ReasonCode == null && a.TargetId != Guid.Empty && a.RecordedUtc < end &&
                    EF.Functions.Collate(a.TargetKind, Exact) == kind && EF.Functions.DataLength(a.TargetKind) == lengthKind &&
                    EF.Functions.Collate(a.Action, Exact) == action && EF.Functions.DataLength(a.Action) == lengthAction)
                .GroupBy(a => a.TargetId).Select(group => group.Min(row => row.RecordedUtc));
            return firstSeen.Where(utc => utc >= lowerBound)
                .GroupBy(utc => DateOnly.FromDateTime(EF.Functions.AtTimeZone(utc, "Iran Standard Time").Date))
                .Select(group => new {Date=group.Key,Recorded=group.LongCount()})
                .OrderBy(x => x.Date).Take(63).Select(x=>new ObservedDay(x.Date,x.Recorded));
    }
    private static Task<ObservedDay[]> ReadAsync(KafeDbContext db,DateTimeOffset lowerBound,DateTimeOffset end,CancellationToken ct)=>
        Query(db,lowerBound,end).ToArrayAsync(ct);
}
