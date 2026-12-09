using CC = TerrainTool.Core.Campaign;

/// <summary>
/// CoreTest --weather-orient &lt;campaignDir&gt; &lt;te&gt;: copies a TE to "wx orient" and marks its weather map so the grid's
/// placement can be checked in BMS: Inclement 5x5 around grid cell (2, 2), Poor 3x3 around (40, 10), the rest as it was.
/// </summary>
static class WeatherOrient
{
    public static int Run(string dir, string te, string name = "wx orient", (int X, int Y)? storm = null)
    {
        string src = Path.Combine(dir, te), dst = Path.Combine(dir, name);
        if (!File.Exists(src + ".tac") || !File.Exists(src + ".fmap") || !File.Exists(src + ".twx")) { Console.WriteLine("needs " + te + ".tac/.fmap/.twx"); return 1; }
        foreach (var f in Directory.EnumerateFiles(dir, te + ".*"))
        {
            string rest = Path.GetFileName(f).Substring(te.Length);
            if (File.Exists(dst + rest)) { Console.WriteLine("already there: " + dst + rest); return 1; }
        }
        foreach (var f in Directory.EnumerateFiles(dir, te + ".*").ToList())
            File.Copy(f, dst + Path.GetFileName(f).Substring(te.Length));
        var twx = CC.WeatherSettings.Read(dst + ".twx");
        var map = CC.WeatherMap.Read(dst + ".fmap");
        var b = CC.WeatherBase.Load(dir, twx, map.Version, map.Width, map.Height);
        if (storm is { } c)
        {
            // everything Sunny, then an Inclement block north-west of cell c, two cells away from it
            map.Fill(CC.WeatherMap.Sunny, b);
            var changed = new List<(int X, int Y)>();
            for (int y = c.Y - 12; y <= c.Y - 2; y++)
                for (int x = c.X - 12; x <= c.X - 2; x++)
                    changed.AddRange(map.Paint(x, y, 1, CC.WeatherMap.Inclement, b));
            map.Smooth(changed);
        }
        else
        {
            map.Paint(2, 2, 5, CC.WeatherMap.Inclement, b);
            map.Paint(40, 10, 3, CC.WeatherMap.Poor, b);
        }
        map.Write(dst + ".fmap");
        twx.WithMapModel(1).Write(dst + ".twx");
        Console.WriteLine($"written {dst}.* ({map.Width}x{map.Height}, types {string.Join(" ", map.TypeCounts().Select(k => k.Key + ":" + k.Value))})");
        return 0;
    }
}
