using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland.Controls;

/// <summary>
/// v3.6.0: Lightweight 60-minute GPU temp / GPU load / CPU load chart.
/// Draws honest gaps whenever consecutive samples are > 45 s apart or missing.
/// Supports hover crosshair + timestamped readout with zero DropShadowEffect or BlurEffect.
/// </summary>
public sealed class TelemetryChart : FrameworkElement
{
    private const double PadLeft = 32, PadRight = 36, PadTop = 10, PadBottom = 22;
    private const long GapThresholdSec = 45;

    private static readonly Pen GridPen = FrozenPen(Color.FromArgb(0x20, 0xFF, 0xFF, 0xFF), 1);
    private static readonly Pen AxisPen = FrozenPen(Color.FromArgb(0x34, 0xFF, 0xFF, 0xFF), 1);
    private static readonly Pen CrossPen = FrozenPen(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF), 1);

    private static readonly Color ColGpuTemp = Color.FromRgb(0xFF, 0x9F, 0x0A);
    private static readonly Color ColGpuLoad = Color.FromRgb(0x30, 0xD1, 0x58);
    private static readonly Color ColCpuLoad = Color.FromRgb(0x38, 0xBD, 0xF8);

    private static readonly Pen PenGpuTemp = FrozenPen(ColGpuTemp, 2.0);
    private static readonly Pen PenGpuLoad = FrozenPen(ColGpuLoad, 1.8);
    private static readonly Pen PenCpuLoad = FrozenPen(ColCpuLoad, 1.8);

    private static readonly Brush FillGpuTemp = AreaBrush(ColGpuTemp, 0x26);
    private static readonly Brush FillGpuLoad = AreaBrush(ColGpuLoad, 0x1E);
    private static readonly Brush FillCpuLoad = AreaBrush(ColCpuLoad, 0x1E);

    private static readonly Brush LabelBrush = FrozenBrush(Color.FromRgb(0x8E, 0x96, 0xA8));
    private static readonly Brush DotGpuTemp = FrozenBrush(ColGpuTemp);
    private static readonly Brush DotGpuLoad = FrozenBrush(ColGpuLoad);
    private static readonly Brush DotCpuLoad = FrozenBrush(ColCpuLoad);
    private static readonly Typeface MonoFace = new(new FontFamily(DynamicIsland.Core.Theme.WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Mono, pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Consolas, Arial")), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface UiFace = new(new FontFamily(DynamicIsland.Core.Theme.WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Arial, Segoe UI Symbol")), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private IReadOnlyList<TelemetryPoint> _points = Array.Empty<TelemetryPoint>();
    private double? _hoverX;

    public event Action<string?>? HoverChanged;

    public TelemetryChart()
    {
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        MouseMove += OnMove;
        MouseLeave += (_, _) => { _hoverX = null; HoverChanged?.Invoke(null); InvalidateVisual(); };
    }

    public void SetData(IReadOnlyList<TelemetryPoint> points)
    {
        _points = points;
        InvalidateVisual();
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (pos.X < PadLeft || pos.X > ActualWidth - PadRight || pos.Y < PadTop || pos.Y > ActualHeight - PadBottom)
        {
            if (_hoverX is not null) { _hoverX = null; HoverChanged?.Invoke(null); InvalidateVisual(); }
            return;
        }
        _hoverX = pos.X;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 100 || h < 60) return;

        double plotW = w - PadLeft - PadRight;
        double plotH = h - PadTop - PadBottom;
        if (plotW <= 10 || plotH <= 10) return;

        // Subtle plot background
        dc.DrawRoundedRectangle(FrozenBrush(Color.FromRgb(0x0E, 0x11, 0x18)), null, new Rect(PadLeft, PadTop, plotW, plotH), 8, 8);

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Horizontal grid lines (0%, 50%, 100% left; 20°, 60°, 100°C right)
        foreach (var (frac, pctLbl, tempLbl) in new[] { (0.0, "100%", "100°"), (0.5, "50%", "60°"), (1.0, "0%", "20°") })
        {
            double y = PadTop + plotH * frac;
            dc.DrawLine(frac == 1.0 ? AxisPen : GridPen, new Point(PadLeft, y), new Point(PadLeft + plotW, y));
            DrawText(dc, pctLbl, 2, y - 6, 10, LabelBrush, dpi, UiFace);
            DrawText(dc, tempLbl, PadLeft + plotW + 5, y - 6, 10, FrozenBrush(ColGpuTemp), dpi, UiFace);
        }

        // X axis time ticks (-60m, -45m, -30m, -15m, Now)
        bool en = Loc.Language == "en";
        foreach (var (frac, lbl) in new[] { (0.0, global::DynamicIsland.Core.Loc.T("S_M_82ecffe366")), (0.25, global::DynamicIsland.Core.Loc.T("S_M_43b5129ae2")), (0.5, global::DynamicIsland.Core.Loc.T("S_M_ffd9059348")), (0.75, global::DynamicIsland.Core.Loc.T("S_M_7f4a09a8bf")), (1.0, global::DynamicIsland.Core.Loc.T("S_Now_e3b8204056")) })
        {
            double x = PadLeft + plotW * frac;
            if (frac is > 0 and < 1) dc.DrawLine(GridPen, new Point(x, PadTop), new Point(x, PadTop + plotH));
            double offset = frac == 0 ? 0 : frac == 1 ? -32 : -14;
            DrawText(dc, lbl, x + offset, PadTop + plotH + 5, 10, LabelBrush, dpi, UiFace);
        }

        long nowUnix = _points.Count > 0 ? Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _points[^1].UnixSec) : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long startUnix = nowUnix - TelemetryHistory.WindowSeconds;

        double MapX(long unix) => PadLeft + Math.Clamp((double)(unix - startUnix) / TelemetryHistory.WindowSeconds, 0, 1) * plotW;
        double MapPctY(int pct) => PadTop + plotH * (1.0 - Math.Clamp(pct / 100.0, 0, 1));
        double MapTempY(int temp) => PadTop + plotH * (1.0 - Math.Clamp((temp - 20.0) / 80.0, 0, 1)); // 20°C..100°C

        if (_points.Count == 0)
        {
            string msg = global::DynamicIsland.Core.Loc.T("S_CollectingSamplesEveryS_ef535fbadb");
            DrawText(dc, msg, PadLeft + plotW / 2 - 75, PadTop + plotH / 2 - 7, 11.5, LabelBrush, dpi, UiFace);
            return;
        }

        // Draw series with honest gaps (break whenever gap > 45 s or null value)
        DrawSeries(dc, p => p.CpuLoad is { } v ? MapPctY(v) : null, MapX, PadTop + plotH, PenCpuLoad, FillCpuLoad);
        DrawSeries(dc, p => p.GpuLoad is { } v ? MapPctY(v) : null, MapX, PadTop + plotH, PenGpuLoad, FillGpuLoad);
        DrawSeries(dc, p => p.GpuTemp is { } v ? MapTempY(v) : null, MapX, PadTop + plotH, PenGpuTemp, FillGpuTemp);

        // Hover crosshair + nearest sample readout
        if (_hoverX is { } hx)
        {
            double cx = Math.Clamp(hx, PadLeft, PadLeft + plotW);
            dc.DrawLine(CrossPen, new Point(cx, PadTop), new Point(cx, PadTop + plotH));
            long hoverUnix = startUnix + (long)Math.Round(((cx - PadLeft) / plotW) * TelemetryHistory.WindowSeconds);

            TelemetryPoint? nearest = null;
            long bestDiff = long.MaxValue;
            foreach (var p in _points)
            {
                long diff = Math.Abs(p.UnixSec - hoverUnix);
                if (diff < bestDiff) { bestDiff = diff; nearest = p; }
            }

            if (nearest is not null && bestDiff <= GapThresholdSec)
            {
                double px = MapX(nearest.UnixSec);
                if (nearest.CpuLoad is { } cl) dc.DrawEllipse(DotCpuLoad, null, new Point(px, MapPctY(cl)), 3.2, 3.2);
                if (nearest.GpuLoad is { } gl) dc.DrawEllipse(DotGpuLoad, null, new Point(px, MapPctY(gl)), 3.2, 3.2);
                if (nearest.GpuTemp is { } gt) dc.DrawEllipse(DotGpuTemp, null, new Point(px, MapTempY(gt)), 3.5, 3.5);

                string timeStr = DateTimeOffset.FromUnixTimeSeconds(nearest.UnixSec).ToLocalTime().ToString("HH:mm");
                string tStr = nearest.GpuTemp is { } t ? t + "°C" : "—";
                string gStr = nearest.GpuLoad is { } g ? g + "%" : "—";
                string cStr = nearest.CpuLoad is { } c ? c + "%" : "—";
                HoverChanged?.Invoke($"{timeStr}  ·  GPU {tStr} / {gStr}  ·  CPU {cStr}");
            }
            else
            {
                string timeStr = DateTimeOffset.FromUnixTimeSeconds(hoverUnix).ToLocalTime().ToString("HH:mm");
                HoverChanged?.Invoke($"{timeStr}  ·  " + (global::DynamicIsland.Core.Loc.T("S_NoData_4d968a30a0")));
            }
        }
    }

    private void DrawSeries(DrawingContext dc, Func<TelemetryPoint, double?> ySelector, Func<long, double> mapX, double bottomY, Pen pen, Brush areaFill)
    {
        var seg = new List<Point>();
        long prevUnix = 0;

        void Flush()
        {
            if (seg.Count == 1)
            {
                dc.DrawEllipse(pen.Brush, null, seg[0], 2.0, 2.0);
                seg.Clear();
                return;
            }
            if (seg.Count < 2) { seg.Clear(); return; }

            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(seg[0], false, false);
                ctx.PolyLineTo(seg.Skip(1).ToList(), true, true);
            }
            line.Freeze();

            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(seg[0].X, bottomY), true, true);
                ctx.LineTo(seg[0], false, false);
                ctx.PolyLineTo(seg.Skip(1).ToList(), false, false);
                ctx.LineTo(new Point(seg[^1].X, bottomY), false, false);
            }
            area.Freeze();

            dc.DrawGeometry(areaFill, null, area);
            dc.DrawGeometry(null, pen, line);
            seg.Clear();
        }

        foreach (var p in _points)
        {
            var y = ySelector(p);
            if (y is null) { Flush(); continue; }
            if (seg.Count > 0 && p.UnixSec - prevUnix > GapThresholdSec) Flush();
            seg.Add(new Point(mapX(p.UnixSec), y.Value));
            prevUnix = p.UnixSec;
        }
        Flush();
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush, double dpi, Typeface face)
    {
        var ft = new FormattedText(text, DynamicIsland.Core.Loc.Culture, FlowDirection.LeftToRight, face, size, brush, dpi);
        dc.DrawText(ft, new Point(x, y));
    }

    private static SolidColorBrush FrozenBrush(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static Pen FrozenPen(Color c, double w) { var p = new Pen(FrozenBrush(c), w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p; }
    private static LinearGradientBrush AreaBrush(Color c, byte topAlpha)
    {
        var b = new LinearGradientBrush(Color.FromArgb(topAlpha, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B), 90);
        b.Freeze();
        return b;
    }
}
