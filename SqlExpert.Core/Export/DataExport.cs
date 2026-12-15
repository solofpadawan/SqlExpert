using System.Globalization;
using System.Text;

namespace SqlExpert.Core.Export;

/// <summary>File formats of "Export Data".</summary>
public enum ExportFormat
{
    Csv,
    Json,
    Xlsx
}

/// <summary>One exported column: the caption shown in the grid header and the SQL type name (when known).</summary>
public sealed record ExportColumn(string Name, string? TypeName = null);

/// <summary>
/// Snapshot of the rows shown in a grid, in the grid's current column order. Values are the raw CLR values
/// (DBNull / null = NULL).
/// </summary>
public sealed class ExportTable
{
    public ExportTable(IReadOnlyList<ExportColumn> columns, IReadOnlyList<object?[]> rows, string suggestedName = "query")
    {
        Columns = columns;
        Rows = rows;
        SuggestedName = suggestedName;
    }

    public IReadOnlyList<ExportColumn> Columns { get; }
    public IReadOnlyList<object?[]> Rows { get; }
    /// <summary>Base name of the destination file (table name, or "query").</summary>
    public string SuggestedName { get; }
}

/// <summary>Options shared by the writers.</summary>
public sealed record ExportOptions(bool OmitColumnCaptions = false);

/// <summary>Format names, extensions and value formatting of "Export Data".</summary>
public static class DataExport
{
    private static readonly UTF8Encoding Utf8Bom = new(encoderShouldEmitUTF8Identifier: true);

    public static string Extension(ExportFormat format) => format switch
    {
        ExportFormat.Json => ".json",
        ExportFormat.Xlsx => ".xlsx",
        _ => ".csv"
    };

    /// <summary>Save dialog filter with the chosen format first.</summary>
    public static string DialogFilter(ExportFormat format)
    {
        var csv = "CSV (separado por ponto e vírgula) (*.csv)|*.csv";
        var json = "JSON (*.json)|*.json";
        var xlsx = "Excel (*.xlsx)|*.xlsx";
        var all = "Todos os arquivos (*.*)|*.*";
        var ordered = format switch
        {
            ExportFormat.Json => new[] { json, csv, xlsx },
            ExportFormat.Xlsx => new[] { xlsx, csv, json },
            _ => new[] { csv, json, xlsx }
        };
        return string.Join("|", ordered) + "|" + all;
    }

    /// <summary>Settings key of a format ("csv", "json", "xlsx").</summary>
    public static string FormatKey(ExportFormat format) => format switch
    {
        ExportFormat.Json => "json",
        ExportFormat.Xlsx => "xlsx",
        _ => "csv"
    };

    public static ExportFormat ParseFormatKey(string? key) => key?.Trim().ToLowerInvariant() switch
    {
        "json" => ExportFormat.Json,
        "xlsx" => ExportFormat.Xlsx,
        _ => ExportFormat.Csv
    };

    /// <summary>Writes <paramref name="table"/> to <paramref name="path"/> (replaces the file).</summary>
    public static void WriteFile(string path, ExportFormat format, ExportTable table, ExportOptions options)
    {
        switch (format)
        {
            case ExportFormat.Json:
                File.WriteAllText(path, JsonExportWriter.Write(table, options), new UTF8Encoding(false));
                break;
            case ExportFormat.Xlsx:
                XlsxExportWriter.WriteFile(path, table, options);
                break;
            default:
                File.WriteAllText(path, CsvExportWriter.Write(table, options), Utf8Bom);
                break;
        }
    }

    /// <summary>Safe file name (without extension) from a table name; "query" when empty.</summary>
    public static string SafeFileName(string? name)
    {
        var s = (name ?? "").Trim();
        if (s.Length == 0) return "query";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        var result = sb.ToString().Trim().TrimEnd('.');
        return result.Length == 0 ? "query" : result;
    }

    /// <summary>
    /// Column names made unique (case-insensitive, as JSON consumers and spreadsheets usually compare them): the second
    /// "Id" becomes "Id_2", the third "Id_3"…; empty names become "Column1", "Column2"…
    /// </summary>
    public static List<string> UniqueNames(IReadOnlyList<ExportColumn> columns)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(columns.Count);
        for (var i = 0; i < columns.Count; i++)
        {
            var baseName = string.IsNullOrWhiteSpace(columns[i].Name) ? "Column" + (i + 1) : columns[i].Name;
            var name = baseName;
            var n = 2;
            while (!used.Add(name)) name = baseName + "_" + n++;
            result.Add(name);
        }
        return result;
    }

    public static bool IsNull(object? v) => v is null || v is DBNull;

    /// <summary>Text of a value in CSV: invariant numbers, ISO dates, base64 binary, empty for NULL.</summary>
    public static string TextValue(object? v) => v switch
    {
        null or DBNull => "",
        string s => s,
        bool b => b ? "true" : "false",
        byte or sbyte or short or ushort or int or uint or long or ulong => Convert.ToString(v, CultureInfo.InvariantCulture)!,
        float f => float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : f.ToString(CultureInfo.InvariantCulture),
        double d => double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : d.ToString(CultureInfo.InvariantCulture),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        DateTime dt => FormatDateTime(dt),
        DateTimeOffset dto => dto.ToString(dto.Millisecond != 0 ? "yyyy-MM-dd HH:mm:ss.fff zzz" : "yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
        TimeSpan ts => FormatTimeSpan(ts),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString(t.Millisecond != 0 ? "HH:mm:ss.fff" : "HH:mm:ss", CultureInfo.InvariantCulture),
        Guid g => g.ToString("D"),
        byte[] bytes => Convert.ToBase64String(bytes),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    /// <summary>"yyyy-MM-dd HH:mm:ss", with fractional seconds (trailing zeros trimmed) when the value has them.</summary>
    public static string FormatDateTime(DateTime dt)
    {
        var frac = dt.Ticks % TimeSpan.TicksPerSecond;
        return frac == 0
            ? dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture).TrimEnd('0');
    }


    private static string FormatTimeSpan(TimeSpan ts)
    {
        var sign = ts < TimeSpan.Zero ? "-" : "";
        var a = ts.Duration();
        var text = $"{sign}{(int)a.TotalHours:00}:{a.Minutes:00}:{a.Seconds:00}";
        var frac = a.Ticks % TimeSpan.TicksPerSecond;
        return frac == 0 ? text : text + "." + (frac.ToString("0000000", CultureInfo.InvariantCulture)).TrimEnd('0');
    }
}
