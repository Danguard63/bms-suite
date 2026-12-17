using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TerrainTool.Core.Campaign;

namespace CampaignEditor;

/// <summary>Picks the UTC date and hour of the real weather to import (NOAA GFS). Chosen is the time, null when cancelled.</summary>
public sealed class RealWeatherDialog : Window
{
    private readonly DatePicker _date = new() { Width = 130, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ComboBox _hour = new() { Width = 70, Margin = new Thickness(0, 0, 10, 0) };
    private readonly CheckBox _now = new() { Content = "Now", VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _source = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _ok;

    public DateTime? Chosen { get; private set; }

    /// <param name="startHour">The TE's start hour (Zulu): the default hour.</param>
    public RealWeatherDialog(int startHour)
    {
        Title = "Real weather (NOAA GFS)";
        Width = 470; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var today = DateTime.UtcNow.Date;
        _date.SelectedDate = today;
        _date.DisplayDateStart = GfsSource.FirstCycle;
        _date.DisplayDateEnd = today.AddDays(6);
        for (int h = 0; h < 24; h++) _hour.Items.Add(h.ToString("00", CultureInfo.InvariantCulture) + ":00");
        _hour.SelectedIndex = Math.Clamp(startHour, 0, 23);

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
            Text = "Fills the whole map with the real weather of a date and hour (UTC), from NOAA's GFS model: weather type, pressure, temperature, winds, cloud base and visibility. Any date from 1 January 2021, or up to 5 days ahead. The default hour is the TE's start time (Zulu).",
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "Date ", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_date);
        row.Children.Add(new TextBlock { Text = "Hour (UTC) ", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_hour);
        row.Children.Add(_now);
        root.Children.Add(row);
        root.Children.Add(_source);
        root.Children.Add(new TextBlock { Text = "Downloads about 35 MB, kept afterwards so the same time loads at once. The import is one Undo step; nothing is saved until Save weather.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 0) });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        _ok = UnitText.Btn("Import", () =>
        {
            Update(); // the date box commits typed text only when it loses focus: check what is typed now
            if (!_ok.IsEnabled) return;
            Chosen = Wanted(); DialogResult = true;
        });
        _ok.IsDefault = true;
        var cancel = UnitText.Btn("Cancel", () => DialogResult = false);
        cancel.IsCancel = true;
        buttons.Children.Add(_ok); buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        _date.SelectedDateChanged += (_, _) => Update();
        _hour.SelectionChanged += (_, _) => Update();
        _now.Checked += (_, _) => Update();
        _now.Unchecked += (_, _) => Update();
        Update();
    }

    private DateTime Wanted()
    {
        if (_now.IsChecked == true) return DateTime.UtcNow;
        var d = DateTime.TryParse(_date.Text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var typed) ? typed.Date
            : (_date.SelectedDate ?? DateTime.UtcNow).Date;
        return DateTime.SpecifyKind(d.AddHours(Math.Max(0, _hour.SelectedIndex)), DateTimeKind.Utc);
    }

    private void Update()
    {
        _date.IsEnabled = _hour.IsEnabled = _now.IsChecked != true;
        try
        {
            var f = GfsSource.Choose(Wanted(), DateTime.UtcNow);
            _source.Text = "Source: GFS " + f.Describe() + ".";
            _source.Foreground = Brushes.Black;
            _ok.IsEnabled = true;
        }
        catch (ArgumentOutOfRangeException ex)
        {
            _source.Text = ex.Message.Split(" (Parameter")[0];
            _source.Foreground = Brushes.Firebrick;
            _ok.IsEnabled = false;
        }
    }
}
