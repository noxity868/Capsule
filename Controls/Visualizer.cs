using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>Audio-reactive edge visualizer: grass, wave, bars, pulse or none, with bass punch.</summary>
public sealed class Visualizer : FrameworkElement
{
    private static readonly Brush Grass = Make(Color.FromRgb(0x2E, 0xE6, 0x7A), Color.FromRgb(0x0B, 0x5E, 0x35));
    private static readonly Brush Blue = Make(Color.FromRgb(0x4C, 0x8D, 0xFF), Color.FromRgb(0x10, 0x2F, 0x6E));
    private static readonly Brush Cyan = Make(Color.FromRgb(0x38, 0xBD, 0xF8), Color.FromRgb(0x1D, 0x4E, 0xD8));
    private static readonly Brush Violet = Make(Color.FromRgb(0xC0, 0x84, 0xFC), Color.FromRgb(0x4C, 0x1D, 0x95));
    private static readonly Brush PeakCap = Freeze(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));

    private double _phase, _level, _prevLevel, _bass;
    private readonly StreamGeometry _waveA = new(), _waveB = new();
    private readonly List<StreamGeometry> _blades = new();
    private readonly double[] _peaks = new double[48];
    private readonly RectangleGeometry _clip = new();

    public string Mode { get; set; } = "grass";

    public Visualizer() { ClipToBounds = true; }

    private static Brush Make(Color top, Color bottom)
    {
        var b = new LinearGradientBrush(top, bottom, 90);
        b.Freeze();
        return b;
    }

    private static Brush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    /// <summary>Advances one frame. Returns false once everything has settled.</summary>
    public bool Step(double level)
    {
        double rise = Math.Max(0, level - _prevLevel);
        _prevLevel = level;
        // Fast-attack bass envelope driven by level transients + strong energy
        double targetBass = Math.Clamp(rise * 3.4 + Math.Max(0, level - 0.35) * 0.9, 0, 1);
        _bass = targetBass > _bass ? _bass * 0.35 + targetBass * 0.65 : _bass * 0.84;
        if (_bass < 0.005) _bass = 0;

        _level += (level - _level) * (level > _level ? 0.38 : 0.14);
        if (level <= 0.001 && _level < 0.01) _level = 0;
        _phase += 0.045 + _level * 0.10 + _bass * 0.06;
        InvalidateVisual();
        return _level > 0.01 || _bass > 0.01;
    }

    public void Rest()
    {
        _level = 0;
        _prevLevel = 0;
        _bass = 0;
        Array.Clear(_peaks, 0, _peaks.Length);
        InvalidateVisual();
    }

    private static double ClampY(double y, double h) => double.IsFinite(y) ? Math.Clamp(y, 0, h) : h;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0 || Mode == "none") return;
        _clip.Rect = new Rect(0, 0, w, h);
        dc.PushClip(_clip);
        switch (Mode)
        {
            case "wave":
                DrawWave(dc, _waveA, w, h, 0);
                DrawWave(dc, _waveB, w, h, 1);
                break;
            case "bars":
                DrawBars(dc, w, h);
                break;
            case "pulse":
                DrawPulse(dc, w, h);
                break;
            default:
                DrawGrass(dc, w, h);
                break;
        }
        dc.Pop();
    }

    private void DrawGrass(DrawingContext dc, double w, double h)
    {
        int i = 0;
        foreach (var g in _blades) g.Clear();
        double energy = Math.Min(1.0, _level + _bass * 0.45);
        for (double x = 2; x < w; x += 4.5, i++)
        {
            if (i == _blades.Count) _blades.Add(new StreamGeometry());
            double seed = Math.Abs(Math.Sin(i * 12.9898) * 43758.5453) % 1;
            double height = h * (0.18 + 0.22 * seed + energy * 0.65 * (0.4 + 0.6 * Math.Abs(Math.Sin(_phase * 1.3 + i * 0.7))));
            height = Math.Clamp(height, 0, h);
            double sway = Math.Sin(_phase * 0.6 + i * 0.35) * (1.5 + 3.2 * energy);
            var g = _blades[i];
            using (var c = g.Open())
            {
                c.BeginFigure(new Point(x - 1.5, h), true, true);
                c.QuadraticBezierTo(new Point(x - 0.5, ClampY(h - height * 0.6, h)), new Point(x + sway, ClampY(h - height, h)), false, false);
                c.QuadraticBezierTo(new Point(x + 0.8, ClampY(h - height * 0.5, h)), new Point(x + 1.5, h), false, false);
            }
            dc.PushOpacity(0.55 + 0.4 * seed);
            dc.DrawGeometry(i % 5 == 2 ? Blue : Grass, null, g);
            dc.Pop();
        }
    }

    private void DrawWave(DrawingContext dc, StreamGeometry g, double w, double h, int layer)
    {
        g.Clear();
        double energy = Math.Min(1.0, _level + _bass * (layer == 0 ? 0.5 : 0.3));
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, h), true, true);
            for (double x = 0; x <= w + 5; x += 5)
            {
                double y = h - (h * (0.16 + 0.65 * energy)) * (0.55 + 0.45 * Math.Sin(x / (26.0 + layer * 17) + _phase * (layer == 0 ? 1.05 : -0.75)));
                c.LineTo(new Point(x, ClampY(y, h)), true, true);
            }
            c.LineTo(new Point(w, h), false, false);
        }
        dc.PushOpacity(layer == 0 ? 0.60 : 0.38);
        dc.DrawGeometry(layer == 0 ? Cyan : Grass, null, g);
        dc.Pop();
    }

    private void DrawBars(DrawingContext dc, double w, double h)
    {
        int count = Math.Clamp((int)(w / 10), 12, _peaks.Length);
        double step = w / count;
        double barW = Math.Max(3, step - 3);
        double mid = (count - 1) / 2.0;
        for (int i = 0; i < count; i++)
        {
            double dist = 1.0 - Math.Abs(i - mid) / Math.Max(1.0, mid + 1);
            double band = 0.35 + 0.65 * Math.Abs(Math.Sin(_phase * (1.1 + (i % 5) * 0.19) + i * 0.72));
            double bassBoost = _bass * (0.55 * dist + 0.25);
            double target = Math.Clamp(h * (0.12 + (_level * 0.75 * band + bassBoost)), 1.5, h);
            _peaks[i] = target > _peaks[i] ? target : Math.Max(target, _peaks[i] - 0.55);
            double x = i * step + (step - barW) / 2.0;
            var brush = i % 3 == 0 ? Violet : i % 2 == 0 ? Cyan : Grass;
            dc.DrawRoundedRectangle(brush, null, new Rect(x, ClampY(h - target, h), barW, target), 1.5, 1.5);
            if (_peaks[i] > target + 1.2)
                dc.DrawRectangle(PeakCap, null, new Rect(x, ClampY(h - _peaks[i], h), barW, 1.3));
        }
    }

    private void DrawPulse(DrawingContext dc, double w, double h)
    {
        double cx = w / 2.0;
        double energy = Math.Min(1.0, _level * 0.85 + _bass * 0.75);
        double span = Math.Max(w * 0.18, w * (0.25 + 0.75 * energy));
        double barH = Math.Clamp(h * (0.25 + 0.72 * energy), 2, h);

        dc.PushOpacity(0.35 + 0.45 * energy);
        dc.DrawRoundedRectangle(Violet, null, new Rect(cx - span / 2.0, ClampY(h - barH * 0.65, h), span, barH * 0.65), 3, 3);
        dc.Pop();

        double inner = span * (0.55 + 0.25 * Math.Abs(Math.Sin(_phase * 1.4)));
        dc.PushOpacity(0.75);
        dc.DrawRoundedRectangle(Cyan, null, new Rect(cx - inner / 2.0, ClampY(h - barH, h), inner, barH), 3, 3);
        dc.Pop();
    }
}
