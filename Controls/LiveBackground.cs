using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>GPU-light live panel background: rain, lava or aurora. Paused when collapsed or in economy mode.</summary>
public sealed class LiveBackground : FrameworkElement
{
    private static readonly Pen RainPenA = MakePen(Color.FromArgb(0x8A, 0x7D, 0xD3, 0xFC), 1.4);
    private static readonly Pen RainPenB = MakePen(Color.FromArgb(0x58, 0x38, 0xBD, 0xF8), 1.0);
    private static readonly Brush LavaA = MakeRadial(Color.FromArgb(0x9A, 0xFF, 0x5E, 0x3A), Color.FromArgb(0x00, 0xFF, 0x5E, 0x3A));
    private static readonly Brush LavaB = MakeRadial(Color.FromArgb(0x88, 0xFF, 0x9F, 0x0A), Color.FromArgb(0x00, 0xFF, 0x9F, 0x0A));
    private static readonly Brush LavaC = MakeRadial(Color.FromArgb(0x7C, 0xEC, 0x48, 0x99), Color.FromArgb(0x00, 0xEC, 0x48, 0x99));
    private static readonly Brush AuroraA = MakeRadial(Color.FromArgb(0x94, 0x10, 0xB9, 0x81), Color.FromArgb(0x00, 0x10, 0xB9, 0x81));
    private static readonly Brush AuroraB = MakeRadial(Color.FromArgb(0x8C, 0x38, 0xBD, 0xF8), Color.FromArgb(0x00, 0x38, 0xBD, 0xF8));
    private static readonly Brush AuroraC = MakeRadial(Color.FromArgb(0x82, 0xA8, 0x55, 0xF7), Color.FromArgb(0x00, 0xA8, 0x55, 0xF7));

    private readonly struct RainDrop
    {
        public readonly double X, Y, Speed, Len;
        public readonly bool Bright;
        public RainDrop(double x, double y, double speed, double len, bool bright)
        { X = x; Y = y; Speed = speed; Len = len; Bright = bright; }
    }

    private readonly RainDrop[] _drops = new RainDrop[44];
    private double _t;

    public string Mode { get; set; } = "none";

    public LiveBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        var rnd = new Random(380);
        for (int i = 0; i < _drops.Length; i++)
            _drops[i] = new RainDrop(rnd.NextDouble(), rnd.NextDouble(), 0.30 + rnd.NextDouble() * 0.45, 16 + rnd.NextDouble() * 22, i % 3 == 0);
    }

    private static Pen MakePen(Color c, double t)
    {
        var b = new SolidColorBrush(c); b.Freeze();
        var p = new Pen(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    private static Brush MakeRadial(Color center, Color edge)
    {
        var b = new RadialGradientBrush(center, edge);
        b.Freeze();
        return b;
    }

    public void Step(double dt)
    {
        if (Mode == "none") return;
        _t += dt;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || Mode == "none") return;

        if (Mode == "rain")
        {
            for (int i = 0; i < _drops.Length; i++)
            {
                var d = _drops[i];
                double y = ((d.Y + _t * d.Speed) % 1.15 - 0.08) * h;
                double x = ((d.X - _t * d.Speed * 0.14) % 1.0 + 1.0) % 1.0 * w;
                dc.DrawLine(d.Bright ? RainPenA : RainPenB, new Point(x, y), new Point(x - d.Len * 0.18, y + d.Len));
            }
            return;
        }

        if (Mode == "lava")
        {
            DrawBlob(dc, LavaA, w * (0.24 + 0.18 * Math.Sin(_t * 0.42)), h * (0.72 + 0.16 * Math.Cos(_t * 0.35)), w * 0.44, h * 0.46);
            DrawBlob(dc, LavaB, w * (0.76 + 0.14 * Math.Cos(_t * 0.31)), h * (0.48 + 0.20 * Math.Sin(_t * 0.48)), w * 0.40, h * 0.42);
            DrawBlob(dc, LavaC, w * (0.48 + 0.20 * Math.Sin(_t * 0.25 + 1.4)), h * (0.26 + 0.14 * Math.Cos(_t * 0.39)), w * 0.38, h * 0.38);
            return;
        }

        if (Mode == "aurora")
        {
            DrawBlob(dc, AuroraA, w * (0.20 + 0.18 * Math.Sin(_t * 0.34)), h * (0.24 + 0.10 * Math.Cos(_t * 0.50)), w * 0.52, h * 0.38);
            DrawBlob(dc, AuroraB, w * (0.62 + 0.16 * Math.Cos(_t * 0.28)), h * (0.56 + 0.12 * Math.Sin(_t * 0.42)), w * 0.52, h * 0.40);
            DrawBlob(dc, AuroraC, w * (0.82 + 0.12 * Math.Sin(_t * 0.22 + 2.0)), h * (0.30 + 0.10 * Math.Cos(_t * 0.36)), w * 0.46, h * 0.36);
        }
    }

    private static void DrawBlob(DrawingContext dc, Brush brush, double cx, double cy, double rx, double ry) =>
        dc.DrawEllipse(brush, null, new Point(cx, cy), rx, ry);
}
