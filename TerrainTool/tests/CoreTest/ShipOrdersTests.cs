using CC = TerrainTool.Core.Campaign;

/// <summary>Orders of the task forces (hold, route, patrol) on the installed missions, always on copies in the temp folder (CoreTest --ship-orders). Skipped without BMS.</summary>
static class ShipOrdersTests
{
    public static int Run()
    {
        int fail = 0, files = 0;
        string data = Environment.GetEnvironmentVariable("BMS_DATA") ?? @"C:\Falcon BMS 4.38\Data";
        void Ok(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
        string dir = Path.Combine(data, "Campaign"), od = Path.Combine(data, @"TerrData\Objects");
        if (!Directory.Exists(dir) || !File.Exists(Path.Combine(od, "Falcon4_CT.xml"))) { Console.WriteLine("ship orders: skipped, BMS is not installed"); return 0; }
        var db = CC.CampaignDb.Load(new[] { od });
        foreach (var f in new[] { "Save0.cam", "Save4.cam", "TE_BMS_04_F-16_DCA.tac" }.Select(x => Path.Combine(dir, x)).Where(File.Exists))
        {
            var d = CC.CampaignDoc.Load(f, db.ClassOf); var uf = d.Units!; var ed = new CC.UnitEditor(d, db); string at = Path.GetFileName(f);
            var ships = uf.Units.Where(u => u.Kind == CC.UnitKind.TaskForce).ToList(); if (ships.Count == 0) continue; files++;
            byte[] Rec(CC.CampUnit u) => uf.Data.AsSpan(u.Start, u.End - u.Start).ToArray();
            CC.UniFile Reload() { string tmp = Path.Combine(Path.GetTempPath(), "ship-orders-test" + Path.GetExtension(f)); d.Save(tmp); var b = CC.CampaignDoc.Load(tmp, db.ClassOf).Units!; File.Delete(tmp); return b; }
            var before = (byte[])uf.Data.Clone(); var s = ships.OrderByDescending(u => u.NumWaypoints).First(); var others = uf.Units.Where(u => u != s).Select(u => (u, Rec(u))).ToList(); byte orders = s.Orders; int flags = s.UnitFlags;

            var (undo, n, err) = ed.Hold(new[] { s });
            Ok($"{at}: a task force with {before.Length} bytes around it holds", err == null && n == 1 && uf.IsHeld(s) && s.NumWaypoints == 1 && uf.ActiveWaypoint(s) == 1 && s.UnitFlags == flags && s.Orders == orders);
            var wp = uf.Data.AsSpan(s.Start + s.WpAt[0], 18).ToArray();
            Ok($"{at}: one waypoint on its own place, flags 0x810", wp[0] == 0 && BitConverter.ToInt16(wp, 1) == s.X && BitConverter.ToInt16(wp, 3) == s.Y && Convert.ToHexString(wp[5..]) == "00000000000000000010080000");
            Ok($"{at}: the other {others.Count} units untouched", others.All(x => Rec(x.u).AsSpan().SequenceEqual(x.Item2)));
            var back = Reload(); var bs = back.Units.First(u => u.Id == s.Id);
            Ok($"{at}: held after save and reload", back.Error == null && back.Units.Count == uf.Units.Count && back.IsHeld(bs) && bs.Orders == orders);
            int x0 = s.X; uf.SetPosition(s, x0 - 5, s.Y); Ok($"{at}: moved, it holds the new place", uf.IsHeld(s) && s.Waypoints[0].X == x0 - 5); uf.SetPosition(s, x0, s.Y);
            Ok($"{at}: holding again changes nothing", ed.Hold(new[] { s }).Count == 0);
            Ok($"{at}: the HQ buttons leave ships alone", ed.SetByHq(new[] { s }, false).Count == 0 && ed.SetByHq(new[] { s }, true).Count == 0);
            var (u2, n2, _) = ed.ShipPatrol(new[] { s }); Ok($"{at}: back to BMS's own patrol", n2 == 1 && s.NumWaypoints == 0 && uf.ActiveWaypoint(s) == 0 && !uf.IsHeld(s)); u2!();
            Ok($"{at}: undo gives the hold back", uf.IsHeld(s)); undo!(); Ok($"{at}: undo gives the file back byte for byte", uf.Data.AsSpan().SequenceEqual(before));

            // the land rule: BMS stops the ships when one of the 9 squares around them is not water in the .thr
            s = uf.Units.First(u => u.Id == s.Id); var sea = new CC.TheaterCells(1024, 1024); uf.SetPosition(s, 421, 384);
            uf.SetShipRoute(s, new[] { (421, 384), (415, 383), (409, 385) });
            Ok($"{at}: a route on open water is free", s.NumWaypoints == 3 && !uf.IsHeld(s) && CC.UnitEditor.RouteStop(s, sea) == null);
            sea[418, 385] = CC.TheaterCells.Make(CC.TheaterCells.Cover.Plain, CC.TheaterCells.Relief.Flat, false, false);
            Ok($"{at}: land beside the route stops the ships where BMS stopped them", CC.UnitEditor.RouteStop(s, sea) == (419, 384));
            sea[418, 385] = 0; sea[412, 390] = 3; Ok($"{at}: land further away does not", CC.UnitEditor.RouteStop(s, sea) == null);
            uf.SetShipRoute(s, new[] { (0, 384) }); Ok($"{at}: the edge of the map is no water", CC.UnitEditor.RouteStop(s, sea) == (0, 384));
            back = Reload(); bs = back.Units.First(u => u.Id == s.Id); Ok($"{at}: a route survives save and reload", back.Error == null && bs.NumWaypoints == 1);
            var port = d.Objectives.FirstOrDefault(o => db.ObjectiveType(o.Type) == 19 && !d.Objectives.Any(p => p != o && Math.Abs(p.X - o.X) < 4 && Math.Abs(p.Y - o.Y) < 4));
            if (port != null)
            {
                uf.SetPosition(s, port.X + 1, port.Y); Ok($"{at}: beside {port.Name} the port keeps the ships", ed.PortAt(s) == port);
                uf.SetPosition(s, port.X + 2, port.Y); Ok($"{at}: 2 km away it does not", ed.PortAt(s) == null);
            }
            else Console.WriteLine($"     {at}: no port on its own, port check skipped");
            var bn = uf.Units.FirstOrDefault(u => u.Kind == CC.UnitKind.Battalion); if (bn != null) Ok($"{at}: a battalion is not a ship", ed.ShipPatrol(new[] { bn }).Count == 0 && ed.PortAt(bn) == null && CC.UnitEditor.RouteStop(bn, sea) == null);
        }
        if (files == 0) Console.WriteLine("ship orders: skipped, no mission with ships");
        Console.WriteLine(fail == 0 ? "ship orders: all OK" : $"ship orders: {fail} FAILED"); return fail;
    }
}
