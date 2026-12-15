using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SqlExpert.App.Services;
using SqlExpert.Core.Export;

namespace SqlExpert.App.Views;

/// <summary>
/// "Export Data": format (CSV, JSON, Excel), destination file, "Open file after export" and "Omit column captions".
/// The last format, folder and options come from the settings and are saved when an export starts.
/// Start Export writes the file off the UI thread and shows the result in the dialog.
/// </summary>
public sealed class ExportDataWindow : Window
{
    private readonly ExportTable _table;
    private readonly RadioButton _csv = new() { Content = "CSV File", GroupName = "ExportTo", Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _json = new() { Content = "JSON", GroupName = "ExportTo", Margin = new Thickness(0, 2, 0, 2) };
    private readonly RadioButton _xlsx = new() { Content = "Excel (.xlsx)", GroupName = "ExportTo", Margin = new Thickness(0, 2, 0, 2) };
    private readonly TextBox _path = new() { MinWidth = 300, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _browse = new() { Content = "...", Width = 30, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Escolher o arquivo de destino" };
    private readonly CheckBox _openAfter = new() { Content = "Open file after export", Margin = new Thickness(0, 4, 0, 4) };
    private readonly CheckBox _omitCaptions = new() { Content = "Omit column captions", Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 6, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
    private readonly Button _start = new() { Content = "Start Export", MinWidth = 95, Margin = new Thickness(0, 0, 6, 0), IsDefault = true };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 85, IsCancel = true };
    private readonly Grid _body = new();
    private bool _busy;

    public ExportDataWindow(ExportTable table, string sourceDescription)
    {
        _table = table;
        Title = "Export Data";
        Icon = AppIcon.Image;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        SetResourceReference(BackgroundProperty, "Dialog.Background");

        var settings = UiSettings.Instance;
        var format = DataExport.ParseFormatKey(settings.ExportDataFormat);
        (_csv.IsChecked, _json.IsChecked, _xlsx.IsChecked) = (format == ExportFormat.Csv, format == ExportFormat.Json, format == ExportFormat.Xlsx);
        _openAfter.IsChecked = settings.ExportDataOpenAfter;
        _omitCaptions.IsChecked = settings.ExportDataOmitCaptions;

        var folder = settings.ExportDataFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        _path.Text = Path.Combine(folder, DataExport.SafeFileName(table.SuggestedName) + DataExport.Extension(format));

        BuildLayout(sourceDescription);

        foreach (var rb in new[] { _csv, _json, _xlsx })
            rb.Checked += (_, _) => OnFormatChanged();
        _path.TextChanged += (_, _) => UpdateStartEnabled();
        _browse.Click += (_, _) => Browse();
        _start.WithPrimaryStyle();
        _cancel.WithDialogStyle();
        _browse.WithDialogStyle();
        _start.Click += async (_, _) => await StartExportAsync().ConfigureAwait(true);
        _cancel.Click += (_, _) => { if (!_busy) Close(); };
        Closing += (_, e) => { if (_busy) e.Cancel = true; };
        UpdateStartEnabled();
        Loaded += (_, _) => { _path.Focus(); _path.SelectAll(); };
    }

    /// <summary>Rows written by the last successful export (for the status bar), or null.</summary>
    public (int Rows, string Path)? Result { get; private set; }

    private ExportFormat Format => _json.IsChecked == true ? ExportFormat.Json : _xlsx.IsChecked == true ? ExportFormat.Xlsx : ExportFormat.Csv;

    private void BuildLayout(string sourceDescription)
    {
        var root = new DockPanel();
        root.Children.Add(new DialogHeaderBar("Export Data", "Icon.ExportData", sourceDescription) );
        DockPanel.SetDock(root.Children[0], Dock.Top);

        var buttons = new DockPanel { LastChildFill = true, Margin = new Thickness(14, 4, 14, 12) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(_start);
        right.Children.Add(_cancel);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(_status);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        _body.Margin = new Thickness(14, 12, 14, 6);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var formats = new StackPanel();
        formats.Children.Add(_csv);
        formats.Children.Add(_json);
        formats.Children.Add(_xlsx);
        var group = new GroupBox
        {
            Header = "Export to",
            Content = formats,
            Padding = new Thickness(10, 6, 18, 6),
            Margin = new Thickness(0, 0, 14, 0),
            MinWidth = 130
        };
        Grid.SetColumn(group, 0);
        Grid.SetRow(group, 0);
        _body.Children.Add(group);

        var dest = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        dest.Children.Add(new TextBlock { Text = "Destination file", Margin = new Thickness(0, 0, 0, 4) });
        var line = new DockPanel();
        DockPanel.SetDock(_browse, Dock.Right);
        line.Children.Add(_browse);
        line.Children.Add(_path);
        dest.Children.Add(line);
        dest.Children.Add(new Border { Height = 8 });
        dest.Children.Add(_openAfter);
        dest.Children.Add(_omitCaptions);
        dest.Children.Add(_progress);
        Grid.SetColumn(dest, 1);
        Grid.SetRow(dest, 0);
        _body.Children.Add(dest);

        root.Children.Add(_body);
        Content = root;
        MinWidth = 540;
    }

    private void OnFormatChanged()
    {
        var text = _path.Text.Trim();
        if (text.Length == 0) return;
        try
        {
            var ext = Path.GetExtension(text);
            var known = ext.Equals(".csv", StringComparison.OrdinalIgnoreCase) || ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
                        || ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
            _path.Text = known || ext.Length == 0
                ? Path.ChangeExtension(text, DataExport.Extension(Format))
                : text + DataExport.Extension(Format);
        }
        catch (ArgumentException)
        {
            // Invalid path characters: leave the text as typed.
        }
    }

    private void UpdateStartEnabled() => _start.IsEnabled = !_busy && _path.Text.Trim().Length > 0;

    private void Browse()
    {
        var format = Format;
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export Data",
            Filter = DataExport.DialogFilter(format),
            DefaultExt = DataExport.Extension(format),
            AddExtension = true,
            OverwritePrompt = true
        };
        try
        {
            var current = _path.Text.Trim();
            if (current.Length > 0)
            {
                var dir = Path.GetDirectoryName(current);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
                dlg.FileName = Path.GetFileName(current);
            }
        }
        catch (ArgumentException) { }
        if (dlg.ShowDialog(this) == true) _path.Text = dlg.FileName;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _csv.IsEnabled = _json.IsEnabled = _xlsx.IsEnabled = _path.IsEnabled = _browse.IsEnabled = !busy;
        _openAfter.IsEnabled = _omitCaptions.IsEnabled = !busy;
        _cancel.IsEnabled = !busy;
        UpdateStartEnabled();
    }

    private async Task StartExportAsync()
    {
        if (_busy) return;
        var path = _path.Text.Trim();
        if (path.Length == 0) return;
        var format = Format;
        try
        {
            if (!Path.HasExtension(path)) path += DataExport.Extension(format);
            path = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowStatus("Caminho inválido: " + ex.Message, error: true);
            return;
        }
        if (File.Exists(path))
        {
            var answer = MessageDialog.Show(this, $"O arquivo já existe:\n{path}\n\nSubstituir?", "Export Data",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes) return;
        }

        var options = new ExportOptions(_omitCaptions.IsChecked == true);
        var openAfter = _openAfter.IsChecked == true;
        UiSettings.Instance.SaveExportDataOptions(DataExport.FormatKey(format), Path.GetDirectoryName(path), openAfter, options.OmitColumnCaptions);

        SetBusy(true);
        ShowStatus("Exportando...", error: false);
        try
        {
            var table = _table;
            await Task.Run(() => DataExport.WriteFile(path, format, table, options)).ConfigureAwait(true);
            var rows = table.Rows.Count;
            Result = (rows, path);
            ShowStatus($"{rows} linha(s) exportada(s) para {path}", error: false);
            _start.Content = "Export Again";
            _cancel.Content = "Close";
            _cancel.IsCancel = true;
            if (openAfter)
            {
                try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
                catch (Exception ex) { ShowStatus($"{rows} linha(s) exportada(s) para {path}. Não foi possível abrir o arquivo: {ex.Message}", error: true); }
            }
        }
        catch (Exception ex)
        {
            ShowStatus("Não foi possível exportar: " + DescribeError(ex, path), error: true);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private static string DescribeError(Exception ex, string path) => ex switch
    {
        IOException when IsLocked(path) => $"o arquivo está em uso por outro programa (por exemplo, aberto no Excel). Feche-o e tente de novo.\n{ex.Message}",
        UnauthorizedAccessException => "sem permissão para gravar nesse local.\n" + ex.Message,
        DirectoryNotFoundException => "a pasta de destino não existe.\n" + ex.Message,
        _ => ex.Message
    };

    private static bool IsLocked(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var s = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    private void ShowStatus(string text, bool error)
    {
        _status.Text = text;
        _status.Foreground = error ? new SolidColorBrush(Color.FromRgb(0xA0, 0x30, 0x28)) : new SolidColorBrush(Color.FromRgb(0x33, 0x3A, 0x44));
    }
}
