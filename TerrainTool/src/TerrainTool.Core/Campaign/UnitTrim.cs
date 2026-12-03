namespace TerrainTool.Core.Campaign;

/// <summary>What the trim removes: whole brigades (with their battalions), or battalions inside the brigades.</summary>
public enum TrimMode { Brigades, Battalions }

/// <summary>Trim settings: the share to remove (0..1), the mode, the teams, and which units outside the brigades count too.</summary>
public sealed record TrimOptions(double Share, TrimMode Mode, IReadOnlySet<byte> Teams, bool Independent, bool AirDefense);

/// <summary>The units a trim removes (brigades or battalions; a brigade takes its battalions with it) and a summary per team.</summary>
public sealed class TrimPlan
{
    public List<CampUnit> Remove { get; } = new();
    /// <summary>One line per team: before → after.</summary>
    public List<string> Lines { get; } = new();
    /// <summary>Units kept because a flight or a package has them as target (a TE): removing them would leave the mission without its target.</summary>
    public int KeptAsTargets;
    public int Brigades, Battalions;
}

/// <summary>
/// Trims the ground units of a campaign by a share, balanced: for each team the units are taken type by type (the same share of
/// every brigade or battalion type) and, inside a type, spread over the map (a serpentine sweep in bands of 40 km, every n-th
/// unit), so no front or region is emptied. Brigades mode: a brigade goes with its battalions; the support battalions that point
/// to it (Cargo) stay, without brigade. Battalions mode: battalions leave their brigades; a brigade always keeps one. Squadrons
/// and task forces are not touched. Units that a flight or package has as target are kept. Everything is undone in one step.
/// </summary>
public static class UnitTrim
{
    private const int BandKm = 40;

    private static bool IsAd(CampUnit u, CampaignDb db) =>
        u.Kind == UnitKind.Battalion && u.Parent.IsNull && (u.Orders == 9 || db.IsAirDefense(u.Type - 100));

    private static string TypeName(CampUnit u, CampaignDb db) => db.UcdOf(u.Type - 100)?.Name is { Length: > 0 } n ? n : $"type {u.Type - 100}";

    /// <summary>Serpentine sweep: bands of 40 km south to north, west to east in one band, east to west in the next.</summary>
    private static (int, int) SweepKey(CampUnit u)
    {
        int band = u.Y / BandKm;
        return (band, band % 2 == 0 ? u.X : -u.X);
    }

