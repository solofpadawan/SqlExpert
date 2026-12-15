using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using SqlExpert.Core.Export;

namespace SqlExpert.Tests;

/// <summary>Export Data writers: CSV, JSON and XLSX.</summary>
public class DataExportTests
{
    private static readonly DateTime When = new(2026, 12, 15, 16, 5, 9);

    private static ExportTable Sample() => new(
        new[] { new ExportColumn("Id"), new ExportColumn("Name"), new ExportColumn("Price"), new ExportColumn("When"), new ExportColumn("Ok"), new ExportColumn("Data") },
        new List<object?[]>
        {
            new object?[] { 1, "Ana; \"A\"", 12.5m, When, true, new byte[] { 1, 2, 3 } },
            new object?[] { 2, null, null, DBNull.Value, false, null },
            new object?[] { 3, "linha1\nlinha2", 0.001, new DateTime(2026, 1, 2, 3, 4, 5, 120), null, Array.Empty<byte>() },
        });

    // ===== CSV =====

    [Fact]
    public void Csv_HeaderRowsQuotingNullsAndTypes()
    {
        var csv = CsvExportWriter.Write(Sample(), new ExportOptions());
        var expected =
            "Id;Name;Price;When;Ok;Data\r\n" +
            "1;\"Ana; \"\"A\"\"\";12.5;2026-12-15 16:05:09;true;AQID\r\n" +
            "2;;;;false;\r\n" +
            "3;\"linha1\nlinha2\";0.001;2026-01-02 03:04:05.12;;\r\n";
        Assert.Equal(expected, csv);
    }

