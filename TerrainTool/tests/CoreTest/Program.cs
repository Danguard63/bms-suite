using System.Globalization;
using TerrainTool.Core.Geo;
using TerrainTool.Core.Theater;
using CC = TerrainTool.Core.Campaign;
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length == 3 && args[0] == "--weather-orient") return WeatherOrient.Run(args[1], args[2]);
// one group only: CoreTest --airbase-targets
if (args.Length == 1 && args[0] == "--bulk-units") return BulkUnitsTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--ship-orders") return ShipOrdersTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--ground-orders") return GroundOrdersTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--airbase-targets") return AirbaseTargetsTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--objective-numbers") return ObjectiveNumbersTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--theater-install") return TheaterInstallTests.Run() == 0 ? 0 : 1;
if (args.Length == 1 && args[0] == "--old-terrain") return OldTerrainFitTests.Run() == 0 ? 0 : 1;
if (args.Length == 6 && args[0] == "--old-terrain") return OldTerrainFitTests.Real(args[1], args[2], int.Parse(args[3]), double.Parse(args[4]), double.Parse(args[5]));
if (args.Length == 2 && args[0] == "--weather-stats") return WeatherStats.Run(args[1]);
if (args.Length >= 2 && args[0] == "--gfs-scan") return WeatherStats.Scan(args[1..]);
if (args.Length == 3 && args[0] == "--gfs-korea") return WeatherStats.Korea(args[1], args[2]);
if (args.Length == 5 && args[0] == "--gfs-fetch") return WeatherStats.Fetch(args[1], args[2], args[3], args[4]);
if (args.Length == 6 && args[0] == "--weather-storm") return WeatherOrient.Run(args[1], args[2], args[3], (int.Parse(args[4]), int.Parse(args[5])));
string dataDir = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "Data");
int fail = 0;
void Check(string what, double got, double exp, double tol) {
  bool ok = Math.Abs(got - exp) <= tol; if (!ok) fail++;
  Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}: {got:R} expected {exp:R}");
}
// valori di riferimento calcolati con pyproj (righe stdin: lon0 lat lon x y)
foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ref.txt"))) {
  var f = line.Split(' ').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
  var tm = new TransverseMercator(f[0]);
  var (x, y) = tm.Forward(f[1], f[2]);
  Check($"fwd lon0={f[0]} {f[1]},{f[2]} x", x, f[3], 0.001); Check("   y", y, f[4], 0.001);
  var (la, lo) = tm.Inverse(f[3], f[4]);
  Check("   inv lat", la, f[1], 1e-9); Check("   inv lon", lo, f[2], 1e-9);
}
var korea = new TheaterConfig { Name="KTO", SizeKm=1024, CenterLat=38.5, CenterLon=127.5 };
Check("Korea y_0", korea.FalseNorthing, -3749293.4269, 0.01);
var bases = AirbaseCsv.Load(Path.Combine(dataDir, "airbases.csv"));
var real = bases.Where(b => b.HasReal).Select(b => (b.Lat, b.Lon)).ToList();
Console.WriteLine($"Airbases: {bases.Count}, with real coordinates: {real.Count}");
var c = CenterFinder.Fit(real);
Console.WriteLine($"Center: {c.Lat} {c.Lon}");
var cfg = new TheaterConfig { Name = "Mideast", SizeKm = 2048, CenterLat = c.Lat, CenterLon = c.Lon };
var g = cfg.CreateGrid();
var m = CenterFinder.Margins(g, real);
Console.WriteLine($"Margins km W {m.W:0} E {m.E:0} S {m.S:0} N {m.N:0}");
foreach (var k in g.Corners()) Console.WriteLine($"Corner {k.Lat:0.0000} {k.Lon:0.0000}");
var (cx, cy) = g.ToTheater(cfg.CenterLat, cfg.CenterLon);
Check("center X", cx, 1024000, 0.001); Check("center Y", cy, 1024000, 0.001);
Console.WriteLine(cfg.ToTheaterTxt());
var bm = BaseMap.Load(Path.Combine(dataDir, "mappa_base.txt"));
Console.WriteLine($"Map lines: {bm.Count}");

// database compilato: BMS compila le Falcon4_*.xml in FALCON4.*; letti nei due modi devono dare gli stessi valori
string bmsObjects = Environment.GetEnvironmentVariable("BMS_OBJECTS") ?? @"C:\Falcon BMS 4.38\Data\TerrData\Objects";
if (File.Exists(Path.Combine(bmsObjects, "Falcon4_CT.xml")) && File.Exists(Path.Combine(bmsObjects, "FALCON4.CT"))) {
  var xml = TerrainTool.Core.Campaign.CampaignDb.Load(new[] { bmsObjects });
  string tmpDb = Directory.CreateTempSubdirectory("compiledDb").FullName;
  try {
    foreach (var t in new[] { "CT", "UCD", "VCD", "WCD", "WLD", "SSD" }) File.Copy(Path.Combine(bmsObjects, "FALCON4." + t), Path.Combine(tmpDb, "FALCON4." + t));
    var bin = TerrainTool.Core.Campaign.CampaignDb.Load(new[] { tmpDb }, compiledInFirstDir: true);
    void Same(string what, int diff, int total) { if (diff != 0) fail++; Console.WriteLine($"{(diff == 0 ? "OK  " : "FAIL")} compiled {what}: {total} records, {diff} different"); }
    Same("CT", xml.Ct.Count(kv => !bin.Ct.TryGetValue(kv.Key, out var b) || b != kv.Value) + Math.Abs(xml.Ct.Count - bin.Ct.Count), xml.Ct.Count);
    Same("UCD", xml.Ucd.Count(kv => !bin.Ucd.TryGetValue(kv.Key, out var b) || b.Name != kv.Value.Name || !b.Vehicles.SequenceEqual(kv.Value.Vehicles)
        || !b.Elements!.SequenceEqual(kv.Value.Elements!) || !b.RoleScores!.SequenceEqual(kv.Value.RoleScores!)
        || (b with { Vehicles = kv.Value.Vehicles, Elements = kv.Value.Elements, RoleScores = kv.Value.RoleScores }) != kv.Value), xml.Ucd.Count);
    // nomi dei mezzi: nel compilato sono char[15], i piu' lunghi restano tagliati
    Same("VCD", xml.Vcd.Count(kv => bin.Vcd.GetValueOrDefault(kv.Key) != (kv.Value.Length > 15 ? kv.Value[..15].Trim() : kv.Value) || bin.VcdInfo[kv.Key] != xml.VcdInfo[kv.Key] || bin.VcdGun[kv.Key] != xml.VcdGun[kv.Key]
        || bin.VcdWeights[kv.Key] != xml.VcdWeights[kv.Key] || !bin.VcdHardpoints[kv.Key].SequenceEqual(xml.VcdHardpoints[kv.Key])), xml.Vcd.Count);
    Same("WCD", xml.Wcd.Count(kv => bin.Wcd.GetValueOrDefault(kv.Key) != kv.Value || bin.WcdWeight[kv.Key] != xml.WcdWeight[kv.Key]), xml.Wcd.Count);
    Same("WLD", xml.Wld.Count(kv => !bin.Wld.TryGetValue(kv.Key, out var b) || b.Name != kv.Value.Name || !b.Weapons.SequenceEqual(kv.Value.Weapons)), xml.Wld.Count);
    Same("SSD", xml.Ssd.Count(kv => !bin.Ssd.TryGetValue(kv.Key, out var b) || !b.OrderBy(p => p.Key).SequenceEqual(kv.Value.Where(p => p.Value != 0).OrderBy(p => p.Key))), xml.Ssd.Count);
  } finally { Directory.Delete(tmpDb, true); }
} else Console.WriteLine($"compiled database not checked: {bmsObjects} has no Falcon4_CT.xml + FALCON4.CT");

// numerazione delle tabelle XML come le carica BMS (dimensione = Num dell'ultimo record + 1, record al posto del suo Num)
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} numbering: {what}"); }
  string T(params int[] n) => "<CTRecords>" + string.Concat(n.Select(x => $"<CT Num=\"{x}\"><Domain>1</Domain></CT>")) + "</CTRecords>";
  var X = TerrainTool.Core.Database.XmlNumbering.CheckText;
  Expect("0..3 in order: no issues", X("a.xml", "CT", T(0, 1, 2, 3)).Count == 0);
  var gx = X("a.xml", "CT", T(0, 1, 4, 5, 9));
  Expect("gaps found and serious in CT", gx.Count == 1 && gx[0].Serious && gx[0].Text.StartsWith("5 missing numbers: 2-3, 6-8"));
  Expect("gaps only a warning in VCD", X("a.xml", "VCD", T(0, 2).Replace("CT", "VCD")).Single().Serious == false);
  var lx = X("a.xml", "CT", T(0, 1, 3, 2));
  Expect("last record lower than the highest", lx.Any(i => i.Serious && i.Text.StartsWith("the last record is 2 but 3 is higher")));
  Expect("duplicate number", X("a.xml", "CT", T(0, 1, 1, 2)).Any(i => i.Text.StartsWith("number used twice: 1")));
  var stock = TerrainTool.Core.Database.XmlNumbering.Check(bmsObjects);
  Expect($"BMS stock tables in {bmsObjects}: {stock.Count} issues", stock.Count == 0);
}

// numeri delle liste Sim senza "copy the Sim files": un add-on con la sua Sim (EF2000 Delta → Balkans, crash all'avvio)
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} sim numbers: {what}"); }
  string root = Directory.CreateTempSubdirectory("simnum").FullName;
  try {
    TerrainTool.Core.Campaign.BmsTheater T(string name, params string[] acTypes) {
      string sim = Path.Combine(root, name + "Sim");
      Directory.CreateDirectory(Path.Combine(sim, "Acdata"));
      File.WriteAllLines(Path.Combine(sim, "Acdata", "AcTypes.lst"), new[] { acTypes.Length.ToString() }.Concat(acTypes));
      string tdf = Path.Combine(root, name + ".tdf");
      File.WriteAllText(tdf, $"name {name}\r\nsimdatadir {name}Sim\r\n");
      return new() { Name = name, Tdf = tdf, DataDir = root };
    }
    var p = new TerrainTool.Core.Database.Interchange.Plan { Src = T("Delta", "f16", "f15", "ef2000_delta"), Dst = T("Balkans", "f15", "f16") };
    List<(string, string)> Acd(int af) => new() { ("AirframeDatIdx", af.ToString()) };
    p.Records.Add(("ACD", 50, Acd(0)));   // f16: 0 → 1
    p.Records.Add(("ACD", 51, Acd(1)));   // f15: 1 → 0
    p.Records.Add(("ACD", 52, Acd(2)));   // ef2000_delta: not in Balkans, past the end of its list
    TerrainTool.Core.Database.SimCopy.CheckNumbers(p);
    string Af(int i) => p.Records[i].Fields.First(f => f.Field == "AirframeDatIdx").Value;
    Expect("same name at another position is renumbered", Af(0) == "1" && Af(1) == "0");
    Expect("a flight model missing in the destination blocks the install", p.Blocking.Count == 1 && p.Blocking[0].Contains("ef2000_delta"));
    Expect("the problem says it is past the end of the list", p.Problems.Any(x => x.Contains("past the end")));
    var same = new TerrainTool.Core.Database.Interchange.Plan { Src = p.Src, Dst = T("Delta2", "f16", "f15", "ef2000_delta") };
    same.Records.Add(("ACD", 50, Acd(2)));
    TerrainTool.Core.Database.SimCopy.CheckNumbers(same);
    Expect("same lists: nothing changed", same.Blocking.Count == 0 && same.Records[0].Fields[0].Item2 == "2");
  } finally { Directory.Delete(root, true); }
}

// "copy the Sim files": il modello di volo copiato porta con se' il cockpit (cartella) e i modelli 3D a cui punta (*_parent)
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} flight model refs: {what}"); }
  string root = Directory.CreateTempSubdirectory("fmrefs").FullName;
  try {
    TerrainTool.Core.Campaign.BmsTheater T(string name, bool ownPit, params string[] acTypes) {
      string sim = Path.Combine(root, name, "Sim");
      Directory.CreateDirectory(Path.Combine(sim, "Acdata"));
      File.WriteAllLines(Path.Combine(sim, "Acdata", "AcTypes.lst"), new[] { acTypes.Length.ToString() }.Concat(acTypes));
      Directory.CreateDirectory(Path.Combine(root, name, "Objects"));
      string tdf = Path.Combine(root, name, name + ".tdf");
      File.WriteAllText(tdf, $"name {name}\r\nsimdatadir {name}\\Sim\r\n" + (ownPit ? $"cockpitdir {name}\\Ckpt\r\n" : ""));
      return new() { Name = name, Tdf = tdf, DataDir = root, ObjectDir = Path.Combine(root, name, "Objects") };
    }
    var src = T("Delta", true, "f16", "ef2000_delta");
    File.WriteAllText(Path.Combine(root, "Delta", "Sim", "Acdata", "ef2000_delta.txtpb"), "airframe {\n  cockpit_name: \"EF2000\"\n  cockpit_wings_parent: 1234\n}\n");
    Directory.CreateDirectory(Path.Combine(root, "Delta", "Ckpt", "EF2000"));
    File.WriteAllText(Path.Combine(root, "Delta", "Ckpt", "EF2000", "3dckpit.dat"), "cockpitmodel 11000; // the main 3d cockpit model\ncockpitmodel2 11001;\ncockpitlegsmodel 2015; // F-16 legs\n");
    foreach (bool ownPit in new[] { true, false }) {
      var dst = T(ownPit ? "Balkans" : "Hellas", ownPit, "f16");
      var p = new TerrainTool.Core.Database.Interchange.Plan { Src = src, Dst = dst };
      p.Records.Add(("ACD", 60, new List<(string, string)> { ("AirframeDatIdx", "1") }));
      var empty = TerrainTool.Core.Database.BmsDatabase.Load(dst.ObjectDir);
      TerrainTool.Core.Database.SimCopy.Apply(p, empty, empty, root, (g, _) => g switch { 1234 => 5555, 11000 => 27000, 11001 => 27001, _ => g });
      var fm = p.Files.FirstOrDefault(f => f.Key.EndsWith("ef2000_delta.txtpb", StringComparison.OrdinalIgnoreCase));
      Expect($"{dst.Name}: wings model renumbered in the copied .txtpb", fm.Value.Text?.Contains("cockpit_wings_parent: 5555") == true);
      bool pitCopied = p.Files.Keys.Any(k => k.Replace('/', '\\').EndsWith(@"Ckpt\EF2000\3dckpit.dat", StringComparison.OrdinalIgnoreCase));
      if (ownPit) Expect("own cockpitdir: the cockpit folder is copied", pitCopied);
      if (ownPit) {
        var dat = p.Files.FirstOrDefault(f => Path.GetFileName(f.Key).Equals("3dckpit.dat", StringComparison.OrdinalIgnoreCase)).Value.Text ?? "";
        Expect("3dckpit.dat: the cockpit's own 3D models are copied and renumbered (BMS crashed on a missing 11000)",
          dat.Contains("cockpitmodel 27000;") && dat.Contains("cockpitmodel2 27001;") && dat.Contains("cockpitlegsmodel 2015;"));
      }
      else Expect("BMS's ckptart: not written, reported", !pitCopied && p.Problems.Any(x => x.Contains("EF2000") && x.Contains("never written")));
    }
  } finally { Directory.Delete(root, true); }
}

