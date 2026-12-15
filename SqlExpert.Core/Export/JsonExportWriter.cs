using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SqlExpert.Core.Export;

/// <summary>
/// JSON export: an indented array of objects keyed by column name, or an array of arrays when column captions are
/// omitted. Typed values: numbers, true/false, null, ISO date/time strings, base64 for binary. Duplicate column names
/// get a "_2", "_3"… suffix.
/// </summary>
public static class JsonExportWriter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Write(ExportTable table, ExportOptions options)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            var names = DataExport.UniqueNames(table.Columns);
            w.WriteStartArray();
            foreach (var row in table.Rows)
            {
                if (options.OmitColumnCaptions) w.WriteStartArray();
                else w.WriteStartObject();
                for (var i = 0; i < table.Columns.Count; i++)
                {
                    if (!options.OmitColumnCaptions) w.WritePropertyName(names[i]);
                    WriteValue(w, i < row.Length ? row[i] : null);
                }
                if (options.OmitColumnCaptions) w.WriteEndArray();
                else w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan) + Environment.NewLine;
    }

    private static void WriteValue(Utf8JsonWriter w, object? v)
    {
        switch (v)
        {
            case null or DBNull: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case byte n: w.WriteNumberValue(n); break;
            case sbyte n: w.WriteNumberValue(n); break;
            case short n: w.WriteNumberValue(n); break;
            case ushort n: w.WriteNumberValue(n); break;
            case int n: w.WriteNumberValue(n); break;
            case uint n: w.WriteNumberValue(n); break;
            case long n: w.WriteNumberValue(n); break;
            case ulong n: w.WriteNumberValue(n); break;
            case decimal n: w.WriteNumberValue(n); break;
            case float f when float.IsFinite(f): w.WriteNumberValue(f); break;
            case double d when double.IsFinite(d): w.WriteNumberValue(d); break;
            case byte[] bytes: w.WriteBase64StringValue(bytes); break;
            case Guid g: w.WriteStringValue(g.ToString("D")); break;
            case DateTime dt: w.WriteStringValue(DataExport.FormatDateTime(dt)); break;
            default: w.WriteStringValue(DataExport.TextValue(v)); break;
        }
    }
}
