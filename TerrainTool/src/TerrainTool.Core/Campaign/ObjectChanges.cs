using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TerrainTool.Core.Dds;
using TerrainTool.Core.Project;

namespace TerrainTool.Core.Campaign;

/// <summary>Un obiettivo cambiato dal lavoro Objects: disposizione (OCD), nome se cambiato, direzione e posizione (piedi, x nord / y est).</summary>
/// <summary>Edited = la posizione viene da objective_edits.csv (una modifica a mano o di Optimize bridges), non da un calcolo automatico.</summary>
public sealed record ObjectiveChange(int Id, int Ocd, string? NewName, double Heading, double X, double Y, bool Edited = false);

/// <summary>
/// Le modifiche agli obiettivi fatte dall'Object Editor (lavoro Objects) che riguardano i file della campagna:
/// basi spostate, girate, sostituite o tolte (diventate incroci). L'Object Editor le scrive in Output\ObjectChanges.json
/// del progetto; il Campaign Editor le applica (ObjectChangeApplier) a CampObjData.XML, ai .cam, al modello del TE e a stations+ils.dat.
/// </summary>
public sealed class ObjectChangeSet
{
    public DateTime Created { get; set; } = DateTime.Now;
    public List<ObjectiveChange> Objectives { get; set; } = new();
    public List<CampaignArchive.Move> Moves { get; set; } = new();
    public List<int> RemovedBases { get; set; } = new();

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static string PathFor(TheaterProject p) => Path.Combine(p.ProjectFolder, "Output", "ObjectChanges.json");

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Opts), new UTF8Encoding(false));
    }

    public static ObjectChangeSet? Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<ObjectChangeSet>(File.ReadAllText(path), Opts) : null;
}

