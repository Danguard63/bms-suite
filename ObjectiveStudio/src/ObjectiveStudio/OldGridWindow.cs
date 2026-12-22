using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TerrainTool.Core.Project;
using TerrainTool.Core.Theater;

namespace ObjectiveStudio;

/// <summary>
/// Old add-on grid from its airbases (theater conversion): when the old add-on's objectives come out shifted on the new
/// terrain, the old theater used another grid. Each airbase gives a pair (old main runway ↔ real runway of
/// airbase_targets.csv); the fit is saved as the project's SourceGeoref and Run Objects then carries every objective and
/// campaign unit over through lat/lon, all together.
/// </summary>
public sealed class OldGridWindow : Window
{
    private const double FtToM = 0.3048;
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    private readonly TheaterProject _p;
    private readonly string _projectFile;
    private readonly DataGrid _grid = new()
    {
        AutoGenerateColumns = false, CanUserAddRows = false, SelectionMode = DataGridSelectionMode.Single,
        HeadersVisibility = DataGridHeadersVisibility.Column, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly ComboBox _degree = new() { Width = 300, Margin = new Thickness(0, 0, 10, 0) };
    private readonly Button _fromList = new() { Content = "Runways from the airbase list…", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0),
        ToolTip = "Makes airbase_targets.csv: pairs the old airbases with those of Terrain Tool's tab 2 (real coordinates) and takes their runways from OpenStreetMap. Works however far the old add-on is shifted" };
    private readonly Button _fit = new() { Content = "Fit", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0),
        ToolTip = "Fit again with the ticked airbases and the chosen degree" };
    private readonly Button _save = new() { Content = "Save as old grid", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _saveRun = new() { Content = "Save and Run Objects", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _remove = new() { Content = "Remove old grid", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0),
        ToolTip = "Back to 'the old add-on uses the same grid as this theater' (no conversion)" };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    private List<Row> _rows = new();
    private SourceGridFit.Result? _result;

    /// <summary>Run Objects of the main window (after saving).</summary>
    public Func<Task>? RunObjects { get; init; }

    public sealed class Row
    {
        public required SourceGridFit.Pair P { get; init; }
        public bool Use { get; set; } = true;
        public int Id => P.Id;
        public string Name => P.Name;
        public string Source => P.Source;
        public string From => P.FromRunway ? "main runway" : "objective centre";
        public double ShiftKm { get; init; }
        public string Miss { get; set; } = "";
        public double MissM { get; set; }
    }

    public OldGridWindow(TheaterProject p, string projectFile)
    {
        _p = p; _projectFile = projectFile;
        Title = "Old grid from airbases – where the old add-on's objectives really are";
        Width = 1100; Height = 720; MinWidth = 700; MinHeight = 400;

        _grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Use", Binding = new Binding(nameof(Row.Use)) { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged }, Width = 40 });
        void Col(string head, string path, double w, string? fmt = null, string? tip = null)
        {
            var b = new Binding(path); if (fmt != null) b.StringFormat = fmt;
            _grid.Columns.Add(new DataGridTextColumn { Header = tip == null ? head : new TextBlock { Text = head, ToolTip = tip }, Binding = b, Width = new DataGridLength(w), IsReadOnly = true });
        }
        Col("Id", nameof(Row.Id), 50);
        Col("Name", nameof(Row.Name), 240);
        Col("Real runway", nameof(Row.Source), 170, tip: "Where the real runway comes from (airbase_targets.csv)");
        Col("Old position", nameof(Row.From), 110, tip: "Old add-on: centre of the layout's main runway, or the objective's centre when the layout has no runway");
        Col("Shift now km", nameof(Row.ShiftKm), 90, "0.00", "How far the old position is from the real runway when the old add-on is read as this theater's grid (as Run Objects does with no old grid)");
        Col("Miss after fit m", nameof(Row.Miss), 110, tip: "Distance from the real runway that is left with the fitted grid. A base much worse than the others is probably on the wrong runway or misplaced in the old add-on: untick it and Fit again");
        _grid.Columns.Add(new DataGridTextColumn { Header = "", Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });

        var top = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        top.Children.Add(new TextBlock { Text = "Grid ", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_degree);
        foreach (var b in new[] { _fit, _save, _saveRun, _remove, _fromList }) top.Children.Add(b);

        var help = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0),
            Text = "When the old add-on's objectives come out shifted on the new terrain, the old theater used another grid than this one. " +
                   "Each airbase with a real runway (airbase_targets.csv) tells where the old grid puts a known place. The fit turns that into the old grid's " +
                   "georeference (SourceGeoref of the project): Run Objects then carries every objective and campaign unit over through latitude/longitude, " +
                   "all together. Degree 1 is shift, rotation and scale, enough for most theaters; degree 2 or 3 also bend, for old theaters drawn on a " +
                   "flat map (more airbases needed, and the 'leave one out' figure must stay low). Untick airbases that miss by much more than the others. " +
                   "Hand edits already saved in the objective editor are absolute positions and stay where they are. Close Terrain Tool before saving: it would write its own copy of the project back.",
        };
        var root = new DockPanel { Margin = new Thickness(10) };
        foreach (var e in new UIElement[] { top, _summary, _status }) { DockPanel.SetDock(e, Dock.Top); root.Children.Add(e); }
        DockPanel.SetDock(help, Dock.Bottom); root.Children.Add(help);
        root.Children.Add(_grid);
        Content = root;

        foreach (var d in new[] { 1, 2, 3 })
            _degree.Items.Add(new ComboBoxItem { Tag = d, Content = d switch { 1 => "Degree 1: shift, rotation, scale", 2 => "Degree 2: also bends", _ => "Degree 3: bends more" } + $" (≥{SourceGridFit.MinPairs(d)} bases)" });
        _degree.SelectedIndex = 0;
        _fit.Click += (_, _) => DoFit();
        _save.Click += (_, _) => Save();
        _saveRun.Click += async (_, _) => { if (Save() && RunObjects != null) { Close(); await RunObjects(); } };
        _remove.Click += (_, _) => RemoveGrid();

        _fromList.Click += (_, _) =>
        {
            var w = new AirbaseMatchWindow(_p) { Owner = this };
            w.ShowDialog();
            if (w.Written) LoadPairs();
        };
        _degree.SelectionChanged += (_, _) => { if (!_loading) DoFit(); };

        if (p.Theater.Warp != null && p.Theater.SourceGeoref == null)
        {
            _status.Text = "This project's terrain is still built on the old theater's own grid (Theater.Warp): the old add-on's positions are already right. Nothing to fit.";
            foreach (var b in new[] { _fit, _save, _saveRun, _remove, _fromList }) b.IsEnabled = false;
            _degree.IsEnabled = false;
            return;
        }
        _remove.IsEnabled = p.Theater.SourceGeoref != null;
        LoadPairs();
    }

    private bool _loading;

    /// <summary>Reads the airbase pairs (again after airbase_targets.csv changes), picks the recommended degree and fits.</summary>
    private void LoadPairs()
    {
        var log = new List<string>();
        var pairs = SourceGridFit.PairsFromProject(_p, log);
        var grid = _p.Theater.CreateGrid();
        _rows = pairs.Select(x =>
        {
            var (e, n) = grid.ToTheater(x.Lat, x.Lon);
            double dx = e - x.OldEastFt * FtToM, dy = n - x.OldNorthFt * FtToM;
            return new Row { P = x, ShiftKm = Math.Sqrt(dx * dx + dy * dy) / 1000 };
        }).OrderByDescending(r => r.ShiftKm).ToList();
        _grid.ItemsSource = _rows;

        string now = _p.Theater.SourceGeoref is { } s ? $"The project already has an old grid: {s.Description}. " : "No old grid yet: Run Objects reads the old add-on as this theater's grid. ";
        _status.Text = now + string.Join(" ", log);
        if (_rows.Count > 0)
            _status.Text += $" Shift now: median {Median(_rows.Select(r => r.ShiftKm)):0.00} km, largest {_rows.Max(r => r.ShiftKm):0.00} km.";
        // start on the degree that predicts left-out airbases best, without the airbases that are out of line with the others
        if (SourceGridFit.Recommend(pairs, _p.Theater.CenterLat, _p.Theater.CenterLon) is { } best)
        {
            _loading = true;
            _degree.SelectedIndex = best.Degree - 1;
            _loading = false;
            foreach (var r in _rows) r.Use = !best.Out.Contains(r.P);
            _status.Text += $" Recommended: degree {best.Degree} (leave one out {best.LooM:0} m" +
                            string.Concat(best.Others.Select(o => $"; degree {o.Degree}: {o.LooM:0} m")) + ")." +
                            (best.Out.Count > 0 ? $" {best.Out.Count} airbases are out of line with the others and start unticked: wrong airport or runway, or misplaced in the old add-on." : "");
        }
        DoFit();
    }

    private static double Median(IEnumerable<double> v) { var a = v.OrderBy(x => x).ToArray(); return a.Length == 0 ? 0 : a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2; }

    private int Degree => _degree.SelectedItem is ComboBoxItem { Tag: int d } ? d : 1;

    private void DoFit()
    {
        _result = null;
        var use = _rows.Where(r => r.Use).ToList();
        foreach (var r in _rows) { r.Miss = ""; r.MissM = 0; }
        int deg = Degree;
        if (use.Count < SourceGridFit.MinPairs(deg))
        {
            _summary.Text = _rows.Count == 0
                ? "No airbase to fit yet: click 'Runways from the airbase list…' to pair the old airbases with the real ones. The line below says what is missing."
                : $"Degree {deg} needs at least {SourceGridFit.MinPairs(deg)} ticked airbases ({use.Count} ticked).";
            _summary.Foreground = Brushes.DarkRed;
            _save.IsEnabled = _saveRun.IsEnabled = false;
            _grid.Items.Refresh();
            return;
        }
        try
        {
            var res = SourceGridFit.Fit(use.Select(r => r.P).ToList(), deg, _p.Theater.CenterLat, _p.Theater.CenterLon);
            _result = res;
            foreach (var r in _rows)
            {
                r.MissM = SourceGridFit.Miss(res.Warp, r.P);
                r.Miss = r.MissM.ToString("0", Ci) + (r.Use ? "" : " (not used)");
            }
            string loo = res.LeaveOneOutRmsM is double l ? $", leave one out {l:0} m" : "";
            _summary.Text = $"Degree {deg} on {use.Count} airbases: miss {res.RmsM:0} m rms{loo}, worst {res.MaxM:0} m. " +
                            $"Old grid scale {res.ScaleEast:0.0000} east / {res.ScaleNorth:0.0000} north, turned {res.RotationDeg:+0.000;-0.000;0}° against true north at the centre.";
            double bad = Math.Max(500, 3 * res.RmsM);
            _summary.Foreground = res.RmsM < 300 ? Brushes.DarkGreen : res.RmsM < 1000 ? Brushes.DarkGoldenrod : Brushes.DarkRed;
            // does it help? the ticked airbases' distance to their real runway now and with this grid
            double now = Median(use.Select(r => r.ShiftKm * 1000)), after = Median(use.Select(r => r.MissM));
            _summary.Text += after < now
                ? $" With it the airbases' runways come {now / 1000:0.00} km → {after / 1000:0.00} km (median) from the real ones."
                : $" NOT BETTER than no old grid ({now / 1000:0.00} km now, {after / 1000:0.00} km with it): don't save this one, try another degree or untick wrong airbases.";
            if (after >= now) _summary.Foreground = Brushes.DarkRed;
            int outliers = _rows.Count(r => r.Use && r.MissM > bad);
            if (outliers > 0) _summary.Text += $" {outliers} airbases miss by more than {bad:0} m: check them (wrong runway in airbase_targets.csv, or misplaced in the old add-on) and untick them.";
            _save.IsEnabled = _saveRun.IsEnabled = true;
        }
        catch (Exception ex)
        {
            _summary.Text = "Not fitted: " + ex.Message;
            _summary.Foreground = Brushes.DarkRed;
            _save.IsEnabled = _saveRun.IsEnabled = false;
        }
        _grid.Items.Refresh();
    }

    private bool TerrainToolOpen()
    {
        if (Process.GetProcessesByName("TerrainTool").Length == 0) return false;
        MessageBox.Show(this, "Terrain Tool is open: close it first. It keeps its own copy of the project and would write it back over the old grid.", Title);
        return true;
    }

    private bool Save()
    {
        if (_result == null || TerrainToolOpen()) return false;
        var before = _p.Theater.SourceGeoref;
        if (MessageBox.Show(this, $"Save this grid as the old add-on's georeference?\n\n{_result.Warp.Description}\nMiss {_result.RmsM:0} m rms.\n\n" +
                                  "Run Objects (and Apply object changes in the Campaign Editor) will carry every old objective and unit over through it. " +
                                  "A copy of the project file is kept next to it.", Title, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return false;
        try
        {
            if (File.Exists(_projectFile)) File.Copy(_projectFile, _projectFile + ".before-old-grid-" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci), true);
            _p.Theater.SourceGeoref = _result.Warp;
            _p.Save(_projectFile);
        }
        catch (Exception ex)
        {
            _p.Theater.SourceGeoref = before;
            MessageBox.Show(this, "Not saved: " + ex.Message, Title);
            return false;
        }
        _remove.IsEnabled = true;
        _status.Text = $"Saved: {_result.Warp.Description}. Next: Run Objects, then check the airbase alignment and Review coastal moves again (the objectives are in new places).";
        return true;
    }

    private void RemoveGrid()
    {
        if (_p.Theater.SourceGeoref == null || TerrainToolOpen()) return;
        if (MessageBox.Show(this, "Remove the old grid? Run Objects will read the old add-on as this theater's grid again.", Title, MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        if (File.Exists(_projectFile)) File.Copy(_projectFile, _projectFile + ".before-old-grid-" + DateTime.Now.ToString("yyyyMMdd_HHmmss", Ci), true);
        _p.Theater.SourceGeoref = null;
        _p.Save(_projectFile);
        _remove.IsEnabled = false;
        _status.Text = "Old grid removed. Run Objects again.";
    }
}
