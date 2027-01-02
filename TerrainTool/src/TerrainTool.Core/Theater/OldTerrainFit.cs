using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using TerrainTool.Core.Geo;
using TerrainTool.Core.Project;

namespace TerrainTool.Core.Theater;

/// <summary>
/// Real centre and georeference of an old (pre New Terrain) add-on, which has no lat/lon anywhere. Its TERRAIN.BIL (1 km
/// heights) is matched against this project's own heightmap, made from real elevation data with any centre that overlaps the
/// old theater by half or so. A centre "fitted to the airbases" is only the middle of the airbases: on Add-On Pakistan it was
/// 370 km away from the centre the theater was drawn on.
/// Without a heightmap yet, EstimateFromAirbases gives a first centre from where the old add-on had its airbases.
/// </summary>
public static class OldTerrainFit
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    private const double FtToM = 0.3048;

    /// <param name="Warp">Old grid ↔ lat/lon, for Theater.SourceGeoref.</param>
    /// <param name="Matches">Places where old and real relief were recognised.</param>
    /// <param name="MissMedianKm">Miss on the matches left out of the fit (an honest check).</param>
    /// <param name="AirbaseShiftKm">Shift of the old objectives against the old terrain, from the real runways; null = not known.</param>
    public sealed record Result(double CenterLat, double CenterLon, TheaterWarp Warp, int Matches, double MissMedianKm, double MissP90Km,
                                (double East, double North)? AirbaseShiftKm, string OldTerrain, string Heightmap);

    /// <param name="MissMedianKm">How far the airbases are from their old place with this centre: old grids are often bent by kilometres.</param>
    public sealed record Estimate(double CenterLat, double CenterLon, int Airbases, double MissMedianKm);

    // ───────── which theaters ─────────

    /// <summary>TERRAIN.BIL of an old add-on, or null.</summary>
    public static string? FindOldTerrain(string oldTheater)
    {
        if (string.IsNullOrWhiteSpace(oldTheater)) return null;
        string root = Path.Combine(oldTheater, "TerrData");
        if (!Directory.Exists(root)) return null;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
        return Directory.EnumerateFiles(root, "TERRAIN.BIL", opt).FirstOrDefault();
    }

    /// <summary>True for an add-on with the old terrain only: no NewTerrain\Theater.txt to read its centre from.</summary>
    public static bool IsClassic(string oldTheater)
    {
        if (FindOldTerrain(oldTheater) == null) return false;
        var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };
        return !Directory.EnumerateFiles(Path.Combine(oldTheater, "TerrData"), "Theater.txt", opt).Any();
    }

    /// <summary>The project's heightmap made on the present grid (the largest one with at least a pixel per km), or null.</summary>
    public static string? FindHeightmap(TheaterProject p)
    {
        string outDir = Path.Combine(p.ProjectFolder, "Output");
        if (!Directory.Exists(outDir)) return null;
        return Directory.EnumerateDirectories(outDir, "TB_Input*").SelectMany(d => Directory.EnumerateFiles(d, p.Theater.Name + "_*.RAW"))
            .Where(f => Side(f) is int n && n >= p.Theater.SizeKm && n % p.Theater.SizeKm == 0 && !p.Theater.OlderThanGrid(f))
            .OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
    }

    /// <summary>Side of a square 16-bit raster without header, or null.</summary>
    private static int? Side(string file)
    {
        long px = new FileInfo(file).Length / 2;
        int n = (int)Math.Round(Math.Sqrt(px));
        return n > 0 && (long)n * n == px && new FileInfo(file).Length % 2 == 0 ? n : null;
    }

    // ───────── from the airbases, before there is a heightmap ─────────

    /// <summary>
    /// Centre from the airbases matched by name between the old add-on and the project's list (real lat/lon): the centre that
    /// puts them where the old add-on had them. Null with fewer than 4 pairs. Good enough to choose the data to download.
    /// </summary>
    public static Estimate? EstimateFromAirbases(TheaterProject p, IEnumerable<Airbase> real)
    {
        var old = AirbaseTargets.OldAirbases(p);
        var match = AirbaseTargets.Match(old, real);
        var pairs = old.Where(o => match.ContainsKey(o.CampId)).Select(o => (match[o.CampId].Lat, match[o.CampId].Lon, X: o.EastFt * FtToM, Y: o.NorthFt * FtToM)).ToList();
        if (pairs.Count < 4) return null;
        var (lat, lon, miss) = BestCenter(pairs, p.Theater);
        return new Estimate(lat, lon, pairs.Count, miss / 1000);
    }

    /// <summary>Centre of the plain BMS grid closest to the old positions (median shift brought to zero), and the median miss in metres.</summary>
    private static (double Lat, double Lon, double MissM) BestCenter(IReadOnlyList<(double Lat, double Lon, double X, double Y)> pts, TheaterConfig like)
    {
        double lat = pts.Average(q => q.Lat), lon = pts.Average(q => q.Lon), half = like.SizeMeters / 2, miss = 0;
        for (int it = 0; it < 15; it++)
        {
            var g = new TheaterConfig { SizeKm = like.SizeKm, MapSizePixels = like.MapSizePixels, ScaleFactor = like.ScaleFactor, CenterLat = lat, CenterLon = lon }.CreateGrid();
            var d = pts.Select(q => { var (x, y) = g.ToTheater(q.Lat, q.Lon); return (X: x - q.X, Y: y - q.Y); }).ToList();
            double dx = Median(d.Select(q => q.X)), dy = Median(d.Select(q => q.Y));
            miss = Median(d.Select(q => Math.Sqrt((q.X - dx) * (q.X - dx) + (q.Y - dy) * (q.Y - dy))));
            (lat, lon) = g.ToLatLon(half + dx, half + dy);
        }
        return (lat, lon, miss);
    }

    private static double Median(IEnumerable<double> v) { var s = v.Order().ToArray(); return s.Length == 0 ? 0 : s[s.Length / 2]; }

    // ───────── from the terrain ─────────

    /// <summary>Matches the old terrain of a project with its heightmap.</summary>
    public static Result Fit(TheaterProject p, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string bil = FindOldTerrain(p.OldTheaterFolder) ?? throw new InvalidOperationException("No TERRAIN.BIL in the old theater's folder");
        string raw = FindHeightmap(p) ?? throw new InvalidOperationException("No heightmap made with the present centre: run the Heightmap step (tab 4) first");
        var shift = (Func<TheaterWarp, (double, double)?>)(w => AirbaseShift(p, w));
        return Fit(bil, raw, p.Theater, shift, progress, ct);
    }

    /// <param name="grid">The grid the heightmap was made on.</param>
    public static Result Fit(string oldBil, string heightmap, TheaterConfig grid, Func<TheaterWarp, (double East, double North)?>? airbaseShift = null,
                             IProgress<double>? progress = null, CancellationToken ct = default)
    {
        int n = grid.SizeKm;
        var a = Relief(ReadKm(oldBil, n, ct), n); progress?.Report(0.05);
        var b = Relief(ReadKm(heightmap, n, ct), n); progress?.Report(0.35);
        var (gx, gy) = GlobalShift(a, b, n, ct); progress?.Report(0.45);

        // wide search around the global shift, then a fine one around the shape it gives (old grids are bent by tens of km)
        var wide = LocalMatches(a, b, n, 64, 48, 48, (_, _) => (gx, gy), ct);
        if (wide.Count < 12) throw new InvalidOperationException($"The old terrain was not recognised on this heightmap ({wide.Count} places): the present centre is too far from the real one, or the theater's size is not {n} km");
        progress?.Report(0.75);
        double c = n / 2.0;
        int dw = wide.Count >= 60 ? 3 : 1;
        var px = RobustFit(dw, wide.Select(m => ((m.OldE - c) * 1000, (m.OldN - c) * 1000, m.OldE - m.NewE, m.OldN - m.NewN)).ToList(), 0.5);
        var fine = LocalMatches(a, b, n, 40, 32, 10, (e, nn) => (px.U((e - c) * 1000, (nn - c) * 1000), px.V((e - c) * 1000, (nn - c) * 1000)), ct);
        if (fine.Count < 12) throw new InvalidOperationException($"Too few places recognised between the old and the real terrain ({fine.Count})");
        progress?.Report(0.9);

        // places → lat/lon through the grid of the heightmap
        var g = grid.CreateGrid();
        var pts = fine.Select(m => { var (la, lo) = g.ToLatLon(m.NewE * 1000, m.NewN * 1000); return (Lat: la, Lon: lo, X: m.OldE * 1000, Y: m.OldN * 1000); }).ToList();
        var (clat, clon, _) = BestCenter(pts, grid);
        clat = Math.Round(clat, 4); clon = Math.Round(clon, 4);

        var tm = new TransverseMercator(clon, 1.0);
        double n0 = tm.Forward(clat, clon).Y;
        var tp = pts.Select(q => { var (e, nn) = tm.Forward(q.Lat, q.Lon); return (e, nn - n0, q.X, q.Y); }).ToList();
        // a quarter of the places stays out to judge each degree; a higher one only when clearly better
        var train = tp.Where((_, i) => i % 4 != 0).ToList(); var test = tp.Where((_, i) => i % 4 == 0).ToList();
        (int Deg, double Med, double P90) best = (0, double.MaxValue, 0);
        foreach (int deg in new[] { 1, 3, 5 })
        {
            if (train.Count < 6 * Terms(deg)) break;
            var f = RobustFit(deg, train, 200);
            var miss = test.Select(q => Dist(f.U(q.Item1, q.Item2) - q.X, f.V(q.Item1, q.Item2) - q.Y)).Order().ToList();
            double med = miss[miss.Count / 2], p90 = miss[(int)(miss.Count * 0.9)];
            if (med < best.Med * 0.9) best = (deg, med, p90);
        }
        if (best.Deg == 0) throw new InvalidOperationException($"Too few places recognised between the old and the real terrain ({fine.Count})");
        var fwd = RobustFit(best.Deg, tp, 200);

        // way back: fitted on the way forward over the theater and a small margin, so that both agree
        var back = new List<(double, double, double, double)>();
        double half = grid.SizeMeters / 2, reach = half * 1.12;
        for (int i = 0; i <= 60; i++)
            for (int j = 0; j <= 60; j++)
            {
                double e = -reach + 2 * reach * i / 60, nn = -reach + 2 * reach * j / 60, x = fwd.U(e, nn), y = fwd.V(e, nn);
                if (Math.Abs(x - half) < half * 1.04 && Math.Abs(y - half) < half * 1.04) back.Add((x - half, y - half, e, nn));
            }
        var inv = LeastSquares(best.Deg, back);
        var warp = new TheaterWarp
        {
            BaseLat0 = clat, BaseLon0 = clon, Degree = best.Deg, FwdOrigin = new double[] { 0, 0 }, InvOrigin = new[] { half, half },
            FwdU = fwd.Cu, FwdV = fwd.Cv, InvU = inv.Cu, InvV = inv.Cv,
        };
        var s = airbaseShift?.Invoke(warp);
        if (s is { } sh)
        {
            // the objectives were not exactly on the old terrain: what has to be carried over are the objectives
            warp.FwdU[0] += sh.East * 1000; warp.FwdV[0] += sh.North * 1000;
            warp.InvOrigin = new[] { half + sh.East * 1000, half + sh.North * 1000 };
        }
        warp.Description = $"Old add-on grid: TM {clon.ToString("0.####", Ci)}E/{clat.ToString("0.####", Ci)}N + degree-{best.Deg} polynomial, fitted on the old TERRAIN.BIL vs the project's heightmap ({fine.Count} places)"
                         + (s is { } q2 ? string.Create(Ci, $" + shift of the objectives {q2.East:0.00}/{q2.North:0.00} km from the real runways") : "");
        progress?.Report(1);
        return new Result(clat, clon, warp, fine.Count, best.Med / 1000, best.P90 / 1000, s, oldBil, heightmap);
    }

    /// <summary>Median of old position minus where the georeference puts the real runway (km), with 5 airbases or more in airbase_targets.csv.</summary>
    private static (double East, double North)? AirbaseShift(TheaterProject p, TheaterWarp w)
    {
        var pairs = SourceGridFit.PairsFromProject(p, new List<string>());
        if (pairs.Count < 5) return null;
        var d = pairs.Select(q => { var (x, y) = w.Forward(q.Lat, q.Lon); return (E: q.OldEastFt * FtToM - x, N: q.OldNorthFt * FtToM - y); }).ToList();
        return (Median(d.Select(q => q.E)) / 1000, Median(d.Select(q => q.N)) / 1000);
    }

    // ───────── rasters ─────────

    /// <summary>Square 16-bit raster averaged to one value per km, row 0 = north.</summary>
    private static float[] ReadKm(string file, int n, CancellationToken ct)
    {
        int side = Side(file) ?? throw new InvalidDataException($"{Path.GetFileName(file)}: not a square 16-bit raster");
        if (side % n != 0) throw new InvalidDataException($"{Path.GetFileName(file)}: {side}×{side} does not fit a theater of {n} km (check the theater size)");
        int f = side / n, step = Math.Max(1, f / 8);   // 8 rows per km are plenty
        var res = new float[n * n];
        using var h = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        Parallel.For(0, n, new ParallelOptions { CancellationToken = ct }, () => new byte[side * 2], (r, _, buf) =>
        {
            int rows = 0; var acc = new long[n];
            for (int k = 0; k < f; k += step, rows++)
            {
                long at = ((long)r * f + k) * side * 2; int got = 0;
                while (got < buf.Length) { int m = RandomAccess.Read(h, buf.AsSpan(got), at + got); if (m == 0) throw new EndOfStreamException(file); got += m; }
                var v = MemoryMarshal.Cast<byte, short>(buf);
                for (int x = 0; x < side; x++) acc[x / f] += v[x];
            }
            for (int x = 0; x < n; x++) res[r * n + x] = (float)(acc[x] / (double)(rows * f));
            return buf;
        }, _ => { });
        return res;
    }

    /// <summary>Shape of the relief: square root of the height minus its surroundings, so units (ft, m) and base level don't matter.</summary>
    private static float[] Relief(float[] h, int n)
    {
        var s = new float[h.Length];
        for (int i = 0; i < s.Length; i++) s[i] = MathF.Sqrt(Math.Max(h[i], 0));
        var low = Blur(s, n, 8);
        const int edge = 24;
        double sum2 = 0;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int i = y * n + x;
                s[i] = y < edge || x < edge || y >= n - edge || x >= n - edge ? 0 : s[i] - low[i];
                sum2 += s[i] * (double)s[i];
            }
        float sd = (float)Math.Sqrt(sum2 / s.Length);
        if (sd < 1e-6f) throw new InvalidDataException("The terrain is flat: nothing to recognise");
        for (int i = 0; i < s.Length; i++) s[i] = Math.Clamp(s[i] / sd, -3, 3);
        return s;
    }

    private static float[] Blur(float[] a, int n, double sigma)
    {
        int r = (int)(3 * sigma);
        var k = Enumerable.Range(-r, 2 * r + 1).Select(i => (float)Math.Exp(-0.5 * i * i / (sigma * sigma))).ToArray();
        float ks = k.Sum(); for (int i = 0; i < k.Length; i++) k[i] /= ks;
        var t = new float[a.Length]; var o = new float[a.Length];
        Parallel.For(0, n, y =>
        {
            for (int x = 0; x < n; x++) { float s = 0; for (int i = -r; i <= r; i++) s += k[i + r] * a[y * n + Math.Clamp(x + i, 0, n - 1)]; t[y * n + x] = s; }
        });
        Parallel.For(0, n, y =>
        {
            for (int i = -r; i <= r; i++) { int yy = Math.Clamp(y + i, 0, n - 1); float w = k[i + r]; for (int x = 0; x < n; x++) o[y * n + x] += w * t[yy * n + x]; }
        });
        return o;
    }

    // ───────── matching ─────────

    /// <summary>Old minus new position in km (east, north) of the whole terrain: every shift up to half the theater, on 4 km cells.</summary>
    private static (double East, double North) GlobalShift(float[] a, float[] b, int n, CancellationToken ct)
    {
        const int f = 4; int m = n / f, max = m / 2;
        float[] Small(float[] s)
        {
            var o = new float[m * m];
            for (int y = 0; y < m * f; y++) for (int x = 0; x < m * f; x++) o[y / f * m + x / f] += MathF.Abs(s[y * n + x]);
            // how rugged each cell is, against its surroundings: steadier than heights when the two grids are bent
            var low = Blur(o, m, 8);
            for (int i = 0; i < o.Length; i++) o[i] -= low[i];
            return o;
        }
        var A = Small(a); var B = Small(b);
        int w = 2 * max + 1;
        var score = new double[w * w];
        Parallel.For(-max, max + 1, new ParallelOptions { CancellationToken = ct }, dy =>
        {
            for (int dx = -max; dx <= max; dx++)
            {
                // old(y, x) against new(y - dy, x - dx)
                int y0 = Math.Max(0, dy), y1 = Math.Min(m, m + dy), x0 = Math.Max(0, dx), len = m - Math.Abs(dx);
                double ab = 0, aa = 0, bb = 0;
                for (int y = y0; y < y1; y++)
                {
                    var (p, q, r) = Dot3(A.AsSpan(y * m + x0, len), B.AsSpan((y - dy) * m + x0 - dx, len));
                    ab += p; aa += q; bb += r;
                }
                double overlap = (double)(y1 - y0) * len / (m * m);
                score[(dy + max) * w + dx + max] = aa > 0 && bb > 0 ? ab / Math.Sqrt(aa * bb) * Math.Sqrt(overlap) : 0;
            }
        });
        int at = Array.IndexOf(score, score.Max());
        int by = at / w - max, bx = at % w - max;
        return (bx * f, -by * f);
    }

    private static (float AB, float AA, float BB) Dot3(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a); var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        Vector<float> p = default, q = default, r = default;
        for (int i = 0; i < va.Length; i++) { p += va[i] * vb[i]; q += va[i] * va[i]; r += vb[i] * vb[i]; }
        float ab = Vector.Sum(p), aa = Vector.Sum(q), bb = Vector.Sum(r);
        for (int i = va.Length * Vector<float>.Count; i < a.Length; i++) { ab += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        return (ab, aa, bb);
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a); var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        Vector<float> p = default;
        for (int i = 0; i < va.Length; i++) p += va[i] * vb[i];
        float s = Vector.Sum(p);
        for (int i = va.Length * Vector<float>.Count; i < a.Length; i++) s += a[i] * b[i];
        return s;
    }

    /// <summary>Same place in the old and the new terrain, km from the south-west corner.</summary>
    private readonly record struct Place(double OldE, double OldN, double NewE, double NewN);

    /// <summary>
    /// Squares of the old terrain (2·half km) looked for in the new one within ±search km of the predicted place (old minus new,
    /// km east/north), by normalised correlation; kept above 0.5, when not on the edge of the search.
    /// </summary>
    private static List<Place> LocalMatches(float[] a, float[] b, int n, int half, int step, int search, Func<double, double, (double E, double N)> shift, CancellationToken ct)
    {
        // running sums of the new terrain, for the normalisation of every position
        int w = n + 1;
        var s1 = new double[w * w]; var s2 = new double[w * w];
        for (int y = 0; y < n; y++)
        {
            double r1 = 0, r2 = 0;
            for (int x = 0; x < n; x++)
            {
                double v = b[y * n + x]; r1 += v; r2 += v * v;
                s1[(y + 1) * w + x + 1] = s1[y * w + x + 1] + r1; s2[(y + 1) * w + x + 1] = s2[y * w + x + 1] + r2;
            }
        }
        int k = 2 * half; double cells = (double)k * k;
        double Win(double[] s, int y, int x) => s[(y + k) * w + x + k] - s[y * w + x + k] - s[(y + k) * w + x] + s[y * w + x];
        var centers = new List<(int Y, int X)>();
        for (int cy = half; cy < n - half; cy += step) for (int cx = half; cx < n - half; cx += step) centers.Add((cy, cx));
        var res = new Place?[centers.Count];
        Parallel.For(0, centers.Count, new ParallelOptions { CancellationToken = ct }, i =>
        {
            var (cy, cx) = centers[i];
            var t = new float[k * k]; double mean = 0;
            for (int y = 0; y < k; y++) { a.AsSpan((cy - half + y) * n + cx - half, k).CopyTo(t.AsSpan(y * k)); }
            foreach (float v in t) mean += v; mean /= cells;
            double tt = 0; for (int j = 0; j < t.Length; j++) { t[j] -= (float)mean; tt += t[j] * (double)t[j]; }
            if (tt / cells < 0.15 * 0.15) return;   // sea or plain: nothing to recognise
            var (se, sn) = shift(cx, n - cy);
            int ox = cx - half - (int)Math.Round(se), oy = cy - half + (int)Math.Round(sn), q = 2 * search + 1;
            if (oy - search < 0 || ox - search < 0 || oy + search + k > n || ox + search + k > n) return;
            var nc = new double[q * q]; int best = 0;
            for (int dy = 0; dy < q; dy++)
                for (int dx = 0; dx < q; dx++)
                {
                    int y0 = oy - search + dy, x0 = ox - search + dx;
                    double m1 = Win(s1, y0, x0), var = Win(s2, y0, x0) - m1 * m1 / cells;
                    if (var < 1e-3 * cells) continue;
                    double d = 0;
                    for (int y = 0; y < k; y++) d += Dot(t.AsSpan(y * k, k), b.AsSpan((y0 + y) * n + x0, k));
                    nc[dy * q + dx] = d / Math.Sqrt(var * tt);
                    if (nc[dy * q + dx] > nc[best]) best = dy * q + dx;
                }
            int by = best / q, bx = best % q; double top = nc[best];
            if (top < 0.5 || by == 0 || bx == 0 || by == q - 1 || bx == q - 1) return;
            static double Peak(double l, double m, double r) { double d = l - 2 * m + r; return Math.Abs(d) < 1e-12 ? 0 : Math.Clamp(0.5 * (l - r) / d, -0.5, 0.5); }
            double fy = oy - search + by + half + Peak(nc[best - q], top, nc[best + q]), fx = ox - search + bx + half + Peak(nc[best - 1], top, nc[best + 1]);
            res[i] = new Place(cx, n - cy, fx, n - fy);
        });
        return res.Where(r => r != null).Select(r => r!.Value).ToList();
    }

    // ───────── polynomials (terms e^i·n^j, i = 0..degree, j = 0..degree-i, as TheaterWarp) ─────────

    private static double Dist(double x, double y) => Math.Sqrt(x * x + y * y);
    private static int Terms(int d) => (d + 1) * (d + 2) / 2;

    private sealed record Poly(int Degree, double[] Cu, double[] Cv)
    {
        public double U(double e, double n) => Eval(Cu, e, n);
        public double V(double e, double n) => Eval(Cv, e, n);
        private double Eval(double[] c, double e, double n)
        {
            double s = 0; int k = 0;
            for (int i = 0; i <= Degree; i++) for (int j = 0; j <= Degree - i; j++) s += c[k++] * Math.Pow(e, i) * Math.Pow(n, j);
            return s;
        }
    }

    /// <summary>Least squares leaving out the places far off the others (wrong matches), fitted again until it settles.</summary>
    private static Poly RobustFit(int degree, List<(double E, double N, double U, double V)> pts, double floor)
    {
        var use = pts; Poly f = LeastSquares(degree, use);
        for (int it = 0; it < 15; it++)
        {
            var miss = pts.Select(q => Dist(f.U(q.E, q.N) - q.U, f.V(q.E, q.N) - q.V)).ToList();
            double limit = 4 * Median(miss) + floor;
            var next = pts.Where((_, i) => miss[i] <= limit).ToList();
            if (next.Count < 2 * Terms(degree) || next.Count == use.Count && next.SequenceEqual(use)) break;
            use = next; f = LeastSquares(degree, use);
        }
        return f;
    }

    /// <summary>Positions in metres, solved in units of 1000 km so that the fifth degree stays well conditioned.</summary>
    private static Poly LeastSquares(int degree, List<(double E, double N, double U, double V)> pts)
    {
        const double unit = 1e6; int m = Terms(degree);
        if (pts.Count < m) throw new InvalidOperationException("Too few places for the fit");
        var ata = new double[m, m + 2]; var row = new double[m]; var pw = new int[m];
        foreach (var (e, n, u, v) in pts)
        {
            int k = 0;
            for (int i = 0; i <= degree; i++) for (int j = 0; j <= degree - i; j++) { pw[k] = i + j; row[k++] = Math.Pow(e / unit, i) * Math.Pow(n / unit, j); }
            for (int r = 0; r < m; r++) { for (int c = 0; c < m; c++) ata[r, c] += row[r] * row[c]; ata[r, m] += row[r] * u; ata[r, m + 1] += row[r] * v; }
        }
        for (int c = 0; c < m; c++)
        {
            int p = c; for (int r = c + 1; r < m; r++) if (Math.Abs(ata[r, c]) > Math.Abs(ata[p, c])) p = r;
            if (Math.Abs(ata[p, c]) < 1e-12) throw new InvalidOperationException("The places recognised are in a line or too close: no fit");
            if (p != c) for (int k = 0; k < m + 2; k++) (ata[c, k], ata[p, k]) = (ata[p, k], ata[c, k]);
            for (int r = 0; r < m; r++) if (r != c) { double f = ata[r, c] / ata[c, c]; if (f != 0) for (int k = c; k < m + 2; k++) ata[r, k] -= f * ata[c, k]; }
        }
        double S(int k) => Math.Pow(unit, -pw[k]);
        return new Poly(degree, Enumerable.Range(0, m).Select(k => ata[k, m] / ata[k, k] * S(k)).ToArray(), Enumerable.Range(0, m).Select(k => ata[k, m + 1] / ata[k, k] * S(k)).ToArray());
    }
}