    public static TrimPlan Plan(CampaignDoc d, CampaignDb db, TrimOptions o)
    {
        var p = new TrimPlan();
        if (d.Units is not { Error: null } uf) return p;
        var byId = uf.Units.GroupBy(u => u.Id).ToDictionary(g => g.Key, g => g.First());
        // targets of flights and packages (TE): kept
        var targets = new HashSet<VuId>(uf.Units.Where(u => u.IsAir).SelectMany(u => u.Waypoints).Where(w => !w.Target.IsNull).Select(w => w.Target));
        double share = Math.Clamp(o.Share, 0, 1);

        foreach (byte team in uf.Units.Where(u => u.IsGround).Select(u => u.Owner).Distinct().OrderBy(t => t))
        {
            if (!o.Teams.Contains(team)) continue;
            var ground = uf.Units.Where(u => u.IsGround && u.Owner == team).ToList();
            var brigades = ground.Where(u => u.Kind == UnitKind.Brigade).ToList();
            // the brigade of each battalion, from the brigades' lists (what BMS follows)
            var parentOf = new Dictionary<VuId, VuId>();
            foreach (var br in brigades) foreach (var e in br.Elements) parentOf[e] = br.Id;
            var inBrigade = new HashSet<VuId>(parentOf.Keys);
            var others = ground.Where(u => u.Kind == UnitKind.Battalion && !inBrigade.Contains(u.Id) && u.Parent.IsNull)
                .Where(u => IsAd(u, db) ? o.AirDefense : o.Independent).ToList();

            List<CampUnit> items = o.Mode == TrimMode.Brigades
                ? brigades.Concat(others).ToList()
                : brigades.SelectMany(b => b.Elements.Select(e => byId.GetValueOrDefault(e)).OfType<CampUnit>()).Concat(others).ToList();
            // type by type, each spread over the map; one running count for the whole team, so small types add up
            var ordered = items.GroupBy(u => u.Type).OrderBy(g => g.Key)
                .SelectMany(g => g.OrderBy(SweepKey)).ToList();
            var left = brigades.ToDictionary(b => b.Id, b => b.Elements.Count(e => byId.ContainsKey(e)));
            double acc = 0.5;
            var picked = new List<CampUnit>();
            foreach (var u in ordered)
            {
                acc += share;
                if (acc < 1) continue;
                if (targets.Contains(u.Id) || (u.Kind == UnitKind.Brigade && u.Elements.Any(targets.Contains))) { p.KeptAsTargets++; continue; }
                if (o.Mode == TrimMode.Battalions && parentOf.TryGetValue(u.Id, out var par) && left.TryGetValue(par, out int n))
                {
                    if (n <= 1) continue;   // the brigade keeps one: the next unit takes this turn
                    left[par] = n - 1;
                }
                acc -= 1;
                picked.Add(u);
            }
            p.Remove.AddRange(picked);

            int bBefore = brigades.Count, nBefore = ground.Count(u => u.Kind == UnitKind.Battalion);
            int bGone = picked.Count(u => u.Kind == UnitKind.Brigade);
            int nGone = picked.Sum(u => u.Kind == UnitKind.Brigade ? u.Elements.Count(e => byId.ContainsKey(e)) : 1);
            p.Brigades += bGone; p.Battalions += nGone;
            int adOut = o.AirDefense ? 0 : ground.Count(u => u.Kind == UnitKind.Battalion && !inBrigade.Contains(u.Id) && u.Parent.IsNull && IsAd(u, db));
            int indOut = o.Independent ? 0 : ground.Count(u => u.Kind == UnitKind.Battalion && !inBrigade.Contains(u.Id) && u.Parent.IsNull && !IsAd(u, db));
            string outside = string.Join(", ", new[] { adOut > 0 ? $"{adOut} air defense" : "", indOut > 0 ? $"{indOut} outside brigades" : "" }.Where(x => x.Length > 0));
            p.Lines.Add($"{CampaignValidator.TeamName(d, team)}: brigades {bBefore} → {bBefore - bGone}, battalions {nBefore} → {nBefore - nGone}" +
                        (outside.Length > 0 ? $" [not trimmed: {outside}]" : "") +
                        (picked.Count > 0 ? "  (" + string.Join(", ", picked.GroupBy(u => TypeName(u, db)).OrderByDescending(g => g.Count()).Take(6).Select(g => $"{g.Count()} {g.Key}")) + (picked.GroupBy(u => u.Type).Count() > 6 ? ", …" : "") + ")" : ""));
        }
        return p;
    }

    /// <summary>Removes the units of the plan; returns the undo and a summary.</summary>
    public static (Action Undo, string Summary) Apply(CampaignDoc d, TrimPlan p)
    {
        if (d.Units is not { Error: null } uf) throw new InvalidOperationException("The units of this file cannot be read.");
        var sn = uf.TakeSnapshot();
        var byId = uf.Units.GroupBy(u => u.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var u in p.Remove)
        {
            if (!uf.Units.Contains(u)) continue;
            if (u.Kind == UnitKind.Brigade)
            {
                foreach (var bn in u.Elements.Select(e => byId.GetValueOrDefault(e)).OfType<CampUnit>().ToList())
                    if (uf.Units.Contains(bn)) uf.Remove(bn);
                foreach (var sup in uf.Units.Where(x => x.Cargo == u.Id).ToList()) uf.SetCargo(sup, default);   // support battalions stay, without brigade
            }
            else
                foreach (var br in uf.Units.Where(x => x.Kind == UnitKind.Brigade && x.Elements.Contains(u.Id)).ToList())
                    uf.SetElements(br, br.Elements.Where(e => e != u.Id).ToList());
            uf.Remove(u);
        }
        d.Reindex(); d.Dirty = true;
        Action undo = () => { uf.RestoreSnapshot(sn); d.Reindex(); d.Dirty = true; };
        return (undo, $"Trim: {p.Brigades} brigades and {p.Battalions} battalions removed");
    }
}
