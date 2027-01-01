using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>Circular progress, Value 0..1.</summary>
public sealed class Ring : FrameworkElement
{
    private static DependencyProperty Prop<T>(string name, T def) =>
        DependencyProperty.Register(name, typeof(T), typeof(Ring), new FrameworkPropertyMetadata(def, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ValueProperty = Prop("Value", 0d);
    public static readonly DependencyProperty StrokeProperty = Prop<Brush>("Stroke", Brushes.White);
    public static readonly DependencyProperty ThicknessProperty = Prop("Thickness", 4d);

    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Thickness { get => (double)GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    private static readonly Brush Track = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));

    protected override void OnRender(DrawingContext dc)
    {
        double radius = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
        if (radius <= 0) return;
        var c = new Point(ActualWidth / 2, ActualHeight / 2);
        dc.DrawEllipse(null, new Pen(Track, Thickness), c, radius, radius);
        double v = Math.Clamp(Value, 0, 1);
        if (v <= 0.001) return;
        var pen = new Pen(Stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (v >= 0.999) { dc.DrawEllipse(null, pen, c, radius, radius); return; }
        double angle = v * 2 * Math.PI - Math.PI / 2;
        var figure = new PathFigure { StartPoint = new Point(c.X, c.Y - radius) };
        figure.Segments.Add(new ArcSegment(new Point(c.X + radius * Math.Cos(angle), c.Y + radius * Math.Sin(angle)),
            new Size(radius, radius), 0, v > 0.5, SweepDirection.Clockwise, true));
        dc.DrawGeometry(null, pen, new PathGeometry(new[] { figure }));
    }
}
