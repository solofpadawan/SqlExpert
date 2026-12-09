using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SqlExpert.Core.Documents;

/// <summary>Kind of a tab in a .sqlxtabs file.</summary>
public static class TabsFileKind
{
    public const string SqlEditor = "SqlEditor";
    public const string TableEditor = "TableEditor";
    public const string ProcedureEditor = "ProcedureEditor";

    public static bool IsKnown(string? kind) =>
        kind is SqlEditor or TableEditor or ProcedureEditor;
}

/// <summary>One tab of a .sqlxtabs file, in Windows-bar order.</summary>
public sealed class TabsFileEntry
{
    public string Kind { get; set; } = TabsFileKind.SqlEditor;

    /// <summary>Tab label as shown in the Windows bar (custom name when the tab was renamed, otherwise the default).</summary>
    public string Title { get; set; } = "";

    /// <summary>Position in the Windows bar, starting at 0.</summary>
    public int Order { get; set; }

    /// <summary>True for the tab that was active.</summary>
    public bool Active { get; set; }

    /// <summary>SQL Editor number (1 = "SQL Editor").</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Number { get; set; }

    /// <summary>SQL Editor text, including edits not saved to a file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Sql { get; set; }

    /// <summary>SQL Editor text differs from its file.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? IsModified { get; set; }

    /// <summary>Custom Windows-bar name of a renamed SQL Editor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomTitle { get; set; }

    /// <summary>Schema of a table / procedure.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Schema { get; set; }

    /// <summary>Name of a table / procedure.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ObjectName { get; set; }

    /// <summary>Active page of a table / procedure editor.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SelectedTab { get; set; }
}

/// <summary>
/// Tabs exported to a .sqlxtabs file (Exportar abas... / Importar abas...). Holds only tab names, order and content
/// plus the source database name; no server, address or user name.
/// </summary>
public sealed class TabsFile
{
    public const string FormatId = "SqlExpertTabs";
    public const int CurrentVersion = 1;
    public const string Extension = ".sqlxtabs";

    public string Format { get; set; } = FormatId;

    public int Version { get; set; } = CurrentVersion;

    public DateTimeOffset ExportedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>Database the tabs came from (name only).</summary>
    public string Database { get; set; } = "";

    public List<TabsFileEntry> Tabs { get; set; } = new();
}

/// <summary>Why a tab of an imported file is not opened.</summary>
public enum TabsImportSkipReason
{
    UnknownKind,
    MissingObjectName,
    DuplicateInFile,
    AlreadyOpen,
    ObjectMissing,
    OpenFailed
}

public sealed record TabsImportSkip(TabsFileEntry Entry, TabsImportSkipReason Reason)
{
    public string Description => Reason switch
    {
        TabsImportSkipReason.UnknownKind => "tipo de aba desconhecido",
        TabsImportSkipReason.MissingObjectName => "schema/nome do objeto ausente",
        TabsImportSkipReason.DuplicateInFile => "repetida no arquivo",
        TabsImportSkipReason.AlreadyOpen => "já está aberta",
        TabsImportSkipReason.ObjectMissing => "o objeto não existe neste database",
        _ => "não foi possível abrir a aba"
    };

    public string DisplayText
    {
        get
        {
            var title = string.IsNullOrWhiteSpace(Entry.Title) ? null : Entry.Title.Trim();
            if (Entry.Kind == TabsFileKind.SqlEditor)
                return title ?? WindowTitles.SqlEditorCaption(Entry.Number ?? 1);
            var obj = $"[{Entry.Schema}].[{Entry.ObjectName}]";
            var kind = Entry.Kind == TabsFileKind.TableEditor ? "Tabela" : "Procedure";
            return title is null || title == Entry.ObjectName ? $"{kind} {obj}" : $"{kind} {obj} ({title})";
        }
    }
}

/// <summary>Outcome of reading a .sqlxtabs file: the file, or a pt-BR error for the user.</summary>
public sealed record TabsFileReadResult(TabsFile? File, string? Error)
{
    public bool Ok => File is not null;
}

