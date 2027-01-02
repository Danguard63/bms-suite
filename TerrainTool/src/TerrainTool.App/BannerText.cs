using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TerrainTool.App;

/// <summary>Text drawn for the theater's banner (TheaterArtJob.TextMask): one line, centred, as large as it fits.</summary>
internal static class BannerText
{
    public static bool[] Mask(string text, int w, int h)
    {
        // the jobs run on other threads
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) return d.Invoke(() => Mask(text, w, h));
        var face = new Typeface(new FontFamily("Bahnschrift, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        FormattedText Make(double size) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White, 1.0);
        double size = h * 0.55;
        while (size > 6 && Make(size).Width > w - 8) size -= 0.5;
        var ft = Make(size);
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        var mask = new bool[w * h];
        for (int i = 0; i < mask.Length; i++) mask[i] = px[4 * i + 3] > 110;
        return mask;
    }
}
