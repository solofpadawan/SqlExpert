using System.Data;
using System.Windows;
using SqlExpert.App.Views;
using SqlExpert.Core.Export;

namespace SqlExpert.App.ViewModels;

/// <summary>Tools &gt; Export Data... (Ctrl+E): exports the grid of the active document (SQL Editor result or table Data tab).</summary>
public sealed partial class MainViewModel
{
    /// <summary>The grid the active document would export, with a description for the dialog header; null when there is none.</summary>
    private (TableDataViewModel Data, TableDataGrid Grid, string Description, string SuggestedName)? FindExportSource()
    {
        switch (ActiveDocument)
        {
            case SqlEditorDocumentViewModel sql when sql.Results.Count > 0:
            {
                var index = Math.Clamp(sql.SelectedResultIndex, 0, sql.Results.Count - 1);
                var result = sql.Results[index];
                if (result.Data.Columns.Count == 0 || result.Data.View is null) return null;
                var grid = TableDataGrid.FindFor(result.Data);
                if (grid is null) return null;
                var table = result.Data.ScriptTarget()?.Table;
                var description = $"{sql.DefaultShortName}: {result.Header}";
                return (result.Data, grid, description, string.IsNullOrWhiteSpace(table) ? "query" : table);
            }
            case TableDocumentViewModel t:
            {
                var data = t.TableData;
                if (data.Columns.Count == 0 || data.View is null) return null;
                var grid = TableDataGrid.FindFor(data);
                if (grid is null) return null;
                return (data, grid, $"Tabela {t.ShortName}", t.Table);
            }
            default:
                return null;
        }
    }

    public bool CanExportData => FindExportSource() is not null;

    /// <summary>Opens the Export Data dialog for the active grid.</summary>
    public void ExportData()
    {
        if (FindExportSource() is not { } source)
        {
            StatusText = "Export Data: abra a página Results de um SQL Editor com resultado, ou a aba Data de uma tabela.";
            return;
        }
        var (data, grid, description, suggested) = source;
        data.CommitPendingEdit();
        var table = grid.CaptureExportTable(suggested);
        var owner = Application.Current?.MainWindow;
        var dlg = new ExportDataWindow(table, description);
        if (owner is not null && !ReferenceEquals(owner, dlg)) dlg.Owner = owner;
        dlg.ShowDialog();
        if (dlg.Result is { } r)
            StatusText = $"Export Data: {r.Rows} linha(s) exportada(s) para {r.Path}";
    }

    /// <summary>Export Data dialog for a specific grid (grid context menu).</summary>
    internal void ExportGrid(TableDataGrid grid, TableDataViewModel data, string suggestedName)
    {
        data.CommitPendingEdit();
        var table = grid.CaptureExportTable(suggestedName);
        var owner = Application.Current?.MainWindow;
        var dlg = new ExportDataWindow(table, data.TableTitle ?? suggestedName);
        if (owner is not null) dlg.Owner = owner;
        dlg.ShowDialog();
        if (dlg.Result is { } r)
            StatusText = $"Export Data: {r.Rows} linha(s) exportada(s) para {r.Path}";
    }
}
