using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TerrainTool.Core.Campaign;
using TerrainTool.Core.Dds;
using TerrainTool.Core.Editor;

namespace CampaignEditor;

/// <summary>
/// A TE's weather (&lt;te&gt;.fmap + &lt;te&gt;.twx): shows what is saved (model and map), lets the user fill, load or paint the
/// weather cell by cell, and saves it as Map Model so BMS flies this map. Painted cells take the TE's pressure and
/// temperature for the type, cloud values from BMS's base map of the type, and keep their wind; borders are smoothed.
/// </summary>
public sealed class WeatherWindow : Window
{
    private readonly CampaignWorkspace _ws;
    private readonly ComboBox _tes = new() { MinWidth = 260, Margin = new Thickness(0, 0, 10, 0) };
    private readonly TextBlock _state = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly RadioButton[] _brush = new RadioButton[5];
    private readonly ComboBox _size = new() { Width = 50, Margin = new Thickness(4, 0, 12, 0) };
    private readonly CheckBox _smooth = new() { Content = "Smooth borders", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        ToolTip = "After each stroke, pressure, temperature and wind are blended over 3 cells around it, so neighbouring weather types don't change abruptly" };
    private readonly Button _undo;
    private readonly WrapPanel _tools = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly Button _real;
    private readonly Button _cancelImport;
    private CancellationTokenSource? _importCts;
    private readonly Button _save;
    private readonly WeatherGrid _grid;
    private readonly StackPanel _cell = new() { Margin = new Thickness(10, 0, 0, 0), Width = 300 };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };

    private string? _tac;
    private WeatherMap? _map;
    private WeatherSettings? _twx;
    /// <summary>The settings a save will write: the TE's own .twx, or the one Save starts from; painted cells take its pressure and temperature.</summary>
    private WeatherSettings? _values;
    private WeatherBase? _base;
    private readonly Stack<WeatherMap> _undoStack = new();
    private bool _dirty;
    private bool _reselecting;
    private (int X, int Y)? _sel;

    /// <param name="current">The file open in the editor: when it is a TE, the window starts on it.</param>
    public WeatherWindow(CampaignWorkspace ws, string? current = null)
    {
        _ws = ws;
        Title = "TE weather (.fmap) – " + ws.Name;
        Width = 1250; Height = 900;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in ws.SearchDirs())
            if (Directory.Exists(d))
                foreach (var f in Directory.EnumerateFiles(d, "*.tac").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    found.TryAdd(Path.GetFileName(f), f);
        foreach (var f in found.Values) _tes.Items.Add(new ComboBoxItem { Content = Path.GetFileNameWithoutExtension(f), Tag = f, ToolTip = f });
        _tes.SelectionChanged += (_, e) =>
        {
            if (_reselecting) return;
            if (ConfirmDiscard()) { LoadTe(); return; }
            // kept the changes: show again the TE they belong to
            _reselecting = true;
            _tes.SelectedItem = e.RemovedItems.Count > 0 ? e.RemovedItems[0] : null;
            _reselecting = false;
        };

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        var teBox = new StackPanel { Orientation = Orientation.Horizontal };
        teBox.Children.Add(new TextBlock { Text = "TE ", VerticalAlignment = VerticalAlignment.Center });
        teBox.Children.Add(_tes);
        DockPanel.SetDock(teBox, Dock.Left); top.Children.Add(teBox);
        top.Children.Add(_state);

        var tools = _tools;
        tools.Children.Add(new TextBlock { Text = "Brush ", VerticalAlignment = VerticalAlignment.Center });
        for (int t = 1; t <= 4; t++)
        {
            var c = TypeColor(t);
            _brush[t] = new RadioButton
            {
                GroupName = "wxbrush", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), IsChecked = t == 1,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children = { new Border { Width = 12, Height = 12, Background = new SolidColorBrush(Color.FromRgb(c.R, c.G, c.B)), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 4, 0) },
                                 new TextBlock { Text = WeatherMap.TypeNames[t] } },
                },
            };
            tools.Children.Add(_brush[t]);
        }
        tools.Children.Add(new TextBlock { Text = "Size", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });
        foreach (var s in new[] { 1, 3, 5 }) _size.Items.Add(s);
        _size.SelectedIndex = 1;
        tools.Children.Add(_size);
        tools.Children.Add(_smooth);
        tools.Children.Add(UnitText.Btn("Fill all", FillAll, "Every cell gets the brush's weather type"));
        tools.Children.Add(UnitText.Btn("Load map…", LoadMap, "Replace the whole map with another .fmap of the same grid (a base map, or another TE's)"));
        _real = UnitText.Btn("Real weather…", ImportReal, "Fill the whole map with the real weather of a date and hour (NOAA GFS)");
        ToolTipService.SetShowOnDisabled(_real, true);
        tools.Children.Add(_real);
        _undo = UnitText.Btn("Undo", Undo, "Undo the last stroke, fill, load, import or cell edit");
        tools.Children.Add(_undo);

        _grid = new WeatherGrid(ws.Theater.SizeKm);
        _grid.Painted += OnPaint;
        _grid.StrokeEnded += StrokeEnd;
        _grid.Picked += c => { _sel = c; ShowCell(); };
        if (ws.PhotoDir is { } pd) BuildOverview(pd, ws.Theater.SizeKm * 1000.0);

        var help = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0),
            Text = "Left button: paint with the brush (drag for a stroke). Right button: show a cell's values. The grid covers the whole theater, north up.",
        };
        var mapPanel = new DockPanel();
        DockPanel.SetDock(help, Dock.Bottom); mapPanel.Children.Add(help);
        mapPanel.Children.Add(new Border { Child = _grid, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) });

        var body = new DockPanel();
        var cellScroll = new ScrollViewer { Content = _cell, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        DockPanel.SetDock(cellScroll, Dock.Right); body.Children.Add(cellScroll);
        body.Children.Add(mapPanel);

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var close = UnitText.Btn("Close", Close);
        _save = UnitText.Btn("Save weather", Save, "Writes the TE's .fmap and .twx (Map Model, so BMS flies this map) next to the TE. The files replaced are backed up first. BMS must be closed.");
        _save.FontWeight = FontWeights.SemiBold;
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        _cancelImport = UnitText.Btn("Cancel download", () => _importCts?.Cancel());
        _cancelImport.Visibility = Visibility.Collapsed;
        right.Children.Add(_cancelImport);
        right.Children.Add(_save); right.Children.Add(close);
        DockPanel.SetDock(right, Dock.Right); bottom.Children.Add(right);
        bottom.Children.Add(_status);

        var root = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        DockPanel.SetDock(tools, Dock.Top); root.Children.Add(tools);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        root.Children.Add(body);
        Content = root;

        Closing += (_, e) => { if (_importCts != null) { _importCts.Cancel(); e.Cancel = true; _status.Text = "Cancelling the download…"; return; } if (!ConfirmDiscard()) e.Cancel = true; };
        int start = current == null ? -1 : _tes.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => string.Equals(Path.GetFileName((string)i.Tag), Path.GetFileName(current), StringComparison.OrdinalIgnoreCase));
        if (_tes.Items.Count > 0) _tes.SelectedIndex = Math.Max(0, start); else _status.Text = "No TE (.tac) in the campaign folders (" + string.Join(", ", ws.SearchDirs()) + ").";
        UpdateButtons();
    }

    public static (byte R, byte G, byte B) TypeColor(int t) => t switch
    {
        WeatherMap.Sunny => ((byte)255, (byte)214, (byte)64),
        WeatherMap.Fair => ((byte)120, (byte)200, (byte)90),
        WeatherMap.Poor => ((byte)120, (byte)140, (byte)170),
        WeatherMap.Inclement => ((byte)70, (byte)40, (byte)140),
        _ => ((byte)0, (byte)0, (byte)0),
    };

    private int Brush => Enumerable.Range(1, 4).FirstOrDefault(t => _brush[t].IsChecked == true, 1);
    private int BrushSize => _size.SelectedItem is int s ? s : 3;

    // ---------------------------------------------------------------- loading

    private void LoadTe()
    {
        _tac = (_tes.SelectedItem as ComboBoxItem)?.Tag as string;
        _map = null; _twx = null; _values = null; _base = null; _sel = null; _undoStack.Clear(); _dirty = false;
        _cell.Children.Clear();
        if (_tac == null) { Refresh(); return; }
        string fmap = Path.ChangeExtension(_tac, ".fmap"), twx = Path.ChangeExtension(_tac, ".twx");
        var notes = new List<string>();
        try { if (File.Exists(twx)) _twx = WeatherSettings.Read(twx); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { notes.Add(".twx not readable: " + ex.Message); }
        _values = _twx;
        if (_values == null && WeatherFiles.TwxTemplate(_ws, _tac) is { } tpl)
            try { _values = WeatherSettings.Read(tpl); } catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        string? baseDir = BaseMapDir();
        try
        {
            if (File.Exists(fmap))
            {
                _map = WeatherMap.Read(fmap);
                if (baseDir != null) _base = WeatherBase.Load(baseDir, _values, _map.Version, _map.Width, _map.Height);
            }
            else if (baseDir != null)
            {
                // a new map starts as Fair, or the mildest type the theater has a base map of
                int t = new[] { WeatherMap.Fair, WeatherMap.Sunny, WeatherMap.Poor, WeatherMap.Inclement }.First(k => WeatherMap.BaseMapPath(baseDir, k) != null);
                var first = WeatherMap.Read(WeatherMap.BaseMapPath(baseDir, t)!);
                _base = WeatherBase.Load(baseDir, _values, 8, first.Width, first.Height);
                _map = WeatherMap.NewFrom(_base, t);
                notes.Add($"the TE has no .fmap yet: starting from all {WeatherMap.TypeNames[t]}");
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException) { notes.Add(".fmap not readable: " + ex.Message); _map = null; }
        if (baseDir != null && _map != null && _base != null && !Enumerable.Range(1, 4).Any(_base.Has))
            notes.Add($"no base weather map of this grid ({_map.Width}×{_map.Height}) in the campaign folders: painting is not possible");
        if (baseDir == null) notes.Add("no base weather maps (Sunny/Fair/Poor/Inclement.fmap) in the campaign folders: painting is not possible");
        _status.Text = notes.Count > 0 ? string.Join("; ", notes) + "." : "";
        Refresh();
    }

    /// <summary>The first campaign folder holding at least one base weather map (the TE's own folder first).</summary>
    private string? BaseMapDir()
    {
        var dirs = new List<string>();
        if (_tac != null) dirs.Add(Path.GetDirectoryName(_tac)!);
        dirs.AddRange(_ws.SearchDirs());
        return dirs.FirstOrDefault(d => Enumerable.Range(1, 4).Any(t => WeatherMap.BaseMapPath(d, t) != null));
    }

    private void Refresh()
    {
        string saved = _tac == null ? "" : SavedState();
        _state.Text = saved;
        _state.Foreground = _twx != null && _twx.Model != WeatherSettings.MapModel ? Brushes.Firebrick : Brushes.Black;
        _grid.SetMap(_map);
        for (int t = 1; t <= 4; t++)
        {
            bool has = _base?.Has(t) == true;
            _brush[t].IsEnabled = has;
            ToolTipService.SetShowOnDisabled(_brush[t], true);
            _brush[t].ToolTip = has ? null : $"No {WeatherMap.TypeNames[t]}.fmap base map of this grid in the campaign folders";
        }
        if (_brush[Brush].IsEnabled == false) { var first = Enumerable.Range(1, 4).FirstOrDefault(t => _brush[t].IsEnabled); if (first > 0) _brush[first].IsChecked = true; }
        ShowCell();
        UpdateButtons();
    }

    private string SavedState()
    {
        var parts = new List<string>();
        if (_twx == null) parts.Add("Saved: no .twx");
        else parts.Add("Saved: " + WeatherSettings.ModelName(_twx.Model) + (_twx.Model == WeatherSettings.MapModel ? "" : " model (BMS ignores the map)"));
        if (_map != null)
        {
            var tc = _map.TypeCounts();
            parts.Add($"map v{_map.Version}, {_map.Width}×{_map.Height}: " + string.Join(", ", tc.OrderBy(k => k.Key).Select(k => $"{(k.Key is >= 1 and <= 4 ? WeatherMap.TypeNames[k.Key] : "type " + k.Key)} {k.Value}")));
        }
        if (_dirty) parts.Add("(changed, not saved)");
        return string.Join("   ·   ", parts);
    }

    private void UpdateButtons()
    {
        bool ok = _map != null && _base != null;
        bool importing = _importCts != null;
        _grid.IsEnabled = ok && !importing;
        _real.IsEnabled = ok && _ws.TheaterKnown && !importing;
        _real.ToolTip = !_ws.TheaterKnown ? "This theater's position on Earth is not known (no Theater.txt), so real weather cannot be placed on it"
            : !ok ? "No map or base weather map loaded"
            : "Fill the whole map with the real weather of a date and hour (NOAA GFS)";
        _undo.IsEnabled = _undoStack.Count > 0;
        // also with no change: saving switches a TE that is not Map Model to its map
        _save.IsEnabled = _map != null && !importing && (_dirty || _twx == null || _twx.Model != WeatherSettings.MapModel);
        // while real weather downloads, nothing may change the map or the TE under it
        _tools.IsEnabled = !importing;
        _tes.IsEnabled = !importing;
    }

    // ---------------------------------------------------------------- editing

    private void Changed(string what)
    {
        _dirty = true;
        _state.Text = SavedState();
        _grid.SetMap(_map);
        ShowCell();
        UpdateButtons();
        _status.Text = what;
    }

    private void OnPaint((int X, int Y) c, bool strokeStart)
    {
        if (_map == null || _base == null || !_base.Has(Brush)) return;
        if (strokeStart) { _undoStack.Push(_map.Clone()); _stroke.Clear(); }
        foreach (var x in _map.Paint(c.X, c.Y, BrushSize, Brush, _base)) _stroke.Add(x);
        _sel = c;
        _grid.SetMap(_map);
    }
    private readonly HashSet<(int X, int Y)> _stroke = new();

    private void StrokeEnd()
    {
        if (_map == null || _stroke.Count == 0) return;
        if (_smooth.IsChecked == true) _map.Smooth(_stroke);
        Changed($"{_stroke.Count} cells painted {WeatherMap.TypeNames[Brush]}" + (_smooth.IsChecked == true ? ", borders smoothed." : "."));
        _stroke.Clear();
    }

    private void FillAll()
    {
        if (_map == null || _base == null || !_base.Has(Brush)) return;
        _undoStack.Push(_map.Clone());
        _map.Fill(Brush, _base);
        Changed($"Whole theater {WeatherMap.TypeNames[Brush]}.");
    }

    private void LoadMap()
    {
        if (_map == null || _tac == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "BMS weather map (*.fmap)|*.fmap", InitialDirectory = BaseMapDir() ?? Path.GetDirectoryName(_tac)! };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var m = WeatherMap.Read(dlg.FileName);
            if (m.Width != _map.Width || m.Height != _map.Height)
            { MessageBox.Show(this, $"{Path.GetFileName(dlg.FileName)} is a {m.Width}×{m.Height} map; this TE's is {_map.Width}×{_map.Height}. Not loaded.", Title); return; }
            if (m.Version < _map.Version) m = m.ToVersion(_map.Version);
            _undoStack.Push(_map.Clone());
            _map = m;
            if (BaseMapDir() is { } bd) _base = WeatherBase.Load(bd, _values, _map.Version, _map.Width, _map.Height);
            Changed($"Loaded {Path.GetFileName(dlg.FileName)}.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException) { MessageBox.Show(this, ex.Message, Title); }
    }

    private async void ImportReal()
    {
        if (_map == null || _base == null || _tac == null || !_ws.TheaterKnown || _importCts != null) return;
        int startHour = CampaignDoc.ReadCurrentTime(_tac) is uint t ? (int)(t % CampaignStartTime.DayMs / 3_600_000) : 12;
        var dlg = new RealWeatherDialog(startHour) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Chosen is not { } wanted) return;
        GfsFile file;
        try { file = GfsSource.Choose(wanted, DateTime.UtcNow); }
        catch (ArgumentOutOfRangeException ex) { MessageBox.Show(this, ex.Message.Split(" (Parameter")[0], Title); return; }
        var map = _map; var bases = _base; var tac = _tac;
        _importCts = new CancellationTokenSource();
        _cancelImport.Visibility = Visibility.Visible;
        UpdateButtons();
        var progress = new Progress<string>(m => _status.Text = "Real weather: " + m + "…");
        try
        {
            var src = new GfsSource(GfsSource.DefaultCacheDir);
            var res = await Task.Run(() => src.FetchAsync(file, RealWeather.Fields, progress, _importCts.Token));
            if (_map != map || _tac != tac) return; // the TE changed meanwhile
            var m = map.Clone();
            var r = RealWeather.Fill(m, _ws.Theater.CreateGrid(), _ws.Theater.SizeKm, res.Fields, bases);
            _undoStack.Push(map);
            _map = m;
            string counts = string.Join(", ", Enumerable.Range(1, 4).Select(k => $"{WeatherMap.TypeNames[k]} {r.TypeCounts.GetValueOrDefault(k)}"));
            Changed($"Real weather: GFS {res.File.Describe()}" + (res.FellBack ? " (the newer run is not published yet)" : "") + $" – {counts}." + (r.Notes.Count > 0 ? " " + string.Join("; ", r.Notes) + "." : ""));
        }
        catch (OperationCanceledException) { _status.Text = "Real weather: download cancelled, map unchanged."; }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or InvalidDataException or IOException or NotSupportedException or KeyNotFoundException or UnauthorizedAccessException or InvalidOperationException)
        {
            _status.Text = "Real weather: not imported, map unchanged.";
            MessageBox.Show(this, "Real weather could not be imported:\n\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _importCts.Dispose(); _importCts = null;
            _cancelImport.Visibility = Visibility.Collapsed;
            UpdateButtons();
        }
    }

    private void Undo()
    {
        if (_undoStack.Count == 0) return;
        _map = _undoStack.Pop();
        _dirty = true;
        Changed("Undone.");
    }

    // ---------------------------------------------------------------- cell inspector

    private static string FieldName(int f, int version) => f switch
    {
        0 => "Weather type (1 Sunny, 2 Fair, 3 Poor, 4 Inclement)",
        WeatherMap.FPressure => "Pressure (hPa)",
        WeatherMap.FTemperature => "Temperature (°C)",
        >= WeatherMap.FWindSpeed and < WeatherMap.FWindDir => $"Wind speed, level {f - WeatherMap.FWindSpeed + 1} (kt)",
        >= WeatherMap.FWindDir and < WeatherMap.FCloudsFirst => $"Wind from, level {f - WeatherMap.FWindDir + 1} (°)",
        23 => "Cumulus base (ft)",
        24 => "Cloud value A",
        25 => "Cloud value B",
        26 => "Cloud flag",
        27 when version == 5 => "Visibility (km)",
        27 => "Value 27",
        28 => "Visibility (km)",
        29 => "Value 29 (ft)",
        _ => "Field " + f,
    };

    private static bool IsInt(int f, int version) => f == 0 || f == 24 || f == 26 || (f == 27 && version == 8);

    private void ShowCell()
    {
        _cell.Children.Clear();
        if (_map == null || _sel is not { } c || !_map.Inside(c.X, c.Y)) { _cell.Children.Add(new TextBlock { Text = "Right-click a cell to see its values.", Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap }); return; }
        var (e, n) = _map.CellCenterKm(c.X, c.Y, _ws.Theater.SizeKm);
        _cell.Children.Add(new TextBlock { Text = $"Cell {c.X}, {c.Y}  ({e:0} km E, {n:0} km N)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var boxes = new List<(int F, TextBox Box)>();
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        for (int f = 0; f < _map.FieldCount; f++)
        {
            g.RowDefinitions.Add(new RowDefinition());
            var lbl = new TextBlock { Text = FieldName(f, _map.Version), VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 11 };
            string val = IsInt(f, _map.Version) ? _map.GetInt(f, c.X, c.Y).ToString(CultureInfo.InvariantCulture) : _map.GetFloat(f, c.X, c.Y).ToString("0.##", CultureInfo.InvariantCulture);
            var tb = new TextBox { Text = val, Margin = new Thickness(4, 1, 0, 1), FontFamily = new FontFamily("Consolas") };
            Grid.SetRow(lbl, f); Grid.SetRow(tb, f); Grid.SetColumn(tb, 1);
            g.Children.Add(lbl); g.Children.Add(tb);
            boxes.Add((f, tb));
        }
        _cell.Children.Add(g);
        _cell.Children.Add(UnitText.Btn("Apply to this cell", () => ApplyCell(c, boxes), "Writes the values above into this cell (no smoothing)"));
    }

    private void ApplyCell((int X, int Y) c, List<(int F, TextBox Box)> boxes)
    {
        if (_map == null) return;
        var vals = new List<(int F, double V)>();
        foreach (var (f, tb) in boxes)
        {
            if (!double.TryParse(tb.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || !double.IsFinite(v))
            { MessageBox.Show(this, $"'{tb.Text}' is not a number ({FieldName(f, _map.Version)}).", Title); return; }
            if (f == 0 && (v < 1 || v > 4 || v != Math.Floor(v))) { MessageBox.Show(this, "The weather type is 1, 2, 3 or 4.", Title); return; }
            vals.Add((f, v));
        }
        _undoStack.Push(_map.Clone());
        foreach (var (f, v) in vals)
            if (IsInt(f, _map.Version)) _map.SetInt(f, c.X, c.Y, (int)Math.Round(v)); else _map.SetFloat(f, c.X, c.Y, (float)v);
        Changed($"Cell {c.X}, {c.Y} changed.");
    }

    // ---------------------------------------------------------------- saving

    private void Save()
    {
        if (_map == null || _tac == null) return;
        if (BmsInstaller.IsBmsRunning()) { MessageBox.Show(this, "Falcon BMS is running: close it first.", Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
        var targets = WeatherFiles.SaveTargets(_ws, _tac);
        if (targets.Any(d => WeatherFiles.Kind(_ws, d) == WeatherFiles.Target.Refused))
        {
            MessageBox.Show(this, $"{Path.GetFileName(_tac)} is in a source folder of the project, which is never written:\n\n{Path.GetDirectoryName(_tac)}\n\n" +
                                  "Open the TE in the editor and save it first (it is saved into the project), then edit its weather.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        bool flies = targets.Any(d => WeatherFiles.Kind(_ws, d) == WeatherFiles.Target.BmsReads);
        string where = flies ? "BMS flies this map (Map Model)."
                             : "This folder is the editor's / the project's copy: BMS flies this map once the campaign files are installed into BMS.";
        string? tpl = WeatherFiles.TwxTemplate(_ws, _tac);
        if (tpl == null)
        {
            MessageBox.Show(this, "There is no weather settings file (.twx) for this TE, nor another one in the campaign folders to start from.\n\n" +
                                  "Save the weather once in BMS (Weather screen, SAVE WTH), then come back here.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        WeatherSettings twx;
        try { twx = WeatherSettings.Read(tpl).WithMapModel(1); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { MessageBox.Show(this, ex.Message, Title); return; }
        string name = Path.GetFileNameWithoutExtension(_tac);
        string from = string.Equals(tpl, Path.ChangeExtension(_tac, ".twx"), StringComparison.OrdinalIgnoreCase) ? "" : $"\nThe TE has no .twx: its settings start from {Path.GetFileName(tpl)}.";
        if (MessageBox.Show(this, $"Write {name}.fmap and {name}.twx (Map Model) into\n\n{string.Join("\n", targets)}\n\nThe files there now are backed up first.{from}\n\n{where}",
                Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            foreach (var d in targets)
            {
                string f = Path.Combine(d, name + ".fmap"), t = Path.Combine(d, name + ".twx");
                BackupStore.SaveOrMarkNew(f); BackupStore.SaveOrMarkNew(t);
                _map.Write(f);
                twx.Write(t);
            }
        }
        catch (Exception ex) { MessageBox.Show(this, "Save failed: " + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); return; }
        // read back what is on disk now
        _dirty = false;
        var sel = _sel;
        LoadTe();
        _sel = sel; ShowCell();
        _status.Text = $"Saved into {string.Join(" and ", targets)}. {where}";
    }

    private bool ConfirmDiscard()
    {
        if (!_dirty) return true;
        return MessageBox.Show(this, "The weather has changes that are not saved. Discard them?", Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes
               && !(_dirty = false);
    }

    // ---------------------------------------------------------------- background

    private void BuildOverview(string photoDir, double sizeM)
    {
        Task.Run(() =>
        {
            try
            {
                var ph = new PhotoTiles(photoDir, sizeM);
                int n = ph.N, mip = 6, side = PhotoTiles.TilePx >> mip, w = n * side;
                var px = new byte[w * w * 4];
                for (int ty = 0; ty < n; ty++)
                    for (int tx = 0; tx < n; tx++)
                    {
                        var c = ph.GetChunk(tx, ty, mip, 0, 0, out int s);
                        if (c == null || s != side) continue;
                        for (int y = 0; y < s; y++) Buffer.BlockCopy(c, y * s * 4, px, ((ty * side + y) * w + tx * side) * 4, s * 4);
                    }
                var bmp = BitmapSource.Create(w, w, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
                bmp.Freeze();
                Dispatcher.BeginInvoke(() => _grid.SetBackground(bmp));
            }
            catch (Exception) { /* no photo: plain background */ }
        });
    }

    /// <summary>The theater square with the weather cells tinted by type; left drag paints, right click picks a cell.</summary>
    private sealed class WeatherGrid : FrameworkElement
    {
        private readonly double _sizeKm;
        private WeatherMap? _map;
        private ImageSource? _bg;
        private bool _painting;
        private (int X, int Y)? _last;
        public event Action<(int X, int Y), bool>? Painted;
        public event Action<(int X, int Y)>? Picked;
        public event Action? StrokeEnded;

        public WeatherGrid(double sizeKm) { _sizeKm = sizeKm; ClipToBounds = true; Cursor = Cursors.Cross; }
        public void SetMap(WeatherMap? m) { _map = m; InvalidateVisual(); }
        public void SetBackground(ImageSource bg) { _bg = bg; InvalidateVisual(); }

        private Rect Square()
        {
            double s = Math.Min(ActualWidth, ActualHeight);
            return new Rect((ActualWidth - s) / 2, (ActualHeight - s) / 2, s, s);
        }

        private (int X, int Y)? CellAt(Point p)
        {
            if (_map == null) return null;
            var r = Square();
            if (!r.Contains(p)) return null;
            // screen: north up, so the theater's km north grows upwards
            double e = (p.X - r.X) / r.Width * _sizeKm, n = (1 - (p.Y - r.Y) / r.Height) * _sizeKm;
            return _map.CellAtKm(e, n, _sizeKm);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(30, 34, 40)), null, new Rect(0, 0, ActualWidth, ActualHeight));
            var r = Square();
            if (_bg != null) dc.DrawImage(_bg, r);
            if (_map == null) return;
            double cw = r.Width / _map.Width, ch = r.Height / _map.Height;
            var brushes = new Brush[5];
            for (int t = 1; t <= 4; t++) { var c = TypeColor(t); brushes[t] = new SolidColorBrush(Color.FromArgb(120, c.R, c.G, c.B)); brushes[t].Freeze(); }
            var other = new SolidColorBrush(Color.FromArgb(160, 255, 0, 255)); other.Freeze();
            for (int y = 0; y < _map.Height; y++)
                for (int x = 0; x < _map.Width; x++)
                {
                    // cell (x, y): column x from the west, row y from the north
                    int t = _map.Type(x, y);
                    var (e, n) = _map.CellCenterKm(x, y, _sizeKm);
                    double px = r.X + e / _sizeKm * r.Width - cw / 2, py = r.Y + (1 - n / _sizeKm) * r.Height - ch / 2;
                    dc.DrawRectangle(t is >= 1 and <= 4 ? brushes[t] : other, null, new Rect(px, py, cw + 0.5, ch + 0.5));
                }
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), 1); pen.Freeze();
            for (int i = 0; i <= _map.Width; i++) dc.DrawLine(pen, new Point(r.X + i * cw, r.Y), new Point(r.X + i * cw, r.Bottom));
            for (int i = 0; i <= _map.Height; i++) dc.DrawLine(pen, new Point(r.X, r.Y + i * ch), new Point(r.Right, r.Y + i * ch));
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            if (CellAt(e.GetPosition(this)) is not { } c) return;
            if (e.ChangedButton == MouseButton.Left) { _painting = true; _last = c; CaptureMouse(); Painted?.Invoke(c, true); }
            else if (e.ChangedButton == MouseButton.Right) Picked?.Invoke(c);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_painting || CellAt(e.GetPosition(this)) is not { } c || _last is not { } l || c == l) return;
            // a fast drag skips cells between two mouse events: paint the cells on the line between them too
            int steps = Math.Max(Math.Abs(c.X - l.X), Math.Abs(c.Y - l.Y));
            for (int i = 1; i <= steps; i++)
                Painted?.Invoke((l.X + (int)Math.Round((c.X - l.X) * (double)i / steps), l.Y + (int)Math.Round((c.Y - l.Y) * (double)i / steps)), false);
            _last = c;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.ChangedButton != MouseButton.Left || !_painting) return;
            ReleaseMouseCapture();
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            if (!_painting) return;
            // the stroke ends here, whatever took the mouse (button released, another window, a dialog)
            _painting = false;
            StrokeEnded?.Invoke();
        }
    }
}
