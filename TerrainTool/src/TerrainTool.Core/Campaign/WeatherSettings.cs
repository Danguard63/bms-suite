using System.Buffers.Binary;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// A TE's weather settings (.twx, 728 bytes, version 8). Only what the weather editor needs is read; everything else is kept
/// byte for byte: the weather model (3 = Map Model: BMS uses the TE's .fmap), the map flag next to it, and the temperature
/// and pressure of each weather type (Sunny, Fair, Poor, Inclement) that BMS puts in a TE's map.
/// </summary>
public sealed class WeatherSettings
{
    public const int Size = 728;
    private const int OModel = 0xD4, OMapFlag = 0xF8, OTemp = 0x2B8, OPress = 0x2C8;
    public const int MapModel = 3;

    public byte[] Raw { get; private init; } = Array.Empty<byte>();
    public int Version => BinaryPrimitives.ReadInt32LittleEndian(Raw);
    public int Model => BinaryPrimitives.ReadInt32LittleEndian(Raw.AsSpan(OModel));
    public int MapFlag => BinaryPrimitives.ReadInt32LittleEndian(Raw.AsSpan(OMapFlag));
    /// <summary>°C, index 0..3 = Sunny, Fair, Poor, Inclement.</summary>
    public int[] TypeTemperature => Ints(OTemp);
    /// <summary>hPa, index 0..3 = Sunny, Fair, Poor, Inclement.</summary>
    public int[] TypePressure => Ints(OPress);

    private int[] Ints(int o) => Enumerable.Range(0, 4).Select(i => BinaryPrimitives.ReadInt32LittleEndian(Raw.AsSpan(o + i * 4))).ToArray();

    public static WeatherSettings Read(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length != Size) throw new InvalidDataException($"{Path.GetFileName(path)}: {b.Length} bytes, a BMS 4.38 weather settings file has {Size}");
        int v = BinaryPrimitives.ReadInt32LittleEndian(b);
        if (v != 8) throw new InvalidDataException($"{Path.GetFileName(path)}: weather settings version {v}, BMS 4.38 reads version 8");
        return new WeatherSettings { Raw = b };
    }

    public static string ModelName(int model) => model switch
    {
        1 => "Probabilistic",
        2 => "Deterministic",
        3 => "Map Model",
        _ => "model " + model,
    };

    /// <summary>A copy set to Map Model with the given map flag; every other byte unchanged.</summary>
    public WeatherSettings WithMapModel(int mapFlag)
    {
        var b = (byte[])Raw.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(OModel), MapModel);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(OMapFlag), mapFlag);
        return new WeatherSettings { Raw = b };
    }

    public void Write(string path)
    {
        string tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Raw);
        File.Move(tmp, path, true);
    }
}
