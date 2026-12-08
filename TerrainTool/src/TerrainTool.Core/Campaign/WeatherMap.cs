using System.Buffers.Binary;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// A BMS weather map (.fmap): a grid of cells over the theater, each with a weather type, pressure, temperature, winds at
/// 10 levels, cloud values and visibility. Header of 11 int32 (version, width, height, 8 values kept as read), then one
/// plane per field (all cells of field 0, then all cells of field 1...). Version 5 has 28 fields, version 8 has 30.
/// </summary>
public sealed class WeatherMap
{
    public const int Sunny = 1, Fair = 2, Poor = 3, Inclement = 4;
    public static readonly string[] TypeNames = { "", "Sunny", "Fair", "Poor", "Inclement" };
    public const int WindLevels = 10;
    public const int FPressure = 1, FTemperature = 2, FWindSpeed = 3, FWindDir = 13, FCloudsFirst = 23;

    public int Version { get; private set; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>Header values 3..10, kept as read.</summary>
    public int[] HeaderExtra { get; private set; } = new int[8];
    /// <summary>Raw 32-bit values, [field][cell].</summary>
    public uint[][] Planes { get; private set; } = Array.Empty<uint[]>();
    public int FieldCount => Planes.Length;
    public int Cells => Width * Height;

    public static int FieldsOf(int version) => version switch { 5 => 28, 8 => 30, _ => throw new InvalidDataException($"weather map version {version} is not supported (5 or 8)") };
    public int VisibilityField => Version == 8 ? 28 : 27;

    public static WeatherMap Read(string path) => FromBytes(File.ReadAllBytes(path), Path.GetFileName(path));

    public static WeatherMap FromBytes(byte[] b, string name = "")
    {
        if (b.Length < 44) throw new InvalidDataException(name + ": too short for a weather map");
        int v = BinaryPrimitives.ReadInt32LittleEndian(b), w = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(4)), h = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(8));
        if (v != 5 && v != 8) throw new InvalidDataException($"{name}: not a weather map (version {v})");
        if (w <= 0 || h <= 0 || w > 1024 || h > 1024) throw new InvalidDataException($"{name}: not a weather map (grid {w}x{h})");
        int nf = FieldsOf(v), nc = w * h;
        if (b.Length != 44 + (long)nf * nc * 4) throw new InvalidDataException($"{name}: size {b.Length} does not match a v{v} {w}x{h} weather map");
        var m = new WeatherMap { Version = v, Width = w, Height = h, Planes = new uint[nf][] };
        for (int i = 0; i < 8; i++) m.HeaderExtra[i] = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12 + i * 4));
        for (int f = 0; f < nf; f++)
        {
            var p = m.Planes[f] = new uint[nc];
            int o = 44 + f * nc * 4;
            for (int c = 0; c < nc; c++) p[c] = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + c * 4));
        }
        return m;
    }

    public byte[] ToBytes()
    {
        int nc = Cells;
        var b = new byte[44 + FieldCount * nc * 4];
        BinaryPrimitives.WriteInt32LittleEndian(b, Version);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), Width);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8), Height);
        for (int i = 0; i < 8; i++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12 + i * 4), HeaderExtra[i]);
        for (int f = 0; f < FieldCount; f++)
        {
            int o = 44 + f * nc * 4;
            for (int c = 0; c < nc; c++) BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(o + c * 4), Planes[f][c]);
        }
        return b;
    }

    public void Write(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, ToBytes());
        File.Move(tmp, path, true);
    }

    public WeatherMap Clone() => new()
    {
        Version = Version, Width = Width, Height = Height, HeaderExtra = (int[])HeaderExtra.Clone(),
        Planes = Planes.Select(p => (uint[])p.Clone()).ToArray(),
    };

    /// <summary>
    /// The same map in another version. 5 to 8 follows what BMS writes when it saves a TE whose map was a v5 base map:
    /// fields 0..26 as they are, then 1, the visibility, and the cumulus base again.
    /// </summary>
    public WeatherMap ToVersion(int version)
    {
        if (version == Version) return Clone();
        if (Version == 5 && version == 8)
        {
            var c = Clone();
            var pl = new uint[30][];
            for (int f = 0; f <= 26; f++) pl[f] = c.Planes[f];
            pl[27] = Enumerable.Repeat(1u, Cells).ToArray();
            pl[28] = c.Planes[27];
            pl[29] = (uint[])c.Planes[FCloudsFirst].Clone();
            c.Planes = pl; c.Version = 8;
            return c;
        }
        throw new NotSupportedException($"weather map v{Version} to v{version} is not supported");
    }

    /// <summary>The one place that turns grid coordinates into a cell index.</summary>
    public int Index(int x, int y) => y * Width + x;
    public bool Inside(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    /// <summary>
    /// Where a cell lies on the theater, in km east and north of the south-west corner. The grid covers the whole theater:
    /// row 0 is the north edge, column 0 the west edge (as BMS's own weather map previews show them).
    /// </summary>
    public (double EastKm, double NorthKm) CellCenterKm(int x, int y, double theaterKm) =>
        ((x + 0.5) * theaterKm / Width, theaterKm - (y + 0.5) * theaterKm / Height);

    /// <summary>The cell under a theater position (km east / north of the south-west corner), or null outside the grid.</summary>
    public (int X, int Y)? CellAtKm(double eastKm, double northKm, double theaterKm)
    {
        int x = (int)Math.Floor(eastKm / theaterKm * Width), y = (int)Math.Floor((theaterKm - northKm) / theaterKm * Height);
        return Inside(x, y) ? (x, y) : null;
    }

    public int GetInt(int field, int x, int y) => (int)Planes[field][Index(x, y)];
    public float GetFloat(int field, int x, int y) => BitConverter.UInt32BitsToSingle(Planes[field][Index(x, y)]);
    public void SetInt(int field, int x, int y, int v) => Planes[field][Index(x, y)] = (uint)v;
    public void SetFloat(int field, int x, int y, float v) => Planes[field][Index(x, y)] = BitConverter.SingleToUInt32Bits(v);

    public int Type(int x, int y) => GetInt(0, x, y);
    public float Pressure(int x, int y) => GetFloat(FPressure, x, y);
    public float Temperature(int x, int y) => GetFloat(FTemperature, x, y);
    public float WindSpeed(int level, int x, int y) => GetFloat(FWindSpeed + level, x, y);
    public float WindDir(int level, int x, int y) => GetFloat(FWindDir + level, x, y);
    public float Visibility(int x, int y) => GetFloat(VisibilityField, x, y);

    public Dictionary<int, int> TypeCounts()
    {
        var d = new Dictionary<int, int>();
        foreach (var t in Planes[0]) d[(int)t] = d.TryGetValue((int)t, out int n) ? n + 1 : 1;
        return d;
    }

    /// <summary>The base map of a weather type in a Campaign folder (Sunny / Fair / Poor / Inclement.fmap, any case), or null.</summary>
    public static string? BaseMapPath(string campaignDir, int type)
    {
        if (type < 1 || type > 4 || !Directory.Exists(campaignDir)) return null;
        string want = TypeNames[type] + ".fmap";
        return Directory.EnumerateFiles(campaignDir, "*.fmap").FirstOrDefault(f => string.Equals(Path.GetFileName(f), want, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- editing

    /// <summary>
    /// Gives cell (x, y) weather type <paramref name="type"/>: the TE's pressure and temperature for that type (the base map's
    /// when there is no .twx), cloud and visibility values from the base map of the type at that cell; the wind stays.
    /// </summary>
    public void SetCell(int x, int y, int type, WeatherBase b)
    {
        var src = b.Map(type) ?? throw new InvalidOperationException($"no {TypeNames[type]} base map");
        int c = Index(x, y), sc = src.Index(x, y);
        Planes[0][c] = (uint)type;
        Planes[FPressure][c] = b.Pressure(type) is float p ? BitConverter.SingleToUInt32Bits(p) : src.Planes[FPressure][sc];
        Planes[FTemperature][c] = b.Temperature(type) is float t ? BitConverter.SingleToUInt32Bits(t) : src.Planes[FTemperature][sc];
        for (int f = FCloudsFirst; f < FieldCount; f++) Planes[f][c] = src.Planes[f][sc];
    }

    public void Fill(int type, WeatherBase b)
    {
        for (int y = 0; y < Height; y++) for (int x = 0; x < Width; x++) SetCell(x, y, type, b);
    }

    /// <summary>A square brush of size 1, 3 or 5 centred on (cx, cy), clipped to the grid. Returns the cells it changed.</summary>
    public IReadOnlyList<(int X, int Y)> Paint(int cx, int cy, int size, int type, WeatherBase b)
    {
        int r = Math.Max(0, (size - 1) / 2);
        var res = new List<(int X, int Y)>();
        for (int y = cy - r; y <= cy + r; y++)
            for (int x = cx - r; x <= cx + r; x++)
                if (Inside(x, y)) { SetCell(x, y, type, b); res.Add((x, y)); }
        return res;
    }

    /// <summary>
    /// Softens the steps around changed cells: every cell within <paramref name="band"/> of one gets pressure, temperature
    /// and wind (as vectors, level by level) averaged over its neighbourhood, nearer cells weighing more. Types and cloud
    /// values are left as they are.
    /// </summary>
    /// <summary>True when a cell of another weather type lies within <paramref name="band"/> cells.</summary>
    private bool NearOtherType(int x, int y, int band)
    {
        int t = Type(x, y);
        for (int ny = y - band; ny <= y + band; ny++)
            for (int nx = x - band; nx <= x + band; nx++)
                if (Inside(nx, ny) && Type(nx, ny) != t) return true;
        return false;
    }

    public void Smooth(IEnumerable<(int X, int Y)> changed, int band = 3)
    {
        var mark = new bool[Cells];
        foreach (var (cx, cy) in changed)
            for (int y = cy - band; y <= cy + band; y++)
                for (int x = cx - band; x <= cx + band; x++)
                    if (Inside(x, y)) mark[Index(x, y)] = true;
        var snap = Planes.Select(p => (uint[])p.Clone()).ToArray();
        float F(int f, int i) => BitConverter.UInt32BitsToSingle(snap[f][i]);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int c = Index(x, y);
                if (!mark[c] || !NearOtherType(x, y, band)) continue;
                double wsum = 0, pr = 0, te = 0;
                var u = new double[WindLevels]; var v = new double[WindLevels];
                for (int ny = y - band; ny <= y + band; ny++)
                    for (int nx = x - band; nx <= x + band; nx++)
                    {
                        if (!Inside(nx, ny)) continue;
                        int n = Index(nx, ny);
                        double w = band + 1 - Math.Max(Math.Abs(nx - x), Math.Abs(ny - y));
                        wsum += w; pr += w * F(FPressure, n); te += w * F(FTemperature, n);
                        for (int l = 0; l < WindLevels; l++)
                        {
                            double sp = F(FWindSpeed + l, n), dir = F(FWindDir + l, n) * Math.PI / 180;
                            u[l] += w * sp * Math.Sin(dir); v[l] += w * sp * Math.Cos(dir);
                        }
                    }
                Planes[FPressure][c] = BitConverter.SingleToUInt32Bits((float)(pr / wsum));
                Planes[FTemperature][c] = BitConverter.SingleToUInt32Bits((float)(te / wsum));
                for (int l = 0; l < WindLevels; l++)
                {
                    double uu = u[l] / wsum, vv = v[l] / wsum, sp = Math.Sqrt(uu * uu + vv * vv);
                    // all calm: keep the cell's own direction
                    double dir = sp < 1e-6 ? F(FWindDir + l, c) : (Math.Atan2(uu, vv) * 180 / Math.PI + 360) % 360;
                    Planes[FWindSpeed + l][c] = BitConverter.SingleToUInt32Bits((float)sp);
                    Planes[FWindDir + l][c] = BitConverter.SingleToUInt32Bits((float)dir);
                }
            }
    }

    /// <summary>A whole map of one type, built from that base map (wind included) with the TE's pressure and temperature.</summary>
    public static WeatherMap NewFrom(WeatherBase b, int type)
    {
        var m = (b.Map(type) ?? throw new InvalidOperationException($"no {TypeNames[type]} base map")).Clone();
        m.Fill(type, b);
        return m;
    }
}

/// <summary>
/// What a painted cell takes its values from: the four base maps of the theater (Sunny / Fair / Poor / Inclement.fmap,
/// converted to the TE map's version) and the TE's per-type pressure and temperature from its .twx.
/// </summary>
public sealed class WeatherBase
{
    private readonly WeatherMap?[] _maps = new WeatherMap?[5];
    private WeatherSettings? _twx;

    public static WeatherBase Load(string campaignDir, WeatherSettings? twx, int version, int width, int height)
    {
        var b = new WeatherBase { _twx = twx };
        for (int t = 1; t <= 4; t++)
        {
            if (WeatherMap.BaseMapPath(campaignDir, t) is not { } p) continue;
            try
            {
                var m = WeatherMap.Read(p);
                if (m.Width != width || m.Height != height) continue;
                b._maps[t] = m.ToVersion(version);
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException) { }
        }
        return b;
    }

    public bool Has(int type) => type >= 1 && type <= 4 && _maps[type] != null;
    public WeatherMap? Map(int type) => Has(type) ? _maps[type] : null;
    public float? Pressure(int type) => _twx?.TypePressure[type - 1];
    public float? Temperature(int type) => _twx?.TypeTemperature[type - 1];
}

/// <summary>Where a TE's weather files go, and which .twx a TE without one starts from.</summary>
public static class WeatherFiles
{
    /// <summary>
    /// The folders Save writes the TE's .twx and .fmap into: the one its .tac is in, plus, for a Terrain Tool project, the
    /// Install copy when the same TE is there (so a later project install does not bring back the old weather).
    /// </summary>
    public static IReadOnlyList<string> SaveTargets(CampaignWorkspace ws, string tacPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(tacPath))!;
        var res = new List<string> { dir };
        if (ws.InstallCopyDir is { } inst && SameDir(dir, ws.EditsFolder) && !SameDir(inst, dir)
            && File.Exists(Path.Combine(inst, Path.GetFileName(tacPath))))
            res.Add(inst);
        return res;
    }

    public enum Target { BmsReads, EditorCopy, Refused }

    /// <summary>
    /// What a save into <paramref name="dir"/> means: BMS's own Campaign folder of the theater (BMS flies it), a copy of the
    /// editor or of the project (BMS flies it once installed), or a folder of a project's sources, which is never written.
    /// </summary>
    public static Target Kind(CampaignWorkspace ws, string dir)
    {
        if (ws.Project != null && ws.Project.IsProtectedPath(dir)) return Target.Refused;
        if (ws.BmsTheater != null && SameDir(dir, ws.BmsTheater.CampaignDir)) return Target.BmsReads;
        return Target.EditorCopy;
    }

    /// <summary>
    /// The .twx to start from: the TE's own; otherwise one of another TE in the same folder, then in the other campaign
    /// folders, Map Model ones first; null when there is none.
    /// </summary>
    public static string? TwxTemplate(CampaignWorkspace ws, string tacPath)
    {
        string own = Path.ChangeExtension(tacPath, ".twx");
        if (File.Exists(own)) return own;
        string dir = Path.GetDirectoryName(Path.GetFullPath(tacPath))!;
        var dirs = new List<string> { dir };
        foreach (var d in ws.SearchDirs()) if (!string.IsNullOrEmpty(d) && !dirs.Any(x => SameDir(x, d))) dirs.Add(d);
        foreach (var d in dirs)
        {
            if (!Directory.Exists(d)) continue;
            var ok = new List<(string Path, int Model)>();
            foreach (var f in Directory.EnumerateFiles(d, "*.twx").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                try { ok.Add((f, WeatherSettings.Read(f).Model)); } catch (Exception e) when (e is InvalidDataException or IOException) { }
            if (ok.Count > 0) return ok.OrderBy(x => x.Model == WeatherSettings.MapModel ? 0 : 1).First().Path;
        }
        return null;
    }

    private static bool SameDir(string a, string b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
}
