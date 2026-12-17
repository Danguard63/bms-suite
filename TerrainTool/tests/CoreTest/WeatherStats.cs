using CC = TerrainTool.Core.Campaign;

/// <summary>
/// CoreTest --weather-stats &lt;folder&gt;: statistics over every .fmap in a folder (BMS's WeatherMapsUpdates), used to settle
/// what the less known fields mean: value ranges, per-type means, whether winds are multiples of 1.852 (km/h of round kt).
/// </summary>
static class WeatherStats
{
    public static int Run(string dir)
    {
        var files = Directory.GetFiles(dir, "*.fmap");
        if (files.Length == 0) { Console.WriteLine("no .fmap in " + dir); return 1; }
        CC.WeatherMap? first = null;
        var min = new double[30]; var max = new double[30]; Array.Fill(min, double.MaxValue); Array.Fill(max, double.MinValue);
        var distinct = new HashSet<uint>[30]; for (int i = 0; i < 30; i++) distinct[i] = new();
        var sum = new double[5, 30]; var cnt = new long[5];
        long windCells = 0, windKmh = 0, windRound = 0;
        var versions = new Dictionary<int, int>();
        var headers = new HashSet<string>();
        foreach (var f in files)
        {
            var m = CC.WeatherMap.Read(f); first ??= m;
            versions[m.Version] = versions.GetValueOrDefault(m.Version) + 1;
            headers.Add(string.Join(",", m.HeaderExtra));
            bool[] isInt = IntFields(m);
            for (int y = 0; y < m.Height; y++)
                for (int x = 0; x < m.Width; x++)
                {
                    int t = m.Type(x, y); if (t < 1 || t > 4) t = 0;
                    cnt[t]++;
                    for (int fi = 0; fi < m.FieldCount; fi++)
                    {
                        double v = isInt[fi] ? m.GetInt(fi, x, y) : m.GetFloat(fi, x, y);
                        if (v < min[fi]) min[fi] = v; if (v > max[fi]) max[fi] = v;
                        if (distinct[fi].Count < 2000) distinct[fi].Add(m.Planes[fi][m.Index(x, y)]);
                        sum[t, fi] += v;
                    }
                    for (int l = 0; l < CC.WeatherMap.WindLevels; l++)
                    {
                        double s = m.WindSpeed(l, x, y); windCells++;
                        if (Math.Abs(s / 1.852 - Math.Round(s / 1.852)) < 0.002) windKmh++;
                        if (Math.Abs(s - Math.Round(s)) < 0.002) windRound++;
                    }
                }
        }
        Console.WriteLine($"{files.Length} maps, versions {string.Join(" ", versions.Select(k => $"v{k.Key}x{k.Value}"))}, grid {first!.Width}x{first.Height}");
        Console.WriteLine("headers: " + string.Join(" | ", headers.Take(5)) + (headers.Count > 5 ? $" (+{headers.Count - 5})" : ""));
        Console.WriteLine($"wind speeds: {windCells} values, multiples of 1.852: {100.0 * windKmh / windCells:0.0}%, whole numbers: {100.0 * windRound / windCells:0.0}%");
        Console.WriteLine("field  min        max        distinct  mean by type (Sunny Fair Poor Inclement)");
        for (int fi = 0; fi < first.FieldCount; fi++)
        {
            var means = string.Join("  ", Enumerable.Range(1, 4).Select(t => cnt[t] == 0 ? "-" : (sum[t, fi] / cnt[t]).ToString("0.##")));
            Console.WriteLine($"{fi,4}  {min[fi],9:0.###}  {max[fi],9:0.###}  {distinct[fi].Count,8}  {means}");
        }
        Console.WriteLine("cells by type: " + string.Join(" ", Enumerable.Range(0, 5).Select(t => $"{t}:{cnt[t]}")));
        return 0;
    }

    /// <summary>CoreTest --gfs-fetch yyyyMMddHH hour lat lon: downloads a few real GFS fields (to the scratch cache) and prints them at a point.</summary>
    public static int Fetch(string cycle, string hour, string lat, string lon)
    {
        var c = DateTime.ParseExact(cycle, "yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        var src = new CC.GfsSource(Path.Combine(Path.GetTempPath(), "bmssuite-gfs-probe"));
        var fields = new List<(string, string)> { ("PRMSL", "mean sea level"), ("TMP", "2 m above ground"), ("HGT", "cloud ceiling"), ("VIS", "surface"), ("TCDC", "entire atmosphere"), ("CRAIN", "surface"), ("PRATE", "surface"), ("LCDC", "low cloud layer"), ("MCDC", "middle cloud layer"), ("CAPE", "surface"), ("UGRD", "500 mb") };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = src.FetchAsync(new CC.GfsFile(c, int.Parse(hour)), fields, new Progress<string>(Console.WriteLine), CancellationToken.None).GetAwaiter().GetResult();
        double la = double.Parse(lat, System.Globalization.CultureInfo.InvariantCulture), lo = double.Parse(lon, System.Globalization.CultureInfo.InvariantCulture);
        foreach (var (k, f) in r.Fields)
        {
            int nan = f.Values.Count(float.IsNaN);
            Console.WriteLine($"{k,-28} at {la},{lo}: {f.At(la, lo),12:0.###}   range {f.Values.Where(v => !float.IsNaN(v)).Min():0.###}..{f.Values.Where(v => !float.IsNaN(v)).Max():0.###}  missing {nan}");
        }
        Console.WriteLine($"{r.File.Describe()}, {sw.Elapsed.TotalSeconds:0.0} s");
        return 0;
    }

    static bool[] IntFields(CC.WeatherMap m)
    {
        var r = new bool[m.FieldCount];
        r[0] = true; r[24] = true; r[26] = true;
        if (m.Version == 8) r[27] = true;
        return r;
    }
}
