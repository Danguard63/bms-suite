using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TerrainTool.Core.Campaign;
using TerrainTool.Core.Editor;

namespace TerrainTool.App;

/// <summary>
/// Check of an installed theater's terrain leveling (TerrainRelatedData\TLD_*.TPB) against its HeightMap.raw, leveled the
/// way BMS levels it (TerrainLevelCheck). Reads only.
/// </summary>
public sealed class TerrainLevelCheckWindow : Window
{
    private readonly TextBox _data = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly ComboBox _theaters = new() { Margin = new Thickness(0, 2, 0, 2) };
    private readonly Button _run = new() { Content = "Check", FontWeight = FontWeights.SemiBold, Padding = new Thickness(14, 3, 14, 3) };
    private readonly Button _csv = new() { Content = "Save report (CSV)…", IsEnabled = false, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _folder = new() { Content = "Open TerrainRelatedData", IsEnabled = false, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(8, 0, 0, 0) };
    private readonly CheckBox _onlyProblems = new() { Content = "Only files with problems", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 10, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBox _notes = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 6), BorderThickness = new Thickness(0), Background = Brushes.Transparent };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false };
    private readonly TextBox _detail = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 140, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas"), Margin = new Thickness(0, 6, 0, 0) };
    private TerrainLevelCheck.Report? _report;
    private BmsTheater? _checked;

    public TerrainLevelCheckWindow(string? dataDir)
    {
        Title = "Check terrain leveling (TLD)";
        Width = 1100; Height = 760; MinWidth = 760; MinHeight = 480;
        var root = new DockPanel { Margin = new Thickness(12) };
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        top.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 8),
            Text = "Levels the theater's HeightMap.raw with its TLD files the way BMS does and reports what does not come out as intended: " +
                   "areas that do not end at their level, polygons in the wrong order, polygons too small or too large, files leveling the same ground, " +
                   "water over the leveled area, a seam in the heightmap, and a TerrainLevelingData.bin that no longer matches the TLD files. Reads only."
        });

        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition()); form.RowDefinitions.Add(new RowDefinition());
        void Cell(UIElement e, int r, int c) { Grid.SetRow(e, r); Grid.SetColumn(e, c); form.Children.Add(e); }
        Cell(new TextBlock { Text = "BMS Data folder", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 0, 0);
        Cell(_data, 0, 1);
        var browse = new Button { Content = "…", Width = 28, Margin = new Thickness(6, 2, 0, 2) };
        Cell(browse, 0, 2);
        Cell(new TextBlock { Text = "Theater", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }, 1, 0);
        Cell(_theaters, 1, 1);
        top.Children.Add(form);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(_run); buttons.Children.Add(_csv); buttons.Children.Add(_folder); buttons.Children.Add(_onlyProblems);
        top.Children.Add(buttons);
        top.Children.Add(_progress);
        top.Children.Add(_notes);

        DockPanel.SetDock(_detail, Dock.Bottom);
        root.Children.Add(_detail);
        root.Children.Add(_grid);
        Content = root;

        DataGridTextColumn Col(string header, string path, double width = double.NaN) =>
            new() { Header = header, Binding = new Binding(path), Width = double.IsNaN(width) ? DataGridLength.Auto : new DataGridLength(width) };
        _grid.Columns.Add(Col("File", nameof(TerrainLevelCheck.Row.File)));
        _grid.Columns.Add(Col("CampId", nameof(TerrainLevelCheck.Row.CampId)));
        _grid.Columns.Add(Col("Level ft", nameof(TerrainLevelCheck.Row.Levels)));
        _grid.Columns.Add(Col("Polygons", nameof(TerrainLevelCheck.Row.Polygons)));
        _grid.Columns.Add(Col("Pixels 100%", nameof(TerrainLevelCheck.Row.Pixels100)));
        _grid.Columns.Add(Col("Off level", nameof(TerrainLevelCheck.Row.OffLevelPixels)));
        _grid.Columns.Add(Col("Max off ft", nameof(TerrainLevelCheck.Row.MaxOffFt)));
        _grid.Columns.Add(Col("Under water", nameof(TerrainLevelCheck.Row.WaterPixels)));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Problems", Binding = new Binding(nameof(TerrainLevelCheck.Row.Problems)) { Converter = new JoinConverter() }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _data.Text = dataDir ?? "";
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "BMS Data folder (the one with TerrData, Campaign, Add-On …)" };
            if (Directory.Exists(_data.Text)) dlg.InitialDirectory = _data.Text;
            if (dlg.ShowDialog(this) == true) { _data.Text = dlg.FolderName; LoadTheaters(); }
        };
        _data.LostFocus += (_, _) => LoadTheaters();
        _run.Click += async (_, _) => await Check();
        _onlyProblems.Click += (_, _) => Fill();
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _csv.Click += (_, _) => SaveCsv();
        _folder.Click += (_, _) =>
        {
            if (_checked == null) return;
            string d = Path.Combine(_checked.ObjectDir, "TerrainRelatedData");
            if (Directory.Exists(d)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + d + "\"") { UseShellExecute = true });
        };
        LoadTheaters();
    }

    private void LoadTheaters()
    {
        _theaters.Items.Clear();
        string dir = _data.Text.Trim();
        var list = Directory.Exists(dir) ? BmsTheater.List(dir).Where(t => t.IsNewTerrain).ToList() : new List<BmsTheater>();
        foreach (var t in list) _theaters.Items.Add(new ComboBoxItem { Content = $"{t.Name}   ({t.Subtitle})", Tag = t });
        if (_theaters.Items.Count > 0) _theaters.SelectedIndex = 0;
        _run.IsEnabled = list.Count > 0;
        if (list.Count == 0) _notes.Text = Directory.Exists(dir) ? "No New Terrain theater in TerrData\\TheaterDefinition\\theater.lst of this folder." : "Choose the BMS Data folder.";
    }

    private async Task Check()
    {
        if ((_theaters.SelectedItem as ComboBoxItem)?.Tag is not BmsTheater t) return;
        _run.IsEnabled = false; _csv.IsEnabled = false; _folder.IsEnabled = false;
        _notes.Text = "Checking " + t.Name + "…"; _grid.ItemsSource = null; _detail.Text = "";
        var prog = new Progress<double>(v => _progress.Value = v);
        try
        {
            _report = await Task.Run(() => TerrainLevelCheck.Run(t.ObjectDir, t.NewTerrainDir, prog));
            _checked = t;
            int bad = _report.Rows.Count(r => !r.Ok);
            _notes.Text = $"{t.Name}: {_report.Rows.Count} TLD files, {bad} with problems. Heightmap {_report.MapSide}² at {_report.MetersPerPixel:0.##} m per pixel." +
                          Environment.NewLine + string.Join(Environment.NewLine, _report.Notes);
            _csv.IsEnabled = true; _folder.IsEnabled = true;
            Fill();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _notes.Text = "Not checked: " + ex.Message;
        }
        finally { _run.IsEnabled = true; _progress.Value = 0; }
    }

    private void Fill()
    {
        if (_report == null) return;
        _grid.ItemsSource = _onlyProblems.IsChecked == true ? _report.Rows.Where(r => !r.Ok).ToList() : _report.Rows;
    }

    private void ShowDetail()
    {
        if (_grid.SelectedItem is not TerrainLevelCheck.Row r) { _detail.Text = ""; return; }
        var lines = new List<string> { $"{r.File} (CampId {r.CampId}): level {r.Levels} ft, {r.Polygons} polygons, {r.Pixels} pixels leveled, {r.Pixels100} in the 100% area" };
        lines.AddRange(r.Problems.Select(p => "PROBLEM  " + p));
        lines.AddRange(r.Info.Select(i => "         " + i));
        if (r.Ok && r.Info.Count == 0) lines.Add("No problem found.");
        _detail.Text = string.Join(Environment.NewLine, lines);
    }

    private void SaveCsv()
    {
        if (_report == null || _checked == null) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = $"{_checked.Name}_leveling_check.csv", Filter = "CSV file|*.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try { File.WriteAllText(dlg.FileName, _report.ToCsv(), new System.Text.UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, Title); }
    }

    private sealed class JoinConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
            value is IEnumerable<string> l ? string.Join(" | ", l) : "";
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }
}
