using TerrainTool.Core.Campaign;
using TerrainTool.Core.Dds;

/// <summary>Campaign files that number their objectives differently from CampObjData.XML (Add-On Pakistan, 2027-01-02).</summary>
static class ObjectiveNumbersTests
{
    public static int Run()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} objective numbers: {what}"); }
        ObjectiveNumbers.Item I(int id, string n, double x, double y) => new(id, n, x, y);
        var r = Enumerable.Range(1, 20).Select(i => I(i, "Town " + i, i * 100000, i * 50000)).ToList();

        E("same numbers: nothing to translate", ObjectiveNumbers.Map(r, r) == null);
        E("same numbers, renamed: nothing to translate", ObjectiveNumbers.Map(r, r.Select(o => o with { Name = o.Name + " new" }).ToList()) == null);
        E("same numbers, moved far: nothing to translate", ObjectiveNumbers.Map(r, r.Select(o => o with { X = o.X + 90000 }).ToList()) == null);
        E("empty file: nothing to translate", ObjectiveNumbers.Map(r, new List<ObjectiveNumbers.Item>()) == null);

        var shifted = r.Select(o => o with { CampId = o.CampId % 20 + 1 }).ToList();
        var m = ObjectiveNumbers.Map(r, shifted);
        E("other numbers: matched by name and place", m != null && m.Count == 20 && r.All(o => m[o.CampId] == o.CampId % 20 + 1));
        E("other numbers, none in common", ObjectiveNumbers.Map(r, r.Select(o => o with { CampId = o.CampId + 500 }).ToList()) is { Count: 20 } n && n[3] == 503);

        // two places with one name: each keeps its own; a name alone is enough only if it is unique
        var r2 = r.Append(I(21, "Bridge", 10, 10)).Append(I(22, "Bridge", 900000, 10)).ToList();
        var f2 = shifted.Append(I(31, "Bridge", 900000, 10)).Append(I(32, "Bridge", 10, 10)).ToList();
        var m2 = ObjectiveNumbers.Map(r2, f2)!;
        E("same name in two places", m2[21] == 32 && m2[22] == 31);
        var m3 = ObjectiveNumbers.Map(r2, f2.Select(o => o.Name == "Bridge" ? o with { Y = 800000 } : o).ToList())!;
        E("same name in two places, both moved: not guessed", !m3.ContainsKey(21) && !m3.ContainsKey(22) && m3.Count == 20);

        var mv = new[] { new CampaignArchive.Move("Town 1", 0, 0, 1, 1, 0, CampId: 1), new CampaignArchive.Move("Gone", 0, 0, 1, 1, 0, CampId: 99), new CampaignArchive.Move("By name", 0, 0, 1, 1, 0) };
        var t = ObjectiveNumbers.Translate(mv, m!, out int missing);
        E("changes translated, unknown ones left out", missing == 1 && t.Count == 2 && t[0].CampId == 2 && t[1].CampId == -1);
        return fail;
    }
}
