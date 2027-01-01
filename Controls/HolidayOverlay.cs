using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>Holiday effects: vector fireworks on New Year & local birthday, plus optional seasonal extras. Paused in economy mode & games.</summary>
public sealed class HolidayOverlay : FrameworkElement
{
    private static readonly Brush SnowA = Freeze(new SolidColorBrush(Color.FromArgb(0x95, 0xE0, 0xF2, 0xFE)));
    private static readonly Brush SnowB = Freeze(new SolidColorBrush(Color.FromArgb(0x60, 0xBA, 0xE6, 0xFD)));
    private static readonly Brush GoldSpark = Freeze(new SolidColorBrush(Color.FromArgb(0xCC, 0xFB, 0xBF, 0x24)));
    private static readonly Brush RoseHeart = Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0xFB, 0x71, 0x85)));
    private static readonly Brush Blossom = Freeze(new SolidColorBrush(Color.FromArgb(0x88, 0xF9, 0xA8, 0xD4)));
    private static readonly Brush HalloweenA = Freeze(new SolidColorBrush(Color.FromArgb(0x85, 0xFB, 0x92, 0x3C)));
    private static readonly Brush HalloweenB = Freeze(new SolidColorBrush(Color.FromArgb(0x70, 0xA8, 0x55, 0xF7)));

    private static readonly Color[] BurstColors =
    {
        Color.FromRgb(0xFB, 0xBF, 0x24), // gold
        Color.FromRgb(0x38, 0xBD, 0xF8), // cyan
        Color.FromRgb(0xFB, 0x71, 0x85), // rose
        Color.FromRgb(0x34, 0xD3, 0x99), // emerald
        Color.FromRgb(0xC0, 0x84, 0xFC), // violet
    };

    private readonly (double X, double Y, double Spd, double Size, double Phase)[] _items = new (double, double, double, double, double)[18];
    private readonly (double Cx, double Cy, double Period, double Offset, int ColorIdx)[] _bursts =
    {
        (0.20, 0.28, 2.6, 0.0, 0),
        (0.78, 0.24, 3.1, 0.9, 1),
        (0.50, 0.34, 2.9, 1.7, 2),
        (0.32, 0.56, 3.4, 2.3, 3),
        (0.70, 0.52, 2.8, 0.4, 4),
    };
    private double _t;

    public string Kind { get; set; } = "none";

    public HolidayOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        var rnd = new Random(2027);
        for (int i = 0; i < _items.Length; i++)
            _items[i] = (rnd.NextDouble(), rnd.NextDouble(), 0.08 + rnd.NextDouble() * 0.14, 1.8 + rnd.NextDouble() * 2.4, rnd.NextDouble() * 6.28);
    }

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }

    public static bool IsBirthdayMatch(DateTime dt, string? birthdayDdMm)
    {
        if (string.IsNullOrWhiteSpace(birthdayDdMm)) return false;
        var parts = birthdayDdMm.Trim().Split('.', '-', '/');
        if (parts.Length < 2) return false;
        return int.TryParse(parts[0], out int d) && int.TryParse(parts[1], out int m) && dt.Day == d && dt.Month == m;
    }

    public static string DetectForDate(DateTime dt, string? birthdayDdMm, bool extrasEnabled)
    {
        // Fireworks on user's local birthday or New Year peak (Dec 31 – Jan 3)
        if (IsBirthdayMatch(dt, birthdayDdMm)) return "fireworks";
        int m = dt.Month, d = dt.Day;
        if ((m == 12 && d == 31) || (m == 1 && d <= 3)) return "fireworks";
        if ((m == 12 && d >= 20) || (m == 1 && d <= 14)) return "newyear";
        if (!extrasEnabled) return "none";
        if (m == 2 && d is >= 13 and <= 15) return "valentine";
        if (m == 3 && d is >= 20 and <= 22) return "spring";
        if ((m == 10 && d >= 30) || (m == 11 && d == 1)) return "halloween";
        return "none";
    }

    public void Step(double dt)
    {
        if (Kind == "none") return;
        _t += dt;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || Kind == "none") return;

        if (Kind == "fireworks")
        {
            double maxR = Math.Min(w, h) * (h < 60 ? 0.42 : 0.17);
            for (int b = 0; b < _bursts.Length; b++)
            {
                var bs = _bursts[b];
                double phase = ((_t + bs.Offset) % bs.Period) / bs.Period; // 0..1
                if (phase > 0.78) continue;
                double p = phase / 0.78;
                double ease = 1.0 - Math.Pow(1.0 - p, 2.2);
                byte alpha = (byte)Math.Clamp((1.0 - p) * 215, 0, 215);
                var c = BurstColors[bs.ColorIdx];
                var brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
                double cx = bs.Cx * w, cy = (h < 60 ? 0.5 : bs.Cy) * h;
                int rays = h < 60 ? 8 : 12;
                double r = maxR * ease;
                double sz = (1.0 - p * 0.55) * (h < 60 ? 1.8 : 2.6);
                for (int i = 0; i < rays; i++)
                {
                    double ang = i * (Math.PI * 2.0 / rays) + b * 0.3;
                    double sx = cx + Math.Cos(ang) * r;
                    double sy = cy + Math.Sin(ang) * r + p * p * (h < 60 ? 3 : 10);
                    dc.DrawEllipse(brush, null, new Point(sx, sy), sz, sz);
                }
            }
            return;
        }

        for (int i = 0; i < _items.Length; i++)
        {
            var it = _items[i];
            double y = ((it.Y + _t * it.Spd) % 1.12 - 0.06) * h;
            double x = it.X * w + Math.Sin(_t * 1.1 + it.Phase) * 8.0;

            if (Kind == "newyear")
                dc.DrawEllipse(i % 4 == 0 ? GoldSpark : (i % 2 == 0 ? SnowA : SnowB), null, new Point(x, y), it.Size * 0.65, it.Size * 0.65);
            else if (Kind == "valentine")
            {
                dc.DrawEllipse(RoseHeart, null, new Point(x - 1.3, y), it.Size * 0.55, it.Size * 0.55);
                dc.DrawEllipse(RoseHeart, null, new Point(x + 1.3, y), it.Size * 0.55, it.Size * 0.55);
            }
            else if (Kind == "spring")
                dc.DrawEllipse(Blossom, null, new Point(x, y), it.Size * 0.85, it.Size * 0.45);
            else if (Kind == "halloween")
                dc.DrawEllipse(i % 2 == 0 ? HalloweenA : HalloweenB, null, new Point(x, y), it.Size * 0.8, it.Size * 0.8);
        }
    }
}
