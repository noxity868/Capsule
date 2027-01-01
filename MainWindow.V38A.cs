using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// v3.8.0-a: Font styles, island position, Windows 11 translucent glass panel (acrylic accent policy),
/// GPU-light live panel backgrounds (rain/lava/aurora), live weather particles in collapsed pill,
/// and SMTC shuffle/repeat buttons.
/// </summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _fxTimer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(45) };
    private bool _glassApplied;
    private int _lastRgnX, _lastRgnY, _lastRgnW, _lastRgnH, _lastRgnR;

    private void InitV38A()
    {
        _fxTimer.Tick += (_, _) => TickV38AEffects();
        Theme.ApplyFont(_settings);
        BuildV38AButtons();
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
    }

    private void DisposeV38A()
    {
        _fxTimer.Stop();
    }

    private void BuildV38AButtons()
    {
        if (FontButtons is not null)
        {
            FontButtons.Children.Clear();
            foreach (var (id, key) in new[]
            {
                ("classic", "FontClassic"),
                ("mono", "FontMono"),
                ("strict", "FontStrict"),
                ("handwritten", "FontHand"),
                ("bold", "FontBold"),
                ("thin", "FontThin"),
            })
            {
                var style = id;
                FontButtons.Children.Add(Choice(Loc.T(key), _settings.FontStyle == style, () => _settings.FontStyle = style));
            }
        }

        if (LiveBgButtons is not null)
        {
            LiveBgButtons.Children.Clear();
            foreach (var (id, key) in new[]
            {
                ("none", "LiveBgOff"),
                ("rain", "LiveBgRain"),
                ("lava", "LiveBgLava"),
                ("aurora", "LiveBgAurora"),
            })
            {
                var bg = id;
                LiveBgButtons.Children.Add(Choice(Loc.T(key), _settings.LiveBackground == bg, () => _settings.LiveBackground = bg));
            }
        }

        if (PositionButtons is not null)
        {
            PositionButtons.Children.Clear();
            foreach (var (id, key) in new[]
            {
                ("top-center", "PosTopCenter"),
                ("top-left", "PosTopLeft"),
                ("top-right", "PosTopRight"),
                ("bottom", "PosBottom"),
            })
            {
                var pos = id;
                PositionButtons.Children.Add(Choice(Loc.T(key), _settings.Position == pos, () =>
                {
                    _settings.Position = pos;
                    _settings.OffsetX = 0;
                    Reposition();
                    BuildV38AButtons();
                }));
            }
        }
    }

    private void ApplyV38ASettings()
    {
        Theme.ApplyFont(_settings);
        BuildV38AButtons();
        ApplyGlassBackdrop();
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
    }

    // ---------- Windows 11 translucent glass panel (Acrylic accent policy + rounded HRGN) ----------

    private void ApplyGlassBackdrop()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool want = _settings.GlassPanel;
        if (!want)
        {
            if (_glassApplied)
            {
                SetAcrylicPolicy(enable: false);
                Native.SetWindowRgn(_hwnd, IntPtr.Zero, true);
                _lastRgnW = _lastRgnH = 0;
                _glassApplied = false;
            }
            Backdrop.BorderBrush = DefaultBackdropBorder();
            return;
        }

        bool ok = SetAcrylicPolicy(enable: true);
        _glassApplied = ok;
        Backdrop.BorderBrush = GlassBackdropBorder();
        if (ok) UpdateGlassRegion();
        try { System.IO.File.AppendAllText(System.IO.Path.Combine(DynamicIsland.Core.Storage.Dir, "glass.log"), $"{DateTime.Now:HH:mm:ss.fff} SetAcrylicPolicy(true)={ok} hwnd=0x{_hwnd.ToInt64():X} rgn={_lastRgnX},{_lastRgnY},{_lastRgnW}x{_lastRgnH} r={_lastRgnR}\n"); } catch { }
    }

    private bool SetAcrylicPolicy(bool enable)
    {
        try
        {
            var policy = new Native.AccentPolicy
            {
                AccentState = enable ? Native.ACCENT_ENABLE_ACRYLICBLURBEHIND : Native.ACCENT_DISABLED,
                AccentFlags = enable ? 2 : 0,
                // AABBGGRR: dark translucent slate tint so white text remains high-contrast and readable
                GradientColor = enable ? 0x9E16120Eu : 0u,
            };
            int size = Marshal.SizeOf(policy);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new Native.WindowCompositionAttributeData
                {
                    Attribute = Native.WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size,
                };
                return Native.SetWindowCompositionAttribute(_hwnd, ref data) != 0;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch { return false; }
    }

    private void UpdateGlassRegion()
    {
        if (!_glassApplied || _hwnd == IntPtr.Zero || !IsVisible) return;
        double w = Body.ActualWidth, h = Body.ActualHeight;
        if (w <= 0 || h <= 0) return;
        try
        {
            var src = PresentationSource.FromVisual(this);
            double dpiX = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = src?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var tl = Pill.TranslatePoint(new Point(0, 0), this);
            int x = (int)Math.Round(tl.X * dpiX);
            int y = (int)Math.Round(tl.Y * dpiY);
            int pw = (int)Math.Round(w * _settings.Scale * dpiX);
            int ph = (int)Math.Round(h * _settings.Scale * dpiY);
            int radius = (int)Math.Round(Math.Min(26, h / 2) * _settings.Scale * dpiX * 2);
            if (x == _lastRgnX && y == _lastRgnY && pw == _lastRgnW && ph == _lastRgnH && radius == _lastRgnR) return;
            _lastRgnX = x; _lastRgnY = y; _lastRgnW = pw; _lastRgnH = ph; _lastRgnR = radius;
            IntPtr rgn = Native.CreateRoundRectRgn(x, y, x + pw + 1, y + ph + 1, radius, radius);
            if (rgn != IntPtr.Zero)
            {
                if (Native.SetWindowRgn(_hwnd, rgn, true) == 0)
                    Native.DeleteObject(rgn);
            }
        }
        catch { }
    }

    private static Brush? _defaultBorder, _glassBorder;
    private static Brush DefaultBackdropBorder()
    {
        if (_defaultBorder is not null) return _defaultBorder;
        var b = new LinearGradientBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x0E, 0xFF, 0xFF, 0xFF), 90);
        b.Freeze();
        return _defaultBorder = b;
    }

    private static Brush GlassBackdropBorder()
    {
        if (_glassBorder is not null) return _glassBorder;
        var b = new LinearGradientBrush(Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 90);
        b.Freeze();
        return _glassBorder = b;
    }

    // ---------- Live panel backgrounds (rain/lava/aurora) & collapsed pill weather particles ----------

    private void UpdateLiveBackgroundState()
    {
        if (PanelLiveBg is null) return;
        bool on = _expanded && _settings.LiveBackground != "none" && !EconomyActive && IsVisible;
        PanelLiveBg.Mode = on ? _settings.LiveBackground : "none";
        PanelLiveBg.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        SyncEffectsTimer();
    }

    private void UpdateWeatherParticlesState()
    {
        if (PillWeatherFx is null) return;
        string kind = "none";
        if (!_expanded && _settings.LiveWeatherPill && _settings.Weather && !EconomyActive && !HudActive && IsVisible && _forecast is { } f)
        {
            int code = f.Now.Code;
            if (code is (>= 71 and <= 77) or 85 or 86) kind = "snow";
            else if (Weather.IsRainCode(code)) kind = "rain";
        }
        PillWeatherFx.Kind = kind;
        PillWeatherFx.Visibility = kind == "none" ? Visibility.Collapsed : Visibility.Visible;
        SyncEffectsTimer();
    }

    private void SyncEffectsTimer()
    {
        bool needBg = PanelLiveBg is not null && PanelLiveBg.Visibility == Visibility.Visible;
        bool needWx = PillWeatherFx is not null && PillWeatherFx.Visibility == Visibility.Visible;
        bool needHol = HolidayFx is not null && HolidayFx.Visibility == Visibility.Visible;
        bool need = (needBg || needWx || needHol) && IsVisible && !EconomyActive;
        if (need && !_fxTimer.IsEnabled) _fxTimer.Start();
        else if (!need && _fxTimer.IsEnabled) _fxTimer.Stop();
    }

    private void TickV38AEffects()
    {
        if (!IsVisible || EconomyActive) { _fxTimer.Stop(); return; }
        bool any = false;
        if (PanelLiveBg is not null && PanelLiveBg.Visibility == Visibility.Visible)
        {
            PanelLiveBg.Step(0.045);
            any = true;
        }
        if (PillWeatherFx is not null && PillWeatherFx.Visibility == Visibility.Visible)
        {
            PillWeatherFx.Step(0.045);
            any = true;
        }
        if (HolidayFx is not null && HolidayFx.Visibility == Visibility.Visible)
        {
            HolidayFx.Step(0.045);
            any = true;
        }
        if (!any) _fxTimer.Stop();
    }

    // ---------- SMTC Shuffle & Repeat handlers ----------

    private async void OnShuffle(object sender, RoutedEventArgs e)
    {
        await _media.ToggleShuffleAsync(!_vm.ShuffleActive);
        await RefreshMediaAsync();
    }

    private async void OnRepeat(object sender, RoutedEventArgs e)
    {
        await _media.CycleRepeatAsync(_vm.RepeatMode);
        await RefreshMediaAsync();
    }

    // ---------- More hub navigation & Settings search ----------

    private void OnMoreTile(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button btn || btn.Tag is not string name) return;
        foreach (var item in Tabs.Items.OfType<System.Windows.Controls.TabItem>())
        {
            if (item.Name == name)
            {
                if (item == VpnTab && string.IsNullOrWhiteSpace(_settings.VpnScriptPath)) return;
                Tabs.SelectedItem = item;
                return;
            }
        }
    }

    private void OnBackToMore(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = MoreTab;
    }

    private void OnSettingsSearch(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        string q = (SettingsSearchBox?.Text ?? "").Trim();
        if (SettingsSearchHint is not null)
            SettingsSearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var sections = new[] { SettingsSecGeneral, SettingsSecLive, SettingsSecTools, SettingsSecPrinter, SettingsSecHealth };
        if (q.Length == 0)
        {
            for (int i = 0; i < sections.Length; i++)
            {
                if (sections[i] is null) continue;
                sections[i].Visibility = i == _settingsSection ? Visibility.Visible : Visibility.Collapsed;
                foreach (var child in sections[i].Children.OfType<FrameworkElement>())
                    child.Visibility = Visibility.Visible;
            }
            return;
        }

        foreach (var sec in sections)
        {
            if (sec is null) continue;
            bool anyCard = false;
            foreach (var card in sec.Children.OfType<FrameworkElement>())
            {
                bool match = ElementContainsText(card, q);
                card.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
                if (match) anyCard = true;
            }
            sec.Visibility = anyCard ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static bool ElementContainsText(DependencyObject root, string query)
    {
        if (root is System.Windows.Controls.TextBlock tb && !string.IsNullOrEmpty(tb.Text) &&
            tb.Text.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (root is System.Windows.Controls.ContentControl cc && cc.Content is string str &&
            str.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
            if (ElementContainsText(VisualTreeHelper.GetChild(root, i), query)) return true;
        if (root is FrameworkElement fe)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(fe))
                if (child is DependencyObject dep && ElementContainsText(dep, query)) return true;
        }
        return false;
    }
}