// Interchange: an aircraft copied with its squadron types also brings their flight types (BMS needs them to make a package flight)
{
  string efData = @"E:\BMS\downloads\ef2000_delta_v103\x\Data", bmsData = @"C:\Falcon BMS 4.38\Data";
  if (Directory.Exists(efData) && Directory.Exists(bmsData)) {
    var es = TerrainTool.Core.Campaign.BmsTheater.List(efData).First();
    var ed = TerrainTool.Core.Campaign.BmsTheater.List(bmsData).First(t => t.Name.Contains("Mideast", StringComparison.OrdinalIgnoreCase));
    var ep = TerrainTool.Core.Database.Interchange.MakeEntities(es, ed, bmsData, new List<int> { 6012, 6015, 2458 }, copySim: true);
    bool ok = ep.CtMap.ContainsKey(6014) && ep.CtMap.ContainsKey(6013) && ep.CtMap.ContainsKey(6017) && ep.CtMap.ContainsKey(6016);
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} interchange: squadron types come with their flight types (6014+6013, 6017+6016)");
  } else Console.WriteLine("EF2000 DELTA test data not found: interchange flight types not checked");
}
// Interchange: a texture a copied model names but nobody has (EF2000 cockpit, KoreaObj 9999) is reported, the plan is still written.
// The texture check runs directly on the cockpit models: a theater that already has the EF2000 (Israel, installed) reuses them unchecked.
{
  string efData = @"E:\BMS\downloads\ef2000_delta_v103\x\Data", bmsData = @"C:\Falcon BMS 4.38\Data";
  if (Directory.Exists(efData) && Directory.Exists(bmsData)) {
    var es = TerrainTool.Core.Campaign.BmsTheater.List(efData).First();
    var ed = TerrainTool.Core.Campaign.BmsTheater.List(bmsData).First(t => t.Name.Contains("Israel", StringComparison.OrdinalIgnoreCase));
    var ep = TerrainTool.Core.Database.Interchange.MakeEntities(es, ed, bmsData, new List<int> { 6012 }, copySim: true);
    string w = Directory.CreateTempSubdirectory("efwrite").FullName;
    bool wrote = true;
    try { TerrainTool.Core.Database.Interchange.Write(ep, w, Path.Combine(w, "out")); } catch (FileNotFoundException) { wrote = false; }
    finally { Directory.Delete(w, true); }
    var tp = new TerrainTool.Core.Database.Interchange.Plan { Src = es, Dst = ed, BmsObjects = ep.BmsObjects };
    for (int cm = 11000; cm <= 11004; cm++)
    {
      string? md = TerrainTool.Core.Database.Interchange.ModelDir(es, ep.BmsObjects, cm);
      if (md != null) TerrainTool.Core.Database.Interchange.CheckTextures(tp, es, ed, md, "cockpit " + cm);
    }
    // 9999.dds is a virtual texture of BMS (no file anywhere): never reported as missing
    bool ok = wrote && !tp.Problems.Any(x => x.Contains("9999.dds"));
    if (!ok) fail++;
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} interchange: the plan is written, BMS's virtual texture 9999.dds is not reported (EF2000 cockpit)");
  } else Console.WriteLine("EF2000 DELTA test data not found: missing texture not checked");
}
// Interchange EF2000 DELTA → Balkans (vrfgipjp, post 467704): the weapon's sim data and the rack groups its flight model names
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} interchange to Balkans: {what}"); }
  string efData = @"E:\BMS\downloads\ef2000_delta_v103\x\Data", bmsData = @"C:\Falcon BMS 4.38\Data";
  var balkans = Directory.Exists(bmsData) ? TerrainTool.Core.Campaign.BmsTheater.List(bmsData).FirstOrDefault(t => t.Name.Contains("Balkans", StringComparison.OrdinalIgnoreCase)) : null;
  if (Directory.Exists(efData) && balkans != null) {
    var es = TerrainTool.Core.Campaign.BmsTheater.List(efData).First();
    string? Field(TerrainTool.Core.Database.Interchange.Plan pl, string table, int num, string f) =>
      pl.Records.FirstOrDefault(r => r.Table == table && r.Num == num).Fields?.FirstOrDefault(x => x.Field == f).Value?.Trim();
    string FileText(TerrainTool.Core.Database.Interchange.Plan pl, string endsWith) =>
      pl.Files.Where(kv => kv.Key.Replace('/', '\\').EndsWith(endsWith, StringComparison.OrdinalIgnoreCase))
              .Select(kv => kv.Value.Text ?? (kv.Value.Src != null ? File.ReadAllText(kv.Value.Src) : "")).FirstOrDefault() ?? "";
    // Brimstone II: its CT points to SWD 602 (BRMSII → Misdata\Brimstone2.dat); Balkans' SWD end at 396
    var wp = TerrainTool.Core.Database.Interchange.MakeEntities(es, balkans, bmsData, new List<int> { 3608 }, copySim: true);
    int bct = wp.CtMap.GetValueOrDefault(3608, -1);
    string mover = Field(wp, "CT", bct, "MoverDefinitionData") ?? "";
    Expect($"Brimstone II CT {bct}: sim data renumbered (MoverDefinitionData {mover}, not 602)", mover.Length > 0 && mover != "602");
    Expect("Brimstone II: its SWD record is copied", int.TryParse(mover, out int swd) && Field(wp, "SWD", swd, "WpnName") == "BRMSII");
    // a Balkans that already got EF2000 DELTA has these files and groups: the plan rightly adds nothing, so there is nothing to check
    bool clean = !File.Exists(Path.Combine(bmsData, "Add-On Balkans", "Sim", "Misdata", "Brimstone2.dat"));
    if (!clean) Console.WriteLine("Balkans already has EF2000 DELTA's weapons (not a clean install): 3 interchange checks skipped");
    if (clean) Expect("Brimstone II: Misdata\\Brimstone2.dat is copied and listed in MisTypes.lst",
      wp.Files.Keys.Any(k => k.EndsWith(@"Misdata\Brimstone2.dat", StringComparison.OrdinalIgnoreCase)) && FileText(wp, @"Misdata\MisTypes.lst").Contains("Brimstone2"));
    // Brimstone I (vrfgipjp, post 467742: crash on the WPN page): SWD 148 'BRMSTN' is the same record in both theaters, but its
    // WpnDatIdx names AGM-114K.dat, which EF2000 DELTA changed (Display 1: the Maverick video the WPN page draws) and Balkans has
    // as in BMS (Display 0). The copied weapon needs the source's file; Balkans' own AGM-114K.dat (its Hellfire) stays as it is.
    foreach (bool replace in new[] { false, true })
    {
      var res = replace ? new Dictionary<string, TerrainTool.Core.Database.Interchange.ConflictChoice> { [TerrainTool.Core.Database.Interchange.ConflictKey("WCD", "Brimstone I")] = TerrainTool.Core.Database.Interchange.ConflictChoice.Replace } : null;
      var b1 = TerrainTool.Core.Database.Interchange.MakeEntities(es, balkans, bmsData, new List<int> { 2277 }, resolve: res, copySim: true);
      string mode = replace ? "Replace" : "Add as new";
      int b1ct = b1.CtMap.GetValueOrDefault(2277, -1);
      string m1 = Field(b1, "CT", b1ct, "MoverDefinitionData") ?? "";
      int.TryParse(m1, out int s1);
      string dat = Field(b1, "SWD", s1, "WpnDatIdx") ?? "";
      var mis = FileText(b1, @"Misdata\MisTypes.lst").Split('\n').Select(l => l.Trim()).ToList();
      string datName = int.TryParse(dat, out int di) && di + 1 < mis.Count ? mis[di + 1] : "?";   // first line: the count
      string? copied = b1.Files.FirstOrDefault(kv => kv.Key.EndsWith(@"Misdata\" + datName + ".dat", StringComparison.OrdinalIgnoreCase)).Value.Src;
      Expect($"Brimstone I ({mode}): a new SWD for the source's AGM-114K.dat (SWD {m1}, data '{datName}')",
        m1 != "148" && Field(b1, "SWD", s1, "WpnName") == "BRMSTN" && datName != "AGM-114K" && copied != null
        && File.ReadAllText(copied) == File.ReadAllText(Path.Combine(efData, @"Add-On EF2000 DELTA\Sim\Misdata\AGM-114K.dat")));
      Expect($"Brimstone I ({mode}): Balkans' own AGM-114K.dat is not written",
        !b1.Files.Keys.Any(k => k.EndsWith(@"Misdata\AGM-114K.dat", StringComparison.OrdinalIgnoreCase)));
    }
    // EF2000 AS: EF2000AS.txtpb names rack groups ef2k-*; Balkans lacks ef2k-IWP/CWP/CFP/FSUL/FSUR and has its own different ef2k-OWP/ITSPL
    var ap = TerrainTool.Core.Database.Interchange.MakeEntities(es, balkans, bmsData, new List<int> { 6018 }, copySim: true);
    string racks = FileText(ap, @"\bmsrack.dat"), fm = FileText(ap, @"\EF2000AS.txtpb");
    var groups = System.Text.RegularExpressions.Regex.Matches(fm, "hardpoint_grp: \"([^\"]*)\"").Select(x => x.Groups[1].Value).Where(x => x != "0").Distinct().ToList();   // "0": no group
    bool Defined(string kind, string name) => System.Text.RegularExpressions.Regex.IsMatch(racks, $@"^\s*define{kind}\s+{System.Text.RegularExpressions.Regex.Escape(name)}\s*(#.*)?$", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    if (clean) Expect($"every group the copied flight model names is in Balkans' BmsRack.dat ({string.Join(", ", groups)})", groups.Count >= 7 && groups.All(gn => Defined("group", gn)));
    Expect("ef2k-IWP (inner pylons, triple Brimstone) is added", Defined("group", "ef2k-IWP") && Defined("rack", "triple-brimstone"));
    Expect("Balkans' own ef2k-OWP is kept as it is, the copy names another group", racks.Contains("pylonct 2148 # R M2k PDLCT-S") && !groups.Contains("ef2k-OWP"));
    var iwp = System.Text.RegularExpressions.Regex.Match(racks, @"definegroup\s+ef2k-IWP\b[^\n]*\n(?:(?!\s*define)[^\n]*\n)*", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Value;
    var pyl = System.Text.RegularExpressions.Regex.Match(iwp, @"pylonct\s+(\d+)");
    if (clean) Expect($"ef2k-IWP's pylon (CT 6004 in EF2000 DELTA) is a CT the plan adds (pylonct {pyl.Groups[1].Value})",
      pyl.Success && int.Parse(pyl.Groups[1].Value) == ap.CtMap.GetValueOrDefault(6004, -1) && ap.Records.Any(r => r.Table == "CT" && r.Num == int.Parse(pyl.Groups[1].Value)));
  } else Console.WriteLine("EF2000 DELTA or Balkans not found: interchange to Balkans not checked");
}
// Interchange: an aircraft copied with its squadron's weapons (vrfgipjp's video: ALARM, Meteor, ASRAAM, tank copied one by one).
// The destination is the installed theater that lacks the most of them (the EF2000 may already be installed in some).
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} interchange squadron weapons: {what}"); }
  string efData = @"E:\BMS\downloads\ef2000_delta_v103\x\Data", bmsData = @"C:\Falcon BMS 4.38\Data";
  if (Directory.Exists(efData) && Directory.Exists(bmsData)) {
    var es = TerrainTool.Core.Campaign.BmsTheater.List(efData).First();
    TerrainTool.Core.Campaign.BmsTheater? dst = null; TerrainTool.Core.Database.Interchange.Plan? without = null; string leftLine = "";
    foreach (var t in TerrainTool.Core.Campaign.BmsTheater.List(bmsData))
    {
      var pl = TerrainTool.Core.Database.Interchange.MakeEntities(es, t, bmsData, new List<int> { 6018 }, copySim: true);
      if (pl.Problems.Any(x => x.Contains("never written") || x.Contains("nothing to copy"))) continue;
      var line = pl.Report.FirstOrDefault(l => l.Contains("weapons the destination does not have left out")) ?? "";
      if (line.Length > leftLine.Length) { dst = t; without = pl; leftLine = line; }
    }
    if (dst != null && without != null) {
      var dstDb = TerrainTool.Core.Database.BmsDatabase.Load(dst.ObjectDir);
      Expect($"{dst.Name}, without the option: the squadron's missing weapons are left out ({leftLine.Trim()})", leftLine.Length > 0);
      var with = TerrainTool.Core.Database.Interchange.MakeEntities(es, dst, bmsData, new List<int> { 6018 }, copySim: true, squadronWeapons: true);
      Expect($"{dst.Name}, with the option: nothing is left out", !with.Report.Any(l => l.Contains("weapons the destination does not have left out")));
      var newW = with.Records.Where(r => r.Table == "WCD" && dstDb.Get("WCD", r.Num) == null).ToList();
      var newNames = newW.Select(r => r.Fields.FirstOrDefault(f => f.Field == "Name").Value?.Trim() ?? "").ToList();
      int lo = leftLine.IndexOf("left out (", StringComparison.Ordinal) + "left out (".Length, hi = leftLine.LastIndexOf(')');
      var leftNames = lo >= "left out (".Length && hi > lo ? leftLine[lo..hi].TrimEnd('…').Split(", ").Select(x => x.Trim()).ToList() : new List<string>();
      var stored = with.Records.Where(r => r.Table == "SSD" && dstDb.Get("SSD", r.Num) == null).SelectMany(r => r.Fields)
        .Select(f => System.Text.RegularExpressions.Regex.Match(f.Field, @"^WpnStores_(\d+)$")).Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
      Expect($"the weapons left out before are added and are in the new squadron stores ({string.Join(", ", leftNames)})",
        leftNames.Count > 0 && leftNames.All(n => newW.Any(r => r.Fields.FirstOrDefault(f => f.Field == "Name").Value?.Trim() == n && stored.Contains(r.Num))));
      Expect("each added weapon has its CT entry", newW.All(w => with.Records.Any(r => r.Table == "CT" && r.Fields.Any(f => f.Field == "EntityIdx" && f.Value.Trim() == w.Num.ToString()) && r.Fields.Any(f => f.Field == "EntityType" && f.Value.Trim() == "6"))));
    } else Console.WriteLine("no installed theater lacks the EF2000's weapons: interchange squadron weapons not checked");
  } else Console.WriteLine("EF2000 DELTA not found: interchange squadron weapons not checked");
}
// Terrain leveling check: BMS levels every heightmap pixel whose corner point is inside a TLD polygon (first polygon wins)
{
  void ExpectT(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} leveling check: {what}"); }
  string tr = Directory.CreateTempSubdirectory("tldcheck").FullName;
  string objDir = Path.Combine(tr, "Objects"), ntDir = Path.Combine(tr, "NewTerrain"), trd = Path.Combine(objDir, "TerrainRelatedData");
  Directory.CreateDirectory(trd); Directory.CreateDirectory(Path.Combine(ntDir, "HeightMaps"));
  const int N = 1024;   // 32 km at 31.25 m per pixel
  File.WriteAllText(Path.Combine(ntDir, "Theater.txt"), "Theater name=T" + Environment.NewLine + "Theater size in KM=32" + Environment.NewLine + "Map size in pixels=1024");
  var hm = new short[N * N];
  for (int hr = 0; hr < N; hr++) for (int hc = 0; hc < N; hc++) hm[hr * N + hc] = (short)(600 + (hc >= 300 ? 200 : 0));   // a 200 ft seam at column 300
  using (var bw = new BinaryWriter(File.Create(Path.Combine(ntDir, "HeightMaps", "HeightMap.raw")))) foreach (var v in hm) bw.Write(v);
  double step = 32000.0 / N * 3.2808399;
  // polygon around rows r0..r1, cols c0..c1 (corner points of the pixels, half a pixel of margin)
  string Poly(double pct, int r0, int r1, int c0, int c1, double lo = -0.5, double hi = 0.5)
  {
    double x0 = (N - 1 - r1 + lo) * step, x1 = (N - 1 - r0 + hi) * step, y0 = (c0 + lo) * step, y1 = (c1 + hi) * step;
    var sb = new System.Text.StringBuilder("  terrain_level_polygon {\n    terrain_leveling_percentage: " + pct.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n");
    foreach (var (x, y) in new[] { (x0, y0), (x1, y0), (x1, y1), (x0, y1) })
      sb.Append("    terrain_level_point {\n      sim_grid_pos_x: " + x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "\n      sim_grid_pos_y: " + y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "\n    }\n");
    return sb.Append("  }\n").ToString();
  }
  void Tld(int id, int level, params string[] polys) => File.WriteAllText(Path.Combine(trd, $"TLD_{id:00000}.TPB"), "terrain_level_data {\n  terrain_level: " + level + "\n" + string.Concat(polys) + "}\n");
  File.WriteAllText(Path.Combine(trd, "TLD_00006.TPB"), "terrain_level_data { terrain_level: 35 " + Poly(100, 800, 805, 800, 805) + "} " +
                                                        "terrain_level_data { terrain_level: 120 " + Poly(100, 900, 905, 900, 905) + "}");   // two areas in one file
  Tld(1, 700, Poly(100, 100, 119, 290, 309), Poly(50, 95, 124, 285, 314));         // across the seam, 100% first: flat
  Tld(2, 650, Poly(20, 395, 424, 95, 124), Poly(100, 400, 419, 100, 119));          // 20% ring listed first: the 100% area gets 20%
  Tld(3, 650, Poly(100, 600, 600, 600, 600, 0.2, 0.4));                         // smaller than a pixel, between grid points: covers nothing
  Tld(4, 640, Poly(100, 110, 129, 300, 319));                                         // overlaps TLD 1
  Tld(5, 600, Poly(100, 700, 709, 100, 719));                                         // wider than 500 pixels from its corner
  // an old TerrainLevelingData.bin (16-byte records: pixel index, tile, index on tile, height): one pixel of TLD 1 at 650 instead of 700
  using (var bw = new BinaryWriter(File.Create(Path.Combine(ntDir, "HeightMaps", "TerrainLevelingData.bin")))) { bw.Write((uint)(110 * N + 300)); bw.Write((short)0); bw.Write((short)0); bw.Write(0); bw.Write((short)650); bw.Write((short)0); }
  var rep = TerrainTool.Core.Editor.TerrainLevelCheck.Run(objDir, ntDir);
  var r1 = rep.Rows.Single(x => x.CampId == 1); var r2 = rep.Rows.Single(x => x.CampId == 2); var r3 = rep.Rows.Single(x => x.CampId == 3);
  var r4 = rep.Rows.Single(x => x.CampId == 4); var r5 = rep.Rows.Single(x => x.CampId == 5);
  ExpectT("the 100% area across a seam ends flat at the level", r1.Pixels100 == 400 && r1.OffLevelPixels == 0);
  ExpectT("the seam under the area is reported (200 ft along column 300)", r1.Info.Any(i => i.Contains("200 ft") && i.Contains("column 300")));
  ExpectT("a ring listed before the 100% polygon takes its pixels", r2.Problems.Any(p => p.Contains("20%") && p.Contains("first")) && r2.Problems.Any(p => p.Contains("do not end at the level") && p.Contains("40 ft")) && r2.OffLevelPixels == 400 && r2.MaxOffFt == 40);
  ExpectT("a polygon that covers no pixel is reported", r3.Problems.Any(p => p.Contains("no heightmap pixel")));
  ExpectT("two files leveling the same pixels are reported", r4.Problems.Any(p => p.Contains("TLD_00001.TPB")) && r1.Problems.Any(p => p.Contains("TLD_00004.TPB")));
  ExpectT("a polygon wider than 500 pixels is reported as cut", r5.Problems.Any(p => p.Contains("500")) && r5.Pixels100 < 10 * 620);
  ExpectT("a TerrainLevelingData.bin that differs from the TLD files is reported", rep.Notes.Any(n => n.Contains("TerrainLevelingData.bin") && n.Contains("differs")));
  ExpectT("a file with two areas shows both levels", rep.Rows.Single(x => x.CampId == 6).Levels == "35/120" && r1.Levels == "700");
  ExpectT("the report has a CSV", rep.ToCsv().Split('\n').Length >= 6);
  Directory.Delete(tr, true);
}
// Parent.dat size check: BMS culls with max(radius, farthest corner of the Dimensions box) and draws nothing past the last AddLOD
{
  void ExpectS(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} model size: {what}"); }
  var town = TerrainTool.Core.Models.ModelChecks.SizeRules(new[] { 28520.24, -16572.24, -10118.07, 15436.83, 18454.26, -137.93, 0 }, new[] { 20000.0 }, 28000, 15000);
  ExpectS("a town whose last LOD ends inside it is reported", town.Any(i => i.Severity == "Warning" && i.Text.Contains("20000") && i.Text.Contains("28000")));
  ExpectS("its radius is fine (no radius message)", !town.Any(i => i.Text.Contains("radius")));
  ExpectS("its origin far from the middle is noted", town.Any(i => i.Severity == "Info" && i.Text.Contains("15000")));
  var small = TerrainTool.Core.Models.ModelChecks.SizeRules(new[] { 100.0, -10, 10, -10, 10, -5, 0 }, new[] { 6000.0, 60000 }, 400, 0);
  ExpectS("a radius too small for the vertices is a warning with the value to use", small.Any(i => i.Severity == "Warning" && i.Text.Contains("culling") && i.Text.Contains("400")));
  var corner = TerrainTool.Core.Models.ModelChecks.SizeRules(new[] { 10.0, -300, 300, -200, 200, -50, 0 }, new[] { 60000.0 }, 350, 0);
  ExpectS("the box corner raises the radius as in BMS (no warning)", corner.Count == 0);
  var big = TerrainTool.Core.Models.ModelChecks.SizeRules(new[] { 8000.0, -5000, 5000, -5000, 5000, -100, 0 }, new[] { 40000.0 }, 8000, 0);
  ExpectS("a large model with a near last LOD gets the stock advice", big.Any(i => i.Severity == "Info" && i.Text.Contains("1,000,000")));
  ExpectS("a large model with a far last LOD is fine", TerrainTool.Core.Models.ModelChecks.SizeRules(new[] { 8000.0, -5000, 5000, -5000, 5000, -100, 0 }, new[] { 1000000.0 }, 8000, 0).Count == 0);
  // BML vertices (x right, y up, z forward): tower top 89 ft up, a foundation skirt 293 ft under the ground, a corner 100/100 ft away
  var tower = new float[] { 0, 89, 0, 0, -293, 0, 100, 0, 100 };
  ExpectS("geometry under the bottom of the box (buried skirt) does not count", Math.Abs(TerrainTool.Core.Models.ModelChecks.VisibleReach(tower, 0) - 141.42) < 0.1);
  ExpectS("geometry inside the box counts (aircraft belly)", Math.Abs(TerrainTool.Core.Models.ModelChecks.VisibleReach(tower, 300) - 293) < 0.1);
  string m1047 = Path.Combine(Path.GetDirectoryName(bmsObjects)!, "objects", "Models", "1047");
  if (Directory.Exists(m1047))
    ExpectS("stock building 1047 (buried skirt) gets no culling warning", !TerrainTool.Core.Models.ModelChecks.Check(m1047).Any(i => i.Text.Contains("culling")));
  string m2663 = Path.Combine(Path.GetDirectoryName(bmsObjects)!, "objects", "Models", "2663");
  if (Directory.Exists(m2663))
    ExpectS("stock model 2663 (13,000 ft) has no size warning", !TerrainTool.Core.Models.ModelChecks.Check(m2663).Any(i => i.Severity != "Info" && (i.Text.Contains("LOD ends") || i.Text.Contains("culling"))));
  else Console.WriteLine("stock model 2663 not found: not checked");
}
// Launcher: a program Windows refuses to start gets an explanation (Dardo_01: CampaignEditor.exe "cannot access")
{
  void Expect2(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
  string lx = Path.Combine(Path.GetTempPath(), "launchhelp_" + Guid.NewGuid().ToString("N") + ".exe");
  File.WriteAllText(lx, "x");
  Expect2("launch: a plain file has no downloaded mark", !TerrainTool.Core.LaunchHelp.Downloaded(lx));
  File.WriteAllText(lx + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
  Expect2("launch: downloaded mark found", TerrainTool.Core.LaunchHelp.Downloaded(lx));
  Expect2("launch: access denied on a downloaded exe says Unblock", TerrainTool.Core.LaunchHelp.Explain(5, true, @"C:\BMS Suite").Contains("Unblock"));
  Expect2("launch: blocked by Smart App Control / policy", TerrainTool.Core.LaunchHelp.Explain(4551, false, @"C:\BMS Suite").Contains("Smart App Control"));
  Expect2("launch: blocked by the antivirus", TerrainTool.Core.LaunchHelp.Explain(225, false, @"C:\BMS Suite").Contains("Protection history"));
  Expect2("launch: other errors give no advice", TerrainTool.Core.LaunchHelp.Explain(2, false, @"C:\BMS Suite") == "");
  File.Delete(lx);
  // The launcher takes the downloaded mark off the Suite's programs at start: exes and dlls in subfolders, data left alone
  string ud = Path.Combine(Path.GetTempPath(), "unblock_" + Guid.NewGuid().ToString("N"));
  string uexe = Path.Combine(ud, "Programs", "Tool", "Tool.exe"), udll = Path.Combine(ud, "Programs", "Tool", "Lib.dll"), udata = Path.Combine(ud, "Settings", "notes.txt");
  foreach (var f in new[] { uexe, udll, udata }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, "x"); File.WriteAllText(f + ":Zone.Identifier", "[ZoneTransfer]" + Environment.NewLine + "ZoneId=3"); }
  int un = TerrainTool.Core.LaunchHelp.Unblock(ud);
  Expect2("launch: Unblock takes the mark off exes and dlls in subfolders", un == 2 && !TerrainTool.Core.LaunchHelp.Downloaded(uexe) && !TerrainTool.Core.LaunchHelp.Downloaded(udll) && File.ReadAllText(uexe) == "x");
  Expect2("launch: Unblock leaves other files alone", TerrainTool.Core.LaunchHelp.Downloaded(udata));
  Expect2("launch: Unblock again finds nothing to do", TerrainTool.Core.LaunchHelp.Unblock(ud) == 0);
  Expect2("launch: Unblock of a missing folder does nothing", TerrainTool.Core.LaunchHelp.Unblock(Path.Combine(ud, "nope")) == 0);
  Directory.Delete(ud, true);
}
// Campaign Editor export / import (Korea KTO Save0.cam of the installed BMS)
string kktoCam = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(bmsObjects)!)!, "Campaign", "Save0.cam");
if (File.Exists(kktoCam)) {
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
  var xdb = TerrainTool.Core.Campaign.CampaignDb.Load(new[] { bmsObjects });
  var xd = TerrainTool.Core.Campaign.CampaignDoc.Load(kktoCam, xdb.ClassOf);
  string xdir = Directory.CreateTempSubdirectory("campexport").FullName;
  try {
    string F(CC.ExportTable t, CC.ExportFormat f) => Path.Combine(xdir, $"{t}.{(f == CC.ExportFormat.Xml ? "xml" : "csv")}");
    foreach (var t in new[] { CC.ExportTable.Objectives, CC.ExportTable.Units })
      foreach (var f in new[] { CC.ExportFormat.Xml, CC.ExportFormat.Csv }) CC.CampaignExport.Write(F(t, f), xd, xdb, t, f);
    Expect("export: objectives rows", CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Objectives).Count == xd.Objectives.Count);
    Expect("export: units rows", CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Units).Count == xd.Units!.Units.Count);
    Expect("export: csv header", File.ReadLines(F(CC.ExportTable.Units, CC.ExportFormat.Csv)).First().TrimStart('﻿') == string.Join(",", CC.CampaignExport.Columns(CC.ExportTable.Units)));
    var urows = CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Units);
    Expect("export: OrdersName column (name for ground units, empty for the others)",
      CC.CampaignExport.Columns(CC.ExportTable.Units).Contains("OrdersName") && !CC.CampaignExport.Editable(CC.ExportTable.Units).Contains("OrdersName")
      && xd.Units!.Units.Zip(urows).All(p => p.Second["OrdersName"] == (p.First.IsGround ? CC.CampUnit.OrdersName(p.First.Orders) : "")));
    var xo = System.Xml.Linq.XDocument.Load(F(CC.ExportTable.Objectives, CC.ExportFormat.Xml));
    Expect("export: xml rows", xo.Root!.Name.LocalName == "Objectives" && xo.Root.Elements().Count() == xd.Objectives.Count);

    // import: the untouched export changes nothing
    foreach (var t in new[] { CC.ExportTable.Objectives, CC.ExportTable.Units })
      foreach (var f in new[] { CC.ExportFormat.Xml, CC.ExportFormat.Csv }) {
        var pl = CC.CampaignImport.Plan(xd, t, F(t, f));
        Expect($"import: untouched export gives 0 changes ({t} {f})", pl.Changes.Count == 0 && pl.Skipped.Count == 0);
      }
    // a CSV as Excel saves it in Europe (';'), with edited values
    var cols = CC.CampaignExport.Columns(CC.ExportTable.Units);
    string Cell(string v) => v.IndexOfAny(new[] { ';', '"' }) < 0 ? v : "\"" + v.Replace("\"", "\"\"") + "\"";
    string SemiCsv(List<Dictionary<string, string>> rs, string name) {
      string p = Path.Combine(xdir, name);
      File.WriteAllLines(p, new[] { string.Join(";", cols) }.Concat(rs.Select(r => string.Join(";", cols.Select(c => Cell(r[c]))))));
      return p;
    }
    var units = xd.Units!.Units;
    var bn = units.First(u => u.Kind == CC.UnitKind.Battalion && u.X > 1 && u.X < xd.TheaterSizeX - 2);
    var br = units.First(u => u.Kind == CC.UnitKind.Brigade);
    byte otherTeam = (byte)Enumerable.Range(1, xd.Teams!.Teams.Count - 1).First(i => i != br.Owner);
    var (oOrders, oMorale, oX, oOwner) = (bn.Orders, bn.Morale, bn.X, br.Owner);
    var rows = CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Units);
    var rb = rows.First(r => r["Id"] == bn.Id.ToString()); var rr = rows.First(r => r["Id"] == br.Id.ToString());
    rb["Orders"] = ((bn.Orders + 1) % 12).ToString(); rb["Morale"] = ((bn.Morale + 10) % 101).ToString(); rb["X"] = (bn.X + 1).ToString();
    rr["Owner"] = otherTeam.ToString();
    string edited = SemiCsv(rows, "edited.csv");
    var plan = CC.CampaignImport.Plan(xd, CC.ExportTable.Units, edited);
    Expect("import: csv changes apply (4 changes)", plan.Changes.Count == 4 && plan.Skipped.Count == 0);
    var undo = CC.CampaignImport.Apply(xd, plan);
    Expect("import: csv changes apply (values)", bn.Orders == (oOrders + 1) % 12 && bn.Morale == (oMorale + 10) % 101 && bn.X == oX + 1 && br.Owner == otherTeam);
    undo();
    Expect("import: undo restores", bn.Orders == oOrders && bn.Morale == oMorale && bn.X == oX && br.Owner == oOwner);
    // invalid values and unknown rows
    rows = CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Units);
    rb = rows.First(r => r["Id"] == bn.Id.ToString());
    rb["Owner"] = "99"; rb["Division"] = (bn.Division + 1).ToString();
    var ghost = new Dictionary<string, string>(rb) { ["Id"] = "9:999999" };
    rows.Add(ghost);
    plan = CC.CampaignImport.Plan(xd, CC.ExportTable.Units, SemiCsv(rows, "invalid.csv"));
    Expect("import: invalid values skipped", plan.Changes.Count == 1 && plan.Changes[0].Field == "Division" && plan.Skipped.Any(s => s.Contains("is not a team")));
    Expect("import: unknown id listed", plan.Skipped.Any(s => s.Contains("unknown Id 9:999999")));
    bool refused = false;
    try { CC.CampaignImport.Plan(xd, CC.ExportTable.Objectives, edited); } catch (InvalidDataException) { refused = true; }
    Expect("import: wrong table refused", refused);
    // final review fixes
    if (xd.CanEditObjectives) {
      var lx = System.Xml.Linq.XDocument.Load(F(CC.ExportTable.Objectives, CC.ExportFormat.Xml));
      var le = lx.Root!.Elements().First();
      le.Element("Line")!.Value = ((int.Parse(le.Element("Line")!.Value) + 1) % 4).ToString();
      string lp = Path.Combine(xdir, "line.xml"); lx.Save(lp);
      var lplan = CC.CampaignImport.Plan(xd, CC.ExportTable.Objectives, lp, autoLines: true);
      Expect("import: Line left out when Auto front lines is on", lplan.Changes.Count == 0 && lplan.Skipped.Any(s => s.Contains("Auto front lines")));
      Expect("import: Line applies when Auto front lines is off", CC.CampaignImport.Plan(xd, CC.ExportTable.Objectives, lp).Changes.Count == 1);
    }
    var keepCulture = CultureInfo.CurrentCulture;
    try {
      CultureInfo.CurrentCulture = new CultureInfo("it-IT");
      string pit = Path.Combine(xdir, "it.csv");
      CC.CampaignExport.Write(pit, xd, xdb, CC.ExportTable.Units, CC.ExportFormat.Csv);
      Expect("export: csv uses the system list separator (it-IT ';')", File.ReadLines(pit).First().TrimStart('\uFEFF') == string.Join(";", CC.CampaignExport.Columns(CC.ExportTable.Units)));
      var ipl = CC.CampaignImport.Plan(xd, CC.ExportTable.Units, pit);
      Expect("import: untouched export gives 0 changes under it-IT", ipl.Changes.Count == 0 && ipl.Skipped.Count == 0);
    } finally { CultureInfo.CurrentCulture = keepCulture; }
    var target = xd.Objectives.First(o => o.Id.ToString() != bn.AssignedObj.ToString());
    var oldDest = xd.Units!.Dest(bn);
    rows = CC.CampaignExport.Rows(xd, xdb, CC.ExportTable.Units);
    rows.First(r => r["Id"] == bn.Id.ToString())["AssignedObjective"] = target.Id.ToString();
    var aundo = CC.CampaignImport.Apply(xd, CC.CampaignImport.Plan(xd, CC.ExportTable.Units, SemiCsv(rows, "aobj.csv")));
    Expect("import: AssignedObjective also sets the destination", bn.AssignedObj.ToString() == target.Id.ToString() && xd.Units.Dest(bn) == (target.X + 1, target.Y + 1));
    aundo();
    Expect("import: undo restores the destination", xd.Units.Dest(bn) == oldDest && bn.AssignedObj.ToString() != target.Id.ToString());
    // Build theater: an objective whose CT exists but is not an objective (Gibraltar crash in ObjectiveClass, CT 5253)
    {
      string bad = Path.Combine(xdir, "badct.cam"); File.Copy(kktoCam, bad);
      var af = TerrainTool.Core.Dds.CampaignArchive.Read(bad);
      int oi = af.FindIndex(f => f.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase));
      var od = af[oi].Data; short ocount = BitConverter.ToInt16(od, 0);
      var oraw = TerrainTool.Core.Dds.CampaignArchive.Expand(od.AsSpan(10), BitConverter.ToInt32(od, 2));
      var rec = TerrainTool.Core.Dds.CampaignArchive.ParseObjectives(oraw, ocount)[0];
      int goodCt = BitConverter.ToInt16(oraw, rec.Start) - 100, ofc = oraw[rec.FeatureCountAt];
      BitConverter.TryWriteBytes(oraw.AsSpan(rec.Start, 2), (short)(5253 + 100)); BitConverter.TryWriteBytes(oraw.AsSpan(rec.Start + 10, 2), (short)(5253 + 100));
      var oc = TerrainTool.Core.Dds.CampaignArchive.CompressLiteral(oraw);
      var ond = new byte[10 + oc.Length]; Array.Copy(od, ond, 6); BitConverter.TryWriteBytes(ond.AsSpan(6, 4), oc.Length); oc.CopyTo(ond, 10);
      af[oi] = (af[oi].Name, ond); TerrainTool.Core.Dds.CampaignArchive.Write(bad, af);
      var objCts = xdb.Ct.Where(kv => kv.Value.EntityType == 3).Select(kv => kv.Key).ToHashSet();
      var slog = TerrainTool.Core.Dds.CampaignArchive.SyncObjectiveTypes(bad, id => id == rec.CampId ? new[] { goodCt } : Array.Empty<int>(),
        new Dictionary<int, int> { [goodCt] = ofc }, 5347, objCts);
      Expect("build: objective with a CT that is not an objective gets its layout's CT back", TerrainTool.Core.Dds.CampaignArchive.ObjectiveTypes(bad)![rec.CampId].Ct == goodCt
        && slog!.Any(l => l.Contains("CT 5253 is not an objective")));
    }
    // Install: saves of the old theater with objectives from the scenario (Gibraltar TE_00..., Auto Save.cam) are moved out, not left to crash BMS
    {
      string tg = Path.Combine(xdir, "target"), src = Path.Combine(xdir, "install"), bk = Path.Combine(xdir, "backup");
      Directory.CreateDirectory(tg); Directory.CreateDirectory(src);
      void Make(string path, string ver, bool ownObj) {
        var fs = TerrainTool.Core.Dds.CampaignArchive.Read(kktoCam).Where(f => ownObj || !f.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase))
          .Select(f => f.Name.EndsWith(".ver", StringComparison.OrdinalIgnoreCase) ? (f.Name, System.Text.Encoding.ASCII.GetBytes(ver)) : f).ToList();
        TerrainTool.Core.Dds.CampaignArchive.Write(path, fs);
      }
      Make(Path.Combine(tg, "TE_00.tac"), "108", false);       // 4.37 TE, objectives from the scenario: moved
      Make(Path.Combine(tg, "My 438 TE.tac"), "118", false);   // made with 4.38: stays
      Make(Path.Combine(tg, "Auto Save.cam"), "108", true);    // own objectives: stays
      Make(Path.Combine(tg, "save1.cam"), "108", false);       // installed by the project: stays
      File.Copy(Path.Combine(tg, "save1.cam"), Path.Combine(src, "save1.cam"));
      var mlog = CC.ProjectCampaign.MoveOldScenarioSaves(tg, src, bk);
      Expect("install: old scenario saves moved out of the add-on", !File.Exists(Path.Combine(tg, "TE_00.tac")) && File.Exists(Path.Combine(bk, "Campaign", "Not migrated", "TE_00.tac"))
        && File.Exists(Path.Combine(tg, "My 438 TE.tac")) && File.Exists(Path.Combine(tg, "Auto Save.cam")) && File.Exists(Path.Combine(tg, "save1.cam"))
        && mlog.Count == 1 && mlog[0].Contains("TE_00.tac"));
    }
    // saved and reloaded
    if (xd.CanEditObjectives) {
      var xml = System.Xml.Linq.XDocument.Load(F(CC.ExportTable.Objectives, CC.ExportFormat.Xml));
      var first = xml.Root!.Elements().First();
      string oid = first.Element("Id")!.Value; int prio = (int.Parse(first.Element("Priority")!.Value) + 7) % 256;
      first.Element("Priority")!.Value = prio.ToString();
      string px = Path.Combine(xdir, "prio.xml"); xml.Save(px);
      var fresh = CC.CampaignDoc.Load(kktoCam, xdb.ClassOf);
      CC.CampaignImport.Apply(fresh, CC.CampaignImport.Plan(fresh, CC.ExportTable.Objectives, px));
      string saved = Path.Combine(xdir, "saved.cam"); fresh.Save(saved);
      var back = CC.CampaignDoc.Load(saved, xdb.ClassOf);
      Expect("import: saved and reloaded", back.Objectives.First(o => o.Id.ToString() == oid).Priority == prio);
    } else Console.WriteLine("Save0.cam has no objectives of its own: save test skipped");
  } finally { Directory.Delete(xdir, true); }
} else Console.WriteLine("Korea KTO Save0.cam not installed: export / import not checked");

