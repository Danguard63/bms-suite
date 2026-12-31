using CC = TerrainTool.Core.Campaign;

/// <summary>Hold position and Set by HQ on the installed campaigns, always on copies in the temp folder (CoreTest --ground-orders). Skipped without BMS.</summary>
static class GroundOrdersTests
{
    public static int Run()
    {
        int fail = 0;
        string data = Environment.GetEnvironmentVariable("BMS_DATA") ?? @"C:\Falcon BMS 4.38\Data";
        void Ok(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
        foreach (var (name, cam, obj) in new[] { ("KTO", @"Campaign", @"TerrData\Objects"), ("Israel", @"Add-On Israel\Campaign", @"Add-On Israel\Terrdata\objects") })
        {
            string dir = Path.Combine(data, cam), od = Path.Combine(data, obj);
            if (!Directory.Exists(dir) || !File.Exists(Path.Combine(od, "Falcon4_CT.xml"))) { Console.WriteLine($"skipped {name}: not installed"); continue; }
            var db = CC.CampaignDb.Load(new[] { od });
            // the campaigns as installed, plus a mission with a battalion on a route, if there is one
            bool Routed(string p) { try { return CC.CampaignDoc.Load(p, db.ClassOf).Units!.Units.Any(u => u.Kind == CC.UnitKind.Battalion && u.NumWaypoints > 1); } catch { return false; } }
            var files = Directory.EnumerateFiles(dir, "Save*.cam").OrderBy(x => x).Take(2).ToList();
            if (Directory.EnumerateFiles(dir, "*.tac").FirstOrDefault(Routed) is { } te) files.Add(te);
            foreach (var f in files)
            {
                string at = $"{name} {Path.GetFileName(f)}";
                var d = CC.CampaignDoc.Load(f, db.ClassOf);
                var uf = d.Units!; var ed = new CC.UnitEditor(d, db);
                byte[] Rec(CC.CampUnit u) => uf.Data.AsSpan(u.Start, u.End - u.Start).ToArray();
                var before = (byte[])uf.Data.Clone();
                var bns = uf.Units.Where(u => u.Kind == CC.UnitKind.Battalion).ToList();
                var routed = bns.OrderByDescending(u => u.NumWaypoints).First();
                var others = uf.Units.Where(u => u != routed).Select(u => (u, Rec(u))).ToList();
                Console.WriteLine($"     {at}: {bns.Count} battalions, {bns.Count(uf.IsHeld)} hold already, longest route {routed.NumWaypoints}");

                var (undo, n, err) = ed.Hold(new[] { routed });
                Ok($"{at}: hold a battalion with {routed.NumWaypoints} waypoint now", err == null && n == 1 && uf.IsHeld(routed) && routed.NumWaypoints == 1 && (routed.UnitFlags & 0x80) != 0);
                var wp = uf.Data.AsSpan(routed.Start + routed.WpAt[0], 18).ToArray();
                Ok($"{at}: waypoint bytes as BMS writes them", BitConverter.ToInt16(wp, 1) == routed.X && BitConverter.ToInt16(wp, 3) == routed.Y && Convert.ToHexString(wp[5..]) == "00000000000029298000000000");
                Ok($"{at}: the other {others.Count} units untouched", others.All(x => Rec(x.u).AsSpan().SequenceEqual(x.Item2)));

                string tmp = Path.Combine(Path.GetTempPath(), "ground-orders-test.cam");
                d.Save(tmp);
                var back = CC.CampaignDoc.Load(tmp, db.ClassOf); File.Delete(tmp);
                var bu = back.Units!.Units.First(u => u.Id == routed.Id);
                Ok($"{at}: held after save and reload", back.Units.IsHeld(bu) && back.Units.Units.Count == uf.Units.Count && bu.Orders == routed.Orders && bu.AssignedObj == routed.AssignedObj);

                int x0 = routed.X;
                uf.SetPosition(routed, x0 + 7, routed.Y);
                Ok($"{at}: moved, it holds the new place", uf.IsHeld(routed) && uf.Dest(routed).X == x0 + 8);
                uf.SetPosition(routed, x0, routed.Y);

                var (u2, n2, _) = ed.SetByHq(new[] { routed }, true);
                var o = d.Obj(routed.AssignedObj);
                Ok($"{at}: back to the HQ", n2 == 1 && u2 != null && !uf.IsHeld(routed) && routed.NumWaypoints == 0 && (routed.UnitFlags & 0x80) == 0 && (o == null || uf.Dest(routed) == (o.X + 1, o.Y + 1)));
                u2!(); Ok($"{at}: undo gives the hold back", uf.IsHeld(routed));
                undo!(); Ok($"{at}: undo gives the file back byte for byte", uf.Data.AsSpan().SequenceEqual(before));

                var bde = uf.Units.FirstOrDefault(u => u.Kind == CC.UnitKind.Brigade && u.Elements.Count > 1);
                if (bde != null)
                {
                    var (ub, nb, _) = ed.Hold(new[] { bde });
                    Ok($"{at}: a brigade holds with its {bde.Elements.Count} battalions", nb >= 1 && uf.IsHeld(bde) && bde.Elements.Select(e => d.Unit(e)).OfType<CC.CampUnit>().All(uf.IsHeld));
                    var (uf2, _) = ed.BattalionsFollow(bde, true, false, false);
                    Ok($"{at}: battalions put on the brigade still hold", bde.Elements.Select(e => d.Unit(e)).OfType<CC.CampUnit>().All(b => uf.IsHeld(b) && b.X == bde.X && b.Y == bde.Y));
                    uf2!(); ub!(); Ok($"{at}: undo of both", uf.Data.AsSpan().SequenceEqual(before));
                }
                var hq = bns.FirstOrDefault(u => (u.UnitFlags & 0x80) == 0 && u.NumWaypoints > 1) ?? bns.FirstOrDefault(u => (u.UnitFlags & 0x80) == 0);
                if (hq == null) continue;
                var dest = uf.Dest(hq); int wps = hq.NumWaypoints;
                var (u3, _, _) = ed.SetByHq(new[] { hq }, false);
                Ok($"{at}: off the HQ keeps destination and route", (hq.UnitFlags & 0x80) != 0 && uf.Dest(hq) == dest && (hq.NumWaypoints == wps || uf.IsHeld(hq)));
                u3!();
            }
        }
        Console.WriteLine(fail == 0 ? "ground orders: all OK" : $"ground orders: {fail} FAILED");
        return fail;
    }
}
