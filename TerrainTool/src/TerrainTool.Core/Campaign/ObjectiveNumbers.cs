using TerrainTool.Core.Dds;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// Numeri degli obiettivi (CampId) di un file della campagna rispetto a CampObjData.XML. Di solito sono gli stessi, ma un autore puo'
/// aver rinumerato il modello del TE dopo aver fatto la campagna (Add-On Pakistan: stessi 2838 obiettivi, 990 numeri in comune ma di
/// obiettivi diversi): col solo numero si sposterebbero gli obiettivi sbagliati. In quel caso si abbinano per nome e posizione.
/// </summary>
public static class ObjectiveNumbers
{
    /// <summary>Un obiettivo: numero, nome, posizione in piedi (X nord, Y est).</summary>
    public sealed record Item(int CampId, string Name, double X, double Y);

    /// <summary>Distanza massima (piedi) fra lo stesso obiettivo nei due elenchi.</summary>
    public const double SamePlaceFt = 5000;

    public static IEnumerable<Item> Items(IEnumerable<TheaterCampObj.Obj> xml) => xml.Select(o => new Item(o.CampId, o.Name, o.X, o.Y));

    private static double Ft(Item a, Item b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
    private static bool SameName(Item a, Item b) => string.Equals(a.Name.Trim(), b.Name.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Numero del riferimento → numero nel file; null se il file usa gli stessi numeri (almeno meta' di quelli in comune hanno lo stesso
    /// nome o lo stesso posto), cioe' non c'e' niente da tradurre. Gli obiettivi senza un corrispondente sicuro non ci sono.
    /// </summary>
    public static Dictionary<int, int>? Map(IReadOnlyCollection<Item> reference, IReadOnlyCollection<Item> file)
    {
        if (reference.Count == 0 || file.Count == 0) return null;
        var byId = file.GroupBy(f => f.CampId).ToDictionary(g => g.Key, g => g.ToList());
        int common = 0, same = 0;
        foreach (var r in reference)
        {
            if (!byId.TryGetValue(r.CampId, out var l)) continue;
            common++;
            if (l.Any(f => SameName(f, r) || Ft(f, r) < SamePlaceFt)) same++;
        }
        if (common > 0 && same * 2 >= common) return null;

        var byName = file.GroupBy(f => f.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var refNames = reference.GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<int, int>();
        var used = new HashSet<int>();
        // stesso nome nello stesso posto, prima i piu' vicini; poi i nomi che compaiono una volta sola in tutti e due gli elenchi
        foreach (var (r, f) in reference.Where(r => byName.ContainsKey(r.Name.Trim()))
                     .SelectMany(r => byName[r.Name.Trim()].Select(f => (r, f))).Where(x => Ft(x.r, x.f) < SamePlaceFt).OrderBy(x => Ft(x.r, x.f)))
            if (!map.ContainsKey(r.CampId) && used.Add(f.CampId)) map[r.CampId] = f.CampId;
        foreach (var r in reference)
        {
            string n = r.Name.Trim();
            if (n.Length == 0 || map.ContainsKey(r.CampId) || refNames[n] != 1 || !byName.TryGetValue(n, out var l) || l.Count != 1) continue;
            if (used.Add(l[0].CampId)) map[r.CampId] = l[0].CampId;
        }
        return map;
    }

    /// <summary>Le mosse con i numeri del file; quelle di obiettivi che il file non ha sono tolte (missing = quante).</summary>
    public static List<CampaignArchive.Move> Translate(IEnumerable<CampaignArchive.Move> moves, IReadOnlyDictionary<int, int> map, out int missing)
    {
        var res = new List<CampaignArchive.Move>();
        missing = 0;
        foreach (var m in moves)
            if (m.CampId < 0) res.Add(m);
            else if (map.TryGetValue(m.CampId, out int id)) res.Add(m with { CampId = id });
            else missing++;
        return res;
    }
}
