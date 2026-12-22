using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using TerrainTool.Core.Editor;
using TerrainTool.Core.Project;

namespace TerrainTool.Core.Theater;

/// <summary>
/// airbase_targets.csv from the project's airbase list (airbases.csv, tab 2 of Terrain Tool): each old airbase is paired by name
/// with a listed one and gets the OpenStreetMap runway found around its REAL coordinates. Unlike 'Real runways from
/// OpenStreetMap', which looks around the old position, this works however far the old add-on is shifted.
/// </summary>
public static class AirbaseTargets
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    public const string Header = "CampId;Name;Icao;Airport;LeLat;LeLon;HeLat;HeLon;Note";
    /// <summary>Start of the note of the rows written here (not "OSM", whose rows the old-position search does again).</summary>
    public const string NotePrefix = "Airbase list: OSM runway";

    public sealed record OldAirbase(int CampId, string Name, double NorthFt, double EastFt, double RunwayFt);
    public sealed record Row(int CampId, string Name, Airbase Real, OsmRunways.OsmRunway Runway);

    /// <summary>Where a row's runway comes from, as shown in the windows.</summary>
    public static string SourceLabel(string note, string icao) =>
        note.StartsWith("OSM", StringComparison.OrdinalIgnoreCase) || note.StartsWith(NotePrefix, StringComparison.OrdinalIgnoreCase) ? "OpenStreetMap"
        : "OurAirports" + (icao.Trim().Length > 0 ? " " + icao.Trim() : "");

    /// <summary>Objectives of the old add-on whose layout has a runway of at least 2500 ft. Doesn't need Run Objects.</summary>
    public static List<OldAirbase> OldAirbases(TheaterProject p)
    {
        var res = new List<OldAirbase>();
        string camp = Path.Combine(p.OldTheaterFolder, "Campaign", "CampObjData.XML");
        string layouts = Path.Combine(p.OldTheaterFolder, "Terrdata", "Objects", "ObjectiveRelatedData");
        if (!File.Exists(camp) || !Directory.Exists(layouts)) return res;
        var length = new Dictionary<int, double>();
        foreach (Match m in Regex.Matches(File.ReadAllText(camp), @"<CampObj CampId=""(\d+)"">(.*?)</CampObj>", RegexOptions.Singleline))
        {
            string G(string t) { var x = Regex.Match(m.Groups[2].Value, $"<{t}>(.*?)</{t}>", RegexOptions.Singleline); return x.Success ? x.Groups[1].Value.Trim() : ""; }
            if (!int.TryParse(G("OcdIndex"), NumberStyles.Integer, Ci, out int ocd)
                || !double.TryParse(G("PositionX"), NumberStyles.Float, Ci, out double n) || !double.TryParse(G("PositionY"), NumberStyles.Float, Ci, out double e)) continue;
            if (!length.TryGetValue(ocd, out double len))
            {
                string dir = Path.Combine(layouts, $"OCD_{ocd:00000}");
                length[ocd] = len = Directory.Exists(dir) ? Dds.ObjectsJob.LayoutRunways(dir).Select(r => r.Len).DefaultIfEmpty(0).Max() : 0;
            }
            if (len >= 2500) res.Add(new OldAirbase(int.Parse(m.Groups[1].Value, Ci), WebUtility.HtmlDecode(G("CampName")), n, e, len));
        }
        return res.OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // words that say "this is an airport", not which one
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "air", "base", "airbase", "airport", "airfield", "airstrip", "airstation", "strip", "field", "aerodrome", "ab", "afb", "as", "ap", "aeropuerto", "aeroport",
        "international", "intl", "int", "domestic", "regional", "municipal", "civil", "military", "mil", "army", "naval", "navy", "force", "station",
        "al", "el", "the", "of", "de", "del", "da", "di", "la", "le",
    };

    private static List<string> Words(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Generic.Contains(w)).Distinct().ToList();
    }

    /// <summary>Same word, or one letter apart (Salim/Salem, Basrah/Basra) in words of 5 letters or more.</summary>
    private static bool Same(string a, string b)
    {
        if (a == b) return true;
        if (Math.Min(a.Length, b.Length) < 5 || Math.Abs(a.Length - b.Length) > 1 || a.Any(char.IsDigit) || b.Any(char.IsDigit)) return false;
        int i = 0; while (i < a.Length && i < b.Length && a[i] == b[i]) i++;
        return a.Length == b.Length ? a[(i + 1)..] == b[(i + 1)..] : a.Length > b.Length ? a[(i + 1)..] == b[i..] : a[i..] == b[(i + 1)..];
    }

    private static double Score(List<string> a, List<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0;
        double common = a.Where(x => b.Any(y => Same(x, y))).Sum(x => x.Length) + b.Where(y => a.Any(x => Same(x, y))).Sum(y => y.Length);
        return common / (a.Sum(x => x.Length) + b.Sum(y => y.Length));
    }

    /// <summary>
    /// Old airbase → listed airbase by name, one to one, best names first. Only listed airbases with real coordinates; a weak
    /// name or two equally good candidates give nothing: a wrong pair bends the fit, an empty one is filled in by hand.
    /// </summary>
    public static Dictionary<int, Airbase> Match(IEnumerable<OldAirbase> old, IEnumerable<Airbase> real)
    {
        var O = old.Select(o => (o.CampId, W: Words(o.Name))).ToList();
        var R = real.Where(r => r.HasReal).Select(r => (A: r, W: Words(r.Name))).ToList();
        var pairs = (from o in O from r in R let s = Score(o.W, r.W) where s >= 0.6 select (o.CampId, r.A, S: s)).ToList();
        var res = new Dictionary<int, Airbase>();
        var used = new HashSet<Airbase>();
        foreach (var q in pairs.OrderByDescending(q => q.S))
        {
            if (res.ContainsKey(q.CampId) || used.Contains(q.A)) continue;
            bool tie = pairs.Any(t => t.S > q.S - 0.01 && ((t.CampId == q.CampId && t.A != q.A && !used.Contains(t.A)) || (t.A == q.A && t.CampId != q.CampId && !res.ContainsKey(t.CampId))));
            if (tie) continue;
            res[q.CampId] = q.A; used.Add(q.A);
        }
        return res;
    }

    /// <summary>
    /// Writes the rows into airbase_targets.csv (created when missing, the previous one kept as .bak). Rows written by hand or
    /// from OurAirports stay; those of an OpenStreetMap search for the same airbases are replaced.
    /// </summary>
    public static (int Added, int Kept) Write(string csv, IReadOnlyCollection<Row> rows)
    {
        var lines = File.Exists(csv) ? File.ReadAllLines(csv).Where(l => l.Trim().Length > 0).ToList() : new List<string>();
        if (lines.Count == 0) lines.Add(Header);
        var head = lines[0].TrimStart('\uFEFF').Split(';').Select(h => h.Trim().ToLowerInvariant()).ToList();
        int cId = head.IndexOf("campid"), cNote = head.IndexOf("note");
        if (cId < 0 || new[] { "lelat", "lelon", "helat", "helon" }.Any(h => !head.Contains(h)))
            throw new InvalidDataException("airbase_targets.csv: CampId/LeLat/LeLon/HeLat/HeLon columns missing");
        int Id(string l) { var f = l.Split(';'); return f.Length > cId && int.TryParse(f[cId], NumberStyles.Integer, Ci, out int i) ? i : -1; }
        bool Redo(string l) { var f = l.Split(';'); return cNote >= 0 && f.Length > cNote && (OsmRunways.IsRedoneNote(f[cNote]) || f[cNote].StartsWith(NotePrefix, StringComparison.OrdinalIgnoreCase)); }
        var ids = rows.Select(r => r.CampId).ToHashSet();
        var stay = lines.Skip(1).Where(l => !(ids.Contains(Id(l)) && Redo(l))).ToList();
        var have = stay.Select(Id).ToHashSet();
        var add = rows.Where(r => !have.Contains(r.CampId)).ToList();
        if (add.Count == 0) return (0, rows.Count);
        static string T(string s) => s.Replace(';', ',').ReplaceLineEndings(" ");
        string Line(Row r)
        {
            string D(double v) => v.ToString("0.000000", Ci);
            var v = new Dictionary<string, string>
            {
                ["campid"] = r.CampId.ToString(Ci), ["name"] = T(r.Name), ["icao"] = T(r.Real.Icao), ["airport"] = T(r.Real.Name),
                ["lelat"] = D(r.Runway.LeLat), ["lelon"] = D(r.Runway.LeLon), ["helat"] = D(r.Runway.HeLat), ["helon"] = D(r.Runway.HeLon),
                ["note"] = $"{NotePrefix} {T(r.Runway.Ref)} {r.Runway.LengthM.ToString("0", Ci)} m",
            };
            return string.Join(";", head.Select(h => v.GetValueOrDefault(h, "")));
        }
        if (File.Exists(csv)) File.Copy(csv, csv + ".bak", true);
        File.WriteAllLines(csv, new[] { lines[0].TrimStart('\uFEFF') }.Concat(stay).Concat(add.Select(Line)), new UTF8Encoding(false));
        return (add.Count, rows.Count - add.Count);
    }
}
