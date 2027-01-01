using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace DynamicIsland.Core;

public sealed record ThemeDef(string Id, string Ru, string En, string Top, string Bottom, string Card, string Nav, string Accent, string Glow);

internal static class Theme
{
    public static readonly ThemeDef[] All =
    {
        new("black", "S_ClassicBlack_d3c4e7fa3c", "Classic Black", "#0E0F14", "#050507", "#16171E", "#1A1B22", "#4C8DFF", "#000000"),
        new("blue", "S_MidnightBlue_8b39a010b0", "Midnight Blue", "#050A18", "#02040C", "#0E1730", "#121C38", "#5B9DFF", "#1E3A8A"),
        new("frost", "S_FrostGlass_db4eb1f573", "Frost Glass", "#2A3442", "#151B25", "#22FFFFFF", "#28FFFFFF", "#8FD3FF", "#5A8FB8"),
        new("neon", "S_NeonPurple_a61e8efe9e", "Neon Purple", "#0B0314", "#040108", "#1C0D2E", "#221036", "#C05CFF", "#9B30FF"),
        new("emerald", "S_Emerald_da32ecab00", "Emerald", "#03110D", "#000604", "#0B241D", "#0E2E26", "#2EE6A8", "#12B886"),
        new("sunset", "S_Sunset_181bcd5760", "Sunset", "#1C0A13", "#0A0306", "#2D131E", "#361724", "#FF8A4C", "#FF5E7A"),
    };

    public static Color Parse(string hex, Color fallback)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return fallback; }
    }

    public static Color AccentColor { get; private set; } = Colors.DodgerBlue;

    public static void Apply(Settings s)
    {
        var t = All.FirstOrDefault(x => x.Id == s.Theme) ?? All[0];
        var accent = Parse(t.Accent, Colors.DodgerBlue);
        if (!string.IsNullOrWhiteSpace(s.Accent)) accent = Parse(s.Accent, accent);
        accent.A = 255;
        AccentColor = accent;

        bool fxOn = s.GlassPanel || s.LiveBackground != "none";
        byte alpha = (byte)Math.Round((s.GlassPanel ? Math.Min(s.Opacity, 0.54) : s.Opacity) * 255);
        Color top = Parse(t.Top, Colors.Black), bottom = Parse(t.Bottom, Colors.Black);
        top.A = alpha; bottom.A = alpha;

        var res = Application.Current.Resources;
        res["PillBrush"] = Freeze(new LinearGradientBrush(top, bottom, 90));
        var card = Parse(t.Card, Colors.DimGray);
        if (fxOn) card.A = (byte)(s.GlassPanel ? 0x94 : 0x9E); // ~58–62% translucent so aurora/rain/lava/acrylic glow through!
        res["IdleBrush"] = Solid(t.Id == "black" ? Color.FromArgb(alpha, 0, 0, 0) : Colors.Transparent);
        res["CardBrush"] = Freeze(new LinearGradientBrush(Shade(card, 3), Shade(card, -4), 90));
        var soft = Color.FromArgb((byte)(fxOn ? (s.GlassPanel ? 0x8C : 0x96) : 0xFF), 0x13, 0x16, 0x20);
        res["CardSoftBrush"] = Solid(soft);
        var nav = Parse(t.Nav, Colors.DimGray);
        if (fxOn) nav.A = 0xAA;
        res["NavBrush"] = Solid(nav);
        var effective = _coverOverride ?? accent;
        AccentColor = effective;
        SetAccentBrushes(effective, animate: false);
        res["AccentTextBrush"] = Solid(accent.R * 0.299 + accent.G * 0.587 + accent.B * 0.114 > 150 ? Colors.Black : Colors.White);
        res["GlowColor"] = Parse(t.Glow, Colors.Black);
    }

    private static Color? _coverOverride;

    /// <summary>Smoothly adapts the accent to the current song cover, or restores the user's theme accent when null.</summary>
    public static void SetCoverAccent(Color? cover, Settings s, bool animate = true)
    {
        if (_coverOverride == cover) return;
        _coverOverride = cover;
        var t = All.FirstOrDefault(x => x.Id == s.Theme) ?? All[0];
        var baseAccent = Parse(t.Accent, Colors.DodgerBlue);
        if (!string.IsNullOrWhiteSpace(s.Accent)) baseAccent = Parse(s.Accent, baseAccent);
        baseAccent.A = 255;
        var target = cover ?? baseAccent;
        AccentColor = target;
        SetAccentBrushes(target, animate);
    }

    private static void SetAccentBrushes(Color target, bool animate)
    {
        var res = Application.Current.Resources;
        if (animate && res["AccentBrush"] is SolidColorBrush ab && !ab.IsFrozen &&
            res["AccentSoftBrush"] is SolidColorBrush sb && !sb.IsFrozen)
        {
            var dur = TimeSpan.FromMilliseconds(350);
            var a1 = new ColorAnimation(target, dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var a2 = new ColorAnimation(Color.FromArgb(56, target.R, target.G, target.B), dur) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            Timeline.SetDesiredFrameRate(a1, 60);
            Timeline.SetDesiredFrameRate(a2, 60);
            ab.BeginAnimation(SolidColorBrush.ColorProperty, a1);
            sb.BeginAnimation(SolidColorBrush.ColorProperty, a2);
        }
        else
        {
            res["AccentBrush"] = new SolidColorBrush(target);
            res["AccentSoftBrush"] = new SolidColorBrush(Color.FromArgb(56, target.R, target.G, target.B));
        }
        res["AccentTextBrush"] = Solid(target.R * 0.299 + target.G * 0.587 + target.B * 0.114 > 150 ? Colors.Black : Colors.White);
    }

    private static Color Shade(Color c, int by) =>
        Color.FromArgb(c.A, (byte)Math.Clamp(c.R + by, 0, 255), (byte)Math.Clamp(c.G + by, 0, 255), (byte)Math.Clamp(c.B + by, 0, 255));

    public static SolidColorBrush Solid(Color c) => Freeze(new SolidColorBrush(c));
    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public static string CjkFonts => Loc.Language switch
    {
        "ja" => ", Yu Gothic UI, Microsoft YaHei UI, Malgun Gothic",
        "ko" => ", Malgun Gothic, Microsoft YaHei UI, Yu Gothic UI",
        _ => ", Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic",
    };

    public static string WithCjk(string family) => family + CjkFonts;

    private const string FontPrefix = "pack://application:,,,/Capsule;component/Fonts/";
    private const string FallbackFonts = ", pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Arial, Segoe UI Symbol";

    public static void ApplyFont(Settings s)
    {
        string primary = s.FontStyle switch
        {
            "mono" => FontPrefix + "#Liberation Mono",
            "strict" => FontPrefix + "#PT Sans",
            "handwritten" => FontPrefix + "#Bad Script",
            "bold" => FontPrefix + "#Fira Sans ExtraBold",
            "thin" => FontPrefix + "#Fira Sans Light",
            _ => FontPrefix + "#Liberation Sans",
        };
        Application.Current.Resources["AppFontFamily"] = new FontFamily(WithCjk(primary + FallbackFonts));
        Application.Current.Resources["UiFontFamily"] = new FontFamily(WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Arial, Segoe UI Symbol"));
        Application.Current.Resources["MonoFontFamily"] = new FontFamily(WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Mono, pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Consolas, Arial"));
        Application.Current.Resources["WeatherFontFamily"] = new FontFamily(WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Arial"));
    }
}
