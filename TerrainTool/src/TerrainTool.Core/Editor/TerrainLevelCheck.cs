using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TerrainTool.Core.Editor;

/// <summary>
/// Checks a theater's terrain leveling (TerrainRelatedData\TLD_*.TPB) against its HeightMap.raw by leveling the heightmap
/// the way BMS does when it builds TerrainLevelingData.bin:
/// - the points tested are the heightmap grid points (x north, y east, one per pixel); a pixel is leveled when its point is
///   inside a polygon (points on an edge count as inside);
/// - inside one file, the first polygon that covers a pixel wins, so the 100% polygon must come first;
/// - new height = level + (height − level) × (1 − percentage/100), cut to whole feet;
/// - a polygon is scanned only up to 500 pixels north and east of its south-west corner;
/// - the files are applied one after the other in name order, each on the heights the earlier ones left.
/// The report lists, per file, what BMS does with it and what looks wrong.
/// </summary>
public static class TerrainLevelCheck
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    private const int Window = 500;

    public sealed record TldPolygon(float Percent, IReadOnlyList<(float X, float Y)> Points);
    public sealed record TldEntry(float Level, IReadOnlyList<TldPolygon> Polygons);

    public sealed class Row
    {
        public string File { get; init; } = "";
        public int CampId { get; init; }
        public int Level { get; set; }
        /// <summary>Levels of all the areas of the file (a file can level several areas), e.g. "35/120/270".</summary>
        public string Levels { get; set; } = "";
        public int Polygons { get; set; }
        /// <summary>Heightmap pixels this file levels (any percentage).</summary>
        public int Pixels { get; set; }
        /// <summary>Pixels inside a 100% polygon that BMS levels (with whatever polygon took them first).</summary>
        public int Pixels100 { get; set; }
        public int BeforeMinFt { get; set; }
        public int BeforeMaxFt { get; set; }
        /// <summary>Pixels of a 100% polygon that do not end at the level of their area after this file is applied.</summary>
        public int OffLevelPixels { get; set; }
        /// <summary>Largest distance from the level among those pixels (ft).</summary>
        public int MaxOffFt { get; set; }
        public int WaterPixels { get; set; }
        public List<string> Problems { get; } = new();
        public List<string> Info { get; } = new();
        public bool Ok => Problems.Count == 0;
    }

    public sealed class Report
    {
        public List<Row> Rows { get; } = new();
        public List<string> Notes { get; } = new();
        public int MapSide { get; set; }
        /// <summary>Every pixel the TLD files level (index = row × MapSide + column) with its height after all files, as BMS computes it.</summary>
        public Dictionary<long, short> LeveledHeights { get; } = new();
        public double MetersPerPixel { get; set; }

        public string ToCsv()
        {
            string sep = CultureInfo.CurrentCulture.TextInfo.ListSeparator == ";" ? ";" : ",";
            string Q(string s) => s.Contains(sep) || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
            var sb = new StringBuilder(string.Join(sep, "File", "CampId", "LevelsFt", "Polygons", "Pixels", "Pixels100", "BeforeMinFt", "BeforeMaxFt",
                "OffLevelPixels", "MaxOffFt", "WaterPixels", "Problems", "Info")).Append("\r\n");
            foreach (var r in Rows)
                sb.Append(string.Join(sep, Q(r.File), r.CampId, r.Levels, r.Polygons, r.Pixels, r.Pixels100, r.BeforeMinFt, r.BeforeMaxFt,
                    r.OffLevelPixels, r.MaxOffFt, r.WaterPixels, Q(string.Join(" | ", r.Problems)), Q(string.Join(" | ", r.Info)))).Append("\r\n");
            return sb.ToString();
        }
    }

    /// <summary>Reads a TLD file (protobuf text: terrain_level_data { terrain_level, terrain_level_polygon { percentage, points } }).</summary>
    public static List<TldEntry> ParseTld(string text)
    {
        var res = new List<TldEntry>();
        var stack = new Stack<string>();
        float level = 0, pct = 0, px = 0, py = 0;
        List<TldPolygon>? polys = null; List<(float, float)>? pts = null;
        foreach (Match m in Regex.Matches(text, @"(\w+)\s*(?:(\{)|:\s*([-+0-9.eE]+))|(\})"))
        {
            if (m.Groups[4].Success)
            {
                if (stack.Count == 0) continue;
                switch (stack.Pop())
                {
                    case "terrain_level_point": pts?.Add((px, py)); break;
                    case "terrain_level_polygon": if (pts != null) polys?.Add(new TldPolygon(pct, pts)); pts = null; break;
                    case "terrain_level_data": if (polys != null) res.Add(new TldEntry(level, polys)); polys = null; break;
                }
                continue;
            }
            string name = m.Groups[1].Value;
            if (m.Groups[2].Success)
            {
                stack.Push(name);
                if (name == "terrain_level_data") { polys = new(); level = 0; }
                else if (name == "terrain_level_polygon") { pts = new(); pct = 0; }
                else if (name == "terrain_level_point") { px = py = 0; }
                continue;
            }
            float v = float.Parse(m.Groups[3].Value, NumberStyles.Float, Ci);
            switch (name)
            {
                case "terrain_level": level = v; break;
                case "terrain_leveling_percentage": pct = v; break;
                case "sim_grid_pos_x": px = v; break;
                case "sim_grid_pos_y": py = v; break;
            }
        }
        return res;
    }

    /// <summary>Theater size in km from NewTerrain\Theater.txt ("Theater size in KM=1024").</summary>
    public static double TheaterKm(string newTerrainDir)
    {
        string f = Path.Combine(newTerrainDir, "Theater.txt");
        if (!File.Exists(f)) throw new FileNotFoundException("Theater.txt not found in " + newTerrainDir, f);
        var m = Regex.Match(File.ReadAllText(f), @"Theater size in KM\s*=\s*([0-9.]+)", RegexOptions.IgnoreCase);
        if (!m.Success) throw new InvalidDataException("Theater.txt has no 'Theater size in KM' line");
        return double.Parse(m.Groups[1].Value, Ci);
    }

    /// <summary>objectDir = the theater's objects folder (with TerrainRelatedData); newTerrainDir = its NewTerrain folder.</summary>
    public static Report Run(string objectDir, string newTerrainDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var rep = new Report();
        string hmPath = Path.Combine(newTerrainDir, "HeightMaps", "HeightMap.raw");
        if (!File.Exists(hmPath)) hmPath = Path.Combine(newTerrainDir, "HeightMaps", "Heightmap.raw");
        if (!File.Exists(hmPath)) throw new FileNotFoundException("HeightMap.raw not found in " + Path.Combine(newTerrainDir, "HeightMaps"), hmPath);
        long len = new FileInfo(hmPath).Length;
        int n = (int)Math.Round(Math.Sqrt(len / 2.0));
        if ((long)n * n * 2 != len) throw new InvalidDataException("HeightMap.raw is not a square 16-bit map");
        double km = TheaterKm(newTerrainDir);
        rep.MapSide = n; rep.MetersPerPixel = km * 1000 / n;

        // the numbers as BMS computes them (single precision)
        float meterRes = (float)(km * 1000) * (1f / n);
        float step = meterRes * 3.2808399f;
        float ftToGrid = 1f / step;
        float mapSize = n - 1f, gridOffset = mapSize * 0.5f;

        string trd = Path.Combine(objectDir, "TerrainRelatedData");
        var files = Directory.Exists(trd)
            ? Directory.EnumerateFiles(trd, "TLD*.TPB").OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList()
            : new List<string>();
        if (files.Count == 0) { rep.Notes.Add("No TLD_*.TPB files in " + trd); return rep; }

        string bin = Path.Combine(newTerrainDir, "HeightMaps", "TerrainLevelingData.bin");

        string waterPath = Path.Combine(newTerrainDir, "HeightMaps", "WaterHeightMap.raw");
        bool water = File.Exists(waterPath) && new FileInfo(waterPath).Length == len;

        using var fs = new FileStream(hmPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var ws = water ? new FileStream(waterPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16) : null;
        var changed = rep.LeveledHeights;                             // heights changed by the files already applied
        var owners = new Dictionary<long, int>();                     // last file (index in rep.Rows) that leveled a pixel
        var pixelsOf = new List<HashSet<long>>();

        short Height(long idx) => changed.TryGetValue(idx, out var h) ? h : Read(fs, idx);

        for (int fi = 0; fi < files.Count; fi++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((double)fi / files.Count);
            string file = files[fi], name = Path.GetFileName(file);
            var row = new Row { File = name, CampId = Regex.Match(name, @"\d+") is { Success: true } cm ? int.Parse(cm.Value, Ci) : 0 };
            rep.Rows.Add(row);
            var mine = new HashSet<long>();
            pixelsOf.Add(mine);
            List<TldEntry> entries;
            try { entries = ParseTld(File.ReadAllText(file)); }
            catch (Exception ex) when (ex is IOException or FormatException or OverflowException or UnauthorizedAccessException)
            { row.Problems.Add("cannot be read: " + ex.Message); continue; }
            if (entries.Count == 0 || entries.All(e => e.Polygons.Count == 0)) { row.Problems.Add("no terrain_level_data with polygons"); continue; }
            row.Level = (int)entries[0].Level;
            row.Levels = string.Join("/", entries.Select(e => ((int)e.Level).ToString(Ci)));
            row.Polygons = entries.Sum(e => e.Polygons.Count);

            var taken = new Dictionary<long, (int Entry, int Poly)>();   // per file: the first polygon that covered a pixel wins
            var target = new Dictionary<long, int>();                  // pixel of a 100% polygon → level of its area (first area wins)
            for (int ei = 0; ei < entries.Count; ei++)
            {
                var e = entries[ei];
                for (int pi = 0; pi < e.Polygons.Count; pi++)
                {
                    var pg = e.Polygons[pi];
                    string label = $"{pg.Percent.ToString("0.##", Ci)}% polygon";
                    if (pg.Points.Count < 3) { row.Problems.Add($"the {label} has fewer than 3 points"); continue; }
                    float minX = pg.Points.Min(q => q.X), maxX = pg.Points.Max(q => q.X), minY = pg.Points.Min(q => q.Y), maxY = pg.Points.Max(q => q.Y);
                    int kx0 = (int)Math.Floor(minX * (1f / step)), ky0 = (int)Math.Floor(minY * (1f / step));
                    int kx1 = (int)Math.Ceiling(maxX / step), ky1 = (int)Math.Ceiling(maxY / step);
                    if (kx1 > kx0 + Window || ky1 > ky0 + Window)
                        row.Problems.Add($"the {label} reaches more than {Window} heightmap pixels ({Window * rep.MetersPerPixel / 1000:0.#} km) north or east of its south-west corner: BMS levels only that part of it");
                    int covered = 0, outside = 0, stolen = 0, crossed = 0;
                    var stolenBy = new SortedSet<string>(); var crossedBy = new SortedSet<string>();
                    for (int kx = Math.Max(kx0, kx0 - Window); kx <= Math.Min(kx1, kx0 + Window); kx++)
                        for (int ky = Math.Max(ky0, ky0 - Window); ky <= Math.Min(ky1, ky0 + Window); ky++)
                        {
                            double x = (float)kx * step, y = (float)ky * step;
                            if (!Inside(pg.Points, x, y)) continue;
                            double gx = (double)ftToGrid * x - gridOffset, gy = (double)ftToGrid * y - gridOffset;
                            int r = (int)Math.Round(mapSize * 0.5 - gx, MidpointRounding.AwayFromZero);
                            int c = (int)Math.Round(gy + mapSize * 0.5, MidpointRounding.AwayFromZero);
                            if (Math.Abs(gx) > gridOffset || Math.Abs(gy) > gridOffset || r < 0 || c < 0 || r >= n - 1 || c >= n - 1) { outside++; continue; }
                            long idx = (long)r * n + c;
                            covered++;
                            if (pg.Percent >= 100) target.TryAdd(idx, (int)e.Level);
                            if (taken.TryGetValue(idx, out var t))
                            {
                                var tp = entries[t.Entry].Polygons[t.Poly];
                                string tl = $"{tp.Percent.ToString("0.##", Ci)}%";
                                if (t.Entry != ei) { if (pg.Percent >= 100 && tp.Percent < 100) { crossed++; crossedBy.Add(tl + $" ring of the {entries[t.Entry].Level.ToString("0.#", Ci)} ft area"); } }
                                else if (tp.Percent < pg.Percent) { stolen++; stolenBy.Add(tl); }
                                continue;
                            }
                            taken[idx] = (ei, pi);
                        }
                    if (covered == 0 && outside == 0)
                        row.Problems.Add($"the {label} covers no heightmap pixel: BMS levels only the pixels whose grid point is inside a polygon ({rep.MetersPerPixel:0.##} m apart)");
                    if (outside > 0) row.Problems.Add($"{outside} grid points of the {label} are outside the map");
                    if (entries.Count > 1) label += $" of the {e.Level.ToString("0.#", Ci)} ft area";
                    if (stolen > 0)
                        row.Problems.Add($"{stolen} pixels of the {label} were already taken by the {string.Join("/", stolenBy)} polygon listed before it. " +
                                         "BMS uses the first polygon that covers a pixel, so list the polygons from 100% outwards");
                    if (crossed > 0)
                        row.Problems.Add($"{crossed} pixels of the {label} are inside the {string.Join(", ", crossedBy)} listed before it in this file: " +
                                         "BMS uses the first polygon that covers a pixel, so they get that ring instead of the level");
                }
            }

            // heights, as BMS writes them: level + (h − level) × (1 − pct/100), cut to whole feet
            int bMin = int.MaxValue, bMax = int.MinValue, off = 0, maxOff = 0, wet = 0;
            long worst = -1;
            var before = new Dictionary<long, short>();
            foreach (var (idx, (ei, pi)) in taken)
            {
                var e = entries[ei]; var pg = e.Polygons[pi];
                short h0 = Height(idx);
                before[idx] = h0;
                short h1 = (short)(int)(((float)h0 - e.Level) * (1f - pg.Percent * 0.01f) + e.Level);
                changed[idx] = h1;
                mine.Add(idx);
                owners[idx] = fi;
            }
            row.Pixels = taken.Count;
            row.Pixels100 = target.Keys.Count(taken.ContainsKey);
            foreach (var (idx, lvl) in target)
            {
                if (!taken.ContainsKey(idx)) continue;
                int h0 = before[idx], h1 = changed[idx];
                bMin = Math.Min(bMin, h0); bMax = Math.Max(bMax, h0);
                if (h1 != lvl) { off++; if (Math.Abs(h1 - lvl) > maxOff) { maxOff = Math.Abs(h1 - lvl); worst = idx; } }
                if (ws != null && Read(ws, idx) > h1) wet++;
            }
            if (row.Pixels100 > 0) { row.BeforeMinFt = bMin; row.BeforeMaxFt = bMax; }
            row.OffLevelPixels = off; row.MaxOffFt = maxOff;
            if (off > 0)
                row.Problems.Add($"{off} pixels of the 100% area do not end at the level (up to {maxOff} ft off, e.g. HeightMap.raw row {worst / n}, column {worst % n})");
            row.WaterPixels = wet;
            if (wet > 0) row.Problems.Add($"{wet} pixels of the 100% area are under the water surface of WaterHeightMap.raw");
            if (row.Pixels100 > 0)
            {
                row.Info.Add($"ground under the 100% area before leveling: {bMin}–{bMax} ft");
                Seams(target.Keys.Where(taken.ContainsKey).ToHashSet(), before, n, row.Info);
            }
        }

        CompareCache(bin, rep);

        // files leveling the same pixels: BMS applies them in name order, the later one has the last word
        for (int i = 0; i < pixelsOf.Count; i++)
            for (int j = i + 1; j < pixelsOf.Count; j++)
            {
                if (pixelsOf[i].Count == 0 || pixelsOf[j].Count == 0) continue;
                int both = pixelsOf[i].Count < pixelsOf[j].Count ? pixelsOf[i].Count(pixelsOf[j].Contains) : pixelsOf[j].Count(pixelsOf[i].Contains);
                if (both == 0) continue;
                rep.Rows[i].Problems.Add($"{both} of its pixels are leveled again by {rep.Rows[j].File}, which BMS applies after it (name order) and which has the last word");
                rep.Rows[j].Problems.Add($"{both} of its pixels were already leveled by {rep.Rows[i].File}: BMS applies the files in name order, so this one has the last word");
            }
        progress?.Report(1);
        return rep;
    }

    /// <summary>
    /// TerrainLevelingData.bin is BMS's own result of the TLD files (16 bytes per leveled pixel: pixel index, tile, index on
    /// the tile, height). While it exists BMS uses it instead of the TLD files, so it must match them.
    /// </summary>
    private static void CompareCache(string bin, Report rep)
    {
        if (!File.Exists(bin)) { rep.Notes.Add("No TerrainLevelingData.bin: BMS makes it from these TLD files at the next start."); return; }
        var b = File.ReadAllBytes(bin);
        if (b.Length % 16 != 0) { rep.Notes.Add("TerrainLevelingData.bin has a wrong size: BMS ignores it and levels from the TLD files."); return; }
        var cached = new Dictionary<long, short>();
        for (int i = 0; i < b.Length; i += 16) cached[BitConverter.ToUInt32(b, i)] = BitConverter.ToInt16(b, i + 12);
        int diff = 0, missing = 0, extra = 0;
        foreach (var (k, h) in rep.LeveledHeights)
            if (!cached.TryGetValue(k, out var hc)) missing++;
            else if (hc != h) diff++;
        foreach (var k in cached.Keys) if (!rep.LeveledHeights.ContainsKey(k)) extra++;
        string when = File.GetLastWriteTime(bin).ToString("yyyy-MM-dd HH:mm", Ci);
        if (diff + missing + extra == 0)
            rep.Notes.Add($"TerrainLevelingData.bin ({when}) matches the TLD files: {cached.Count} leveled pixels. Delete it whenever you change a TLD file or HeightMap.raw.");
        else
            rep.Notes.Add($"TerrainLevelingData.bin ({when}) differs from what the TLD files give: {diff} pixels at another height, {missing} not leveled, {extra} leveled that the TLD files do not level. " +
                          "BMS uses the .bin while it exists, so the game shows the old leveling: delete it (with LOS*, LandCoverData.binpb and SpecialPolygonData.binpb in HeightMaps) and BMS makes it again.");
    }

    private static readonly byte[] Buf2 = new byte[2];
    private static short Read(FileStream fs, long idx)
    {
        lock (Buf2)
        {
            fs.Position = idx * 2;
            fs.ReadExactly(Buf2);
            return BitConverter.ToInt16(Buf2, 0);
        }
    }

    /// <summary>Point in polygon; a point on an edge counts as inside, as in BMS.</summary>
    private static bool Inside(IReadOnlyList<(float X, float Y)> p, double x, double y)
    {
        bool inside = false;
        for (int i = 0, j = p.Count - 1; i < p.Count; j = i++)
        {
            double xi = p[i].X, yi = p[i].Y, xj = p[j].X, yj = p[j].Y;
            double cross = (xj - xi) * (y - yi) - (yj - yi) * (x - xi);
            if (cross == 0 && x >= Math.Min(xi, xj) && x <= Math.Max(xi, xj) && y >= Math.Min(yi, yj) && y <= Math.Max(yi, yj)) return true;
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    /// <summary>
    /// Straight steps in the ground under the area before leveling (a seam between two DEM tiles): a row or column boundary
    /// where most neighbouring pixels change by the same large amount.
    /// </summary>
    private static void Seams(HashSet<long> area, Dictionary<long, short> h, int n, List<string> info)
    {
        if (area.Count < 25) return;
        foreach (bool alongColumn in new[] { true, false })
        {
            // alongColumn: step between column c-1 and c, for every row of the area
            var steps = new Dictionary<int, List<(int Other, int D)>>();
            var all = new List<int>();
            foreach (var idx in area)
            {
                int r = (int)(idx / n), c = (int)(idx % n);
                long prev = alongColumn ? idx - 1 : idx - n;
                if ((alongColumn ? c : r) == 0 || !area.Contains(prev)) continue;
                int d = h[idx] - h[prev];
                all.Add(Math.Abs(d));
                int key = alongColumn ? c : r;
                if (!steps.TryGetValue(key, out var l)) steps[key] = l = new();
                l.Add((alongColumn ? r : c, d));
            }
            if (all.Count == 0) continue;
            all.Sort();
            int typical = all[all.Count / 2];
            foreach (var (key, l) in steps.OrderBy(k => k.Key))
            {
                if (l.Count < 5) continue;
                var ds = l.Select(q => q.D).OrderBy(v => v).ToList();
                int med = ds[ds.Count / 2];
                int same = ds.Count(v => Math.Sign(v) == Math.Sign(med) && Math.Abs(v) >= Math.Abs(med) / 2);
                if (Math.Abs(med) < 30 || Math.Abs(med) < 4 * Math.Max(typical, 1) || same < l.Count * 0.7) continue;
                int o0 = l.Min(q => q.Other), o1 = l.Max(q => q.Other);
                info.Add(alongColumn
                    ? $"a straight {Math.Abs(med)} ft step along column {key} (rows {o0}–{o1}) in HeightMap.raw: a seam in the heightmap under the area"
                    : $"a straight {Math.Abs(med)} ft step along row {key} (columns {o0}–{o1}) in HeightMap.raw: a seam in the heightmap under the area");
            }
        }
    }
}
