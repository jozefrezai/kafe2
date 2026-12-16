using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;
using Kafe2.Infrastructure.Persistence;

internal static partial class GrowthSandboxUi
{
    private static readonly SemaphoreSlim PdfGate = new(1,1);
    internal static async Task<IResult> Export(KafeDbContext core, Guid actor, string role, Guid homeCity, string format,
        DateTimeOffset? from, DateTimeOffset? until, CancellationToken ct)
    {
        if(role is not ("Owner" or "Manager"))return Results.StatusCode(403);
        if(format is not ("xlsx" or "pdf"))return Results.NotFound();
        var now=TimeProvider.System.GetUtcNow();
        var start=from?.ToUniversalTime()??now.AddDays(-30);
        var end=until?.ToUniversalTime()??now;
        if(end<=start||end-start>TimeSpan.FromDays(366))return Results.BadRequest();
        await using var db=Open(core);
        var aggregates=await new GrowthScopedReportReader(db, TimeProvider.System).ReadAsync(actor,homeCity,start,end,80,ct);
        // No empty export for an ungranted manager, and no client-supplied branch/customer identifiers.
        if(aggregates.Count==0)return Results.NotFound();
        var lines=aggregates.Select(x=>new BranchExportLine(x.Name,x.Bookings,x.BranchCreditRial,x.BranchDebitRial)).ToArray();
        if(format=="xlsx")return Results.File(GrowthReportExport.Xlsx(lines),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","kafeyab-report.xlsx");
        if(!await PdfGate.WaitAsync(0,ct))return Results.StatusCode(429);
        try{
            try{return Results.File(await GrowthLocalPdfRenderer.RenderAsync(lines,ct),"application/pdf","kafeyab-report.pdf");}
            catch(InvalidOperationException){return Results.StatusCode(503);}
            catch(PlatformNotSupportedException){return Results.StatusCode(503);}
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){return Results.StatusCode(503);}
        }finally{PdfGate.Release();}
    }
}

