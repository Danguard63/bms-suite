using System.Buffers.Binary;

namespace TerrainTool.Core.Campaign;

/// <summary>
/// A decoded GRIB2 field on a regular latitude/longitude grid. Values are row-major from (Lat1, Lon1): row j is latitude
/// Lat1 + j * DLat (DLat is negative when rows run north to south, as in GFS), column i is longitude Lon1 + i * DLon.
/// Missing points are NaN.
/// </summary>
public sealed class GribField
{
    public string Key { get; init; } = "";
    public int Nx { get; init; }
    public int Ny { get; init; }
    public double Lat1 { get; init; }
    public double Lon1 { get; init; }
    public double DLat { get; init; }
    public double DLon { get; init; }
    public float[] Values { get; init; } = Array.Empty<float>();

    /// <summary>True when the columns go all the way round the Earth (the last one is next to the first).</summary>
    public bool Global => Math.Abs(Nx * DLon - 360) < DLon * 0.5;

    /// <summary>Bilinear value at a point; longitude in any range (wrapped to the grid). NaN outside the grid or next to a missing point.</summary>
    public double At(double lat, double lon)
    {
        double fy = (lat - Lat1) / DLat;
        double dx = lon - Lon1;
        dx = ((dx % 360) + 360) % 360;
        double fx = dx / DLon;
        if (fy < -1e-9 || fy > Ny - 1 + 1e-9) return double.NaN;
        int y0 = Math.Clamp((int)Math.Floor(fy), 0, Ny - 1), y1 = Math.Min(y0 + 1, Ny - 1);
        int x0 = (int)Math.Floor(fx), x1 = x0 + 1;
        if (Global) { x0 %= Nx; x1 %= Nx; }
        else if (x0 > Nx - 1 + 1e-9 || x0 < 0) return double.NaN;
        else { x0 = Math.Min(x0, Nx - 1); x1 = Math.Min(x1, Nx - 1); }
        double ty = fy - Math.Floor(fy), tx = fx - Math.Floor(fx);
        double v00 = Values[y0 * Nx + x0], v01 = Values[y0 * Nx + x1], v10 = Values[y1 * Nx + x0], v11 = Values[y1 * Nx + x1];
        return (v00 * (1 - tx) + v01 * tx) * (1 - ty) + (v10 * (1 - tx) + v11 * tx) * ty;
    }
}

