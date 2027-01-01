using CC = TerrainTool.Core.Campaign;

/// <summary>Delete selected units / Set team on the installed campaigns, always on copies in the temp folder (CoreTest --bulk-units). Skipped without BMS.</summary>
static class BulkUnitsTests
{
    public static int Run()
    {
        int fail = 0, files = 0;
        string data = Environment.GetEnvironmentVariable("BMS_DATA") ?? @"C:\Falcon BMS 4.38\Data";
        void Ok(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
        string dir = Path.Combine(data, "Campaign"), od = Path.Combine(data, @"TerrData\Objects");
        if (!Directory.Exists(dir) || !File.Exists(Path.Combine(od, "Falcon4_CT.xml"))) { Console.WriteLine("bulk units: skipped, BMS is not installed"); return 0; }
        var db = CC.CampaignDb.Load(new[] { od });
        foreach (var f in new[] { "Save0.cam", "Save4.cam", "TE_BMS_04_F-16_DCA.tac" }.Select(x => Path.Combine(dir, x)).Where(File.Exists))
        {
            var d = CC.CampaignDoc.Load(f, db.ClassOf); var uf = d.Units!; string at = Path.GetFileName(f); files++;
            var before = (byte[])uf.Data.Clone(); var cmp = (byte[]?)d.CmpRaw?.Clone(); int all = uf.Units.Count;
            byte[] Rec(CC.CampUnit u) => uf.Data.AsSpan(u.Start, u.End - u.Start).ToArray();
            CC.UniFile Reload() { string tmp = Path.Combine(Path.GetTempPath(), "bulk-units-test" + Path.GetExtension(f)); d.Save(tmp); var b = CC.CampaignDoc.Load(tmp, db.ClassOf).Units!; File.Delete(tmp); return b; }
            bool Same() => uf.Data.AsSpan().SequenceEqual(before) && uf.Units.Count == all && (cmp == null || d.CmpRaw!.AsSpan().SequenceEqual(cmp));
            bool Linked() { var ids = uf.Units.Select(u => u.Id).ToHashSet(); return uf.Units.All(u => u.Kind != CC.UnitKind.Brigade || u.Elements.All(ids.Contains)); }

            // all the task forces at once: only the ones with squadrons aboard or that are targets stay
            var ships = uf.Units.Where(u => u.Kind == CC.UnitKind.TaskForce).ToList();
            if (ships.Count > 0)
            {
                var based = uf.Units.Where(u => u.Kind == CC.UnitKind.Squadron).Select(u => u.Airbase).ToHashSet();
                var others = uf.Units.Except(ships).Select(u => (u, r: Rec(u))).ToList();
                var p = CC.BulkUnits.PlanDelete(d, ships);
                Ok($"{at}: {ships.Count} task forces, {p.Units.Count} to delete, {p.Kept.Count} kept", p.Units.Count + p.Kept.Count == ships.Count && ships.Where(s => based.Contains(s.Id)).All(s => p.Kept.Any(k => k.Unit == s)));
                if (p.Units.Count > 0)
                {
                    var undo = CC.BulkUnits.Delete(d, p);
                    Ok($"{at}: they are gone, the other {others.Count} units untouched", uf.Units.Count == all - p.Units.Count && others.All(x => Rec(x.u).AsSpan().SequenceEqual(x.r)) && p.Units.All(s => d.Unit(s.Id) == null));
                    var b = Reload(); Ok($"{at}: the saved file opens without them", b.Error == null && b.Units.Count == uf.Units.Count);
                    undo(); Ok($"{at}: undo gives the file back byte for byte", Same());
                }
                if (ships.FirstOrDefault(s => based.Contains(s.Id)) is { } cv)
                {
                    var sq = uf.Units.Where(u => u.Kind == CC.UnitKind.Squadron && u.Airbase == cv.Id).ToList();
                    bool busy = uf.Units.Any(x => x.Kind == CC.UnitKind.Flight && sq.Any(s => s.Id == x.Squadron)) || uf.Units.Where(x => x.IsAir).SelectMany(x => x.Waypoints).Any(w => w.Target == cv.Id);
                    Ok($"{at}: a carrier goes together with its {sq.Count} squadrons{(busy ? " (planned flights: stays)" : "")}", CC.BulkUnits.PlanDelete(d, sq.Append(cv)).Units.Contains(cv) == !busy);
                }
                // team
                byte to = (byte)(ships[0].Owner == 2 ? 6 : 2); var t = CC.BulkUnits.PlanTeam(d, ships, to); var u2 = CC.BulkUnits.SetTeam(d, t, to);
                Ok($"{at}: {t.Units.Count} task forces change team, nothing else does", ships.All(s => s.Owner == to) && uf.Data.Zip(before).Count(x => x.First != x.Second) == t.Units.Count);
                Ok($"{at}: the new team is in the saved file", Reload().Units.Where(u => u.Kind == CC.UnitKind.TaskForce).All(u => u.Owner == to)); u2(); Ok($"{at}: undo of the team", Same());
                Ok($"{at}: a team they already have changes nothing", CC.BulkUnits.PlanTeam(d, new[] { ships[0] }, ships[0].Owner).Units.Count == 0);
            }
            // brigade with its battalions, a battalion alone, squadrons
            var br = uf.Units.FirstOrDefault(u => u.Kind == CC.UnitKind.Brigade && u.Elements.Count > 1 && u.Elements.All(e => d.Unit(e) != null) && CC.BulkUnits.PlanDelete(d, new[] { u }).Kept.Count == 0);
            if (br != null)
            {
                int n = br.Elements.Count; var bn = d.Unit(br.Elements[0])!;
                var p = CC.BulkUnits.PlanDelete(d, new[] { br, bn }); Ok($"{at}: a brigade takes its {n} battalions, once each", p.Units.Count == n + 1);
                var undo = CC.BulkUnits.Delete(d, p); Ok($"{at}: no brigade lists or support links to missing units", Linked() && uf.Units.All(u => u.Cargo != br.Id) && uf.Units.Count == all - n - 1 && Reload().Error == null); undo(); Ok($"{at}: undo of the brigade", Same());
                undo = CC.BulkUnits.Delete(d, CC.BulkUnits.PlanDelete(d, new[] { bn })); Ok($"{at}: a battalion leaves its brigade", Linked() && br.Elements.Count == n - 1); undo(); Ok($"{at}: undo of the battalion", Same());
                byte to = (byte)(br.Owner == 2 ? 6 : 2);
                undo = CC.BulkUnits.SetTeam(d, CC.BulkUnits.PlanTeam(d, new[] { br }, to), to); Ok($"{at}: a brigade changes team with its battalions", br.Elements.Count == n && br.Elements.All(e => d.Unit(e)!.Owner == to)); undo();
                undo = CC.BulkUnits.SetTeam(d, CC.BulkUnits.PlanTeam(d, new[] { bn }, to), to); Ok($"{at}: a battalion that changes team alone leaves its brigade", bn.Owner == to && bn.Parent.IsNull && !br.Elements.Contains(bn.Id) && br.Owner != to); undo(); Ok($"{at}: undo of both", Same());
            }
            var sqs = uf.Units.Where(u => u.Kind == CC.UnitKind.Squadron).ToList(); var sp = CC.BulkUnits.PlanDelete(d, sqs);
            if (sp.Units.Count > 0) { var undo = CC.BulkUnits.Delete(d, sp); Ok($"{at}: {sp.Units.Count} squadrons deleted, {sp.Kept.Count} with flights kept", uf.Units.Count == all - sp.Units.Count && uf.Units.Where(u => u.Kind == CC.UnitKind.Flight).All(x => x.Squadron.IsNull || d.Unit(x.Squadron) != null) && Reload().Error == null); undo(); Ok($"{at}: undo of the squadrons, list in the .cmp too", Same()); }
            var targets = uf.Units.Where(u => u.IsAir).SelectMany(u => u.Waypoints).Select(w => w.Target).Where(t => d.Unit(t) is { IsAir: false }).ToHashSet();
            if (targets.Count > 0) Ok($"{at}: {targets.Count} units that are targets of planned flights are kept", CC.BulkUnits.PlanDelete(d, uf.Units.ToList()).Units.All(u => !targets.Contains(u.Id)));
            Ok($"{at}: flights and packages are left to the mission plan", CC.BulkUnits.PlanDelete(d, uf.Units.ToList()).Units.All(u => u.Kind is not (CC.UnitKind.Flight or CC.UnitKind.Package)));
        }
        if (files == 0) Console.WriteLine("bulk units: skipped, no campaign found");
        Console.WriteLine(fail == 0 ? "bulk units: all OK" : $"bulk units: {fail} FAILED"); return fail;
    }
}