// Korea TvT (solo database compilato): la campagna si legge con il suo database, non con quello di BMS
string tvt = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(bmsObjects)!)!, "Add-On Korea TvT");
string tvtCam = Path.Combine(tvt, "Campaign", "TvT_Start.cam");
if (File.Exists(tvtCam)) {
  var tdb = TerrainTool.Core.Campaign.CampaignDb.Load(new[] { Path.Combine(tvt, "TerrData", "Objects"), bmsObjects }, compiledInFirstDir: true);
  var doc = TerrainTool.Core.Campaign.CampaignDoc.Load(tvtCam, tdb.ClassOf);
  int units = doc.Units?.Units.Count ?? 0;
  // BMS can write Korea's database over TvT's compiled files: then its own 5347 classes cannot be checked, the units still are
  string ownCt = Path.Combine(tvt, "TerrData", "Objects", "FALCON4.CT"), koreaCt = Path.Combine(bmsObjects, "FALCON4.CT");
  bool koreas = File.Exists(ownCt) && File.Exists(koreaCt) && File.ReadAllBytes(ownCt).AsSpan().SequenceEqual(File.ReadAllBytes(koreaCt));
  if (koreas) Console.WriteLine("Korea TvT's compiled database is a copy of Korea's: its number of classes is not checked");
  bool ok = tdb.Compiled && (koreas || tdb.Ct.Count == 5347) && doc.Units?.Error == null && units == 675 && doc.Teams?.Error == null;
  if (!ok) fail++;
  Console.WriteLine($"{(ok ? "OK  " : "FAIL")} Korea TvT with its compiled database: {tdb.Ct.Count} CT, {units} units, unit error {doc.Units?.Error ?? "none"}, team error {doc.Teams?.Error ?? "none"}");
} else Console.WriteLine("Korea TvT not installed: not checked");

