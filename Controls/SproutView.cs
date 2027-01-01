using System.Windows;
using System.Windows.Media;

namespace DynamicIsland.Controls;

/// <summary>Vector growing sprout for the To-Do list (0..1 completion across 5 visual stages). No GPU blur/shadow effects.</summary>
public sealed class SproutView : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty =
        DependencyProperty.Register(nameof(Progress), typeof(double), typeof(SproutView),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, Math.Clamp(value, 0.0, 1.0));
    }

    private static readonly Brush PotBody = Freeze(new SolidColorBrush(Color.FromRgb(0x3B, 0x2F, 0x2F)));
    private static readonly Brush PotRim = Freeze(new SolidColorBrush(Color.FromRgb(0x5A, 0x45, 0x3D)));
    private static readonly Brush Soil = Freeze(new SolidColorBrush(Color.FromRgb(0x28, 0x20, 0x1D)));
    private static readonly Brush SeedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC8, 0x9B, 0x60)));
    private static readonly Brush LeafLight = Freeze(new SolidColorBrush(Color.FromRgb(0x34, 0xD3, 0x99)));
    private static readonly Brush LeafDark = Freeze(new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81)));
    private static readonly Brush PetalBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0x71, 0x85)));
    private static readonly Brush CenterBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24)));
    private static readonly Pen StemPen = FreezePen(Color.FromRgb(0x22, 0xC5, 0x5E), 2.4);

    private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
    private static Pen FreezePen(Color c, double t)
    {
        var b = new SolidColorBrush(c); b.Freeze();
        var p = new Pen(b, t) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double cx = w * 0.5;
        double potTop = h * 0.72;
        double potH = h * 0.24;
        double potW = w * 0.44;

        // Pot trapezoid + rim + soil
        var potGeo = new StreamGeometry();
        using (var ctx = potGeo.Open())
        {
            ctx.BeginFigure(new Point(cx - potW * 0.5, potTop), true, true);
            ctx.LineTo(new Point(cx + potW * 0.5, potTop), true, false);
            ctx.LineTo(new Point(cx + potW * 0.36, potTop + potH), true, false);
            ctx.LineTo(new Point(cx - potW * 0.36, potTop + potH), true, false);
        }
        potGeo.Freeze();
        dc.DrawGeometry(PotBody, null, potGeo);
        dc.DrawRoundedRectangle(PotRim, null, new Rect(cx - potW * 0.56, potTop - 3, potW * 1.12, 5.5), 2.5, 2.5);
        dc.DrawEllipse(Soil, null, new Point(cx, potTop - 1), potW * 0.44, 3);

        double p = Math.Clamp(Progress, 0.0, 1.0);
        // Stage 0: seed resting in soil
        if (p <= 0.001)
        {
            dc.DrawEllipse(SeedBrush, null, new Point(cx, potTop - 3.5), 4.2, 3.0);
            return;
        }

        // Stem height grows smoothly with progress
        double stemTop = potTop - (h * 0.16 + p * h * 0.44);
        dc.DrawLine(StemPen, new Point(cx, potTop - 2), new Point(cx, stemTop));

        // Stage 1 (1..33%): tiny sprout leaves
        if (p < 0.34)
        {
            DrawLeaf(dc, cx, stemTop + 2, -1, 7.5, 4.0, LeafLight);
            DrawLeaf(dc, cx, stemTop + 3, 1, 6.5, 3.5, LeafDark);
            return;
        }

        // Stage 2+ (34%+): lower twin leaves
        double midY = potTop - (potTop - stemTop) * 0.48;
        DrawLeaf(dc, cx, midY, -1, 11.5, 5.5, LeafDark);
        DrawLeaf(dc, cx, midY + 2, 1, 11.5, 5.5, LeafLight);

        // Stage 3+ (67%+): upper leaves + bud
        if (p >= 0.67)
        {
            double upY = potTop - (potTop - stemTop) * 0.78;
            DrawLeaf(dc, cx, upY, -1, 9.5, 4.5, LeafLight);
            DrawLeaf(dc, cx, upY, 1, 9.5, 4.5, LeafDark);
        }

        if (p < 0.999)
        {
            // Growing bud at tip
            dc.DrawEllipse(p >= 0.67 ? PetalBrush : LeafLight, null, new Point(cx, stemTop - 2), p >= 0.67 ? 4.5 : 3.5, p >= 0.67 ? 5.5 : 4.0);
            return;
        }

        // Stage 4 (100%): full blooming flower!
        double fy = stemTop - 3;
        for (int i = 0; i < 6; i++)
        {
            double ang = i * Math.PI / 3.0;
            dc.DrawEllipse(PetalBrush, null, new Point(cx + Math.Cos(ang) * 5.2, fy + Math.Sin(ang) * 5.2), 4.2, 4.2);
        }
        dc.DrawEllipse(CenterBrush, null, new Point(cx, fy), 3.8, 3.8);
    }

    private static void DrawLeaf(DrawingContext dc, double x, double y, int dir, double len, double wid, Brush brush)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(x, y), true, true);
            ctx.QuadraticBezierTo(new Point(x + dir * len * 0.55, y - wid * 1.1), new Point(x + dir * len, y - wid * 0.35), true, false);
            ctx.QuadraticBezierTo(new Point(x + dir * len * 0.5, y + wid * 0.75), new Point(x, y), true, false);
        }
        g.Freeze();
        dc.DrawGeometry(brush, null, g);
    }
}