/// <summary>
/// Reads one GRIB2 message, only what NOAA GFS 0.25°/1° files use: grid template 3.0 (regular latitude/longitude) and data
/// template 5.3 (complex packing with spatial differencing, WMO FM 92 GRIB edition 2), with or without a bitmap.
/// Anything else is a NotSupportedException naming the template.
/// </summary>
public static class Grib2
{
    public static GribField Read(ReadOnlySpan<byte> m, string key)
    {
        if (m.Length < 20 || m[0] != 'G' || m[1] != 'R' || m[2] != 'I' || m[3] != 'B') throw new InvalidDataException(key + ": not a GRIB message");
        if (m[7] != 2) throw new NotSupportedException($"{key}: GRIB edition {m[7]} is not supported");
        int o = 16;
        int nx = 0, ny = 0; double lat1 = 0, lon1 = 0, dlat = 0, dlon = 0;
        ReadOnlySpan<byte> s5 = default, s6 = default, s7 = default;
        bool grid = false;
        while (o + 4 <= m.Length)
        {
            if (m[o] == '7' && m[o + 1] == '7' && m[o + 2] == '7' && m[o + 3] == '7') break;
            int len = (int)BinaryPrimitives.ReadUInt32BigEndian(m[o..]);
            if (len < 5 || o + len > m.Length) throw new InvalidDataException(key + ": truncated GRIB message");
            var s = m.Slice(o, len);
            switch (s[4])
            {
                case 3:
                    int gt = BinaryPrimitives.ReadUInt16BigEndian(s[12..]);
                    if (gt != 0) throw new NotSupportedException($"{key}: GRIB2 grid template {gt} is not supported");
                    nx = (int)U32(s, 30); ny = (int)U32(s, 34);
                    lat1 = S32(s, 46) / 1e6; lon1 = S32(s, 50) / 1e6;
                    double lat2 = S32(s, 55) / 1e6, lon2 = S32(s, 59) / 1e6;
                    double di = U32(s, 63) / 1e6, dj = U32(s, 67) / 1e6;
                    int scan = s[71];
                    if ((scan & 0x20) != 0) throw new NotSupportedException($"{key}: GRIB2 scanning mode {scan} (column-major) is not supported");
                    dlat = lat2 >= lat1 ? dj : -dj;
                    dlon = (scan & 0x80) != 0 ? -di : di;
                    if (dlon < 0) throw new NotSupportedException($"{key}: GRIB2 scanning mode {scan} (west-going rows) is not supported");
                    grid = true;
                    break;
                case 5: s5 = s; break;
                case 6: s6 = s; break;
                case 7: s7 = s; break;
            }
            o += len;
        }
        if (!grid || s5.IsEmpty || s7.IsEmpty) throw new InvalidDataException(key + ": GRIB message without grid or data");
        int drt = BinaryPrimitives.ReadUInt16BigEndian(s5[9..]);
        if (drt != 3) throw new NotSupportedException($"{key}: GRIB2 data representation template {drt} is not supported");
        int npts = nx * ny;
        int ndata = (int)U32(s5, 5);
        double[] packed = UnpackComplex(s5, s7[5..], ndata, key, out var missing);

        var values = new float[npts];
        bool bitmap = !s6.IsEmpty && s6[5] == 0;
        if (!s6.IsEmpty && s6[5] != 0 && s6[5] != 255) throw new NotSupportedException($"{key}: GRIB2 bitmap indicator {s6[5]} is not supported");
        if (bitmap && s6.Length < 6 + (npts + 7) / 8) throw new InvalidDataException($"{key}: GRIB2 bitmap is shorter than the grid");
        int k = 0;
        for (int p = 0; p < npts; p++)
        {
            bool present = !bitmap || ((s6[6 + (p >> 3)] >> (7 - (p & 7))) & 1) != 0;
            if (!present) { values[p] = float.NaN; continue; }
            values[p] = k < packed.Length && !missing[k] ? (float)packed[k] : float.NaN;
            k++;
        }
        return new GribField { Key = key, Nx = nx, Ny = ny, Lat1 = lat1, Lon1 = lon1, DLat = dlat, DLon = dlon, Values = values };
    }

