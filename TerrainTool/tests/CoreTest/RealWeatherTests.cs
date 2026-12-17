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
        return fail;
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
            foreach (var d in new[] { cache2, cache3, cache4 }) if (Directory.Exists(d)) Directory.Delete(d, true);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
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
