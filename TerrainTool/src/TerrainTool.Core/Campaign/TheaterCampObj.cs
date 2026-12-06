using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TerrainTool.Core.Dds;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// CampObjData.XML of an installed theater, checked against its campaign files. BMS takes the objectives from the
/// campaign (.cam / .tac), not from the XML, so a theater can ship a wrong XML (US Southwest 1.0.6 has Korea's) and still
/// fly right. When the XML doesn't match, a new one is made from the campaign file in a work folder (BMS is not touched).
/// </summary>
public static class TheaterCampObj
{
    private static readonly CultureInfo Ci = CultureInfo.InvariantCulture;
    public const string FileName = "CampObjData.XML";

    /// <summary>An objective as in CampObjData.XML: X north, Y east (feet), Heading in degrees.</summary>
    public sealed record Obj(int CampId, string Name, int Ocd, double Heading, double X, double Y);

    /// <summary>Campaign file with objectives of its own (.obj with names and positions): Save0.cam, the TE templates, then the others.</summary>
    public static string? SourceFile(string campaignDir)
    {
        if (!Directory.Exists(campaignDir)) return null;
        var files = Directory.EnumerateFiles(campaignDir).Where(f => Path.GetExtension(f).ToLowerInvariant() is ".cam" or ".tac").ToList();
        int Rank(string f) => Path.GetFileName(f).ToLowerInvariant() switch
        {
            "save0.cam" => 0, "te_new_nt.tac" => 1, "te_new.tac" => 2, _ => 3,
        };
        foreach (var f in files.OrderBy(Rank).ThenBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var arc = CampaignArchive.Read(f);
                var ver = arc.FirstOrDefault(x => x.Name.EndsWith(".ver", StringComparison.OrdinalIgnoreCase)).Data;
                if (arc.Any(x => x.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)) && ver != null && UniFile.ReadVersion(ver) >= 106) return f;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException) { }
        }
        return null;
    }

    /// <summary>Objectives of a campaign file, with the layout (OCD) from the theater's Falcon4_CT.xml; empty if the CT is missing.</summary>
    public static List<Obj> FromCampaign(string campaignFile, string objectDir)
    {
        string ct = Path.Combine(objectDir, "Falcon4_CT.xml");
        if (!File.Exists(ct)) return new();
        var ocdOfCt = new Dictionary<int, int>();
        foreach (Match m in Regex.Matches(File.ReadAllText(ct), @"<CT Num=""(\d+)"">(.*?)</CT>", RegexOptions.Singleline))
        {
            string b = m.Groups[2].Value;
            var et = Regex.Match(b, @"<EntityType>(-?\d+)</EntityType>");
            var ei = Regex.Match(b, @"<EntityIdx>(-?\d+)</EntityIdx>");
            if (et.Success && et.Groups[1].Value == "3" && ei.Success) ocdOfCt[int.Parse(m.Groups[1].Value, Ci)] = int.Parse(ei.Groups[1].Value, Ci);
        }
        var arc = CampaignArchive.Read(campaignFile);
        var obj = arc.First(x => x.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)).Data;
        int v = UniFile.ReadVersion(arc.First(x => x.Name.EndsWith(".ver", StringComparison.OrdinalIgnoreCase)).Data);
        var res = new List<Obj>();
        foreach (var o in CampaignDoc.ReadObjectives(obj, v))
        {
            if (!o.HasSim || !ocdOfCt.TryGetValue(o.Type - 100, out int ocd)) continue;
            double h = o.HeadingRad * 180 / Math.PI;
            h = (h % 360 + 360) % 360;
            res.Add(new Obj(o.CampId, o.Name, ocd, h, o.SimNorth, o.SimEast));
        }
        return res;
    }

    public static Dictionary<int, Obj> ReadXml(string path)
    {
        var res = new Dictionary<int, Obj>();
        foreach (Match m in Regex.Matches(File.ReadAllText(path), @"<CampObj CampId=""(\d+)"">(.*?)</CampObj>", RegexOptions.Singleline))
        {
            string b = m.Groups[2].Value;
            string G(string t) { var x = Regex.Match(b, $"<{t}>(.*?)</{t}>", RegexOptions.Singleline); return x.Success ? x.Groups[1].Value.Trim() : ""; }
            double D(string s) => double.TryParse(s, NumberStyles.Float, Ci, out var d) ? d : 0;
            int id = int.Parse(m.Groups[1].Value, Ci);
            res.TryAdd(id, new Obj(id, System.Net.WebUtility.HtmlDecode(G("CampName")).Trim(),
                int.TryParse(G("OcdIndex"), NumberStyles.Integer, Ci, out int ocd) ? ocd : -1, D(G("Heading")), D(G("PositionX")), D(G("PositionY"))));
        }
        return res;
    }

    public static void WriteXml(string path, IEnumerable<Obj> objs)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<CampObjData>\r\n");
        foreach (var o in objs.OrderBy(o => o.CampId))
        {
            sb.Append($"    <CampObj CampId=\"{o.CampId}\">\r\n");
            sb.Append($"        <CampName>{System.Security.SecurityElement.Escape(o.Name)}</CampName>\r\n");
            sb.Append($"        <OcdIndex>{o.Ocd}</OcdIndex>\r\n");
            sb.Append($"        <Heading>{o.Heading.ToString("0.000", Ci)}</Heading>\r\n");
            sb.Append($"        <PositionX>{o.X.ToString("0.000", Ci)}</PositionX>\r\n");
            sb.Append($"        <PositionY>{o.Y.ToString("0.000", Ci)}</PositionY>\r\n");
            sb.Append("        <PositionZ>0.000</PositionZ>\r\n");
            sb.Append("    </CampObj>\r\n");
        }
        sb.Append("</CampObjData>\r\n");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>Share of the campaign's objectives that the XML has in the same place (same CampId, within 1 km).</summary>
    public static double Agreement(IReadOnlyDictionary<int, Obj> xml, IReadOnlyCollection<Obj> campaign) =>
        campaign.Count == 0 ? 1 : campaign.Count(o => xml.TryGetValue(o.CampId, out var x) && Math.Abs(x.X - o.X) < 3281 && Math.Abs(x.Y - o.Y) < 3281) / (double)campaign.Count;

    /// <summary>Where the XML made for an installed theater (Objective Studio work folder) goes.</summary>
    public static string WorkDir(Project.TheaterProject p) => Path.Combine(p.ProjectFolder, "Work", "CampObjData");

    /// <summary><see cref="Resolve"/> for an installed theater's work folder.</summary>
    public static string? ForProject(Project.TheaterProject p, out string note) =>
        Resolve(p.SourceCampaignDir, p.SourceObjectsDir, WorkDir(p), out note);

    /// <summary>
    /// The CampObjData.XML to read for the theater: its own if it matches its campaign (or there is no campaign file to check
    /// against), otherwise one made from the campaign in <paramref name="workDir"/>. <paramref name="note"/> says why, empty when
    /// the theater's own XML is used. Null when there is neither.
    /// </summary>
    public static string? Resolve(string campaignDir, string objectDir, string workDir, out string note)
    {
        note = "";
        string? xml = TheaterWorkspace.FindCampObjData(campaignDir);
        string? src = SourceFile(campaignDir);
        if (src == null) return xml;
        string gen = Path.Combine(workDir, FileName);
        try
        {
            List<Obj>? objs = null;
            if (xml != null)
            {
                objs = FromCampaign(src, objectDir);
                if (objs.Count == 0 || Agreement(ReadXml(xml), objs) >= 0.5) return xml;
            }
            string why = xml == null ? $"{FileName} not in the theater" : $"the theater's {FileName} doesn't match its campaign";
            note = $"{why}: objectives read from {Path.GetFileName(src)}";
            // made again when the campaign file or the theater's XML is newer
            if (File.Exists(gen) && File.GetLastWriteTimeUtc(gen) >= File.GetLastWriteTimeUtc(src) && (xml == null || File.GetLastWriteTimeUtc(gen) >= File.GetLastWriteTimeUtc(xml)))
                return gen;
            objs ??= FromCampaign(src, objectDir);
            if (objs.Count == 0) { note = ""; return xml; }
            WriteXml(gen, objs);
            return gen;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            note = "";
            return xml;
        }
    }
}
