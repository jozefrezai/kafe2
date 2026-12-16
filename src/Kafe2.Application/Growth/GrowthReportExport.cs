using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Xml;

namespace Kafe2.Application.Growth;

public sealed record BranchExportLine(string Branch,long Bookings,decimal CreditRial,decimal DebitRial);

/// <summary>Exports already authorized aggregates only. Stays independent of request authentication and storage.</summary>
public static class GrowthReportExport
{
    private static readonly string[] Headers=["شعبه","تعداد رزرو","بستانکار ریال","بدهکار ریال","خالص ریال"];
    private const string Office="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Relationships="http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    public static byte[] Xlsx(IReadOnlyList<BranchExportLine> lines)
    {
        Validate(lines);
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
                <sheet name="گزارش شعب" sheetId="1" r:id="rId1"/>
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
            Row(xml,1,Headers.Select(x=>(x,false)).ToArray());
            for(var i=0;i<lines.Count;i++)
            {
                var x=lines[i];
                Row(xml,2+i,[(Clean(x.Branch),false),Numeric(x.Bookings),Numeric(x.CreditRial),Numeric(x.DebitRial),Numeric(x.CreditRial-x.DebitRial)]);
            }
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

