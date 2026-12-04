using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace TerrainTool.Core.Campaign;

public enum ExportTable { Objectives, Units }
public enum ExportFormat { Xml, Csv }

/// <summary>
/// The objectives or the units of a campaign / TE file as a table (one row per objective or unit, one column per field),
/// written as XML or CSV for a spreadsheet or another tool. CampaignImport reads it back and changes, by Id, only the
/// Editable columns.
/// </summary>
public static class CampaignExport
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    private static readonly string[] ObjCols =
        { "Id", "CampId", "Type", "TypeName", "Name", "X", "Y", "Parent", "Links", "Owner", "FirstOwner", "Priority", "Line" };
    private static readonly string[] UnitCols =
        { "Id", "Kind", "Type", "TypeName", "NameId", "Parent", "Elements", "Squadron", "Airbase", "Mission",
          "Owner", "X", "Y", "Orders", "OrdersName", "Division", "AssignedObjective", "Supply", "Fatigue", "Morale" };
    private static readonly HashSet<string> ObjEdit = new() { "Owner", "FirstOwner", "Priority", "Line" };
    private static readonly HashSet<string> UnitEdit = new() { "Owner", "X", "Y", "Orders", "Division", "AssignedObjective", "Supply", "Fatigue", "Morale" };

    public static IReadOnlyList<string> Columns(ExportTable t) => t == ExportTable.Objectives ? ObjCols : UnitCols;
    public static IReadOnlySet<string> Editable(ExportTable t) => t == ExportTable.Objectives ? ObjEdit : UnitEdit;

    internal static string Id(VuId id) => id.IsNull ? "" : id.ToString();
    private static string N(long v) => v.ToString(Ci);

    public static List<Dictionary<string, string>> Rows(CampaignDoc d, CampaignDb? db, ExportTable t)
    {
        var rows = new List<Dictionary<string, string>>();
        if (t == ExportTable.Objectives)
            foreach (var o in d.Objectives)
                rows.Add(new()
                {
                    ["Id"] = Id(o.Id), ["CampId"] = N(o.CampId), ["Type"] = N(o.Type - 100),
                    ["TypeName"] = db == null ? "" : CampaignValidator.TypeName(db.ObjectiveType(o.Type)), ["Name"] = o.Name,
                    ["X"] = N(o.X), ["Y"] = N(o.Y), ["Parent"] = Id(o.Parent), ["Links"] = string.Join(" ", o.Links.Select(l => Id(l.To))),
                    ["Owner"] = N(o.Owner), ["FirstOwner"] = N(o.FirstOwner), ["Priority"] = N(o.Priority), ["Line"] = N(o.Line),
                });
        else
            foreach (var u in d.Units?.Units ?? new List<CampUnit>())
            {
                bool ground = u.IsGround, bn = u.Kind == UnitKind.Battalion;
                rows.Add(new()
                {
                    ["Id"] = Id(u.Id), ["Kind"] = u.Kind.ToString(), ["Type"] = N(u.Type - 100), ["TypeName"] = db?.UnitTypeName(u.Type) ?? "",
                    ["NameId"] = N(u.NameId), ["Parent"] = Id(u.Parent), ["Elements"] = string.Join(" ", u.Elements.Select(Id)),
                    ["Squadron"] = Id(u.Squadron), ["Airbase"] = Id(u.Airbase), ["Mission"] = u.Kind == UnitKind.Flight ? u.MissionName : "",
                    ["Owner"] = N(u.Owner), ["X"] = N(u.X), ["Y"] = N(u.Y),
                    ["Orders"] = ground ? N(u.Orders) : "", ["OrdersName"] = ground ? CampUnit.OrdersName(u.Orders) : "", ["Division"] = ground ? N(u.Division) : "",
                    ["AssignedObjective"] = ground ? Id(u.AssignedObj) : "",
                    ["Supply"] = bn ? N(u.Supply) : "", ["Fatigue"] = bn ? N(u.Fatigue) : "", ["Morale"] = bn ? N(u.Morale) : "",
                });
            }
        return rows;
    }

    public static void Write(string path, CampaignDoc d, CampaignDb db, ExportTable t, ExportFormat f)
    {
        var cols = Columns(t);
        var rows = Rows(d, db, t);
        if (f == ExportFormat.Xml)
        {
            string row = t == ExportTable.Objectives ? "Objective" : "Unit";
            var root = new XElement(t.ToString(), new XAttribute("file", Path.GetFileName(d.Path)), new XAttribute("version", d.Version),
                rows.Select(r => new XElement(row, cols.Select(c => new XElement(c, r[c])))));
            var doc = new XDocument(new XComment(" BMS Suite Campaign Editor export. Import changes, by Id, only: " + string.Join(", ", Editable(t)) + " "), root);
            using var w = new StreamWriter(path, false, new UTF8Encoding(false));
            doc.Save(w);
        }
        else
        {
            // The list separator of the system (';' in Italy, Germany, ...), so Excel opens the file in columns with a double click
            string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator == ";" ? ";" : ",";
            var sb = new StringBuilder();
            sb.Append(string.Join(sep, cols)).Append("\r\n");
            foreach (var r in rows) sb.Append(string.Join(sep, cols.Select(c => Csv(r[c])))).Append("\r\n");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }
    }

    private static string Csv(string v) =>
        v.IndexOfAny(new[] { ',', ';', '"', '\r', '\n' }) < 0 ? v : "\"" + v.Replace("\"", "\"\"") + "\"";
}