// CampObjData.XML that doesn't belong to the theater (US Southwest ships Korea's): the objectives come from its campaign files
{
  string bd = @"C:\Falcon BMS 4.38\Data";
  string ktoCamp = Path.Combine(bd, "Campaign"), ktoObj = Path.Combine(bd, "TerrData", "Objects");
  string balCamp = Path.Combine(bd, "Add-On Balkans", "Campaign"), balObj = Path.Combine(bd, "Add-On Balkans", "Terrdata", "objects");
  if (Directory.Exists(ktoCamp) && Directory.Exists(balCamp)) {
    void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} CampObjData: {what}"); }
    string tmp = Path.Combine(Path.GetTempPath(), "coretest_campobj_" + Guid.NewGuid().ToString("N"));
    try {
      // Korea: its XML matches its campaign, it is used as it is
      string? k = CC.TheaterCampObj.Resolve(ktoCamp, ktoObj, Path.Combine(tmp, "kto"), out string kNote);
      E($"Korea keeps its own XML ({kNote})", k != null && Path.GetFullPath(k).Equals(Path.GetFullPath(Path.Combine(ktoCamp, "CampObjData.XML")), StringComparison.OrdinalIgnoreCase));
      // generated from Korea's campaign it gives the same objectives as Korea's XML
      var fromCam = CC.TheaterCampObj.FromCampaign(CC.TheaterCampObj.SourceFile(ktoCamp)!, ktoObj);
      var ktoXml = CC.TheaterCampObj.ReadXml(Path.Combine(ktoCamp, "CampObjData.XML"));
      int same = fromCam.Count(o => ktoXml.TryGetValue(o.CampId, out var x) && x.Ocd == o.Ocd && x.Name == o.Name
                                     && Math.Abs(x.X - o.X) < 1 && Math.Abs(x.Y - o.Y) < 1 && Math.Abs(((x.Heading - o.Heading) % 360 + 540) % 360 - 180) < 0.01);
      E($"Korea from Save0.cam: {same} of {fromCam.Count} same as the XML ({ktoXml.Count})", fromCam.Count > 5000 && same >= fromCam.Count * 0.99);
      // Balkans campaign with Korea's XML: a new XML from the campaign, the same as Balkans' own
      string fake = Path.Combine(tmp, "camp");
      Directory.CreateDirectory(fake);
      File.Copy(CC.TheaterCampObj.SourceFile(balCamp)!, Path.Combine(fake, Path.GetFileName(CC.TheaterCampObj.SourceFile(balCamp)!)));
      File.Copy(Path.Combine(ktoCamp, "CampObjData.XML"), Path.Combine(fake, "CampObjData.XML"));
      string cache = Path.Combine(tmp, "cache");
      string? b = CC.TheaterCampObj.Resolve(fake, balObj, cache, out string bNote);
      E($"Balkans with Korea's XML: generated ({bNote})", b != null && b.StartsWith(cache, StringComparison.OrdinalIgnoreCase) && bNote.Length > 0);
      if (b != null) {
        var gen = CC.TheaterCampObj.ReadXml(b);
        var bal = CC.TheaterCampObj.ReadXml(Path.Combine(balCamp, "CampObjData.XML"));
        int bs = gen.Values.Count(o => bal.TryGetValue(o.CampId, out var x) && x.Ocd == o.Ocd && x.Name == o.Name && Math.Abs(x.X - o.X) < 1 && Math.Abs(x.Y - o.Y) < 1);
        E($"generated = Balkans' own XML: {bs} of {gen.Count} ({bal.Count})", gen.Count > 3000 && bs >= gen.Count * 0.99);
      }
      // Terrain Tool's "airbases of a theater": the Balkans bases, not Korea's
      var balT = CC.BmsTheater.List(bd).First(t => t.Name.Contains("Balkans", StringComparison.OrdinalIgnoreCase));
      var fakeT = new CC.BmsTheater { Name = "FakeBalkans", Tdf = balT.Tdf, DataDir = bd, CampaignDir = fake, ObjectDir = balObj, ModelsDir = balT.ModelsDir, TerrainDir = balT.TerrainDir, NewTerrainDir = balT.NewTerrainDir };
      var realBases = CC.TheaterBaseImport.FromTheater(balT).Bases.Select(x => x.Name).OrderBy(x => x).ToList();
      var fakeImp = CC.TheaterBaseImport.FromTheater(fakeT);
      var fakeBases = fakeImp.Bases.Select(x => x.Name).OrderBy(x => x).ToList();
      E($"Terrain Tool airbases: {fakeBases.Count} Balkans bases from the campaign ({string.Join(" ", fakeImp.Notes.Take(1))})", realBases.Count > 10 && realBases.SequenceEqual(fakeBases));
    } finally { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
  } else Console.WriteLine("Korea or Balkans not installed: CampObjData check skipped");
}

