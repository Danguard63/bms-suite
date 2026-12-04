using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace TerrainTool.Core.Campaign;

/// <summary>One value an import changes: the objective or unit (Id), the column, the value now and the new one.</summary>
public sealed record ImportChange(VuId Id, string Field, string Old, string New);

/// <summary>What an import would change, and what it leaves out (with the reason).</summary>
public sealed class ImportPlan
{
    public ExportTable Table;
    public List<ImportChange> Changes = new();
    public List<string> Skipped = new();

    public List<string> Summary()
    {
        var res = new List<string>();
        if (Changes.Count == 0) res.Add("No changes.");
        else
        {
            res.Add($"{Changes.Count} change(s):");
            foreach (var g in Changes.GroupBy(c => c.Field)) res.Add($"  {g.Key}: {g.Count()}");
            res.Add("");
            foreach (var c in Changes.Take(20)) res.Add($"{c.Id} {c.Field}: {c.Old} → {c.New}");
            if (Changes.Count > 20) res.Add($"… and {Changes.Count - 20} more");
        }
        if (Skipped.Count > 0)
        {
            res.Add("");
            res.Add($"Left out ({Skipped.Count}):");
            res.AddRange(Skipped.Select(s => "  " + s));
        }
        return res;
    }
}

/// <summary>
/// Reads back a file written by CampaignExport (XML, or CSV with ',' or ';') and changes, by Id, only the Editable
/// columns, through the setters the Campaign Editor uses. Rows that are new or missing are not added or removed.
/// </summary>
public static class CampaignImport
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    public static (ExportTable Table, List<Dictionary<string, string>> Rows) Read(string path)
    {
        if (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
        {
            var root = XDocument.Load(path).Root ?? throw new InvalidDataException("Empty XML file");
            var table = root.Name.LocalName switch
            {
                "Objectives" => ExportTable.Objectives,
                "Units" => ExportTable.Units,
                _ => throw new InvalidDataException($"Not a Campaign Editor export: the XML root is <{root.Name.LocalName}>, not <Objectives> or <Units>"),
            };
            var rows = root.Elements().Select(e => e.Elements().GroupBy(c => c.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value)).ToList();
            return (table, rows);
        }
        var lines = ParseCsv(File.ReadAllText(path, Encoding.UTF8));
        if (lines.Count == 0) throw new InvalidDataException("Empty CSV file");
        var head = lines[0].Select(h => h.Trim()).ToList();
        var t = head.Contains("Kind") ? ExportTable.Units
              : head.Contains("Priority") ? ExportTable.Objectives
              : throw new InvalidDataException("Not a Campaign Editor export: the CSV header has neither 'Kind' (units) nor 'Priority' (objectives)");
        var res = new List<Dictionary<string, string>>();
        foreach (var l in lines.Skip(1))
        {
            if (l.All(string.IsNullOrWhiteSpace)) continue;
            var r = new Dictionary<string, string>();
            for (int i = 0; i < head.Count; i++) r[head[i]] = i < l.Count ? l[i] : "";
            res.Add(r);
        }
        return (t, res);
    }

    /// <summary>CSV (RFC 4180) with ',' or ';' as separator: the one in the header line.</summary>
    private static List<List<string>> ParseCsv(string text)
    {
        text = text.TrimStart('﻿');
        int nl = text.IndexOf('\n');
        string first = nl < 0 ? text : text[..nl];
        char sep = first.Contains(';') && !first.Contains(',') ? ';' : ',';
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == sep) { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\r') { }
            else if (c == '\n') { row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new List<string>(); }
            else cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    private static bool TryId(string s, out VuId id)
    {
        id = default;
        var p = s.Trim().Split(':');
        if (p.Length != 2 || !uint.TryParse(p[0], NumberStyles.Integer, Ci, out var cr) || !uint.TryParse(p[1], NumberStyles.Integer, Ci, out var num)) return false;
        id = new VuId(num, cr);
        return true;
    }

    private static bool IsTeam(CampaignDoc d, long t) => t >= 0 && (d.Teams != null ? t < d.Teams.Teams.Count : t < 8);

    public static ImportPlan Plan(CampaignDoc d, ExportTable expected, string path, bool autoLines = false)
    {
        var (table, rows) = Read(path);
        if (table != expected)
            throw new InvalidDataException(table == ExportTable.Units ? "This is a units file, not an objectives file" : "This is an objectives file, not a units file");
        var plan = new ImportPlan { Table = table };
        var current = CampaignExport.Rows(d, null, table).ToDictionary(r => r["Id"]);
        var editable = CampaignExport.Editable(table);
        var seen = new HashSet<string>();
        foreach (var r in rows)
        {
            string ids = r.GetValueOrDefault("Id", "").Trim();
            if (!TryId(ids, out var id) || !current.TryGetValue(id.ToString(), out var now)) { plan.Skipped.Add($"unknown Id {ids}"); continue; }
            seen.Add(id.ToString());
            var obj = table == ExportTable.Objectives ? d.Obj(id) : null;
            var unit = table == ExportTable.Units ? d.Unit(id) : null;
            foreach (var field in CampaignExport.Columns(table).Where(editable.Contains))
            {
                string v = r.GetValueOrDefault(field, "").Trim();
                if (v.Length == 0 || v == now[field]) continue;
                string? why = obj != null ? CheckObjective(d, field, v, out string norm) : CheckUnit(d, unit!, field, v, out norm);
                if (why == null && obj != null && field == "Line" && autoLines)
                    why = "the front lines are recomputed by Auto front lines (untick it to set them by hand)";
                if (why != null) { plan.Skipped.Add($"{id} {field}: {why}"); continue; }
                if (norm != now[field]) plan.Changes.Add(new ImportChange(id, field, now[field], norm));
            }
        }
        int missing = current.Keys.Count(k => !seen.Contains(k));
        if (missing > 0) plan.Skipped.Add($"{missing} {(table == ExportTable.Objectives ? "objectives" : "units")} of the campaign are not in the file (left as they are)");
        return plan;
    }

    private static string? Number(string field, string v, long min, long max, out long n, out string norm)
    {
        norm = v;
        if (!long.TryParse(v, NumberStyles.Integer, Ci, out n) || n < min || n > max) return $"'{v}' is not a number between {min} and {max}";
        norm = n.ToString(Ci);
        return null;
    }

    private static string? CheckObjective(CampaignDoc d, string field, string v, out string norm)
    {
        norm = v;
        if (field != "Owner" && !d.CanEditObjectives) return "the objectives come from the scenario (only Owner can change)";
        switch (field)
        {
            case "Owner":
            case "FirstOwner":
                if (Number(field, v, 0, 255, out long t, out norm) is { } e) return e;
                return IsTeam(d, t) ? null : $"'{v}' is not a team";
            case "Priority": return Number(field, v, 0, 255, out _, out norm);
            case "Line": return Number(field, v, 0, 3, out _, out norm);
        }
        return "not editable";
    }

    private static string? CheckUnit(CampaignDoc d, CampUnit u, string field, string v, out string norm)
    {
        norm = v;
        bool place = u.Kind is UnitKind.Brigade or UnitKind.Battalion or UnitKind.TaskForce;
        bool ground = u.IsGround, bn = u.Kind == UnitKind.Battalion;
        bool ok = field switch
        {
            "Owner" or "X" or "Y" => place,
            "Orders" or "Division" or "AssignedObjective" => ground,
            _ => bn,
        };
        if (!ok) return $"not editable for a {u.Kind}";
        switch (field)
        {
            case "Owner":
                if (Number(field, v, 0, 255, out long t, out norm) is { } e) return e;
                return IsTeam(d, t) ? null : $"'{v}' is not a team";
            case "X":
            case "Y":
                int size = field == "X" ? d.TheaterSizeX : d.TheaterSizeY;
                if (Number(field, v, short.MinValue, short.MaxValue, out long p, out norm) is { } e2) return e2;
                return size <= 0 || (p >= 0 && p < size) ? null : $"'{v}' is outside the map";
            case "Orders": return Number(field, v, 0, 11, out _, out norm);
            case "Division": return Number(field, v, 0, short.MaxValue, out _, out norm);
            case "AssignedObjective":
                if (!TryId(v, out var oid)) return $"'{v}' is not an objective";
                norm = CampaignExport.Id(oid);
                return oid.IsNull || d.Obj(oid) != null ? null : $"'{v}' is not an objective";
            default: return Number(field, v, 0, 100, out _, out norm);
        }
    }

    /// <summary>Applies the plan's changes; returns the undo that puts every old value back.</summary>
    public static Action Apply(CampaignDoc d, ImportPlan p)
    {
        var undos = new List<Action>();
        foreach (var c in p.Changes)
        {
            if (p.Table == ExportTable.Objectives)
            {
                var o = d.Obj(c.Id)!;
                Action<string> set = c.Field switch
                {
                    "Owner" => s => d.SetOwner(o, byte.Parse(s, Ci)),
                    "FirstOwner" => s => d.SetFirstOwner(o, byte.Parse(s, Ci)),
                    "Priority" => s => { o.Priority = byte.Parse(s, Ci); d.Dirty = true; },
                    _ => s => d.SetLine(o, int.Parse(s, Ci)),
                };
                set(c.New); undos.Add(() => set(c.Old));
            }
            else
            {
                var u = d.Unit(c.Id)!; var uf = d.Units!;
                Action<string> set = c.Field switch
                {
                    "Owner" => s => uf.SetOwner(u, byte.Parse(s, Ci)),
                    "X" => s => uf.SetPosition(u, int.Parse(s, Ci), u.Y),
                    "Y" => s => uf.SetPosition(u, u.X, int.Parse(s, Ci)),
                    "Orders" => s => uf.SetOrders(u, byte.Parse(s, Ci)),
                    "Division" => s => uf.SetDivision(u, short.Parse(s, Ci)),
                    "AssignedObjective" => s => uf.SetAssignedObjective(u, s.Length == 0 ? default : (TryId(s, out var id) ? id : default)),
                    "Supply" => s => uf.SetState(u, byte.Parse(s, Ci), u.Fatigue, u.Morale),
                    "Fatigue" => s => uf.SetState(u, u.Supply, byte.Parse(s, Ci), u.Morale),
                    _ => s => uf.SetState(u, u.Supply, u.Fatigue, byte.Parse(s, Ci)),
                };
                if (c.Field == "AssignedObjective")
                {
                    var (dx, dy) = uf.Dest(u);
                    if (TryId(c.New, out var oid) && d.Obj(oid) is { } o) uf.SetDest(u, o.X + 1, o.Y + 1);
                    undos.Add(() => uf.SetDest(u, dx, dy));
                }
                set(c.New); undos.Add(() => set(c.Old));
            }
        }
        d.Dirty = true;
        return () => { for (int i = undos.Count - 1; i >= 0; i--) undos[i](); d.Dirty = true; };
    }
}
