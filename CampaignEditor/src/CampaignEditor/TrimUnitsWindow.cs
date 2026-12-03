using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TerrainTool.Core.Campaign;

namespace CampaignEditor;

/// <summary>
/// Trim the ground units of a campaign by a percentage, balanced per team, per unit type and over the map (UnitTrim):
/// whole brigades with their battalions, or battalions inside the brigades. Preview first; one undo for everything.
/// </summary>
public sealed class TrimUnitsWindow : Window
{
    /// <summary>Undo and summary, after Apply.</summary>
    public event Action<Action, string>? Applied;

    public TrimUnitsWindow(CampaignDoc d, CampaignDb db)
    {
        Title = "Trim ground units – " + System.IO.Path.GetFileName(d.Path);
        Width = 720; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        var root = new StackPanel { Margin = new Thickness(12) };
        TextBlock Txt(string t, bool gray = false) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2), Foreground = gray ? Brushes.Gray : SystemColors.ControlTextBrush };
        root.Children.Add(Txt("Removes a share of the ground units, balanced: the same share of every brigade or battalion type of each team, spread over the map so no front or region is emptied. Squadrons and task forces are not touched.", true));

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 4) };
        var pct = new TextBox { Text = "30", Width = 44, VerticalContentAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = "Remove ", VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(pct);
        row.Children.Add(new TextBlock { Text = " %   of the ", VerticalAlignment = VerticalAlignment.Center });
        var brig = new RadioButton { Content = "brigades (each with its battalions)", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var batt = new RadioButton { Content = "battalions inside the brigades", VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(brig); row.Children.Add(batt);
        root.Children.Add(row);
        root.Children.Add(Txt("Brigades: the remaining brigades stay at full strength, the map has fewer of them. Battalions: every brigade stays in place, weaker (each keeps at least one battalion).", true));

        var teamsRow = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
        teamsRow.Children.Add(new TextBlock { Text = "Teams: ", VerticalAlignment = VerticalAlignment.Center });
        var teamBoxes = new List<(byte Team, CheckBox Box)>();
        foreach (byte t in d.Units?.Units.Where(u => u.IsGround).Select(u => u.Owner).Distinct().OrderBy(x => x) ?? Enumerable.Empty<byte>())
        {
            int n = d.Units!.Units.Count(u => u.IsGround && u.Owner == t);
            var cb = new CheckBox { Content = $"{CampaignValidator.TeamName(d, t)} ({n})", IsChecked = true, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            teamBoxes.Add((t, cb)); teamsRow.Children.Add(cb);
        }
        root.Children.Add(teamsRow);
        var indep = new CheckBox { Content = "Also the battalions outside any brigade (not air defense)", IsChecked = true, Margin = new Thickness(0, 4, 0, 2) };
        var ad = new CheckBox { Content = "Also the air defense battalions outside the brigades (SAM / AAA sites)", IsChecked = false, Margin = new Thickness(0, 2, 0, 2) };
        root.Children.Add(indep); root.Children.Add(ad);

        root.Children.Add(new TextBlock { Text = "Preview", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        var preview = new TextBox { IsReadOnly = true, Height = 170, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
        root.Children.Add(preview);
        root.Children.Add(Txt("Nothing is written until you save the file; Undo puts every unit back.", true));

        var ok = new Button { Content = "Apply", Padding = new Thickness(14, 3, 14, 3), IsDefault = true, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        TrimPlan? plan = null;
        void Update()
        {
            plan = null; ok.IsEnabled = false;
            if (!double.TryParse(pct.Text.Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) || v <= 0 || v >= 100)
            { preview.Text = "Percentage: a number between 1 and 99."; return; }
            var teams = teamBoxes.Where(t => t.Box.IsChecked == true).Select(t => t.Team).ToHashSet();
            if (teams.Count == 0) { preview.Text = "Choose at least one team."; return; }
            var o = new TrimOptions(v / 100, brig.IsChecked == true ? TrimMode.Brigades : TrimMode.Battalions, teams, indep.IsChecked == true, ad.IsChecked == true);
            plan = UnitTrim.Plan(d, db, o);
            var lines = new List<string>(plan.Lines);
            if (plan.KeptAsTargets > 0) lines.Add($"{plan.KeptAsTargets} unit(s) kept because a flight or package has them as target.");
            lines.Insert(0, plan.Remove.Count == 0 ? "Nothing to remove." : $"To remove: {plan.Brigades} brigades and {plan.Battalions} battalions in all.");
            preview.Text = string.Join(Environment.NewLine, lines);
            ok.IsEnabled = plan.Remove.Count > 0;
        }
        pct.TextChanged += (_, _) => Update();
        brig.Checked += (_, _) => Update(); batt.Checked += (_, _) => Update();
        indep.Click += (_, _) => Update(); ad.Click += (_, _) => Update();
        foreach (var (_, b) in teamBoxes) b.Click += (_, _) => Update();

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        bottom.Children.Add(cancel); bottom.Children.Add(ok);
        root.Children.Add(bottom);
        ok.Click += (_, _) =>
        {
            if (plan == null || plan.Remove.Count == 0) return;
            if (MessageBox.Show(this, $"Remove {plan.Brigades} brigades and {plan.Battalions} battalions?\n\nUndo puts them back; nothing is written until you save.", Title, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                var (undo, summary) = UnitTrim.Apply(d, plan);
                Applied?.Invoke(undo, summary);
                Close();
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        Content = root;
        Update();
    }
}
