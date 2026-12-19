using System.Globalization;
using TerrainTool.Core.Theater;

namespace TerrainTool.Core.Data;

/// <summary>Un file da scaricare.</summary>
public sealed class DownloadItem
{
    public required string Url { get; init; }
    /// <summary>Percorso relativo alla cartella del progetto.</summary>
    public required string RelPath { get; init; }
    /// <summary>Se true un 404 è normale (es. tile completamente in mare) e non è un errore.</summary>
    public bool MayNotExist { get; init; }
    /// <summary>Other names that count as this file already there, in the same folder (e.g. "morocco-??????-free.gpkg.zip":
    /// an extract downloaded by hand from Geofabrik, with its date in the name).</summary>
    public string? AlsoAs { get; init; }

    /// <summary>The file (or a "not available" marker, or a file named as <see cref="AlsoAs"/>) is in the project folder.</summary>
    public bool IsPresent(string root)
    {
        string f = Path.Combine(root, RelPath);
        if (FileSize(f) > 0 || File.Exists(f + ".notavailable")) return true;
        string? dir = Path.GetDirectoryName(f);
        return AlsoAs != null && dir != null && Directory.Exists(dir) && Directory.EnumerateFiles(dir, AlsoAs).Any(x => FileSize(x) > 0);
    }

    /// <summary>
    /// Size of a file in bytes, 0 if it is missing. A symbolic link counts as the file it points to (FileInfo.Length of a
    /// link is the link's own size, 0 on Windows): source files kept on another drive and linked into the project folder
    /// are there; a link whose target is gone is not.
    /// </summary>
    public static long FileSize(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return 0;
            if (fi.LinkTarget != null) return fi.ResolveLinkTarget(true) is FileInfo t && t.Exists ? t.Length : 0;
            return fi.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }
}

public sealed class DataSource
{
    public required string Name { get; init; }
    public required string Purpose { get; init; }
    public required string Url { get; init; }
    public required string Login { get; init; }
    /// <summary>Sottocartella del progetto (Sources\...) dove vanno i file.</summary>
    public required string Folder { get; init; }
    /// <summary>Estensioni attese per contare i file presenti.</summary>
    public string[] Extensions { get; init; } = Array.Empty<string>();
    public string Step { get; init; } = "";
    /// <summary>Elenco dei file da scaricare per il teatro; null = solo download manuale.</summary>
    public Func<TheaterConfig, IReadOnlyList<DownloadItem>>? Plan { get; init; }
    /// <summary>Dimensione indicativa totale, solo per informazione.</summary>
    public string ApproxSize { get; init; } = "";
    public bool SelectedByDefault { get; init; }

    public bool IsAutomatic => Plan != null;
}

