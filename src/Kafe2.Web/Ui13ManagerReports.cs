using System.Data;
using System.Globalization;
using Kafe2.Application.Growth;
using Kafe2.Domain.Trading;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Read-only manager report. The caller must be authenticated as Manager and have Reports.Branch on each row.</summary>
internal static class Ui13ManagerReports
{
    private const string Exact = "Latin1_General_100_BIN2";
    private const string ReportPermission = "Reports.Branch";
    private const int PageSize = 100;
    private const int ActivitySize = 20;
    private const int MarketerSize = 50;
    private static readonly TimeZoneInfo BushehrTime = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    internal static void Map(RouteGroupBuilder manager, string managerCookie)
    {
        Ui13CustomerGrowthReport.Map(manager, managerCookie);
        Ui13ManagerFinance.Map(manager, managerCookie);
        Ui13ManagerLayouts.Map(manager, managerCookie);
        Ui13ManagerChartPolicyAccess.Map(manager, managerCookie);
        manager.MapGet("/reports/access", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var bearer = http.Request.Cookies[managerCookie];
            var principal = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
            if (!Fresh(principal, clock)) return Results.Unauthorized();
            var allowed = await Scope(db, principal!.UserId, ReportPermission).AnyAsync(ct) ||
                await Ui13CustomerGrowthReport.GlobalGrant(db, principal.UserId, ct);
            if (!Fresh(principal, clock)) return Results.Unauthorized();
            if (!allowed) return Results.StatusCode(403);
            var current = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
            var denied = await ReportFence(principal, current, actor => ReportAccess(db, actor, ct), clock);
            return denied ?? Results.NoContent();
        });
        manager.MapGet("/reports", async (HttpContext http, OrganizationSessions sessions, KafeDbContext db, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var bearer = http.Request.Cookies[managerCookie];
            if (!OrganizationSessions.IsPortalBearer(bearer, OrganizationPortalRole.Manager)) return Results.Unauthorized();
            // The aggregate and activity subqueries may touch different grant rows.
            // Retain the report scope and relevant grants in one serializable read
            // transaction, then recheck the same session and filtered scope.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var principal = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
            if (!Fresh(principal, clock)) return Results.Unauthorized();
            var actor = principal!.UserId;

            var query = http.Request.Query;
            var export = query.TryGetValue("format", out var format);
            if ((export && (format.Count != 1 || format[0] is not ("xlsx" or "print"))) ||
                query.Count != (query.ContainsKey("branchId") ? 3 : 2) + (export ? 1 : 0) ||
                query["from"].Count != 1 || query["through"].Count != 1 ||
                !DateOnly.TryParseExact(query["from"][0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
                !DateOnly.TryParseExact(query["through"][0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var through) ||
                from.Year < 1900 || through.Year > 9998 || through < from || through.DayNumber - from.DayNumber >= 31)
                return Results.BadRequest();

            var start = ToUtc(from);
            var end = ToUtc(through.AddDays(1));
            if (start is null || end is null) return Results.BadRequest();
            var scoped = Scope(db, actor, ReportPermission);
            if (!await scoped.AnyAsync(ct)) return Results.StatusCode(403);
            if (!Fresh(principal, clock)) return Results.Unauthorized();
            if (query.TryGetValue("branchId", out var filter))
            {
                if (filter.Count != 1 || !Guid.TryParseExact(filter[0], "D", out var branchId) ||
                    !await scoped.AnyAsync(id => id == branchId, ct))
                    return Results.BadRequest();
                scoped = scoped.Where(id => id == branchId);
            }
            async Task<IResult> Finish(IResult result)
            {
                var current = await sessions.AuthenticateForPortalAsync(bearer, OrganizationPortalRole.Manager, ct);
                var denied = await ReportFence(principal, current, _ => scoped.AnyAsync(ct), clock);
                if (denied is not null) return denied;
                if (!Fresh(principal, clock)) return Results.Unauthorized();
                await tx.CommitAsync(ct);
                if (!Fresh(principal, clock)) return Results.Unauthorized();
                return result;
            }

            var priorFrom = from.AddDays(-(through.DayNumber - from.DayNumber + 1));
            var priorStart = priorFrom.Year >= 1900 ? ToUtc(priorFrom) : null;
            var bookings = db.Bookings.Where(r => r.StartsUtc >= start.Value && r.StartsUtc < end.Value);
            var priorBookings = db.Bookings.Where(r => r.StartsUtc >= (priorStart ?? start.Value) && r.StartsUtc < start.Value);
            var rows = await (from branch in db.Branches.AsNoTracking()
                where scoped.Contains(branch.Id)
               orderby branch.Name, branch.Id
                select new
                {
                    branch.Id,
                    branch.Name,
                    bookingRecords = bookings.Count(r => r.BranchId == branch.Id),
                    previousBookingRecords = priorStart.HasValue ? (int?)priorBookings.Count(r => r.BranchId == branch.Id) : null,
                    arrived = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Arrived),
                    cancelled = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Cancelled),
                    noShow = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.NoShow),
                    held = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Held),
                    confirmed = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Confirmed),
                    expired = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Expired),
                    transferred = bookings.Count(r => r.BranchId == branch.Id && r.State == BookingState.Transferred)
                }).Take(PageSize + 1).ToListAsync(ct);
            if (export)
            {
                if (rows.Count == 0) return Results.StatusCode(StatusCodes.Status403Forbidden);
                var previousStart = priorStart.HasValue ? (DateOnly?)priorFrom : null;
                var previousEnd = priorStart.HasValue ? (DateOnly?)from.AddDays(-1) : null;
                var limited = rows.Count > PageSize;
                var lines = rows.Take(PageSize).Select(row => new BookingExportLine(row.Name, row.bookingRecords,
                    row.previousBookingRecords, row.arrived, row.cancelled, row.noShow, row.held, row.confirmed,
                    row.expired, row.transferred)).ToArray();
                if (format[0] == "print")
                {
                    http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                    http.Response.Headers["Referrer-Policy"] = "no-referrer";
                    return await Finish(Results.Content(GrowthReportExport.BookingPrintHtml(from, through, previousStart, previousEnd,
                        limited, lines), "text/html; charset=utf-8"));
                }
                return await Finish(Results.File(GrowthReportExport.BookingXlsx(from, through, previousStart, previousEnd, limited, lines),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "branch-booking-report.xlsx"));
            }
            // This operational feed is not a generic audit log. Authorize the same branch and
            // date range as the main report; exclude records not targeting the branch itself.
            const string exact = Exact;
            // Location approval is a separate permission; reporting alone must not disclose it.
            var mapApprovalBranches = Scope(db, actor, "Branch.MapApprove");
            var decisions = from audit in db.Set<AuditRecord>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on audit.BranchId equals (Guid?)branch.Id
                where scoped.Contains(branch.Id) && audit.TargetId == branch.Id &&
                      audit.RecordedUtc >= start.Value && audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == "Branch" && EF.Functions.DataLength(audit.TargetKind) == 12 &&
                      ((EF.Functions.Collate(audit.Action, exact) == "ApproveBusiness" && EF.Functions.DataLength(audit.Action) == 30) ||
                       (EF.Functions.Collate(audit.Action, exact) == "RejectBusiness" && EF.Functions.DataLength(audit.Action) == 28) ||
                       (EF.Functions.Collate(audit.Action, exact) == "RequestCorrections" && EF.Functions.DataLength(audit.Action) == 36) ||
                       (EF.Functions.Collate(audit.Action, exact) == "SuspendBranch" && EF.Functions.DataLength(audit.Action) == 26) ||
                       (EF.Functions.Collate(audit.Action, exact) == "ResumeBranch" && EF.Functions.DataLength(audit.Action) == 24) ||
                       (mapApprovalBranches.Contains(branch.Id) && EF.Functions.Collate(audit.Action, exact) == "ApproveMap" &&
                        EF.Functions.DataLength(audit.Action) == 20))
                select new { branchName = branch.Name, audit.RecordedUtc, audit.Action, sortId = audit.Id };
            // Use the first exact registration by the recorded recruiting marketer. An audit
            // replay in a later interval does not move the registration date or add a new row.
            var registrations = from audit in db.Set<AuditRecord>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on audit.BranchId equals (Guid?)branch.Id
                join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                where scoped.Contains(branch.Id) && business.RecruitedById.HasValue &&
                      audit.ActorId == business.RecruitedById && audit.TargetId == branch.Id &&
                      audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == "Branch" && EF.Functions.DataLength(audit.TargetKind) == 12 &&
                      EF.Functions.Collate(audit.Action, exact) == "BranchRegistered" && EF.Functions.DataLength(audit.Action) == 32
                group audit by new { branch.Id, branch.Name, audit.Action } into events
                select new { branchName = events.Key.Name, RecordedUtc = events.Min(row => row.RecordedUtc),
                    events.Key.Action, sortId = events.Key.Id };
            registrations = registrations.Where(row => row.RecordedUtc >= start.Value);
            // Offer decisions require both reporting and offer-review scope on the same branch.
            var offerReview = Scope(db, actor, "Offers.Review");
            var offerDecisions = from audit in db.Set<AuditRecord>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on audit.BranchId equals (Guid?)branch.Id
                join offer in db.Set<BranchOffer>().AsNoTracking() on audit.TargetId equals offer.Id
                where scoped.Contains(branch.Id) && offerReview.Contains(branch.Id) && offer.BranchId == branch.Id &&
                      audit.RecordedUtc >= start.Value && audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == "BranchOffer" && EF.Functions.DataLength(audit.TargetKind) == 22 &&
                      ((EF.Functions.Collate(audit.Action, exact) == "OfferApproved" && EF.Functions.DataLength(audit.Action) == 26 &&
                        audit.ActorId.HasValue && audit.CorrelationId != Guid.Empty) ||
                       (EF.Functions.Collate(audit.Action, exact) == "OfferRejected" && EF.Functions.DataLength(audit.Action) == 26) ||
                       (EF.Functions.Collate(audit.Action, exact) == "OfferStopped" && EF.Functions.DataLength(audit.Action) == 24))
                select new { branchName = branch.Name, audit.RecordedUtc, audit.Action, sortId = audit.Id };
            // A financial decision is shown only when the branch report and review grants intersect,
            // and only if the stored audit matches the resolved case and its exact purchase.
            var noShowReview = Scope(db, actor, NoShowRefundWriter.Permission);
            var noShowDecisions = from audit in db.Set<AuditRecord>().AsNoTracking()
                join review in db.Set<PurchaseCase>().AsNoTracking() on audit.TargetId equals review.Id
                join purchase in db.Set<Purchase>().AsNoTracking() on review.PurchaseId equals purchase.Id
                join branch in db.Branches.AsNoTracking() on purchase.BranchId equals branch.Id
                where scoped.Contains(branch.Id) && noShowReview.Contains(branch.Id) && audit.BranchId == branch.Id &&
                      review.Kind == CaseKind.NoShowRefund && audit.CorrelationId == review.Id &&
                      review.DecidedById.HasValue && audit.ActorId == review.DecidedById && audit.RecordedUtc == review.ResolvedUtc &&
                      audit.RecordedUtc >= start.Value && audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == "PurchaseCase" && EF.Functions.DataLength(audit.TargetKind) == 24 &&
                      ((review.State == ReviewState.Accepted && EF.Functions.Collate(audit.Action, exact) == "NoShowRefundApproved" &&
                        EF.Functions.DataLength(audit.Action) == 40) ||
                       (review.State == ReviewState.Rejected && EF.Functions.Collate(audit.Action, exact) == "NoShowRefundRejected" &&
                        EF.Functions.DataLength(audit.Action) == 40))
                group audit by new { branch.Id, branch.Name, audit.TargetId, audit.Action, audit.RecordedUtc } into events
                select new { branchName = events.Key.Name, events.Key.RecordedUtc, events.Key.Action, sortId = events.Key.TargetId };
            // A correction is shown only when the immutable replacement and previous revision substantiate it.
            var invoicesAllowed = Scope(db, actor, InvoiceIssueWriter.ResolvePermission);
            var invoiceRows = db.Set<PurchaseInvoice>().AsNoTracking();
            var invoiceCorrections = from audit in db.Set<AuditRecord>().AsNoTracking()
                join invoice in invoiceRows on audit.TargetId equals invoice.Id
                join purchase in db.Set<Purchase>().AsNoTracking() on invoice.PurchaseId equals purchase.Id
                join branch in db.Branches.AsNoTracking() on purchase.BranchId equals branch.Id
                where scoped.Contains(branch.Id) && invoicesAllowed.Contains(branch.Id) && audit.BranchId == branch.Id &&
                      audit.ActorId == invoice.IssuedById && audit.CorrelationId != Guid.Empty &&
                      audit.RecordedUtc == invoice.IssuedUtc && audit.RecordedUtc >= start.Value && audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == "PurchaseInvoice" && EF.Functions.DataLength(audit.TargetKind) == 30 &&
                      EF.Functions.Collate(audit.Action, exact) == "InvoiceCorrected" && EF.Functions.DataLength(audit.Action) == 32 &&
                      invoice.Revision > 1 && invoiceRows.Any(older => older.PurchaseId == invoice.PurchaseId &&
                          older.Revision == invoice.Revision - 1 && older.State == InvoiceState.Superseded &&
                          older.IssuedUtc <= invoice.IssuedUtc)
                group audit by new { branch.Id, branch.Name, audit.TargetId, audit.Action, audit.RecordedUtc } into events
                select new { branchName = events.Key.Name, events.Key.RecordedUtc, events.Key.Action, sortId = events.Key.TargetId };
            // Report submitted delegation commands, not current assignments. A revoke or an
            // eligibility change need not erase history. No account or capability is projected.
            var delegationScope = Scope(db, actor, "Roles.AssignMarketer");
            const string delegationKind = Ui13ManagerMarketerDelegation.Kind;
            const string delegationGrant = Ui13ManagerMarketerDelegation.GrantAction;
            const string delegationRevoke = Ui13ManagerMarketerDelegation.RevokeAction;
            var delegations = from audit in db.Set<AuditRecord>().AsNoTracking()
                join branch in db.Branches.AsNoTracking() on audit.BranchId equals (Guid?)branch.Id
                join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                where scoped.Contains(branch.Id) && delegationScope.Contains(branch.Id) && business.Type == VenueType.Cafe &&
                      audit.TargetId != audit.ActorId && audit.CorrelationId != Guid.Empty &&
                      db.Users.Any(u => u.Id == audit.TargetId) && db.Users.Any(u => u.Id == audit.ActorId) &&
                      audit.RecordedUtc >= start.Value && audit.RecordedUtc < end.Value &&
                      EF.Functions.Collate(audit.TargetKind, exact) == delegationKind &&
                        EF.Functions.DataLength(audit.TargetKind) == delegationKind.Length * 2 &&
                      ((EF.Functions.Collate(audit.Action, exact) == delegationGrant && EF.Functions.DataLength(audit.Action) == delegationGrant.Length * 2) ||
                       (EF.Functions.Collate(audit.Action, exact) == delegationRevoke && EF.Functions.DataLength(audit.Action) == delegationRevoke.Length * 2)) &&
                      ((EF.Functions.Collate(audit.ReasonCode!, exact) == "Offers.Draft" && EF.Functions.DataLength(audit.ReasonCode!) == 24) ||
                       (EF.Functions.Collate(audit.ReasonCode!, exact) == "Commission.Configure" && EF.Functions.DataLength(audit.ReasonCode!) == 40))
                group audit by new { branch.Id, branch.Name, audit.ActorId, audit.TargetId, audit.CorrelationId, audit.Action, audit.RecordedUtc } into events
                select new { branchName = events.Key.Name, events.Key.RecordedUtc, events.Key.Action, sortId = events.Key.CorrelationId };
            var activity = await decisions.Concat(registrations).Concat(offerDecisions).Concat(noShowDecisions).Concat(invoiceCorrections).Concat(delegations)
                .OrderByDescending(row => row.RecordedUtc).ThenBy(row => row.branchName).ThenBy(row => row.sortId)
                .Take(ActivitySize + 1).ToListAsync(ct);
            var recentActivity = new { truncated = activity.Count > ActivitySize,
                items = activity.Take(ActivitySize).Select(row => new { row.branchName, recordedUtc = row.RecordedUtc.ToUniversalTime(),
                    action = row.Action switch
                    {
                        "BranchRegistered" => "branchRegistered",
                        "ApproveBusiness" => "branchApproved",
                        "ApproveMap" => "branchMapApproved",
                        "RejectBusiness" => "branchRejected",
                        "RequestCorrections" => "branchCorrectionsRequested",
                        "SuspendBranch" => "branchSuspended",
                        "ResumeBranch" => "branchResumed",
                        "OfferApproved" => "offerApproved",
                        "OfferRejected" => "offerRejected",
                        "OfferStopped" => "offerStopped",
                        "NoShowRefundApproved" => "noShowRefundApproved",
                        "NoShowRefundRejected" => "noShowRefundRejected",
                        "InvoiceCorrected" => "invoiceCorrected",
                        delegationGrant => "marketerDelegationSubmitted",
                        delegationRevoke => "marketerRevocationSubmitted",
                        _ => throw new InvalidOperationException("Unexpected operational audit action.")
                    } }) };
            // Introductions are historical; explicit current branch grants have no grant timestamp.
            // These are cafe counts under distinct definitions, so one branch may appear in both totals.
            var cafeBranches = from branch in db.Branches.AsNoTracking()
                               join business in db.Businesses.AsNoTracking() on branch.BusinessId equals business.Id
                               where business.Type == VenueType.Cafe && scoped.Contains(branch.Id)
                               select new { branch.Id, branch.CityId, business.RecruitedById };
            // Match the activity feed: anchor each introduction to its earliest exact
            // registration before the interval end, not a later replay-looking audit.
            var firstIntroductions = from branch in cafeBranches
                                     join audit in db.Set<AuditRecord>().AsNoTracking() on (Guid?)branch.Id equals audit.BranchId
                                     where branch.RecruitedById.HasValue && audit.TargetId == branch.Id &&
                                           audit.ActorId == branch.RecruitedById && audit.RecordedUtc < end.Value &&
                                           EF.Functions.Collate(audit.TargetKind, exact) == "Branch" && EF.Functions.DataLength(audit.TargetKind) == 12 &&
                                           EF.Functions.Collate(audit.Action, exact) == "BranchRegistered" && EF.Functions.DataLength(audit.Action) == 32
                                     group audit by new { branch.Id, branch.RecruitedById } into events
                                     select new { Marketer = events.Key.RecruitedById!.Value, Branch = events.Key.Id,
                                         First = events.Min(row => row.RecordedUtc) };
            var introductions = firstIntroductions.Where(row => row.First >= start.Value)
                .Select(row => new { row.Marketer, row.Branch, Introduced = true });
            var grants = from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
                         join role in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals role.RoleId
                         select new { assignment.UserId, assignment.CityId, assignment.BranchId, role.PermissionKey };
            var assignments = (from branch in cafeBranches
                               join grant in grants on (Guid?)branch.Id equals grant.BranchId
                               where ((EF.Functions.Collate(grant.PermissionKey, Exact) == "Offers.Draft" && EF.Functions.DataLength(grant.PermissionKey) == 24) ||
                                      (EF.Functions.Collate(grant.PermissionKey, Exact) == "Commission.Configure" && EF.Functions.DataLength(grant.PermissionKey) == 40)) &&
                                     grants.Any(scope => scope.UserId == grant.UserId &&
                                          EF.Functions.Collate(scope.PermissionKey, Exact) == "Branch.RegisterMarketer" && EF.Functions.DataLength(scope.PermissionKey) == "Branch.RegisterMarketer".Length * 2 &&
                                          ((scope.CityId == null && scope.BranchId == null) || scope.CityId == branch.CityId || scope.BranchId == branch.Id))
                               select new { Marketer = grant.UserId, Branch = branch.Id, Introduced = false }).Distinct();
            var marketerRows = await introductions.Concat(assignments).GroupBy(row => row.Marketer)
                .Select(group => new { Marketer = group.Key, Introduced = group.LongCount(row => row.Introduced),
                    Assigned = group.LongCount(row => !row.Introduced) })
                .OrderByDescending(row => row.Introduced).ThenByDescending(row => row.Assigned).ThenBy(row => row.Marketer)
                .Take(MarketerSize + 1).ToListAsync(ct);
            // Ordinals only distinguish rows in this result. An identity or login is not an allowed label.
            var marketerComparison = new { introducedDateBasis = "branchRegistration", assignmentBasis = "currentBranchGrant",
                truncated = marketerRows.Count > MarketerSize, items = marketerRows.Take(MarketerSize)
                    .Select((row, i) => new { ordinal = i + 1, row.Introduced, row.Assigned }) };
            return await Finish(Results.Ok(new { from, through, timeZone = BushehrTime.Id,
                previousFrom = priorStart.HasValue ? (DateOnly?)priorFrom : null,
                previousThrough = priorStart.HasValue ? (DateOnly?)from.AddDays(-1) : null,
                branches = rows.Take(PageSize), truncated = rows.Count > PageSize, recentActivity, marketerComparison, profitStatus = "notCalculated" }));
        });
    }

    private static bool Fresh(OrganizationSessionPrincipal? principal, TimeProvider clock) =>
        principal is not null && principal.UserId != Guid.Empty && principal.ExpiresUtc > clock.GetUtcNow();

    internal static async Task<IResult?> ReportFence(OrganizationSessionPrincipal? original,
        OrganizationSessionPrincipal? current, Func<Guid, Task<bool>> hasScope, TimeProvider clock)
    {
        if (!Fresh(original, clock) || current is null || original!.UserId != current.UserId ||
            original.ExpiresUtc != current.ExpiresUtc || !Fresh(current, clock)) return Results.Unauthorized();
        var allowed = await hasScope(current.UserId);
        if (!Fresh(current, clock)) return Results.Unauthorized();
        return allowed ? null : Results.StatusCode(403);
    }

    private static async Task<bool> ReportAccess(KafeDbContext db, Guid actor, CancellationToken ct) =>
        await Scope(db, actor, ReportPermission).AnyAsync(ct) ||
        await Ui13CustomerGrowthReport.GlobalGrant(db, actor, ct);

    // Keep exact permission matching local to this report. Other modules using
    // BranchAccessReader retain their existing contract.
    internal static IQueryable<Guid> Scope(KafeDbContext db, Guid actor, string permission) =>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId == actor && EF.Functions.Collate(grant.PermissionKey, Exact) == permission &&
             EF.Functions.DataLength(grant.PermissionKey) == permission.Length * 2 &&
             ((assignment.BranchId == null && assignment.CityId == null) ||
               assignment.BranchId == branch.Id || assignment.CityId == branch.CityId)
         select branch.Id).Distinct();

    internal static DateTimeOffset? ToUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        if (BushehrTime.IsInvalidTime(local))
        {
            // Historical clock transitions sometimes skipped local midnight.
            var limit = local.AddHours(3);
            do { local = local.AddMinutes(1); } while (local < limit && BushehrTime.IsInvalidTime(local));
            if (BushehrTime.IsInvalidTime(local)) return null;
        }
        // On repeated midnight include its first occurrence, so adjacent report periods never overlap.
        if (BushehrTime.IsAmbiguousTime(local))
            return new DateTimeOffset(local, BushehrTime.GetAmbiguousTimeOffsets(local).Max()).ToUniversalTime();
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, BushehrTime));
    }
}
