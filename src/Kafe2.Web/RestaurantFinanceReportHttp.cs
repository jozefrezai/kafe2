using System.Globalization;
using Kafe2.Application.RestaurantWeb;
using Kafe2.Infrastructure.Persistence;
using Kafe2.Infrastructure.RestaurantWeb;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace Kafe2.Web.Api;

public static class RestaurantFinanceReportHttp
{
    public const string DataPath="/restaurant-finance/data";
    public static void MapLocalRestaurantFinanceReport(this IEndpointRouteBuilder endpoints,Guid branch)
    {
        if(branch==Guid.Empty)throw new ArgumentException("Expected a server-selected restaurant.");
        endpoints.MapGet(DataPath,async (HttpContext http,OrganizationSessions sessions,KafeRestaurantWebDbContext db,
            TimeProvider clock,IHostEnvironment host,CancellationToken ct)=>
        {
            http.Response.Headers.CacheControl="no-store";
            http.Response.Headers.XContentTypeOptions="nosniff";
            if(!host.IsEnvironment("Phase11PlanProof") || !RestaurantPlanDraftHttp.IsPrivateRequest(http))
                return Results.NotFound();
            var q=http.Request.Query;
            if(q.Any(e=>e.Key is not ("scope" or "year" or "month" or "view" or "center" or "format") || e.Value.Count!=1))return Results.BadRequest();
            var scope=q["scope"].Count==1?q["scope"][0]:"branch";
            int? year=null,month=null;
            if(scope is not ("branch" or "platform"))return Results.BadRequest();
            if(q.ContainsKey("year")||q.ContainsKey("month"))
            {
                if(!q.ContainsKey("year")||!q.ContainsKey("month"))return Results.BadRequest();
                if(!int.TryParse(q["year"][0],NumberStyles.None,CultureInfo.InvariantCulture,out var y)||y is <1301 or >1599 ||
                    !int.TryParse(q["month"][0],NumberStyles.None,CultureInfo.InvariantCulture,out var m)||m is <1 or >12)
                    return Results.BadRequest();
                year=y;month=m;
            }
            var documents=q.ContainsKey("view");
            var format=q["format"].Count==1?q["format"][0]:null;
            if(q.ContainsKey("format")&&(format is not ("xlsx" or "print")||documents||year is null))
                return Results.BadRequest();
            Guid? center=null;
            if(documents&&(q["view"][0]!="documents"||year is null))return Results.BadRequest();
            if(q.ContainsKey("center"))
            {
                if(!documents||!Guid.TryParseExact(q["center"][0],"D",out var id)||id==Guid.Empty)return Results.BadRequest();
                center=id;
            }
            var actor=await sessions.AuthenticateAsync(http.Request.Cookies[RestaurantPlanDraftHttp.CookieName],ct);
            if(actor is null)return Results.Unauthorized();
            var reader=new RestaurantFinanceDashboardReader(db,clock);
            if(documents)
            {
                var detail=await reader.ReadDetailsAsync(actor,branch,scope=="platform",year!.Value,month!.Value,center,ct);
                if(detail is null)return Results.NotFound();
                return Results.Json(new
                {
                    detail.Truncated,
                    rows=detail.Rows.Select(r=>new{r.DocumentId,r.LineNumber,r.OccurredUtc,r.Source,r.Kind,
                        signedRial=Rial(r.SignedRial),r.CategoryName,r.CenterName})
                });
            }
            var report=await reader.ReadAsync(actor,branch,scope=="platform",year,month,ct);
            if(report is null)return Results.NotFound();
            if(format is not null)
            {
                var heading=$"خلاصهٔ مالی {(report.Platform?"کل سامانه":"شعبه")} | {report.Year:0000}/{report.Month:00}";
                var rows=ExportRows(report);
                if(format=="xlsx")return Results.File(RestaurantFinanceExport.Xlsx(heading,rows),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"kafeyab-finance-{report.Year:0000}-{report.Month:00}.xlsx");
                http.Response.Headers.ContentSecurityPolicy="default-src 'self'; connect-src 'none'; base-uri 'none'; frame-ancestors 'none'";
                return Results.Content(RestaurantFinanceExport.PrintHtml(heading,rows),"text/html; charset=utf-8");
            }
            return Results.Json(new
            {
                report.Year,report.Month,report.Platform,report.CanViewPlatform,report.Centers,report.CentersTruncated,
                current=Wire(report.Comparison.Current),previous=Wire(report.Comparison.Previous),
                categories=report.Categories.Select(r=>new{r.CategoryName,r.Kind,amountRial=Rial(r.AmountRial)}),
                reconciliation=report.Reconciliation is null?null:new
                {
                    report.Reconciliation.ImportedLines,report.Reconciliation.MatchedLines,
                    unmatchedNetRial=Rial(report.Reconciliation.UnmatchedNetRial)
                }
            });
        });
    }

    private static RestaurantFinanceExportRow[] ExportRows(RestaurantFinanceDashboard report)
    {
        var c=report.Comparison.Current;var p=report.Comparison.Previous;
        var rows=new List<RestaurantFinanceExportRow>
        {
            new("درآمد",c.IncomeRial,p.IncomeRial),new("هزینه",c.ExpenseRial,p.ExpenseRial),
            new("سود خالص",c.ProfitRial,p.ProfitRial),new("ورودی بانک",c.BankInRial,p.BankInRial),
            new("خروجی بانک",c.BankOutRial,p.BankOutRial),new("خالص جریان نقد",c.BankNetRial,p.BankNetRial)
        };
        if(report.Platform && report.Reconciliation is { } reconciliation)
        {
            rows.Add(new("ماندهٔ کیف پول مشتریان",c.WalletLiabilityRial,p.WalletLiabilityRial));
            rows.Add(new("بدهی به شعبه‌ها",c.BranchLiabilityRial,p.BranchLiabilityRial));
            rows.Add(new("پیش‌دریافت سفارش‌ها",c.OrderPrepaymentLiabilityRial,p.OrderPrepaymentLiabilityRial));
            rows.Add(new("مبلغ خالص تطبیق‌نیافته",reconciliation.UnmatchedNetRial,null));
        }
        foreach(var category in report.Categories)
            rows.Add(new((category.Kind==1?"درآمد: ":"هزینه: ")+(category.CategoryName??"بدون دسته"),category.AmountRial,null));
        return rows.ToArray();
    }

    private static string? Rial(decimal? amount)=>amount?.ToString("0",CultureInfo.InvariantCulture);
    private static object Wire(FinanceRangeAmount row)=>new
    {
        incomeRial=Rial(row.IncomeRial),expenseRial=Rial(row.ExpenseRial),profitRial=Rial(row.ProfitRial),
        bankInRial=Rial(row.BankInRial),bankOutRial=Rial(row.BankOutRial),bankNetRial=Rial(row.BankNetRial),
        walletLiabilityRial=Rial(row.WalletLiabilityRial),branchLiabilityRial=Rial(row.BranchLiabilityRial),
        orderPrepaymentLiabilityRial=Rial(row.OrderPrepaymentLiabilityRial)
    };
}
