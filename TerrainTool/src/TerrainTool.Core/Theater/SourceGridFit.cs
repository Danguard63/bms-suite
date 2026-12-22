using System.Globalization;
using System.Text.RegularExpressions;
using TerrainTool.Core.Geo;
using TerrainTool.Core.Project;

namespace TerrainTool.Core.Theater;

/// <summary>
/// Old add-on grid from its airbases: when an old theater's objectives come out shifted on the new terrain, the old add-on
/// used another grid than this theater. Each airbase of airbase_targets.csv gives a pair: where the old add-on put its main
/// runway (old grid, feet) and where the real runway is (lat/lon). A polynomial fitted on the pairs (degree 1 = shift,
/// rotation and scale; 2 or 3 also bend) becomes Theater.SourceGeoref, the same form as a georeference fitted on the terrain:
/// Run Objects then carries every objective and campaign unit over through lat/lon, all together.
/// </summary>
public static class SourceGridFit
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    private const double FtToM = 0.3048;

    /// <param name="OldNorthFt">Old grid, BMS feet north (PositionX of CampObjData).</param>
    /// <param name="OldEastFt">Old grid, BMS feet east (PositionY).</param>
    /// <param name="FromRunway">True when the old position is the centre of the layout's main runway, false the objective's own centre.</param>
    public sealed record Pair(int Id, string Name, double OldNorthFt, double OldEastFt, double Lat, double Lon, string Source, bool FromRunway);

    public sealed record Result(TheaterWarp Warp, int Degree, double[] ResidualM, double RmsM, double MaxM, double? LeaveOneOutRmsM,
                                double ScaleEast, double ScaleNorth, double RotationDeg);

    /// <summary>Number of polynomial terms for a degree: 3, 6, 10.</summary>
    public static int Terms(int degree) => (degree + 1) * (degree + 2) / 2;

    /// <summary>Fewest airbases for a degree: one more than its terms, so a wrong base shows up in the residuals.</summary>
    public static int MinPairs(int degree) => degree == 1 ? 3 : Terms(degree) + 2;

    /// <summary>
    /// Pairs from a conversion project: the old add-on's Campaign\CampObjData.XML (position and heading of every objective),
    /// the old layouts (main runway of each airbase) and airbase_targets.csv (the real runway ends, lat/lon).
    /// </summary>
    public static List<Pair> PairsFromProject(TheaterProject p, List<string> log)
    {
        var res = new List<Pair>();
        string oldCamp = Path.Combine(p.OldTheaterFolder, "Campaign", "CampObjData.XML");
        string targets = Path.Combine(p.ProjectFolder, "airbase_targets.csv");
        if (!File.Exists(oldCamp)) { log.Add($"Not found: {oldCamp}"); return res; }
        if (!File.Exists(targets)) { log.Add("No airbase_targets.csv in the project: it lists the real runways. 'Runways from the airbase list…' makes it from the airbases of Terrain Tool's tab 2."); return res; }

        var old = new Dictionary<int, (string Name, int Ocd, double H, double N, double E)>();
        foreach (Match m in Regex.Matches(File.ReadAllText(oldCamp), @"<CampObj CampId=""(\d+)"">(.*?)</CampObj>", RegexOptions.Singleline))
        {
            string b = m.Groups[2].Value;
            string G(string t) { var x = Regex.Match(b, $"<{t}>(.*?)</{t}>", RegexOptions.Singleline); return x.Success ? x.Groups[1].Value.Trim() : ""; }
            if (!double.TryParse(G("PositionX"), NumberStyles.Float, Ci, out double n) || !double.TryParse(G("PositionY"), NumberStyles.Float, Ci, out double e)) continue;
            double.TryParse(G("Heading"), NumberStyles.Float, Ci, out double h);
            int.TryParse(G("OcdIndex"), NumberStyles.Integer, Ci, out int ocd);
            old[int.Parse(m.Groups[1].Value, Ci)] = (G("CampName"), ocd, h, n, e);
        }

        var lines = File.ReadAllLines(targets);
        if (lines.Length < 2) { log.Add("airbase_targets.csv is empty"); return res; }
        var head = lines[0].TrimStart('﻿').Split(';').Select(h => h.Trim().ToLowerInvariant()).ToList();
        int cId = head.IndexOf("campid"), c1 = head.IndexOf("lelat"), c2 = head.IndexOf("lelon"), c3 = head.IndexOf("helat"), c4 = head.IndexOf("helon");
        int cIcao = head.IndexOf("icao"), cNote = head.IndexOf("note");
        if (cId < 0 || c1 < 0 || c2 < 0 || c3 < 0 || c4 < 0) { log.Add("airbase_targets.csv: CampId/LeLat/LeLon/HeLat/HeLon columns missing"); return res; }
        string layouts = Path.Combine(p.OldTheaterFolder, "Terrdata", "Objects", "ObjectiveRelatedData");
        int noOld = 0;
        foreach (var l in lines.Skip(1))
        {
            var f = l.Split(';');
            if (f.Length <= new[] { cId, c1, c2, c3, c4 }.Max() || !int.TryParse(f[cId], NumberStyles.Integer, Ci, out int id)) continue;
            if (!double.TryParse(f[c1], NumberStyles.Float, Ci, out double la1) || !double.TryParse(f[c2], NumberStyles.Float, Ci, out double lo1)
                || !double.TryParse(f[c3], NumberStyles.Float, Ci, out double la2) || !double.TryParse(f[c4], NumberStyles.Float, Ci, out double lo2)) continue;
            if (!old.TryGetValue(id, out var o)) { noOld++; continue; }
            // centre of the old main runway: the layout's longest runway turned by the objective's heading (as the editor draws it)
            double on = o.N, oe = o.E; bool fromRunway = false;
            string dir = Path.Combine(layouts, $"OCD_{o.Ocd:00000}");
            if (Directory.Exists(dir))
            {
                var rw = TerrainTool.Core.Dds.ObjectsJob.LayoutRunways(dir).Where(r => r.Len >= 2500).ToList();
                if (rw.Count > 0)
                {
                    var r = rw.MaxBy(x => x.Len);
                    double hr = o.H * Math.PI / 180, ch = Math.Cos(hr), sh = Math.Sin(hr);
                    on = o.N + r.X * ch - r.Y * sh; oe = o.E + r.X * sh + r.Y * ch; fromRunway = true;
                }
            }
            string src = AirbaseTargets.SourceLabel(cNote >= 0 && cNote < f.Length ? f[cNote] : "", cIcao >= 0 && cIcao < f.Length ? f[cIcao] : "");
            res.Add(new Pair(id, o.Name, on, oe, (la1 + la2) / 2, (lo1 + lo2) / 2, src, fromRunway));
        }
        log.Add($"{res.Count} airbases with an old position and a real runway ({res.Count(x => x.FromRunway)} from the old main runway, the others from the objective's centre)"
                + (noOld > 0 ? $"; {noOld} rows of airbase_targets.csv not in the old add-on's CampObjData" : ""));
        return res;
    }

    /// <summary>What to start from: the degree, the pairs out of line to leave out, the leave-one-out miss of the others, and that of the other degrees.</summary>
    public sealed record Advice(int Degree, List<Pair> Out, double LooM, List<(int Degree, double LooM)> Others);

    /// <summary>
    /// For each degree the pairs allow: leaves out those that miss by over 3 times the median (and 500 m), fitting again until
    /// nothing changes; then the degree whose leave-one-out is lowest, a higher one only when clearly better (10%). With few
    /// pairs, or when over a third would go, none is left out: there is no telling which are wrong. Null with too few pairs.
    /// </summary>
    public static Advice? Recommend(IReadOnlyList<Pair> pairs, double baseLat, double baseLon)
    {
        var all = new List<(int Degree, List<Pair> Out, double Loo)>();
        foreach (int d in new[] { 1, 2, 3 })
        {
            if (pairs.Count < MinPairs(d)) continue;
            try
            {
                var use = pairs.ToList();
                for (int i = 0; i < 20 && pairs.Count >= MinPairs(d) + 3; i++)
                {
                    var w = Fit(use, d, baseLat, baseLon, false).Warp;
                    var miss = pairs.Select(q => Miss(w, q)).ToList();
                    double limit = Math.Max(500, 3 * miss.Order().ElementAt(miss.Count / 2));
                    var next = pairs.Where((_, k) => miss[k] <= limit).ToList();
                    if (next.Count < Math.Max(MinPairs(d), pairs.Count * 2 / 3)) { use = pairs.ToList(); break; }
                    if (next.SequenceEqual(use)) break;
                    use = next;
                }
                if (Fit(use, d, baseLat, baseLon).LeaveOneOutRmsM is double loo) all.Add((d, pairs.Except(use).ToList(), loo));
            }
            catch (InvalidOperationException) { }   // pairs in a line or too close: this degree can't be fitted
        }
        if (all.Count == 0) return null;
        var best = all[0];
        foreach (var a in all.Skip(1)) if (a.Loo < best.Loo * 0.9) best = a;
        // on a perfect fit the figures are rounding noise: the lowest degree under a metre is the one
        if (all.FirstOrDefault(a => a.Loo < 1) is { Degree: > 0 } exact) best = exact;
        return new Advice(best.Degree, best.Out, best.Loo, all.Where(a => a.Degree != best.Degree).Select(a => (a.Degree, a.Loo)).ToList());
    }

    /// <summary>
    /// Fits a georeference of the old grid: base transverse Mercator (k 1) on (baseLat, baseLon), then a polynomial of the given
    /// degree: lat/lon → old metres by least squares on the pairs; the way back (what Run Objects uses) is fitted on that
    /// polynomial itself over the area the airbases span and a margin, so both ways agree.
    /// </summary>
    public static Result Fit(IReadOnlyList<Pair> pairs, int degree, double baseLat, double baseLon, bool leaveOneOut = true)
    {
        if (degree < 1 || degree > 3) throw new ArgumentOutOfRangeException(nameof(degree));
        if (pairs.Count < Terms(degree)) throw new InvalidOperationException($"A degree-{degree} fit needs at least {Terms(degree)} airbases ({pairs.Count} given)");
        var tm = new TransverseMercator(baseLon, 1.0);
        double n0 = tm.Forward(baseLat, baseLon).Y;
        var tmE = new double[pairs.Count]; var tmN = new double[pairs.Count];
        var oldX = new double[pairs.Count]; var oldY = new double[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            var (e, n) = tm.Forward(pairs[i].Lat, pairs[i].Lon);
            tmE[i] = e; tmN[i] = n - n0;
            oldX[i] = pairs[i].OldEastFt * FtToM; oldY[i] = pairs[i].OldNorthFt * FtToM;
        }
        var all = Enumerable.Range(0, pairs.Count).ToArray();
        var warp = Build(degree, baseLat, baseLon, tmE, tmN, oldX, oldY, all);
        FitInverse(warp, tmE, tmN);
        warp.Description = $"Old add-on grid fitted on {pairs.Count} airbases (degree {degree}: " +
                           (degree == 1 ? "shift, rotation and scale" : "also bends") + $"), base TM {baseLat.ToString("0.####", Ci)}N {baseLon.ToString("0.####", Ci)}E";

        var resid = new double[pairs.Count];
        for (int i = 0; i < pairs.Count; i++) resid[i] = Miss(warp, pairs[i]);
        double rms = Math.Sqrt(resid.Average(r => r * r));

        // leave one out: each airbase predicted by the fit on the others (shows an over-fitted degree or a wrong base)
        double? loo = null;
        if (leaveOneOut && pairs.Count > Terms(degree))
        {
            double s = 0;
            for (int k = 0; k < pairs.Count; k++)
            {
                var w = Build(degree, baseLat, baseLon, tmE, tmN, oldX, oldY, all.Where(i => i != k).ToArray());
                double m = Miss(w, pairs[k]); s += m * m;
            }
            loo = Math.Sqrt(s / pairs.Count);
        }

        // linear part of lat/lon → old grid at the centre: scale of the old grid and its turn against true north
        // term order (i, j) = e^i n^j: index 1 = n, index Degree+1 = e
        int iN = 1, iE = warp.Degree + 1;
        double sE = Math.Sqrt(warp.FwdU[iE] * warp.FwdU[iE] + warp.FwdV[iE] * warp.FwdV[iE]);
        double sN = Math.Sqrt(warp.FwdU[iN] * warp.FwdU[iN] + warp.FwdV[iN] * warp.FwdV[iN]);
        double rot = Math.Atan2(warp.FwdV[iE], warp.FwdU[iE]) * 180 / Math.PI;
        return new Result(warp, degree, resid, rms, resid.Max(), loo, sE, sN, rot);
    }

    /// <summary>Metres between where the georeference puts a real runway in the old grid and where the old add-on had it.</summary>
    public static double Miss(TheaterWarp w, Pair p)
    {
        var (x, y) = w.Forward(p.Lat, p.Lon);
        double dx = x - p.OldEastFt * FtToM, dy = y - p.OldNorthFt * FtToM;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>Forward polynomial (lat/lon → old grid) on the given pairs; the inverse is left empty (FitInverse).</summary>
    private static TheaterWarp Build(int degree, double baseLat, double baseLon, double[] tmE, double[] tmN, double[] oldX, double[] oldY, int[] use)
    {
        double fe = use.Average(i => tmE[i]), fn = use.Average(i => tmN[i]);
        return new TheaterWarp
        {
            BaseLat0 = baseLat, BaseLon0 = baseLon, Degree = degree,
            FwdOrigin = new[] { fe, fn },
            FwdU = LeastSquares(degree, use.Select(i => (tmE[i] - fe, tmN[i] - fn, oldX[i])).ToList()),
            FwdV = LeastSquares(degree, use.Select(i => (tmE[i] - fe, tmN[i] - fn, oldY[i])).ToList()),
        };
    }

    /// <summary>
    /// Way back (old metres → base TM metres) fitted on the forward polynomial itself, sampled on a 41 × 41 grid over the
    /// airbases' extent plus half of it on every side: exact for degree 1, a close fit for 2 and 3. Fitting it on the
    /// noisy pairs instead would give a way back that disagrees with the way forward by hundreds of metres.
    /// </summary>
    private static void FitInverse(TheaterWarp w, double[] tmE, double[] tmN)
    {
        double e0 = tmE.Min(), e1 = tmE.Max(), n0 = tmN.Min(), n1 = tmN.Max();
        double me = Math.Max(0.5 * (e1 - e0), 20000), mn = Math.Max(0.5 * (n1 - n0), 20000);
        e0 -= me; e1 += me; n0 -= mn; n1 += mn;
        var pts = new List<(double X, double Y, double E, double N)>();
        int deg = w.Degree;
        // the inverse of a bent grid is not a polynomial of the same degree: degree 2 and 3 get a degree-5 way back (the
        // warp has one degree for both ways, so the way forward is written as degree 5 with its higher terms zero)
        int invDeg = deg == 1 ? 1 : 5;
        for (int i = 0; i <= 40; i++)
            for (int j = 0; j <= 40; j++)
            {
                double e = e0 + (e1 - e0) * i / 40, n = n0 + (n1 - n0) * j / 40;
                double a = e - w.FwdOrigin[0], b = n - w.FwdOrigin[1];
                pts.Add((Eval(deg, w.FwdU, a, b), Eval(deg, w.FwdV, a, b), e, n));
            }
        double ix = pts.Average(q => q.X), iy = pts.Average(q => q.Y);
        w.InvOrigin = new[] { ix, iy };
        w.InvU = LeastSquares(invDeg, pts.Select(q => (q.X - ix, q.Y - iy, q.E)).ToList());
        w.InvV = LeastSquares(invDeg, pts.Select(q => (q.X - ix, q.Y - iy, q.N)).ToList());
        if (invDeg != deg) { w.FwdU = Expand(w.FwdU, deg, invDeg); w.FwdV = Expand(w.FwdV, deg, invDeg); w.Degree = invDeg; }
    }

    /// <summary>Coefficients of degree d rewritten in the term order of a higher degree D (new terms zero).</summary>
    private static double[] Expand(double[] c, int d, int D)
    {
        var map = new Dictionary<(int, int), double>(); int k = 0;
        for (int i = 0; i <= d; i++) for (int j = 0; j <= d - i; j++) map[(i, j)] = c[k++];
        var res = new List<double>();
        for (int i = 0; i <= D; i++) for (int j = 0; j <= D - i; j++) res.Add(map.GetValueOrDefault((i, j)));
        return res.ToArray();
    }

    private static double Eval(int degree, double[] c, double a, double b)
    {
        double s = 0; int k = 0;
        for (int i = 0; i <= degree; i++) for (int j = 0; j <= degree - i; j++) s += c[k++] * Math.Pow(a, i) * Math.Pow(b, j);
        return s;
    }

    /// <summary>
    /// Coefficients of z = Σ c·a^i·b^j in TheaterWarp's term order (i = 0..degree, j = 0..degree-i). Solved in kilometres
    /// (better conditioned), then scaled back to metres.
    /// </summary>
    private static double[] LeastSquares(int degree, List<(double A, double B, double Z)> pts)
    {
        var terms = new List<(int I, int J)>();
        for (int i = 0; i <= degree; i++) for (int j = 0; j <= degree - i; j++) terms.Add((i, j));
        int m = terms.Count;
        var ata = new double[m, m]; var atz = new double[m];
        var row = new double[m];
        foreach (var (a, b, z) in pts)
        {
            double ak = a / 1000, bk = b / 1000;
            for (int k = 0; k < m; k++) row[k] = Math.Pow(ak, terms[k].I) * Math.Pow(bk, terms[k].J);
            for (int r = 0; r < m; r++) { atz[r] += row[r] * z; for (int c = 0; c < m; c++) ata[r, c] += row[r] * row[c]; }
        }
        var x = Solve(ata, atz);
        for (int k = 0; k < m; k++) x[k] /= Math.Pow(1000, terms[k].I + terms[k].J);
        return x;
    }

    private static double[] Solve(double[,] a, double[] b)
    {
        int n = b.Length;
        var m = (double[,])a.Clone(); var v = (double[])b.Clone();
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
            if (Math.Abs(m[p, c]) < 1e-12) throw new InvalidOperationException("The airbases are too few or in a line: the grid cannot be worked out from them");
            if (p != c) { for (int k = 0; k < n; k++) (m[c, k], m[p, k]) = (m[p, k], m[c, k]); (v[c], v[p]) = (v[p], v[c]); }
            for (int r = c + 1; r < n; r++)
            {
                double f = m[r, c] / m[c, c];
                for (int k = c; k < n; k++) m[r, k] -= f * m[c, k];
                v[r] -= f * v[c];
            }
        }
        var x = new double[n];
        for (int r = n - 1; r >= 0; r--)
        {
            double s = v[r];
            for (int k = r + 1; k < n; k++) s -= m[r, k] * x[k];
            x[r] = s / m[r, r];
        }
        return x;
    }
}