public static class DataSources
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    /// <summary>
    /// The Geofabrik extracts of the countries (or, for large ones, the regions) the theater touches, from Geofabrik's
    /// index (see <see cref="GeofabrikIndex"/>). An extract already in Sources\OSM under another date counts as there.
    /// </summary>
    public static IReadOnlyList<DownloadItem> GeofabrikPlan(TheaterConfig c) =>
        (GeofabrikIndex.ForTheater(c) ?? new()).Select(r =>
        {
            string name = GeofabrikIndex.FileName(r);
            return new DownloadItem
            {
                Url = r.Gpkg!, RelPath = $@"Sources\OSM\{name}",
                AlsoAs = name.EndsWith("-latest-free.gpkg.zip", StringComparison.OrdinalIgnoreCase) ? name[..^"-latest-free.gpkg.zip".Length] + "-??????-free.gpkg.zip" : null,
            };
        }).ToList();

    public static IReadOnlyList<DataSource> All { get; } = new List<DataSource>
    {
        new() { Name = "Copernicus DEM GLO-30", Purpose = "30 m heights → theater heightmap (replaces TB DEM mode)",
                Url = "https://registry.opendata.aws/copernicus-dem/", Login = "No",
                Folder = @"Sources\DEM\COP30", Extensions = new[] { ".tif" }, Step = "Heightmap",
                ApproxSize = "~5–10 GB", SelectedByDefault = true,
                Plan = c => DegreeTiles(c, 1, 1).Select(t => CopDem(t.Lat, t.Lon, 30)).ToList() },
        new() { Name = "Copernicus DEM GLO-90", Purpose = "90 m heights (quick test, lower quality)",
                Url = "https://registry.opendata.aws/copernicus-dem/", Login = "No",
                Folder = @"Sources\DEM\COP90", Extensions = new[] { ".tif" }, Step = "Heightmap (test)",
                ApproxSize = "~1 GB",
                Plan = c => DegreeTiles(c, 1, 1).Select(t => CopDem(t.Lat, t.Lon, 90)).ToList() },
        new() { Name = "USGS 3DEP 1/3 arc-second", Purpose = "10 m bare-earth heights, United States only → heightmap with 'USGS 3DEP first'",
                Url = "https://www.usgs.gov/3d-elevation-program", Login = "No",
                Folder = @"Sources\DEM\USGS13", Extensions = new[] { ".tif" }, Step = "Heightmap",
                ApproxSize = "~200–400 MB per 1° cell (100+ GB for a 2048 km theater)",
                Plan = c => DegreeTiles(c, 1, 1).Select(t => Usgs(t.Lat, t.Lon, true)).ToList() },
        new() { Name = "USGS 3DEP 1 arc-second", Purpose = "30 m bare-earth heights, United States plus border areas of Canada and Mexico → fills where 1/3 arc-second has no data",
                Url = "https://www.usgs.gov/3d-elevation-program", Login = "No",
                Folder = @"Sources\DEM\USGS1", Extensions = new[] { ".tif" }, Step = "Heightmap",
                ApproxSize = "~15–50 MB per 1° cell",
                Plan = c => DegreeTiles(c, 1, 1).Select(t => Usgs(t.Lat, t.Lon, false)).ToList() },
        new() { Name = "OSM water polygons", Purpose = "Sea (value 45)",
                Url = "https://osmdata.openstreetmap.de/data/water-polygons.html", Login = "No",
                Folder = @"Sources\Water\Sea", Extensions = new[] { ".zip", ".shp" }, Step = "Watermap",
                ApproxSize = "~900 MB", SelectedByDefault = true,
                Plan = _ => new[] { new DownloadItem { Url = "https://osmdata.openstreetmap.de/download/water-polygons-split-4326.zip",
                                                        RelPath = @"Sources\Water\Sea\water-polygons-split-4326.zip" } } },
        new() { Name = "OSM coastlines", Purpose = "Coastline map and coast points",
                Url = "https://osmdata.openstreetmap.de/data/coastlines.html", Login = "No",
                Folder = @"Sources\Water\Coast", Extensions = new[] { ".zip", ".shp" }, Step = "Coastline",
                ApproxSize = "~700 MB", SelectedByDefault = true,
                Plan = _ => new[] { new DownloadItem { Url = "https://osmdata.openstreetmap.de/download/coastlines-split-4326.zip",
                                                        RelPath = @"Sources\Water\Coast\coastlines-split-4326.zip" } } },
        new() { Name = "Geofabrik OSM extracts", Purpose = "Inland water (value 25), roads, bridges",
                Url = "https://download.geofabrik.de/", Login = "No",
                Folder = @"Sources\OSM", Extensions = new[] { ".zip", ".gpkg" }, Step = "Watermap / roads",
                ApproxSize = "~1.5 GB", SelectedByDefault = true,
                Plan = GeofabrikPlan },
        new() { Name = "GEBCO derived polygons", Purpose = "Sea depth (OceanDepth)",
                Url = "https://opendem.info/", Login = "No",
                Folder = @"Sources\GEBCO", Extensions = new[] { ".zip", ".shp" }, Step = "Ocean depth",
                ApproxSize = "~400 MB", SelectedByDefault = true,
                Plan = _ => new[] { new DownloadItem { Url = "https://opendem.info/downloads/gebco_derived_polygons.zip",
                                                        RelPath = @"Sources\GEBCO\gebco_derived_polygons.zip" } } },
        new() { Name = "ESA WorldCover 10 m", Purpose = "Land cover",
                Url = "https://esa-worldcover.org/en/data-access", Login = "No",
                Folder = @"Sources\LandCover", Extensions = new[] { ".tif" }, Step = "Land cover",
                ApproxSize = "~3–6 GB", SelectedByDefault = true,
                Plan = c => DegreeTiles(c, 3, 3).Select(t => new DownloadItem
                {
                    Url = $"https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/ESA_WorldCover_10m_2021_v200_{LatLonName(t.Lat, t.Lon, 2, 3, "")}_Map.tif",
                    RelPath = $@"Sources\LandCover\ESA_WorldCover_10m_2021_v200_{LatLonName(t.Lat, t.Lon, 2, 3, "")}_Map.tif",
                    MayNotExist = true,
                }).ToList() },
        new() { Name = "Hansen tree cover 2000", Purpose = "Tree cover → forest map",
                Url = "https://storage.googleapis.com/earthenginepartners-hansen/GFC-2023-v1.11/download.html", Login = "No",
                Folder = @"Sources\TreeCover", Extensions = new[] { ".tif" }, Step = "Forest",
                ApproxSize = "~0.5–1 GB", SelectedByDefault = true,
                Plan = c => DegreeTiles(c, 10, 10).Select(t =>
                {
                    // Nome = angolo in alto a sinistra (nord-ovest)
                    string n = HansenName(t.Lat + 10, t.Lon);
                    return new DownloadItem
                    {
                        Url = $"https://storage.googleapis.com/earthenginepartners-hansen/GFC-2023-v1.11/Hansen_GFC-2023-v1.11_treecover2000_{n}.tif",
                        RelPath = $@"Sources\TreeCover\Hansen_GFC-2023-v1.11_treecover2000_{n}.tif",
                    };
                }).ToList() },

        new() { Name = "NASA Blue Marble NG (July)", Purpose = "Satellite colour (500 m) → GlobalColorMap and water ColorMap",
                Url = "https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/", Login = "No",
                Folder = @"Sources\Imagery\BMNG", Extensions = new[] { ".tif" }, Step = "Satellite colour map",
                ApproxSize = "~1.4 GB per 90° tile", SelectedByDefault = true,
                Plan = c => DegreeTiles(c, 90, 90).Select(t =>
                {
                    // tile 21600² da 90°: colonne A..D da -180° di longitudine, riga 1 = nord, 2 = sud
                    string n = $"{(char)('A' + (t.Lon + 180) / 90)}{(t.Lat >= 0 ? 1 : 2)}";
                    return new DownloadItem
                    {
                        Url = $"https://assets.science.nasa.gov/content/dam/science/esd/eo/images/bmng/bmng-base/july/world.200407.3x21600x21600.{n}_geo.tif",
                        RelPath = $@"Sources\Imagery\BMNG\world.200407.3x21600x21600.{n}_geo.tif",
                    };
                }).ToList() },

        // Solo manuali: alternative per il DEM mode di Terrain Builder
        new() { Name = "SRTM 1 arc-second", Purpose = "30 m heights for TB DEM mode (alternative)", Url = "https://earthexplorer.usgs.gov/",
                Login = "Yes (USGS, free)", Folder = @"Sources\DEM\SRTM_1", Extensions = new[] { ".tif", ".hgt", ".bil" }, Step = "TB DEM mode" },
        new() { Name = "ALOS AW3D30", Purpose = "30 m heights → theater heightmap when 'ALOS first' is chosen; also fills cells Copernicus doesn't have", Url = "https://www.eorc.jaxa.jp/ALOS/en/aw3d30/",
                Login = "Yes (JAXA, free)", Folder = @"Sources\DEM\ALOS", Extensions = new[] { ".tif" }, Step = "Heightmap" },
        new() { Name = "Custom DEM (any GeoTIFF)", Purpose = "Your own heights, e.g. national 1-10 m data: any GeoTIFF, any name, grid or resolution; finer files on top, the other DEM sources fill the rest. Heights in metres above sea level",
                Url = "", Login = "Your source", Folder = @"Sources\DEM\Custom", Extensions = new[] { ".tif", ".tiff" }, Step = "Heightmap" },
    };

    /// <summary>
    /// Tile di 'stepLat'×'stepLon' gradi (angolo sud-ovest allineato alla griglia) che toccano il teatro,
    /// con un margine di 10 km.
    /// </summary>
    public static List<(int Lat, int Lon)> DegreeTiles(TheaterConfig cfg, int stepLat, int stepLon)
    {
        var g = cfg.CreateGrid();
        double s = cfg.SizeMeters, margin = 10000;
        // Riquadro lat/lon campionando il bordo del teatro
        double minLat = 90, maxLat = -90, minLon = 180, maxLon = -180;
        for (int i = 0; i <= 200; i++)
        {
            double t = -margin + (s + 2 * margin) * i / 200.0;
            foreach (var (x, y) in new[] { (t, -margin), (t, s + margin), (-margin, t), (s + margin, t) })
            {
                var (la, lo) = g.ToLatLon(x, y);
                minLat = Math.Min(minLat, la); maxLat = Math.Max(maxLat, la);
                minLon = Math.Min(minLon, lo); maxLon = Math.Max(maxLon, lo);
            }
        }
        int FloorTo(double v, int step) => (int)Math.Floor(v / step) * step;
        var res = new List<(int, int)>();
        for (int la = FloorTo(minLat, stepLat); la < maxLat; la += stepLat)
            for (int lo = FloorTo(minLon, stepLon); lo < maxLon; lo += stepLon)
                if (TileTouchesTheater(g, la, lo, stepLat, stepLon, margin)) res.Add((la, lo));
        return res;
    }

    private static bool TileTouchesTheater(TheaterGrid g, int lat, int lon, int dLat, int dLon, double margin)
    {
        double s = g.Config.SizeMeters;
        const int n = 12;
        for (int i = 0; i <= n; i++)
            for (int j = 0; j <= n; j++)
            {
                var (x, y) = g.ToTheater(lat + dLat * (double)i / n, lon + dLon * (double)j / n);
                if (x >= -margin && y >= -margin && x <= s + margin && y <= s + margin) return true;
            }
        // Teatro più piccolo della tile: controlla gli angoli del teatro
        foreach (var (la, lo) in g.Corners())
            if (la >= lat && la <= lat + dLat && lo >= lon && lo <= lon + dLon) return true;
        return false;
    }

    private static DownloadItem CopDem(int lat, int lon, int res)
    {
        string arc = res == 30 ? "10" : "30";
        string ns = lat >= 0 ? "N" : "S", ew = lon >= 0 ? "E" : "W";
        string name = $"Copernicus_DSM_COG_{arc}_{ns}{Math.Abs(lat):00}_00_{ew}{Math.Abs(lon):000}_00_DEM";
        string bucket = res == 30 ? "copernicus-dem-30m" : "copernicus-dem-90m";
        return new DownloadItem
        {
            Url = $"https://{bucket}.s3.amazonaws.com/{name}/{name}.tif",
            RelPath = $@"Sources\DEM\COP{res}\{name}.tif",
            MayNotExist = true, // tile interamente in mare: non esiste
        };
    }

    /// <summary>USGS 3DEP tile from the public bucket of The National Map (no login). Cells with no US data don't exist (404).</summary>
    public static DownloadItem Usgs(int lat, int lon, bool thirdArcSecond)
    {
        string name = TerrainTool.Core.Geo.DemTiles.UsgsName(lat, lon, thirdArcSecond);
        string res = thirdArcSecond ? "13" : "1";
        string tile = name[(name.IndexOf('_', 5) + 1)..]; // n37w122
        return new DownloadItem
        {
            Url = $"https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/{res}/TIFF/current/{tile}/{name}.tif",
            RelPath = $@"Sources\DEM\USGS{res}\{name}.tif",
            MayNotExist = true,
        };
    }

    private static string LatLonName(int lat, int lon, int latDigits, int lonDigits, string sep)
    {
        string ns = lat >= 0 ? "N" : "S", ew = lon >= 0 ? "E" : "W";
        return ns + Math.Abs(lat).ToString(new string('0', latDigits), Ci) + sep + ew + Math.Abs(lon).ToString(new string('0', lonDigits), Ci);
    }

    private static string HansenName(int lat, int lon) =>
        Math.Abs(lat).ToString("00", Ci) + (lat >= 0 ? "N" : "S") + "_" + Math.Abs(lon).ToString("000", Ci) + (lon >= 0 ? "E" : "W");

    public static (int Files, long Bytes) Scan(string projectFolder, DataSource s)
    {
        string dir = Path.Combine(projectFolder, s.Folder);
        if (!Directory.Exists(dir)) return (0, 0);
        int n = 0; long b = 0;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (s.Extensions.Length > 0 && !s.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())) continue;
            n++; b += DownloadItem.FileSize(f);
        }
        return (n, b);
    }
}
