using CC = TerrainTool.Core.Campaign;

/// <summary>Tests of the real-weather import: GRIB2 reader, GFS source, mapping onto a .fmap.</summary>
static class RealWeatherTests
{
    static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

    public static int Grib()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} grib: {what}"); }
        var g1 = CC.Grib2.Read(File.ReadAllBytes(DataFile("gfs_1p00_prmsl_2026121600_f000.grb2")), "PRMSL:mean sea level");
        E($"1p00 grid {g1.Nx}x{g1.Ny}, Lat1 {g1.Lat1}, DLat {g1.DLat}, DLon {g1.DLon}", g1.Nx == 360 && g1.Ny == 181 && g1.Lat1 == 90 && g1.DLat == -1 && g1.DLon == 1);
        double mn = g1.Values.Min(), mx = g1.Values.Max(), mean = g1.Values.Average(v => (double)v);
        E($"1p00 PRMSL range {mn:0}..{mx:0} Pa, mean {mean:0}", mn > 90000 && mx < 110000 && mean > 100500 && mean < 101800);
        var g4 = CC.Grib2.Read(File.ReadAllBytes(DataFile("gfs_0p25_prmsl_2026121600_f000.grb2")), "PRMSL:mean sea level");
        E($"0p25 grid {g4.Nx}x{g4.Ny}", g4.Nx == 1440 && g4.Ny == 721 && g4.DLon == 0.25);
        double worst = 0;
        for (int i = 0; i < 20; i++)
        {
            double lat = -80 + i * 8, lon = (i * 37) % 360;
            worst = Math.Max(worst, Math.Abs(g4.At(lat, lon) - g1.At(lat, lon)));
        }
        E($"0p25 and 1p00 agree on 20 whole-degree points (worst {worst:0} Pa)", worst < 150);
        int differ = 0;
        for (int y = 0; y < g1.Ny; y++) for (int x = 0; x < g1.Nx; x++)
            if (Math.Abs(g1.Values[y * g1.Nx + x] - g4.Values[(y * 4) * g4.Nx + x * 4]) > 1) differ++;
        E($"0p25 and 1p00 (two separately packed messages) agree at all {g1.Values.Length} shared points ({differ} differ)", differ == 0);
        E("longitude wrap: At(10, -114) == At(10, 246)", g1.At(10, -114) == g1.At(10, 246));
        double a = g1.At(0, 359), b = g1.At(0, 0), w = g1.At(0, 359.9);
        E($"longitude wrap between 359 and 0 ({a:0} {w:0} {b:0})", w >= Math.Min(a, b) - 0.01 && w <= Math.Max(a, b) + 0.01);
        var c = CC.Grib2.Read(Message(drt: 3, nbits: 0, reference: 3.5f), "C");
        E($"constant field (0 bits) decodes to 3.5 everywhere ({c.Values.Distinct().Count()} distinct, first {c.Values[0]})", c.Values.Length == 4 * 3 && c.Values.All(v => v == 3.5f));
        string msg = "";
        try { CC.Grib2.Read(Message(drt: 40, nbits: 0, reference: 3.5f), "C"); } catch (NotSupportedException ex) { msg = ex.Message; }
        E($"unsupported template rejected ({msg})", msg.Contains("template 40"));
        // a real field with a bitmap (soil moisture: land only)
        var sm = File.ReadAllBytes(DataFile("gfs_1p00_soilw_2026121600_f000.grb2"));
        var gs = CC.Grib2.Read(sm, "SOILW");
        int nan = gs.Values.Count(float.IsNaN);
        var present = gs.Values.Where(v => !float.IsNaN(v)).ToList();
        E($"bitmap field: {65160 - nan} present points (22071 expected), values {present.Min():0.###}..{present.Max():0.###}, France {gs.At(47, 2):0.###}, Pacific {gs.At(0, 200)}",
            nan == 65160 - 22071 && present.Min() >= 0 && present.Max() <= 1 && !double.IsNaN(gs.At(47, 2)) && double.IsNaN(gs.At(0, 200)));
        // the same message with its bitmap cut short must be refused cleanly
        var cut = TruncateSection6(sm, 100);
        string err = "";
        try { CC.Grib2.Read(cut, "SOILW"); } catch (InvalidDataException ex) { err = ex.Message; } catch (Exception ex) { err = "WRONG " + ex.GetType().Name; }
        E($"bitmap shorter than the grid refused with InvalidDataException ({err})", err.Length > 0 && !err.StartsWith("WRONG"));
        return fail;
    }

    /// <summary>The message with section 6 cut to <paramref name="keep"/> bitmap bytes (lengths fixed up).</summary>
    static byte[] TruncateSection6(byte[] m, int keep)
    {
        int o = 16;
        while (System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(o)) is var len && m[o + 4] != 6) o += (int)len;
        int old = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(m.AsSpan(o)), nw = 6 + keep;
        var r = m[..(o + nw)].Concat(m[(o + old)..]).ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(r.AsSpan(o), (uint)nw);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(r.AsSpan(8), (ulong)r.Length);
        return r;
    }

    sealed class FakeHttp : HttpMessageHandler
    {
        public readonly List<string> Requests = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Respond = _ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Requests.Add(r.RequestUri + (r.Headers.Range is { } rg ? " " + rg : ""));
            return Task.FromResult(Respond(r));
        }
    }

    sealed class SyncProgress(Action<string> a) : IProgress<string> { public void Report(string v) => a(v); }

    public static int Source()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} gfs: {what}"); }
        DateTime U(int y, int mo, int d, int h, int mi = 0) => new(y, mo, d, h, mi, 0, DateTimeKind.Utc);
        var now = U(2026, 12, 17, 12);
        string Ch(DateTime w, DateTime n) { try { var f = CC.GfsSource.Choose(w, n); return $"{f.CycleUtc:yyyyMMddHH}+{f.Hour}"; } catch (ArgumentOutOfRangeException) { return "refused"; } }
        E("2024-07-01 07:00 -> 06z +1", Ch(U(2024, 7, 1, 7), now) == "2024070106+1");
        E("2024-07-01 06:00 -> 06z +0", Ch(U(2024, 7, 1, 6), now) == "2024070106+0");
        E("2024-07-01 05:40 rounds to 06:00 -> 06z +0", Ch(U(2024, 7, 1, 5, 40), now) == "2024070106+0");
        E("2024-07-01 05:20 -> 00z +5", Ch(U(2024, 7, 1, 5, 20), now) == "2024070100+5");
        E("now 03:00, 00z not published yet -> previous day 18z +9", Ch(U(2026, 12, 17, 3), U(2026, 12, 17, 3)) == "2026121618+9");
        E("future 2026-12-19 12:00 from now 12:00 -> 06z +54", Ch(U(2026, 12, 19, 12), now) == "2026121706+54");
        E("6 days ahead refused", Ch(U(2026, 12, 23, 12), now) == "refused");
        E("before 2021 refused", Ch(U(2020, 12, 31, 18), now) == "refused");
        E("2021-03-22 06z refused (older GFS layout and fields)", Ch(U(2021, 3, 22, 6), now) == "refused");
        E("2021-03-22 12z accepted", Ch(U(2021, 3, 22, 12), now) == "2021032212+0");
        E("describe analysis", new CC.GfsFile(U(2026, 12, 17, 6), 0).Describe() == "analysis 2026-12-17 06z");
        E("describe forecast", new CC.GfsFile(U(2026, 12, 16, 12), 18).Describe() == "forecast +18 h from 2026-12-16 12z");

        var idx = CC.GfsSource.ParseIdx("593:426812236:d=2026121600:PRATE:surface:3 hour fcst:\n595:428164035:d=2026121600:PRATE:surface:0-3 hour ave fcst:\n604:430127313:d=2026121600:CRAIN:surface:3 hour fcst:\n");
        E($"idx: 3 entries, first ends at 428164034, second is an average ({idx.Count})",
            idx.Count == 3 && idx[0].End == 428164034 && idx[1].Kind == "0-3 hour ave fcst" && idx[2].End == null && idx[0].Var == "PRATE" && idx[0].Level == "surface");

        // a fake server: an .idx with two fields, both the 1p00 fixture, back to back
        var grb = File.ReadAllBytes(DataFile("gfs_1p00_prmsl_2026121600_f000.grb2"));
        var body = grb.Concat(grb).ToArray();
        string idxText = $"1:0:d=2026121600:PRMSL:mean sea level:anl:\n2:{grb.Length}:d=2026121600:TMP:2 m above ground:anl:\n";
        HttpResponseMessage Serve(HttpRequestMessage r, bool tmp404)
        {
            string u = r.RequestUri!.ToString();
            if (u.EndsWith(".idx"))
            {
                int h = int.Parse(u[^7..^4]);
                return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(idxText.Replace(":anl:", h == 0 ? ":anl:" : $":{h} hour fcst:")) };
            }
            var rg = r.Headers.Range!.Ranges.First();
            if (tmp404 && rg.From > 0) return new(System.Net.HttpStatusCode.NotFound);
            int a = (int)rg.From!.Value, b = (int)(rg.To ?? body.Length - 1);
            return new(System.Net.HttpStatusCode.PartialContent) { Content = new ByteArrayContent(body[a..(b + 1)]) };
        }
        var fields = new List<(string, string)> { ("PRMSL", "mean sea level"), ("TMP", "2 m above ground") };
        var file = new CC.GfsFile(U(2026, 12, 16, 0), 0);
        string cache = Path.Combine(Path.GetTempPath(), "bmssuite-gfs-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var http = new FakeHttp(); http.Respond = r => Serve(r, false);
            var src = new CC.GfsSource(cache, http);
            var res = src.FetchAsync(file, fields, null, CancellationToken.None).GetAwaiter().GetResult();
            E($"fetch: 2 fields, PRMSL decoded ({res.Fields.Count})", res.Fields.Count == 2 && res.Fields["PRMSL:mean sea level"].Nx == 360);
            E($"fetch: ranged request for the first field ({string.Join(" | ", http.Requests)})", http.Requests.Any(q => q.Contains("bytes=0-" + (grb.Length - 1))));
            int before = http.Requests.Count;
            src.FetchAsync(file, fields, null, CancellationToken.None).GetAwaiter().GetResult();
            E($"fetch again: no request, all from cache ({http.Requests.Count - before} new)", http.Requests.Count == before);

            string cache2 = cache + "-2";
            var http2 = new FakeHttp(); http2.Respond = r => Serve(r, true);
            string err = "";
            try { new CC.GfsSource(cache2, http2).FetchAsync(file, fields, null, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is HttpRequestException or InvalidDataException) { err = ex.Message; }
            var left = Directory.Exists(cache2) ? Directory.GetFiles(cache2, "*", SearchOption.AllDirectories) : Array.Empty<string>();
            E($"second field 404: error ({err}), first field cached, no .tmp left ({left.Length} files)",
                err.Length > 0 && left.Any(f => f.Contains("PRMSL")) && !left.Any(f => f.EndsWith(".tmp")));

            string cache3 = cache + "-3";
            var http3 = new FakeHttp(); http3.Respond = r => Serve(r, false);
            using var cts = new CancellationTokenSource();
            bool cancelled = false;
            try { new CC.GfsSource(cache3, http3).FetchAsync(file, fields, new SyncProgress(m => { if (m.Contains("(2/2)")) cts.Cancel(); }), cts.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            var left3 = Directory.Exists(cache3) ? Directory.GetFiles(cache3, "*", SearchOption.AllDirectories) : Array.Empty<string>();
            E($"cancel after the first field: cancelled, no .tmp left ({left3.Length} files)", cancelled && !left3.Any(f => f.EndsWith(".tmp")));

            string cache4 = cache + "-4";
            var http4 = new FakeHttp();
            http4.Respond = r => r.RequestUri!.ToString().Contains("gfs.20261216/00/") ? new(System.Net.HttpStatusCode.NotFound) : Serve(r, false);
            var res4 = new CC.GfsSource(cache4, http4).FetchAsync(new CC.GfsFile(U(2026, 12, 16, 0), 3), fields, null, CancellationToken.None).GetAwaiter().GetResult();
            E($"cycle not published: falls back to the previous cycle ({res4.File.Describe()})", res4.File.CycleUtc == U(2026, 12, 15, 18) && res4.File.Hour == 9 && res4.FellBack);
            // a timeout (HttpClient throws TaskCanceledException without our token being cancelled) is not a cancel
            string cache5 = cache + "-5";
            var http5 = new FakeHttp();
            http5.Respond = r => r.RequestUri!.ToString().EndsWith(".idx") ? Serve(r, false) : throw new TaskCanceledException("timeout");
            string terr = "";
            try { new CC.GfsSource(cache5, http5).FetchAsync(file, fields, null, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (HttpRequestException ex) { terr = ex.Message; }
            catch (Exception ex) { terr = "WRONG " + ex.GetType().Name; }
            E($"timeout reported as a network error, not a cancel ({terr})", terr.Contains("did not answer"));
            foreach (var d in new[] { cache2, cache3, cache4, cache5 }) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
        return fail;
    }

    /// <summary>A synthetic field on a 0.25° grid over Korea (30..47 N, 120..136 E), value from a function of lat/lon.</summary>
    static CC.GribField Synth(string key, Func<double, double, double> f)
    {
        int nx = 65, ny = 69; var v = new float[nx * ny];
        for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++) v[y * nx + x] = (float)f(47 - y * 0.25, 120 + x * 0.25);
        return new CC.GribField { Key = key, Nx = nx, Ny = ny, Lat1 = 47, Lon1 = 120, DLat = -0.25, DLon = 0.25, Values = v };
    }

    static Dictionary<string, CC.GribField> Weather(double pa = 101300, double tK = 288.15, double cloud = 0, double rainMmH = 0,
        double cape = 0, double ceilingM = 20000, double visM = 24135, double u = 0, double v = 0, Func<double, double, double>? pressure = null, double? nanLat = null)
    {
        var d = new Dictionary<string, CC.GribField>();
        foreach (var (var, lev) in CC.RealWeather.Fields)
        {
            string k = $"{var}:{lev}";
            double c = (var, lev) switch
            {
                ("PRMSL", _) => pa, ("TMP", _) => tK, ("LCDC", _) or ("MCDC", _) => cloud, ("PRATE", _) => rainMmH / 3600,
                ("CAPE", _) => cape, ("HGT", "cloud ceiling") => ceilingM, ("VIS", _) => visM, ("UGRD", _) => u, ("VGRD", _) => v, _ => 0,
            };
            d[k] = Synth(k, (la, lo) => var == "PRMSL" && pressure != null ? pressure(la, lo) : var == "PRMSL" && nanLat is { } nl && Math.Abs(la - nl) < 1 ? double.NaN : c);
        }
        return d;
    }

    public static int Mapping()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} real weather: {what}"); }
        E("TypeOf thresholds (F4Wx defaults)",
            CC.RealWeather.TypeOf(10, 0) == 1 && CC.RealWeather.TypeOf(12.5, 0) == 2 && CC.RealWeather.TypeOf(50, 5) == 2 &&
            CC.RealWeather.TypeOf(62.5, 0) == 3 && CC.RealWeather.TypeOf(80, 1.9) == 3 && CC.RealWeather.TypeOf(80, 2) == 4 && CC.RealWeather.TypeOf(20, 10) == 2);
        // BMS is not installed on the build server (GitHub Actions): the rest needs its Korea Campaign folder
        string kc = Environment.GetEnvironmentVariable("BMS_CAMPAIGN") ?? @"C:\Falcon BMS 4.38\Data\Campaign";
        if (!Directory.Exists(kc)) { Console.WriteLine("SKIP real weather mapping: no BMS Korea Campaign folder"); return fail; }
        var tacs = Directory.GetFiles(kc, "*.tac").Take(5).ToList();
        var bad = tacs.Where(t => CC.CampaignDoc.ReadCurrentTime(t) != CC.CampaignDoc.Load(t, _ => null).CurrentTime).ToList();
        E($"ReadCurrentTime matches the full load on {tacs.Count} stock TEs ({string.Join(", ", bad.Select(Path.GetFileName))})", tacs.Count > 0 && bad.Count == 0);
        var grid = new TerrainTool.Core.Theater.TheaterConfig { Name = "KTO", SizeKm = 1024, CenterLat = 38.5, CenterLon = 127.5 }.CreateGrid();
        CC.WeatherMap Map(int ver, Dictionary<string, CC.GribField> w, out CC.RealWeatherResult r)
        {
            var b = CC.WeatherBase.Load(kc, null, ver, 59, 59);
            var m = CC.WeatherMap.NewFrom(b, 2);
            r = CC.RealWeather.Fill(m, grid, 1024, w, b);
            return m;
        }
        IEnumerable<(int X, int Y)> Cells(CC.WeatherMap m) { for (int y = 0; y < m.Height; y++) for (int x = 0; x < m.Width; x++) yield return (x, y); }

        var m1 = Map(8, Weather(), out var r1);
        E($"clear sky, 1013 hPa, 15 °C: all Sunny ({string.Join(" ", r1.TypeCounts.Select(k => $"{k.Key}:{k.Value}"))}), pressure 1013, temperature 15",
            Cells(m1).All(c => m1.Type(c.X, c.Y) == 1 && Math.Abs(m1.Pressure(c.X, c.Y) - 1013) < 0.05 && Math.Abs(m1.Temperature(c.X, c.Y) - 15) < 0.05));

        var m2 = Map(8, Weather(pressure: (la, lo) => 100000 + (la - 33) / 11 * 2000), out _);
        double north = Enumerable.Range(0, 59).Average(x => m2.Pressure(x, 0)), south = Enumerable.Range(0, 59).Average(x => m2.Pressure(x, 58));
        E($"pressure rising to the north lands in row 0 (row 0 {north:0.0}, last row {south:0.0})", north > south + 5);

        var m3 = Map(8, Weather(u: 10, v: 0), out var r3);
        E($"wind from the west 10 m/s: 270° and 19.44 kt at every level (cell 30,30: {m3.WindDir(0, 30, 30):0.0}° {m3.WindSpeed(0, 30, 30):0.00} kt, level 9 {m3.WindDir(9, 30, 30):0.0}°)",
            Cells(m3).All(c => Enumerable.Range(0, 10).All(l => Math.Abs(m3.WindDir(l, c.X, c.Y) - 270) < 0.5 && Math.Abs(m3.WindSpeed(l, c.X, c.Y) - 19.438) < 0.05)));
        E($"map drift = mean surface wind ({m3.HeaderExtra[0]}°, {BitConverter.Int32BitsToSingle(m3.HeaderExtra[1]):0.00} kt)",
            m3.HeaderExtra[0] == 270 && Math.Abs(BitConverter.Int32BitsToSingle(m3.HeaderExtra[1]) - 19.438) < 0.05);

        var m4 = Map(8, Weather(cloud: 100, ceilingM: 6000, visM: 1500), out _);
        E($"overcast: Poor, base 6000 m -> {m4.GetFloat(23, 5, 5):0} ft, density {m4.GetInt(24, 5, 5)}, size {m4.GetFloat(25, 5, 5)}, visibility {m4.Visibility(5, 5):0.0} km, fog layer {m4.GetFloat(29, 5, 5):0}",
            m4.Type(5, 5) == 3 && Math.Abs(m4.GetFloat(23, 5, 5) - 19685) < 1 && m4.GetInt(24, 5, 5) == 13 && m4.GetFloat(25, 5, 5) == 0 && Math.Abs(m4.Visibility(5, 5) - 1.5) < 0.01 && Math.Abs(m4.GetFloat(29, 5, 5) - 19685) < 1);
        var m5 = Map(8, Weather(cloud: 30, ceilingM: 100), out _);
        E($"low ceiling clamped to 1200 ft ({m5.GetFloat(23, 5, 5):0}), clear visibility 60 km ({m5.Visibility(5, 5):0}), density scattered ({m5.GetInt(24, 5, 5)})",
            m5.Type(5, 5) == 2 && m5.GetFloat(23, 5, 5) == 1200 && m5.Visibility(5, 5) == 60 && m5.GetInt(24, 5, 5) == 5);
        var m6 = Map(8, Weather(cloud: 90, rainMmH: 5, cape: 1500), out _);
        E($"storm: Inclement, towering cumulus {m6.GetInt(26, 5, 5)}, shower {m6.GetInt(27, 5, 5)}", m6.Type(5, 5) == 4 && m6.GetInt(26, 5, 5) == 1 && m6.GetInt(27, 5, 5) == 1);
        var bFair = CC.WeatherBase.Load(kc, null, 8, 59, 59).Map(2)!;
        var m7 = Map(8, Weather(cloud: 30), out _);
        E($"no ceiling: cloud base from the Fair base map ({m7.GetFloat(23, 5, 5):0} ft)", m7.GetFloat(23, 5, 5) == bFair.GetFloat(23, 5, 5));

        var w = Weather(cloud: 70, u: 3, v: -4);
        var v5 = Map(5, w, out _); var v8 = Map(8, w, out _);
        E($"v5 and v8: same types, v5 visibility in field 27 ({v5.GetFloat(27, 5, 5):0}), v8 in 28 ({v8.GetFloat(28, 5, 5):0})",
            Cells(v5).All(c => v5.Type(c.X, c.Y) == v8.Type(c.X, c.Y)) && v5.GetFloat(27, 5, 5) == v8.GetFloat(28, 5, 5) && v5.FieldCount == 28);

        foreach (int ver in new[] { 5, 8 })
        {
            var mw = Map(ver, Weather(cloud: 70, rainMmH: 3, cape: 2000, u: 3, v: -4, ceilingM: 900, visM: 3000), out _);
            string tmp = Path.Combine(Path.GetTempPath(), $"bmssuite-rw-{Guid.NewGuid():N}.fmap");
            try
            {
                File.WriteAllBytes(tmp, mw.ToBytes());
                var back = CC.WeatherMap.Read(tmp);
                E($"v{ver} imported map written and read back byte for byte (header drift {back.HeaderExtra[0]})", back.ToBytes().AsSpan().SequenceEqual(mw.ToBytes()) && back.Version == ver && back.HeaderExtra[0] == mw.HeaderExtra[0]);
            }
            finally { File.Delete(tmp); }
        }
        var m9 = Map(8, Weather(nanLat: 38.5), out var r9);
        var bKept = CC.WeatherBase.Load(kc, null, 8, 59, 59).Map(m9.Type(29, 29))!;
        E($"cells with no data keep their type's base-map pressure and are reported (cell 29,29 type {m9.Type(29, 29)}, {m9.Pressure(29, 29):0.0} hPa; {string.Join("; ", r9.Notes)})",
            r9.Notes.Any(n => n.Contains("no data")) && m9.Pressure(29, 29) == bKept.Pressure(29, 29) && m9.Pressure(29, 29) != 1013f);
        return fail;
    }

    /// <summary>A minimal GRIB2 message: 4 x 3 lat/lon grid (template 3.0), data template drt, no bitmap, no data bits.</summary>
    public static byte[] Message(int drt, int nbits, float reference)
    {
        var s = new List<byte>();
        void U(long v, int n) { for (int i = n - 1; i >= 0; i--) s.Add((byte)(v >> (8 * i))); }
        void Sec(int num, byte[] body) { U(body.Length + 5, 4); s.Add((byte)num); s.AddRange(body); }
        byte[] B(Action<Action<long, int>> fill) { var l = new List<byte>(); fill((v, n) => { for (int i = n - 1; i >= 0; i--) l.Add((byte)(v >> (8 * i))); }); return l.ToArray(); }
        s.AddRange("GRIB"u8.ToArray()); U(0, 2); s.Add(0); s.Add(2); U(0, 8); // length patched below
        Sec(1, B(w => { w(7, 2); w(0, 2); w(2, 1); w(1, 1); w(1, 1); w(2026, 2); w(12, 1); w(16, 1); w(0, 1); w(0, 1); w(0, 1); w(0, 1); w(1, 1); }));
        Sec(3, B(w => {
            w(0, 1); w(12, 4); w(0, 1); w(0, 1); w(0, 2); // source, npts, optional list, interpretation, template 3.0
            w(6, 1); w(0, 1); w(0, 4); w(0, 1); w(0, 4); w(0, 1); w(0, 4);
            w(4, 4); w(3, 4); w(0, 4); w(0, 4);
            w(10_000_000, 4); w(0, 4); w(48, 1); w(8_000_000, 4); w(3_000_000, 4); w(1_000_000, 4); w(1_000_000, 4); w(0, 1);
        }));
        Sec(4, B(w => { w(0, 2); w(0, 2); w(3, 1); w(1, 1); w(2, 1); w(0, 1); w(81, 1); w(0, 2); w(0, 1); w(1, 1); w(0, 4); w(101, 1); w(0, 1); w(0, 4); w(255, 1); w(0, 1); w(0, 4); }));
        Sec(5, B(w => {
            w(12, 4); w(drt, 2); w(BitConverter.SingleToUInt32Bits(reference), 4); w(0, 2); w(0, 2); w(nbits, 1); w(0, 1);
            w(1, 1); w(0, 1); w(0, 4); w(0, 4); w(0, 4); w(0, 1); w(0, 1); w(0, 4); w(0, 1); w(0, 4); w(0, 1); w(1, 1); w(1, 1);
        }));
        Sec(6, new byte[] { 255 });
        Sec(7, Array.Empty<byte>());
        s.AddRange("7777"u8.ToArray());
        var r = s.ToArray();
        long len = r.Length; for (int i = 0; i < 8; i++) r[8 + i] = (byte)(len >> (8 * (7 - i)));
        return r;
    }
}
