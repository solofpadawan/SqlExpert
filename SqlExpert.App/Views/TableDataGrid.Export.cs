using System.Data;
using System.Windows;
using SqlExpert.App.ViewModels;
using SqlExpert.Core.Export;

namespace SqlExpert.App.Views;

/// <summary>Export Data: finds the grid control of a <see cref="TableDataViewModel"/> and snapshots its rows.</summary>
public partial class TableDataGrid
{
    private static readonly List<WeakReference<TableDataGrid>> LiveGrids = new();

    private void RegisterLiveGrid()
    {
        LiveGrids.RemoveAll(w => !w.TryGetTarget(out _));
        LiveGrids.Add(new WeakReference<TableDataGrid>(this));
    }

    /// <summary>The live grid control bound to <paramref name="vm"/> (the visible one first), or null.</summary>
    internal static TableDataGrid? FindFor(TableDataViewModel vm)
    {
        TableDataGrid? found = null;
        foreach (var w in LiveGrids)
        {
            if (!w.TryGetTarget(out var g) || !ReferenceEquals(g._vm, vm)) continue;
            if (g.IsVisible) return g;
            found ??= g;
        }
        return found;
    }

    /// <summary>
    /// Rows currently in the grid (the DataView order: current sort), visible columns in on-screen order.
    /// A blank record appended with ↓ is left out.
    /// </summary>
    internal ExportTable CaptureExportTable(string suggestedName)
    {
        CommitGridEdit();
        var cols = DisplayedColumns();
        var columns = cols.Select(c => new ExportColumn(c.Spec.Header, c.Spec.Info.TypeName)).ToList();
        var rows = new List<object?[]>();
        if (_vm?.View is { } view)
        {
            for (var i = 0; i < view.Count; i++)
            {
                var rv = view[i];
                if (i == view.Count - 1 && _vm.LastRowIsBlankAppended) continue;
                var values = new object?[cols.Count];
                for (var c = 0; c < cols.Count; c++)
                {
                    var v = rv[cols[c].Spec.Field];
                    values[c] = v is DBNull ? null : v;
                }
                rows.Add(values);
            }
        }
        return new ExportTable(columns, rows, suggestedName);
    }

    /// <summary>Context menu "Export Data...": exports this grid.</summary>
    private void ExportThisGrid()
    {
        if (_vm is null || Grid.Columns.Count == 0) return;
        if (Application.Current?.MainWindow?.DataContext is not MainViewModel shell) return;
        var suggested = _vm.ScriptTarget()?.Table ?? "query";
        shell.ExportGrid(this, _vm, suggested);
    }
}
