using System.Text.Json;
using TerrainTool.Core.Theater;

namespace TerrainTool.Core.Data;

/// <summary>
/// The Geofabrik extracts (GeoPackage, "-latest-free.gpkg.zip") that cover a theater, chosen from Geofabrik's own index
/// (https://download.geofabrik.de/index-v1.json: every region with its outline, parent and download links).
/// From the continents down: a region that touches the theater is taken if Geofabrik offers it as a GeoPackage, otherwise
/// (large countries such as France, Spain, Germany) its sub-regions are looked at in the same way. Regions with no
/// GeoPackage and no sub-regions (groupings such as "dach" or "alps") are left out: their countries are taken one by one.
/// The index (about 3.5 MB) is kept in %LOCALAPPDATA%\BMS Suite and downloaded again after 30 days.
/// </summary>
public static class GeofabrikIndex
{
    public sealed record Region(string Id, string? Parent, string Name, string? Gpkg, double[][][] Rings,
                                double MinLat, double MaxLat, double MinLon, double MaxLon);

    public const string IndexUrl = "https://download.geofabrik.de/index-v1.json";
    private static readonly object Lock = new();
    private static List<Region>? _regions;
    private static bool _failed;
    private static readonly Dictionary<string, List<Region>> ByTheater = new();

    /// <summary>Why the index could not be read (no internet and no saved copy), or null.</summary>
    public static string? Error { get; private set; }

    public static string CacheFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BMS Suite", "geofabrik-index-v1.json");

