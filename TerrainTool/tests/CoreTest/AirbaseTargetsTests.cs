using TerrainTool.Core.Editor;
using TerrainTool.Core.Project;
using TerrainTool.Core.Theater;

/// <summary>airbase_targets.csv made from tab 2's airbases (real coordinates), so Old grid from airbases also works on a large shift.</summary>
static class AirbaseTargetsTests
{
    public static int Run()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} airbase targets: {what}"); }
        static Airbase A(string name, double lat = 40, double lon = 20, string icao = "") => new() { Name = name, Lat = lat, Lon = lon, Icao = icao };
        static AirbaseTargets.OldAirbase O(int id, string name) => new(id, name, 0, 0, 9000);

        // names: generic words, accents, case and one-letter spelling differences don't matter
        var real = new List<Airbase> { A("Kuwait International Airport"), A("Ali Al Salem Air Base"), A("Málaga–Costa del Sol Airport"), A("Rota Naval Station"), A("Basra International Airport") };
        var m = AirbaseTargets.Match(new[] { O(1, "KUWAIT INTL"), O(2, "Ali Al Salim Airbase"), O(3, "Malaga Airport"), O(4, "Moron Airbase"), O(5, "Airbase") }, real);
        string N(int id) => m.TryGetValue(id, out var a) ? a.Name : "-";
        E($"matched by name: {N(1)} | {N(2)} | {N(3)}", N(1) == real[0].Name && N(2) == real[1].Name && N(3) == real[2].Name);
        E($"no guess for an unknown or purely generic name: {N(4)} | {N(5)}", N(4) == "-" && N(5) == "-");

        // one real airbase goes to one old airbase; a tie is left to the user
        var tie = AirbaseTargets.Match(new[] { O(1, "Basrah Maqal AirStrip"), O(2, "Basrah International Airport") }, real);
        E("the better of two candidates gets the airport, the other stays empty", tie.TryGetValue(2, out var b2) && b2.Name.StartsWith("Basra") && !tie.ContainsKey(1));
        var twins = AirbaseTargets.Match(new[] { O(1, "Springfield Airport") }, new List<Airbase> { A("Springfield Airfield", 1, 1), A("Springfield Air Base", 2, 2) });
        E("two equally good airports: left empty", twins.Count == 0);
        E("an airbase without real coordinates is never used", AirbaseTargets.Match(new[] { O(1, "Zaragoza") }, new List<Airbase> { A("Zaragoza", double.NaN, double.NaN) }).Count == 0);

        // runway: the long one near the real place, not a glider strip beside it nor another airport's
        var osm = new List<OsmRunways.OsmRunway>
        {
            new(40.000, 20.000, 40.005, 20.000, 556, "glider"), new(39.99, 20.01, 40.02, 20.01, 3336, "18/36"), new(40.20, 20.0, 40.24, 20.0, 4448, "far"),
        };
        E("runway picked", OsmRunways.PickNear(osm, 40, 20, 5, 1200)?.R.Ref == "18/36" && OsmRunways.PickNear(osm, 10, 10, 5, 1200) == null);

        string dir = Path.Combine(Path.GetTempPath(), "abtargets-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "old", "Campaign"));
            var p = new TheaterProject { ProjectFolder = dir, OldTheaterFolder = Path.Combine(dir, "old") };
            p.Theater.CenterLat = 40; p.Theater.CenterLon = 20;
            File.WriteAllText(Path.Combine(dir, "old", "Campaign", "CampObjData.XML"), "<CampObjData>" + string.Concat(Enumerable.Range(1, 4).Select(i =>
                $"<CampObj CampId=\"{i}\"><OcdIndex>{i}</OcdIndex><CampName>Base {i}</CampName><Heading>0</Heading><PositionX>{i * 100000}</PositionX><PositionY>{i * i * 50000}</PositionY></CampObj>")) + "</CampObjData>");
            string csv = Path.Combine(dir, "airbase_targets.csv");
            AirbaseTargets.Row R(int id, double lat) => new(id, "Base; " + id, A("Real " + id, lat, 20, "ZZ0" + id), new(lat - 0.01, 20, lat + 0.01, 20, 2224, "18/36"));
            var (added, kept) = AirbaseTargets.Write(csv, new[] { R(1, 40), R(2, 41), R(3, 42) });
            var log = new List<string>();
            var pairs = SourceGridFit.PairsFromProject(p, log);
            E($"file created, Old grid finds the 3 pairs ({added} added; {string.Join(" ", log)})", added == 3 && kept == 0 && pairs.Count == 3 && Math.Abs(pairs[1].Lat - 41) < 1e-6);
            E($"runway source shown as OpenStreetMap ({pairs.FirstOrDefault()?.Source})", pairs.Count > 0 && pairs.All(x => x.Source.StartsWith("OpenStreetMap")));

            // again with a hand-written row and one from the old-position search: the hand-written one stays, the other is redone
            File.WriteAllLines(csv, new[] { "CampId;Name;Icao;Airport;LeLat;LeLon;HeLat;HeLon;Note", "1;Base 1;;;50;20;50.02;20;by hand", "2;Base 2;;;60;20;60.02;20;OSM runway 09/27 2000 m" });
            (added, kept) = AirbaseTargets.Write(csv, new[] { R(1, 40), R(2, 41), R(3, 42) });
            pairs = SourceGridFit.PairsFromProject(p, new());
            double L(int id) => pairs.Where(x => x.Id == id).Select(x => x.Lat).DefaultIfEmpty(-1).Single();
            E($"hand-written row kept, OSM row redone: {L(1):0.00} {L(2):0.00} {L(3):0.00}", kept == 1 && added == 2 && Math.Abs(L(1) - 50.01) < 1e-6 && Math.Abs(L(2) - 41) < 1e-6 && Math.Abs(L(3) - 42) < 1e-6);
            E("previous file kept as .bak", File.Exists(csv + ".bak") && File.ReadAllText(csv + ".bak").Contains("60.02"));
            E("rows from the airbase list survive 'Real runways from OpenStreetMap'", File.ReadAllLines(csv).Skip(1).Count(l => !OsmRunways.IsRedoneNote(l.Split(';')[8])) == 3);
            E("old airbases need a runway in the old layouts", AirbaseTargets.OldAirbases(p).Count == 0);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

        // wrong pairs (same name, another airport) must not bend the grid: found and left out, unless there are too few to tell
        var rnd = new Random(3);
        var tm = new TerrainTool.Core.Geo.TransverseMercator(20, 1.0); double n0 = tm.Forward(40, 20).Y;
        var good = Enumerable.Range(0, 20).Select(k =>
        {
            double la = 38 + rnd.NextDouble() * 4, lo = 18 + rnd.NextDouble() * 4; var (e, n) = tm.Forward(la, lo);
            return new SourceGridFit.Pair(k, "b" + k, (n - n0 + 540000) / 0.3048, (e + 500000) / 0.3048, la, lo, "test", true);
        }).ToList();
        var mixed = good.Select(q => q.Id is 4 or 11 ? q with { OldEastFt = q.OldEastFt + 200000 } : q).ToList();
        var rec = SourceGridFit.Recommend(mixed, 40, 20);
        E($"two wrong pairs of 20 left out, degree 1 ({string.Join(",", rec?.Out.Select(q => q.Id) ?? Array.Empty<int>())}; degree {rec?.Degree})",
            rec != null && rec.Degree == 1 && rec.Out.Select(q => q.Id).Order().SequenceEqual(new[] { 4, 11 }) && rec.LooM < 1);
        E("nothing left out when all agree", SourceGridFit.Recommend(good, 40, 20) is { Out.Count: 0 });
        E("four pairs: too few to call one wrong", SourceGridFit.Recommend(mixed.Skip(2).Take(4).ToList(), 40, 20) is { Out.Count: 0 } && SourceGridFit.Recommend(good.Take(2).ToList(), 40, 20) == null);

        // a real theater whose airbases were already paired with their airports
        string mid = @"C:\BMS Suite\TerrainTool\Projects\Mideast";
        if (!File.Exists(Path.Combine(mid, "airbase_targets.csv")) || !Directory.Exists(@"E:\Add-On Mideast128")) { Console.WriteLine("SKIP airbase targets: no Mideast project"); return fail; }
        var mp = TheaterProject.Load(Path.Combine(mid, "Mideast.ttproj"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var olds = AirbaseTargets.OldAirbases(mp);
        double secs = sw.Elapsed.TotalSeconds;
        var truth = SourceGridFit.PairsFromProject(mp, new()).ToDictionary(x => x.Id);
        E($"Mideast: {olds.Count} old airbases in {secs:0.0} s, {truth.Keys.Count(k => olds.Any(o => o.CampId == k))} of the {truth.Count} known ones", secs < 20 && truth.Keys.Count(k => olds.Any(o => o.CampId == k)) >= truth.Count * 0.9);
        var mm = AirbaseTargets.Match(olds, AirbaseCsv.Load(mp.AirbasesCsv));
        double Km(Airbase a, SourceGridFit.Pair t) => Math.Sqrt(Math.Pow((a.Lat - t.Lat) * 111.2, 2) + Math.Pow((a.Lon - t.Lon) * 111.2 * Math.Cos(a.Lat * Math.PI / 180), 2));
        var chk = mm.Where(k => truth.ContainsKey(k.Key)).Select(k => (Old: truth[k.Key].Name, Real: k.Value.Name, Km: Km(k.Value, truth[k.Key]))).ToList();
        var wrong = chk.Where(c => c.Km > 8).ToList();
        E($"Mideast: {mm.Count} matched by name, {chk.Count} checked, {wrong.Count} wrong ({string.Join(", ", wrong.Select(w => $"{w.Old}={w.Real} {w.Km:0} km"))})", chk.Count >= 40 && wrong.Count <= chk.Count * 0.05);
        return fail;
    }
}
