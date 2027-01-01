using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace DynamicIsland.Controls;

/// <summary>Blue download badge: a turning arc, a soft pulse and a bobbing arrow. Animates only while shown.</summary>
public sealed class DownloadOrb : Grid
{
    private readonly RotateTransform _spin = new() { CenterX = 12, CenterY = 12 };
    private readonly TranslateTransform _bob = new();
    private readonly Ellipse _halo;

    public DownloadOrb()
    {
        Width = Height = 24;
        _halo = new Ellipse { Fill = Solid(0x60, 0x3B, 0x82, 0xF6), RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0 };
        Children.Add(_halo);
        Children.Add(new Ellipse { Width = 22, Height = 22, Fill = Solid(0xFF, 0x12, 0x28, 0x46), Stroke = Solid(0x55, 0x3B, 0x82, 0xF6), StrokeThickness = 2 });
        var canvas = new Canvas { Width = 24, Height = 24 };
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12,2 A10,10 0 0 1 22,12"), Stroke = Solid(0xFF, 0x60, 0xA5, 0xFA), StrokeThickness = 2,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = _spin });
        canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M12,7 V15.5 M8.5,12.3 L12,15.8 L15.5,12.3"), Stroke = Solid(0xFF, 0x8C, 0xC2, 0xFF), StrokeThickness = 2.1,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round, RenderTransform = _bob });
        Children.Add(canvas);
        IsVisibleChanged += (_, _) => Run(IsVisible);
    }

    private static SolidColorBrush Solid(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static DoubleAnimation Loop(double from, double to, double seconds, bool back)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = back };
        if (back) a.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
        Timeline.SetDesiredFrameRate(a, 30); // small loops: half rate keeps the layered window cheap
        return a;
    }

    private void Run(bool on)
    {
        var scale = _halo.RenderTransform as ScaleTransform;
        if (scale is null || scale.IsFrozen) _halo.RenderTransform = scale = new ScaleTransform(1, 1);
        _spin.BeginAnimation(RotateTransform.AngleProperty, on ? Loop(0, 360, 1.3, false) : null);
        _bob.BeginAnimation(TranslateTransform.YProperty, on ? Loop(-1.6, 1.6, 0.55, true) : null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, on ? Loop(0.9, 1.22, 0.9, true) : null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, on ? Loop(0.9, 1.22, 0.9, true) : null);
        _halo.BeginAnimation(OpacityProperty, on ? Loop(0.7, 0.05, 0.9, true) : null);
    }
}
