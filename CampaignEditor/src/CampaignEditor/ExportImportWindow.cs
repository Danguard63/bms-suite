using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using TerrainTool.Core.Campaign;

namespace CampaignEditor;

/// <summary>
/// Export the objectives or the units of the open file to XML or CSV (CampaignExport), and import a changed file back
/// (CampaignImport): by Id, only the editable fields, preview first, one undo for everything.
/// </summary>
public sealed class ExportImportWindow : Window
{
    /// <summary>Undo and summary, after Apply.</summary>
    public event Action<Action, string>? Applied;

    public ExportImportWindow(CampaignDoc d, CampaignDb db, bool autoLines, string folder)
    {
        Title = "Export / import – " + System.IO.Path.GetFileName(d.Path);
        Width = 720; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        var root = new StackPanel { Margin = new Thickness(12) };
        TextBlock Txt(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2), Foreground = Brushes.Gray };
        root.Children.Add(Txt("Export the objectives or the units to a file for a spreadsheet or another tool. Import the file back to change values: rows are matched by Id, only the editable fields change, nothing is added or removed."));

        var what = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 4) };
        var objR = new RadioButton { Content = "Objectives", Margin = new Thickness(0, 0, 14, 0) };
        var unitR = new RadioButton { Content = "Units", IsChecked = true, Margin = new Thickness(0, 0, 30, 0) };
        var xmlR = new RadioButton { Content = "XML", GroupName = "fmt", Margin = new Thickness(0, 0, 14, 0) };
        var csvR = new RadioButton { Content = "CSV (spreadsheet)", GroupName = "fmt", IsChecked = true };
        what.Children.Add(objR); what.Children.Add(unitR); what.Children.Add(xmlR); what.Children.Add(csvR);
        root.Children.Add(what);
        var editable = Txt("");
        root.Children.Add(editable);

        ExportTable Table() => objR.IsChecked == true ? ExportTable.Objectives : ExportTable.Units;
        void ShowEditable()
        {
            var t = Table();
            editable.Text = "Editable on import: " + string.Join(", ", CampaignExport.Editable(t))
                + (t == ExportTable.Units ? " (Owner, X, Y: brigades, battalions, task forces; Orders, Division, AssignedObjective: brigades and battalions; Supply, Fatigue, Morale: battalions)"
                   : d.CanEditObjectives ? (autoLines ? " – Line is left out while Auto front lines is ticked" : "") : " – this file takes its objectives from the scenario: only Owner can change");
        }
        objR.Checked += (_, _) => ShowEditable(); unitR.Checked += (_, _) => ShowEditable();
        ShowEditable();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 4) };
        var exportB = new Button { Content = "Export…", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 10, 0) };
        var importB = new Button { Content = "Import…", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(0, 0, 10, 0) };
        var folderB = new Button { Content = "Open folder", Padding = new Thickness(14, 3, 14, 3), ToolTip = folder };
        buttons.Children.Add(exportB); buttons.Children.Add(importB); buttons.Children.Add(folderB);
        folderB.Click += (_, _) =>
        {
            Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
        };
        root.Children.Add(buttons);
        root.Children.Add(Txt("Files of this theater: " + folder));

        root.Children.Add(new TextBlock { Text = "Preview", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
        var preview = new TextBox { IsReadOnly = true, Height = 220, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new FontFamily("Consolas") };
        root.Children.Add(preview);
        root.Children.Add(Txt("Nothing is written until you save the file; Undo puts every value back."));

        var ok = new Button { Content = "Apply", Padding = new Thickness(14, 3, 14, 3), IsDefault = true, IsEnabled = false, Margin = new Thickness(8, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        var close = new Button { Content = "Close", Padding = new Thickness(14, 3, 14, 3), IsCancel = true };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(close); bottom.Children.Add(ok);
        root.Children.Add(bottom);

        ImportPlan? plan = null;
        exportB.Click += (_, _) =>
        {
            var t = Table(); bool xml = xmlR.IsChecked == true;
            var dlg = new SaveFileDialog
            {
                FileName = $"{System.IO.Path.GetFileNameWithoutExtension(d.Path)}_{t.ToString().ToLowerInvariant()}.{(xml ? "xml" : "csv")}",
                Filter = xml ? "XML file|*.xml" : "CSV file|*.csv",
                InitialDirectory = Directory.CreateDirectory(folder).FullName,
            };
            if (dlg.ShowDialog(this) != true) return;
            try
            {
                CampaignExport.Write(dlg.FileName, d, db, t, xml ? ExportFormat.Xml : ExportFormat.Csv);
                preview.Text = $"Exported {CampaignExport.Rows(d, null, t).Count} {t.ToString().ToLowerInvariant()} to {dlg.FileName}";
            }
            catch (Exception ex) { preview.Text = "Not exported: " + ex.Message; }
        };
        importB.Click += (_, _) =>
        {
            var dlg = new OpenFileDialog { Filter = "Campaign Editor export (*.xml;*.csv)|*.xml;*.csv", InitialDirectory = Directory.CreateDirectory(folder).FullName };
            if (dlg.ShowDialog(this) != true) return;
            plan = null; ok.IsEnabled = false;
            try
            {
                plan = CampaignImport.Plan(d, Table(), dlg.FileName, autoLines);
                preview.Text = System.IO.Path.GetFileName(dlg.FileName) + Environment.NewLine + string.Join(Environment.NewLine, plan.Summary());
                ok.IsEnabled = plan.Changes.Count > 0;
            }
            catch (Exception ex) when (ex is System.IO.IOException or System.IO.InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException)
            { preview.Text = "Not imported: " + ex.Message; }
        };
        ok.Click += (_, _) =>
        {
            if (plan == null || plan.Changes.Count == 0) return;
            var undo = CampaignImport.Apply(d, plan);
            Applied?.Invoke(undo, $"Import: {plan.Changes.Count} value(s) changed");
            Close();
        };
        Content = root;
    }
}
