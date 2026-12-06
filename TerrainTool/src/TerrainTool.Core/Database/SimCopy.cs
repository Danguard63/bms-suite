using System.Globalization;
using System.Text;
using TerrainTool.Core.Campaign;
using TerrainTool.Core.Sim;

namespace TerrainTool.Core.Database;

/// <summary>
/// The Sim files the copied records need (Database Interchange, "copy the Sim files"): weapon data (SWD WpnDatIdx → a line of
/// Misdata\MisTypes.lst or Bombdata\BombTypes.lst), radar data (RCD RadarDatIdx → Radar\RadTypes.lst) and flight models
/// (ACD AirframeDatIdx → Acdata\AcTypes.lst). Each number is the position of a name in that list (0 = the first name after
/// the count line); the file is &lt;folder&gt;\&lt;name&gt;.dat (.txtpb for flight models). The names are matched between the two
/// theaters' lists: the same file is reused, a missing one is copied and added at the end of the destination's list.
/// Flight models of aircraft flyable in BMS are never copied. When the destination uses BMS's own Data\Sim, it gets a Sim
/// folder of its own first (a copy of BMS's, simdatadir in its .tdf). Everything goes through the plan (backup, Restore).
/// </summary>
public static class SimCopy
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    private sealed class Kind
    {
        public string Folder = "", List = "", Ext = ".dat", What = "";
        public List<string> Src = new(), Dst = new();
        public bool Changed;
    }

    private static string? FindCI(string dir, string name)
    {
        if (!Directory.Exists(dir)) return null;
        string f = Path.Combine(dir, name);
        if (File.Exists(f)) return f;
        return Directory.EnumerateFiles(dir).FirstOrDefault(x => Path.GetFileName(x).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ReadList(string? f) =>
        f == null || !File.Exists(f) ? new() : File.ReadAllLines(f, Encoding.Latin1).Skip(1).Select(l => l.Trim()).ToList();

    private static bool SameFile(string a, string b)
    {
        var fa = new FileInfo(a); var fb = new FileInfo(b);
        return fa.Length == fb.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    /// <summary>
    /// The data files that sim records (SWD, RCD) of two theaters name. A record with the same values in both is not the same
    /// when its number in MisTypes.lst / BombTypes.lst / RadTypes.lst names another file, or a file of the same name with other
    /// contents: an add-on may fix a weapon in its .dat only (EF2000 DELTA's Brimstone I: AGM-114K.dat with the Maverick video,
    /// Display 1; BMS's has none, and the WPN page crashed drawing it).
    /// </summary>
    internal sealed class DataFiles
    {
        private readonly string _src, _dst;
        private readonly bool _sameSim;
        private readonly Dictionary<string, (List<string> Src, List<string> Dst)> _lists = new(StringComparer.OrdinalIgnoreCase);

        public DataFiles(BmsTheater src, BmsTheater dst)
        {
            _src = TheaterSim.SimDir(src);
            _dst = TheaterSim.HasOwnSim(dst) ? TheaterSim.SimDir(dst) : Path.Combine(dst.DataDir, "Sim");
            _sameSim = string.Equals(Path.GetFullPath(_src).TrimEnd('\\', '/'), Path.GetFullPath(_dst).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>False only when the two records name different data files (by name or by contents).</summary>
        public bool Same(string table, IEnumerable<(string Field, string Value)> src, IEnumerable<(string Field, string Value)> dst)
        {
            if (_sameSim) return true;
            int Int(IEnumerable<(string Field, string Value)> f, string fld) => f.FirstOrDefault(x => x.Field == fld).Value is { } v && int.TryParse(v.Trim(), NumberStyles.Integer, Ci, out int r) ? r : -1;
            string? folder = table switch { "SWD" => WeaponList(Int(src, "WpnClass")), "RCD" => "Radar", _ => null };
            string field = table == "SWD" ? "WpnDatIdx" : "RadarDatIdx";
            if (folder == null) return true;
            string list = folder switch { "Misdata" => "MisTypes.lst", "Bombdata" => "BombTypes.lst", _ => "RadTypes.lst" };
            if (!_lists.TryGetValue(folder, out var l))
                _lists[folder] = l = (ReadList(FindCI(Path.Combine(_src, folder), list)), ReadList(FindCI(Path.Combine(_dst, folder), list)));
            int si = Int(src, field), di = Int(dst, field);
            if (si < 0 || di < 0 || si >= l.Src.Count || di >= l.Dst.Count) return true;   // nothing to compare
            if (!l.Src[si].Equals(l.Dst[di], StringComparison.OrdinalIgnoreCase)) return false;
            string? a = FindCI(Path.Combine(_src, folder), l.Src[si] + ".dat"), b = FindCI(Path.Combine(_dst, folder), l.Dst[di] + ".dat");
            return a == null || b == null || SameFile(a, b);
        }
    }

    /// <summary>Weapon class (SWD WpnClass) → its data list: bombs and guided bombs in Bombdata, missiles, rockets, SAMs in Misdata.</summary>
    private static string? WeaponList(int cls) => cls switch { 2 or 9 => "Bombdata", 0 or 1 or 6 or 7 or 8 => "Misdata", _ => null };

    /// <summary>
    /// Without "copy the Sim files": the numbers the copied records keep (flight model, weapon data, radar data) are positions
    /// in the Sim lists, and the two theaters may have different lists (an add-on with a Sim of its own, such as an aircraft
    /// mod installed as a theater). Each name is looked up in the destination's list: the same position stays, another
    /// position is renumbered, a missing name blocks the install. A number past the end of the destination's list makes BMS
    /// read outside it when it loads the data at start (a crash at the title screen).
    /// </summary>
    public static void CheckNumbers(Interchange.Plan p)
    {
        string srcSim = TheaterSim.SimDir(p.Src), dstSim = TheaterSim.SimDir(p.Dst);
        if (string.Equals(Path.GetFullPath(srcSim).TrimEnd('\\', '/'), Path.GetFullPath(dstSim).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return;
        var kinds = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase)
        {
            ["Misdata"] = new() { Folder = "Misdata", List = "MisTypes.lst", What = "missile data" },
            ["Bombdata"] = new() { Folder = "Bombdata", List = "BombTypes.lst", What = "bomb data" },
            ["Radar"] = new() { Folder = "Radar", List = "RadTypes.lst", What = "radar data" },
            ["Acdata"] = new() { Folder = "Acdata", List = "AcTypes.lst", Ext = ".txtpb", What = "flight model" },
        };
        foreach (var k in kinds.Values)
        {
            k.Src = ReadList(FindCI(Path.Combine(srcSim, k.Folder), k.List));
            k.Dst = ReadList(FindCI(Path.Combine(dstSim, k.Folder), k.List));
        }
        var lines = new List<string>();
        bool missing = false;
        for (int i = 0; i < p.Records.Count; i++)
        {
            var (t, n, f) = p.Records[i];
            string? field = null; Kind? k = null;
            int Int(string fld) => f.FirstOrDefault(x => x.Field == fld).Value is { } v && int.TryParse(v.Trim(), NumberStyles.Integer, Ci, out int r) ? r : -1;
            string Name() => f.FirstOrDefault(x => x.Field is "Name" or "WpnName").Value?.Trim() ?? "";
            switch (t)
            {
                case "SWD": if (WeaponList(Int("WpnClass")) is { } wl) { k = kinds[wl]; field = "WpnDatIdx"; } break;
                case "RCD": k = kinds["Radar"]; field = "RadarDatIdx"; break;
                case "ACD": k = kinds["Acdata"]; field = "AirframeDatIdx"; break;
            }
            if (k == null || field == null) continue;
            int idx = Int(field);
            if (idx < 0) continue;
            string label = $"{t} {n}{(Name().Length > 0 ? $" '{Name()}'" : "")}";
            if (k.Src.Count == 0 || k.Dst.Count == 0) continue;   // a list that cannot be read: nothing to compare
            if (idx >= k.Src.Count)
            {
                if (idx >= k.Dst.Count) { p.Problems.Add($"{label}: {k.What} number {idx} is past the end of {k.List} in both theaters"); p.Blocking.Add($"{label}: {k.What} number {idx} is past the end of {p.Dst.Name}'s {k.List} ({k.Dst.Count} names): BMS would crash at start"); }
                continue;
            }
            string name = k.Src[idx];
            int j = k.Dst.FindIndex(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (j == idx) continue;
            if (j >= 0)
            {
                p.Records[i] = (t, n, DbOps.With(f, (field, j.ToString(Ci))));
                lines.Add($"  {label}: {k.What} '{name}' is number {idx} in {p.Src.Name}, {j} in {p.Dst.Name}: renumbered");
                continue;
            }
            missing = true;
            string where = idx < k.Dst.Count ? $"number {idx} there is '{k.Dst[idx]}'" : $"number {idx} is past the end of its list ({k.Dst.Count} names): BMS would crash at start";
            p.Problems.Add($"{label}: {k.What} '{name}' is not in {p.Dst.Name}'s {k.List} ({where})");
            p.Blocking.Add($"{label}: {k.What} '{name}' of {p.Src.Name} is not in {p.Dst.Name}'s Sim ({k.List}): tick \"Copy the Sim files they need\"");
        }
        if (lines.Count > 0 || missing)
            p.Report.Add($"Sim lists: {p.Src.Name} ({srcSim}) and {p.Dst.Name} ({dstSim}) have different Sim lists; the numbers were checked by name");
        p.Report.AddRange(lines);
    }

    /// <param name="mapModel">3D model number of the source → number in the destination (copied with the plan when needed):
    /// used for the models a copied flight model points to (cockpit wings, tanker boom and rings).</param>
    /// <summary>The flight model file (.txtpb) of a theater's AcTypes.lst number, or null (not listed, no file, or an aircraft
    /// flyable in BMS, whose flight model is never copied).</summary>
    internal static string? FlightModelFile(BmsTheater t, int idx)
    {
        string dir = Path.Combine(TheaterSim.SimDir(t), "Acdata");
        var list = ReadList(FindCI(dir, "AcTypes.lst"));
        if (idx < 0 || idx >= list.Count || IsFlyable(list[idx])) return null;
        return FindCI(dir, list[idx] + ".txtpb");
    }

    /// <param name="groupNames">Rack groups of the source → their names in the destination's BmsRack.dat (hardpoint_grp of the
    /// copied flight models).</param>
    public static void Apply(Interchange.Plan p, BmsDatabase S, BmsDatabase D, string dataDir, Func<int, string, int>? mapModel = null,
                             IReadOnlyDictionary<string, string>? groupNames = null)
    {
        string srcSim = TheaterSim.SimDir(p.Src), dstSim = TheaterSim.SimDir(p.Dst), bmsSim = Path.Combine(p.Dst.DataDir, "Sim");
        if (string.Equals(Path.GetFullPath(srcSim).TrimEnd('\\', '/'), Path.GetFullPath(dstSim).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        { p.Report.Add($"Sim files: both theaters use the same Sim folder ({srcSim}): nothing to copy"); return; }
        bool own = TheaterSim.HasOwnSim(p.Dst);
        string dstBase = own ? dstSim : bmsSim;          // where the destination's files are read now
        string dstOut = own ? dstSim : TheaterSim.NewSimDir(p.Dst);   // where they are written
        var kinds = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase)
        {
            ["Misdata"] = new() { Folder = "Misdata", List = "MisTypes.lst", What = "missile data" },
            ["Bombdata"] = new() { Folder = "Bombdata", List = "BombTypes.lst", What = "bomb data" },
            ["Radar"] = new() { Folder = "Radar", List = "RadTypes.lst", What = "radar data" },
            ["Acdata"] = new() { Folder = "Acdata", List = "AcTypes.lst", Ext = ".txtpb", What = "flight model" },
        };
        foreach (var k in kinds.Values)
        {
            k.Src = ReadList(FindCI(Path.Combine(srcSim, k.Folder), k.List));
            k.Dst = ReadList(FindCI(Path.Combine(dstBase, k.Folder), k.List));
        }
        var written = new Dictionary<string, (string Src, string What)>(StringComparer.OrdinalIgnoreCase);
        string shortSrc = new string(p.Src.Name.Where(char.IsLetterOrDigit).ToArray());
        var lines = new List<string>();

        int Map(Kind k, int idx, bool replaced, string label)
        {
            if (idx < 0 || idx >= k.Src.Count) { if (idx >= 0) p.Problems.Add($"{label}: {k.What} {idx} is not in the source's {k.List}"); return idx; }
            string name = k.Src[idx];
            string? from = FindCI(Path.Combine(srcSim, k.Folder), name + k.Ext);
            int j = k.Dst.FindIndex(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (k.Folder == "Acdata" && IsFlyable(name))
            {
                if (j < 0)
                {
                    p.Problems.Add($"{label}: flight model '{name}' is not in the destination and is not copied (flyable aircraft: BMS's own, as the developers ask)");
                    // its number would point to another flight model, or past the end of the list (BMS crashes at start)
                    p.Blocking.Add($"{label}: flight model '{name}' (an aircraft flyable in BMS) is not in {p.Dst.Name}'s AcTypes.lst and is never copied: the destination needs a Sim with BMS's flyable aircraft");
                }
                else if (j != idx) lines.Add($"  {label}: flight model '{name}' → {j} (the destination's own)");
                return j >= 0 ? j : idx;
            }
            if (from == null) { p.Problems.Add($"{label}: {k.What} file {name}{k.Ext} not found in {Path.Combine(srcSim, k.Folder)}"); return j >= 0 ? j : idx; }
            string? there = j >= 0 ? FindCI(Path.Combine(dstBase, k.Folder), name + k.Ext) : null;
            if (j >= 0 && there != null && SameFile(from, there)) { if (j != idx) lines.Add($"  {label}: {k.What} '{name}' → {j} (the same file)"); return j; }
            if (j >= 0 && (replaced || there == null))
            {
                // the record replaces the destination's one: its data file too (backup by the install)
                written[Path.Combine(dstOut, k.Folder, name + k.Ext)] = (from, k.What);
                lines.Add($"  {label}: {k.What} '{name}' of the destination replaced with the source's");
                return j;
            }
            // a new record: its own file, under its own name when the destination has another one with that name
            string nn = name;
            if (j >= 0) { nn = $"{name}_{shortSrc}"; for (int n = 2; k.Dst.Contains(nn, StringComparer.OrdinalIgnoreCase); n++) nn = $"{name}_{shortSrc}{n}"; }
            k.Dst.Add(nn); k.Changed = true;
            written[Path.Combine(dstOut, k.Folder, nn + k.Ext)] = (from, k.What);
            lines.Add($"  {label}: {k.What} '{name}' copied as '{nn}', number {k.Dst.Count - 1} of {k.List}");
            return k.Dst.Count - 1;
        }

        for (int i = 0; i < p.Records.Count; i++)
        {
            var (t, n, f) = p.Records[i];
            string? field = null; Kind? k = null;
            int Int(string fld) => f.FirstOrDefault(x => x.Field == fld).Value is { } v && int.TryParse(v.Trim(), NumberStyles.Integer, Ci, out int r) ? r : -1;
            string Name() => f.FirstOrDefault(x => x.Field is "Name" or "WpnName").Value?.Trim() ?? "";
            switch (t)
            {
                case "SWD": if (WeaponList(Int("WpnClass")) is { } wl) { k = kinds[wl]; field = "WpnDatIdx"; } break;
                case "RCD": k = kinds["Radar"]; field = "RadarDatIdx"; break;
                case "ACD": k = kinds["Acdata"]; field = "AirframeDatIdx"; break;
            }
            if (k == null || field == null) continue;
            int idx = Int(field);
            int ni = Map(k, idx, D.Get(t, n) != null, $"{t} {n}{(Name().Length > 0 ? $" '{Name()}'" : "")}");
            if (ni != idx) p.Records[i] = (t, n, DbOps.With(f, (field, ni.ToString(Ci))));
        }

        bool any = written.Count > 0 || kinds.Values.Any(k => k.Changed);
        if (!any) { p.Report.Add("Sim files: the destination already has the same ones"); p.Report.AddRange(lines); return; }
        if (!own)
        {
            if (TheaterSim.Problem(p.Dst) is { } why) { p.Problems.Add("Sim files not copied: " + why); return; }
            // the destination gets its own Sim: a copy of BMS's, then simdatadir in its .tdf
            int c = 0;
            foreach (var f in Directory.EnumerateFiles(bmsSim, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(dstOut, Path.GetRelativePath(bmsSim, f));
                if (!written.ContainsKey(to) && !File.Exists(to)) { p.Files[to] = (f, null); c++; }
            }
            string rel = Path.GetRelativePath(p.Dst.DataDir, dstOut).Replace('/', '\\');
            if (Dds.TheaterSimData.SetSimDataDir(File.ReadAllText(p.Dst.Tdf), rel) is { } tdf) p.Files[p.Dst.Tdf] = (null, tdf);
            p.Report.Add($"Sim files: {p.Dst.Name} uses BMS's own Data\\Sim: it gets its own Sim folder {dstOut} ({c} files copied from BMS) and 'simdatadir {rel}' in its .tdf");
        }
        foreach (var (to, (from, what)) in written)
        {
            // a flight model points to its 3D cockpit (folder) and to 3D models (wings seen from the cockpit, tanker boom and rings)
            string? text = what == "flight model" ? FlightModelRefs(p, File.ReadAllText(from), Path.GetFileNameWithoutExtension(to), mapModel, lines, groupNames) : null;
            p.Files[to] = text != null ? (null, text) : (from, null);
        }
        foreach (var k in kinds.Values.Where(k => k.Changed))
            p.Files[Path.Combine(dstOut, k.Folder, k.List)] = (null, k.Dst.Count.ToString(Ci) + "\r\n" + string.Join("\r\n", k.Dst) + "\r\n");
        p.Report.Add($"Sim files: {written.Count} file(s) into {dstOut}" + (kinds.Values.Any(k => k.Changed) ? "; lists: " + string.Join(", ", kinds.Values.Where(k => k.Changed).Select(k => k.List)) : ""));
        p.Report.AddRange(lines);
    }

    private static readonly System.Text.RegularExpressions.Regex ParentRx = new(@"^(\s*)(\w+_parent)(\s*:\s*)(-?\d+)", System.Text.RegularExpressions.RegexOptions.Multiline);
    private static readonly System.Text.RegularExpressions.Regex GroupRx = new(@"(hardpoint_grp\s*:\s*"")([^""]*)("")");
    private static readonly System.Text.RegularExpressions.Regex CockpitRx = new(@"^\s*cockpit_name\s*:\s*""([^""]*)""", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>
    /// The references of a copied flight model (.txtpb): every *_parent (cockpit_wings_parent, boom_parent, the tanker rings) is a
    /// 3D model number, copied and renumbered like the aircraft's own models; cockpit_name is a folder of the cockpit directory
    /// (cockpitdir of the .tdf, else BMS's Data\Art\ckptart): copied into a destination with a cockpitdir of its own, reported
    /// when the destination uses BMS's (never written; BMS then shows another cockpit). Returns the new text, or null if unchanged.
    /// </summary>
    private static string? FlightModelRefs(Interchange.Plan p, string text, string fm, Func<int, string, int>? mapModel, List<string> lines,
                                           IReadOnlyDictionary<string, string>? groupNames = null)
    {
        string res = text;
        // rack groups (BmsRack.dat definegroup) added under another name in the destination
        if (groupNames != null && groupNames.Any(kv => !kv.Key.Equals(kv.Value, StringComparison.Ordinal)))
        {
            res = GroupRx.Replace(res, m => groupNames.TryGetValue(m.Groups[2].Value, out string? n) && n != m.Groups[2].Value
                ? m.Groups[1].Value + n + m.Groups[3].Value : m.Value);
            if (res != text) lines.Add($"  flight model '{fm}': rack groups renamed as in the destination's BmsRack.dat");
        }
        if (mapModel != null)
            res = ParentRx.Replace(res, m =>
            {
                int g = int.Parse(m.Groups[4].Value, Ci);
                if (g <= 0) return m.Value;
                int n = mapModel(g, $"{fm} {m.Groups[2].Value}");
                if (n != g) lines.Add($"  flight model '{fm}': {m.Groups[2].Value} {g} → {n}");
                return m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + n.ToString(Ci);
            });
        if (CockpitRx.Match(text) is { Success: true } c && c.Groups[1].Value.Trim() is { Length: > 0 } pit)
        {
            string sDir = Path.Combine(TheaterSim.CockpitDir(p.Src), pit), dDir = Path.Combine(TheaterSim.CockpitDir(p.Dst), pit);
            // several variants share one cockpit: said (and copied) once
            if (lines.Concat(p.Problems).Any(l => l.Contains($"cockpit '{pit}'"))) { }
            else if (Directory.Exists(dDir)) lines.Add($"  flight model '{fm}': cockpit '{pit}' already in {TheaterSim.CockpitDir(p.Dst)}");
            else if (!Directory.Exists(sDir)) p.Problems.Add($"flight model '{fm}': its cockpit '{pit}' is in neither theater ({sDir}): BMS will show another cockpit");
            else if (TheaterSim.SharedCockpits(p.Dst) || TheaterSim.Problem(p.Dst) != null)
                p.Problems.Add($"flight model '{fm}': its cockpit '{pit}' is only in {TheaterSim.CockpitDir(p.Src)}. {p.Dst.Name} reads BMS's Data\\Art\\ckptart, which is never written: copy the folder '{pit}' there yourself (or BMS shows another cockpit)");
            else
            {
                int nf = 0;
                foreach (var f in Directory.EnumerateFiles(sDir, "*", SearchOption.AllDirectories))
                {
                    string to = Path.Combine(dDir, Path.GetRelativePath(sDir, f));
                    // 3dckpit*.dat names the cockpit's own 3D models (cockpitmodel 11000; ...): they are copied (and renumbered)
                    // like the wings, or BMS crashes building the 3D cockpit (ObjectInstance, divide by zero on a missing model)
                    string? dat = mapModel != null && Path.GetFileName(f).StartsWith("3dckpit", StringComparison.OrdinalIgnoreCase)
                                  && f.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) ? CockpitModels(File.ReadAllText(f), $"{fm} cockpit '{pit}'", mapModel, lines) : null;
                    p.Files[to] = dat != null ? (null, dat) : (f, null);
                    nf++;
                }
                lines.Add($"  flight model '{fm}': cockpit '{pit}' copied into {TheaterSim.CockpitDir(p.Dst)} ({nf} files)");
            }
        }
        return res != text ? res : null;
    }

    private static readonly System.Text.RegularExpressions.Regex PitModelRx = new(@"^(\s*)(cockpit\w*model\d*)(\s+)(\d+)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The 3D models a cockpit file names (cockpitmodel, cockpitmodel2, cockpithudmodel, ...) mapped into the destination;
    /// the new text, or null if no number changed.</summary>
    private static string? CockpitModels(string text, string label, Func<int, string, int> mapModel, List<string> lines)
    {
        string res = PitModelRx.Replace(text, m =>
        {
            int g = int.Parse(m.Groups[4].Value, Ci);
            if (g <= 0) return m.Value;
            int n = mapModel(g, $"{label} {m.Groups[2].Value}");
            if (n != g) lines.Add($"  {label}: {m.Groups[2].Value} {g} → {n}");
            return m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value + n.ToString(Ci);
        });
        return res != text ? res : null;
    }

    private static bool IsFlyable(string name) => SimLibrary.IsFlyable(name);
}
