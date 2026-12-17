using TerrainTool.Core.Theater;

namespace TerrainTool.Core.Campaign;

/// <summary>What an import did: cells per weather type, and plain notes (cells without data, types the theater lacks).</summary>
public sealed record RealWeatherResult(Dictionary<int, int> TypeCounts, List<string> Notes);

/// <summary>
/// Fills a TE weather map (.fmap) with real weather from NOAA GFS fields. Field meanings, units and the weather-type rule
/// follow F4Wx (github.com/syn111/f4wx, Apache-2.0), the GRIB-to-fmap converter the BMS manual names; see RealWeatherFields.
/// Each cell takes its weather type first (cloud and visibility values of BMS's base map of that type), then the real
/// pressure, temperature, winds, cloud base, cloud density, towering cumulus and visibility are written over it.
/// </summary>
public static class RealWeather
{
    /// <summary>F4Wx default thresholds: cloud cover (%) for Fair, Poor/Inclement; rain (mm/h) for Inclement.</summary>
    public const double CloudFair = 12.5, CloudPoor = 62.5, RainInclement = 2.0;
    /// <summary>Towering cumulus: convective energy above this (J/kg) under Poor-level cloud.</summary>
    public const double TowerCape = 1000;
    /// <summary>GFS writes about 20,000 m where there is no ceiling.</summary>
    public const double NoCeilingM = 19000;
    /// <summary>GFS visibility tops out at about 24.1 km; at or above this it means "clear", written as 60 km.</summary>
    public const double ClearVisibilityM = 24000;

    const double MsToKt = 1.0 / 0.514444, MToFt = 1.0 / 0.3048;

    /// <summary>GFS pressure levels (hPa) available for winds aloft.</summary>
    static readonly int[] PressureLevels = { 1000, 975, 950, 925, 900, 850, 800, 750, 700, 650, 600, 550, 500, 450, 400, 350, 300, 250, 200, 150, 100 };

    /// <summary>Standard-atmosphere height (ft) of a pressure level (hPa).</summary>
    public static double IsaHeightFt(double hPa) => 145366.45 * (1 - Math.Pow(hPa / 1013.25, 0.190284));

    /// <summary>For each wind level above the surface, the two pressure levels around it (lower one first, i.e. higher pressure).</summary>
    static readonly (int Lo, int Hi)[] LevelPairs = RealWeatherFields.WindLevelsFt.Skip(1).Select(ft =>
    {
        for (int i = 0; i + 1 < PressureLevels.Length; i++)
            if (IsaHeightFt(PressureLevels[i]) <= ft && IsaHeightFt(PressureLevels[i + 1]) >= ft) return (PressureLevels[i], PressureLevels[i + 1]);
        throw new InvalidOperationException($"no pressure levels around {ft} ft");
    }).ToArray();

    /// <summary>The GFS fields an import needs (variable, level as in the .idx).</summary>
    public static IReadOnlyList<(string Var, string Level)> Fields { get; } = BuildFields();

    static List<(string, string)> BuildFields()
    {
        var l = new List<(string, string)>
        {
            ("PRMSL", "mean sea level"), ("TMP", "2 m above ground"), ("UGRD", "10 m above ground"), ("VGRD", "10 m above ground"),
            ("LCDC", "low cloud layer"), ("MCDC", "middle cloud layer"), ("HGT", "cloud ceiling"), ("VIS", "surface"),
            ("PRATE", "surface"), ("CAPE", "surface"),
        };
        foreach (int p in LevelPairs.SelectMany(q => new[] { q.Lo, q.Hi }).Distinct().OrderByDescending(p => p))
        {
            l.Add(("UGRD", $"{p} mb"));
            l.Add(("VGRD", $"{p} mb"));
        }
        return l;
    }

    /// <summary>Weather type from cloud cover (%, the larger of low and middle cloud) and rain (mm/h), as F4Wx's defaults.</summary>
    public static int TypeOf(double cloudPct, double rainMmH) =>
        rainMmH >= RainInclement && cloudPct >= CloudPoor ? WeatherMap.Inclement
        : cloudPct >= CloudPoor ? WeatherMap.Poor
        : cloudPct >= CloudFair ? WeatherMap.Fair
        : WeatherMap.Sunny;

    /// <summary>Cumulus density from cloud cover in four bands: few, scattered, broken, overcast.</summary>
    public static int DensityOf(double cloudPct)
    {
        int[] d = { RealWeatherFields.DensityFew, RealWeatherFields.DensityScattered, RealWeatherFields.DensityBroken, RealWeatherFields.DensityOvercast };
        int i = (int)((Math.Clamp(cloudPct, 0, 100) + 10) * 3 / 100);
        return d[Math.Clamp(i, 0, 3)];
    }

    static int Nearest(WeatherBase b, int type)
    {
        foreach (int dist in new[] { 0, 1, 2, 3 })
            foreach (int t in new[] { type - dist, type + dist })
                if (b.Has(t)) return t;
        throw new InvalidOperationException("no base map of any weather type");
    }

    static (float Speed, float Dir) Wind(double u, double v)
    {
        double dir = 180 + Math.Atan2(u, v) * 180 / Math.PI;
        dir = ((dir % 360) + 360) % 360;
        return ((float)(Math.Sqrt(u * u + v * v) * MsToKt), (float)dir);
    }