    [Fact]
    public void Csv_OmitCaptions_HasNoHeaderRow()
    {
        var csv = CsvExportWriter.Write(Sample(), new ExportOptions(OmitColumnCaptions: true));
        Assert.StartsWith("1;", csv);
        Assert.DoesNotContain("Id;Name", csv);
        Assert.Equal(3, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("x\r\ny", "\"x\r\ny\"")]
    [InlineData("", "")]
    public void Csv_Quote_FollowsRfc4180(string input, string expected) => Assert.Equal(expected, CsvExportWriter.Quote(input));

    [Fact]
    public void Csv_File_IsUtf8WithBom()
    {
        var path = Path.Combine(Path.GetTempPath(), "sqlexpert-export-" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            DataExport.WriteFile(path, ExportFormat.Csv, Sample(), new ExportOptions());
            var bytes = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
            Assert.Contains("Ana", Encoding.UTF8.GetString(bytes));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Csv_DuplicateAndEmptyColumnNames_AreKeptInHeader()
    {
        var t = new ExportTable(new[] { new ExportColumn("Id"), new ExportColumn("Id"), new ExportColumn("") },
            new List<object?[]> { new object?[] { 1, 2, 3 } });
        Assert.StartsWith("Id;Id;\r\n", CsvExportWriter.Write(t, new ExportOptions()));
    }

    // ===== JSON =====

    [Fact]
    public void Json_ArrayOfObjects_TypedValues()
    {
        var json = JsonExportWriter.Write(Sample(), new ExportOptions());
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(System.Text.Json.JsonValueKind.Array, doc.RootElement.ValueKind);
        var first = doc.RootElement[0];
        Assert.Equal(1, first.GetProperty("Id").GetInt32());
        Assert.Equal("Ana; \"A\"", first.GetProperty("Name").GetString());
        Assert.Equal(12.5m, first.GetProperty("Price").GetDecimal());
        Assert.Equal("2026-12-15 16:05:09", first.GetProperty("When").GetString());
        Assert.True(first.GetProperty("Ok").GetBoolean());
        Assert.Equal(new byte[] { 1, 2, 3 }, first.GetProperty("Data").GetBytesFromBase64());

        var second = doc.RootElement[1];
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("Name").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("Price").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("When").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, second.GetProperty("Data").ValueKind);
        Assert.Contains("\n", json); // indented
    }

    [Fact]
    public void Json_OmitCaptions_ArrayOfArrays()
    {
        var json = JsonExportWriter.Write(Sample(), new ExportOptions(OmitColumnCaptions: true));
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(3, doc.RootElement.GetArrayLength());
        Assert.Equal(System.Text.Json.JsonValueKind.Array, doc.RootElement[0].ValueKind);
        Assert.Equal(6, doc.RootElement[0].GetArrayLength());
        Assert.Equal("Ana; \"A\"", doc.RootElement[0][1].GetString());
        Assert.DoesNotContain("\"Name\"", json);
    }

    [Fact]
    public void Json_DuplicateAndEmptyNames_AreMadeUnique()
    {
        var t = new ExportTable(new[] { new ExportColumn("Id"), new ExportColumn("id"), new ExportColumn("Id"), new ExportColumn("") },
            new List<object?[]> { new object?[] { 1, 2, 3, 4 } });
        using var doc = System.Text.Json.JsonDocument.Parse(JsonExportWriter.Write(t, new ExportOptions()));
        var names = doc.RootElement[0].EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(new[] { "Id", "id_2", "Id_3", "Column4" }, names);
        Assert.Equal(3, doc.RootElement[0].GetProperty("Id_3").GetInt32());
    }

    [Fact]
    public void Json_SpecialCharactersAreEscaped_AndAccentsKept()
    {
        var t = new ExportTable(new[] { new ExportColumn("T") }, new List<object?[]> { new object?[] { "a\"b\\c\td\né" } });
        var json = JsonExportWriter.Write(t, new ExportOptions());
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal("a\"b\\c\td\né", doc.RootElement[0].GetProperty("T").GetString());
    }

    // ===== XLSX =====

    private static ZipArchive OpenXlsx(ExportTable table, ExportOptions options, out MemoryStream ms)
    {
        ms = new MemoryStream();
        XlsxExportWriter.Write(ms, table, options);
        ms.Position = 0;
        return new ZipArchive(ms, ZipArchiveMode.Read);
    }

    private static XDocument ReadPart(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name);
        Assert.NotNull(entry);
        using var s = entry!.Open();
        return XDocument.Load(s);
    }

    [Fact]
    public void Xlsx_IsValidZipWithExpectedParts()
    {
        using var zip = OpenXlsx(Sample(), new ExportOptions(), out var ms);
        var names = zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "[Content_Types].xml", "_rels/.rels", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/workbook.xml", "xl/worksheets/sheet1.xml" }.OrderBy(n => n, StringComparer.Ordinal), names);
        foreach (var part in names) ReadPart(zip, part); // every part is well-formed XML
        ms.Dispose();
    }

    [Fact]
    public void Xlsx_TypedCells_BoldHeader_EscapedStrings_NullsOmitted()
    {
        using var zip = OpenXlsx(Sample(), new ExportOptions(), out var ms);
        var sheet = ReadPart(zip, "xl/worksheets/sheet1.xml");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var rows = sheet.Descendants(ns + "row").ToList();
        Assert.Equal(4, rows.Count);

        var header = rows[0].Elements(ns + "c").ToList();
        Assert.Equal(new[] { "Id", "Name", "Price", "When", "Ok", "Data" }, header.Select(c => c.Value));
        Assert.All(header, c => Assert.Equal("1", c.Attribute("s")?.Value));

        var r2 = rows[1].Elements(ns + "c").ToDictionary(c => c.Attribute("r")!.Value);
        Assert.Equal("1", r2["A2"].Element(ns + "v")!.Value);
        Assert.Null(r2["A2"].Attribute("t")); // number
        Assert.Equal("inlineStr", r2["B2"].Attribute("t")!.Value);
        Assert.Equal("Ana; \"A\"", r2["B2"].Value);
        Assert.Equal("12.5", r2["C2"].Element(ns + "v")!.Value);
        Assert.Equal("2", r2["D2"].Attribute("s")!.Value); // date-time style
        Assert.Equal(When.ToOADate(), double.Parse(r2["D2"].Element(ns + "v")!.Value, System.Globalization.CultureInfo.InvariantCulture), 8);
        Assert.Equal("b", r2["E2"].Attribute("t")!.Value);
        Assert.Equal("1", r2["E2"].Element(ns + "v")!.Value);
        Assert.Equal("AQID", r2["F2"].Value); // base64 text

        var r3 = rows[2].Elements(ns + "c").Select(c => c.Attribute("r")!.Value).ToArray();
        Assert.Equal(new[] { "A3", "E3" }, r3); // NULL cells are left out
        ms.Dispose();
    }

    [Fact]
    public void Xlsx_EscapesMarkupAndDropsInvalidXmlChars()
    {
        var t = new ExportTable(new[] { new ExportColumn("A<&>") },
            new List<object?[]> { new object?[] { "<x> & \"y\" \u0001\u0002 end" }, new object?[] { "  padded  " } });
        using var zip = OpenXlsx(t, new ExportOptions(), out var ms);
        var sheet = ReadPart(zip, "xl/worksheets/sheet1.xml");
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var cells = sheet.Descendants(ns + "c").ToList();
        Assert.Equal("A<&>", cells[0].Value);
        Assert.Equal("<x> & \"y\"  end", cells[1].Value);
        Assert.Equal("preserve", cells[2].Descendants(ns + "t").Single().Attribute(XNamespace.Xml + "space")?.Value);
        ms.Dispose();
    }

    [Fact]
    public void Xlsx_OmitCaptions_StartsWithData_AndKeepsDuplicateNames()
    {
        var t = new ExportTable(new[] { new ExportColumn("Id"), new ExportColumn("Id") },
            new List<object?[]> { new object?[] { 7, 8 } });
        using (var zip = OpenXlsx(t, new ExportOptions(), out var ms))
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = ReadPart(zip, "xl/worksheets/sheet1.xml").Descendants(ns + "row").ToList();
            Assert.Equal(2, rows.Count);
            Assert.Equal(new[] { "Id", "Id" }, rows[0].Elements(ns + "c").Select(c => c.Value));
            ms.Dispose();
        }
        using (var zip = OpenXlsx(t, new ExportOptions(OmitColumnCaptions: true), out var ms))
        {
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows = ReadPart(zip, "xl/worksheets/sheet1.xml").Descendants(ns + "row").ToList();
            var row = Assert.Single(rows);
            Assert.Equal("1", row.Attribute("r")!.Value);
            Assert.Equal(new[] { "7", "8" }, row.Elements(ns + "c").Select(c => c.Value));
            ms.Dispose();
        }
    }

