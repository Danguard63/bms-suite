using TerrainTool.Core.Geo;

/// <summary>Custom DEM folder (Sources\DEM\Custom): any GeoTIFF, any name, finer files on top, Copernicus/ALOS underneath.</summary>
static class CustomDemTests
{
    public static int Run()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} custom dem: {what}"); }

        // which files count: GeoTIFFs only, whatever their name; GDAL side files and partial downloads do not
        var names = new[] { @"C:\p\Sources\DEM\Custom\swisssurface3d_2056.TIF", @"C:\p\Sources\DEM\Custom\a\dgm1_32_480_5320.tiff",
            @"C:\p\Sources\DEM\Custom\x.tif.aux.xml", @"C:\p\Sources\DEM\Custom\x.ovr", @"C:\p\Sources\DEM\Custom\big.tif.part", @"C:\p\Sources\DEM\Custom\readme.txt" };
        var picked = names.Where(DemTiles.IsCustomDem).Select(Path.GetFileName).ToList();
        E($"GeoTIFFs of any name kept, side files left out ({string.Join(", ", picked)})",
            picked.SequenceEqual(new[] { "swisssurface3d_2056.TIF", "dgm1_32_480_5320.tiff" }));

        // pixel size in metres: geographic degrees, projected metres, projected US feet
        double third = DemTiles.PixelMeters(1 / 10800.0, -1 / 10800.0, geographic: true, centerLat: 40, linearUnitM: 1);
        double utm1 = DemTiles.PixelMeters(1, -1, geographic: false, centerLat: 47, linearUnitM: 1);
        double ft2 = DemTiles.PixelMeters(2, -2, geographic: false, centerLat: 47, linearUnitM: 0.3048006096);
        E($"pixel size: 1/3\" at 40N {third:0.0} m, UTM 1 m {utm1:0.0} m, 2 US ft {ft2:0.00} m",
            Math.Abs(third - 9.0) < 0.2 && Math.Abs(utm1 - 1) < 1e-9 && Math.Abs(ft2 - 0.61) < 0.01);

        // drawing order: coarsest first, finest last, so the finer file wins where they overlap
        var order = DemTiles.CoarseToFine(new[] { ("lidar_1m.tif", 1.0), ("national_25m.tif", 25.0), ("regional_5m.tif", 5.0), ("other_25m.tif", 25.0) });
        E($"order coarse to fine ({string.Join(", ", order)})",
            order.SequenceEqual(new[] { "national_25m.tif", "other_25m.tif", "regional_5m.tif", "lidar_1m.tif" }));

        // overlay: custom heights replace the base where they have data; no-data, NaN and holes keep the base
        var baseRow = new float[] { 100, 200, 300, 400, 500, -50 };
        var custom = new float[] { -32768, 210, float.NaN, -9999, 0, -60 };
        int used = DemTiles.Overlay(baseRow, custom, -32768);
        E($"overlay: {string.Join(" ", baseRow)} ({used} custom pixels)",
            baseRow.SequenceEqual(new float[] { 100, 210, 300, 400, 0, -60 }) && used == 3);
        return fail;
    }
}
