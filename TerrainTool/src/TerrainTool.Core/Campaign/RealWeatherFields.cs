namespace TerrainTool.Core.Campaign;

/// <summary>
/// What the .fmap fields mean and in which units, as far as the real-weather import needs them. Evidence (2026-12-17):
/// the field layout and units written by F4Wx (github.com/syn111/f4wx, Apache-2.0, src/f4wx/fmap.h and grib_converter),
/// the GRIB-to-fmap converter the BMS 4.38 User Manual (4.7 Map Model) points to; and the value ranges of BMS's own
/// 741 Korea / 334 Balkans hourly maps (CoreTest --weather-stats), which match it: winds are continuous (not kt
/// converted to km/h), cloud base 1,200-22,000 ft, field 24 only 1/5/9, field 25 0-5 and 0 for Poor/Inclement.
/// </summary>
public static class RealWeatherFields
{
    /// <summary>Altitudes (ft) of the 10 wind levels; level 0 is the surface (10 m wind). F4Wx fmap_aloft_breakpoints.</summary>
    public static readonly double[] WindLevelsFt = { 0, 3000, 6000, 9000, 12000, 18000, 24000, 30000, 40000, 50000 };

    /// <summary>Wind speed is in knots in both versions (F4Wx writes mps_to_kts; BMS's own maps reach 150, a jet stream in kt).</summary>
    public const bool WindKnots = true;

    /// <summary>Temperature is the 2 m air temperature as is, not reduced to sea level (F4Wx writes TMP 2 m unchanged).</summary>
    public const bool TemperatureIsSeaLevel = false;

    /// <summary>Field 23: cumulus base, ft MSL. BMS's maps and F4Wx both keep it within 1,200-22,000 ft.</summary>
    public const int CumulusBase = 23;
    public const double CumulusBaseMinFt = 1200, CumulusBaseMaxFt = 22000;

    /// <summary>Field 24: cumulus density (int) 1 few, 5 scattered, 9 broken, 13 overcast; Poor and Inclement at least 9.</summary>
    public const int CumulusDensity = 24;
    public const int DensityFew = 1, DensityScattered = 5, DensityBroken = 9, DensityOvercast = 13;

    /// <summary>Field 25: cumulus size (float) 0 = big congestus .. 5 = small humilis; 0 for Poor and Inclement.</summary>
    public const int CumulusSize = 25;

    /// <summary>Field 26: towering cumulus present (int 0/1).</summary>
    public const int TowerCumulus = 26;

    /// <summary>v8 only, field 27: shower cumulus (int 0/1). v8 field 28 = visibility (km), 29 = fog layer altitude (ft).</summary>
    public const int ShowerCumulusV8 = 27, FogLayerV8 = 29;

    /// <summary>Header values 3 and 4 (HeaderExtra[0], [1]): direction (int, deg) and speed (float, kt) the whole map drifts with.</summary>
    public const int HeaderDriftHeading = 0, HeaderDriftSpeed = 1;

    /// <summary>Visibility is in km, 0-60.</summary>
    public const double VisibilityMaxKm = 60;
}