    /// <summary>Template 5.3: groups of packed differences, then spatial differencing of order 1 or 2 undone.</summary>
    static double[] UnpackComplex(ReadOnlySpan<byte> s5, ReadOnlySpan<byte> data, int n, string key, out bool[] missing)
    {
        float r = BitConverter.Int32BitsToSingle((int)U32(s5, 11));
        int e = SM16(s5, 15), d = SM16(s5, 17);
        int nbits = s5[19];
        int missMgmt = s5[22];
        int ng = (int)U32(s5, 31);
        int refWidth = s5[35], bitsWidth = s5[36];
        long refLen = U32(s5, 37); int lenInc = s5[41];
        long lastLen = U32(s5, 42); int bitsLen = s5[46];
        int order = s5[47], extra = s5[48];
        double scale2 = Math.Pow(2, e), scale10 = Math.Pow(10, -d);
        missing = new bool[n];
        var result = new double[n];
        if (missMgmt > 2) throw new NotSupportedException($"{key}: GRIB2 missing value management {missMgmt} is not supported");
        if (nbits == 0 || ng == 0)
        {
            Array.Fill(result, r * scale10);
            return result;
        }
        if (order is not (0 or 1 or 2)) throw new NotSupportedException($"{key}: GRIB2 spatial differencing order {order} is not supported");
        var br = new BitReader(data);
        long[] first = new long[order]; long minsd = 0;
        if (order > 0)
        {
            for (int i = 0; i < order; i++) first[i] = br.SignMagnitude(extra * 8);
            minsd = br.SignMagnitude(extra * 8);
        }
        var gref = new long[ng]; for (int g = 0; g < ng; g++) gref[g] = br.Bits(nbits); br.Align();
        var gwid = new int[ng]; for (int g = 0; g < ng; g++) gwid[g] = refWidth + (int)br.Bits(bitsWidth); br.Align();
        var glen = new long[ng]; for (int g = 0; g < ng; g++) glen[g] = refLen + br.Bits(bitsLen) * lenInc; br.Align();
        glen[ng - 1] = lastLen;
        var x = new long[n];
        int idx = 0;
        for (int g = 0; g < ng && idx < n; g++)
        {
            int w = gwid[g];
            long allOnesRef = (1L << nbits) - 1, allOnes = w > 0 ? (1L << w) - 1 : 0;
            for (long j = 0; j < glen[g] && idx < n; j++, idx++)
            {
                if (w == 0)
                {
                    x[idx] = gref[g];
                    if (missMgmt >= 1 && gref[g] == allOnesRef) missing[idx] = true;
                    if (missMgmt == 2 && gref[g] == allOnesRef - 1) missing[idx] = true;
                }
                else
                {
                    long v = br.Bits(w);
                    if (missMgmt >= 1 && v == allOnes) missing[idx] = true;
                    else if (missMgmt == 2 && v == allOnes - 1) missing[idx] = true;
                    x[idx] = gref[g] + v;
                }
            }
        }
        if (idx < n) throw new InvalidDataException($"{key}: GRIB2 groups hold {idx} values, {n} expected");
        // undo spatial differencing over the non-missing values, in order
        var present = new List<int>(n);
        for (int i = 0; i < n; i++) if (!missing[i]) present.Add(i);
        if (order == 1)
        {
            long prev = 0;
            for (int k = 0; k < present.Count; k++)
            {
                int i = present[k];
                long v = k == 0 ? first[0] : x[i] + minsd + prev;
                x[i] = v; prev = v;
            }
        }
        else if (order == 2)
        {
            long p1 = 0, p2 = 0;
            for (int k = 0; k < present.Count; k++)
            {
                int i = present[k];
                long v = k == 0 ? first[0] : k == 1 ? first[1] : x[i] + minsd + 2 * p1 - p2;
                x[i] = v; p2 = p1; p1 = v;
            }
        }
        for (int i = 0; i < n; i++) result[i] = missing[i] ? double.NaN : (r + x[i] * scale2) * scale10;
        return result;
    }

    static long U32(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt32BigEndian(s[at..]);
    /// <summary>GRIB2 signed 32-bit: sign bit + magnitude.</summary>
    static long S32(ReadOnlySpan<byte> s, int at) { long v = U32(s, at); return (v & 0x80000000) != 0 ? -(v & 0x7FFFFFFF) : v; }
    static int SM16(ReadOnlySpan<byte> s, int at) { int v = BinaryPrimitives.ReadUInt16BigEndian(s[at..]); return (v & 0x8000) != 0 ? -(v & 0x7FFF) : v; }

    ref struct BitReader
    {
        readonly ReadOnlySpan<byte> _d; long _bit;
        public BitReader(ReadOnlySpan<byte> d) { _d = d; _bit = 0; }
        public long Bits(int n)
        {
            long v = 0;
            for (int i = 0; i < n; i++, _bit++)
            {
                long byteAt = _bit >> 3;
                if (byteAt >= _d.Length) throw new InvalidDataException("GRIB2 data section is shorter than its packing says");
                v = (v << 1) | (uint)((_d[(int)byteAt] >> (7 - (int)(_bit & 7))) & 1);
            }
            return v;
        }
        public long SignMagnitude(int n) { long v = Bits(n); long sign = 1L << (n - 1); return (v & sign) != 0 ? -(v & (sign - 1)) : v; }
        public void Align() => _bit = (_bit + 7) & ~7L;
    }
}
