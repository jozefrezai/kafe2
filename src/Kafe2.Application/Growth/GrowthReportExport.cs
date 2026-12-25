using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Xml;

namespace Kafe2.Application.Growth;

public sealed record BranchExportLine(string Branch,long Bookings,decimal CreditRial,decimal DebitRial);

public sealed record BookingExportLine(string Branch, int Bookings, int? Previous, int Arrived, int Cancelled,
    int NoShow, int Held, int Confirmed, int Expired, int Transferred);

/// <summary>Exports already authorized aggregates only. Stays independent of request authentication and storage.</summary>
public static class GrowthReportExport
{
    private static readonly string[] Headers=["شعبه","تعداد رزرو","بستانکار ریال","بدهکار ریال","خالص ریال"];
    private const string Office="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relationships="http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static byte[] Xlsx(IReadOnlyList<BranchExportLine> lines)
    {
        Validate(lines);
        var rows = new List<(string, bool)[]> { Headers.Select(x => (x, false)).ToArray() };
        rows.AddRange(lines.Select(x => new[] { (Clean(x.Branch), false), Numeric(x.Bookings), Numeric(x.CreditRial),
            Numeric(x.DebitRial), Numeric(x.CreditRial-x.DebitRial) }));
        return Workbook(rows);
    }

    public static byte[] CustomerGrowthXlsx(DateOnly from, DateOnly through,
        IReadOnlyList<(DateOnly Date, long Count)> days, DateOnly? priorFrom, long? priorTotal) =>
        Workbook(CustomerGrowthRows(from, through, days, priorFrom, priorTotal), "رشد مشتریان");

