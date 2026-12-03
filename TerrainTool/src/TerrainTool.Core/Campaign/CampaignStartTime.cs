using System.Globalization;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// Ora di partenza di una campagna (.cam) o di una TE (.tac): il primo campo del .cmp (CurrentTime, ms dal giorno 0).
/// In BMS 4.38 e' l'ora Zulu: la mappa 2D mostra "Time" = Zulu + TimeZone del teatro (Weather.ini del terraindir, ore)
/// e "Zulu". Cambiandola si spostano della stessa differenza anche gli altri orari assoluti del file, cosi' la campagna
/// resta coerente: StartTime del .cmp (la TE lo mostra come ora di inizio), gli ultimi rifornimento / riparazione /
/// rinforzi / evento maggiore, le notizie (code eventi del .cmp) e, se richiesto, gli orari dei waypoint e il TOT delle
/// unita' (le TE hanno voli gia' pianificati; una campagna non ancora partita di solito no: BMS li pianifica dall'ora corrente).
/// TimeLimit resta com'e' (per la TE e' la durata). Il giorno corrente (byte del .cmp) segue la nuova ora.
/// </summary>
public static class CampaignStartTime
{
    public const uint DayMs = 86_400_000;
    // posizioni nel .cmp espanso (BMS 4.38, file 100-110)
    private const int StartAt = 4, LastAt = 0x770, CurDayAt = 0x792, EventsAt = 0x846;

    public static bool CanEdit(CampaignDoc d) => d.CmpRaw != null && d.CmpRaw.Length >= EventsAt + 2 && d.Version >= 100;

    /// <summary>Fuso del teatro in ore (Weather.ini "TimeZone": ora locale = Zulu + fuso), null se non si trova.</summary>
    public static double? TimeZoneHours(string? terrainDir)
    {
        if (string.IsNullOrEmpty(terrainDir)) return null;
        string f = Path.Combine(terrainDir, "Weather", "Weather.ini");
        if (!File.Exists(f)) return null;
        foreach (var l in File.ReadLines(f))
        {
            var p = l.Trim().Split(new[] { ' ', '\t', '=' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 2 && p[0].Equals("TimeZone", StringComparison.OrdinalIgnoreCase)
                && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h)) return h;
        }
        return null;
    }

    /// <summary>Fuso del teatro della cartella di lavoro: terraindir del teatro installato; per un progetto il teatro
    /// installato da Output\Install o il vecchio add-on. (ore, file) o null.</summary>
    public static (double Hours, string File)? TimeZoneOf(CampaignWorkspace ws)
    {
        var dirs = new List<string>();
        if (ws.BmsTheater != null) dirs.Add(ws.BmsTheater.TerrainDir);
        if (ws.Project is { } p)
        {
            foreach (var root in new[] { Path.Combine(p.ProjectFolder, "Output", "Install"), p.OldTheaterFolder })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    dirs.AddRange(Directory.EnumerateDirectories(root, "Terrdata", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true, MaxRecursionDepth = 2 })
                        .SelectMany(Directory.EnumerateDirectories));
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        foreach (var d in dirs)
            if (TimeZoneHours(d) is { } h) return (h, Path.Combine(d, "Weather", "Weather.ini"));
        return null;
    }

    /// <summary>"Day 1 06:30" (giorno 1 = il primo giorno del file).</summary>
    public static string Format(long ms)
    {
        if (ms < 0) ms = 0;
        return $"Day {ms / DayMs + 1} {ms / 3_600_000 % 24:00}:{ms / 60_000 % 60:00}";
    }

    /// <summary>Unita' con orari nei waypoint (voli, pacchetti, unita' di terra in movimento) e quanti waypoint.</summary>
    public static (int Units, int Flights, int Waypoints) TimedUnits(CampaignDoc d)
    {
        int u = 0, f = 0, w = 0;
        if (d.Units == null || d.Units.Error != null) return (0, 0, 0);
        foreach (var x in d.Units.Units)
        {
            int n = x.Waypoints.Count(p => p.Arrive != 0);
            if (n == 0 && x.TimeOnTarget == 0) continue;
            u++; w += n;
            if (x.Kind == UnitKind.Flight) f++;
        }
        return (u, f, w);
    }

