using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TerrainTool.Core.Campaign;

namespace CampaignEditor;

/// <summary>
/// Campaign trigger files (SaveN.tri): checks them the way BMS 4.38 reads them (TriggerCheck) and shows the problems next to
/// the text. Read only: the file is opened in Notepad to change it.
/// </summary>
public sealed class TriggersWindow : Window
{
    private readonly CampaignWorkspace _ws;
    private readonly CampaignDoc? _doc;
    private readonly ComboBox _files = new() { MinWidth = 260, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ListView _issues = new() { Height = 260 };
    private readonly TextBox _text = new()
    {
        IsReadOnly = true, IsInactiveSelectionHighlightEnabled = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray };
    private string[] _lines = Array.Empty<string>();

    public TriggersWindow(CampaignWorkspace ws, CampaignDoc? doc)
    {
        _ws = ws; _doc = doc;
        Title = "Campaign triggers (.tri) – " + ws.Name;
        Width = 1100; Height = 850;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // the .tri files the campaign reads: the saved copy first, then the originals (same order as the other campaign files)
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in ws.SearchDirs())
            if (Directory.Exists(d))
                foreach (var f in Directory.EnumerateFiles(d, "*.tri").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    found.TryAdd(Path.GetFileName(f), f);
        foreach (var f in found.Values) _files.Items.Add(new ComboBoxItem { Content = Path.GetFileName(f), Tag = f, ToolTip = f });
        string want = doc != null ? (doc.Scenario.Length > 0 ? doc.Scenario : Path.GetFileNameWithoutExtension(doc.Path)) + ".tri" : "";
        _files.SelectedItem = _files.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string)i.Content, want, StringComparison.OrdinalIgnoreCase))
                              ?? _files.Items.OfType<ComboBoxItem>().FirstOrDefault();
        _files.SelectionChanged += (_, _) => Run();

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        top.Children.Add(new TextBlock { Text = "File ", VerticalAlignment = VerticalAlignment.Center });
        top.Children.Add(_files);
        top.Children.Add(UnitText.Btn("Check again", Run, "Reads the file again (after you changed it)"));
        top.Children.Add(UnitText.Btn("Open in Notepad", OpenNotepad, "Opens the file to change it. A file inside BMS is BMS's own: copy it to the campaign work folder first if you don't want to change BMS"));

        var view = new GridView();
        view.Columns.Add(new GridViewColumn { Header = "Level", Width = 70, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Level)) });
        view.Columns.Add(new GridViewColumn { Header = "Line", Width = 55, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Line)) });
        view.Columns.Add(new GridViewColumn { Header = "Problem", Width = 930, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Message)) });
        _issues.View = view;
        _issues.SelectionChanged += (_, _) => { if ((_issues.SelectedItem as ListViewItem)?.Content is Row r && r.LineNo > 0) GoTo(r.LineNo); };

        var bottom = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var close = UnitText.Btn("Close", Close);
        DockPanel.SetDock(close, Dock.Right); bottom.Children.Add(close);
        bottom.Children.Add(_status);

        var root = new DockPanel { Margin = new Thickness(10) };
        DockPanel.SetDock(top, Dock.Top); root.Children.Add(top);
        DockPanel.SetDock(_issues, Dock.Top); root.Children.Add(_issues);
        DockPanel.SetDock(bottom, Dock.Bottom); root.Children.Add(bottom);
        root.Children.Add(new Border { Child = _text, Margin = new Thickness(0, 8, 0, 0), BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) });
        Content = root;
        Run();
    }

    private string? Current => (_files.SelectedItem as ComboBoxItem)?.Tag as string;

    private sealed class Row
    {
        public string Level { get; init; } = "";
        public string Line { get; init; } = "";
        public int LineNo { get; init; }
        public string Message { get; init; } = "";
    }

    private void Run()
    {
        _issues.Items.Clear();
        string? f = Current;
        if (f == null) { _text.Text = ""; _status.Text = "No .tri file in the campaign folders (" + string.Join(", ", _ws.SearchDirs()) + ")."; return; }
        string txt;
        try { txt = File.ReadAllText(f); }
        catch (IOException ex) { _status.Text = ex.Message; return; }
        _lines = txt.Replace("\r\n", "\n").Split('\n');
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < _lines.Length; i++) sb.Append((i + 1).ToString().PadLeft(4)).Append("  ").Append(_lines[i]).Append('\n');
        _text.Text = sb.ToString();
        var ctx = _doc != null && _doc.Objectives.Count > 0 ? TriContext.From(_doc) : null;
        var list = TriggerCheck.Check(txt, ctx);
        foreach (var i in list.OrderBy(i => i.Level).ThenBy(i => i.Line))   // errors and warnings first, the notes after
        {
            var row = new Row { Level = i.Level.ToString(), Line = i.Line > 0 ? i.Line.ToString() : "", LineNo = i.Line, Message = i.Message };
            _issues.Items.Add(new ListViewItem
            {
                Content = row, DataContext = row,
                Foreground = i.Level switch { IssueLevel.Error => Brushes.Firebrick, IssueLevel.Warning => Brushes.DarkOrange, _ => Brushes.DimGray },
            });
        }
        int e = list.Count(i => i.Level == IssueLevel.Error), w = list.Count(i => i.Level == IssueLevel.Warning), n = list.Count - e - w;
        _status.Text = $"{f}: {e} errors (BMS can stop or crash), {w} warnings (lines that are ignored, or tests always true / false), {n} notes." +
                       (ctx != null ? $" Objectives, units and teams checked against {Path.GetFileName(_doc!.Path)}." : " Open a campaign file to check objectives, units and teams too.");
    }

    private void GoTo(int line)
    {
        int start = 0;
        for (int i = 0; i < line - 1 && i < _lines.Length; i++) start += 6 + _lines[i].Length + 1;
        int len = line - 1 < _lines.Length ? 6 + _lines[line - 1].Length : 0;
        _text.Focus();
        _text.Select(start, len);
        _text.ScrollToLine(Math.Max(0, _lines.Length - 1));   // to the end first, so that scrolling back up puts the line near the top
        _text.ScrollToLine(Math.Max(0, line - 4));
        _issues.Focus();
    }

    private void OpenNotepad()
    {
        if (Current is { } f) try { Process.Start(new ProcessStartInfo("notepad.exe", "\"" + f + "\"") { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(this, ex.Message, Title); }
    }
}
