using System.Text.Json;
using SqlExpert.Core.Documents;

namespace SqlExpert.Tests;

/// <summary>Exportar abas... / Importar abas... (.sqlxtabs files).</summary>
public class TabsFileTests
{
    private static string TempFile() =>
        Path.Combine(Path.GetTempPath(), "SqlExpert-tests", Guid.NewGuid().ToString("N"), "abas.sqlxtabs");

    private static TabsFile Sample() => new()
    {
        Database = "Sales",
        ExportedAt = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(-3)),
        Tabs =
        {
            new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "Relatório mensal", Active = false, Number = 1, Sql = "select * from dbo.Orders;\r\n-- ação", IsModified = true, CustomTitle = "Relatório mensal" },
            new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "Customer", Active = true, Schema = "dbo", ObjectName = "Customer", SelectedTab = 2 },
            new TabsFileEntry { Kind = TabsFileKind.ProcedureEditor, Title = "usp_Totals", Active = false, Schema = "dbo", ObjectName = "usp_Totals", SelectedTab = 0 },
            new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "SQL Editor 2", Active = false, Number = 2, Sql = "select 2", IsModified = false }
        }
    };

    [Fact]
    public void RoundTrip_KeepsKindsTitlesOrderActiveTextAndObjects()
    {
        var path = TempFile();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        TabsFileCodec.Write(path, Sample());

        var read = TabsFileCodec.Read(path);
        Assert.True(read.Ok, read.Error);
        var file = read.File!;
        Assert.Equal(TabsFile.FormatId, file.Format);
        Assert.Equal(1, file.Version);
        Assert.Equal("Sales", file.Database);
        Assert.Equal(4, file.Tabs.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, file.Tabs.Select(t => t.Order));
        Assert.Equal(new[] { "SqlEditor", "TableEditor", "ProcedureEditor", "SqlEditor" }, file.Tabs.Select(t => t.Kind));
        Assert.Equal(new[] { "Relatório mensal", "Customer", "usp_Totals", "SQL Editor 2" }, file.Tabs.Select(t => t.Title));
        Assert.Equal(new[] { false, true, false, false }, file.Tabs.Select(t => t.Active));
        Assert.Equal("select * from dbo.Orders;\r\n-- ação", file.Tabs[0].Sql);
        Assert.True(file.Tabs[0].IsModified);
        Assert.Equal("Relatório mensal", file.Tabs[0].CustomTitle);
        Assert.Equal("dbo", file.Tabs[1].Schema);
        Assert.Equal("Customer", file.Tabs[1].ObjectName);
        Assert.Equal(2, file.Tabs[1].SelectedTab);
        Assert.Equal("usp_Totals", file.Tabs[2].ObjectName);
    }

    [Fact]
    public void Serialized_IsIndentedCamelCaseUtf8_WithoutServerOrUser()
    {
        var json = TabsFileCodec.Serialize(Sample());
        Assert.Contains("\n  \"format\": \"SqlExpertTabs\"", json.Replace("\r\n", "\n"));
        Assert.Contains("\"kind\": \"TableEditor\"", json);
        Assert.Contains("ação", json); // accents kept readable
        Assert.DoesNotContain("server", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("profileId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("filePath", json, StringComparison.OrdinalIgnoreCase);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("tabs").ValueKind);
    }

    [Fact]
    public void Parse_UsesOrderField_StableForTies()
    {
        var json = """
        { "format": "SqlExpertTabs", "version": 1, "database": "Sales", "tabs": [
          { "kind": "SqlEditor", "title": "C", "order": 2 },
          { "kind": "SqlEditor", "title": "A", "order": 0 },
          { "kind": "SqlEditor", "title": "B1", "order": 1 },
          { "kind": "SqlEditor", "title": "B2", "order": 1 }
        ] }
        """;
        var read = TabsFileCodec.Parse(json);
        Assert.True(read.Ok, read.Error);
        Assert.Equal(new[] { "A", "B1", "B2", "C" }, read.File!.Tabs.Select(t => t.Title));
        Assert.Equal(new[] { 0, 1, 2, 3 }, read.File!.Tabs.Select(t => t.Order));
    }

    [Theory]
    [InlineData("", "vazio")]
    [InlineData("   ", "vazio")]
    [InlineData("not json {", "ilegível")]
    [InlineData("[1,2]", "não é um arquivo de abas")]
    [InlineData("{ \"version\": 1, \"tabs\": [] }", "não é um arquivo de abas")]
    [InlineData("{ \"format\": \"Other\", \"version\": 1 }", "não é um arquivo de abas")]
    [InlineData("{ \"format\": \"SqlExpertTabs\" }", "não informa a versão")]
    [InlineData("{ \"format\": \"SqlExpertTabs\", \"version\": 99 }", "mais nova")]
    [InlineData("{ \"format\": \"SqlExpertTabs\", \"version\": 0 }", "inválida")]
    [InlineData("{ \"format\": \"SqlExpertTabs\", \"version\": 1, \"tabs\": \"x\" }", "corrompido")]
    public void Parse_InvalidFiles_GiveFriendlyError(string json, string expectedPart)
    {
        var read = TabsFileCodec.Parse(json);
        Assert.False(read.Ok);
        Assert.Null(read.File);
        Assert.Contains(expectedPart, read.Error);
    }

    [Fact]
    public void Read_MissingFile_GivesError()
    {
        var read = TabsFileCodec.Read(TempFile());
        Assert.False(read.Ok);
        Assert.Contains("não foi encontrado", read.Error);
    }

    [Fact]
    public void DefaultFileName_UsesDatabaseAndTimestamp_Sanitized()
    {
        var now = new DateTime(2026, 12, 9, 14, 5, 0);
        Assert.Equal("abas-Sales-20261209-1405.sqlxtabs", TabsFileCodec.DefaultFileName("Sales", now));
        Assert.Equal("abas-My_Db_x-20261209-1405.sqlxtabs", TabsFileCodec.DefaultFileName("My Db:x", now));
        Assert.Equal("abas-database-20261209-1405.sqlxtabs", TabsFileCodec.DefaultFileName(null, now));
    }

    private static Task<bool> Lookup(HashSet<string> existing, string kind, string schema, string name, CancellationToken ct) =>
        Task.FromResult(existing.Contains($"{kind}|{schema}.{name}".ToLowerInvariant()));

    [Fact]
    public async Task ImportPlan_SkipsMissingObjects_KeepsFileOrder()
    {
        var file = Sample();
        file.Tabs.Insert(2, new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "Gone", Schema = "dbo", ObjectName = "Gone" });
        var existing = new HashSet<string> { "tableeditor|dbo.customer", "procedureeditor|dbo.usp_totals" };

        var (toOpen, skipped) = await TabsImportPlanner.PlanAsync(file, (k, s, n, ct) => Lookup(existing, k, s, n, ct));

        Assert.Equal(new[] { "Relatório mensal", "Customer", "usp_Totals", "SQL Editor 2" }, toOpen.Select(t => t.Title));
        var skip = Assert.Single(skipped);
        Assert.Equal(TabsImportSkipReason.ObjectMissing, skip.Reason);
        Assert.Equal("Tabela [dbo].[Gone]", skip.DisplayText);
    }

    [Fact]
    public async Task ImportPlan_SkipsAlreadyOpenAndDuplicatesAndInvalidEntries()
    {
        var file = new TabsFile
        {
            Tabs =
            {
                new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "Customer", Schema = "dbo", ObjectName = "Customer" },
                new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "CUSTOMER", Schema = "DBO", ObjectName = "customer" },
                new TabsFileEntry { Kind = TabsFileKind.ProcedureEditor, Title = "Open", Schema = "dbo", ObjectName = "usp_Open" },
                new TabsFileEntry { Kind = "ViewEditor", Title = "v" },
                new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "NoName" },
                new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "SQL Editor", Number = 1, Sql = "select 1" }
            }
        };
        var existing = new HashSet<string> { "tableeditor|dbo.customer", "procedureeditor|dbo.usp_open" };
        var open = new HashSet<string>(StringComparer.Ordinal) { TabsImportPlanner.ObjectKey(TabsFileKind.ProcedureEditor, "dbo", "usp_Open") };

        var (toOpen, skipped) = await TabsImportPlanner.PlanAsync(file, (k, s, n, ct) => Lookup(existing, k, s, n, ct), open);

        Assert.Equal(new[] { "Customer", "SQL Editor" }, toOpen.Select(t => t.Title));
        Assert.Equal(
            new[] { TabsImportSkipReason.DuplicateInFile, TabsImportSkipReason.AlreadyOpen, TabsImportSkipReason.UnknownKind, TabsImportSkipReason.MissingObjectName },
            skipped.Select(s => s.Reason));
    }

    [Fact]
    public async Task ImportPlan_LookupFailure_SkipsObject()
    {
        var file = new TabsFile { Tabs = { new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "T", Schema = "dbo", ObjectName = "T" } } };
        var (toOpen, skipped) = await TabsImportPlanner.PlanAsync(file,
            (_, _, _, _) => Task.FromException<bool>(new InvalidOperationException("offline")));
        Assert.Empty(toOpen);
        Assert.Equal(TabsImportSkipReason.ObjectMissing, Assert.Single(skipped).Reason);
    }

    [Fact]
    public void ToSessionTab_ImportedSqlEditor_HasNoFile_KeepsTextModifiedFlagAndCustomTitle()
    {
        var renamed = new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "Relatório mensal", Number = 3, Sql = "select 3", IsModified = true, CustomTitle = "Relatório mensal" };
        var tab = TabsImportPlanner.ToSessionTab(renamed, "Current");
        Assert.Equal(SessionTabKind.SqlEditor, tab.Kind);
        Assert.Equal("Current", tab.Database);
        Assert.Equal(3, tab.Number);
        Assert.Equal("select 3", tab.SqlText);
        Assert.True(tab.IsModified);
        Assert.Null(tab.FilePath);
        Assert.Equal("Relatório mensal", tab.CustomTitle);

        var plain = new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "SQL Editor 2", Number = 2, Sql = "select 2" };
        Assert.Null(TabsImportPlanner.ToSessionTab(plain, "Current").CustomTitle);

        // Only "title" written (no customTitle): a non-default title becomes the custom name.
        var titleOnly = new TabsFileEntry { Kind = TabsFileKind.SqlEditor, Title = "Fechamento", Number = 1 };
        Assert.Equal("Fechamento", TabsImportPlanner.ToSessionTab(titleOnly, "Current").CustomTitle);
    }

    [Fact]
    public void ToSessionTab_ObjectEditors_UseCurrentDatabase()
    {
        var t = TabsImportPlanner.ToSessionTab(new TabsFileEntry { Kind = TabsFileKind.TableEditor, Schema = "sales", ObjectName = "Orders", SelectedTab = 4 }, "Current");
        Assert.Equal(SessionTabKind.Table, t.Kind);
        Assert.Equal("Current", t.Database);
        Assert.Equal("sales", t.Schema);
        Assert.Equal("Orders", t.Name);
        Assert.Equal(4, t.SelectedTab);

        var p = TabsImportPlanner.ToSessionTab(new TabsFileEntry { Kind = TabsFileKind.ProcedureEditor, Schema = "dbo", ObjectName = "usp_X" }, "Current");
        Assert.Equal(SessionTabKind.Procedure, p.Kind);
        Assert.Equal("usp_X", p.Name);
    }

    [Fact]
    public void SummaryMessage_ListsSkippedTabs()
    {
        Assert.Equal("2 abas importadas.", TabsImportPlanner.SummaryMessage(2, Array.Empty<TabsImportSkip>()));
        var skipped = new List<TabsImportSkip>
        {
            new(new TabsFileEntry { Kind = TabsFileKind.TableEditor, Title = "Gone", Schema = "dbo", ObjectName = "Gone" }, TabsImportSkipReason.ObjectMissing)
        };
        var msg = TabsImportPlanner.SummaryMessage(1, skipped);
        Assert.StartsWith("1 aba importada.", msg);
        Assert.Contains("1 aba não foi importada:", msg);
        Assert.Contains("Tabela [dbo].[Gone]: o objeto não existe neste database.", msg);
    }

    // ===== App wiring (source audits) =====

    private static string AppText(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SqlExpert.sln"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "SqlExpert.App" }.Concat(parts).ToArray()));
    }

    [Fact]
    public void Menus_HaveExportAndImportTabs()
    {
        var xaml = AppText("MainWindow.xaml");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xaml, "Header=\"Exportar abas\\.\\.\\.\"").Count);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(xaml, "Header=\"Importar abas\\.\\.\\.\"").Count);
        Assert.Contains("Command=\"{Binding Shell.ExportTabsCommand}\"", xaml);
        Assert.Contains("Command=\"{Binding ImportTabsCommand}\"", xaml);
    }
}