/// <summary>
/// Applica un ObjectChangeSet ai file della campagna di un progetto. Legge dal vecchio add-on (sola lettura) e dalle copie salvate
/// dal Campaign Editor (CampaignEdits: hanno la precedenza, cosi' collegamenti, proprietari e unita' modificati restano), scrive in
/// Output\Install\&lt;add-on&gt;\Campaign; le copie di CampaignEdits vengono aggiornate anche li', cosi' l'editor le apre gia' giuste.
/// </summary>
public static class ObjectChangeApplier
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;

    public static List<string> Apply(ObjectChangeSet set, TheaterProject p, string campOut, NetworkEdits? net = null)
    {
        var notes = new List<string>();
        // installed theater (Objective Studio): its own campaign folder; conversion project: the old add-on's
        string oldCamp = p.IsInstalledTheater ? p.SourceCampaignDir : Path.Combine(p.OldTheaterFolder, "Campaign");
        string campEdits = ObjectsJob.CampaignEditsFolder(p);
        if (p.IsProtectedPath(campOut)) throw new InvalidOperationException("Protected output folder: " + campOut);
        Directory.CreateDirectory(campOut);

        // CampObjData.XML: ogni obiettivo cambiato (disposizione, nome, direzione, posizione)
        string srcXml = p.IsInstalledTheater ? TheaterCampObj.ForProject(p, out _) ?? Path.Combine(oldCamp, "CampObjData.XML") : Path.Combine(oldCamp, "CampObjData.XML");
        if (File.Exists(srcXml))
        {
            var byId = set.Objectives.ToDictionary(o => o.Id);
            // new objectives (objective editor) first, so the changes Run Objects made to them (own layout, place, heading) apply too
            string xml0 = File.ReadAllText(srcXml);
            if (net != null && net.Added.Count > 0) xml0 = net.ApplyToCampObjData(xml0);
            string xml = Regex.Replace(xml0, @"<CampObj CampId=""(\d+)"">.*?</CampObj>", m =>
            {
                if (!byId.TryGetValue(int.Parse(m.Groups[1].Value, Ci), out var o)) return m.Value;
                string v = m.Value;
                v = Regex.Replace(v, "<OcdIndex>.*?</OcdIndex>", $"<OcdIndex>{o.Ocd}</OcdIndex>");
                if (o.NewName != null) v = Regex.Replace(v, "<CampName>.*?</CampName>", $"<CampName>{System.Security.SecurityElement.Escape(o.NewName)}</CampName>");
                v = Regex.Replace(v, "<Heading>.*?</Heading>", $"<Heading>{o.Heading.ToString("0.000", Ci)}</Heading>");
                v = Regex.Replace(v, "<PositionX>.*?</PositionX>", $"<PositionX>{o.X.ToString("0.000", Ci)}</PositionX>");
                v = Regex.Replace(v, "<PositionY>.*?</PositionY>", $"<PositionY>{o.Y.ToString("0.000", Ci)}</PositionY>");
                return v;
            }, RegexOptions.Singleline);
            // the new objectives Run Objects did not change take the layout their template has now (e.g. a junction copied from
            // an airstrip that became a junction), as before the changes were applied
            if (net != null && net.Added.Count > 0) xml = net.ApplyToCampObjData(xml, a => !byId.ContainsKey(a.CampId));
            File.WriteAllText(Path.Combine(campOut, "CampObjData.XML"), xml, new UTF8Encoding(true));
            notes.Add($"CampObjData.XML: {set.Objectives.Count} objectives changed");
        }

        // BMS prende posizione e direzione degli obiettivi dai file della campagna (.tac/.cam), non da CampObjData.XML:
        // si riscrivono il modello del TE (te_new / Te_New_Nt) e i salvataggi della campagna che contengono gli obiettivi
        string? FindIn(string dir, string n) => Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*").FirstOrDefault(f => string.Equals(Path.GetFileName(f), n, StringComparison.OrdinalIgnoreCase)) : null;
        string? FindCamp(string n) => FindIn(campEdits, n) ?? FindIn(oldCamp, n);
        var jobs = new List<(string Src, string Dst)>();
        string? teSrc = FindCamp("Te_New_Nt.tac") ?? FindCamp("te_new.tac");
        if (teSrc != null) { jobs.Add((teSrc, "Te_New_Nt.tac")); if (FindCamp("te_new.tac") is string t0) jobs.Add((t0, Path.GetFileName(t0))); }
        var cams = (Directory.Exists(oldCamp) ? Directory.EnumerateFiles(oldCamp, "*.cam").Select(Path.GetFileName) : Enumerable.Empty<string?>())
            .Concat(Directory.Exists(campEdits) ? Directory.EnumerateFiles(campEdits, "*.cam").Select(Path.GetFileName) : Enumerable.Empty<string?>())
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var n in cams)
            if (FindCamp(n!) is string f) jobs.Add((f, Path.GetFileName(f)));
        // every TE of the theater has the objectives too (installed theater), and in a project moved to the standard projection
        // its units and waypoints have to follow (the editor's saved copy, if any, was converted with the project)
        if ((p.IsInstalledTheater || p.Theater.SourceGeoref != null) && Directory.Exists(oldCamp))
            foreach (var f in Directory.EnumerateFiles(oldCamp, "*.tac"))
                if (!jobs.Any(j => j.Dst.Equals(Path.GetFileName(f), StringComparison.OrdinalIgnoreCase))) jobs.Add((FindIn(campEdits, Path.GetFileName(f)) ?? f, Path.GetFileName(f)));
        int fromEdits = jobs.Count(j => j.Src.StartsWith(campEdits, StringComparison.OrdinalIgnoreCase));
        if (fromEdits > 0) notes.Add($"{fromEdits} file(s) taken from the campaign editor's saves ({campEdits}), updated there too");
        // files with an objective numbering of their own (not CampObjData.XML's): reference number → number in that file
        var numbers = new Dictionary<string, Dictionary<int, int>>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(srcXml))
        {
            var refItems = ObjectiveNumbers.Items(TheaterCampObj.ReadXml(srcXml).Values).ToList();
            foreach (var (src, name) in jobs)
            {
                List<ObjectiveNumbers.Item>? items;
                try { items = CampaignArchive.ObjectiveItems(src); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IndexOutOfRangeException) { continue; }   // PatchArchive reports it
                if (items == null || ObjectiveNumbers.Map(refItems, items) is not { } map) continue;
                numbers[name] = map;
                notes.Add($"{name}: numbers its objectives differently from CampObjData.XML, matched by name and place: {map.Count} of {refItems.Count}");
            }
        }
        // objective network (objective editor): new objectives and links, written before the moves so that a new airbase
        // gets its place, heading, layout type and pieces from Run Objects like the old add-on's airbases
        var netDone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CampaignDb? netDb = null;
        if (net != null && !net.IsEmpty)
        {
            netDb = CampaignDb.Load(DbDirs(p).Where(Directory.Exists));
            foreach (var (src, name) in jobs)
            {
                var d = CampaignDoc.Load(src, netDb.ClassOf);
                if (d.Units?.Error != null) { notes.Add($"{name}: units not readable ({d.Units.Error}), network edits not written in it"); continue; }
                if (!d.ObjectivesOwn) continue;
                if (numbers.ContainsKey(name)) { notes.Add($"{name}: objective numbers of its own, network edits not written in it"); continue; }
                var log = net.ApplyTo(d);
                d.Save(Path.Combine(campOut, name));
                netDone.Add(name);
                notes.Add($"{name}: network – {string.Join("; ", log.Take(4))}");
            }
            notes.Add($"Objective network: {net.Added.Count} new objectives ({net.Added.Count(a => a.Airbase)} airbases), {net.Links.Count} link changes written to CampObjData.XML and {netDone.Count} campaign files");
        }
        int patched = 0; var problems = new HashSet<string>();
        foreach (var (src, name) in jobs)
        {
            string dst = Path.Combine(campOut, name);
            int noMatch = 0;
            var moves = numbers.TryGetValue(name, out var map) ? ObjectiveNumbers.Translate(set.Moves, map, out noMatch) : set.Moves;
            var log = CampaignArchive.PatchArchive(netDone.Contains(name) ? dst : src, dst, moves);
            if (log != null && noMatch > 0) notes.Add($"{name}: {noMatch} changed objectives not found by name and place, left as they are in this file");
            if (log == null && netDone.Contains(name) && src.StartsWith(campEdits, StringComparison.OrdinalIgnoreCase)) File.Copy(dst, src, true);
            if (log == null) continue;
            patched++;
            foreach (var l in log) problems.Add($"{name}: {l}");
            if (src.StartsWith(campEdits, StringComparison.OrdinalIgnoreCase)) File.Copy(dst, src, true);
        }
        notes.Add($"Campaign files rewritten with the new objective positions: {patched} (Te_New_Nt.tac, te_new.tac, *.cam)");
        foreach (var pr in problems.Take(20)) notes.Add("   " + pr);

        // old add-on in another grid (project moved to the standard projection): units, waypoints and bullseye follow.
        // Only the files read from the old add-on: the Campaign Editor's saves (CampaignEdits) were converted once, when the project was.
        var grid = new TerrainTool.Core.Theater.TheaterGrid(p.Theater);
        if (grid.Reprojects)
        {
            // units of the old add-on's files are numbered as in its own database: with the new one they may not be readable
            var dbs = DbDirs(p).Where(Directory.Exists).Reverse().Select(x => new Lazy<CampaignDb>(() => CampaignDb.Load(new[] { x }))).ToList();
            foreach (var (src, name) in jobs)
            {
                if (src.StartsWith(campEdits, StringComparison.OrdinalIgnoreCase)) continue;
                string dst = Path.Combine(campOut, name);
                if (!File.Exists(dst)) continue;
                CampaignDoc? d = null;
                foreach (var db in dbs)
                {
                    var t = CampaignDoc.Load(dst, db.Value.ClassOf);
                    if (d == null || t.Units?.Error == null) d = t;
                    if (t.Units?.Error == null) break;
                }
                if (d == null) { notes.Add($"{name}: no objects database to read its units with, units NOT moved"); continue; }
                string log = TerrainTool.Core.Theater.GeorefMigration.Reproject(d, grid, objectivesMoved: true);
                d.Save(dst);
                if (d.Units?.Error != null) notes.Add($"{name}: WARNING, objectives moved but units NOT moved: do not use this file in BMS");
                notes.Add($"{name}: {log}");
            }
            // campaign regions (<theater>.pak) of the old add-on, resampled; a copy in CampaignEdits was converted with the project
            if (Directory.Exists(oldCamp) && Directory.EnumerateFiles(oldCamp, "*.pak").FirstOrDefault() is { } pak
                && !(Directory.Exists(campEdits) && Directory.EnumerateFiles(campEdits, "*.pak").Any()))
            {
                if (TerrainTool.Core.Theater.GeorefMigration.ReprojectPak(File.ReadAllBytes(pak), grid) is { } pk)
                {
                    File.WriteAllBytes(Path.Combine(campOut, Path.GetFileName(pak)), pk);
                    notes.Add($"{Path.GetFileName(pak)}: campaign regions resampled to the standard projection");
                }
            }
            notes.Add("Rebuild the theater cells (<theater>.thr) on the new terrain: Campaign Editor, Theater cells");
        }

        // tipi degli obiettivi coerenti con le disposizioni attuali (un giro precedente di Objects puo' aver lasciato CT di copie che non esistono piu')
        // (theater conversion only: an installed theater keeps the types it has, except the objectives changed here)
        if (!p.IsInstalledTheater)
        try { SyncTypes(p, campOut, oldCamp, campEdits, jobs, numbers, notes); }
        catch (Exception ex) { notes.Add("Objective types not checked: " + ex.Message); }

        // CampObjData.XML completo: gli obiettivi del modello del TE che non vi hanno una voce (es. Mideast 5200 "Doha Seaport North",
        // aggiunto dall'autore dell'add-on solo nei file della campagna) la ricevono, con nome, posizione, direzione e disposizione
        if (!p.IsInstalledTheater)
        try { CompleteCampObjData(p, campOut, srcXml, jobs, notes); }
        catch (Exception ex) { notes.Add("CampObjData.XML not completed: " + ex.Message); }

        // stations+ils.dat: le righe delle basi tolte si commentano
        string st = FindCamp("stations+ils.dat") ?? "";
        if (set.RemovedBases.Count > 0 && File.Exists(st))
        {
            var removed = set.RemovedBases.ToHashSet();
            int n = 0;
            var outl = File.ReadAllLines(st, Encoding.Latin1).Select(l =>
            {
                var m = Regex.Match(l, @"^\s*(\d+)\s");
                if (!m.Success || !removed.Contains(int.Parse(m.Groups[1].Value, Ci))) return l;
                n++; return "# removed airbase (now a junction): " + l;
            });
            File.WriteAllLines(Path.Combine(campOut, "stations+ils.dat"), outl, Encoding.Latin1);
            notes.Add($"stations+ils.dat: {n} navaid lines of removed airbases commented out");
        }
        // stations+ils.dat: a line (TACAN, frequencies, ILS) for each new airbase that has none
        if (net != null && net.Added.Any(a => a.Airbase))
        try { AddStations(net, campOut, st, jobs, netDb ?? CampaignDb.Load(DbDirs(p).Where(Directory.Exists)), notes); }
        catch (Exception ex) { notes.Add("stations+ils.dat: new airbases not added: " + ex.Message); }
        if (!p.IsInstalledTheater)
            File.WriteAllText(Path.Combine(campOut, "relocated.txt"), $"Objectives moved by the Objects job ({set.Moves.Count}), applied by the Campaign Editor. Assemble does not overwrite Te_New_Nt.tac while this file exists.\r\n");
        return notes;
    }

    /// <summary>
    /// stations+ils.dat lines for the new airbases that have none (free TACAN channel and frequencies, one ILS per runway strip),
    /// read from the TE model just written, so the layout and runways are the new airbase's own.
    /// </summary>
    private static void AddStations(NetworkEdits net, string campOut, string st, List<(string Src, string Dst)> jobs, CampaignDb db, List<string> notes)
    {
        string outSt = Path.Combine(campOut, "stations+ils.dat");
        string from = File.Exists(outSt) ? outSt : st;
        if (!File.Exists(from)) { notes.Add("stations+ils.dat: not found, no lines for the new airbases"); return; }
        var te = jobs.FirstOrDefault(j => j.Dst.Equals("Te_New_Nt.tac", StringComparison.OrdinalIgnoreCase));
        string? teFile = te.Dst == null ? null : File.Exists(Path.Combine(campOut, te.Dst)) ? Path.Combine(campOut, te.Dst) : te.Src;
        if (teFile == null) { notes.Add("stations+ils.dat: no TE model, no lines for the new airbases"); return; }
        var d = CampaignDoc.Load(teFile, db.ClassOf);
        var f = StationsFile.Load(from);
        var chk = new StationsCheck(d, db);
        var have = f.Stations.Select(s => s.CampId).ToHashSet();
        var added = new List<string>();
        foreach (var a in net.Added.Where(a => a.Airbase && !have.Contains(a.CampId)))
        {
            if (chk.Objective(a.CampId) is not { } o) { notes.Add($"stations+ils.dat: {a.Name} ({a.CampId}) not in the TE model, no line"); continue; }
            var s = chk.NewStation(f, o);
            f.Stations.Add(s);
            added.Add($"{a.Name} TACAN {s.TcnChannel}{s.TcnBand}, UHF {StationsFile.Mhz(s.Uhf)}");
        }
        if (added.Count == 0) return;
        f.Save(outSt);
        notes.Add($"stations+ils.dat: {added.Count} new airbase line(s): {string.Join("; ", added)}");
    }

    /// <summary>Objects database to read the campaign units with: the build, then the theater's own.</summary>
    public static IEnumerable<string> DbDirs(TheaterProject p)
    {
        if (p.IsInstalledTheater) return new[] { ObjectsJob.InstalledObjectsOut(p), p.SourceObjectsDir };
        string addOnName = p.AddOnName;
        return new[] { Path.Combine(p.ProjectFolder, "Output", "Install", addOnName, "Terrdata", ObjectsJob.FolderName), Path.Combine(p.OldTheaterFolder, "Terrdata", "objects") };
    }

    private static void CompleteCampObjData(TheaterProject p, string campOut, string srcXml, List<(string Src, string Dst)> jobs, List<string> notes)
    {
        string xmlOut = Path.Combine(campOut, "CampObjData.XML");
        if (!File.Exists(xmlOut)) { if (!File.Exists(srcXml)) return; File.Copy(srcXml, xmlOut); }
        var te = jobs.FirstOrDefault(j => j.Dst.Equals("Te_New_Nt.tac", StringComparison.OrdinalIgnoreCase));
        if (te.Dst == null) return;
        string teFile = File.Exists(Path.Combine(campOut, te.Dst)) ? Path.Combine(campOut, te.Dst) : te.Src;
        string addOnName = p.AddOnName;
        var db = CampaignDb.Load(DbDirs(p).Where(Directory.Exists));
        var d = CampaignDoc.Load(teFile, db.ClassOf);
        string xml = File.ReadAllText(xmlOut);
        var have = Regex.Matches(xml, @"<CampObj CampId=""(\d+)"">").Select(m => int.Parse(m.Groups[1].Value, Ci)).ToHashSet();
        var sb = new StringBuilder();
        var added = new List<string>();
        foreach (var o in d.Objectives.Where(o => !have.Contains(o.CampId)).OrderBy(o => o.CampId))
        {
            int ocd = db.Ct.TryGetValue(o.Type - 100, out var ct) && ct.EntityType == 3 ? ct.EntityIdx : -1;
            if (ocd < 0) { notes.Add($"CampObjData.XML: {o.CampId} {o.Name} has no layout in the database, not added"); continue; }
            double hdg = (o.HeadingRad * 180 / Math.PI % 360 + 360) % 360;
            sb.Append($"    <CampObj CampId=\"{o.CampId}\">\r\n        <CampName>{System.Security.SecurityElement.Escape(o.Name)}</CampName>\r\n" +
                      $"        <OcdIndex>{ocd}</OcdIndex>\r\n        <Heading>{hdg.ToString("0.000", Ci)}</Heading>\r\n" +
                      $"        <PositionX>{o.SimNorth.ToString("0.000", Ci)}</PositionX>\r\n        <PositionY>{o.SimEast.ToString("0.000", Ci)}</PositionY>\r\n" +
                      $"        <PositionZ>0.000</PositionZ>\r\n    </CampObj>\r\n");
            added.Add($"{o.CampId} {o.Name}");
        }
        if (added.Count == 0) return;
        int end = xml.LastIndexOf("</CampObjData>", StringComparison.Ordinal);
        if (end < 0) return;
        File.WriteAllText(xmlOut, xml.Insert(end, sb.ToString()), new UTF8Encoding(true));
        notes.Add($"CampObjData.XML: {added.Count} objectives of the campaign had no entry, added: {string.Join(", ", added.Take(10))}");
    }

    private static Dictionary<int, int> OcdOf(string campObjData) =>
        Regex.Matches(File.ReadAllText(campObjData), @"<CampObj CampId=""(\d+)"">.*?<OcdIndex>(\d+)</OcdIndex>", RegexOptions.Singleline)
            .GroupBy(m => int.Parse(m.Groups[1].Value, Ci)).ToDictionary(g => g.Key, g => int.Parse(g.First().Groups[2].Value, Ci));

    /// <summary>
    /// Ogni obiettivo dei file della campagna riceve il CT della sua disposizione attuale (CampObjData finale) se ha lo stesso
    /// numero di oggetti, altrimenti quello della disposizione originale dell'add-on (basi e ponti tolti che negli archivi con
    /// unita' restano com'erano). I CT inesistenti nel database installato vengono segnalati.
    /// </summary>
    private static void SyncTypes(TheaterProject p, string campOut, string oldCamp, string campEdits, List<(string Src, string Dst)> jobs,
                                  Dictionary<string, Dictionary<int, int>> numbers, List<string> notes)
    {
        string addOn = p.AddOnName;
        string ctXml = p.IsInstalledTheater ? Path.Combine(ObjectsJob.InstalledObjectsOut(p), "Falcon4_CT.xml")
                                            : Path.Combine(p.ProjectFolder, "Output", "Install", addOn, "Terrdata", ObjectsJob.FolderName, "Falcon4_CT.xml");
        string finalXml = Path.Combine(campOut, "CampObjData.XML"), origXml = p.IsInstalledTheater ? TheaterCampObj.ForProject(p, out _) ?? Path.Combine(oldCamp, "CampObjData.XML") : Path.Combine(oldCamp, "CampObjData.XML");
        if (!File.Exists(ctXml) || !File.Exists(finalXml)) { notes.Add("Objective types not checked (Falcon4_CT.xml or CampObjData.XML missing in Output\\Install)"); return; }
        var ocdToCt = new Dictionary<int, int>();
        int ctCount = 0;
        foreach (Match m in Regex.Matches(File.ReadAllText(ctXml), @"<CT Num=""(\d+)"">(.*?)</CT>", RegexOptions.Singleline))
        {
            int num = int.Parse(m.Groups[1].Value, Ci);
            ctCount = Math.Max(ctCount, num + 1);
            string b = m.Groups[2].Value;
            if (!b.Contains("<EntityType>3</EntityType>")) continue;
            var e = Regex.Match(b, @"<EntityIdx>(\d+)</EntityIdx>");
            if (e.Success) ocdToCt.TryAdd(int.Parse(e.Groups[1].Value, Ci), num);
        }
        var finalOcd = OcdOf(finalXml);
        var origOcd = File.Exists(origXml) ? OcdOf(origXml) : new Dictionary<int, int>();
        IReadOnlyList<int> Cands(int campId)
        {
            var l = new List<int>(2);
            if (finalOcd.TryGetValue(campId, out int o1) && ocdToCt.TryGetValue(o1, out int c1)) l.Add(c1);
            if (origOcd.TryGetValue(campId, out int o2) && ocdToCt.TryGetValue(o2, out int c2) && !l.Contains(c2)) l.Add(c2);
            return l;
        }
        // file con numeri suoi: candidati dell'obiettivo corrispondente (nessuno se non si sa quale sia)
        Func<int, IReadOnlyList<int>> CandsOf(string name)
        {
            if (!numbers.TryGetValue(name, out var map)) return Cands;
            var back = map.ToDictionary(x => x.Value, x => x.Key);
            return id => back.TryGetValue(id, out int r) ? Cands(r) : Array.Empty<int>();
        }
        // quanti oggetti ha ogni CT: dai record degli archivi gia' giusti (tipo = quello atteso per il loro CampId)
        var fcOf = new Dictionary<int, int>();
        foreach (var (_, name) in jobs)
        {
            string dst = Path.Combine(campOut, name);
            if (!File.Exists(dst)) continue;
            var types = CampaignArchive.ObjectiveTypes(dst);
            if (types == null) continue;
            var cands = CandsOf(name);
            foreach (var (campId, (ct, fc)) in types)
            {
                var c = cands(campId);
                if (ct >= 0 && ct < ctCount && c.Contains(ct)) fcOf.TryAdd(ct, fc);
            }
        }
        int files = 0;
        foreach (var (src, name) in jobs)
        {
            string dst = Path.Combine(campOut, name);
            if (!File.Exists(dst)) continue;
            var log = CampaignArchive.SyncObjectiveTypes(dst, CandsOf(name), fcOf, ctCount, ocdToCt.Values.ToHashSet());
            if (log == null || log.Count == 0) continue;
            if (log[0].Contains("from the current layouts", StringComparison.Ordinal))
            {
                files++;
                if (src.StartsWith(campEdits, StringComparison.OrdinalIgnoreCase)) File.Copy(dst, src, true);
            }
            notes.Add($"{name}: " + log[0]);
            foreach (var l in log.Skip(1).Take(10)) notes.Add("   " + l);
        }
        notes.Add(files == 0 ? "Objective types: all match the installed database" : $"Objective types fixed in {files} file(s)");
    }
}
