using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Kafe2.Application.RestaurantWeb;

public sealed record RestaurantFinanceExportRow(string Label,decimal? CurrentRial,decimal? PreviousRial);

/// <summary>Formats authorized snapshots only. Text labels and exact high-precision amounts are never formulas.</summary>
public static class RestaurantFinanceExport
{
    private const string Office="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relation="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelation="http://schemas.openxmlformats.org/package/2006/relationships";

    public static byte[] Xlsx(string heading,IReadOnlyList<RestaurantFinanceExportRow> data)
    {
        if(data.Count>2000)throw new ArgumentOutOfRangeException(nameof(data));
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            Write(archive,"[Content_Types].xml","""
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                <Default Extension="xml" ContentType="application/xml"/>
                <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            Write(archive,"_rels/.rels",
                $"<Relationships xmlns='{PackageRelation}'><Relationship Id='rId1' Type='{Relation}/officeDocument' Target='xl/workbook.xml'/></Relationships>");
            Write(archive,"xl/workbook.xml",
                $"<workbook xmlns='{Office}' xmlns:r='{Relation}'><sheets><sheet name='گزارش مالی' sheetId='1' r:id='rId1'/></sheets></workbook>");
            Write(archive,"xl/_rels/workbook.xml.rels",
                $"<Relationships xmlns='{PackageRelation}'><Relationship Id='rId1' Type='{Relation}/worksheet' Target='worksheets/sheet1.xml'/></Relationships>");
            using var sheet=archive.CreateEntry("xl/worksheets/sheet1.xml",CompressionLevel.Optimal).Open();
            using var xml=XmlWriter.Create(sheet,new XmlWriterSettings{Encoding=new UTF8Encoding(false)});
            xml.WriteStartDocument();
            xml.WriteStartElement("worksheet",Office);
            xml.WriteStartElement("sheetViews",Office);xml.WriteStartElement("sheetView",Office);
            xml.WriteAttributeString("workbookViewId","0");xml.WriteAttributeString("rightToLeft","1");
            xml.WriteEndElement();xml.WriteEndElement();
            xml.WriteStartElement("sheetData",Office);
            var i=0;
            Row(heading);Row("عنوان","ماه انتخابی، ریال","ماه قبل، ریال");
            foreach(var x in data)
            {
                i++;xml.WriteStartElement("row",Office);
                Cell('A',x.Label,false);Amount('B',x.CurrentRial);Amount('C',x.PreviousRial);
                xml.WriteEndElement();
            }
            xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndDocument();

            void Row(params string[] labels)
            {
                i++;xml.WriteStartElement("row",Office);
                for(var col=0;col<labels.Length;col++)Cell((char)('A'+col),labels[col],false);
                xml.WriteEndElement();
            }
            void Amount(char col,decimal? value)
            {
                if(value is null)return;
                if(decimal.Truncate(value.Value)!=value.Value)throw new ArgumentException("Expected integer rial amounts.");
                Cell(col,value.Value.ToString("0",CultureInfo.InvariantCulture),decimal.Abs(value.Value)<1_000_000_000_000_000m);
            }
            void Cell(char col,string value,bool numeric)
            {
                xml.WriteStartElement("c",Office);
                xml.WriteAttributeString("r",col+i.ToString(CultureInfo.InvariantCulture));
                if(numeric)xml.WriteElementString("v",Office,value);
                else
                {
                    xml.WriteAttributeString("t","inlineStr");xml.WriteStartElement("is",Office);
                    xml.WriteElementString("t",Office,new string(value.Where(XmlConvert.IsXmlChar).Take(240).ToArray()));
                    xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
        }
        return buffer.ToArray();
    }


    public static string PrintHtml(string heading,IReadOnlyList<RestaurantFinanceExportRow> data)
    {
        if(data.Count>2000)throw new ArgumentOutOfRangeException(nameof(data));
        var encode=System.Text.Encodings.Web.HtmlEncoder.Default;
        var html=new StringBuilder("""
            <!doctype html><html lang="fa" dir="rtl"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>گزارش مالی کافه‌یاب</title><link rel="stylesheet" href="/restaurant-finance-print.css">
            <script type="module" src="/restaurant-finance-print.js"></script>
            <main><button type="button" id="print-report">چاپ یا ذخیرهٔ PDF</button><h1>
            """);
        html.Append(encode.Encode(heading)).Append("</h1><table><thead><tr><th>عنوان</th><th>ماه انتخابی، ریال</th><th>ماه قبل، ریال</th></tr></thead><tbody>");
        foreach(var x in data)
            html.Append("<tr><th scope='row'>").Append(encode.Encode(x.Label)).Append("</th><td>")
                .Append(Cell(x.CurrentRial)).Append("</td><td>").Append(Cell(x.PreviousRial)).Append("</td></tr>");
        return html.Append("</tbody></table></main></html>").ToString();
        static string Cell(decimal? value)=>value?.ToString("N0",CultureInfo.InvariantCulture)??"";
    }

    private static void Write(ZipArchive zip,string name,string text)
    {
        using var writer=new StreamWriter(zip.CreateEntry(name,CompressionLevel.Optimal).Open(),new UTF8Encoding(false));
        writer.Write(text);
    }
}