    [Fact]
    public void Xlsx_DateColumn_UsesDateStyle_AndEarlyDatesAreText()
    {
        var t = new ExportTable(new[] { new ExportColumn("D", "date"), new ExportColumn("Old") },
            new List<object?[]> { new object?[] { new DateTime(2026, 5, 4), new DateTime(1850, 1, 1) } });
        using var zip = OpenXlsx(t, new ExportOptions(OmitColumnCaptions: true), out var ms);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var cells = ReadPart(zip, "xl/worksheets/sheet1.xml").Descendants(ns + "c").ToList();
        Assert.Equal("3", cells[0].Attribute("s")!.Value);
        Assert.Equal("inlineStr", cells[1].Attribute("t")!.Value);
        Assert.Equal("1850-01-01 00:00:00", cells[1].Value);
        ms.Dispose();
    }

    [Theory]
    [InlineData(0, 1, "A1")]
    [InlineData(25, 3, "Z3")]
    [InlineData(26, 10, "AA10")]
    [InlineData(701, 2, "ZZ2")]
    [InlineData(702, 2, "AAA2")]
    public void Xlsx_CellRef(int col, int row, string expected) => Assert.Equal(expected, XlsxExportWriter.CellRef(col, row));

    // ===== helpers =====

    [Fact]
    public void FormatHelpers_ExtensionsFiltersAndNames()
    {
        Assert.Equal(".csv", DataExport.Extension(ExportFormat.Csv));
        Assert.Equal(".json", DataExport.Extension(ExportFormat.Json));
        Assert.Equal(".xlsx", DataExport.Extension(ExportFormat.Xlsx));
        Assert.StartsWith("Excel (*.xlsx)", DataExport.DialogFilter(ExportFormat.Xlsx));
        Assert.StartsWith("JSON (*.json)", DataExport.DialogFilter(ExportFormat.Json));
        Assert.Equal(ExportFormat.Json, DataExport.ParseFormatKey("JSON"));
        Assert.Equal(ExportFormat.Csv, DataExport.ParseFormatKey(null));
        Assert.Equal("query", DataExport.SafeFileName(" "));
        Assert.Equal("a_b", DataExport.SafeFileName("a/b"));
    }

    [Fact]
    public void TextValue_UsesInvariantCultureAndIsoDates()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("pt-BR");
            Assert.Equal("1234.5", DataExport.TextValue(1234.5m));
            Assert.Equal("2026-12-15 16:05:09", DataExport.TextValue(When));
            Assert.Equal("", DataExport.TextValue(DBNull.Value));
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }
}
