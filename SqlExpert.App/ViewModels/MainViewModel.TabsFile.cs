using System.Data.Common;
using System.IO;
using Microsoft.Win32;
using SqlExpert.App.Views;
using SqlExpert.Core.Documents;
using SqlExpert.Core.Models;

namespace SqlExpert.App.ViewModels;

/// <summary>
/// Exportar abas... / Importar abas...: the Windows-bar tabs (order, names, SQL Editor text, tables / procedures)
/// saved to a .sqlxtabs file and recreated from it on the current connection, after the tabs already open.
/// </summary>
public sealed partial class MainViewModel
{
    private const string TabsFileDialogFilter = "Abas do SqlExpert (*.sqlxtabs)|*.sqlxtabs|Todos os arquivos (*.*)|*.*";

    /// <summary>Builds the export of the Windows-bar tabs in their current order. <paramref name="notExported"/> counts tabs left out.</summary>
    internal TabsFile BuildTabsExport(string database, out int notExported)
    {
        var file = new TabsFile { Database = database, ExportedAt = DateTimeOffset.Now };
        notExported = 0;
        foreach (var doc in _docs.Documents)
        {
            var captured = CaptureTab(doc);
            if (captured is null)
            {
                notExported++;
                continue;
            }
            var active = ReferenceEquals(doc, ActiveDocument);
            TabsFileEntry entry;
            switch (doc)
            {
                case SqlEditorDocumentViewModel s:
                    entry = new TabsFileEntry
                    {
                        Kind = TabsFileKind.SqlEditor,
                        Title = s.DefaultShortName,
                        Active = active,
                        Number = s.Number,
                        Sql = captured.SqlText ?? "",
                        IsModified = captured.IsModified,
                        CustomTitle = string.IsNullOrWhiteSpace(captured.CustomTitle) ? null : captured.CustomTitle
                    };
                    break;
                case TableDocumentViewModel t:
                    entry = new TabsFileEntry
                    {
                        Kind = TabsFileKind.TableEditor, Title = t.ShortName, Active = active,
                        Schema = t.Schema, ObjectName = t.Table, SelectedTab = t.SelectedTabIndex
                    };
                    break;
                case ProcedureDocumentViewModel p:
                    entry = new TabsFileEntry
                    {
                        Kind = TabsFileKind.ProcedureEditor, Title = p.ServerName ?? p.ObjectName, Active = active,
                        Schema = p.ServerSchema ?? p.Schema, ObjectName = p.ServerName, SelectedTab = p.SelectedTabIndex
                    };
                    break;
                default:
                    notExported++;
                    continue;
            }
            file.Tabs.Add(entry);
        }
        return file;
    }

    private string CurrentDatabaseName()
    {
        if (ActiveDocument is { } d && !string.IsNullOrWhiteSpace(d.CurrentDatabase)) return d.CurrentDatabase;
        if (!string.IsNullOrWhiteSpace(_activeDatabase)) return _activeDatabase!;
        var profile = _activeProfileId is null ? null : FindProfile(_activeProfileId);
        return string.IsNullOrWhiteSpace(profile?.InitialCatalog) ? "master" : profile!.InitialCatalog;
    }

    private void ExportTabs()
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        if (!HasDocuments)
        {
            StatusText = "Exportar abas: não há abas abertas.";
            return;
        }
        var database = CurrentDatabaseName();
        var dlg = new SaveFileDialog
        {
            Title = "Exportar abas",
            Filter = TabsFileDialogFilter,
            DefaultExt = TabsFile.Extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = TabsFileCodec.DefaultFileName(database, DateTime.Now)
        };
        if (dlg.ShowDialog(owner) != true) return;

