using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TerrainTool.Core.Campaign;

namespace CampaignEditor;

/// <summary>
/// Ora di partenza della campagna / TE (come "Current Time" di Mission Commander): giorno e ora, in ora locale del teatro o Zulu.
/// BMS salva l'ora Zulu; la mappa 2D mostra Time = Zulu + TimeZone (Weather.ini del teatro) e Zulu.
/// </summary>
public sealed class StartTimeWindow : Window
{
    /// <summary>Annullamento e riepilogo, dopo Apply.</summary>
    public event Action<Action, string>? Applied;

    public StartTimeWindow(CampaignDoc d, CampaignWorkspace ws)
    {
        Title = "Start time – " + System.IO.Path.GetFileName(d.Path);
        Width = 560; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        var tz = CampaignStartTime.TimeZoneOf(ws);
        long tzMs = tz is { } z ? (long)Math.Round(z.Hours * 3_600_000) : 0;
        uint cur = d.CurrentTime;
        var (tUnits, tFlights, tWps) = CampaignStartTime.TimedUnits(d);

        var root = new StackPanel { Margin = new Thickness(12) };
        TextBlock Txt(string t, bool gray = false) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2), Foreground = gray ? Brushes.Gray : SystemColors.ControlTextBrush };
        string Both(long zulu) => tz != null
            ? $"{CampaignStartTime.Format(zulu + tzMs)} local   ·   {CampaignStartTime.Format(zulu)} Zulu"
            : $"{CampaignStartTime.Format(zulu)} Zulu";
        root.Children.Add(Txt("Now: " + Both(cur)));
        root.Children.Add(Txt(tz is { } t1
            ? $"Time zone of the theater: UTC{(t1.Hours >= 0 ? "+" : "")}{t1.Hours:0.##} ({t1.File}). BMS keeps the time in Zulu; the 2D map shows Time (local) and Zulu."
            : "Time zone of the theater not found (Weather.ini of the theater): the time is set in Zulu, the time BMS keeps in the file.", true));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 4) };
        var day = new TextBox { Width = 40, VerticalContentAlignment = VerticalAlignment.Center };
        var time = new TextBox { Width = 60, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "HH:MM" };
        var local = new RadioButton { Content = "local", IsChecked = tz != null, IsEnabled = tz != null, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var zuluR = new RadioButton { Content = "Zulu", IsChecked = tz == null, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = "Day ", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(day);
        row.Children.Add(new TextBlock { Text = "   Time ", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(time);
        row.Children.Add(local); row.Children.Add(zuluR);
        root.Children.Add(row);
        var preview = Txt("", true);
        root.Children.Add(preview);

        var shift = new CheckBox
        {
            Content = tUnits > 0
                ? $"Move the waypoint times and TOT of the {tUnits} units with a planned route ({tFlights} flights, {tWps} waypoints) by the same amount"
                : "Move the waypoint times of the units by the same amount (no unit has a planned route now)",
            IsChecked = tUnits > 0, IsEnabled = tUnits > 0, Margin = new Thickness(0, 8, 0, 2)
        };
        root.Children.Add(shift);
        root.Children.Add(Txt(tUnits > 0
            ? "Keep it checked: the flights and moves already planned keep their place in the day, only shifted. Unchecked, they keep their old times (a flight could take off before the start, or hours later)."
            : "A campaign that has not started yet has no flights: BMS plans them from the start time when the campaign is chosen.", true));
        root.Children.Add(Txt("Also moved: the TE start time, the last resupply / repair / reinforcement times and the news events of the file. The TE time limit stays as it is.", true));

        // valori iniziali: giorno e ora nel riferimento scelto
        bool loading = true;
        void Show()
        {
            long v = cur + (local.IsChecked == true ? tzMs : 0);
            if (v < 0) v = 0;
            day.Text = (v / CampaignStartTime.DayMs + 1).ToString();
            time.Text = $"{v / 3_600_000 % 24:00}:{v / 60_000 % 60:00}";
        }
        long? Parse(out string err)
        {
            err = "";
            if (!int.TryParse(day.Text.Trim(), out int dd) || dd < 1 || dd > 200) { err = "Day: a number from 1"; return null; }
            var p = time.Text.Trim().Split(':', '.');
            if (p.Length != 2 || !int.TryParse(p[0], out int hh) || !int.TryParse(p[1], out int mm) || hh is < 0 or > 23 || mm is < 0 or > 59) { err = "Time: HH:MM (00:00-23:59)"; return null; }
            long v = (dd - 1) * (long)CampaignStartTime.DayMs + hh * 3_600_000L + mm * 60_000L;
            if (local.IsChecked == true) v -= tzMs;
            if (v < 0) { err = $"That local time is before day 1 00:00 Zulu (the start of the file's clock): pick day 2 or later."; return null; }
            return v;
        }
        var ok = new Button { Content = "Apply", Padding = new Thickness(14, 3, 14, 3), IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
        void Update()
        {
            if (loading) return;
            var v = Parse(out string err);
            preview.Text = v is { } x ? "New: " + Both(x) + (x == cur ? "  (unchanged)" : "") : err;
            preview.Foreground = v == null ? Brushes.Firebrick : Brushes.Gray;
            ok.IsEnabled = v != null && v != cur;
        }
        day.TextChanged += (_, _) => Update();
        time.TextChanged += (_, _) => Update();
        local.Checked += (_, _) => { loading = true; Show(); loading = false; Update(); };
        zuluR.Checked += (_, _) => { loading = true; Show(); loading = false; Update(); };
        Show(); loading = false; Update();

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        bottom.Children.Add(cancel); bottom.Children.Add(ok);
        root.Children.Add(bottom);
        ok.Click += (_, _) =>
        {
            if (Parse(out string err) is not { } v) { MessageBox.Show(this, err, Title); return; }
            try
            {
                var (undo, summary) = CampaignStartTime.Set(d, (uint)Math.Min(v, uint.MaxValue), shift.IsChecked == true);
                Applied?.Invoke(undo, summary);
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        Content = root;
    }
}
