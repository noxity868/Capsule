using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>Subtle snow or rain particles in the collapsed pill matching the real current weather.</summary>
public sealed class WeatherParticles : FrameworkElement
{
    private static readonly Brush SnowBrush = MakeBrush(Color.FromArgb(0xB8, 0xE8, 0xF4, 0xFF));
    private static readonly Pen RainPen = MakePen(Color.FromArgb(0x88, 0x7D, 0xD3, 0xFC), 1.0);

    private readonly double[] _x = new double[16];
    private readonly double[] _y = new double[16];
    private readonly double[] _sp = new double[16];
    private readonly double[] _sz = new double[16];
    private double _t;

    /// <summary>"none", "snow" or "rain".</summary>
    public string Kind { get; set; } = "none";

    public WeatherParticles()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        var rnd = new Random(71);
        for (int i = 0; i < _x.Length; i++)
        {
            _x[i] = rnd.NextDouble();
            _y[i] = rnd.NextDouble();
            _sp[i] = 0.22 + rnd.NextDouble() * 0.35;
            _sz[i] = 1.1 + rnd.NextDouble() * 1.1;
        }
    }

    private static Brush MakeBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen MakePen(Color c, double t)
    {
        var b = new SolidColorBrush(c); b.Freeze();
        var p = new Pen(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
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

        if (Kind == "snow")
        {
            for (int i = 0; i < _x.Length; i++)
            {
                double y = ((_y[i] + _t * _sp[i] * 0.6) % 1.1 - 0.05) * h;
                double drift = Math.Sin(_t * 1.6 + i * 1.3) * 0.025;
                double x = ((_x[i] + drift) % 1.0 + 1.0) % 1.0 * w;
                dc.DrawEllipse(SnowBrush, null, new Point(x, y), _sz[i], _sz[i]);
            }
            return;
        }

        if (Kind == "rain")
        {
            for (int i = 0; i < _x.Length; i++)
            {
                double y = ((_y[i] + _t * _sp[i] * 2.2) % 1.2 - 0.1) * h;
                double x = ((_x[i] - _t * _sp[i] * 0.25) % 1.0 + 1.0) % 1.0 * w;
                dc.DrawLine(RainPen, new Point(x, y), new Point(x - 1.5, y + 6.5));
            }
        }
    }
}
