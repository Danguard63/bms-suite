using CC = TerrainTool.Core.Campaign;

/// <summary>Tests of the real-weather import: GRIB2 reader, GFS source, mapping onto a .fmap.</summary>
static class RealWeatherTests
{
    static string DataFile(string name) => Path.Combine(AppContext.BaseDirectory, "Data", name);

    public static int Grib()
    {
        int fail = 0;
        void E(string what, bool ok) { if (!ok) fail++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} grib: {what}"); }
        var g1 = CC.Grib2.Read(File.ReadAllBytes(DataFile("gfs_1p00_prmsl_2026121600_f000.grb2")), "PRMSL:mean sea level");
        E($"1p00 grid {g1.Nx}x{g1.Ny}, Lat1 {g1.Lat1}, DLat {g1.DLat}, DLon {g1.DLon}", g1.Nx == 360 && g1.Ny == 181 && g1.Lat1 == 90 && g1.DLat == -1 && g1.DLon == 1);
        double mn = g1.Values.Min(), mx = g1.Values.Max(), mean = g1.Values.Average(v => (double)v);
        E($"1p00 PRMSL range {mn:0}..{mx:0} Pa, mean {mean:0}", mn > 90000 && mx < 110000 && mean > 100500 && mean < 101800);
        var g4 = CC.Grib2.Read(File.ReadAllBytes(DataFile("gfs_0p25_prmsl_2026121600_f000.grb2")), "PRMSL:mean sea level");
        E($"0p25 grid {g4.Nx}x{g4.Ny}", g4.Nx == 1440 && g4.Ny == 721 && g4.DLon == 0.25);
        double worst = 0;
        for (int i = 0; i < 20; i++)
        {
            double lat = -80 + i * 8, lon = (i * 37) % 360;
            worst = Math.Max(worst, Math.Abs(g4.At(lat, lon) - g1.At(lat, lon)));
        }
        E($"0p25 and 1p00 agree on 20 whole-degree points (worst {worst:0} Pa)", worst < 150);
        int differ = 0;
        for (int y = 0; y < g1.Ny; y++) for (int x = 0; x < g1.Nx; x++)
            if (Math.Abs(g1.Values[y * g1.Nx + x] - g4.Values[(y * 4) * g4.Nx + x * 4]) > 1) differ++;
        E($"0p25 and 1p00 (two separately packed messages) agree at all {g1.Values.Length} shared points ({differ} differ)", differ == 0);
        E("longitude wrap: At(10, -114) == At(10, 246)", g1.At(10, -114) == g1.At(10, 246));
        double a = g1.At(0, 359), b = g1.At(0, 0), w = g1.At(0, 359.9);
        E($"longitude wrap between 359 and 0 ({a:0} {w:0} {b:0})", w >= Math.Min(a, b) - 0.01 && w <= Math.Max(a, b) + 0.01);
        var c = CC.Grib2.Read(Message(drt: 3, nbits: 0, reference: 3.5f), "C");
        E($"constant field (0 bits) decodes to 3.5 everywhere ({c.Values.Distinct().Count()} distinct, first {c.Values[0]})", c.Values.Length == 4 * 3 && c.Values.All(v => v == 3.5f));
        string msg = "";
        try { CC.Grib2.Read(Message(drt: 40, nbits: 0, reference: 3.5f), "C"); } catch (NotSupportedException ex) { msg = ex.Message; }
        E($"unsupported template rejected ({msg})", msg.Contains("template 40"));
        return fail;
    }

    /// <summary>A minimal GRIB2 message: 4 x 3 lat/lon grid (template 3.0), data template drt, no bitmap, no data bits.</summary>
    public static byte[] Message(int drt, int nbits, float reference)
    {
        var s = new List<byte>();
        void U(long v, int n) { for (int i = n - 1; i >= 0; i--) s.Add((byte)(v >> (8 * i))); }
        void Sec(int num, byte[] body) { U(body.Length + 5, 4); s.Add((byte)num); s.AddRange(body); }
        byte[] B(Action<Action<long, int>> fill) { var l = new List<byte>(); fill((v, n) => { for (int i = n - 1; i >= 0; i--) l.Add((byte)(v >> (8 * i))); }); return l.ToArray(); }
        s.AddRange("GRIB"u8.ToArray()); U(0, 2); s.Add(0); s.Add(2); U(0, 8); // length patched below
        Sec(1, B(w => { w(7, 2); w(0, 2); w(2, 1); w(1, 1); w(1, 1); w(2026, 2); w(12, 1); w(16, 1); w(0, 1); w(0, 1); w(0, 1); w(0, 1); w(1, 1); }));
        Sec(3, B(w => {
            w(0, 1); w(12, 4); w(0, 1); w(0, 1); w(0, 2); // source, npts, optional list, interpretation, template 3.0
            w(6, 1); w(0, 1); w(0, 4); w(0, 1); w(0, 4); w(0, 1); w(0, 4);
            w(4, 4); w(3, 4); w(0, 4); w(0, 4);
            w(10_000_000, 4); w(0, 4); w(48, 1); w(8_000_000, 4); w(3_000_000, 4); w(1_000_000, 4); w(1_000_000, 4); w(0, 1);
        }));
        Sec(4, B(w => { w(0, 2); w(0, 2); w(3, 1); w(1, 1); w(2, 1); w(0, 1); w(81, 1); w(0, 2); w(0, 1); w(1, 1); w(0, 4); w(101, 1); w(0, 1); w(0, 4); w(255, 1); w(0, 1); w(0, 4); }));
        Sec(5, B(w => {
            w(12, 4); w(drt, 2); w(BitConverter.SingleToUInt32Bits(reference), 4); w(0, 2); w(0, 2); w(nbits, 1); w(0, 1);
            w(1, 1); w(0, 1); w(0, 4); w(0, 4); w(0, 4); w(0, 1); w(0, 1); w(0, 4); w(0, 1); w(0, 4); w(0, 1); w(1, 1); w(1, 1);
        }));
        Sec(6, new byte[] { 255 });
        Sec(7, Array.Empty<byte>());
        s.AddRange("7777"u8.ToArray());
        var r = s.ToArray();
        long len = r.Length; for (int i = 0; i < 8; i++) r[8 + i] = (byte)(len >> (8 * (7 - i)));
        return r;
    }
}
