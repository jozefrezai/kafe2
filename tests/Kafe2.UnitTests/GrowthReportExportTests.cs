using System.IO.Compression;
using System.Xml.Linq;
using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;

public sealed class GrowthReportExportTests
{
    [Fact]
    public void SpreadsheetIsRightToLeftAndNamesCannotBecomeFormulas()
    {
        var dangerous="=HYPERLINK(\"other\", \"name\")";
        var data=GrowthReportExport.Xlsx([new(dangerous,2,1000000000000000m,1000)]);
        using var zip=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        using var file=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet=XDocument.Load(file);var ns=sheet.Root!.Name.Namespace;
        var rows=sheet.Descendants(ns+"c").ToDictionary(e=>e.Attribute("r")!.Value);
        Assert.Equal("1",sheet.Descendants(ns+"sheetView").Single().Attribute("rightToLeft")!.Value);
        Assert.Equal(dangerous,rows["A2"].Value);
        Assert.Equal("inlineStr",rows["A2"].Attribute("t")!.Value);
        Assert.Equal("inlineStr",rows["C2"].Attribute("t")!.Value);
        Assert.Equal("999999999999000",rows["E2"].Value);
        Assert.Empty(sheet.Descendants(ns+"f"));
    }

    [Fact]
    public void PrintPreviewIsPersianAndEscapesHtml()
    {
        var html=GrowthReportExport.PrintHtml([new("<script>bad</script>",3,2000,300)]);
        Assert.Contains("dir=\"rtl\"",html);
        Assert.DoesNotContain("<script>",html);
        Assert.Contains("&lt;script&gt;",html);
        Assert.Contains("1,700",html);
    }
}

