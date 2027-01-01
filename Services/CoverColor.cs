using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland.Services;

/// <summary>
/// v3.7.0: Extracts a tasteful, readable accent color from album art.
/// Clamps HSL saturation and lightness so dark/light/neon covers always produce crisp, non-garish contrast.
/// </summary>
internal static class CoverColor
{
    public static Color? Extract(ImageSource? source)
    {
        if (source is not BitmapSource bmp) return null;
        try
        {
            var formatted = bmp.Format == PixelFormats.Bgra32 ? bmp : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
            int w = formatted.PixelWidth, h = formatted.PixelHeight;
            if (w <= 0 || h <= 0) return null;

            int stride = w * 4;
            var pixels = new byte[stride * h];
            formatted.CopyPixels(pixels, stride, 0);

            int stepX = Math.Max(1, w / 24);
            int stepY = Math.Max(1, h / 24);

            // Bucket hues into 24 bins (15° each), weighted by vibrancy & mid-tone presence.
            var binWeight = new double[24];
            var binR = new double[24];
            var binG = new double[24];
            var binB = new double[24];

            for (int y = 0; y < h; y += stepY)
            {
                int row = y * stride;
                for (int x = 0; x < w; x += stepX)
                {
                    int idx = row + x * 4;
                    if (pixels[idx + 3] < 128) continue;
                    byte b = pixels[idx], g = pixels[idx + 1], r = pixels[idx + 2];
                    RgbToHsl(r, g, b, out double hue, out double sat, out double lit);
                    if (lit < 0.14 || lit > 0.88 || sat < 0.16) continue;
                    double weight = sat * sat * (1.0 - Math.Abs(lit - 0.5) * 1.4);
                    if (weight <= 0.01) continue;
                    int bin = Math.Clamp((int)(hue / 15.0) % 24, 0, 23);
                    binWeight[bin] += weight;
                    binR[bin] += r * weight;
                    binG[bin] += g * weight;
                    binB[bin] += b * weight;
                }
            }

            int best = -1;
            double maxW = 0;
            for (int i = 0; i < 24; i++)
                if (binWeight[i] > maxW) { maxW = binWeight[i]; best = i; }

            if (best < 0 || maxW < 0.1) return null;
            byte avgR = (byte)Math.Clamp(binR[best] / maxW, 0, 255);
            byte avgG = (byte)Math.Clamp(binG[best] / maxW, 0, 255);
            byte avgB = (byte)Math.Clamp(binB[best] / maxW, 0, 255);

            // Clamp HSL for guaranteed dark-mode readability and tasteful (non-garish) vibrancy.
            RgbToHsl(avgR, avgG, avgB, out double bh, out double bs, out double bl);
            bs = Math.Clamp(bs, 0.42, 0.74);
            bl = Math.Clamp(bl, 0.55, 0.66);
            return HslToRgb(bh, bs, bl);
        }
        catch { return null; }
    }

    private static void RgbToHsl(byte r, byte g, byte b, out double h, out double s, out double l)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        l = (max + min) / 2.0;
        double d = max - min;
        if (d < 1e-6) { h = 0; s = 0; return; }
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == rd) h = ((gd - bd) / d + (gd < bd ? 6 : 0)) * 60.0;
        else if (max == gd) h = ((bd - rd) / d + 2) * 60.0;
        else h = ((rd - gd) / d + 4) * 60.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = l - c / 2;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
