using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Pill motion (content pop, sweep, side glow), toast badges and the welcome-back greeting.</summary>
public partial class MainWindow
{
    private string _face = "", _toastIconName = "", _toastKey = "";
    private DateTime _greetedAt;

    private void InitMotion()
    {
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerMode;
        Loaded += async (_, _) => { await Task.Delay(300); Greet(); };
        foreach (var badge in new FrameworkElement[] { DownloadBadge, MediaDownload })
        {
            badge.MouseLeftButtonDown += (_, e) => { e.Handled = true; OpenDownloads(); };
            badge.Cursor = Cursors.Hand;
        }
    }

    private void DisposeMotion()
    {
        // Static events keep the window alive unless removed.
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerMode;
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionUnlock) Dispatcher.BeginInvoke(async () => { await Task.Delay(500); Greet(); });
    }

    private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(async () => { await Task.Delay(1200); Greet(); });
    }

    private void Greet()
    {
        if (!_settings.Greeting || DateTime.UtcNow - _greetedAt < TimeSpan.FromSeconds(3)) return;
        _greetedAt = DateTime.UtcNow;
        var user = Environment.UserName;
        var name = _settings.GreetingName.Length > 0 ? _settings.GreetingName : user;
        _toastKey = "";
        Toast("Hand", Loc.T("WelcomeBack") + ", " + name, duration: 2.8, priority: 3);
    }

    private void OpenDownloads()
    {
        try { Process.Start("explorer.exe", "\"" + DownloadWatcher.Folder() + "\""); }
        catch (Exception ex) { Storage.Log(ex); }
    }

    // ---------- toast look ----------

    private static (string Geometry, Color Tint, Color Badge) Look(string icon) => icon switch
    {
        "Layout" => ("Globe", Rgb(0x7CC4FF), Rgb(0x162230)),
        "Caps" => ("Caps", Rgb(0xFFB340), Rgb(0x33260F)),
        "CapsOff" => ("Caps", Rgb(0xA5B4FC), Rgb(0x1E2140)),
        "Clipboard" => ("Clipboard", Rgb(0x34E5B0), Rgb(0x0F2E27)),
        "Check" => ("Check", Rgb(0x30D158), Rgb(0x10301A)),
        "Globe" => ("Globe", Rgb(0x60A5FA), Rgb(0x122846)),
        "Usb" => ("Usb", Rgb(0xFF9F0A), Rgb(0x33230B)),
        "Bolt" => ("Bolt", Rgb(0x30D158), Rgb(0x10301A)),
        "Camera" => ("Camera", Rgb(0x34D399), Rgb(0x0E2E22)),
        "MicLive" => ("Mic", Rgb(0xFB923C), Rgb(0x33200E)),
        "Shield" => ("Shield", Rgb(0x34D399), Rgb(0x0E2E22)),
        "ShieldOff" => ("ShieldOff", Rgb(0xAEAEB2), Rgb(0x22232B)),
        "Scan" => ("Scan", Rgb(0x64D2FF), Rgb(0x10283A)),
        "Battery" => ("Battery", Rgb(0xFFD60A), Rgb(0x332D0B)),
        "Speaker" => ("Speaker", Rgb(0x64D2FF), Rgb(0x10283A)),
        "SpeakerOff" => ("SpeakerOff", Rgb(0xFF6961), Rgb(0x3A1516)),
        "Mic" => ("Mic", Rgb(0x30D158), Rgb(0x10301A)),
        "MicOff" => ("Mic", Rgb(0xFF6961), Rgb(0x3A1516)),
        _ => (icon, Rgb(0xF4F4F6), Rgb(0x22232B)),
    };

    private static Color Rgb(int v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);

    private void StyleToast(string icon, Color? color)
    {
        bool hand = icon == "Hand";
        ToastHand.Visibility = hand ? Visibility.Visible : Visibility.Collapsed;
        ToastGlyph.Visibility = hand ? Visibility.Collapsed : Visibility.Visible;
        var look = Look(hand ? "Speaker" : icon);
        if (!hand) ToastIcon.Data = (Geometry)FindResource("I." + look.Geometry);
        ToastBadge.Background = hand ? Brushes.Transparent : Theme.Solid(look.Badge);
        TextElement.SetForeground(ToastIcon, Theme.Solid(color ?? look.Tint));
        _toastIconName = icon;
    }

    // ---------- motion ----------

    /// <summary>Called after the collapsed faces were switched: whatever is new springs in.</summary>
    private void AnimateFace()
    {
        FrameworkElement shown = HealthHud.Visibility == Visibility.Visible ? HealthHud
            : ShotHud.Visibility == Visibility.Visible ? ShotHud
            : ToastHud.Visibility == Visibility.Visible ? ToastHud
            : CallHud.Visibility == Visibility.Visible ? CallHud
            : Hud.Visibility == Visibility.Visible ? Hud
            : MediaPill.Visibility == Visibility.Visible ? MediaPill : CompactMain;
        // Scrolling the volume keeps one toast on screen: do not restart it for every step.
        var face = shown == ToastHud ? "toast:" + _toastKey : shown.Name;
        SideBands.Visibility = shown == ToastHud && _toastIconName is "Layout" or "Caps" or "CapsOff" ? Visibility.Visible : Visibility.Collapsed;
        if (face == _face) return;
        bool first = _face.Length == 0;
        _face = face;
        if (first || _expanded || !IsVisible) return;
        Pop(shown);
        if (shown != ToastHud) return;
        if (_toastIconName == "Hand") Wave();
        else if (_toastIconName is not ("Speaker" or "SpeakerOff")) Sweep(Look(_toastIconName).Tint);
        if (SideBands.Visibility == Visibility.Visible) SideBands.BeginAnimation(OpacityProperty, Ease(0, 1, 420));
    }

    private static DoubleAnimation Ease(double from, double to, int ms, IEasingFunction? ease = null)
    {
        var a = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(a, 60);
        return a;
    }

    private static void Pop(FrameworkElement element)
    {
        var scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        var spring = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(0.88, 1, 280, spring));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(0.88, 1, 280, spring));
        element.BeginAnimation(OpacityProperty, Ease(0, 1, 220));
    }

    /// <summary>A soft band of the toast's colour glides across the pill once.</summary>
    private void Sweep(Color tint)
    {
        var clear = Color.FromArgb(0, tint.R, tint.G, tint.B);
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        brush.GradientStops.Add(new GradientStop(clear, 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x48, tint.R, tint.G, tint.B), 0.5));
        brush.GradientStops.Add(new GradientStop(clear, 1));
        brush.Freeze();
        SweepBand.Fill = brush;
        var move = new TranslateTransform(-110, 0);
        SweepBand.RenderTransform = move;
        var glide = Ease(-110, CompactWidth(), 700, new SineEase { EasingMode = EasingMode.EaseInOut });
        var fade = Ease(1, 0, 760, new QuadraticEase { EasingMode = EasingMode.EaseIn });
        move.BeginAnimation(TranslateTransform.XProperty, glide);
        SweepBand.BeginAnimation(OpacityProperty, fade);
    }

    private void Wave()
    {
        var rotate = new RotateTransform();
        ToastHand.RenderTransformOrigin = new Point(0.5, 0.9);
        ToastHand.RenderTransform = rotate;
        var wave = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(200) };
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        int at = 0;
        foreach (var angle in new[] { -14.0, 18, -14, 18, -10, 12, 0 })
            wave.KeyFrames.Add(new EasingDoubleKeyFrame(angle, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(at += 260)), ease));
        Timeline.SetDesiredFrameRate(wave, 60);
        rotate.BeginAnimation(RotateTransform.AngleProperty, wave);
    }
}
