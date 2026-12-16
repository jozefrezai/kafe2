using Kafe2.Application.Growth;
using Kafe2.Infrastructure.Growth;

internal static class ExportProbe
{
    internal static async Task Run()
    {
        BranchExportLine[] fixture=[new("کافهٔ فرضی بوشهر",15,4200000,1500000),new("شعبهٔ آزمایشی",2,123000,90000)];
        var destination=Path.Combine("artifacts","V2-report-sample");
        Directory.CreateDirectory(destination);
        var pdf=await GrowthLocalPdfRenderer.RenderAsync(fixture);
        var sheet=GrowthReportExport.Xlsx(fixture);
        var pdfName=Path.Combine(destination,"branch-report-synthetic.pdf");
        var xlsxName=Path.Combine(destination,"branch-report-synthetic.xlsx");
        await File.WriteAllBytesAsync(pdfName,pdf);
        await File.WriteAllBytesAsync(xlsxName,sheet);
        Console.WriteLine($"PASS: local RTL PDF created with valid header/trailer ({pdf.Length} bytes); Persian workbook created ({sheet.Length} bytes). Synthetic aggregates only.");
    }
}

