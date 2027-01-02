using System.Diagnostics;
using TerrainTool.Core.Project;
using TerrainTool.Core.Theater;

/// <summary>Centre of an old theater from its terrain, and terrain data marked as made before the centre changed.</summary>
static class OldTerrainFitTests
{
    public static int Run()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} old terrain: {what}"); }
        string tmp = Directory.CreateTempSubdirectory("oldTerrain").FullName;
        try
        {
            // a made-up country: the old theater drawn on 40N 20E and a little bent, the heightmap made on a centre 150 km away
            var real = new TheaterConfig { Name = "T", SizeKm = 1024, MapSizePixels = 1024, CenterLat = 40, CenterLon = 20 };
            var wrong = new TheaterConfig { Name = "T", SizeKm = 1024, MapSizePixels = 1024, CenterLat = 41, CenterLon = 21.2 };
            var gr = real.CreateGrid(); var gw = wrong.CreateGrid();
            static double H(double lat, double lon)
            {
                double x = lon * 85, y = lat * 111, s = 0;
                for (int k = 0; k < 24; k++) { double a = k * 2.399963, f = 0.035 + 0.011 * k; s += Math.Sin((x * Math.Cos(a) + y * Math.Sin(a)) * f + k * k) / (1 + 0.1 * k); }
                return 1500 + 300 * s;
            }
            (double X, double Y) Bend(double x, double y) => (x + 6000 * Math.Sin(y / 400000), y + 5000 * Math.Cos(x / 350000));
            void Write(string f, Func<double, double, (double, double)> at)
            {
                var b = new byte[1024 * 1024 * 2];
                Parallel.For(0, 1024, r => { for (int c = 0; c < 1024; c++) { var (la, lo) = at((c + 0.5) * 1000, (1023.5 - r) * 1000); BitConverter.TryWriteBytes(b.AsSpan((r * 1024 + c) * 2), (short)Math.Clamp(H(la, lo), 0, 9000)); } });
                File.WriteAllBytes(f, b);
            }
            string old = Path.Combine(tmp, "Add-On Old"); Directory.CreateDirectory(Path.Combine(old, "TerrData", "terrain"));
            string bil = Path.Combine(old, "TerrData", "terrain", "TERRAIN.BIL");
            Write(bil, (x, y) => { var (u, v) = Bend(x, y); return gr.ToLatLon(u, v); });
            var p = new TheaterProject { ProjectFolder = Path.Combine(tmp, "P"), OldTheaterFolder = old, Theater = wrong };
            string inDir = Path.Combine(p.ProjectFolder, "Output", "TB_Input"); Directory.CreateDirectory(inDir);
            E("old terrain without NewTerrain is a classic theater", OldTerrainFit.IsClassic(old) && !OldTerrainFit.IsClassic(tmp) && !OldTerrainFit.IsClassic(""));
            E("no heightmap yet", OldTerrainFit.FindHeightmap(p) == null);
            string raw = Path.Combine(inDir, "T_1024.RAW");
            Write(raw, (x, y) => gw.ToLatLon(x, y));
            E("heightmap found", OldTerrainFit.FindHeightmap(p) == raw);
            var r = OldTerrainFit.Fit(p);
            E($"centre {r.CenterLat} {r.CenterLon} for 40 20, {r.Matches} places, miss {r.MissMedianKm:0.00} km", Math.Abs(r.CenterLat - 40) < 0.08 && Math.Abs(r.CenterLon - 20) < 0.08);
            double worst = 0, trip = 0;
            for (int i = 1; i < 8; i++) for (int j = 1; j < 8; j++)
            {
                double x = i * 128000, y = j * 128000; var (u, v) = Bend(x, y); var (la, lo) = gr.ToLatLon(u, v);
                var (fx, fy) = r.Warp.Forward(la, lo); worst = Math.Max(worst, Math.Sqrt((fx - x) * (fx - x) + (fy - y) * (fy - y)));
                var (bla, blo) = r.Warp.Inverse(x, y); var (tx, ty) = r.Warp.Forward(bla, blo); trip = Math.Max(trip, Math.Sqrt((tx - x) * (tx - x) + (ty - y) * (ty - y)));
            }
            E($"old grid → ground: worst {worst:0} m; there and back {trip:0} m", worst < 1000 && trip < 300);

            // the centre changed: what was made before is outdated, also after saving and opening again
            string file = Path.Combine(p.ProjectFolder, "P.ttproj");
            File.SetLastWriteTimeUtc(raw, DateTime.UtcNow.AddMinutes(-5));
            p.Save(file);
            E("first save marks nothing", p.Theater.GridChangedUtc == null && GridOutdated.Files(p).Count == 0);
            var q = TheaterProject.Load(file); q.Theater.DisplayName = "x"; q.Save(file);
            E("a change that is not the grid marks nothing", q.Theater.GridChangedUtc == null);
            q = TheaterProject.Load(file); q.Theater.CenterLat = 40; q.Save(file);
            E("a new centre marks the heightmap", TheaterProject.Load(file) is { } q2 && q2.Theater.GridChangedUtc != null && GridOutdated.Files(q2).SequenceEqual(new[] { raw }) && OldTerrainFit.FindHeightmap(q2) == null);
            string tb = Path.Combine(p.ProjectFolder, "Output", "TB_Output", "Heightmap.raw"), cmp = Path.Combine(p.ProjectFolder, "Output", "WaterDem", "Compare", "diff.raw");
            foreach (var f in new[] { tb, cmp }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, ""); File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-5)); }
            bool byTb = GridOutdated.Files(q).Contains(tb); q.Theater.Description = "y"; q.UseToolWaterDem = true;
            E("only the water maps in use count", byTb && GridOutdated.Files(q).SequenceEqual(new[] { raw }));
            var at = q.Theater.GridChangedUtc; q.Save(file);
            E("saving again does not move the date", q.Theater.GridChangedUtc == at);
            File.SetLastWriteTimeUtc(raw, DateTime.UtcNow.AddSeconds(5));
            E("made again: up to date", GridOutdated.Files(TheaterProject.Load(file)).Count == 0);
            // a project saved by an older version has no key: opening and changing the size still marks
            File.WriteAllText(file, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "\"(GridKey|GridChangedUtc)\":[^,]*,", ""));
            q = TheaterProject.Load(file); bool none = q.Theater.GridChangedUtc == null; q.Save(file); none &= q.Theater.GridChangedUtc == null; q.Theater.SizeKm = 2048; q.Save(file);
            E("project of an older version", none && q.Theater.GridChangedUtc != null);
        }
        finally { Directory.Delete(tmp, true); }
        return fail;
    }

    /// <summary>On a real old theater: CoreTest --old-terrain TERRAIN.BIL heightmap.RAW sizeKm lat lon (centre the heightmap was made with).</summary>
    public static int Real(string bil, string raw, int km, double lat, double lon)
    {
        var t = Stopwatch.StartNew();
        var r = OldTerrainFit.Fit(bil, raw, new TheaterConfig { SizeKm = km, CenterLat = lat, CenterLon = lon });
        Console.WriteLine($"centre {r.CenterLat} {r.CenterLon}; {r.Matches} places, miss median {r.MissMedianKm:0.00} km, 90% under {r.MissP90Km:0.00} km, degree {r.Warp.Degree}, {t.Elapsed.TotalSeconds:0.0} s");
        return 0;
    }
}