    public static string CustomerGrowthPrintHtml(DateOnly from, DateOnly through,
        IReadOnlyList<(DateOnly Date, long Count)> days, DateOnly? priorFrom, long? priorTotal)
    {
        var rows = CustomerGrowthRows(from, through, days, priorFrom, priorTotal);
        var header = rows.Count - days.Count - 1;
        static string Encode(string value) => HtmlEncoder.Default.Encode(value);
        var html = new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8"/>
            <meta name="viewport" content="width=device-width, initial-scale=1"/>
            <title>رشد حساب‌های مشتری کافه‌یاب</title>
            <style>
            @page{size:A4 portrait;margin:14mm}body{font-family:Tahoma,sans-serif;margin:1rem;color:#111;background:#fff}
            h1{font-size:1.35rem}table{width:100%;border-collapse:collapse;table-layout:fixed}
            th,td{border:1px solid #666;padding:.25rem;text-align:center;overflow-wrap:anywhere}
            thead{display:table-header-group}tr{break-inside:avoid}
            @media print{body{margin:0}.screen{display:none}}
            </style></head><body>
            <p class="screen">از منوی چاپ مرورگر این گزارش را چاپ یا به‌صورت پی‌دی‌اف ذخیره کنید.</p>
            """);
        html.Append("<h1>").Append(Encode(rows[0][0].Item1)).Append("</h1>");
        for (var i = 1; i < header; i++)
        {
            var row = rows[i];
            html.Append("<p>").Append(Encode(row[0].Item1)).Append(" — ");
            if (row.Length == 3)
                html.Append("از <bdi>").Append(Encode(row[1].Item1)).Append("</bdi> تا <bdi>").Append(Encode(row[2].Item1)).Append("</bdi>");
            else
            {
                html.Append("<bdi>").Append(Encode(row[1].Item1)).Append("</bdi>");
                if (row.Length == 4)
                    html.Append(" (از <bdi>").Append(Encode(row[2].Item1)).Append("</bdi> تا <bdi>").Append(Encode(row[3].Item1)).Append("</bdi>)");
            }
            html.Append("</p>");
        }
        html.Append("<table><thead><tr>");
        foreach (var cell in rows[header]) html.Append("<th scope='col'>").Append(Encode(cell.Item1)).Append("</th>");
        html.Append("</tr></thead><tbody>");
        foreach (var row in rows.Skip(header + 1))
            html.Append("<tr><td dir='ltr'>").Append(Encode(row[0].Item1)).Append("</td><td>")
                .Append(Encode(row[1].Item1)).Append("</td></tr>");
        return html.Append("</tbody></table></body></html>").ToString();
    }

    private static IReadOnlyList<(string, bool)[]> CustomerGrowthRows(DateOnly from, DateOnly through,
        IReadOnlyList<(DateOnly Date, long Count)> days, DateOnly? priorFrom, long? priorTotal)
    {
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        (string, bool) Total(long? count) => count.HasValue ? Numeric(count.Value) : ("رویدادی در دست نیست", false);
        var rows = new List<(string, bool)[]>
        {
            new[] { ("ثبت حساب مشتری در روزهای دارای رویداد", false) },
            new[] { ("بازهٔ شمسی به وقت تهران", false), (Persian(from), false), (Persian(through), false) },
            new[] { ("جمع دوره", false), Total(days.Count == 0 ? null : days.Sum(d => d.Count)) }
        };
        if (priorFrom is { } start)
            rows.Add(new[] { ("جمع دورهٔ قبل", false), Total(priorTotal), (Persian(start), false), (Persian(from.AddDays(-1)), false) });
        rows.Add(new[] { ("روز ثبت", false), ("تعداد حساب ثبت‌شده", false) });
        rows.AddRange(days.Select(d => new[] { (Persian(d.Date), false), Numeric(d.Count) }));
        return rows;
    }

    public static byte[] SettlementCountsXlsx(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(string Label, long Count)> counts) =>
        CountsXlsx(from, through, branch, counts, "خلاصهٔ وضعیت فعلی تسویه‌ها",
            "مبنا تاریخ واجد شرایط شدن برای تسویه است؛ شمارش وضعیت فعلی درخواست‌ها، نه زمان پرداخت یا مبلغ.",
            "تعداد درخواست", "شمارش وضعیت تسویه");

    public static byte[] LatestInvoiceCountsXlsx(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(string Label, long Count)> counts) =>
        CountsXlsx(from, through, branch, counts, "وضعیت فعلی آخرین فاکتور سفارش‌ها",
            "مبنا تاریخ ثبت سفارش است؛ هر سفارش یک‌بار در وضعیت فعلی آخرین فاکتور شمارش می‌شود. این گزارش وضعیت پرداخت نیست.",
            "تعداد سفارش", "شمارش آخرین فاکتور");

    private static byte[] CountsXlsx(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(string Label, long Count)> counts, string title, string basis, string countLabel, string sheet)
    {
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        var rows = new List<(string, bool)[]>
        {
            new[] { (title, false) },
            new[] { ("بازهٔ شمسی به وقت بوشهر", false), (Persian(from), false), (Persian(through), false) },
            new[] { ("محدوده", false), (branch is null ? "تمام شعب مجاز مالی" : Clean(branch), false) },
            new[] { (basis, false) },
            new[] { ("وضعیت", false), (countLabel, false) }
        };
        rows.AddRange(counts.Select(row => new[] { (Clean(row.Label), false), Numeric(row.Count) }));
        return Workbook(rows, sheet);
    }

    public static byte[] PlatformRevenueXlsx(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(DateOnly Date, decimal NetRial)> daily) =>
        Workbook(PlatformRevenueRows(from, through, branch, daily), "درآمد ثبت‌شده");

    public static string PlatformRevenuePrintHtml(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(DateOnly Date, decimal NetRial)> daily)
    {
        var rows = PlatformRevenueRows(from, through, branch, daily);
        var html = new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>درآمد خالص ثبت‌شدهٔ کافه‌یاب</title>
            <style>
            @page{size:A4 portrait;margin:14mm}body{font-family:Tahoma,sans-serif;margin:1rem;color:#111;background:#fff}
            h1{font-size:1.35rem}table{width:100%;border-collapse:collapse;table-layout:fixed}
            th,td{border:1px solid #666;padding:.25rem;text-align:center;overflow-wrap:anywhere}
            thead{display:table-header-group}tr{break-inside:avoid}
            @media print{body{margin:0}.screen{display:none}}
            </style>
            <h1>درآمد خالص ثبت‌شدهٔ کافه‌یاب</h1>
            <p class="screen">از منوی چاپ مرورگر می‌توانید این گزارش را چاپ کنید یا به‌صورت پی‌دی‌اف ذخیره کنید.</p>
            """);
        static string Encode(string value) => HtmlEncoder.Default.Encode(value);
        html.Append("<p>بازهٔ شمسی به وقت بوشهر: از <bdi dir=\"ltr\">").Append(Encode(rows[1][1].Item1))
            .Append("</bdi> تا <bdi dir=\"ltr\">").Append(Encode(rows[1][2].Item1)).Append("</bdi></p>")
            .Append("<p>محدوده: <bdi>").Append(Encode(rows[2][1].Item1)).Append("</bdi></p>")
            .Append("<p>").Append(Encode(rows[3][0].Item1)).Append("</p>")
            .Append("<p id=\"platform-revenue-print-total\">جمع درآمد (تومان): <bdi dir=\"ltr\">")
            .Append(Encode(rows[4][1].Item1)).Append("</bdi></p>")
            .Append("<table aria-label=\"درآمد روزانهٔ ثبت‌شده\"><thead><tr>");
        foreach (var value in rows[5])
            html.Append("<th scope=\"col\">").Append(Encode(value.Item1)).Append("</th>");
        html.Append("</tr></thead><tbody>");
        foreach (var row in rows.Skip(6))
        {
            html.Append("<tr>");
            foreach (var value in row)
                html.Append("<td><bdi dir=\"ltr\">").Append(Encode(value.Item1)).Append("</bdi></td>");
            html.Append("</tr>");
        }
        return html.Append("</tbody></table></html>").ToString();
    }

    public static byte[] GrossSalesXlsx(DateOnly from, DateOnly through, string? branch,
        DateOnly? priorFrom, decimal? priorGross, IReadOnlyList<(DateOnly Date, decimal Gross, long Transactions)> days,
        IReadOnlyList<(int Hour, long Transactions)> hours,
        IReadOnlyList<(string Name, decimal Gross, long Transactions)> branches, bool truncated) =>
        Workbook(GrossSalesRows(from, through, branch, priorFrom, priorGross, days, hours, branches, truncated), "فروش ناخالص");

    public static string GrossSalesPrintHtml(DateOnly from, DateOnly through, string? branch,
        DateOnly? priorFrom, decimal? priorGross, IReadOnlyList<(DateOnly Date, decimal Gross, long Transactions)> days,
        IReadOnlyList<(int Hour, long Transactions)> hours,
        IReadOnlyList<(string Name, decimal Gross, long Transactions)> branches, bool truncated)
    {
        var rows = GrossSalesRows(from, through, branch, priorFrom, priorGross, days, hours, branches, truncated);
        var html = new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>فروش ناخالص ثبت‌شده</title><style>
            @page{size:A4 portrait;margin:14mm}body{font-family:Tahoma,sans-serif;color:#111;background:#fff;margin:1rem}
            table{width:100%;border-collapse:collapse;table-layout:fixed}th,td{border:1px solid #666;padding:.25rem;text-align:right;overflow-wrap:anywhere}
            tr{break-inside:avoid}@media print{body{margin:0}.screen{display:none}}</style>
            <h1>فروش ناخالص ثبت‌شده</h1><p class="screen">از منوی چاپ مرورگر این گزارش را چاپ یا به‌صورت پی‌دی‌اف ذخیره کنید.</p>
            <table aria-label="گزارش فروش ناخالص"><tbody>
            """);
        foreach (var row in rows)
        {
            html.Append("<tr>");
            for (var i = 0; i < row.Length; i++)
            {
                html.Append(i == 0 ? "<th scope='row'><bdi>" : "<td><bdi>")
                    .Append(HtmlEncoder.Default.Encode(row[i].Item1))
                    .Append(i == 0 ? "</bdi></th>" : "</bdi></td>");
            }
            html.Append("</tr>");
        }
        return html.Append("</tbody></table></html>").ToString();
    }

    private static IReadOnlyList<(string, bool)[]> GrossSalesRows(DateOnly from, DateOnly through, string? branch,
        DateOnly? priorFrom, decimal? priorGross, IReadOnlyList<(DateOnly Date, decimal Gross, long Transactions)> days,
        IReadOnlyList<(int Hour, long Transactions)> hours,
        IReadOnlyList<(string Name, decimal Gross, long Transactions)> branches, bool truncated)
    {
        static bool ValidRial(decimal value) => value >= 0 && decimal.Truncate(value) == value;
        if (days.Count is < 1 or > 31 || through.DayNumber - from.DayNumber + 1 != days.Count ||
            days.Where((d,i) => d.Date != from.AddDays(i) || !ValidRial(d.Gross) || d.Transactions < 0).Any() ||
            hours.Count != 24 || hours.Where((h,i) => h.Hour != i || h.Transactions < 0).Any() ||
            branches.Count > 100 || (truncated && branches.Count != 100) ||
            branches.Any(b => b.Name is null || !ValidRial(b.Gross) || b.Transactions < 1) ||
            branches.Where((b,i) => i > 0 && b.Gross > branches[i-1].Gross).Any() ||
            priorFrom.HasValue != priorGross.HasValue ||
            (priorFrom is { } prior && (prior != from.AddDays(-days.Count) || !ValidRial(priorGross!.Value))))
            throw new InvalidOperationException("Invalid gross checkout report.");
        var total = days.Sum(d => d.Gross);
        var count = days.Sum(d => d.Transactions);
        var rankedTotal = branches.Sum(b => b.Gross);
        var rankedCount = branches.Sum(b => b.Transactions);
        if (hours.Sum(h => h.Transactions) != count || (truncated ? rankedTotal > total || rankedCount >= count :
            rankedTotal != total || rankedCount != count)) throw new InvalidOperationException("Inconsistent gross checkout totals.");
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        static (string, bool) Toman(decimal rial)
        {
            var amount = new BigInteger(rial);
            var whole = BigInteger.DivRem(BigInteger.Abs(amount), 10, out var remainder);
            var value = (amount.Sign < 0 ? "-" : "") + whole.ToString(CultureInfo.InvariantCulture) + "." + remainder.ToString(CultureInfo.InvariantCulture);
            return (value, BigInteger.Abs(amount) < BigInteger.Pow(10, 15));
        }
        var rows = new List<(string, bool)[]>
        {
            new[] { ("فروش ناخالص ثبت‌شده", false) },
            new[] { ("بازهٔ شمسی به وقت بوشهر", false), (Persian(from), false), (Persian(through), false) },
            new[] { ("محدوده", false), (branch is null ? "تمام شعب مجاز مالی" : Clean(branch), false) },
            new[] { ("مبنا: پرداخت ثبت‌شدهٔ سفارش و افزایش سفارش پیش از کسر بازگشت وجه؛ درآمد یا سود نیست.", false) },
            new[] { ("جمع فروش (تومان)", false), Toman(total) },
            new[] { ("تعداد تراکنش", false), Numeric(count) },
        };
        rows.Add(priorFrom is { } before
            ? new[] { ("بازهٔ قبل (تومان)", false), Toman(priorGross!.Value), (Persian(before), false), (Persian(from.AddDays(-1)), false) }
            : new[] { ("بازهٔ قبل در دسترس نیست", false) });
        if (priorGross is { } earlier) rows.Add(new[] { ("اختلاف با دورهٔ قبل (تومان)", false), Toman(total-earlier) });
        rows.Add(new[] { ("تاریخ شمسی", false), ("فروش (تومان)", false), ("تعداد تراکنش", false) });
        rows.AddRange(days.Select(d => new[] { (Persian(d.Date), false), Toman(d.Gross), Numeric(d.Transactions) }));
        rows.Add(new[] { ("ساعت بوشهر", false), ("تعداد تراکنش", false) });
        rows.AddRange(hours.Select(h => new[] { Numeric(h.Hour), Numeric(h.Transactions) }));
        rows.Add(new[] { (truncated ? "فقط ۱۰۰ شعبهٔ اول؛ جمع کل شامل همهٔ شعبه‌های مجاز است." : "شعبه‌های مجاز دارای تراکنش", false) });
        rows.Add(new[] { ("شعبه", false), ("فروش (تومان)", false), ("تعداد تراکنش", false) });
        rows.AddRange(branches.Select(b => new[] { (Clean(b.Name), false), Toman(b.Gross), Numeric(b.Transactions) }));
        return rows;
    }

    private static IReadOnlyList<(string, bool)[]> PlatformRevenueRows(DateOnly from, DateOnly through, string? branch,
        IReadOnlyList<(DateOnly Date, decimal NetRial)> daily)
    {
        if (daily.Count is < 1 or > 31 || through.DayNumber - from.DayNumber + 1 != daily.Count ||
            daily.Where((day, i) => day.Date != from.AddDays(i) || decimal.Truncate(day.NetRial) != day.NetRial).Any())
            throw new ArgumentException("Only a complete 1–31 day integer-Rial series may be exported.", nameof(daily));
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        static (string, bool) Toman(BigInteger rial)
        {
            var whole = BigInteger.DivRem(BigInteger.Abs(rial), 10, out var remainder);
            var value = (rial.Sign < 0 ? "-" : "") + whole.ToString(CultureInfo.InvariantCulture) + "." +
                        remainder.ToString(CultureInfo.InvariantCulture);
            // Excel has 15 significant decimal digits; leave larger exact strings as non-formula cells.
            return (value, BigInteger.Abs(rial) < BigInteger.Pow(10, 15));
        }
        var rows = new List<(string, bool)[]>
        {
            new[] { ("درآمد خالص ثبت‌شدهٔ کافه‌یاب", false) },
            new[] { ("بازهٔ شمسی به وقت بوشهر", false), (Persian(from), false), (Persian(through), false) },
            new[] { ("محدوده", false), (branch is null ? "تمام شعب مجاز مالی" : Clean(branch), false) },
            new[] { ("مبنا: تاریخ ثبت سند؛ سود نیست", false) },
            new[] { ("جمع درآمد (تومان)", false), Toman(daily.Aggregate(BigInteger.Zero, (sum, day) => sum + new BigInteger(day.NetRial))) },
            new[] { ("تاریخ شمسی", false), ("درآمد خالص (تومان)", false) }
        };
        rows.AddRange(daily.Select(day => new[] { (Persian(day.Date), false), Toman(new BigInteger(day.NetRial)) }));
        return rows;
    }

    public static byte[] BookingXlsx(DateOnly from, DateOnly through, DateOnly? previousFrom, DateOnly? previousThrough,
        bool truncated, IReadOnlyList<BookingExportLine> lines) =>
        Workbook(BookingRows(from, through, previousFrom, previousThrough, truncated, lines));

    public static string BookingPrintHtml(DateOnly from, DateOnly through, DateOnly? previousFrom, DateOnly? previousThrough,
        bool truncated, IReadOnlyList<BookingExportLine> lines)
    {
        var rows = BookingRows(from, through, previousFrom, previousThrough, truncated, lines);
        var html = new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>گزارش وضعیت رزرو شعبه‌ها</title>
            <style>
            @page{size:A4 landscape;margin:12mm}body{font-family:Tahoma,sans-serif;margin:1rem;color:#111;background:#fff}
            h1{font-size:1.35rem}.scroll{overflow:auto}table{width:100%;border-collapse:collapse}
            th,td{border:1px solid #666;padding:.25rem;text-align:center}td:first-child{text-align:right;overflow-wrap:anywhere}
            thead{display:table-header-group}tr{break-inside:avoid}
            @media print{body{margin:0}.scroll{overflow:visible}.screen{display:none}}
            </style>
            <h1>گزارش وضعیت رزرو شعبه‌ها</h1>
            <p class="screen">از منوی چاپ مرورگر می‌توانید این گزارش را چاپ کنید یا به‌صورت پی‌دی‌اف ذخیره کنید.</p>
            """);
        foreach (var row in rows.Skip(1).Take(3))
        {
            html.Append("<p>").Append(HtmlEncoder.Default.Encode(row[0].Item1));
            if (row.Length == 3 && row[1].Item1.Length > 0)
                html.Append(" از <bdi>").Append(row[1].Item1).Append("</bdi> تا <bdi>").Append(row[2].Item1).Append("</bdi>");
            else if (row.Length == 3) html.Append(": در دسترس نیست");
            html.Append("</p>");
        }
        html.Append("<div class=\"scroll\"><table aria-label=\"شمار وضعیت رزرو\"><thead><tr>");
        foreach (var value in rows[4])
            html.Append("<th scope=\"col\">").Append(HtmlEncoder.Default.Encode(value.Item1)).Append("</th>");
        html.Append("</tr></thead><tbody>");
        foreach (var row in rows.Skip(5))
        {
            html.Append("<tr>");
            foreach (var value in row)
                html.Append("<td><bdi>").Append(HtmlEncoder.Default.Encode(value.Item1)).Append("</bdi></td>");
            html.Append("</tr>");
        }
        return html.Append("</tbody></table></div></html>").ToString();
    }

    private static IReadOnlyList<(string, bool)[]> BookingRows(DateOnly from, DateOnly through,
        DateOnly? previousFrom, DateOnly? previousThrough, bool truncated, IReadOnlyList<BookingExportLine> lines)
    {
        if (lines.Count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(lines));
        var calendar = new PersianCalendar();
        string Persian(DateOnly day)
        {
            var date = day.ToDateTime(TimeOnly.MinValue);
            return FormattableString.Invariant($"{calendar.GetYear(date):0000}/{calendar.GetMonth(date):00}/{calendar.GetDayOfMonth(date):00}");
        }
        var rows = new List<(string, bool)[]>
        {
            new[] { ("گزارش وضعیت رزرو شعبه‌ها", false) },
            new[] { ("بازهٔ شمسی به وقت بوشهر", false), (Persian(from), false), (Persian(through), false) },
            new[] { ("بازهٔ مقایسهٔ قبلی", false), (previousFrom is { } first ? Persian(first) : "", false),
                (previousThrough is { } last ? Persian(last) : "", false) },
            new[] { (truncated ? "فقط ۱۰۰ شعبهٔ اولِ محدودهٔ مجاز" : "تمام شعبه‌های محدودهٔ انتخاب‌شده", false) },
            new[] { "شعبه", "رکورد رزرو", "رکورد بازهٔ قبل", "مراجعه", "لغو", "عدم مراجعه",
                "در انتظار تأیید", "قطعی", "منقضی", "منتقل‌شده" }.Select(x => (x, false)).ToArray()
        };
        rows.AddRange(lines.Select(x => new[] { (Clean(x.Branch), false), Numeric(x.Bookings),
            x.Previous is { } total ? Numeric(total) : ("", false),
            Numeric(x.Arrived), Numeric(x.Cancelled), Numeric(x.NoShow), Numeric(x.Held),
            Numeric(x.Confirmed), Numeric(x.Expired), Numeric(x.Transferred) }));
        return rows;
    }

    private static byte[] Workbook(IReadOnlyList<(string, bool)[]> rows, string sheetName = "گزارش شعب")
    {
        using var buffer=new MemoryStream();
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,leaveOpen:true))
        {
            Write(zip,"[Content_Types].xml","""
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                   <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                   <Default Extension="xml" ContentType="application/xml"/>
                   <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                   <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Write(zip,"_rels/.rels","""
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                   <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            Write(zip,"xl/workbook.xml",$"""
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="{Office}" xmlns:r="{Relationships}"><sheets>
                <sheet name="{sheetName}" sheetId="1" r:id="rId1"/>
                </sheets></workbook>
                """);
            Write(zip,"xl/_rels/workbook.xml.rels","""
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            using var sheet=zip.CreateEntry("xl/worksheets/sheet1.xml",CompressionLevel.Optimal).Open();
            using var xml=XmlWriter.Create(sheet,new XmlWriterSettings{Encoding=new UTF8Encoding(false)});
            xml.WriteStartDocument();
            xml.WriteStartElement("worksheet",Office);
            xml.WriteStartElement("sheetViews",Office);
            xml.WriteStartElement("sheetView",Office);
            xml.WriteAttributeString("workbookViewId","0");
            xml.WriteAttributeString("rightToLeft","1");
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteStartElement("sheetData",Office);
            for(var i=0;i<rows.Count;i++) Row(xml,i+1,rows[i]);
            xml.WriteEndElement();
            xml.WriteEndElement();
            xml.WriteEndDocument();
        }
        return buffer.ToArray();
    }

    public static string PrintHtml(IReadOnlyList<BranchExportLine> lines)
    {
        Validate(lines);
        var b=new StringBuilder("""
              <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><title>گزارش شعب</title>
              <style>@page{size:A4;margin:16mm}body{font-family:Tahoma,sans-serif}table{width:100%;border-collapse:collapse}
              th,td{border:1px solid #444;padding:6px;text-align:right}td.num{direction:ltr;text-align:left}thead{display:table-header-group}</style>
              <h1>گزارش شعب</h1><table><thead><tr>
              """);
        foreach(var x in Headers)b.Append("<th scope=\"col\">").Append(HtmlEncoder.Default.Encode(x)).Append("</th>");
        b.Append("</tr></thead><tbody>");
        foreach(var x in lines)b.Append("<tr><td>").Append(HtmlEncoder.Default.Encode(Clean(x.Branch))).Append("</td>")
            .Append(Cell(x.Bookings)).Append(Cell(x.CreditRial)).Append(Cell(x.DebitRial)).Append(Cell(x.CreditRial-x.DebitRial)).Append("</tr>");
        return b.Append("</tbody></table></html>").ToString();
    }

    private static void Row(XmlWriter w,int index,params (string Value,bool Numeric)[] values)
    {
        w.WriteStartElement("row",Office);
        w.WriteAttributeString("r",index.ToString(CultureInfo.InvariantCulture));
        for(var i=0;i<values.Length;i++)
        {
            var c=values[i];
            w.WriteStartElement("c",Office);
            w.WriteAttributeString("r",$"{(char)('A'+i)}{index.ToString(CultureInfo.InvariantCulture)}");
            if(c.Numeric)w.WriteElementString("v",Office,c.Value);
            else
            {
                // Branch names are never formulas, even if they start with "=" or look like an external link.
                w.WriteAttributeString("t","inlineStr");
                w.WriteStartElement("is",Office);
                w.WriteElementString("t",Office,c.Value);
                w.WriteEndElement();
            }
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }

    private static (string,bool) Numeric(decimal n)
    {
        var v=n.ToString("0",CultureInfo.InvariantCulture);
        return (v,BigInteger.Abs(new BigInteger(n))<BigInteger.Pow(10,15));
    }
    private static string Cell(decimal n)=>"<td class=\"num\">"+n.ToString("N0",CultureInfo.InvariantCulture)+"</td>";
    private static string Clean(string input)=>new(input.Where(XmlConvert.IsXmlChar).Take(240).ToArray());
    private static void Validate(IReadOnlyList<BranchExportLine> lines)
    {
        if(lines.Count>10000||lines.Any(x=>x.Branch is null||x.Bookings<0||x.CreditRial<0||x.DebitRial<0||
           decimal.Truncate(x.CreditRial)!=x.CreditRial||decimal.Truncate(x.DebitRial)!=x.DebitRial))
            throw new ArgumentException("Only bounded, integer-Rial branch aggregates may be exported.");
    }
    private static void Write(ZipArchive z,string name,string text)
    {
        using var writer=new StreamWriter(z.CreateEntry(name,CompressionLevel.Optimal).Open(),new UTF8Encoding(false));
        writer.Write(text);
    }
}

