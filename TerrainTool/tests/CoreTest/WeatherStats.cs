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

    /// <summary>CoreTest --gfs-korea yyyyMMddHH hour: fills a Korea v8 map with real GFS weather and prints it as letters.</summary>
    public static int Korea(string cycle, string hour)
    {
        var c = DateTime.ParseExact(cycle, "yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        string cache = Path.Combine(Path.GetTempPath(), "bmssuite-gfs-probe");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = new CC.GfsSource(cache).FetchAsync(new CC.GfsFile(c, int.Parse(hour)), CC.RealWeather.Fields, null, CancellationToken.None).GetAwaiter().GetResult();
        long bytes = Directory.GetFiles(Path.Combine(cache, cycle, $"f{int.Parse(hour):000}"), "*.grb2").Sum(f => new FileInfo(f).Length);
        Console.WriteLine($"{r.File.Describe()}: {r.Fields.Count} fields, {bytes / 1e6:0.0} MB, {sw.Elapsed.TotalSeconds:0.0} s");
        string kc = @"C:\Falcon BMS 4.38\Data\Campaign";
        var b = CC.WeatherBase.Load(kc, null, 8, 59, 59);
        var m = CC.WeatherMap.NewFrom(b, 2);
        var grid = new TerrainTool.Core.Theater.TheaterConfig { Name = "KTO", SizeKm = 1024, CenterLat = 38.5, CenterLon = 127.5 }.CreateGrid();
        var res = CC.RealWeather.Fill(m, grid, 1024, r.Fields, b);
        foreach (var (name, la, lo) in new[] { ("Osan", 37.09, 127.03), ("Kunsan", 35.90, 126.62), ("Gwangju", 35.13, 126.81), ("Daegu", 35.90, 128.66), ("Gangneung", 37.75, 128.94), ("Pyongyang", 39.22, 125.67) })
        {
            var (tx, ty) = grid.ToTheater(la, lo);
            if (m.CellAtKm(tx / 1000, ty / 1000, 1024) is not { } cc) continue;
            Console.WriteLine($"{name,-10} cell {cc.X},{cc.Y}: {CC.WeatherMap.TypeNames[m.Type(cc.X, cc.Y)],-9} {m.Pressure(cc.X, cc.Y):0.0} hPa {m.Temperature(cc.X, cc.Y):0.0} C  wind {m.WindDir(0, cc.X, cc.Y):000}/{m.WindSpeed(0, cc.X, cc.Y):0} kt  base {m.GetFloat(23, cc.X, cc.Y):0} ft  vis {m.Visibility(cc.X, cc.Y):0.0} km");
        }
        if (Environment.GetEnvironmentVariable("GFS_KOREA_OUT") is { Length: > 0 } outDir)
        {
            // a test TE: copy of suwon with this map and its .twx switched to Map Model (as Save weather writes them)
            Directory.CreateDirectory(outDir);
            File.Copy(Path.Combine(kc, "suwon.tac"), Path.Combine(outDir, "wx real.tac"), true);
            m.Write(Path.Combine(outDir, "wx real.fmap"));
            CC.WeatherSettings.Read(Path.Combine(kc, "suwon.twx")).WithMapModel(1).Write(Path.Combine(outDir, "wx real.twx"));
            Console.WriteLine("written to " + outDir);
        }
        for (int y = 0; y < m.Height; y += 2)
        {
            var line = new System.Text.StringBuilder();
            for (int x = 0; x < m.Width; x++) line.Append(" .oP#"[m.Type(x, y)]);
            Console.WriteLine(line);
        }
        var ps = Enumerable.Range(0, m.Cells).Select(i => BitConverter.UInt32BitsToSingle(m.Planes[CC.WeatherMap.FPressure][i])).ToList();
        Console.WriteLine($"pressure {ps.Min():0.0}..{ps.Max():0.0} hPa");
        Console.WriteLine($"types {string.Join(" ", res.TypeCounts.OrderBy(k => k.Key).Select(k => $"{k.Key}:{k.Value}"))}; notes: {string.Join("; ", res.Notes)}");
        Console.WriteLine($"Seoul-ish cell (27,26): {m.Pressure(27, 26):0.0} hPa {m.Temperature(27, 26):0.0} C wind {m.WindDir(0, 27, 26):0}/{m.WindSpeed(0, 27, 26):0} kt, 30k ft {m.WindDir(7, 27, 26):0}/{m.WindSpeed(7, 27, 26):0} kt, base {m.GetFloat(23, 27, 26):0} ft, vis {m.Visibility(27, 26):0.0} km; drift {m.HeaderExtra[0]} deg {BitConverter.Int32BitsToSingle(m.HeaderExtra[1]):0} kt");
        return 0;
    }

    /// <summary>CoreTest --gfs-scan yyyyMMddHH...: for each analysis, points over South Korea (34-38.5 N, 125.5-129.5 E) that would be Inclement / Poor.</summary>
    public static int Scan(string[] cycles)
    {
        var src = new CC.GfsSource(Path.Combine(Path.GetTempPath(), "bmssuite-gfs-probe"));
        var f = new List<(string, string)> { ("PRATE", "surface"), ("LCDC", "low cloud layer"), ("MCDC", "middle cloud layer") };
        foreach (var cy in cycles)
        {
            try
            {
                var c = DateTime.ParseExact(cy, "yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
                var r = src.FetchAsync(new CC.GfsFile(c, 0), f, null, CancellationToken.None).GetAwaiter().GetResult();
                int inc = 0, poor = 0, n = 0;
                for (double la = 34; la <= 38.5; la += 0.25) for (double lo = 125.5; lo <= 129.5; lo += 0.25)
                {
                    double cl = Math.Max(r.Fields["LCDC:low cloud layer"].At(la, lo), r.Fields["MCDC:middle cloud layer"].At(la, lo)), rain = r.Fields["PRATE:surface"].At(la, lo) * 3600;
                    int t = CC.RealWeather.TypeOf(cl, rain); n++;
                    if (t == 4) inc++; else if (t == 3) poor++;
                }
                Console.WriteLine($"{cy}: Inclement {inc * 100 / n}%  Poor {poor * 100 / n}%");
            }
            catch (Exception ex) { Console.WriteLine($"{cy}: {ex.Message}"); }
        }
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