// a new project has no old theater of its own (not the author's E:\Add-On Mideast128); the add-on name then comes from the project
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} new project: {what}"); }
  var np = new TerrainTool.Core.Project.TheaterProject();
  np.Theater.Name = "US Southwest";
  E($"no old theater by default ('{np.OldTheaterFolder}')", np.OldTheaterFolder == "");
  E($"add-on name without old theater: {np.AddOnName}", np.AddOnName == "Add-On US Southwest");
  np.OldTheaterFolder = @"C:\Falcon BMS 4.38\Data\Add-On USSouthwest";
  E($"add-on name from the old theater: {np.AddOnName}", np.AddOnName == "Add-On USSouthwest");
  string bdn = @"C:\Falcon BMS 4.38\Data";
  if (Directory.Exists(bdn)) {
    var balT = CC.BmsTheater.List(bdn).First(t => t.Name.Contains("Balkans", StringComparison.OrdinalIgnoreCase));
    E($"from an installed theater: {CC.TheaterWorkspace.AddOnRoot(balT)}", CC.TheaterWorkspace.AddOnRoot(balT).Equals(Path.Combine(bdn, "Add-On Balkans"), StringComparison.OrdinalIgnoreCase));
  }
}

// campaign trigger files (.tri): the rules BMS 4.38 follows
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} triggers: {what}"); }
  List<CC.TriIssue> Chk(string body, string init = "#TOTAL_EVENTS 5\n", CC.TriContext? ctx = null, bool end = true) =>
    CC.TriggerCheck.Check(init + "#ENDINIT\n" + body + (end ? "#ENDSCRIPT\n" : ""), ctx);
  bool Has(List<CC.TriIssue> l, CC.IssueLevel lv, int line, string word) =>
    l.Any(i => i.Level == lv && i.Line == line && i.Message.Contains(word, StringComparison.OrdinalIgnoreCase));
  string Dump(List<CC.TriIssue> l) => string.Join(" | ", l.Select(i => $"{i.Level} {i.Line}: {i.Message}"));

  var ok = Chk("#IF_NOT_EVENT_PLAYED 1\n\t#IF_CONTROLLED 2 OR 10 11\n\t\t#SET_PAK_PRIORITY 2 10 100\n\t\t#DO_EVENT 1\n\t#ENDIF\n#ENDIF\n");
  E($"clean script has no errors or warnings ({Dump(ok)})", ok.All(i => i.Level == CC.IssueLevel.Info));
  var l1 = Chk("#DO_EVENT 5\n#DO_EVENT 0\n");
  E($"#DO_EVENT >= TOTAL / 0 ignored ({Dump(l1)})", Has(l1, CC.IssueLevel.Warning, 3, "ignored") && Has(l1, CC.IssueLevel.Warning, 4, "ignored"));
  var l2 = Chk("#IF_NOT_EVENT_PLAYED 9\n#ENDIF\n#IF_EVENT_PLAYED 9\n#ENDIF\n");
  E($"event out of range: NOT always true, PLAYED always false ({Dump(l2)})", Has(l2, CC.IssueLevel.Warning, 3, "always true") && Has(l2, CC.IssueLevel.Warning, 5, "always false"));
  var l3 = Chk("#IF_CAMPAIGN_DAY >= 4 days\n#ENDIF\n#IF_SUPPLY 2 > 50\n#ENDIF\n#IF_CONTROLLED 2 ANY 10\n#ENDIF\n#IF_SOMETHING 1\n#ENDIF\n");
  E($"wrong count / bad AND-OR / unknown #IF = always true, bad operator = always false ({Dump(l3)})",
    Has(l3, CC.IssueLevel.Warning, 3, "always true") && Has(l3, CC.IssueLevel.Warning, 5, "always false")
    && Has(l3, CC.IssueLevel.Warning, 7, "always true") && Has(l3, CC.IssueLevel.Warning, 9, "always true"));
  var l4 = Chk("#CHANGE_RELATIONS 2 6 war\n#SET_PAK_PRIORITY 2 abc 100\n");
  E($"lowercase relation and text for a number crash ({Dump(l4)})", Has(l4, CC.IssueLevel.Error, 3, "War") && Has(l4, CC.IssueLevel.Error, 4, "number"));
  var l5 = Chk("#DO_EVENT 1\n", end: false);
  E($"missing #ENDSCRIPT ({Dump(l5)})", l5.Any(i => i.Level == CC.IssueLevel.Error && i.Message.Contains("#ENDSCRIPT")));
  var l6 = CC.TriggerCheck.Check("#TOTAL_EVENTS 5\n  #SET_EVENT 2\n#SET_EVENT\t3\n#SET_EVENT 7\n#ENDINIT \n#ENDSCRIPT\n");
  E($"init: indented / tab / out of range / #ENDINIT not alone ({Dump(l6)})",
    Has(l6, CC.IssueLevel.Warning, 2, "column") && Has(l6, CC.IssueLevel.Error, 3, "tab") && Has(l6, CC.IssueLevel.Error, 4, "#TOTAL_EVENTS")
    && l6.Any(i => i.Level == CC.IssueLevel.Error && i.Message.Contains("#ENDINIT")));
  var l7 = Chk("#IF_EVENT_PLAYED 1\n#ENDIF//x\n#ENDIF\n#DO MONOLOG hi\n#SET_TEMPO 150\n");
  E($"keyword glued to a comment / unknown token / no effect ({Dump(l7)})",
    Has(l7, CC.IssueLevel.Warning, 4, "comment") && Has(l7, CC.IssueLevel.Warning, 6, "unrecognized") && Has(l7, CC.IssueLevel.Info, 7, "no effect"));
  var ctx = new CC.TriContext { Objectives = new HashSet<int> { 10, 11 }, Teams = new HashSet<int> { 1, 2 }, Units = new HashSet<int> { 500 } };
  var l8 = Chk("#IF_CONTROLLED 2 AND 10 99\n#ENDIF\n#CHANGE_RELATIONS 2 6 War\n#ACTIVATE_UNITS 500 501\n", ctx: ctx);
  E($"unknown objective / team / unit ({Dump(l8)})", Has(l8, CC.IssueLevel.Warning, 3, "99") && Has(l8, CC.IssueLevel.Warning, 5, "team 6") && Has(l8, CC.IssueLevel.Warning, 6, "501"));
  var l9 = Chk("#IF_RANDOM_CHANCE 10\n#ENDIF\n#IF_NOT_EVENT_PLAYED 2\n#IF_RANDOM_CHANCE 10\n#DO_EVENT 2\n#ENDIF\n#ENDIF\n");
  E($"unguarded random chance ({Dump(l9)})", Has(l9, CC.IssueLevel.Info, 3, "every 5") && !l9.Any(i => i.Line == 6));
  var deep = string.Concat(Enumerable.Repeat("#IF_EVENT_PLAYED 1\n", 10)) + "#DO_EVENT 1\n" + string.Concat(Enumerable.Repeat("#ENDIF\n", 10));
  var l10 = Chk(deep);
  E($"nesting deeper than 9 ({Dump(l10)})", l10.Any(i => i.Level == CC.IssueLevel.Error && i.Message.Contains("9")));
  var l11 = Chk("#IF_EVENT_PLAYED 1\n");
  E($"#IF without #ENDIF ({Dump(l11)})", l11.Any(i => i.Level == CC.IssueLevel.Warning && i.Message.Contains("#ENDIF")));

  string balSave0 = @"C:\Falcon BMS 4.38\Data\Add-On Balkans\Campaign\save0.tri", ktoSave0 = @"C:\Falcon BMS 4.38\Data\Campaign\Save0.tri";
  if (File.Exists(balSave0) && File.Exists(ktoSave0)) {
    var bal = CC.TriggerCheck.Check(File.ReadAllText(balSave0));
    E($"Balkans save0: event 28 with #TOTAL_EVENTS 28 found ({Dump(bal.Where(i => i.Line == 507 || i.Line == 511).ToList())})", bal.Any(i => i.Line == 507 && i.Level == CC.IssueLevel.Warning) && bal.Any(i => i.Line == 511 && i.Level == CC.IssueLevel.Warning));
    var kto = CC.TriggerCheck.Check(File.ReadAllText(ktoSave0));
    E($"Korea Save0: no errors ({Dump(kto.Where(i => i.Level == CC.IssueLevel.Error).ToList())})", kto.All(i => i.Level != CC.IssueLevel.Error));
  }
}

