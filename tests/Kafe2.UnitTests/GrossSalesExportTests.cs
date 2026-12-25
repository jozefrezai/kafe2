using System.IO.Compression;
using System.Xml.Linq;
using Kafe2.Application.Growth;
using Xunit;
namespace Kafe2.UnitTests;
public sealed class GrossSalesExportTests
{
    private static readonly DateOnly Day = new(2026, 12, 20);
    private static readonly string Dangerous = "=HYPERLINK(\"x\",\"<script>\")";
    private static XDocument Sheet(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        using var file = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        return XDocument.Load(file);
    }
    [Fact]
    public void ExactTomanPriorHoursZeroDayAndUntrustedBranchAgreeInPrintAndXlsx()
    {
        (DateOnly,decimal,long)[] days=[(Day,1000000000000001m,2),(Day.AddDays(1),0m,0)];
        var hours=Enumerable.Range(0,24).Select(h=>(h,h==12?2L:0L)).ToArray();
        (string,decimal,long)[] branches=[(Dangerous,1000000000000001m,2)];
        var bytes=GrowthReportExport.GrossSalesXlsx(Day,Day.AddDays(1),Dangerous,Day.AddDays(-2),5m,days,hours,branches,false);
        var html=GrowthReportExport.GrossSalesPrintHtml(Day,Day.AddDays(1),Dangerous,Day.AddDays(-2),5m,days,hours,branches,false);
        var sheet=Sheet(bytes);var ns=sheet.Root!.Name.Namespace;
        var cells=sheet.Descendants(ns+"c").ToArray();
        Assert.Equal("1",sheet.Descendants(ns+"sheetView").Single().Attribute("rightToLeft")!.Value);
        Assert.DoesNotContain(sheet.Descendants(),x=>x.Name==ns+"f");
        Assert.All(cells.Where(c=>c.Value==Dangerous),c=>Assert.Equal("inlineStr",c.Attribute("t")!.Value));
        Assert.Equal(2,cells.Count(c=>c.Value==Dangerous));
        Assert.All(cells.Where(c=>c.Value=="100000000000000.1"),c=>Assert.Equal("inlineStr",c.Attribute("t")!.Value));
        Assert.Contains(cells,c=>c.Value=="100000000000000.1");
        Assert.Contains(cells,c=>c.Value=="99999999999999.6");
        Assert.Contains(cells,c=>c.Value=="0.5");Assert.Contains(cells,c=>c.Value=="0.0");
        Assert.Contains("100000000000000.1",html);Assert.Contains("99999999999999.6",html);
        Assert.Contains("0.5",html);Assert.Contains("0.0",html);Assert.DoesNotContain("<script>",html);Assert.Contains("&lt;script&gt;",html);
    }
    [Fact]
    public void RejectsInconsistentHoursAndMissingBranchBalance()
    {
        (DateOnly,decimal,long)[] days=[(Day,1m,1)];
        var hours=Enumerable.Range(0,24).Select(h=>(h,0L)).ToArray();
        Assert.Throws<InvalidOperationException>(()=>GrowthReportExport.GrossSalesXlsx(Day,Day,null,null,null,days,hours,[],false));
        hours[0]=(0,1);
        Assert.Throws<InvalidOperationException>(()=>GrowthReportExport.GrossSalesXlsx(Day,Day,null,null,null,days,hours,[],false));
    }
    [Fact]
    public void CappedBranchListStillContainsFullTotals()
    {
        (DateOnly,decimal,long)[] days=[(Day,1010m,101)];
        var hours=Enumerable.Range(0,24).Select(h=>(h,h==0?101L:0L)).ToArray();
        var branches=Enumerable.Range(0,100).Select(i=>("Branch"+i,10m,1L)).ToArray();
        var sheet=Sheet(GrowthReportExport.GrossSalesXlsx(Day,Day,null,null,null,days,hours,branches,true));
        var ns=sheet.Root!.Name.Namespace;
        Assert.Contains(sheet.Descendants(ns+"c"),c=>c.Value=="101.0");
        Assert.Contains(sheet.Descendants(ns+"c"),c=>c.Value.Contains("۱۰۰ شعبه"));
        Assert.Throws<InvalidOperationException>(()=>GrowthReportExport.GrossSalesXlsx(Day,Day,null,null,null,days,hours,branches,false));
    }
}
