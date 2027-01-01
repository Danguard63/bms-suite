namespace TerrainTool.Core.Campaign;

/// <summary>What happens to a selection of units: the ones to change (a brigade with its battalions) and the ones left as they are, with the reason.</summary>
public sealed class BulkPlan
{
    public List<CampUnit> Units { get; } = new();
    public List<(CampUnit Unit, string Why)> Kept { get; } = new();
    /// <summary>Consequences worth telling before the confirmation.</summary>
    public List<string> Notes { get; } = new();
}

/// <summary>
/// Deletes many units at once, or gives them to another team. A unit that something else still needs is kept: a target of a planned flight, a squadron with
/// planned flights, a task force with squadrons aboard (unless they go too). Flights and packages belong to the mission plan and are never touched.
/// Each operation is undone in one step.
/// </summary>
public static class BulkUnits
{
    /// <summary>The selection in file order, each brigade with its battalions.</summary>
    private static List<CampUnit> Expand(CampaignDoc d, IEnumerable<CampUnit> selected)
    {
        var all = selected.ToHashSet();
        foreach (var b in all.Where(u => u.Kind == UnitKind.Brigade).ToList()) all.UnionWith(b.Elements.Select(e => d.Unit(e)).OfType<CampUnit>());
        return d.Units!.Units.Where(all.Contains).ToList();
    }

    public static BulkPlan PlanDelete(CampaignDoc d, IEnumerable<CampUnit> selected)
    {
        var p = new BulkPlan(); var uf = d.Units!; var list = Expand(d, selected); var why = new Dictionary<CampUnit, string>();
        var targets = uf.Units.Where(u => u.IsAir).SelectMany(u => u.Waypoints).Where(w => !w.Target.IsNull).Select(w => w.Target).ToHashSet();
        var flights = uf.Units.Where(u => u.Kind == UnitKind.Flight).Select(u => u.Squadron).ToHashSet();
        foreach (var u in list)
            if (u.Kind is not (UnitKind.Brigade or UnitKind.Battalion or UnitKind.TaskForce or UnitKind.Squadron)) why[u] = "flights and packages are not deleted here";
            else if (u.Kind == UnitKind.Squadron && flights.Contains(u.Id)) why[u] = "squadron with planned flights";
            else if (targets.Contains(u.Id)) why[u] = "target of a planned flight";
        // a brigade stays whole when one of its battalions has to stay
        foreach (var b in list.Where(u => u.Kind == UnitKind.Brigade))
        {
            var bns = b.Elements.Select(e => d.Unit(e)).OfType<CampUnit>().ToList();
            if (!why.ContainsKey(b) && !bns.Any(why.ContainsKey)) continue;
            foreach (var u in bns.Prepend(b)) why.TryAdd(u, "its brigade has a target of a planned flight");
        }
        // squadrons aboard: after the squadrons themselves are decided
        var gone = list.Where(u => !why.ContainsKey(u)).ToHashSet();
        var aboard = uf.Units.Where(u => u.Kind == UnitKind.Squadron && !gone.Contains(u)).Select(u => u.Airbase).ToHashSet();
        foreach (var t in list.Where(u => u.Kind == UnitKind.TaskForce && !why.ContainsKey(u)))
            if (aboard.Contains(t.Id)) why[t] = "task force with squadrons aboard: move or delete them first";
        foreach (var u in list) if (why.TryGetValue(u, out var w)) p.Kept.Add((u, w)); else p.Units.Add(u);
        return p;
    }

    public static Action Delete(CampaignDoc d, BulkPlan p)
    {
        var undo = Snap(d); var uf = d.Units!; var gone = p.Units.ToHashSet();
        // an old import can hold the same id twice: links stay while one unit with that id is left
        var left = uf.Units.Where(u => !gone.Contains(u)).Select(u => u.Id).ToHashSet();
        var ids = gone.Select(u => u.Id).Where(i => !i.IsNull && !left.Contains(i)).ToHashSet();
        foreach (var b in uf.Units.Where(u => u.Kind == UnitKind.Brigade && !gone.Contains(u) && u.Elements.Any(ids.Contains)).ToList()) uf.SetElements(b, b.Elements.Where(e => !ids.Contains(e)).ToList());
        foreach (var s in uf.Units.Where(u => !gone.Contains(u) && ids.Contains(u.Cargo)).ToList()) uf.SetCargo(s, default);
        foreach (var u in p.Units)
        {
            if (u.Kind == UnitKind.Squadron && ids.Contains(u.Id)) SquadInfo.Remove(d, u.Id);
            uf.Remove(u);
        }
        d.Reindex(); d.Dirty = true; return undo;
    }

    public static BulkPlan PlanTeam(CampaignDoc d, IEnumerable<CampUnit> selected, byte team)
    {
        var p = new BulkPlan(); var uf = d.Units!; var list = Expand(d, selected); var set = list.ToHashSet();
        foreach (var u in list)
            if (!u.IsGround && u.Kind != UnitKind.TaskForce) p.Kept.Add((u, "only battalions, brigades and task forces change team here"));
            else if (u.Owner != team) p.Units.Add(u);
        int alone = p.Units.Count(u => Leaves(d, u, set, team)); if (alone > 0) p.Notes.Add($"{alone} battalions leave their brigade, which stays in its team.");
        var ships = p.Units.Where(u => u.Kind == UnitKind.TaskForce).Select(u => u.Id).ToHashSet();
        int sq = uf.Units.Count(u => u.Kind == UnitKind.Squadron && u.Owner != team && ships.Contains(u.Airbase)); if (sq > 0) p.Notes.Add($"{sq} squadrons aboard these ships keep their team.");
        return p;
    }

    private static bool Leaves(CampaignDoc d, CampUnit u, HashSet<CampUnit> set, byte team) =>
        u.Kind == UnitKind.Battalion && d.Unit(u.Parent) is { Kind: UnitKind.Brigade } b && !set.Contains(b) && b.Owner != team;

    public static Action SetTeam(CampaignDoc d, BulkPlan p, byte team)
    {
        var undo = Snap(d); var uf = d.Units!; var set = p.Units.ToHashSet();
        foreach (var u in p.Units)
        {
            if (Leaves(d, u, set, team)) { var b = d.Unit(u.Parent)!; uf.SetElements(b, b.Elements.Where(e => e != u.Id).ToList()); uf.SetParent(u, default); }
            uf.SetOwner(u, team);
        }
        d.Reindex(); d.Dirty = true; return undo;
    }

    private static Action Snap(CampaignDoc d)
    {
        var uf = d.Units!; var sn = uf.TakeSnapshot(); var cmp = (byte[]?)d.CmpRaw?.Clone();
        return () => { uf.RestoreSnapshot(sn); if (cmp != null) { d.CmpRaw = (byte[])cmp.Clone(); d.CmpChanged(); } d.Reindex(); d.Dirty = true; };
    }
}