// Real weather import: GRIB2 reader
fail += RealWeatherTests.Grib();
fail += RealWeatherTests.Source();
fail += RealWeatherTests.Mapping();
fail += CustomDemTests.Run();
fail += AirbaseTargetsTests.Run();
fail += OldTerrainFitTests.Run();
fail += TheaterInstallTests.Run();
fail += ObjectiveNumbersTests.Run();
fail += GroundOrdersTests.Run();
fail += ShipOrdersTests.Run();

// TE weather map (.fmap): read / write / v5 -> v8, against the BMS files
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} weather map: {what}"); }
  string bd = @"C:\Falcon BMS 4.38\Data", kc = Path.Combine(bd, "Campaign");
  if (Directory.Exists(kc)) {
    var files = Directory.EnumerateFiles(bd, "*.fmap", SearchOption.AllDirectories)
      .Where(f => !f.Contains("WeatherMapsUpdates", StringComparison.OrdinalIgnoreCase))
      // old add-ons still carry maps of earlier BMS versions (59 cells, no version number): not BMS 4.38 files
      .Where(f => { using var r = new BinaryReader(File.OpenRead(f)); return r.BaseStream.Length >= 4 && r.ReadInt32() is 5 or 8; }).Take(200).ToList();
    var bad = files.Where(f => !CC.WeatherMap.Read(f).ToBytes().AsSpan().SequenceEqual(File.ReadAllBytes(f))).ToList();
    E($"{files.Count} BMS .fmap files read and written back byte for byte ({string.Join(", ", bad.Select(Path.GetFileName))})", files.Count > 20 && bad.Count == 0);
    var sun8 = CC.WeatherMap.Read(Path.Combine(kc, "Sunny.fmap")).ToVersion(8);
    var suwon = CC.WeatherMap.Read(Path.Combine(kc, "TR_BMS_07_Flameout.fmap"));
    var diff = Enumerable.Range(0, 30).Where(f => !sun8.Planes[f].AsSpan().SequenceEqual(suwon.Planes[f])).ToList();
    E($"Sunny.fmap v5 -> v8 = what BMS saved for TR_BMS_07_Flameout (all Sunny) except visibility (planes differing: {string.Join(",", diff)})",
      sun8.Version == 8 && sun8.FieldCount == 30 && diff.SequenceEqual(new[] { 28 }) && sun8.HeaderExtra.SequenceEqual(suwon.HeaderExtra));
    var bld = CC.WeatherMap.Read(Path.Combine(kc, "Fair.fmap"));
    var tc = bld.TypeCounts();
    bool uniform = Enumerable.Range(0, 59).All(y => Enumerable.Range(0, 59).All(x => bld.Pressure(x, y) == bld.Pressure(0, 0) && bld.Temperature(x, y) == bld.Temperature(0, 0)));
    E($"Fair.fmap: all Fair, the same pressure and temperature everywhere ({string.Join(" ", tc.Select(k => k.Key + ":" + k.Value))}, {bld.Pressure(0, 0)}, {bld.Temperature(0, 0)}, {uniform})",
      tc.Count == 1 && tc[2] == 3481 && uniform);
    var me = Path.Combine(bd, "Add-On Mideast128", "Campaign", "Fair.fmap");
    if (File.Exists(me)) { var me8 = CC.WeatherMap.Read(me); E($"Mideast128 Fair.fmap is v8 118x118 ({me8.Version} {me8.Width}x{me8.Height})", me8.Version == 8 && me8.Width == 118 && me8.Height == 118); }
    E("base map lookup is case-insensitive (Balkans SUNNY.fmap)", CC.WeatherMap.BaseMapPath(Path.Combine(bd, "Add-On Balkans", "Campaign"), 1) is { } bp && File.Exists(bp));
    bool threw = false; try { CC.WeatherMap.Read(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx")); } catch (InvalidDataException) { threw = true; }
    E("a file that is not a weather map is refused", threw);
    var nw = bld.CellCenterKm(0, 0, 1024); var back = bld.CellAtKm(nw.EastKm, nw.NorthKm, 1024);
    E($"cell 0 is the north-west corner of the theater ({nw.EastKm:0.0} km E, {nw.NorthKm:0.0} km N), and back ({back})", nw.EastKm < 10 && nw.NorthKm > 1014 && back == (0, 0) && bld.CellAtKm(1, 1, 1024) == (0, 58));
  } else Console.WriteLine("BMS not installed: weather map not checked");
}

// TE weather settings (.twx): model and per-type values
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} weather settings: {what}"); }
  string kc = @"C:\Falcon BMS 4.38\Data\Campaign";
  if (File.Exists(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx")) && File.Exists(Path.Combine(kc, "TR_BMS_07_Flameout.twx"))) {
    var wsB = CC.WeatherSettings.Read(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx"));
    E($"TE_BMS_02_F-15C_Defense.twx: Deterministic, flag 0, 21/15/13/11 C, 1020/1013/1005/994 hPa ({wsB.Model} {wsB.MapFlag} {string.Join("/", wsB.TypeTemperature)} {string.Join("/", wsB.TypePressure)})",
      wsB.Model == 2 && wsB.MapFlag == 0 && wsB.TypeTemperature.SequenceEqual(new[] { 21, 15, 13, 11 }) && wsB.TypePressure.SequenceEqual(new[] { 1020, 1013, 1005, 994 }));
    var wsW = CC.WeatherSettings.Read(Path.Combine(kc, "TR_BMS_07_Flameout.twx"));
    E($"TR_BMS_07_Flameout.twx: Map Model, flag 1 ({wsW.Model} {wsW.MapFlag})", wsW.Model == 3 && wsW.MapFlag == 1);
    var wsM = wsB.WithMapModel(1);
    var changed = Enumerable.Range(0, wsB.Raw.Length).Where(i => wsB.Raw[i] != wsM.Raw[i]).ToList();
    E($"switching to Map Model changes only the model and the flag (bytes {string.Join(",", changed.Select(i => "0x" + i.ToString("X")))})",
      wsM.Model == 3 && wsM.MapFlag == 1 && changed.All(i => (i >= 0xD4 && i < 0xD8) || (i >= 0xF8 && i < 0xFC)) && changed.Count > 0 && wsB.Model == 2);
    E($"model names ({CC.WeatherSettings.ModelName(3)}, {CC.WeatherSettings.ModelName(2)})", CC.WeatherSettings.ModelName(3) == "Map Model" && CC.WeatherSettings.ModelName(2) == "Deterministic");
    bool threw = false; try { CC.WeatherSettings.Read(Path.Combine(kc, "Fair.fmap")); } catch (InvalidDataException) { threw = true; }
    E("a file that is not a .twx is refused", threw);
  } else Console.WriteLine("BMS stock TEs not found: weather settings not checked");
}

// TE weather editing: fill, paint, smooth (Korea base maps, a stock Deterministic .twx, Fair.fmap with a stock TE's varied wind)
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} weather edit: {what}"); }
  string kc = @"C:\Falcon BMS 4.38\Data\Campaign";
  if (File.Exists(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx")) && File.Exists(Path.Combine(kc, "TR_BMS_08_TFR.fmap")) && File.Exists(Path.Combine(kc, "Sunny.fmap"))) {
    var weTwx = CC.WeatherSettings.Read(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx"));
    // all Fair at 1013 hPa / 15 C, as BMS saves a Fair TE, with the varied wind of a stock TE
    var weBase = CC.WeatherBase.Load(kc, weTwx, 8, 59, 59);
    var weOrig = CC.WeatherMap.NewFrom(weBase, 2);
    var weWindSrc = CC.WeatherMap.Read(Path.Combine(kc, "TR_BMS_08_TFR.fmap"));
    for (int f = CC.WeatherMap.FWindSpeed; f < CC.WeatherMap.FCloudsFirst; f++) weOrig.Planes[f] = (uint[])weWindSrc.Planes[f].Clone();
    E("all four Korea base maps found", weBase.Has(1) && weBase.Has(2) && weBase.Has(3) && weBase.Has(4));
    var weFill = weOrig.Clone(); weFill.Fill(1, weBase);
    var sun = CC.WeatherMap.Read(Path.Combine(kc, "Sunny.fmap")).ToVersion(8);
    bool windSame = Enumerable.Range(3, 20).All(f => weFill.Planes[f].AsSpan().SequenceEqual(weOrig.Planes[f]));
    bool cloudsSun = Enumerable.Range(23, 7).All(f => weFill.Planes[f].AsSpan().SequenceEqual(sun.Planes[f]));
    var weTc = weFill.TypeCounts();
    E($"Fill Sunny: all Sunny at the TE's 1020 hPa / 21 C, wind kept, clouds from Sunny.fmap ({weFill.Pressure(5, 5)} {weFill.Temperature(5, 5)} wind {windSame} clouds {cloudsSun})",
      weTc.Count == 1 && weTc[1] == 3481 && weFill.Pressure(5, 5) == 1020f && weFill.Temperature(5, 5) == 21f && windSame && cloudsSun);
    var wePaint = weOrig.Clone();
    var stroke = wePaint.Paint(10, 10, 3, 4, weBase);
    E($"Paint size 3 Inclement changes 9 cells ({stroke.Count})", stroke.Count == 9 && stroke.All(c => wePaint.Type(c.X, c.Y) == 4) && wePaint.TypeCounts()[4] == 9);
    wePaint.Smooth(stroke);
    float p2 = wePaint.Pressure(13, 10), p5 = wePaint.Pressure(16, 10);
    E($"Smooth: 2 cells from the patch in between 994 and 1013, 5 cells away untouched ({p2}, {p5})", p2 > 994f && p2 < 1013f && p5 == 1013f);
    E("Smooth keeps every type as painted", wePaint.TypeCounts()[4] == 9 && wePaint.TypeCounts()[2] == 3481 - 9);
    var weWind = weOrig.Clone();
    var border = new List<(int X, int Y)>();
    for (int y = 0; y < 59; y++) for (int x = 0; x < 59; x++) {
      weWind.SetFloat(CC.WeatherMap.FWindDir, x, y, x < 30 ? 350f : 10f); weWind.SetFloat(CC.WeatherMap.FWindSpeed, x, y, 20f);
      if (x == 29 || x == 30) border.Add((x, y));
    }
    weWind.Smooth(border);
    double maxOff = 0;
    for (int y = 0; y < 59; y++) for (int x = 26; x <= 33; x++) { double d = weWind.WindDir(0, x, y) % 360; maxOff = Math.Max(maxOff, Math.Min(d, 360 - d)); }
    E($"Smooth averages 350 and 10 degrees around north, not south (largest distance from 0: {maxOff:0.0})", maxOff <= 10.01);
    var weCorner = weOrig.Clone();
    var cs = weCorner.Paint(0, 0, 5, 4, weBase); weCorner.Smooth(cs);
    var cs2 = weCorner.Paint(58, 58, 5, 1, weBase); weCorner.Smooth(cs2);
    bool noNan = weCorner.Planes.Skip(1).All(pl => pl.All(u => float.IsFinite(BitConverter.UInt32BitsToSingle(u))));
    var weSame = weOrig.Clone();
    var same = weSame.Paint(40, 40, 5, 2, weBase); weSame.Smooth(same);
    bool sameWind = Enumerable.Range(3, 20).All(f => weSame.Planes[f].AsSpan().SequenceEqual(weOrig.Planes[f]));
    E($"Smooth only blends near a change of type: Fair painted over Fair keeps the wind ({sameWind})", sameWind);
    E($"Paint and smooth at the corners: clipped ({cs.Count}, {cs2.Count} cells), no NaN ({noNan})", cs.Count == 9 && cs2.Count == 9 && noNan);
    string tmpBase = Path.Combine(Path.GetTempPath(), "bmssuite-wxbase-test");
    Directory.CreateDirectory(tmpBase); File.Copy(Path.Combine(kc, "Sunny.fmap"), Path.Combine(tmpBase, "Sunny.fmap"), true);
    var onlySun = CC.WeatherBase.Load(tmpBase, null, 8, 59, 59);
    E("a folder with only Sunny.fmap: Sunny available, Fair not", onlySun.Has(1) && !onlySun.Has(2));
    Directory.Delete(tmpBase, true);
    var weNew = CC.WeatherMap.NewFrom(weBase, 2);
    E($"a new map: v8 59x59, all Fair at the TE's 1013 hPa ({weNew.Version} {weNew.Width}x{weNew.Height} {weNew.Pressure(0, 0)})", weNew.Version == 8 && weNew.Width == 59 && weNew.TypeCounts()[2] == 3481 && weNew.Pressure(0, 0) == 1013f);
  } else Console.WriteLine("BMS stock TEs not found: weather edit not checked");
}

// TE weather: where Save writes, and which .twx a TE without one starts from
{
  void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} weather save: {what}"); }
  string kc = @"C:\Falcon BMS 4.38\Data\Campaign";
  if (File.Exists(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.tac")) && File.Exists(Path.Combine(kc, "TR_BMS_07_Flameout.twx"))) {
    string root = Path.Combine(Path.GetTempPath(), "bmssuite-wxsave-test");
    if (Directory.Exists(root)) Directory.Delete(root, true);
    string edits = Path.Combine(root, "edits"), inst = Path.Combine(root, "install"), lone = Path.Combine(root, "lone");
    foreach (var d in new[] { edits, inst, lone }) Directory.CreateDirectory(d);
    var wsBms = new CC.CampaignWorkspace { EditsFolder = edits, SourceCampaignDirs = new List<string> { kc } };
    var t1 = CC.WeatherFiles.SaveTargets(wsBms, Path.Combine(kc, "TE_BMS_02_F-15C_Defense.tac"));
    E($"a TE in BMS's Campaign folder is saved there only ({string.Join(" | ", t1)})", t1.Count == 1 && string.Equals(t1[0], kc, StringComparison.OrdinalIgnoreCase));
    File.WriteAllText(Path.Combine(edits, "x.tac"), ""); File.WriteAllText(Path.Combine(inst, "x.tac"), "");
    var wsProj = new CC.CampaignWorkspace { EditsFolder = edits, InstallCopyDir = inst, SourceCampaignDirs = new List<string> { kc } };
    var t2 = CC.WeatherFiles.SaveTargets(wsProj, Path.Combine(edits, "x.tac"));
    E($"a project TE is saved in its edits folder and in the Install copy ({t2.Count})", t2.Count == 2 && t2.Contains(edits) && t2.Contains(inst));
    File.Copy(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx"), Path.Combine(edits, "det.twx")); File.Copy(Path.Combine(kc, "TR_BMS_07_Flameout.twx"), Path.Combine(edits, "map.twx"));
    var tw = CC.WeatherFiles.TwxTemplate(wsProj, Path.Combine(edits, "x.tac"));
    E($"a TE without .twx starts from a Map Model .twx of its folder ({Path.GetFileName(tw)})", tw != null && Path.GetFileName(tw) == "map.twx");
    File.Copy(Path.Combine(kc, "TE_BMS_02_F-15C_Defense.twx"), Path.Combine(edits, "x.twx"));
    E("a TE with its own .twx keeps it", CC.WeatherFiles.TwxTemplate(wsProj, Path.Combine(edits, "x.tac")) is { } own && Path.GetFileName(own) == "x.twx");
    File.WriteAllText(Path.Combine(lone, "y.tac"), "");
    var wxWsB = new CC.CampaignWorkspace { EditsFolder = Path.Combine(root, "edits"), BmsTheater = new CC.BmsTheater { CampaignDir = kc } };
    E("a BMS theater's Campaign folder: BMS reads it", CC.WeatherFiles.Kind(wxWsB, kc) == CC.WeatherFiles.Target.BmsReads);
    E("the editor's own folder: a copy BMS does not read", CC.WeatherFiles.Kind(wxWsB, Path.Combine(root, "edits")) == CC.WeatherFiles.Target.EditorCopy);
    var wxWsP = new CC.CampaignWorkspace { EditsFolder = Path.Combine(root, "edits"), Project = new TerrainTool.Core.Project.TheaterProject { OldTheaterFolder = Path.Combine(root, "old") } };
    E("a project's old-theater folder: never written", CC.WeatherFiles.Kind(wxWsP, Path.Combine(root, "old", "Campaign")) == CC.WeatherFiles.Target.Refused);
    var wsLone = new CC.CampaignWorkspace { EditsFolder = lone };
    E("no .twx anywhere: no template", CC.WeatherFiles.TwxTemplate(wsLone, Path.Combine(lone, "y.tac")) == null);
    Directory.Delete(root, true);
  } else Console.WriteLine("BMS stock TEs not found: weather save not checked");
}

// Interchange into a theater that uses BMS's shared 3D models: a chosen item whose model number is another model there
// is not installed (vrfgipjp, EF2000 DELTA -> US Southwest: the EF2000s showed the shared folder's models 110xx)
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} interchange shared models: {what}"); }
  string efData = @"E:\BMS\downloads\ef2000_delta_v103\x\Data", bmsData = @"C:\Falcon BMS 4.38\Data";
  var me = Directory.Exists(efData) ? TerrainTool.Core.Campaign.BmsTheater.List(bmsData).FirstOrDefault(t => t.Name.StartsWith("Mideast", StringComparison.Ordinal)) : null;
  if (me != null && File.Exists(Path.Combine(bmsData, @"Terrdata\objects\Models\1452\Parent.dat"))) {
    var es = TerrainTool.Core.Campaign.BmsTheater.List(efData).First();
    // METEOR (CT 2273) is model 1452 in EF2000 DELTA, and BMS's shared model 1452 is another one
    var pl = TerrainTool.Core.Database.Interchange.MakeEntities(es, me, bmsData, new List<int> { 2273 }, copySim: true);
    Expect($"METEOR into {me.Name}: blocked, its model 1452 is another model in BMS's shared folder ({string.Join(" | ", pl.Blocking).Trim()})",
      pl.Blocking.Any(b => b.Contains("1452")));
  } else Console.WriteLine("EF2000 DELTA or a Mideast theater using BMS's shared models not found: interchange shared models not checked");
}