        var file = BuildTabsExport(database, out var notExported);
        try
        {
            TabsFileCodec.Write(dlg.FileName, file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageDialog.Show(owner, "Não foi possível gravar o arquivo de abas.\n\n" + ex.Message, "SqlExpert - Exportar abas",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        var n = file.Tabs.Count;
        StatusText = $"{n} aba(s) exportada(s) para {Path.GetFileName(dlg.FileName)}."
                     + (notExported > 0 ? $" {notExported} aba(s) não exportada(s) (objetos ainda não criados)." : "");
    }

    private void ImportTabs()
    {
        if (!IsConnected || _activeProfileId is null)
        {
            StatusText = "Importar abas: conecte a um database primeiro.";
            return;
        }
        var owner = System.Windows.Application.Current?.MainWindow;
        var dlg = new OpenFileDialog
        {
            Title = "Importar abas",
            Filter = TabsFileDialogFilter,
            DefaultExt = TabsFile.Extension,
            CheckFileExists = true
        };
        if (dlg.ShowDialog(owner) != true) return;
        var path = dlg.FileName;
        RunSafe(async () => await ImportTabsFromFileAsync(path).ConfigureAwait(true));
    }

    /// <summary>Imports the tabs of a .sqlxtabs file after the open ones; SQL is put back, never executed.</summary>
    internal async Task ImportTabsFromFileAsync(string path)
    {
        var owner = System.Windows.Application.Current?.MainWindow;
        var read = TabsFileCodec.Read(path);
        if (!read.Ok)
        {
            MessageDialog.Show(owner, "Não foi possível importar as abas.\n\n" + read.Error, "SqlExpert - Importar abas",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return;
        }
        if (!IsConnected || _activeProfileId is null || FindProfile(_activeProfileId) is not { } profile)
        {
            StatusText = "Importar abas: conecte a um database primeiro.";
            return;
        }
        var file = read.File!;
        if (file.Tabs.Count == 0)
        {
            MessageDialog.Show(owner, "O arquivo de abas não contém nenhuma aba.", "SqlExpert - Importar abas",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }

        var profileId = profile.Id;
        var database = CurrentDatabaseName();
        var openObjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var doc in _docs.Documents)
        {
            if (doc is TableDocumentViewModel t) openObjects.Add(TabsImportPlanner.ObjectKey(TabsFileKind.TableEditor, t.Schema, t.Table));
            else if (doc is ProcedureDocumentViewModel { Exists: true } p)
                openObjects.Add(TabsImportPlanner.ObjectKey(TabsFileKind.ProcedureEditor, p.ServerSchema, p.ServerName));
        }

        var previouslyActive = ActiveDocument;
        StatusText = "Importando abas...";
        DbConnection? conn = null;
        (List<TabsFileEntry> ToOpen, List<TabsImportSkip> Skipped) plan;
        try
        {
            plan = await TabsImportPlanner.PlanAsync(file, async (kind, schema, name, ct) =>
            {
                conn ??= await OpenDatabaseConnectionAsync(profileId, database, ct).ConfigureAwait(true);
                var sessionKind = kind == TabsFileKind.TableEditor ? SessionTabKind.Table : SessionTabKind.Procedure;
                var type = await TabsObjectTypeAsync(conn, schema, name, ct).ConfigureAwait(true);
                return OpenTabsExistence.Matches(sessionKind, type);
            }, openObjects).ConfigureAwait(true);
        }
        finally
        {
            if (conn is not null) await conn.DisposeAsync().ConfigureAwait(true);
        }

        var opened = 0;
        DocumentViewModel? activeImported = null;
        var activeEntry = file.Tabs.FirstOrDefault(t => t.Active);
        foreach (var entry in plan.ToOpen)
        {
            if (!IsProfileConnected(profileId)) break;
            DocumentViewModel? doc;
            try
            {
                doc = await RestoreTabAsync(profile, TabsImportPlanner.ToSessionTab(entry, database), importedFromFile: true).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                plan.Skipped.Add(new TabsImportSkip(entry, TabsImportSkipReason.OpenFailed));
                _tabsStore.Log($"Importar abas: {entry.Title} não importada ({ex.Message}).");
                continue;
            }
            if (doc is null) continue;
            opened++;
            if (ReferenceEquals(entry, activeEntry)) activeImported = doc;
        }

        if (activeImported is not null && _docs.Documents.Contains(activeImported))
            ActiveDocument = activeImported;
        else if (previouslyActive is not null && _docs.Documents.Contains(previouslyActive))
            ActiveDocument = previouslyActive;

        if (_activeProfileId is not null) PersistOpenTabs(_activeProfileId);

        var summary = TabsImportPlanner.SummaryMessage(opened, plan.Skipped);
        StatusText = summary.Replace("\n\n", " ").Replace("\n", " ");
        if (plan.Skipped.Count > 0)
            MessageDialog.Show(owner, summary, "SqlExpert - Importar abas",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
    }

    private static async Task<string?> TabsObjectTypeAsync(DbConnection conn, string schema, string name, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = OpenTabsExistence.ObjectTypeSql;
        var ps = cmd.CreateParameter();
        ps.ParameterName = "@schema";
        ps.DbType = System.Data.DbType.String;
        ps.Size = 128;
        ps.Value = schema;
        cmd.Parameters.Add(ps);
        var pn = cmd.CreateParameter();
        pn.ParameterName = "@name";
        pn.DbType = System.Data.DbType.String;
        pn.Size = 128;
        pn.Value = name;
        cmd.Parameters.Add(pn);
        var value = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)?.Trim();
    }
}