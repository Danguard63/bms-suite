using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TerrainTool.Core.Editor;
using TerrainTool.Core.Project;
using TerrainTool.Core.Theater;

namespace ObjectiveStudio;

/// <summary>
/// Old airbases ↔ airbases of Terrain Tool's tab 2 (airbases.csv), paired by name and corrected by hand; then the runways around
/// the real coordinates are asked to OpenStreetMap and written into airbase_targets.csv for Old grid from airbases.
/// </summary>
public sealed class AirbaseMatchWindow : Window
{
    private const double RadiusKm = 5;

    public sealed record Choice(string Text, Airbase? Base);

    public sealed class Row
    {
        public required AirbaseTargets.OldAirbase Old { get; init; }
        public int Id => Old.CampId;
        public string Name => Old.Name;
        public required Choice Real { get; set; }
        public string Result { get; set; } = "";
    }

    private readonly TheaterProject _p;
    private readonly List<Row> _rows = new();
    private readonly DataGrid _grid = new() { AutoGenerateColumns = false, CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column };
    private readonly Button _find = new() { Content = "Find the runways and save", Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _close = new() { Content = "Close", Padding = new Thickness(8, 3, 8, 3), IsCancel = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
    private readonly CancellationTokenSource _cts = new();

    /// <summary>True when airbase_targets.csv was written.</summary>
    public bool Written { get; private set; }

    public AirbaseMatchWindow(TheaterProject p)
    {
        _p = p;
        Title = "Runways from the airbase list";
        Width = 900; Height = 640; MinWidth = 600; MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var none = new Choice("(none)", null);
        var real = File.Exists(p.AirbasesCsv) ? AirbaseCsv.Load(p.AirbasesCsv).Where(b => b.HasReal).ToList() : new List<Airbase>();
        var choices = real.OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase)
            .Select(b => new Choice(b.Name + (b.Icao.Length > 0 ? $"  [{b.Icao}]" : ""), b)).ToList();
        var old = AirbaseTargets.OldAirbases(p);
        var match = AirbaseTargets.Match(old, real);
        foreach (var o in old)
            _rows.Add(new Row { Old = o, Real = match.TryGetValue(o.CampId, out var a) ? choices.First(c => c.Base == a) : none });
        var all = choices.Prepend(none).ToList();

        _grid.Columns.Add(new DataGridTextColumn { Header = "Id", Binding = new Binding(nameof(Row.Id)), Width = 55, IsReadOnly = true });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Old add-on airbase", Binding = new Binding(nameof(Row.Name)), Width = 230, IsReadOnly = true });
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetValue(ItemsControl.ItemsSourceProperty, all);
        combo.SetValue(ItemsControl.DisplayMemberPathProperty, nameof(Choice.Text));
        combo.SetValue(ItemsControl.IsTextSearchEnabledProperty, true);
        combo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
            new Binding(nameof(Row.Real)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        combo.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => ShowCount()));
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Real airbase (tab 2)", CellTemplate = new DataTemplate { VisualTree = combo }, Width = 290 });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Runway", Binding = new Binding(nameof(Row.Result)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), IsReadOnly = true });
        _grid.ItemsSource = _rows;

        var help = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0),
            Text = "The list on the right is Terrain Tool's tab 2 (airbases.csv): only airbases with real coordinates are listed, so enter and save them there first. " +
                   $"The runways are looked for in OpenStreetMap within {RadiusKm:0} km of the REAL coordinates, so this works however far the old add-on is shifted. " +
                   "Leave '(none)' where you are not sure: a few right airbases, far apart, are better than many doubtful ones. " +
                   "Rows of airbase_targets.csv written by hand or from OurAirports are kept.",
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        buttons.Children.Add(_find); buttons.Children.Add(_close);
        var root = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(_status, Dock.Top); root.Children.Add(_status);
        DockPanel.SetDock(buttons, Dock.Bottom); root.Children.Add(buttons);
        DockPanel.SetDock(help, Dock.Bottom); root.Children.Add(help);
        root.Children.Add(_grid);
        Content = root;

        _problem = old.Count == 0 ? $"No airbase with a runway found in the old add-on ({p.OldTheaterFolder}): it needs Campaign\\CampObjData.XML and Terrdata\\Objects\\ObjectiveRelatedData."
                 : real.Count == 0 ? "No airbase with real coordinates in Terrain Tool's tab 2 (airbases.csv of the project): enter and save them there, then open this window again."
                 : null;
        _find.Click += async (_, _) => await FindAsync();
        Closed += (_, _) => _cts.Cancel();
        ShowCount();
    }

    private readonly string? _problem;

    private string _shown = "";

    private void ShowCount()
    {
        // the lists also report a selection when the table is redrawn or scrolled: only a real change replaces the message
        string now = string.Join(",", _rows.Select(r => r.Real.Text));
        if (now == _shown && _shown.Length > 0) return;
        _shown = now;
        int n = _rows.Count(r => r.Real.Base != null);
        _status.Text = _problem ?? $"{n} of {_rows.Count} old airbases paired with a real one" +
            (n < SourceGridFit.MinPairs(1) ? $": at least {SourceGridFit.MinPairs(1)} are needed, choose them in the list." : ". Check the pairs, then find the runways.");
        _status.Foreground = _problem != null || n < SourceGridFit.MinPairs(1) ? Brushes.DarkRed : Brushes.DarkGreen;
        _find.IsEnabled = _problem == null && n > 0;
    }

    private async Task FindAsync()
    {
        var use = _rows.Where(r => r.Real.Base != null).ToList();
        if (use.GroupBy(r => r.Real.Base).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            MessageBox.Show(this, $"{twice.First().Real.Text} is chosen for {string.Join(" and ", twice.Select(r => r.Name))}: a real airbase goes to one old airbase only.", Title);
            return;
        }
        _grid.IsEnabled = _find.IsEnabled = false;
        _status.Foreground = Brushes.Black;
        _status.Text = $"Asking OpenStreetMap for the runways of {use.Count} airbases…";
        try
        {
            var osm = await OsmRunways.FetchAsync(use.Select(r => (r.Real.Base!.Lat, r.Real.Base.Lon)), RadiusKm, _cts.Token);
            var found = new List<AirbaseTargets.Row>();
            foreach (var r in _rows) r.Result = "";
            foreach (var r in use)
            {
                var b = r.Real.Base!;
                double minLen = Math.Min(1200, r.Old.RunwayFt * 0.3048 * 0.5);
                if (OsmRunways.PickNear(osm, b.Lat, b.Lon, RadiusKm, minLen) is not { } best) { r.Result = $"none in OpenStreetMap within {RadiusKm:0} km"; continue; }
                r.Result = $"{best.R.Ref} {best.R.LengthM:0} m, {best.Dist:0.0} km from the coordinates";
                found.Add(new AirbaseTargets.Row(r.Id, r.Name, b, best.R));
            }
            var (added, kept) = found.Count > 0 ? AirbaseTargets.Write(Path.Combine(_p.ProjectFolder, "airbase_targets.csv"), found) : (0, 0);
            Written |= added > 0;
            _status.Text = $"{found.Count} of {use.Count} runways found, {added} written into airbase_targets.csv" + (kept > 0 ? $", {kept} already there and kept" : "") +
                           ". Close this window to fit the grid.";
            _status.Foreground = found.Count >= SourceGridFit.MinPairs(1) ? Brushes.DarkGreen : Brushes.DarkRed;
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { return; }
        catch (Exception ex) { _status.Text = "Not done: " + ex.Message; _status.Foreground = Brushes.DarkRed; }
        _grid.IsEnabled = _find.IsEnabled = true;
        _grid.Items.Refresh();
    }
}
