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
}