// Theater .tdf read as BMS reads it: a key given twice takes the last line, '#' and '//' lines are skipped
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} tdf: {what}"); }
  string dir = Path.Combine(Path.GetTempPath(), "tt_tdf_test"), tdf = Path.Combine(dir, "x.tdf");
  Directory.CreateDirectory(dir);
  File.WriteAllLines(tdf, new[] {
    "name Test", "objectdir Add-On Test\\Terrdata\\objects", "3ddatadir Terrdata\\objects",
    "//3ddatadir Add-On Wrong\\Terrdata\\objects", "# 3ddatadir Add-On Wrong2\\Terrdata\\objects",
    "3DDataDir Add-On Test\\Terrdata\\objects" });
  var t = TerrainTool.Core.Campaign.BmsTheater.Read(dir, tdf);
  Expect($"3ddatadir given twice: the last one, as BMS ({t.ModelsDir})", t.ModelsDir.EndsWith(Path.Combine("Add-On Test", "Terrdata", "objects"), StringComparison.OrdinalIgnoreCase));
  File.WriteAllLines(tdf, new[] { "name Test", "//3ddatadir Add-On Wrong\\Terrdata\\objects" });
  t = TerrainTool.Core.Campaign.BmsTheater.Read(dir, tdf);
  Expect($"a '//' line is a comment ({t.ModelsDir})", t.ModelsDir.EndsWith(Path.Combine("Terrdata", "objects"), StringComparison.OrdinalIgnoreCase) && !t.ModelsDir.Contains("Wrong"));
  Directory.Delete(dir, true);
}

// DEM tiles: Copernicus or ALOS first, the other filling the 1-degree cells the first doesn't have
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} dem tiles: {what}"); }
  var c30 = new[] { @"S\COP30\Copernicus_DSM_COG_10_N37_00_E127_00_DEM.tif", @"S\COP30\Copernicus_DSM_COG_10_N38_00_E127_00_DEM.tif" };
  var c90 = new[] { @"S\COP90\Copernicus_DSM_COG_30_N37_00_E127_00_DEM.tif", @"S\COP90\Copernicus_DSM_COG_30_N39_00_E045_00_DEM.tif" };
  var alos = new[] { @"S\ALOS\ALPSMLC30_N037E127_DSM.tif", @"S\ALOS\ALPSMLC30_N037E127_MSK.tif", @"S\ALOS\ALPSMLC30_N037E127_STK.tif",
                     @"S\ALOS\N036E127_AVE_DSM.tif", @"S\ALOS\ALPSMLC30_S012W077_DSM.tif" };
  string Names(IEnumerable<string> l) => string.Join(" ", l.Select(Path.GetFileName).OrderBy(x => x));
  var cop = TerrainTool.Core.Geo.DemTiles.Pick(c30, c90, alos, alosFirst: false);
  Expect($"Copernicus first: GLO-30, GLO-90 only for its missing cell, ALOS only for cells neither has ({Names(cop)})",
    cop.Count == 5 && cop.Contains(c30[0]) && cop.Contains(c30[1]) && cop.Contains(c90[1]) && cop.Contains(alos[3]) && cop.Contains(alos[4]));
  var al = TerrainTool.Core.Geo.DemTiles.Pick(c30, c90, alos, alosFirst: true);
  Expect($"ALOS first: its DSM tiles only (no MSK/STK), Copernicus for the cells ALOS doesn't have ({Names(al)})",
    al.Count == 5 && al.Contains(alos[0]) && al.Contains(alos[3]) && al.Contains(alos[4]) && al.Contains(c30[1]) && al.Contains(c90[1])
    && !al.Contains(c30[0]) && !al.Any(f => f.Contains("_MSK") || f.Contains("_STK")));
  Expect("a Copernicus name (Copernicus_DSM_COG_...) is not an ALOS height tile",
    !TerrainTool.Core.Geo.DemTiles.IsAlosHeight(c30[0]) && TerrainTool.Core.Geo.DemTiles.IsAlosHeight(alos[0]) && TerrainTool.Core.Geo.DemTiles.IsAlosHeight(alos[3]));
  Expect("cell keys agree across the two namings",
    TerrainTool.Core.Geo.DemTiles.Cell("Copernicus_DSM_COG_10_S12_00_W077_00_DEM.tif") == TerrainTool.Core.Geo.DemTiles.Cell("ALPSMLC30_S012W077_DSM.tif"));
}

// Old grid from airbases: an old grid that is an exact affine of the base TM is recovered; a bent one fits with degree 2;
// the way back (what Run Objects uses) agrees with the way forward
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} old grid fit: {what}"); }
  double cLat = 36.0, cLon = -5.5;
  var tm = new TerrainTool.Core.Geo.TransverseMercator(cLon, 1.0); double n0 = tm.Forward(cLat, cLon).Y;
  var rnd = new Random(7);
  List<TerrainTool.Core.Theater.SourceGridFit.Pair> Make(Func<double, double, (double X, double Y)> old) => Enumerable.Range(0, 14).Select(k =>
  {
    double la = cLat + rnd.NextDouble() * 4 - 2, lo = cLon + rnd.NextDouble() * 4 - 2;
    var (e, n) = tm.Forward(la, lo); var (x, y) = old(e, n - n0);
    return new TerrainTool.Core.Theater.SourceGridFit.Pair(k, "b" + k, y / 0.3048, x / 0.3048, la, lo, "test", true);
  }).ToList();
  // shift 7.3 km east, -2.1 km north, turned 0.4 degrees, scale 1.002
  double a = 0.4 * Math.PI / 180, sc = 1.002;
  var affine = Make((e, n) => (sc * (e * Math.Cos(a) - n * Math.Sin(a)) + 512000 + 7300, sc * (e * Math.Sin(a) + n * Math.Cos(a)) + 512000 - 2100));
  var r1 = TerrainTool.Core.Theater.SourceGridFit.Fit(affine, 1, cLat, cLon);
  Expect($"affine old grid recovered: miss {r1.RmsM:0.000} m, scale {r1.ScaleEast:0.00000}, turn {r1.RotationDeg:0.0000}°",
    r1.RmsM < 0.01 && Math.Abs(r1.ScaleEast - sc) < 1e-6 && Math.Abs(r1.RotationDeg - 0.4) < 1e-4);
  var ogCfg = new TerrainTool.Core.Theater.TheaterConfig { SizeKm = 1024, CenterLat = cLat, CenterLon = cLon, SourceGeoref = r1.Warp };
  var ogGrid = ogCfg.CreateGrid();
  double worst = affine.Max(q => { var (nf, ef) = ogGrid.FromSourceFt(q.OldNorthFt, q.OldEastFt); var (e, n) = ogGrid.ToTheater(q.Lat, q.Lon); return Math.Sqrt(Math.Pow(nf * 0.3048 - n, 2) + Math.Pow(ef * 0.3048 - e, 2)); });
  Expect($"Run Objects path (FromSourceFt) puts the old airbases on the real ones: worst {worst:0.00} m", worst < 1);
  var bent = Make((e, n) => (e + 512000 + 3e-7 * e * n, n + 512000 + 2e-7 * e * e));
  var b1 = TerrainTool.Core.Theater.SourceGridFit.Fit(bent, 1, cLat, cLon);
  var b2 = TerrainTool.Core.Theater.SourceGridFit.Fit(bent, 2, cLat, cLon);
  Expect($"bent old grid: degree 2 fits ({b2.RmsM:0.0} m), degree 1 does not ({b1.RmsM:0} m)", b2.RmsM < 1 && b1.RmsM > 100);
  ogCfg.SourceGeoref = b2.Warp; ogGrid = ogCfg.CreateGrid();
  worst = bent.Max(q => { var (nf, ef) = ogGrid.FromSourceFt(q.OldNorthFt, q.OldEastFt); var (e, n) = ogGrid.ToTheater(q.Lat, q.Lon); return Math.Sqrt(Math.Pow(nf * 0.3048 - n, 2) + Math.Pow(ef * 0.3048 - e, 2)); });
  Expect($"degree 2 way back agrees with the way forward: worst {worst:0.0} m", worst < 30);
  bool threw = false;
  try { TerrainTool.Core.Theater.SourceGridFit.Fit(affine.Take(2).ToList(), 1, cLat, cLon); } catch (InvalidOperationException) { threw = true; }
  Expect("two airbases are not enough for degree 1", threw);
}

// USGS 3DEP: tiles named after their NORTH-west corner, 1" under 1/3" in the mosaic
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} usgs 3dep: {what}"); }
  var t13 = TerrainTool.Core.Data.DataSources.Usgs(36, -122, true);
  Expect($"cell 36-37 N, 122-121 W is n37w122 (1/3\"): {t13.Url}",
    t13.Url == "https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/13/TIFF/current/n37w122/USGS_13_n37w122.tif"
    && t13.RelPath == @"Sources\DEM\USGS13\USGS_13_n37w122.tif" && t13.MayNotExist);
  var t1 = TerrainTool.Core.Data.DataSources.Usgs(31, -116, false);
  Expect($"Baja California cell 31-32 N is n32w116 (1\"): {t1.Url}",
    t1.Url == "https://prd-tnm.s3.amazonaws.com/StagedProducts/Elevation/1/TIFF/current/n32w116/USGS_1_n32w116.tif"
    && t1.RelPath == @"Sources\DEM\USGS1\USGS_1_n32w116.tif");
  Expect("east and south cells: n14e144, s15w171",
    TerrainTool.Core.Geo.DemTiles.UsgsName(13, 144, false) == "USGS_1_n14e144" && TerrainTool.Core.Geo.DemTiles.UsgsName(-16, -171, true) == "USGS_13_s15w171");
  var layers = TerrainTool.Core.Geo.DemTiles.UsgsLayers(
    new[] { @"S\USGS1\USGS_1_n37w122.tif", @"S\USGS1\USGS_1_n32w116.tif", @"S\USGS1\notes.tif" },
    new[] { @"S\USGS13\USGS_13_n37w122.tif" });
  Expect($"1\" layers first, 1/3\" last so it wins; other files ignored ({string.Join(" ", layers.Select(Path.GetFileName))})",
    layers.Count == 3 && TerrainTool.Core.Geo.DemTiles.IsUsgsThird(layers[2]) && !layers.Take(2).Any(TerrainTool.Core.Geo.DemTiles.IsUsgsThird));
  Expect("a USGS tile is not an ALOS or Copernicus tile",
    !TerrainTool.Core.Geo.DemTiles.IsAlosHeight(layers[0]) && TerrainTool.Core.Geo.DemTiles.IsUsgs(layers[0]) && !TerrainTool.Core.Geo.DemTiles.IsUsgs("Copernicus_DSM_COG_10_N37_00_E127_00_DEM.tif"));
}

