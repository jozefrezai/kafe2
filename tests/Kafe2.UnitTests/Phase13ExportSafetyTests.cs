using System.IO.Compression;
using System.Xml.Linq;
using Kafe2.Application.Growth;
using Kafe2.Application.RestaurantWeb;
using Xunit;

namespace Kafe2.UnitTests;

public sealed class Phase13ExportSafetyTests
{
    private static readonly DateOnly First = new(2026,12,19);
    private const string Formula = "=HYPERLINK(\"synthetic\",\"کافه\")";
    private const string Html = "<img src=x onerror=synthetic>";
    private static (XNamespace Ns, XDocument Sheet, Dictionary<string,XElement> Cells) Read(byte[] data)
    {
        using var zip=new ZipArchive(new MemoryStream(data),ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));Assert.NotNull(zip.GetEntry("xl/workbook.xml"));
        using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet=XDocument.Load(stream);var ns=sheet.Root!.Name.Namespace;
        Assert.Equal("1",sheet.Descendants(ns+"sheetView").Single().Attribute("rightToLeft")!.Value);
        Assert.Empty(sheet.Descendants(ns+"f"));Assert.Empty(sheet.Descendants(ns+"hyperlink"));
        return (ns,sheet,sheet.Descendants(ns+"c").ToDictionary(e=>e.Attribute("r")!.Value));
    }

    [Fact]
    public void ManagerRevenueExportsExactSignedTomanAndPersianDates()
    {
        var dates=new[]{(First,-5m),(First.AddDays(1),15m)};
        var (ns,sheet,cells)=Read(GrowthReportExport.PlatformRevenueXlsx(First,First.AddDays(1),Formula,dates));
        Assert.Equal("1405/09/28",cells["B2"].Value);Assert.Equal("1405/09/29",cells["C2"].Value);
        Assert.Equal(Formula,cells["B3"].Value);Assert.Equal("inlineStr",cells["B3"].Attribute("t")!.Value);
        Assert.Equal("1.0",cells["B5"].Value);Assert.Equal("-0.5",cells["B7"].Value);Assert.Equal("1.5",cells["B8"].Value);
        Assert.Null(cells["B7"].Attribute("t"));Assert.NotNull(cells["B7"].Element(ns+"v"));
        Assert.Contains("تومان",cells["A5"].Value);
        var html=GrowthReportExport.PlatformRevenuePrintHtml(First,First.AddDays(1),Html,dates);
        Assert.Contains("dir=\"rtl\"",html);Assert.DoesNotContain("<img",html);Assert.Contains("&lt;img",html);Assert.Contains("-0.5",html);
    }

    [Fact]
    public void ManagerRevenueLargeExactTotalsRemainTextWithoutOverflow()
    {
        var dates=new[]{(First,decimal.MaxValue),(First.AddDays(1),decimal.MaxValue)};
        var (_,_,cells)=Read(GrowthReportExport.PlatformRevenueXlsx(First,First.AddDays(1),null,dates));
        Assert.Equal("15845632502852867518708790067.0",cells["B5"].Value);
        Assert.Equal("inlineStr",cells["B5"].Attribute("t")!.Value);
        Assert.Equal("7922816251426433759354395033.5",cells["B7"].Value);
        Assert.Equal("inlineStr",cells["B7"].Attribute("t")!.Value);
    }

    [Fact]
    public void ManagerRevenueRejectsMissingDaysAndFractionalRial()
    {
        Assert.Throws<ArgumentException>(()=>GrowthReportExport.PlatformRevenueXlsx(First,First.AddDays(1),null,[(First,2m)]));
        Assert.Throws<ArgumentException>(()=>GrowthReportExport.PlatformRevenueXlsx(First,First,null,[(First,1.1m)]));
        Assert.Throws<ArgumentException>(()=>GrowthReportExport.PlatformRevenueXlsx(First,First,null,[(First.AddDays(1),1m)]));
    }

    [Fact]
    public void ManagerBookingExportNamesAreTextAndPreviousMissingIsNotZero()
    {
        var booking=new BookingExportLine(Formula,7,null,1,1,1,1,1,1,1);
        var (_,_,cells)=Read(GrowthReportExport.BookingXlsx(First,First,null,null,false,[booking]));
        Assert.Equal(Formula,cells["A6"].Value);Assert.Equal("inlineStr",cells["A6"].Attribute("t")!.Value);
        Assert.Equal("7",cells["B6"].Value);Assert.Equal("",cells["C6"].Value);
        Assert.Equal("inlineStr",cells["C6"].Attribute("t")!.Value);
        var html=GrowthReportExport.BookingPrintHtml(First,First,null,null,false,[booking with{Branch=Html}]);
        Assert.DoesNotContain("<img",html);Assert.Contains("&lt;img",html);
        Assert.Throws<ArgumentOutOfRangeException>(()=>GrowthReportExport.BookingXlsx(First,First,null,null,false,[]));
    }

    [Fact]
    public void RestaurantFinanceExportDoesNotInterpretFormulaOrRoundLargeIntegerRial()
    {
        var (ns,_,cells)=Read(RestaurantFinanceExport.Xlsx(Formula,[new(Html,-15m,1000000000000000m),new(Formula,null,0m)]));
        Assert.Equal(Formula,cells["A1"].Value);Assert.Equal("inlineStr",cells["A1"].Attribute("t")!.Value);
        Assert.Equal(Html,cells["A3"].Value);Assert.Equal("-15",cells["B3"].Element(ns+"v")!.Value);
        Assert.Equal("1000000000000000",cells["C3"].Value);Assert.Equal("inlineStr",cells["C3"].Attribute("t")!.Value);
        Assert.False(cells.ContainsKey("B4"));Assert.Equal("0",cells["C4"].Value);
        var html=RestaurantFinanceExport.PrintHtml(Html,[new(Html,0m,null)]);
        Assert.Contains("dir=\"rtl\"",html);Assert.DoesNotContain("<img",html);Assert.Contains("&lt;img",html);
        Assert.Throws<ArgumentException>(()=>RestaurantFinanceExport.Xlsx("fixture",[new("fraction",1.1m,null)]));
        Assert.Throws<ArgumentOutOfRangeException>(()=>RestaurantFinanceExport.Xlsx("fixture",Enumerable.Repeat(new RestaurantFinanceExportRow("row",1m,null),2001).ToArray()));
    }
}
