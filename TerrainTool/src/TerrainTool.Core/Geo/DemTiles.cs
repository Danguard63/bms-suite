using System.Text.RegularExpressions;

namespace TerrainTool.Core.Geo;

/// <summary>
/// Choice of the 1-degree DEM tiles for the Heightmap step: Copernicus (GLO-30, then GLO-90) or ALOS AW3D30 first,
/// the other filling the cells the first doesn't have; optionally USGS 3DEP on top of them (United States).
/// </summary>
public static class DemTiles
{
    private static readonly Regex CopCell = new(@"([NS])(\d\d)_00_([EW])(\d\d\d)_00", RegexOptions.IgnoreCase);
    private static readonly Regex AlosCell = new(@"([NS])(\d\d\d)([EW])(\d\d\d)", RegexOptions.IgnoreCase);

    /// <summary>Cell key "N37E127" from a Copernicus or ALOS file name (the name itself when it has none).</summary>
    public static string Cell(string file)
    {
        string n = Path.GetFileName(file);
        var m = CopCell.Match(n);
        if (!m.Success) m = AlosCell.Match(n);
        if (!m.Success) return n.ToUpperInvariant();
        return $"{m.Groups[1].Value.ToUpperInvariant()}{int.Parse(m.Groups[2].Value)}{m.Groups[3].Value.ToUpperInvariant()}{int.Parse(m.Groups[4].Value)}";
    }

    /// <summary>
    /// ALOS archives also hold mask and stack-count rasters: only the height tiles count (ALPSMLC30_N037E127_DSM.tif,
    /// older N037E127_AVE_DSM.tif). Copernicus names have "_DSM_" inside but end in _DEM.tif.
    /// </summary>
    public static bool IsAlosHeight(string file) => Path.GetFileNameWithoutExtension(file).EndsWith("_DSM", StringComparison.OrdinalIgnoreCase);

    public static List<string> Pick(IEnumerable<string> cop30, IEnumerable<string> cop90, IEnumerable<string> alos, bool alosFirst)
    {
        var a = alos.Where(IsAlosHeight).ToList();
        var groups = alosFirst ? new[] { a, cop30.ToList(), cop90.ToList() } : new[] { cop30.ToList(), cop90.ToList(), a };
        var have = new HashSet<string>();
        var res = new List<string>();
        foreach (var g in groups)
        {
            var add = g.Where(f => !have.Contains(Cell(f))).ToList();
            res.AddRange(add);
            foreach (var f in add) have.Add(Cell(f));
        }
        return res;
    }

    /// <summary>
    /// USGS 3DEP 1-degree tile name for the cell whose south-west corner is (lat, lon): USGS_13_n37w122 (1/3 arc-second,
    /// ~10 m, United States only) or USGS_1_n37w122 (1 arc-second, ~30 m, also the border areas of Canada and Mexico).
    /// USGS names a tile after its NORTH-west corner, so n37w122 covers 36-37 N, 122-121 W.
    /// </summary>
    public static string UsgsName(int lat, int lon, bool thirdArcSecond)
    {
        int n = lat + 1;
        return $"USGS_{(thirdArcSecond ? "13" : "1")}_{(n >= 0 ? "n" : "s")}{Math.Abs(n):00}{(lon >= 0 ? "e" : "w")}{Math.Abs(lon):000}";
    }

    public static bool IsUsgs(string file) => Path.GetFileName(file).StartsWith("USGS_", StringComparison.OrdinalIgnoreCase);
    public static bool IsUsgsThird(string file) => Path.GetFileName(file).StartsWith("USGS_13_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// USGS layers in mosaic order: 1 arc-second first, 1/3 arc-second after it, so the finer one wins where it has data.
    /// Unlike Copernicus/ALOS the cells are not exclusive: a 1/3 arc-second tile on the border is empty (no data) over
    /// Canada or Mexico, and those pixels must fall through to the 1 arc-second tile, then to Copernicus.
    /// </summary>
    public static List<string> UsgsLayers(IEnumerable<string> oneArcSecond, IEnumerable<string> thirdArcSecond) =>
        oneArcSecond.Where(f => IsUsgs(f) && !IsUsgsThird(f)).Concat(thirdArcSecond.Where(IsUsgsThird)).ToList();

    // ───────────── custom DEM folder (Sources\DEM\Custom) ─────────────

    /// <summary>A GeoTIFF in the custom DEM folder, whatever its name. GDAL side files (.aux.xml, .ovr) and partial downloads don't count.</summary>
    public static bool IsCustomDem(string file)
    {
        string ext = Path.GetExtension(file);
        return ext.Equals(".tif", StringComparison.OrdinalIgnoreCase) || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pixel size in metres from a geotransform's pixel width and height: degrees for a geographic CRS (scaled at the
    /// file's latitude), linear units otherwise (metres, or feet via <paramref name="linearUnitM"/>). Geometric mean of the two sides.
    /// </summary>
    public static double PixelMeters(double dx, double dy, bool geographic, double centerLat, double linearUnitM)
    {
        double x = Math.Abs(dx), y = Math.Abs(dy);
        if (geographic)
        {
            const double mPerDeg = 111320;
            x *= mPerDeg * Math.Cos(centerLat * Math.PI / 180);
            y *= mPerDeg;
        }
        else { x *= linearUnitM; y *= linearUnitM; }
        return Math.Sqrt(x * y);
    }

    /// <summary>Drawing order for the custom files: coarsest first, finest last, so the finer file wins where they overlap.</summary>
    public static List<string> CoarseToFine(IEnumerable<(string File, double PixelM)> files) =>
        files.OrderByDescending(f => f.PixelM).ThenBy(f => f.File, StringComparer.OrdinalIgnoreCase).Select(f => f.File).ToList();

    /// <summary>
    /// Puts the custom heights (metres) over the base row where they have data: not <paramref name="noData"/>, finite and
    /// above -1000 m (the holes value of several DEMs). Returns how many pixels came from the custom layer.
    /// </summary>
    public static int Overlay(Span<float> baseRow, ReadOnlySpan<float> custom, float noData)
    {
        int used = 0;
        for (int i = 0; i < baseRow.Length; i++)
        {
            float v = custom[i];
            if (v == noData || !float.IsFinite(v) || v <= -1000) continue;
            baseRow[i] = v;
            used++;
        }
        return used;
    }
}
