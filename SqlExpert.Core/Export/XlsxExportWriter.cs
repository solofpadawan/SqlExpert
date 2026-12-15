using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace SqlExpert.Core.Export;

/// <summary>
/// Minimal .xlsx (SpreadsheetML) writer using only System.IO.Compression: one worksheet, inline strings (escaped, control
/// characters removed), typed number and boolean cells, dates as Excel serial numbers with a date-time format, bold
/// header row. Duplicate column names are kept as they are (spreadsheet headers need not be unique).
/// </summary>
public static class XlsxExportWriter
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const int StyleDefault = 0;
    private const int StyleBold = 1;
    private const int StyleDateTime = 2;
    private const int StyleDate = 3;
    private const int StyleTime = 4;
    private const int MaxCellText = 32767;
    private const int MaxRows = 1_048_576;
    /// <summary>Earlier dates (and the Excel 1900 leap-year bug range) are written as ISO text.</summary>
    private static readonly DateTime ExcelMinDate = new(1900, 3, 1);

    public static void WriteFile(string path, ExportTable table, ExportOptions options)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        Write(stream, table, options);
    }

    public static void Write(Stream stream, ExportTable table, ExportOptions options)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        AddText(zip, "[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
            "</Types>");
        AddText(zip, "_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>");
        AddText(zip, "xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<workbook xmlns=\"{MainNs}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        AddText(zip, "xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>");
        AddText(zip, "xl/styles.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            $"<styleSheet xmlns=\"{MainNs}\">" +
            "<numFmts count=\"3\">" +
            "<numFmt numFmtId=\"164\" formatCode=\"yyyy-mm-dd hh:mm:ss\"/>" +
            "<numFmt numFmtId=\"165\" formatCode=\"yyyy-mm-dd\"/>" +
            "<numFmt numFmtId=\"166\" formatCode=\"hh:mm:ss\"/>" +
            "</numFmts>" +
            "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"5\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
            "<xf numFmtId=\"165\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
            "<xf numFmtId=\"166\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyNumberFormat=\"1\"/>" +
            "</cellXfs>" +
            "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
            "</styleSheet>");

        var entry = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal);
        using var es = entry.Open();
        using var x = XmlWriter.Create(es, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false, CloseOutput = false });
        WriteSheet(x, table, options);
    }

    private static void WriteSheet(XmlWriter x, ExportTable table, ExportOptions options)
    {
        var header = !options.OmitColumnCaptions;
        var totalRows = table.Rows.Count + (header ? 1 : 0);
        if (totalRows > MaxRows)
            throw new InvalidOperationException($"O Excel aceita no máximo {MaxRows:N0} linhas por planilha ({totalRows:N0} seriam gravadas).");

        x.WriteStartDocument(true);
        x.WriteStartElement("worksheet", MainNs);
        if (header && table.Columns.Count > 0)
        {
            x.WriteStartElement("sheetViews", MainNs);
            x.WriteStartElement("sheetView", MainNs);
            x.WriteAttributeString("workbookViewId", "0");
            x.WriteStartElement("pane", MainNs);
            x.WriteAttributeString("ySplit", "1");
            x.WriteAttributeString("topLeftCell", "A2");
            x.WriteAttributeString("activePane", "bottomLeft");
            x.WriteAttributeString("state", "frozen");
            x.WriteEndElement();
            x.WriteEndElement();
            x.WriteEndElement();
        }
        x.WriteStartElement("sheetData", MainNs);
        var r = 1;
        if (header)
        {
            x.WriteStartElement("row", MainNs);
            x.WriteAttributeString("r", "1");
            for (var c = 0; c < table.Columns.Count; c++)
                WriteInlineString(x, CellRef(c, r), table.Columns[c].Name, StyleBold);
            x.WriteEndElement();
            r++;
        }
        foreach (var row in table.Rows)
        {
            x.WriteStartElement("row", MainNs);
            x.WriteAttributeString("r", r.ToString(CultureInfo.InvariantCulture));
            for (var c = 0; c < table.Columns.Count; c++)
                WriteValue(x, CellRef(c, r), c < row.Length ? row[c] : null, table.Columns[c].TypeName);
            x.WriteEndElement();
            r++;
        }
        x.WriteEndElement(); // sheetData
        x.WriteEndElement(); // worksheet
        x.WriteEndDocument();
    }

    private static void WriteValue(XmlWriter x, string cell, object? v, string? typeName)
    {
        switch (v)
        {
            case null or DBNull:
                return;
            case bool b:
                x.WriteStartElement("c", MainNs);
                x.WriteAttributeString("r", cell);
                x.WriteAttributeString("t", "b");
                x.WriteElementString("v", MainNs, b ? "1" : "0");
                x.WriteEndElement();
                return;
            case byte or sbyte or short or ushort or int or uint or long or ulong or decimal:
                WriteNumber(x, cell, Convert.ToString(v, CultureInfo.InvariantCulture)!);
                return;
            case float f when float.IsFinite(f):
                WriteNumber(x, cell, f.ToString("R", CultureInfo.InvariantCulture));
                return;
            case double d when double.IsFinite(d):
                WriteNumber(x, cell, d.ToString("R", CultureInfo.InvariantCulture));
                return;
            case DateTime dt when dt >= ExcelMinDate:
                WriteNumber(x, cell, dt.ToOADate().ToString("R", CultureInfo.InvariantCulture),
                    string.Equals(typeName?.Trim(), "date", StringComparison.OrdinalIgnoreCase) ? StyleDate : StyleDateTime);
                return;
            case TimeSpan ts when ts >= TimeSpan.Zero && ts < TimeSpan.FromDays(1):
                WriteNumber(x, cell, ts.TotalDays.ToString("R", CultureInfo.InvariantCulture), StyleTime);
                return;
            default:
                WriteInlineString(x, cell, DataExport.TextValue(v), StyleDefault);
                return;
        }
    }

    private static void WriteNumber(XmlWriter x, string cell, string value, int style = StyleDefault)
    {
        x.WriteStartElement("c", MainNs);
        x.WriteAttributeString("r", cell);
        if (style != StyleDefault) x.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
        x.WriteElementString("v", MainNs, value);
        x.WriteEndElement();
    }

    private static void WriteInlineString(XmlWriter x, string cell, string text, int style)
    {
        text = CleanText(text);
        x.WriteStartElement("c", MainNs);
        x.WriteAttributeString("r", cell);
        x.WriteAttributeString("t", "inlineStr");
        if (style != StyleDefault) x.WriteAttributeString("s", style.ToString(CultureInfo.InvariantCulture));
        x.WriteStartElement("is", MainNs);
        x.WriteStartElement("t", MainNs);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
            x.WriteAttributeString("xml", "space", null, "preserve");
        x.WriteString(text);
        x.WriteEndElement();
        x.WriteEndElement();
        x.WriteEndElement();
    }

    /// <summary>Removes characters not allowed in XML 1.0 and cuts text at the Excel cell limit.</summary>
    public static string CleanText(string text)
    {
        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            var ok = XmlConvert.IsXmlChar(ch) || (char.IsHighSurrogate(ch) && i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], ch));
            if (char.IsLowSurrogate(ch)) ok = i > 0 && char.IsHighSurrogate(text[i - 1]);
            if (!ok)
            {
                sb ??= new StringBuilder(text, 0, i, text.Length);
                continue;
            }
            sb?.Append(ch);
        }
        var result = sb?.ToString() ?? text;
        return result.Length > MaxCellText ? result[..MaxCellText] : result;
    }

    /// <summary>"A1", "Z3", "AA10"…</summary>
    public static string CellRef(int columnIndex, int row)
    {
        var sb = new StringBuilder();
        var n = columnIndex + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + n % 26));
            n /= 26;
        }
        return sb.Append(row.ToString(CultureInfo.InvariantCulture)).ToString();
    }

    private static void AddText(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        var bytes = new UTF8Encoding(false).GetBytes(content);
        s.Write(bytes, 0, bytes.Length);
    }
}
