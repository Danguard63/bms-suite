using TerrainTool.Core.Dds;
using TerrainTool.Core.Project;

/// <summary>Install of a converted theater: the old version is switched off; banner and flag rules of the theater art.</summary>
static class TheaterInstallTests
{
    public static int Run()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} theater install: {what}"); }
        E("drawn flag only for a theater with that country", TheaterArtJob.WantsDrawnFlag(new[] { "UAE" }, new[] { "Iran", "UAE" }) && !TheaterArtJob.WantsDrawnFlag(new[] { "UAE" }, new[] { "Iran", "Pakistan" }));
        E("country names read from Theater.irc", TheaterArtJob.CountryNames(new[] { "[ADDTEXT] TXT_COUNTRY_7 \"Iran\"", "[ADDTEXT] TXT_SCENARIO_1 \"UAE war\"", " [ADDTEXT] TXT_TEAM_2 \"U.S.\"" }).SequenceEqual(new[] { "Iran", "U.S." }));
        E("banner text", TheaterArtJob.BannerText("Pakistan_TvT ") == "PAKISTAN TVT");
        if (BmsInstaller.IsBmsRunning()) { Console.WriteLine("     theater install: BMS is running, install part skipped"); return fail; }
        string tmp = Directory.CreateTempSubdirectory("theaterInstall").FullName;
        try
        {
            string def = Path.Combine("Terrdata", "theaterdefinition");
            void W(string f, string s) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, s); }
            foreach (bool sameFolder in new[] { false, true })
                foreach (bool present in sameFolder ? new[] { true } : new[] { false, true })
                {
                    string root = Path.Combine(tmp, $"{sameFolder}{present}"), data = Path.Combine(root, "BMS", "Data"), inBms = Path.Combine(data, "Add-On T");
                    string old = sameFolder ? inBms : Path.Combine(root, "Add-On T");
                    void Old(string at)
                    {
                        W(Path.Combine(at, def, "T.tdf"), "name T\nterraindir Add-On T\\Terrdata\n");
                        W(Path.Combine(at, def, "Other.tdf"), "name Other\nterraindir Add-On T\\Terrdata\\Other\n");   // has a New Terrain of its own
                        W(Path.Combine(at, "Terrdata", "Other", "NewTerrain", "Theater.txt"), "x");
                    }
                    Old(old); if (present) Old(inBms);
                    if (present) W(Path.Combine(inBms, def, "Mine.tdf"), "name Mine\nterraindir Add-On T\\Terrdata\n");   // added by the user in BMS
                    string lst = Path.Combine(data, "TerrData", "TheaterDefinition", "theater.lst");
                    W(lst, "TerrData\\TheaterDefinition\\korea.tdf\r\nAdd-On T\\TerrData\\TheaterDefinition\\T.tdf\r\nAdd-On T\\Terrdata\\theaterdefinition\\Other.tdf\r\n");
                    var p = new TheaterProject { ProjectFolder = Path.Combine(root, "P"), OldTheaterFolder = old, KoreaNewTerrain = Path.Combine(data, "TerrData", "Korea", "NewTerrain") };
                    W(Path.Combine(p.ProjectFolder, "Output", "Install", "Add-On T", def, "T_NT.tdf"), "name T 4.38\nterraindir Add-On T\\Terrdata\n");
                    var i = new TheaterInstaller(p);
                    bool planned = i.Problems.Count == 0 && i.Plan().Contains("switched off");
                    i.Run(_ => { });
                    string d = Path.Combine(inBms, def); var l = File.ReadAllLines(lst);
                    string how = sameFolder ? "old add-on = the one in BMS" : present ? "old add-on already in BMS" : "first install";
                    E($"{how}: old .tdf switched off, the others stay", planned && !File.Exists(Path.Combine(d, "T.tdf")) && File.Exists(Path.Combine(d, "T.tdf.old")) && File.Exists(Path.Combine(d, "T_NT.tdf")) &&
                        File.Exists(Path.Combine(d, "Other.tdf")) && (sameFolder || !present || File.Exists(Path.Combine(d, "Mine.tdf"))) && (sameFolder || File.Exists(Path.Combine(old, def, "T.tdf"))));
                    E($"{how}: theater.lst has the new one and not the old one", l.Length == 3 && l[0].EndsWith("korea.tdf") && l[1].EndsWith("Other.tdf") && l[2].EndsWith("T_NT.tdf"));
                    var again = new TheaterInstaller(p);
                    E($"{how}: second install has nothing to switch off, the build still finds the old .tdf", again.OldTdfs.Count == 0 && again.Listed && Path.GetFileName(AssembleJob.OldTdf(old)!).StartsWith("T.tdf"));
                    i.Restore(i.BackupDir, _ => { });
                    E($"{how}: the backup puts the old version back", File.Exists(Path.Combine(d, "T.tdf")) && File.ReadAllText(lst).Contains("\\T.tdf"));
                }
        }
        finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
        return fail;
    }
}