    public static RealWeatherResult Fill(WeatherMap map, TheaterGrid grid, double theaterKm, IReadOnlyDictionary<string, GribField> f, WeatherBase bases)
    {
        GribField F(string var, string lev) => f.TryGetValue($"{var}:{lev}", out var g) ? g : throw new KeyNotFoundException($"GFS field {var}:{lev} missing");
        var prmsl = F("PRMSL", "mean sea level"); var tmp = F("TMP", "2 m above ground");
        var u10 = F("UGRD", "10 m above ground"); var v10 = F("VGRD", "10 m above ground");
        var lcdc = F("LCDC", "low cloud layer"); var mcdc = F("MCDC", "middle cloud layer");
        var ceil = F("HGT", "cloud ceiling"); var vis = F("VIS", "surface"); var prate = F("PRATE", "surface"); var cape = F("CAPE", "surface");
        var aloft = LevelPairs.Select(q => (Lo: q.Lo, Hi: q.Hi, ULo: F("UGRD", $"{q.Lo} mb"), VLo: F("VGRD", $"{q.Lo} mb"), UHi: F("UGRD", $"{q.Hi} mb"), VHi: F("VGRD", $"{q.Hi} mb"))).ToArray();

        var notes = new List<string>();
        int noData = 0, substituted = 0;
        double su = 0, sv = 0; int sn = 0;
        bool v8 = map.Version == 8;
        int visField = map.VisibilityField;
        for (int y = 0; y < map.Height; y++)
            for (int x = 0; x < map.Width; x++)
            {
                var (ek, nk) = map.CellCenterKm(x, y, theaterKm);
                var (lat, lon) = grid.ToLatLon(ek * 1000, nk * 1000);
                double cloud = Math.Max(lcdc.At(lat, lon), mcdc.At(lat, lon));
                double rain = prate.At(lat, lon) * 3600;
                double p = prmsl.At(lat, lon), t = tmp.At(lat, lon), uu = u10.At(lat, lon), vv = v10.At(lat, lon);
                if (double.IsNaN(cloud) || double.IsNaN(p) || double.IsNaN(t) || double.IsNaN(uu) || double.IsNaN(vv))
                {
                    noData++;
                    int keep = Nearest(bases, map.Type(x, y));
                    map.SetCell(x, y, keep, bases);
                    var src = bases.Map(keep)!;
                    map.SetFloat(WeatherMap.FPressure, x, y, src.Pressure(x, y));
                    map.SetFloat(WeatherMap.FTemperature, x, y, src.Temperature(x, y));
                    continue;
                }
                if (double.IsNaN(rain)) rain = 0;
                int want = TypeOf(cloud, rain), type = Nearest(bases, want);
                if (type != want) substituted++;
                map.SetCell(x, y, type, bases);
                map.SetFloat(WeatherMap.FPressure, x, y, (float)(p / 100));
                map.SetFloat(WeatherMap.FTemperature, x, y, (float)(t - 273.15));

                var (s0, d0) = Wind(uu, vv);
                map.SetFloat(WeatherMap.FWindSpeed, x, y, s0); map.SetFloat(WeatherMap.FWindDir, x, y, d0);
                su += uu; sv += vv; sn++;
                for (int l = 1; l < WeatherMap.WindLevels; l++)
                {
                    var a = aloft[l - 1];
                    double hLo = IsaHeightFt(a.Lo), hHi = IsaHeightFt(a.Hi), k = (RealWeatherFields.WindLevelsFt[l] - hLo) / (hHi - hLo);
                    double u = a.ULo.At(lat, lon) * (1 - k) + a.UHi.At(lat, lon) * k, v = a.VLo.At(lat, lon) * (1 - k) + a.VHi.At(lat, lon) * k;
                    if (double.IsNaN(u) || double.IsNaN(v)) { u = uu; v = vv; }
                    var (sl, dl) = Wind(u, v);
                    map.SetFloat(WeatherMap.FWindSpeed + l, x, y, sl); map.SetFloat(WeatherMap.FWindDir + l, x, y, dl);
                }

                double c = ceil.At(lat, lon);
                if (!double.IsNaN(c) && c > 0 && c < NoCeilingM)
                    map.SetFloat(RealWeatherFields.CumulusBase, x, y, (float)Math.Clamp(c * MToFt, RealWeatherFields.CumulusBaseMinFt, RealWeatherFields.CumulusBaseMaxFt));
                int density = DensityOf(cloud);
                if (type >= WeatherMap.Poor) { density = Math.Max(density, RealWeatherFields.DensityBroken); map.SetFloat(RealWeatherFields.CumulusSize, x, y, 0); }
                map.SetInt(RealWeatherFields.CumulusDensity, x, y, density);
                double cp = cape.At(lat, lon);
                bool tower = !double.IsNaN(cp) && cp > TowerCape && cloud >= CloudPoor;
                map.SetInt(RealWeatherFields.TowerCumulus, x, y, tower ? 1 : 0);
                if (v8)
                {
                    map.SetInt(RealWeatherFields.ShowerCumulusV8, x, y, tower && rain >= RainInclement ? 1 : 0);
                    map.SetFloat(RealWeatherFields.FogLayerV8, x, y, map.GetFloat(RealWeatherFields.CumulusBase, x, y));
                }
                double vm = vis.At(lat, lon);
                if (!double.IsNaN(vm))
                    map.SetFloat(visField, x, y, (float)(vm >= ClearVisibilityM ? RealWeatherFields.VisibilityMaxKm : Math.Clamp(vm / 1000, 0, RealWeatherFields.VisibilityMaxKm)));
            }
        if (sn > 0)
        {
            var (ds, dd) = Wind(su / sn, sv / sn);
            map.HeaderExtra[RealWeatherFields.HeaderDriftHeading] = (int)Math.Round(dd) % 360;
            map.HeaderExtra[RealWeatherFields.HeaderDriftSpeed] = BitConverter.SingleToInt32Bits(ds);
        }
        if (noData > 0) notes.Add($"{noData} cells had no data and keep their base-map weather");
        if (substituted > 0) notes.Add($"{substituted} cells got the nearest weather type this theater has a base map for");
        return new RealWeatherResult(map.TypeCounts(), notes);
    }
}
