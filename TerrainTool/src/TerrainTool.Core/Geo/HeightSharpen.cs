namespace TerrainTool.Core.Geo;

/// <summary>
/// Sharpens a heightmap made by averaging a finer DEM onto a coarser theater grid (e.g. 30 m Copernicus onto
/// 62 m pixels of a 2048 km theater): averaging flattens ridges and fills valleys, an unsharp mask gives part
/// of that relief back. Each result is kept between the lowest and highest of its 3x3 neighbours, so it makes
/// no new spikes or pits; pixels at exactly 0 m (sea) are left at 0.
/// Measured on Copernicus GLO-30 tiles against the full-resolution heights: about 30% less height error than
/// the plain average at 62 m pixels, about 25% less at 125 m.
/// </summary>
public static class HeightSharpen
{
    /// <summary>Blur of the unsharp mask, in theater pixels.</summary>
    public const double Sigma = 0.7;
    /// <summary>How much of the difference from the blur is added back.</summary>
    public const double Amount = 0.8;
    /// <summary>Rows needed above and below a strip for the same result as the whole image.</summary>
    public const int Halo = 3;

    private static readonly float[] Kernel = MakeKernel();

    private static float[] MakeKernel()
    {
        var w = new float[2 * Halo + 1];
        double sum = 0;
        for (int i = -Halo; i <= Halo; i++) sum += w[i + Halo] = (float)Math.Exp(-i * i / (2 * Sigma * Sigma));
        for (int i = 0; i < w.Length; i++) w[i] = (float)(w[i] / sum);
        return w;
    }

    /// <summary>Worth using only when a theater pixel covers clearly more than a DEM pixel (default 30 m).</summary>
    public static bool Worthwhile(double theaterPixelM, double demPixelM = 30) => theaterPixelM >= 1.5 * demPixelM;

    /// <summary>
    /// Sharpens rows [y0, y1) of <paramref name="src"/> (<paramref name="w"/> x <paramref name="h"/>, row-major).
    /// Rows outside src repeat its first and last row, columns repeat its first and last column: give a strip
    /// <see cref="Halo"/> rows above and below (where the image has them) for the same result as the whole image.
    /// </summary>
    public static float[] Apply(float[] src, int w, int h, int y0, int y1)
    {
        if (src.Length < (long)w * h) throw new ArgumentException("src is smaller than w x h");
        if (y0 < 0 || y1 > h || y0 > y1) throw new ArgumentOutOfRangeException(nameof(y0));
        // vertical blur of the rows the horizontal pass needs, then horizontal blur row by row
        int rows = y1 - y0;
        var res = new float[rows * w];
        var vb = new float[w];
        for (int y = y0; y < y1; y++)
        {
            Array.Clear(vb);
            for (int i = -Halo; i <= Halo; i++)
            {
                int yy = Math.Clamp(y + i, 0, h - 1);
                float k = Kernel[i + Halo];
                int off = yy * w;
                for (int x = 0; x < w; x++) vb[x] += k * src[off + x];
            }
            int ro = (y - y0) * w, so = y * w;
            int ya = Math.Max(0, y - 1), yb = Math.Min(h - 1, y + 1);
            for (int x = 0; x < w; x++)
            {
                float blur = 0;
                for (int i = -Halo; i <= Halo; i++) blur += Kernel[i + Halo] * vb[Math.Clamp(x + i, 0, w - 1)];
                float v = src[so + x];
                if (v == 0) { res[ro + x] = 0; continue; }   // sea (exactly 0 m in Copernicus) stays at sea level
                float lo = v, hi = v;
                int xa = Math.Max(0, x - 1), xb = Math.Min(w - 1, x + 1);
                for (int yy = ya; yy <= yb; yy++)
                    for (int xx = xa; xx <= xb; xx++) { float n = src[yy * w + xx]; if (n < lo) lo = n; else if (n > hi) hi = n; }
                float s = v + (float)Amount * (v - blur);
                res[ro + x] = s < lo ? lo : s > hi ? hi : s;
            }
        }
        return res;
    }
}
