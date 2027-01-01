using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Volume, pill toasts, pin, context menu, network speed, colour picker, clipboard search, seek, panel sizing.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromMilliseconds(1400) };
    private Action? _toastAction;
    private int _toastPriority;
    private bool _toast, _syncingVolume, _netBusy, _noHover, _openedByHover, _picking;
    private DateTime _openedAt;

    private void InitExtras()
    {
        _toastTimer.Tick += (_, _) =>
        {
            // A clickable toast waits while the pointer is on it.
            if (_toastAction is not null && CursorOverPill()) return;
            _toastTimer.Stop();
            _toast = false;
            _toastAction = null;
            UpdateCompact();
        };
        Panel.RenderTransform = new TranslateTransform();
        Pill.MouseLeave += (_, _) => _noHover = false;
        Pill.MouseWheel += OnPillWheel;
        Pill.PreviewMouseRightButtonDown += (_, _) => _hoverDelay.Stop();
        Pill.MouseRightButtonUp += OnPillRightClick;
        HomeContent.SizeChanged += (_, _) => ResizePanel();
        CollectionViewSource.GetDefaultView(_vm.Clips).Filter = item =>
            ClipSearch.Text.Length == 0 || (item is ClipItem c && c.Text.Contains(ClipSearch.Text, StringComparison.CurrentCultureIgnoreCase));
        SyncVolume();
        ShowColor();
    }

    // ---------- volume ----------

    private void SyncVolume()
    {
        if (VolumeSlider.IsMouseCaptureWithin) return;
        var volume = CoreAudio.GetVolume();
        bool muted = CoreAudio.SpeakerMuted() == true;
        if (volume is { } v) ShowVolume(v, muted);
    }

    private void ShowVolume(float volume, bool muted)
    {
        _syncingVolume = true;
        VolumeSlider.Value = Math.Round(volume * 100);
        _syncingVolume = false;
        VolumeText.Text = Math.Round(volume * 100) + "%";
        SpeakerIcon.Data = (Geometry)FindResource(muted ? "I.SpeakerOff" : "I.Speaker");
    }

    private void OnVolumeSlider(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingVolume) return;
        CoreAudio.SetVolume((float)(e.NewValue / 100));
        VolumeText.Text = Math.Round(e.NewValue) + "%";
        SpeakerIcon.Data = (Geometry)FindResource("I.Speaker");
    }

    private void OnSpeaker(object sender, RoutedEventArgs e) => ToggleSound();

    private void ToggleSound()
    {
        if (CoreAudio.ToggleSpeaker() is not { } muted) { Toast("SpeakerOff", Loc.T("NoSpeaker")); return; }
        SyncVolume();
        Toast(muted ? "SpeakerOff" : "Speaker", Loc.T(muted ? "SoundOff" : "SoundOn"));
    }

    private void OnPillWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        if (_expanded)
        {
            // Lists scroll as usual; only the top strip, where the pill was, changes the volume.
            if (e.GetPosition(Panel).Y >= 50) return;
            if (_openedByHover && !_pinned && DateTime.UtcNow - _openedAt < TimeSpan.FromSeconds(2))
            {
                Collapse(); // the hover opened the panel while the user only wanted the volume
            }
        }
        _hoverDelay.Stop();
        _noHover = true;
        e.Handled = true;
        var volume = CoreAudio.GetVolume() ?? (float)(VolumeSlider.Value / 100);
        volume = Math.Clamp(volume + 0.04f * Math.Sign(e.Delta), 0, 1);
        CoreAudio.SetVolume(volume);
        if (e.Delta > 0) CoreAudio.MuteSpeaker(false);
        bool muted = CoreAudio.SpeakerMuted() == true;
        ShowVolume(volume, muted);
        Toast(muted ? "SpeakerOff" : "Speaker", Math.Round(volume * 100) + "%", volume);
    }

    // ---------- pill toast ----------

    /// <summary>Short message inside the collapsed pill; in the open panel it goes to the footer.</summary>
    private void Toast(string icon, string text, double? level = null, double duration = 1.4, int priority = 1, Action? action = null, Color? color = null)
    {
        if (HudActive && !_expanded) return;
        if (_toast && priority < _toastPriority) return; // do not cover a translation with a layout change
        if (_expanded)
        {
            _vm.Status = text;
            _statusClear.Stop();
            _statusClear.Start();
            return;
        }
        ToastText.Text = text;
        ToastBar.Visibility = level is null ? Visibility.Collapsed : Visibility.Visible;
        if (level is { } l) ToastBar.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty, Ease(ToastBar.Value, l * 100, 140));
        StyleToast(icon, color);
        _toastKey = icon is "Speaker" or "SpeakerOff" ? "volume" : icon + "|" + text;
        ToastCopy.Visibility = action is not null && icon == "Globe" ? Visibility.Visible : Visibility.Collapsed;
        _toastAction = action;
        _toastPriority = priority;
        if (action is not null) _hoverDelay.Stop();
        _toast = true;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(duration);
        _toastTimer.Start();
        UpdateCompact();
    }

    // ---------- pin and context menu ----------

    private void SetPinned(bool pinned)
    {
        _pinned = pinned;
        if (pinned) PinButton.Background = Theme.Solid(Color.FromRgb(0xFF, 0x9F, 0x0A));
        else PinButton.Background = Brushes.Transparent;
        if (pinned) PinButton.Foreground = Brushes.Black;
        else PinButton.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        PinButton.SetResourceReference(ToolTipProperty, pinned ? "L.Unpin" : "L.Pin");
    }

    private void OnPin(object sender, RoutedEventArgs e) => SetPinned(!_pinned);

    private void OnPillRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_expanded && (e.GetPosition(Panel).Y >= 50 || IsOnControl(e.OriginalSource as DependencyObject))) return;
        e.Handled = true;
        _hoverDelay.Stop();
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Item(string key, Action action)
        {
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += (_, _) => Dispatcher.BeginInvoke(action);
            menu.Items.Add(item);
        }
        Item(_pinned ? "Unpin" : "Pin", () => { bool pin = !_pinned; if (pin) Expand(); SetPinned(pin); });
        Item("TranslateClip", TranslateClipboard);
        Item("MenuMic", () => OnMic(this, new RoutedEventArgs()));
        Item("MenuSound", ToggleSound);
        Item("Snip", () => OnSnip(this, new RoutedEventArgs()));
        Item("Settings", () => { Summon(); Tabs.SelectedItem = SettingsTab; });
        Item("MenuHide", () => SetUserHidden(true));
        Item("TrayExit", Exit);
        _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; _lastInside = DateTime.UtcNow; };
        Native.SetForegroundWindow(_hwnd);
        menu.IsOpen = true;
    }

    // ---------- network speed ----------

    private async void UpdateNetwork()
    {
        if (_netBusy) return;
        _netBusy = true;
        try
        {
            if (await Task.Run(NetSpeed.Sample) is { } s) _vm.NetText = $"↓ {Speed(s.Down)}   ↑ {Speed(s.Up)}";
        }
        finally { _netBusy = false; }
    }

    private static string Speed(double bytes)
    {
        bool en = Loc.Language == "en";
        return bytes >= 1024 * 1024
            ? (bytes / 1024 / 1024).ToString("0.0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_MBS_d3c79e8b85"))
            : (bytes / 1024).ToString(bytes < 102400 ? "0.0" : "0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_KBS_f50a07eb67"));
    }

    // ---------- colour picker ----------

    private async void OnPickColor(object sender, RoutedEventArgs e)
    {
        if (ScreenPicker.IsOpen) return;
        bool wasPinned = _pinned;
        Collapse();
        _picking = true;
        UpdateVisibility();
        await Task.Delay(150);
        var color = await ScreenPicker.PickAsync();
        _picking = false;
        UpdateVisibility();
        if (color is { } c)
        {
            _settings.LastColor = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
            CopyText(_settings.LastColor);
            ShowColor();
        }
        Summon();
        Tabs.SelectedItem = ToolsTab;
        SetPinned(wasPinned);
        if (color is not null) { _vm.Status = Loc.T("Copied") + " " + _settings.LastColor; _statusClear.Stop(); _statusClear.Start(); }
    }

    private void ShowColor()
    {
        if (_settings.LastColor.Length == 0) { ColorCard.Visibility = Visibility.Collapsed; return; }
        var c = Theme.Parse(_settings.LastColor, Colors.Black);
        ColorCard.Visibility = Visibility.Visible;
        ColorSwatch.Background = Theme.Solid(c);
        ColorHex.Text = _settings.LastColor;
        ColorRgb.Text = $"RGB {c.R}, {c.G}, {c.B}";
    }

    private void OnCopyColor(object sender, RoutedEventArgs e)
    {
        if (CopyText(_settings.LastColor)) Notify("Copied");
    }

    // ---------- clipboard search, reminder chips, seek ----------

    private void OnClipSearch(object sender, TextChangedEventArgs e)
    {
        ClipSearchHint.Visibility = ClipSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        CollectionViewSource.GetDefaultView(_vm.Clips).Refresh();
    }

    private async void OnSeek(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_now is not { Duration.TotalSeconds: > 1 } m || SeekArea.ActualWidth <= 0) return;
        var ratio = Math.Clamp(e.GetPosition(SeekArea).X / SeekArea.ActualWidth, 0, 1);
        var target = TimeSpan.FromSeconds(m.Duration.TotalSeconds * ratio);
        if (!await _media.SeekAsync(target)) { Notify("NoSeek"); return; }
        _now = m with { Position = target, ReadAt = DateTime.UtcNow };
        UpdateLyricLine();
    }

    // ---------- motion and size ----------

    private const double PanelMaxHeight = 472;

    /// <summary>One steady height for every tab, so switching tabs never jumps.</summary>
    private double PanelTargetHeight() => PanelMaxHeight;

    private void ResizePanel()
    {
        if (!_expanded) return;
        double height = PanelTargetHeight();
        if (Math.Abs(Panel.Height - height) < 1) return;
        Panel.Height = height;
        SpringTo(HeightProperty, height, false);
    }

    private TranslateTransform? _tabSlide;

    private int _lastTabIndex = -1;
    private readonly Dictionary<TabItem, double> _tabWidths = new();

    private void SlideTabContent()
    {
        int index = Tabs.SelectedIndex;
        int previous = _lastTabIndex;
        _lastTabIndex = index;
        AnimateTabPills(previous);
        if (ShowSelectedTabContent() is not FrameworkElement host) return;
        if (_tabSlide is null || !ReferenceEquals(host.RenderTransform, _tabSlide))
        {
            _tabSlide = new TranslateTransform();
            host.RenderTransform = _tabSlide;
        }
        host.BeginAnimation(OpacityProperty, null);
        host.Opacity = 1;
        _tabSlide.BeginAnimation(TranslateTransform.XProperty, null);
        _tabSlide.X = 0;
        _tabSlide.BeginAnimation(TranslateTransform.YProperty, null);
        _tabSlide.Y = 0;
        if (!_expanded || SimpleMotion)
        {
            host.CacheMode = null;
            return;
        }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        double from = previous < 0 || previous == index ? 0 : (index > previous ? 10 : -10);
        // The new tab is readable immediately; only a short translation and a light fade follow.
        var fade = new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        var slide = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(fade, 60);
        Timeline.SetDesiredFrameRate(slide, 60);
        host.BeginAnimation(OpacityProperty, fade);
        _tabSlide.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    /// <summary>Keep every tab label visible without synchronous full-window layout.</summary>
    private void AnimateTabPills(int previous)
    {
        for (int i = 0; i < Tabs.Items.Count; i++)
        {
            if (Tabs.Items[i] is not TabItem item || item.Visibility != Visibility.Visible) continue;
            item.ApplyTemplate();
            if (item.Template?.FindName("B", item) is not Border border) continue;
            border.BeginAnimation(WidthProperty, null);
            border.Width = double.NaN;
            if (border.Child is UIElement content)
            {
                content.BeginAnimation(OpacityProperty, null);
                content.Opacity = 1;
            }
        }
    }

    private void RecordTabWidths()
    {
        foreach (var item in Tabs.Items.OfType<TabItem>())
            if (item.Visibility == Visibility.Visible && item.ActualWidth > 0) _tabWidths[item] = item.ActualWidth;
    }

}