// New airbase (Objective Studio "Add airbase"): a copy of an existing airbase with its own number, place, heading,
// its own parent (a primary objective), the nearest objective's team, no links; a stations+ils.dat line with free channels
{
  string kte = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(bmsObjects)!)!, "Campaign", "Te_New_Nt.tac");
  string kst = Path.Combine(Path.GetDirectoryName(kte)!, "stations+ils.dat");
  if (File.Exists(kte) && File.Exists(kst))
  {
    void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} add airbase: {what}"); }
    var adb = TerrainTool.Core.Campaign.CampaignDb.Load(new[] { bmsObjects });
    var ad = TerrainTool.Core.Campaign.CampaignDoc.Load(kte, adb.ClassOf);
    var tpl = ad.Objectives.First(o => adb.ObjectiveType(o.Type) == 1);
    Console.WriteLine($"     template {tpl.Name} ({tpl.CampId}), parent {(tpl.Parent == tpl.Id ? "itself" : tpl.Parent.IsNull ? "none" : "another objective")}, {tpl.Links.Count} links");
    // a spot 30 km south of the template, at sea or not: the team comes from the nearest objective
    double n = tpl.SimNorth - 30000 * 3.2808, e = tpl.SimEast;
    var nearest = ad.Objectives.OrderBy(o => Math.Pow(o.SimNorth - n, 2) + Math.Pow(o.SimEast - e, 2)).First();
    var net = new TerrainTool.Core.Campaign.NetworkEdits();
    int camp = ad.Objectives.Max(o => (int)o.CampId) + 1;
    uint num = ad.Objectives.Max(o => o.Id.Num) + 1000;
    net.Added.Add(new TerrainTool.Core.Campaign.AddedObjective(camp, num, "Test Field", tpl.CampId, n, e, Heading: 58.8, Airbase: true));
    net.ApplyTo(ad);
    var no = ad.Objectives.FirstOrDefault(o => o.CampId == camp);
    Expect("record added with its own number and name", no != null && no.Id.Num == num && no.Name == "Test Field" && no.Type == tpl.Type);
    if (no != null)
    {
      Expect($"heading 58.8 ({no.HeadingRad * 180 / Math.PI:0.0})", Math.Abs(no.HeadingRad * 180 / Math.PI - 58.8) < 0.01);
      var wantParent = nearest.Parent.IsNull || nearest.Parent == nearest.Id ? nearest.Id : nearest.Parent;
      Expect("parent (primary objective) of the nearest objective's group, not the copied airbase's", no.Parent == wantParent && (no.Parent != tpl.Parent || wantParent == tpl.Parent));
      Expect($"team of the nearest objective {nearest.Name} ({nearest.Owner})", no.Owner == nearest.Owner);
      Expect("no links yet", no.Links.Count == 0);
      // written and read back
      string tmp = Path.Combine(Path.GetTempPath(), "tt_addab.tac");
      ad.Save(tmp);
      var back = TerrainTool.Core.Campaign.CampaignDoc.Load(tmp, adb.ClassOf).Objectives.FirstOrDefault(o => o.CampId == camp);
      Expect("saved and read back at its place", back != null && Math.Abs(back.SimNorth - n) < 1 && Math.Abs(back.HeadingRad * 180 / Math.PI - 58.8) < 0.01);
      File.Delete(tmp);
      // CampObjData entry with the heading
      string xml = net.ApplyToCampObjData("<CampObjData>\r\n" + $"    <CampObj CampId=\"{tpl.CampId}\">\r\n        <CampName>T</CampName>\r\n        <OcdIndex>77</OcdIndex>\r\n    </CampObj>\r\n</CampObjData>");
      Expect("CampObjData entry: template's layout, heading 58.8", xml.Contains($"<CampObj CampId=\"{camp}\">") && xml.Contains("<Heading>58.800</Heading>") && System.Text.RegularExpressions.Regex.Matches(xml, "<OcdIndex>77</OcdIndex>").Count == 2);
      // stations+ils.dat line: TACAN channel and UHF not used within 50 NM
      var sf = TerrainTool.Core.Campaign.StationsFile.Load(kst);
      var chk = new TerrainTool.Core.Campaign.StationsCheck(ad, adb);
      var st = chk.NewStation(sf, no);
      var nearSt = sf.Stations.Where(s => chk.Objective(s.CampId) is { } o2 && Math.Sqrt(Math.Pow(o2.X - no.X, 2) + Math.Pow(o2.Y - no.Y, 2)) <= TerrainTool.Core.Campaign.StationsFile.ConflictKm).ToList();
      Expect($"station line: TACAN {st.TcnChannel}{st.TcnBand}, UHF {st.Uhf}, free among {nearSt.Count} stations within 50 NM",
        st.CampId == camp && st.TcnChannel >= 17 && st.Uhf > 0 && st.Vhf > 0 && !nearSt.Any(s => s.TcnChannel == st.TcnChannel && s.TcnBand == st.TcnBand) && !nearSt.Any(s => s.Uhf == st.Uhf));
    }
  }
  else Console.WriteLine("Korea Te_New_Nt.tac not installed: add airbase not checked");
}

// DEM tiles linked into the project (symbolic links to files kept on another drive): present, with the target's size
{
    string sd = Path.Combine(Path.GetTempPath(), "tt_symlink_" + Environment.ProcessId);
    Directory.CreateDirectory(Path.Combine(sd, "store")); Directory.CreateDirectory(Path.Combine(sd, "proj", "Sources", "DEM", "COP30"));
    string realTif = Path.Combine(sd, "store", "Copernicus_DSM_COG_10_N32_00_E049_00_DEM.tif");
    File.WriteAllBytes(realTif, new byte[1234]);
    string link = Path.Combine(sd, "proj", "Sources", "DEM", "COP30", Path.GetFileName(realTif));
    string broken = Path.Combine(sd, "proj", "Sources", "DEM", "COP30", "Copernicus_DSM_COG_10_N33_00_E049_00_DEM.tif");
    void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
    bool made;
    try { File.CreateSymbolicLink(link, realTif); File.CreateSymbolicLink(broken, Path.Combine(sd, "store", "gone.tif")); made = true; }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { made = false; }
    if (!made) Console.WriteLine("SKIP dem symlink: this account can't create symbolic links (needs admin or Windows developer mode)");
    else
    {
        var it = new TerrainTool.Core.Data.DownloadItem { Url = "x", RelPath = @"Sources\DEM\COP30\" + Path.GetFileName(realTif) };
        var itb = new TerrainTool.Core.Data.DownloadItem { Url = "x", RelPath = @"Sources\DEM\COP30\" + Path.GetFileName(broken) };
        Console.WriteLine($"     dem symlink: FileInfo.Length of the link itself = {new FileInfo(link).Length} (what the old check read)");
        Expect("dem symlink: a linked tile counts as downloaded", it.IsPresent(Path.Combine(sd, "proj")));
        Expect($"dem symlink: its size is the target's ({TerrainTool.Core.Data.DownloadItem.FileSize(link)})", TerrainTool.Core.Data.DownloadItem.FileSize(link) == 1234);
        Expect("dem symlink: a link to a file that is gone counts as missing", !itb.IsPresent(Path.Combine(sd, "proj")));
    }
    try { Directory.Delete(sd, true); } catch (IOException) { }
}

// Heightmap sharpen: restores the detail averaging takes away when the theater grid is coarser than the DEM
{
  void Expect(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} heightmap sharpen: {what}"); }
  // truth: a 30 m terrain with relief at every scale (amplitude ~ wavelength, like real terrain); the theater grid
  // averages 2x2 of it (2048 km at 32768 px), the mesh joins the pixel centres; compared at full resolution
  int hn = 512, hk = 2, hm = hn / hk;
  var rnd = new Random(7);
  var waves = Enumerable.Range(0, 60).Select(_ => { double l = 3 * Math.Pow(200 / 3.0, rnd.NextDouble()), a = rnd.NextDouble() * Math.PI;
    return (fx: Math.Cos(a) * 2 * Math.PI / l, fy: Math.Sin(a) * 2 * Math.PI / l, amp: 0.6 * l, ph: rnd.NextDouble() * 6.3); }).ToArray();
  var truth = new double[hn * hn];
  for (int y = 0; y < hn; y++) for (int x = 0; x < hn; x++) truth[y * hn + x] = 500 + waves.Sum(wv => wv.amp * Math.Sin(wv.fx * x + wv.fy * y + wv.ph));
  var avg = new float[hm * hm];
  for (int y = 0; y < hm; y++) for (int x = 0; x < hm; x++)
  {
    double sum = 0; for (int dy = 0; dy < hk; dy++) for (int dx = 0; dx < hk; dx++) sum += truth[(y * hk + dy) * hn + x * hk + dx];
    avg[y * hm + x] = (float)(sum / (hk * hk));
  }
  var sh = TerrainTool.Core.Geo.HeightSharpen.Apply(avg, hm, hm, 0, hm);
  double MeshError(float[] g)
  {
    double e = 0; int cnt = 0;
    for (int y = 12; y < hn - 12; y++) for (int x = 12; x < hn - 12; x++)
    {
      double gx = (x - (hk - 1) / 2.0) / hk, gy = (y - (hk - 1) / 2.0) / hk;
      int x0 = (int)Math.Floor(gx), y0 = (int)Math.Floor(gy); double tx = gx - x0, ty = gy - y0;
      double v = (1 - ty) * ((1 - tx) * g[y0 * hm + x0] + tx * g[y0 * hm + x0 + 1]) + ty * ((1 - tx) * g[(y0 + 1) * hm + x0] + tx * g[(y0 + 1) * hm + x0 + 1]);
      e += Math.Pow(v - truth[y * hn + x], 2); cnt++;
    }
    return Math.Sqrt(e / cnt);
  }
  double eA = MeshError(avg), eS = MeshError(sh);
  Expect($"the mesh is closer to the real terrain than with the plain average (error {eA:0.0} m -> {eS:0.0} m)", eS < 0.85 * eA);
  bool inside = true;
  for (int y = 0; y < hm && inside; y++) for (int x = 0; x < hm; x++)
  {
    float lo = float.MaxValue, hi = float.MinValue;
    for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
    { float v = avg[Math.Clamp(y + dy, 0, hm - 1) * hm + Math.Clamp(x + dx, 0, hm - 1)]; lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
    if (sh[y * hm + x] < lo - 1e-3 || sh[y * hm + x] > hi + 1e-3) { inside = false; break; }
  }
  Expect("never above or below the pixels around it (no new spikes or pits)", inside);
  // coast: sea at 0 m next to a 50 m cliff stays at 0, a flat area stays flat
  int hc = 40; var coast = new float[hc * hc];
  for (int y = 0; y < hc; y++) for (int x = 0; x < hc; x++) coast[y * hc + x] = x < 20 ? 0 : 50;
  var cs = TerrainTool.Core.Geo.HeightSharpen.Apply(coast, hc, hc, 0, hc);
  Expect("sea at 0 m stays at 0, flat land stays flat", Enumerable.Range(0, hc * hc).All(i => (i % hc < 20 ? cs[i] == 0 : cs[i] <= 50 && cs[i] >= 0)) && cs[5 * hc + 30] == 50 && cs[5 * hc + 5] == 0);
  // sea next to land below sea level (Caspian shore, Mesopotamian marshes): the sea stays exactly at 0
  var low = new float[hc * hc];
  for (int y = 0; y < hc; y++) for (int x = 0; x < hc; x++) low[y * hc + x] = x < 20 ? 0 : x < 21 ? -8 : 300;
  var ls = TerrainTool.Core.Geo.HeightSharpen.Apply(low, hc, hc, 0, hc);
  Expect("sea at 0 m next to land below sea level stays at 0", Enumerable.Range(0, hc * hc).Where(i => i % hc < 20).All(i => ls[i] == 0));
  // written in strips (as the step does) it is the same as the whole image at once
  var strips = new float[hm * hm]; int halo = TerrainTool.Core.Geo.HeightSharpen.Halo;
  for (int y0 = 0; y0 < hm; y0 += 37)
  {
    int y1 = Math.Min(hm, y0 + 37), a = Math.Max(0, y0 - halo), b = Math.Min(hm, y1 + halo);
    var block = avg[(a * hm)..(b * hm)];
    TerrainTool.Core.Geo.HeightSharpen.Apply(block, hm, b - a, y0 - a, y1 - a).CopyTo(strips, y0 * hm);
  }
  Expect("in strips the same as the whole image", strips.SequenceEqual(sh));
  Expect("used only when the theater grid is coarser than the DEM (62 m yes, 31 m no)",
    TerrainTool.Core.Geo.HeightSharpen.Worthwhile(2048000.0 / 32768) && !TerrainTool.Core.Geo.HeightSharpen.Worthwhile(1024000.0 / 32768));
}

Console.WriteLine(fail == 0 ? "ALL TESTS OK" : $"{fail} TESTS FAILED");
return fail;