/// <summary>Reading, writing and planning of .sqlxtabs files.</summary>
public static class TabsFileCodec
{
    /// <summary>Largest file accepted on import.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string Serialize(TabsFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        file.Format = TabsFile.FormatId;
        file.Version = TabsFile.CurrentVersion;
        Renumber(file.Tabs);
        return JsonSerializer.Serialize(file, Options);
    }

    public static void Write(string path, TabsFile file) =>
        File.WriteAllText(path, Serialize(file), new UTF8Encoding(false));

    /// <summary>Reads and validates a .sqlxtabs file. Never throws for bad content: returns a pt-BR error instead.</summary>
    public static TabsFileReadResult Read(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new(null, "O arquivo não foi encontrado.");
            if (info.Length > MaxFileBytes) return new(null, "O arquivo é grande demais para ser importado.");
            return Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(null, "Não foi possível ler o arquivo: " + ex.Message);
        }
    }

    /// <summary>Parses and validates the JSON text of a .sqlxtabs file.</summary>
    public static TabsFileReadResult Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new(null, "O arquivo está vazio.");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json.TrimStart('\uFEFF'), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });
        }
        catch (JsonException)
        {
            return new(null, "O arquivo não é um arquivo de abas válido do SqlExpert (conteúdo ilegível).");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new(null, "O arquivo não é um arquivo de abas do SqlExpert.");
            if (!TryGetProperty(doc.RootElement, "format", out var format) || format.ValueKind != JsonValueKind.String
                || !string.Equals(format.GetString(), TabsFile.FormatId, StringComparison.Ordinal))
                return new(null, "O arquivo não é um arquivo de abas do SqlExpert.");
            if (!TryGetProperty(doc.RootElement, "version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var v))
                return new(null, "O arquivo de abas não informa a versão do formato.");
            if (v > TabsFile.CurrentVersion)
                return new(null, $"O arquivo de abas foi criado por uma versão mais nova do SqlExpert (formato {v}). Atualize o SqlExpert para importá-lo.");
            if (v < 1)
                return new(null, "O arquivo de abas informa uma versão de formato inválida.");
        }

        TabsFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TabsFile>(json.TrimStart('\uFEFF'), Options);
        }
        catch (JsonException)
        {
            return new(null, "O arquivo de abas está corrompido (dados inválidos).");
        }
        if (file is null)
            return new(null, "O arquivo está vazio.");
        file.Tabs ??= new List<TabsFileEntry>();
        file.Tabs.RemoveAll(t => t is null);

        // Keep the written order field when present; stable sort keeps the array order for ties.
        file.Tabs = file.Tabs.Select((t, i) => (Tab: t, Index: i))
            .OrderBy(x => x.Tab.Order).ThenBy(x => x.Index)
            .Select(x => x.Tab).ToList();
        Renumber(file.Tabs);
        return new(file, null);
    }

    /// <summary>Default file name: abas-&lt;database&gt;-&lt;yyyyMMdd-HHmm&gt;.sqlxtabs.</summary>
    public static string DefaultFileName(string? database, DateTime now)
    {
        var db = string.IsNullOrWhiteSpace(database) ? "database" : database.Trim();
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(db.Length);
        foreach (var c in db) sb.Append(invalid.Contains(c) || c == ' ' ? '_' : c);
        return $"abas-{sb}-{now:yyyyMMdd-HHmm}{TabsFile.Extension}";
    }

    private static void Renumber(List<TabsFileEntry> tabs)
    {
        for (var i = 0; i < tabs.Count; i++) tabs[i].Order = i;
    }

    private static bool TryGetProperty(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

/// <summary>
/// Decides which tabs of an imported file are opened (in file order) and which are skipped.
/// Tables / procedures are opened only when the object exists in the current database and is not already open.
/// </summary>
public static class TabsImportPlanner
{
    public static string ObjectKey(string kind, string? schema, string? name) =>
        string.Join("|", kind, schema?.Trim(), name?.Trim()).ToLowerInvariant();

    /// <summary>
    /// <paramref name="objectExists"/> tells whether a table / procedure exists in the current database (SQL Editors are never checked).
    /// <paramref name="openObjects"/> holds <see cref="ObjectKey"/> values of the table / procedure tabs already open.
    /// </summary>
    public static async Task<(List<TabsFileEntry> ToOpen, List<TabsImportSkip> Skipped)> PlanAsync(
        TabsFile file,
        Func<string, string, string, CancellationToken, Task<bool>> objectExists,
        ISet<string>? openObjects = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(objectExists);
        var toOpen = new List<TabsFileEntry>();
        var skipped = new List<TabsImportSkip>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var tab in file.Tabs)
        {
            if (!TabsFileKind.IsKnown(tab.Kind))
            {
                skipped.Add(new(tab, TabsImportSkipReason.UnknownKind));
                continue;
            }
            if (tab.Kind == TabsFileKind.SqlEditor)
            {
                toOpen.Add(tab);
                continue;
            }
            if (string.IsNullOrWhiteSpace(tab.Schema) || string.IsNullOrWhiteSpace(tab.ObjectName))
            {
                skipped.Add(new(tab, TabsImportSkipReason.MissingObjectName));
                continue;
            }
            var key = ObjectKey(tab.Kind, tab.Schema, tab.ObjectName);
            if (!seen.Add(key))
            {
                skipped.Add(new(tab, TabsImportSkipReason.DuplicateInFile));
                continue;
            }
            if (openObjects is not null && openObjects.Contains(key))
            {
                skipped.Add(new(tab, TabsImportSkipReason.AlreadyOpen));
                continue;
            }
            bool exists;
            try
            {
                exists = await objectExists(tab.Kind, tab.Schema.Trim(), tab.ObjectName.Trim(), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
            {
                exists = false;
            }
            if (!exists)
            {
                skipped.Add(new(tab, TabsImportSkipReason.ObjectMissing));
                continue;
            }
            toOpen.Add(tab);
        }
        return (toOpen, skipped);
    }

    /// <summary>The saved-session form of an imported tab, opened on <paramref name="database"/> (the current one).</summary>
    public static SessionTab ToSessionTab(TabsFileEntry entry, string database) => entry.Kind switch
    {
        TabsFileKind.TableEditor => new SessionTab
        {
            Kind = SessionTabKind.Table, Database = database, Schema = entry.Schema, Name = entry.ObjectName,
            SelectedTab = Math.Max(0, entry.SelectedTab ?? 0)
        },
        TabsFileKind.ProcedureEditor => new SessionTab
        {
            Kind = SessionTabKind.Procedure, Database = database, Schema = entry.Schema, Name = entry.ObjectName,
            SelectedTab = Math.Max(0, entry.SelectedTab ?? 0)
        },
        _ => new SessionTab
        {
            Kind = SessionTabKind.SqlEditor,
            Database = database,
            Number = entry.Number is > 0 ? entry.Number.Value : 1,
            SqlText = entry.Sql ?? "",
            // No file path in the export: the text is content of its own (marked modified only when it was).
            IsModified = entry.IsModified ?? false,
            CustomTitle = CustomTitleOf(entry)
        }
    };

    /// <summary>Custom name of an imported SQL Editor: the explicit one, else a title that is not the default caption.</summary>
    public static string? CustomTitleOf(TabsFileEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.CustomTitle)) return entry.CustomTitle.Trim();
        var title = entry.Title?.Trim();
        if (string.IsNullOrEmpty(title)) return null;
        var number = entry.Number is > 0 ? entry.Number.Value : 1;
        return string.Equals(title, WindowTitles.SqlEditorCaption(number), StringComparison.Ordinal) ? null : title;
    }

    /// <summary>Summary shown after an import (pt-BR).</summary>
    public static string SummaryMessage(int opened, IReadOnlyList<TabsImportSkip> skipped)
    {
        var sb = new StringBuilder();
        sb.Append(opened == 1 ? "1 aba importada." : $"{opened} abas importadas.");
        if (skipped.Count > 0)
        {
            sb.Append(skipped.Count == 1 ? "\n\n1 aba não foi importada:" : $"\n\n{skipped.Count} abas não foram importadas:");
            foreach (var s in skipped)
                sb.Append("\n• ").Append(s.DisplayText).Append(": ").Append(s.Description).Append('.');
        }
        return sb.ToString();
    }
}