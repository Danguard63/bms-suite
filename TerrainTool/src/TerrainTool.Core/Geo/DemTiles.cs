using System.Text.RegularExpressions;

namespace TerrainTool.Core.Geo;

/// <summary>
/// Choice of the 1-degree DEM tiles for the Heightmap step: Copernicus (GLO-30, then GLO-90) or ALOS AW3D30 first,
/// the other filling the cells the first doesn't have.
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
}