    /// <summary>
    /// Mette l'ora corrente a newTime (ms, Zulu) e sposta della stessa differenza gli altri orari del .cmp e, con shiftUnits,
    /// quelli dei waypoint e il TOT delle unita'. Restituisce l'annullamento e una riga di riepilogo.
    /// </summary>
    public static (Action Undo, string Summary) Set(CampaignDoc d, uint newTime, bool shiftUnits)
    {
        if (!CanEdit(d)) throw new InvalidOperationException("This file has no campaign header (.cmp) the editor can change.");
        var raw = d.CmpRaw!;
        var cmpBefore = (byte[])raw.Clone();
        var unitsBefore = shiftUnits && d.Units is { Error: null } ? d.Units.TakeSnapshot() : null;
        if (newTime == 0) newTime = 1;   // BMS legge 0 come 1
        uint old = BitConverter.ToUInt32(raw, 0);
        long delta = (long)newTime - old;
        uint Shift(uint t) => t == 0 ? 0 : (uint)Math.Clamp(t + delta, 1, uint.MaxValue);
        void Put(int at, uint v) => BitConverter.TryWriteBytes(raw.AsSpan(at, 4), v);
        uint U(int at) => BitConverter.ToUInt32(raw, at);

        Put(0, newTime);
        raw[CurDayAt] = (byte)Math.Min(255, newTime / DayMs);
        Put(StartAt, Shift(U(StartAt)));
        for (int i = 0; i < 4; i++) Put(LastAt + 4 * i, Shift(U(LastAt + 4 * i)));
        // notizie: due code (normale, priorita'), ognuna: i16 quante, poi x i16, y i16, time u32, flags, team, ..., testo (lunghezza i16 a +20)
        int events = 0, p = EventsAt;
        for (int q = 0; q < 2 && p + 2 <= raw.Length; q++)
        {
            int n = BitConverter.ToInt16(raw, p); p += 2;
            for (int i = 0; i < n && p + 0x16 <= raw.Length; i++)
            {
                Put(p + 4, Shift(U(p + 4)));
                events++;
                p += BitConverter.ToInt16(raw, p + 20) + 0x16;
            }
        }
        d.CmpChanged();

        int units = 0, wps = 0;
        if (unitsBefore != null)
        {
            var uf = d.Units!;
            foreach (var u in uf.Units)
            {
                bool any = false;
                for (int i = 0; i < u.Waypoints.Count && i < u.WpAt.Length; i++)
                {
                    var w = u.Waypoints[i];
                    uint dep = uf.WaypointDepart(u, i);
                    if (w.Arrive == 0 && dep == 0) continue;
                    uf.SetWaypoint(u, i, w.X, w.Y, Shift(w.Arrive), Shift(dep));
                    wps++; any = true;
                }
                if (u.Kind == UnitKind.Flight && u.TimeOnTarget != 0) { uf.SetTimeOnTarget(u, Shift(u.TimeOnTarget)); any = true; }
                if (any) units++;
            }
        }
        d.Dirty = true;

        string sign = delta >= 0 ? "+" : "-";
        var ts = TimeSpan.FromMilliseconds(Math.Abs(delta));
        string summary = $"Start time {Format(old)} → {Format(newTime)} Zulu ({sign}{(int)ts.TotalHours}:{ts.Minutes:00})" +
                         (events > 0 ? $", {events} news events" : "") +
                         (unitsBefore != null ? $", {wps} waypoints of {units} units moved by the same amount" : "");
        Action undo = () =>
        {
            d.CmpRaw = (byte[])cmpBefore.Clone(); d.CmpChanged();
            if (unitsBefore != null) d.Units!.RestoreSnapshot(unitsBefore);
            d.Reindex(); d.Dirty = true;
        };
        return (undo, summary);
    }
}
