using System.Text;

namespace SqlExpert.Core.Export;

/// <summary>
/// CSV export: UTF-8 (the BOM is added by <see cref="DataExport.WriteFile"/>), ';' separator, RFC 4180 quoting
/// (a field with ';', '"', CR or LF is quoted, and '"' is doubled), CRLF line ends, NULL as an empty field.
/// </summary>
public static class CsvExportWriter
{
    public const char Separator = ';';

    public static string Write(ExportTable table, ExportOptions options)
    {
        var sb = new StringBuilder();
        if (!options.OmitColumnCaptions)
        {
            AppendRow(sb, table.Columns.Select(c => c.Name));
        }
        foreach (var row in table.Rows)
        {
            var fields = new string[table.Columns.Count];
            for (var i = 0; i < fields.Length; i++)
                fields[i] = DataExport.TextValue(i < row.Length ? row[i] : null);
            AppendRow(sb, fields);
        }
        return sb.ToString();
    }

    private static void AppendRow(StringBuilder sb, IEnumerable<string> fields)
    {
        var first = true;
        foreach (var f in fields)
        {
            if (!first) sb.Append(Separator);
            first = false;
            sb.Append(Quote(f));
        }
        sb.Append("\r\n");
    }

    /// <summary>RFC 4180 quoting for the ';' separator.</summary>
    public static string Quote(string field)
    {
        var needsQuotes = field.IndexOfAny(new[] { Separator, '"', '\r', '\n' }) >= 0;
        return needsQuotes ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
    }
}
