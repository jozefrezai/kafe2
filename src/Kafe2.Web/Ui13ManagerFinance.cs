using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using Kafe2.Domain.Trading;
using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Kafe2.Web;

/// <summary>Reports posted platform revenue only, not cash received, payable balance, or profit.</summary>
internal static class Ui13ManagerFinance
{
    internal const string Permission = "Reports.Finance";

    private const string Exact="Latin1_General_100_BIN2";
    // Temporary conservative bound for an unfiltered aggregate; never return partial totals.
    // A selected branch still uses exactly one ID. EF10 expands captured IDs as SQL parameters.
    internal const int ScopeLimit=512;
    internal sealed record Snapshot(bool AnyAllowed,Guid[] Branches);
    internal sealed record ReportFilter(DateOnly From,DateOnly Through,DateTimeOffset Start,DateTimeOffset End,Guid? Branch,string? Format);
    internal static void Map(RouteGroupBuilder manager, string managerCookie)
    {
        manager.MapGet("/reports/finance", (HttpContext http,OrganizationSessions sessions,KafeDbContext db,TimeProvider clock,CancellationToken ct)=>
            HandleAsync(http,http.Request.Cookies[managerCookie],clock,
                (token,stop)=>sessions.AuthenticateForPortalAsync(token,OrganizationPortalRole.Manager,stop),
                (actor,branch,stop)=>CaptureAsync(db,actor,branch,stop),
                (actor,ids,filter,stop)=>ReadAsync(http,db,ConfinedScope(db,actor,ids),filter,stop),
                (actor,ids,stop)=>StillAllowedAsync(db,actor,ids,stop),ct));
    }
    internal static async Task<IResult> HandleAsync(HttpContext http,string? token,TimeProvider clock,
        Func<string?,CancellationToken,Task<OrganizationSessionPrincipal?>> authenticate,
        Func<Guid,Guid?,CancellationToken,Task<Snapshot>> capture,
        Func<Guid,Guid[],ReportFilter,CancellationToken,Task<IResult>> read,
        Func<Guid,Guid[],CancellationToken,Task<bool>> stillAllowed,CancellationToken ct)
    {
        http.Response.Headers.CacheControl="private, no-store";
        if(!HttpMethods.IsGet(http.Request.Method))return Results.StatusCode(405);
        if(!http.Request.IsHttps)return PortalAvailability.Unavailable();
        var origin=http.Request.Headers.Origin;
        if(origin.Count!=0&&(origin.Count!=1||!string.Equals(origin[0],$"https://{http.Request.Host.Value}",StringComparison.Ordinal)))return Results.StatusCode(403);
        if(string.IsNullOrEmpty(token))return Results.Unauthorized();
        try
        {
            var actor=await authenticate(token,ct);
            if(actor is null||actor.UserId==Guid.Empty||actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            var q=http.Request.Query;
            var export=q.TryGetValue("format",out var format);
            if((export&&(format.Count!=1||format[0] is not("xlsx" or "print" or "settlement-print" or "settlement-xlsx" or "invoice-print" or "invoice-xlsx" or "sales-print" or "sales-xlsx")))||
                q.Count!=(q.ContainsKey("branchId")?3:2)+(export?1:0)||q["from"].Count!=1||q["through"].Count!=1||
                !DateOnly.TryParseExact(q["from"][0],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var from)||
                !DateOnly.TryParseExact(q["through"][0],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var through)||
                from.Year<1900||through.Year>9998||through<from||through.DayNumber-from.DayNumber>=31)return Results.BadRequest();
            Guid? branch=null;
            if(q.TryGetValue("branchId",out var filter))
            {
                if(filter.Count!=1||!Guid.TryParseExact(filter[0],"D",out var selected)||selected==Guid.Empty)return Results.BadRequest();
                branch=selected;
            }
            var start=Ui13ManagerReports.ToUtc(from);var end=Ui13ManagerReports.ToUtc(through.AddDays(1));
            if(start is null||end is null)return Results.BadRequest();
            var snapshot=await capture(actor.UserId,branch,ct);
            if(actor.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!snapshot.AnyAllowed)return Results.StatusCode(403);
            if(snapshot.Branches.Length==0)return branch.HasValue?Results.BadRequest():PortalAvailability.Unavailable();
            if(snapshot.Branches.Length>ScopeLimit||snapshot.Branches.Any(id=>id==Guid.Empty)||snapshot.Branches.Distinct().Count()!=snapshot.Branches.Length||
                branch.HasValue&&(snapshot.Branches.Length!=1||snapshot.Branches[0]!=branch))return PortalAvailability.Unavailable();
            // Every aggregate applies the same initially authorized branch set (plus live grants).
            // Never disclose partial totals if a branch has left the set by the final scope check.
            var ids=snapshot.Branches.ToArray();
            var result=await read(actor.UserId,ids.ToArray(),new(from,through,start.Value,end.Value,branch,export?format[0]:null),ct);
            var current=await authenticate(token,ct);
            if(current is null||current.UserId!=actor.UserId||current.ExpiresUtc!=actor.ExpiresUtc||current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            if(!await stillAllowed(current.UserId,ids,ct))return Results.StatusCode(403);
            if(current.ExpiresUtc<=clock.GetUtcNow())return Results.Unauthorized();
            return result;
        }
        catch(DbException){return PortalAvailability.Unavailable();}
        catch(InvalidOperationException){return PortalAvailability.Unavailable();}
        catch(OverflowException){return PortalAvailability.Unavailable();}
    }
    internal static IQueryable<Guid> GrantScope(KafeDbContext db,Guid actor,string permission)=>
        (from branch in db.Branches.AsNoTracking()
         from assignment in db.Set<ScopedRoleAssignment>().AsNoTracking()
         join grant in db.Set<RolePermission>().AsNoTracking() on assignment.RoleId equals grant.RoleId
         where assignment.UserId==actor&&EF.Functions.Collate(grant.PermissionKey,Exact)==permission&&
            EF.Functions.DataLength(grant.PermissionKey)==permission.Length*2&&
            ((assignment.BranchId==null&&assignment.CityId==null)||assignment.BranchId==branch.Id||assignment.CityId==branch.CityId)
         select branch.Id).Distinct();
    internal static IQueryable<Guid> Scope(KafeDbContext db,Guid actor)=>GrantScope(db,actor,"Reports.Branch").Intersect(GrantScope(db,actor,Permission));
    internal static IQueryable<Guid> ConfinedScope(KafeDbContext db,Guid actor,Guid[] ids)=>Scope(db,actor).Where(id=>ids.Contains(id));
    private static async Task<Snapshot> CaptureAsync(KafeDbContext db,Guid actor,Guid? branch,CancellationToken ct)
    {
        var scope=Scope(db,actor);
        if(branch is {} selected)
        {
            var ids=await scope.Where(id=>id==selected).ToArrayAsync(ct);
            return new(ids.Length!=0||await scope.AnyAsync(ct),ids);
        }
        var all=await scope.OrderBy(id=>id).Take(ScopeLimit+1).ToArrayAsync(ct);
        return new(all.Length!=0,all);
    }
    private static async Task<bool> StillAllowedAsync(KafeDbContext db,Guid actor,Guid[] ids,CancellationToken ct)=>
        await ConfinedScope(db,actor,ids).CountAsync(ct)==ids.Length;
    private static async Task<IResult> ReadAsync(HttpContext http,KafeDbContext db,IQueryable<Guid> scoped,ReportFilter filter,CancellationToken ct)
    {
            var from=filter.From;var through=filter.Through;var start=(DateTimeOffset?)filter.Start;var end=(DateTimeOffset?)filter.End;
            var export=filter.Format is not null;var format=filter.Format;
            var recordedPurchases = db.Set<Purchase>().AsNoTracking()
                .Where(p => scoped.Contains(p.BranchId) && p.PurchasedUtc >= start.Value && p.PurchasedUtc < end.Value);
            if (export && (format is "settlement-print" or "settlement-xlsx" or "invoice-print" or "invoice-xlsx"))
            {
                string? branchName = null;
                if (filter.Branch.HasValue)
                {
                    branchName = await db.Branches.AsNoTracking().Where(branch => scoped.Contains(branch.Id))
                        .Select(branch => branch.Name).SingleOrDefaultAsync(ct);
                    if (branchName is null) return Results.BadRequest();
                }
                if (format is "invoice-print" or "invoice-xlsx")
                {
                    var invoiceRows = InvoiceRows(await ReadLatestInvoices(db, recordedPurchases, ct));
                    if (format == "invoice-xlsx")
                        return Results.File(GrowthReportExport.LatestInvoiceCountsXlsx(from, through, branchName, invoiceRows),
                            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "latest-invoice-counts.xlsx");
                    StaticPrintHeaders(http);
                    return Results.Content(CountsPrintHtml(from, through, branchName, invoiceRows, "وضعیت فعلی آخرین فاکتور سفارش‌ها",
                        "مبنا تاریخ ثبت سفارش است؛ هر سفارش یک‌بار در وضعیت فعلی آخرین فاکتور شمارش می‌شود. این گزارش وضعیت پرداخت نیست.",
                        "خلاصهٔ وضعیت آخرین فاکتور", "تعداد سفارش"),
                        "text/html; charset=utf-8");
                }
                var stateCounts = await ReadSettlementCounts(db, scoped, start.Value, end.Value, ct);
                if (format == "settlement-xlsx")
                    return Results.File(GrowthReportExport.SettlementCountsXlsx(from, through, branchName, SettlementRows(stateCounts)),
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "settlement-counts.xlsx");
                StaticPrintHeaders(http);
                return Results.Content(CountsPrintHtml(from, through, branchName, SettlementRows(stateCounts),
                    "خلاصهٔ وضعیت فعلی تسویه‌ها", "مبنا تاریخ واجد شرایط شدن برای تسویه است؛ شمارش وضعیت فعلی درخواست‌ها، نه زمان پرداخت یا مبلغ.",
                    "خلاصهٔ تعداد تسویه‌ها", "تعداد درخواست"), "text/html; charset=utf-8");
            }
            var posted = from d in db.Set<LedgerDocument>().AsNoTracking()
                         join p in db.Set<Purchase>().AsNoTracking() on d.PurchaseId equals (Guid?)p.Id
                         join e in db.Set<LedgerEntry>().AsNoTracking() on d.Id equals e.DocumentId
                         join a in db.Set<LedgerAccount>().AsNoTracking() on e.AccountId equals a.Id
                         where scoped.Contains(p.BranchId) && d.CreatedUtc >= start.Value && d.CreatedUtc < end.Value
                               && a.Kind == LedgerAccountKind.PlatformRevenue && a.BranchId == null && a.CustomerId == null
                         select new {
                             Day = DateOnly.FromDateTime(EF.Functions.AtTimeZone(d.CreatedUtc, "Iran Standard Time").Date),
                             Delta = e.Side == EntrySide.Credit ? (decimal)e.AmountRial : -(decimal)e.AmountRial
                         };
            // One database aggregation; return one exact value per requested local date, including zero days.
            var daily = await posted.GroupBy(x => x.Day)
                .Select(g => new { Day = g.Key, Net = g.Sum(x => x.Delta) })
                .ToDictionaryAsync(x => x.Day, x => x.Net, ct);
            if (daily.Keys.Any(day => day < from || day > through))
                return Results.Problem("The finance reporting time zone is inconsistent.");
            if (export && format is not ("sales-print" or "sales-xlsx"))
            {
                string? branchName = null;
                if (filter.Branch.HasValue)
                {
                    branchName = await db.Branches.AsNoTracking().Where(branch => scoped.Contains(branch.Id))
                        .Select(branch => branch.Name).SingleOrDefaultAsync(ct);
                    if (branchName is null) return Results.BadRequest();
                }
                var financeDays = Enumerable.Range(0, through.DayNumber - from.DayNumber + 1)
                    .Select(from.AddDays).Select(date => (date, daily.GetValueOrDefault(date))).ToArray();
                if (format == "print")
                {
                    http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
                    http.Response.Headers["Referrer-Policy"] = "no-referrer";
                    return Results.Content(GrowthReportExport.PlatformRevenuePrintHtml(from, through, branchName, financeDays),
                        "text/html; charset=utf-8");
                }
                return Results.File(GrowthReportExport.PlatformRevenueXlsx(from, through, branchName, financeDays),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "platform-net-revenue.xlsx");
            }
            var series = Enumerable.Range(0, through.DayNumber - from.DayNumber + 1)
                .Select(i => from.AddDays(i))
                .Select(date => new { date, platformRevenueNetRial = FormatRial(daily.GetValueOrDefault(date)) })
                .ToArray();
            // Gross booked checkouts only: the initial purchase and successful on-site additions.
            // Late money moved to a wallet, refunds, settlement, and platform revenue are different events.
            var scopedCheckoutLines = from d in db.Set<LedgerDocument>().AsNoTracking()
                                join p in db.Set<Purchase>().AsNoTracking() on d.PurchaseId equals (Guid?)p.Id
                                join e in db.Set<LedgerEntry>().AsNoTracking() on d.Id equals e.DocumentId
                                join a in db.Set<LedgerAccount>().AsNoTracking() on e.AccountId equals a.Id
                                where scoped.Contains(p.BranchId)
                                      && (d.EventKey.StartsWith("checkout:initial:") || d.EventKey.StartsWith("checkout:increase:"))
                                      && a.Kind == LedgerAccountKind.OrderPrepayment && a.BranchId == null && a.CustomerId == null
                                      && e.Side == EntrySide.Credit
                                select new { d.Id, p.BranchId, d.CreatedUtc, Amount = (decimal)e.AmountRial };
            var checkoutLines = from row in scopedCheckoutLines
                                where row.CreatedUtc >= start.Value && row.CreatedUtc < end.Value
                                let local = EF.Functions.AtTimeZone(row.CreatedUtc, "Iran Standard Time")
                                select new { row.Id, row.BranchId, Day = DateOnly.FromDateTime(local.Date), local.Hour, row.Amount };
            var periodDays = through.DayNumber - from.DayNumber + 1;
            var priorFrom = from.AddDays(-periodDays);
            var priorStart = priorFrom.Year >= 1900 ? Ui13ManagerReports.ToUtc(priorFrom) : null;
            // Keep the prior aggregate exactly on the same permitted checkout entries as the current period.
            var priorGross = priorStart is null ? (decimal?)null : await scopedCheckoutLines
                .Where(x => x.CreatedUtc >= priorStart.Value && x.CreatedUtc < start.Value)
                .SumAsync(x => x.Amount, ct);
            var slices = await checkoutLines.GroupBy(x => new { x.Day, x.Hour }).Select(g => new {
                g.Key.Day, g.Key.Hour, Gross = g.Sum(x => x.Amount), Transactions = g.Select(x => x.Id).Distinct().LongCount()
            }).ToListAsync(ct);
            if (slices.Any(x => x.Day < from || x.Day > through))
                return Results.Problem("The checkout reporting time zone is inconsistent.");
            var salesDays = slices.ToLookup(x => x.Day);
            var salesHours = slices.ToLookup(x => x.Hour);
            var leadingBranches = await (from row in checkoutLines.GroupBy(x => x.BranchId)
                    .Select(g => new { Id = g.Key, Gross = g.Sum(x => x.Amount), Transactions = g.Select(x => x.Id).Distinct().LongCount() })
                join branch in db.Branches.AsNoTracking() on row.Id equals branch.Id
                orderby row.Gross descending, branch.Name, branch.Id
                select new { branch.Id, branch.Name, row.Gross, row.Transactions })
                .Take(101).ToListAsync(ct);
            var grossDays = Enumerable.Range(0, periodDays).Select(offset => from.AddDays(offset))
                .Select(date => (Date: date, Gross: salesDays[date].Sum(x => x.Gross), Transactions: salesDays[date].Sum(x => x.Transactions))).ToArray();
            var grossHours = Enumerable.Range(0, 24).Select(hour => (Hour: hour, Transactions: salesHours[hour].Sum(x => x.Transactions))).ToArray();
            var grossBranches = leadingBranches.Take(100).ToArray();
            if (format is "sales-print" or "sales-xlsx")
            {
                string? branchName = null;
                if (filter.Branch.HasValue)
                {
                    branchName = await db.Branches.AsNoTracking().Where(branch => scoped.Contains(branch.Id))
                        .Select(branch => branch.Name).SingleOrDefaultAsync(ct);
                    if (branchName is null) return Results.BadRequest();
                }
                var branches = grossBranches.Select(x => (x.Name, x.Gross, x.Transactions)).ToArray();
                if (format == "sales-print")
                {
                    StaticPrintHeaders(http);
                    return Results.Content(GrowthReportExport.GrossSalesPrintHtml(from, through, branchName,
                        priorGross.HasValue ? priorFrom : null, priorGross, grossDays, grossHours, branches,
                        leadingBranches.Count > 100), "text/html; charset=utf-8");
                }
                return Results.File(GrowthReportExport.GrossSalesXlsx(from, through, branchName,
                    priorGross.HasValue ? priorFrom : null, priorGross, grossDays, grossHours, branches, leadingBranches.Count > 100),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "gross-checkout-sales.xlsx");
            }
            var sales = new {
                dateBasis = "checkoutPosted",
                previous = priorGross is { } grossBefore ? new { from = priorFrom, through = from.AddDays(-1), grossRial = FormatRial(grossBefore) } : null,
                branchesTruncated = leadingBranches.Count > 100,
                branches = grossBranches.Select(x => new { x.Id, x.Name, grossRial = FormatRial(x.Gross), x.Transactions }),
                grossRial = FormatRial(slices.Sum(x => x.Gross)),
                transactions = slices.Sum(x => x.Transactions),
                daily = grossDays.Select(x => new { date = x.Date, grossRial = FormatRial(x.Gross), transactions = x.Transactions }).ToArray(),
                hourly = grossHours.Select(x => new { hour = x.Hour, transactions = x.Transactions }).ToArray()
            };

            var settlements = await ReadSettlementCounts(db, scoped, start.Value, end.Value, ct);
            // Count gateway attempt rows, not purchase/payment rows; funding from wallet alone has no attempt.
            // These are current gateway states for attempts started in the selected Bushehr window.
            var attemptStates = await GatewayStates(db,scoped,start.Value,end.Value).ToDictionaryAsync(x=>x.State,x=>x.Count,ct);
            var gatewayAttempts = new { dateBasis = "gatewayStarted", total = attemptStates.Values.Sum(),
                created = attemptStates.GetValueOrDefault(PaymentState.Created),
                verifying = attemptStates.GetValueOrDefault(PaymentState.Verifying),
                received = attemptStates.GetValueOrDefault(PaymentState.Received),
                declined = attemptStates.GetValueOrDefault(PaymentState.Declined),
                uncertain = attemptStates.GetValueOrDefault(PaymentState.Uncertain),
                reversed = attemptStates.GetValueOrDefault(PaymentState.Reversed) };
            // Count persisted purchases from the selected local recording dates, not payment attempts or sales.
            // Booking status is current; it can differ from its status when the order was recorded.
            var orderStates = await OrderStates(db,recordedPurchases).ToDictionaryAsync(x=>x.State,x=>x.Count,ct);
            var orders = new { dateBasis = "purchaseRecorded", total = orderStates.Values.Sum(),
                held = orderStates.GetValueOrDefault(BookingState.Held),
                confirmed = orderStates.GetValueOrDefault(BookingState.Confirmed),
                arrived = orderStates.GetValueOrDefault(BookingState.Arrived),
                cancelled = orderStates.GetValueOrDefault(BookingState.Cancelled),
                noShow = orderStates.GetValueOrDefault(BookingState.NoShow),
                expired = orderStates.GetValueOrDefault(BookingState.Expired),
                transferred = orderStates.GetValueOrDefault(BookingState.Transferred) };
            var latestInvoiceStates = await ReadLatestInvoices(db, recordedPurchases, ct);
            return Results.Ok(new { from, through, timeZone = "Asia/Tehran", dateBasis = "ledgerPosted",
                platformRevenueNetRial = FormatRial(daily.Values.Sum()), profitStatus = "notCalculated", daily = series, settlements, sales, gatewayAttempts, orders, latestInvoiceStates });
    }

    internal sealed record StateCount<T>(T State,long Count);
    internal static IQueryable<StateCount<PaymentState>> GatewayStates(KafeDbContext db,IQueryable<Guid> scoped,DateTimeOffset start,DateTimeOffset end)=>
        from attempt in db.Set<GatewayAttempt>().AsNoTracking()
        join payment in db.Set<PurchasePayment>().AsNoTracking() on attempt.PaymentId equals payment.Id
        join purchase in db.Set<Purchase>().AsNoTracking() on payment.PurchaseId equals purchase.Id
        where scoped.Contains(purchase.BranchId)&&attempt.StartedUtc>=start&&attempt.StartedUtc<end
        group attempt by attempt.State into states
        select new StateCount<PaymentState>(states.Key,states.LongCount());
    internal static IQueryable<StateCount<BookingState>> OrderStates(KafeDbContext db,IQueryable<Purchase> recordedPurchases)=>
        from purchase in recordedPurchases
        join booking in db.Bookings.AsNoTracking() on new {purchase.BranchId,Id=purchase.BookingId} equals new {booking.BranchId,booking.Id}
        group purchase by booking.State into states
        select new StateCount<BookingState>(states.Key,states.LongCount());

    private static void StaticPrintHeaders(HttpContext http)
    {
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private sealed record InvoiceCounts(long Total, long NotIssued, long Issued, long Accepted, long Disputed,
        long SupersededWithoutReplacement)
    {
        public string DateBasis => "purchaseRecorded";
    }

    private static async Task<InvoiceCounts> ReadLatestInvoices(KafeDbContext db, IQueryable<Purchase> recordedPurchases,
        CancellationToken ct)
    {
        // The unique (PurchaseId, Revision) index makes the highest revision unique. Filter purchases
        // by the reporting date, not invoices by issue date: this is a current-state snapshot.
        var invoices = db.Set<PurchaseInvoice>().AsNoTracking();
        var latestInvoices = invoices.Where(i =>
            !invoices.Any(newer => newer.PurchaseId == i.PurchaseId && newer.Revision > i.Revision));
        var invoiceCounts = await (from purchase in recordedPurchases
            join invoice in latestInvoices on purchase.Id equals invoice.PurchaseId into invoiceMatches
            from invoice in invoiceMatches.DefaultIfEmpty()
            group purchase by (int?)invoice.State ?? 0 into states
            select new { State = states.Key, Count = states.LongCount() })
            .ToDictionaryAsync(x => x.State, x => x.Count, ct);
        return new InvoiceCounts(invoiceCounts.Values.Sum(), invoiceCounts.GetValueOrDefault(0),
            invoiceCounts.GetValueOrDefault((int)InvoiceState.Issued), invoiceCounts.GetValueOrDefault((int)InvoiceState.Accepted),
            invoiceCounts.GetValueOrDefault((int)InvoiceState.Disputed), invoiceCounts.GetValueOrDefault((int)InvoiceState.Superseded));
    }

    private static (string Label, long Count)[] InvoiceRows(InvoiceCounts counts) =>
        [("کل سفارش‌ها", counts.Total), ("بدون فاکتور", counts.NotIssued), ("صادرشده", counts.Issued),
            ("پذیرفته‌شده", counts.Accepted), ("مورد اعتراض", counts.Disputed),
            ("جایگزین‌شده بدون نسخهٔ بعدی", counts.SupersededWithoutReplacement)];

    private sealed record SettlementCounts(long Total, long Queued, long Sent, long Unknown, long Paid, long Failed)
    {
        public string DateBasis => "eligible";
    }

    private static async Task<SettlementCounts> ReadSettlementCounts(KafeDbContext db, IQueryable<Guid> scoped,
        DateTimeOffset start, DateTimeOffset end, CancellationToken ct)
    {
        // Current-state snapshot, scoped identically for JSON and print; no references or amounts are projected.
        var states = await (from request in db.Set<SettlementRequest>().AsNoTracking()
            join purchase in db.Set<Purchase>().AsNoTracking() on request.PurchaseId equals purchase.Id
            where scoped.Contains(purchase.BranchId) && request.EligibleUtc >= start && request.EligibleUtc < end
            group request by request.State into counts
            select new { State = counts.Key, Count = counts.LongCount() })
            .ToDictionaryAsync(x => x.State, x => x.Count, ct);
        return new SettlementCounts(states.Values.Sum(), states.GetValueOrDefault(SettlementState.Queued),
            states.GetValueOrDefault(SettlementState.Sent), states.GetValueOrDefault(SettlementState.Unknown),
            states.GetValueOrDefault(SettlementState.Paid), states.GetValueOrDefault(SettlementState.Failed));
    }

    private static (string Label, long Count)[] SettlementRows(SettlementCounts counts) =>
        [("کل درخواست‌ها", counts.Total), ("در صف", counts.Queued), ("ارسال‌شده", counts.Sent),
            ("نامشخص", counts.Unknown), ("پرداخت‌شده", counts.Paid), ("ناموفق", counts.Failed)];

    private static string CountsPrintHtml(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(string Label, long Count)> rows, string title, string basis, string tableLabel, string numberLabel)
    {
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        var html = new StringBuilder($$$"""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{{title}}}</title>
            <style>
            @page{size:A4 portrait;margin:14mm}body{font-family:Tahoma,sans-serif;margin:1rem;color:#111;background:#fff}
            h1{font-size:1.35rem}table{width:100%;border-collapse:collapse;table-layout:fixed}
            th,td{border:1px solid #666;padding:.35rem;text-align:center;overflow-wrap:anywhere}
            thead{display:table-header-group}tr{break-inside:avoid}
            @media print{body{margin:0}.screen{display:none}}
            </style>
            <h1>{{{title}}}</h1>
            <p class="screen">از منوی چاپ مرورگر می‌توانید این گزارش را چاپ کنید یا به‌صورت پی‌دی‌اف ذخیره کنید.</p>
            <p>{{{basis}}}</p>
            """);
        html.Append("<p>بازهٔ شمسی به وقت بوشهر: از <bdi dir=\"ltr\">").Append(Persian(from))
            .Append("</bdi> تا <bdi dir=\"ltr\">").Append(Persian(through)).Append("</bdi></p>")
            .Append("<p>محدوده: <bdi>").Append(HtmlEncoder.Default.Encode(branch ?? "تمام شعب مجاز مالی")).Append("</bdi></p>")
            .Append($"<table aria-label=\"{tableLabel}\"><thead><tr><th scope=\"col\">وضعیت</th><th scope=\"col\">{numberLabel}</th></tr></thead><tbody>");
        foreach (var (label, value) in rows)
            html.Append("<tr><th scope=\"row\">").Append(label).Append("</th><td><bdi dir=\"ltr\">")
                .Append(value.ToString(CultureInfo.InvariantCulture)).Append("</bdi></td></tr>");
        return html.Append("</tbody></table></html>").ToString();
    }

    private static string FormatRial(decimal amount) => amount.ToString("0", CultureInfo.InvariantCulture);
}