    /// <summary>The regions of the index, or null when it cannot be read.</summary>
    public static IReadOnlyList<Region>? Regions()
    {
        lock (Lock)
        {
            if (_regions != null) return _regions;
            if (_failed) return null;   // not again at every refresh of the list (no internet: one wait only)
            string f = CacheFile;
            bool fresh = File.Exists(f) && DateTime.UtcNow - File.GetLastWriteTimeUtc(f) < TimeSpan.FromDays(30);
            if (!fresh)
            {
                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("BMS-TerrainTool/1.0 (Falcon BMS community theater tool)");
                    byte[] data = http.GetByteArrayAsync(IndexUrl).GetAwaiter().GetResult();
                    Parse(data);   // only a valid index replaces the saved one
                    Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                    File.WriteAllBytes(f + ".tmp", data);
                    File.Move(f + ".tmp", f, true);
                }
                catch (Exception) when (File.Exists(f)) { }   // the older saved copy is used
                catch (Exception ex) { Error = $"Geofabrik index not available ({IndexUrl}): {ex.Message}"; _failed = true; return null; }
            }
            try { _regions = Parse(File.ReadAllBytes(f)); Error = null; }
            catch (Exception ex) { Error = $"Geofabrik index not readable ({f}): {ex.Message}"; _failed = true; return null; }
            return _regions;
        }
    }

    /// <summary>Reads the regions from index-v1.json (GeoJSON: Polygon / MultiPolygon outlines in lon/lat).</summary>
    public static List<Region> Parse(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var res = new List<Region>();
        foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            var p = f.GetProperty("properties");
            string id = p.GetProperty("id").GetString()!;
            string? parent = p.TryGetProperty("parent", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetString() : null;
            string name = p.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
            string? gpkg = p.TryGetProperty("urls", out var u) && u.TryGetProperty("gpkg", out var g) ? g.GetString() : null;
            var rings = new List<double[][]>();
            if (f.TryGetProperty("geometry", out var geo) && geo.ValueKind == JsonValueKind.Object)
            {
                string type = geo.GetProperty("type").GetString() ?? "";
                var c = geo.GetProperty("coordinates");
                if (type == "Polygon") foreach (var r in c.EnumerateArray()) rings.Add(Ring(r));
                else if (type == "MultiPolygon") foreach (var poly in c.EnumerateArray()) foreach (var r in poly.EnumerateArray()) rings.Add(Ring(r));
            }
            double minLat = 90, maxLat = -90, minLon = 180, maxLon = -180;
            foreach (var r in rings) foreach (var pt in r)
            {
                minLon = Math.Min(minLon, pt[0]); maxLon = Math.Max(maxLon, pt[0]);
                minLat = Math.Min(minLat, pt[1]); maxLat = Math.Max(maxLat, pt[1]);
            }
            res.Add(new Region(id, parent, name, gpkg, rings.ToArray(), minLat, maxLat, minLon, maxLon));
        }
        return res;
    }

    private static double[][] Ring(JsonElement r) =>
        r.EnumerateArray().Select(pt => new[] { pt[0].GetDouble(), pt[1].GetDouble() }).ToArray();

    /// <summary>The GeoPackage extracts that cover the theater (with 10 km of margin), or null when the index cannot be read.</summary>
    public static List<Region>? ForTheater(TheaterConfig cfg)
    {
        var all = Regions();
        if (all == null) return null;
        var g = cfg.CreateGrid();
        string key = string.Join(";", g.Corners().Select(c => $"{c.Lat:0.0000},{c.Lon:0.0000}"));
        lock (Lock) if (ByTheater.TryGetValue(key, out var done)) return done;
        var res = Choose(all, g, cfg.SizeMeters, 10000);
        lock (Lock) ByTheater[key] = res;
        return res;
    }

    public static List<Region> Choose(IReadOnlyList<Region> all, TheaterGrid g, double size, double margin)
    {
        // the theater as lat/lon points (a 48×48 grid with the margin) and its lat/lon box
        var pts = new List<(double Lat, double Lon)>();
        const int n = 48;
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++)
                pts.Add(g.ToLatLon(-margin + (size + 2 * margin) * i / n, -margin + (size + 2 * margin) * j / n));
        double minLat = pts.Min(p => p.Lat), maxLat = pts.Max(p => p.Lat), minLon = pts.Min(p => p.Lon), maxLon = pts.Max(p => p.Lon);

        bool Touches(Region r)
        {
            if (r.Rings.Length == 0 || r.MaxLat < minLat || r.MinLat > maxLat || r.MaxLon < minLon || r.MinLon > maxLon) return false;
            // a theater point inside the region, or a point of the region's outline inside the theater (small islands)
            foreach (var p in pts)
                if (p.Lat >= r.MinLat && p.Lat <= r.MaxLat && p.Lon >= r.MinLon && p.Lon <= r.MaxLon && Inside(r, p.Lat, p.Lon)) return true;
            foreach (var ring in r.Rings)
                foreach (var pt in ring)
                {
                    if (pt[1] < minLat || pt[1] > maxLat || pt[0] < minLon || pt[0] > maxLon) continue;
                    var (x, y) = g.ToTheater(pt[1], pt[0]);
                    if (x >= -margin && y >= -margin && x <= size + margin && y <= size + margin) return true;
                }
            return false;
        }

        var children = all.Where(r => r.Parent != null).GroupBy(r => r.Parent!).ToDictionary(k => k.Key, k => k.ToList());
        var res = new List<Region>();
        void Visit(Region r)
        {
            if (!Touches(r)) return;
            if (r.Gpkg != null && r.Parent != null) { res.Add(r); return; }
            if (children.TryGetValue(r.Id, out var ch)) foreach (var c in ch) Visit(c);
        }
        foreach (var top in all.Where(r => r.Parent == null)) Visit(top);
        return res.GroupBy(r => r.Gpkg).Select(x => x.First()).OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Even-odd test on all the rings (outer rings and holes).</summary>
    private static bool Inside(Region r, double lat, double lon)
    {
        bool inside = false;
        foreach (var ring in r.Rings)
            for (int i = 0, j = ring.Length - 1; i < ring.Length; j = i++)
            {
                double yi = ring[i][1], yj = ring[j][1], xi = ring[i][0], xj = ring[j][0];
                if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) inside = !inside;
            }
        return inside;
    }

    /// <summary>File name of an extract in Sources\OSM: the last part of its link (e.g. morocco-latest-free.gpkg.zip).</summary>
    public static string FileName(Region r) => r.Gpkg![(r.Gpkg!.LastIndexOf('/') + 1)..];
}
