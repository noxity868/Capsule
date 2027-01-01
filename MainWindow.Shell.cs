using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Window behaviour: placement, expand/collapse, dragging, tray, hotkeys, full screen detection.</summary>
public partial class MainWindow
{
    private const double CanvasWidth = 600, CanvasHeight = 524, PanelWidth = 560, CompactHeight = 36;

    private sealed record MonitorData(IntPtr Handle, Native.RECT Rect, bool Primary, double Dpi, string Device);

    private readonly DispatcherTimer _hoverDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _fullscreen = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private IntPtr _hwnd, _previousForeground;
    private TrayIcon? _tray;
    private uint _taskbarCreated;
    private bool _expanded, _pinned, _userHidden, _fullscreenHidden, _waitForPointer, _menuOpen, _shellClosed;
    private DateTime _lastInside;
    private bool _pressed, _dragging, _pressedCompact;
    private Native.POINT _pressPoint;
    private double _pressCenter;
    private List<MonitorData> _dragMonitors = new();
    private int _dragMonitor = -1;
    private double _dragOffset;
    private bool _dragMoved;

    private void InitShell()
    {
        SourceInitialized += OnSourceInitialized;
        Closing += (_, e) => { if (!_shellClosed) { e.Cancel = true; SetUserHidden(true); } }; // Alt+F4 hides to tray

        Pill.MouseEnter += (_, _) => { if (_settings.ExpandOnHover && !_expanded && !_pressed && !_noHover && _toastAction is null) _hoverDelay.Start(); };
        Pill.MouseLeave += (_, _) => _hoverDelay.Stop();
        _hoverDelay.Tick += (_, _) => { _hoverDelay.Stop(); if (CursorOverPill() && !_pressed && !_noHover && _toastAction is null && !_shotShown && !_healthShown && !DownloadBadge.IsMouseOver && !MediaDownload.IsMouseOver && !PillTimerBadge.IsMouseOver && !MediaTimerBadge.IsMouseOver && !GameSummaryHud.IsMouseOver) { Expand(); _openedByHover = true; _openedAt = DateTime.UtcNow; } };
        _watch.Tick += (_, _) => WatchPointer();
        _fullscreen.Tick += (_, _) => CheckFullscreen();
        Deactivated += (_, _) => { if (_expanded && !_pinned && !_menuOpen && !_draggingOut && !CursorOverPill()) Collapse(); };
        PreviewKeyDown += (_, e) =>
        {
            if (HandleHotkeyRecordKey(e)) return;
            if (e.Key == Key.Escape && SearchOverlay.Visibility == Visibility.Visible) { e.Handled = true; CloseSearch(); return; }
            if (e.Key == Key.Escape && _expanded) { SetPinned(false); Collapse(); }
        };

        Body.SizeChanged += (_, _) => UpdateShape();

        Compact.MouseLeftButtonDown += (_, e) => BeginPress(Compact, true, e);
        Panel.MouseLeftButtonDown += (_, e) => { if (e.GetPosition(Panel).Y < 50 && !IsOnControl(e.OriginalSource as DependencyObject)) BeginPress(Panel, false, e); };
        foreach (var handle in new FrameworkElement[] { Compact, Panel })
        {
            handle.MouseMove += (_, e) => DragMoveIsland(e);
            handle.MouseLeftButtonUp += (s, _) => EndPress((FrameworkElement)s);
            handle.LostMouseCapture += (_, _) => FinishDrag();
        }
    }

    /// <summary>True when a press landed on something clickable, which must not start a window drag.</summary>
    private static bool IsOnControl(DependencyObject? node)
    {
        while (node is not null)
        {
            if (node is ButtonBase or TabItem or TextBox or Slider or ScrollBar) return true;
            node = node is Visual ? VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return false;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        // Tool window: not listed in Alt+Tab.
        var style = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr(style | Native.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        try { _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated"); _tray = new TrayIcon(_hwnd); }
        catch (Exception ex) { Storage.Log(ex); }

        try { ReRegisterHotkeys(); }
        catch (Exception ex) { Storage.Log(ex); }

        try { Native.AddClipboardFormatListener(_hwnd); }
        catch (Exception ex) { Storage.Log(ex); }

        try { RegisterUsb(); }
        catch (Exception ex) { Storage.Log(ex); }

        Reposition();
        _fullscreen.Start();
    }

    private void DisposeShell()
    {
        _shellClosed = true;
        _fullscreen.Stop();
        _watch.Stop();
        DisposeLive();
        DisposeMotion();
        DisposePlus();
        DisposeHealth();
        try
        {
            for (int id = 1; id <= 5; id++) Native.UnregisterHotKey(_hwnd, id);
            Native.RemoveClipboardFormatListener(_hwnd);
            _tray?.Dispose();
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY)
        {
            int hkId = wParam.ToInt32();
            if (hkId == 1) ToggleExpand();
            else if (hkId == 2) SetUserHidden(!_userHidden);
            else if (hkId == 3) TranslateClipboard();
            else if (hkId == 4) _ = RunOcrAsync();
            else if (hkId == 5) OpenSearch();
            handled = true;
        }
        else if (msg == Native.WM_CLIPBOARDUPDATE) QueueClipboardRead();
        else if (msg == 0x0219) OnDeviceChange(wParam.ToInt32(), lParam);        // WM_DEVICECHANGE
        else if (msg == 0x0218) { if (wParam.ToInt32() == 0x000A) OnPowerChange(); } // WM_POWERBROADCAST
        else if (msg == Native.WM_DISPLAYCHANGE) Dispatcher.BeginInvoke(() => { Reposition(); BuildSettingsButtons(); });
        else if (msg == TrayIcon.CallbackMessage)
        {
            int mouse = lParam.ToInt32() & 0xFFFF;
            if (mouse == 0x0202) Summon();            // left button up
            else if (mouse == 0x0205) ShowTrayMenu(); // right button up
            handled = true;
        }
        else if (_taskbarCreated != 0 && msg == (int)_taskbarCreated) _tray?.Add();
        return IntPtr.Zero;
    }

    private void ShowTrayMenu()
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        void Item(string key, Action action)
        {
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Item("TrayToggle", () => SetUserHidden(IsVisible));
        Item("TraySettings", () => { Summon(); Tabs.SelectedItem = SettingsTab; });
        Item("TrayExit", Exit);
        _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        Native.SetForegroundWindow(_hwnd); // so the menu closes on an outside click
        menu.IsOpen = true;
    }

    // ---------- visibility ----------

    public void Summon()
    {
        _userHidden = false;
        _fullscreenHidden = false;
        UpdateVisibility();
        var foreground = Native.GetForegroundWindow();
        if (foreground != _hwnd) _previousForeground = foreground;
        _waitForPointer = true;
        Expand();
        Activate();
        Native.SetForegroundWindow(_hwnd);
    }

    private void ToggleExpand()
    {
        if (!IsVisible || !_expanded) { Summon(); return; }
        SetPinned(false);
        Collapse();
        // Give the keyboard back, e.g. to a game.
        if (Native.GetForegroundWindow() == _hwnd && _previousForeground != IntPtr.Zero) Native.SetForegroundWindow(_previousForeground);
    }

    private void SetUserHidden(bool hidden)
    {
        _userHidden = hidden;
        if (hidden) Collapse();
        else _fullscreenHidden = false;
        UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        bool visible = !_userHidden && !_fullscreenHidden && !_picking;
        if (visible == IsVisible) return;
        if (visible) { Show(); Reposition(); RestoreTopmostIfLost(); }
        else Hide();
        UpdateCompact();
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
        UpdateHolidayState();
    }

    private void CheckFullscreen()
    {
        bool hide = false;
        try
        {
            // Game mode decides on its own: HUD over the game, or out of the way.
            if (HudActive) hide = false;
            else hide = _settings.HideInFullscreen && IsFullscreenAppActive();
        }
        catch (Exception ex) { Storage.Log(ex); }
        if (hide == _fullscreenHidden) return;
        _fullscreenHidden = hide;
        if (hide) Collapse();
        UpdateVisibility();
    }

    private bool IsFullscreenAppActive()
    {
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero || window == _hwnd || window == Native.GetShellWindow() || window == Native.GetDesktopWindow()) return false;
        Native.GetWindowThreadProcessId(window, out var pid);
        if (pid == Environment.ProcessId) return false;

        var name = new StringBuilder(128);
        Native.GetClassName(window, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow" or "Windows.UI.Core.CoreWindow")
            return false;

        var monitor = TargetMonitor();
        if (monitor is null || Native.MonitorFromWindow(window, 2) != monitor.Handle) return false;
        if (Native.SHQueryUserNotificationState(out var state) == 0 && state == 3) return true; // exclusive Direct3D

        if (!Native.GetWindowRect(window, out var r)) return false;
        var m = monitor.Rect;
        if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return false;
        // An ordinary maximised window can cover the screen when the taskbar auto-hides.
        var style = Native.GetWindowLongPtr(window, Native.GWL_STYLE).ToInt64();
        return !(Native.IsZoomed(window) && (style & Native.WS_CAPTION) == Native.WS_CAPTION);
    }

    /// <summary>
    /// v3.5.1: never re-assert HWND_TOPMOST periodically. Doing so every second moved the island above other
    /// topmost overlays (e.g. the desktop cat pet), which then pushed itself back up: the pet flickered and its
    /// body disappeared behind the island. Topmost is set once at init (Topmost="True"); we only recover it
    /// if Windows actually dropped WS_EX_TOPMOST (e.g. after an exclusive fullscreen game), once per transition.
    /// </summary>
    private void RestoreTopmostIfLost()
    {
        if (_hwnd == IntPtr.Zero || !IsVisible || _menuOpen) return;
        const long WS_EX_TOPMOST = 0x00000008;
        if ((Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64() & WS_EX_TOPMOST) != 0) return;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    // ---------- placement ----------

    private static List<MonitorData> Monitors()
    {
        var list = new List<MonitorData>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr handle, IntPtr _, ref Native.RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfo(handle, ref info))
            {
                double dpi = 1;
                try { if (Native.GetDpiForMonitor(handle, 0, out var x, out _) == 0) dpi = x / 96.0; } catch { }
                list.Add(new MonitorData(handle, info.rcMonitor, (info.dwFlags & 1) != 0, dpi, info.szDevice));
            }
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private MonitorData? TargetMonitor() => TargetMonitor(Monitors());

    private MonitorData? TargetMonitor(List<MonitorData> all)
    {
        if (_settings.Monitor >= 0 && _settings.Monitor < all.Count) return all[_settings.Monitor];
        return all.FirstOrDefault(m => m.Primary) ?? all.FirstOrDefault();
    }

    private void Reposition()
    {
        if (_hwnd == IntPtr.Zero || TargetMonitor() is not { } m) return;
        double width = Width * m.Dpi, monitorWidth = m.Rect.Right - m.Rect.Left;
        double limit = Math.Max(0, (monitorWidth - width) / 2);
        double offset = Math.Clamp(_settings.OffsetX * m.Dpi, -limit, limit);
        int x = (int)Math.Round(m.Rect.Left + (monitorWidth - width) / 2 + offset);
        Pill.HorizontalAlignment = HudActive && _settings.HudCorner ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Pill.Margin = new Thickness(HudActive && _settings.HudCorner ? 10 : 0, 0, 0, 0);
        if (HudActive && _settings.HudCorner) x = m.Rect.Left;
        int y = (int)Math.Round(m.Rect.Top + _settings.TopOffset * m.Dpi);
        // v3.5.1: moving/resizing never changes z-order, so other topmost windows keep their place above us.
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void ApplyScale()
    {
        Root.LayoutTransform = new ScaleTransform(_settings.Scale, _settings.Scale);
        Width = CanvasWidth * _settings.Scale;
        Height = CanvasHeight * _settings.Scale;
        Reposition();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(Reposition);
    }

    // ---------- dragging ----------

    private void BeginPress(FrameworkElement handle, bool compact, MouseButtonEventArgs e)
    {
        // Enumerate monitors once per press; the move handler works from this cache.
        _dragMonitors = Monitors();
        if (TargetMonitor(_dragMonitors) is not { } m) return;
        _hoverDelay.Stop();
        _pressed = true;
        _dragging = false;
        _dragMoved = false;
        _pressedCompact = compact;
        Native.GetCursorPos(out _pressPoint);
        // Start from where the window really is (the HUD corner overrides the stored offset).
        if (_hwnd != IntPtr.Zero && Native.GetWindowRect(_hwnd, out var wr)) _pressCenter = wr.Left + Width * m.Dpi / 2;
        else _pressCenter = (m.Rect.Left + m.Rect.Right) / 2.0 + _settings.OffsetX * m.Dpi;
        _dragOffset = _settings.OffsetX;
        _dragMonitor = _settings.Monitor;
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void DragMoveIsland(MouseEventArgs e)
    {
        if (!_pressed || e.LeftButton != MouseButtonState.Pressed) return;
        Native.GetCursorPos(out var p);
        if (!_dragging && Math.Abs(p.X - _pressPoint.X) < 6 && Math.Abs(p.Y - _pressPoint.Y) < 6) return;
        _dragging = true;

        var all = _dragMonitors;
        int index = all.FindIndex(m => p.X >= m.Rect.Left && p.X < m.Rect.Right && p.Y >= m.Rect.Top && p.Y < m.Rect.Bottom);
        if (index < 0) return;
        var target = all[index];
        double middle = (target.Rect.Left + target.Rect.Right) / 2.0;
        double center = _pressCenter + (p.X - _pressPoint.X);
        double offset = (center - middle) / target.Dpi;
        double limit = Math.Max(0, ((target.Rect.Right - target.Rect.Left) / target.Dpi - Width) / 2);
        offset = Math.Clamp(offset, -limit, limit);
        if (Math.Abs(offset) < 16) offset = 0; // snap to the centre
        _dragMonitor = target.Primary ? -1 : index;
        _dragOffset = offset;
        _dragMoved = true;

        // Move the OS window directly: no settings mutation, no PropertyChanged, no Reposition, no disk I/O.
        double width = Width * target.Dpi, monitorWidth = target.Rect.Right - target.Rect.Left;
        int x = (int)Math.Round(middle - width / 2 + offset * target.Dpi);
        int y = (int)Math.Round(target.Rect.Top + _settings.TopOffset * target.Dpi);
        if (_hwnd != IntPtr.Zero)
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    /// <summary>Commits the dragged position once, when the button is released or capture is lost.</summary>
    private void FinishDrag()
    {
        bool moved = _dragging && _dragMoved;
        _pressed = _dragging = false;
        if (!moved) return;
        _dragMoved = false;
        double offset = _dragOffset;
        if (HudActive && _settings.HudCorner)
        {
            // The HUD pill sits at the left edge of the window: keep it where the user dropped it once it is centred again.
            _settings.HudCorner = false;
            var target = _dragMonitors.FirstOrDefault(m => (m.Primary && _dragMonitor < 0) || _dragMonitors.IndexOf(m) == _dragMonitor) ?? _dragMonitors.FirstOrDefault();
            if (target is not null)
            {
                double shift = (Pill.Margin.Left + Pill.ActualWidth / 2 - CanvasWidth / 2) * _settings.Scale;
                double limit = Math.Max(0, ((target.Rect.Right - target.Rect.Left) / target.Dpi - Width) / 2);
                offset = Math.Clamp(offset + shift, -limit, limit);
            }
        }
        Pill.HorizontalAlignment = HorizontalAlignment.Center;
        Pill.Margin = new Thickness(0);
        _settings.Monitor = _dragMonitor;
        _settings.OffsetX = offset;
        Reposition();
        Storage.Save("settings.json", _settings);
    }

    /// <summary>"Center": always snaps back to the exact horizontal centre, even if the stored offset is already 0.</summary>
    private void CenterIsland()
    {
        if (_settings.HudCorner) _settings.HudCorner = false; // HUD corner pins the window to the left edge
        _settings.OffsetX = 0;
        Pill.HorizontalAlignment = HudActive && _settings.HudCorner ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        Reposition();
        Storage.Save("settings.json", _settings);
        BuildSettingsButtons();
    }

    private void EndPress(FrameworkElement handle)
    {
        bool click = _pressed && !_dragging && _pressedCompact;
        bool moved = _dragging && _dragMoved;
        handle.ReleaseMouseCapture(); // raises LostMouseCapture, which commits a drag
        if (moved && _dragMoved) FinishDrag();
        _pressed = _dragging = false;
        if (!click) return;
        if (_toast && _toastAction is { } action)
        {
            _toastAction = null;
            _toast = false;
            action();
            UpdateCompact();
            return;
        }
        _waitForPointer = false;
        Expand();
    }

    // ---------- expand / collapse ----------

    private bool CursorOverPill()
    {
        try
        {
            if (!IsVisible || !Native.GetCursorPos(out var p)) return false;
            var local = Pill.PointFromScreen(new Point(p.X, p.Y));
            return local.X >= -8 && local.Y >= -12 && local.X <= Pill.ActualWidth + 8 && local.Y <= Pill.ActualHeight + 8;
        }
        catch { return false; }
    }

    private void WatchPointer()
    {
        bool typing = IsActive && Keyboard.FocusedElement is TextBox;
        bool inside = CursorOverPill();
        if (inside) _waitForPointer = false;
        // Opened from the keyboard or tray: stay until the pointer has visited or focus moves away.
        if (inside || typing || _pinned || _menuOpen || _draggingOut || _waitForPointer || Mouse.LeftButton == MouseButtonState.Pressed || _pressed)
        {
            _lastInside = DateTime.UtcNow;
            return;
        }
        if (DateTime.UtcNow - _lastInside > TimeSpan.FromMilliseconds(750)) Collapse();
    }

    private void Expand()
    {
        _hoverDelay.Stop();
        _lastInside = DateTime.UtcNow;
        if (_expanded) return;
        _expanded = true;
        _openedByHover = false;
        _toast = false;
        _toastAction = null;
        _watch.Start();

        BeginTransition("expand");
        Panel.Visibility = Visibility.Visible;
        Panel.IsHitTestVisible = true;
        Compact.IsHitTestVisible = false;
        ShowSelectedTabContent();
        Grass.Height = 20;
        Panel.Height = PanelTargetHeight();

        // Pre-position panel before fade so there is zero frame flash.
        if (Panel.RenderTransform is TranslateTransform pt)
        {
            pt.BeginAnimation(TranslateTransform.YProperty, null);
            pt.Y = 10;
        }
        Panel.BeginAnimation(OpacityProperty, null);
        Panel.Opacity = 0;

        SpringTo(WidthProperty, PanelWidth, false);
        SpringTo(HeightProperty, Panel.Height, false);

        var settleEase = new ExponentialEase { Exponent = 4.5, EasingMode = EasingMode.EaseOut };
        Fade(Panel, 1, 190, 0);
        var rise = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(210))
        {
            BeginTime = TimeSpan.FromMilliseconds(30),
            EasingFunction = settleEase
        };
        Timeline.SetDesiredFrameRate(rise, 60);
        Panel.RenderTransform.BeginAnimation(TranslateTransform.YProperty, rise);

        Fade(Compact, 0, 110, 0, () => { if (_expanded) Compact.Visibility = Visibility.Hidden; });
        QueueExpandRefresh();
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
    }

    private void Collapse()
    {
        if (!_expanded) return;
        _expanded = false;
        BeginTransition("collapse");
        _waitForPointer = false;
        _watch.Stop();
        OnTasksHidden();
        Keyboard.ClearFocus();
        Grass.Height = 10;

        Panel.IsHitTestVisible = false;
        Compact.Visibility = Visibility.Visible;
        Compact.IsHitTestVisible = true;
        SpringTo(WidthProperty, CompactWidth(), false);
        SpringTo(HeightProperty, CompactHeight, false);

        var dropEase = new CubicEase { EasingMode = EasingMode.EaseIn };
        var drop = new DoubleAnimation(0, 6, TimeSpan.FromMilliseconds(130)) { EasingFunction = dropEase };
        Timeline.SetDesiredFrameRate(drop, 60);
        Panel.RenderTransform.BeginAnimation(TranslateTransform.YProperty, drop);
        Fade(Panel, 0, 130, 0, () => { if (!_expanded) Panel.Visibility = Visibility.Hidden; });
        Fade(Compact, 1, 190, 75);
        UpdateCompact();
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
    }

    private double CompactWidth()
    {
        if (HudActive) return Math.Clamp(Math.Ceiling((Desired(Hud) + 32) / 16) * 16, 260, 560); // ONLY 4 values in games
        if (_gameSummaryShown) return Math.Clamp(Desired(GameSummaryHud) + 28, 300, 580);
        if (_healthShown) return Math.Clamp(Desired(HealthHud) + 28, 260, 580);
        if (_shotShown) return Math.Clamp(Desired(ShotHud) + 28, 300, 580);
        if (_toast) return Math.Clamp(Desired(ToastHud) + (_toastIconName is "Layout" or "Caps" or "CapsOff" ? 76 : 40), 150, 560);
        if (_call is not null) return Math.Clamp(Desired(CallHud) + 44, 220, 520);
        if (_vm.Playing)
        {
            double w = (_download is null ? 340 : 430) + (_bambuBadge ? 112 : 0) + (TimerPillActive ? (_pillTimerHover ? 105 : 58) : 0);
            return Math.Min(580, w);
        }
        // Alone, the clock sits in the exact middle; with timer or badges the row moves clear of the sun.
        bool extras = TimerPillActive || _download is not null || _bambuBadge || PillWeather.Visibility == Visibility.Visible || CompactMicDot.Visibility == Visibility.Visible || PillNet.Visibility == Visibility.Visible;
        IdleRow.HorizontalAlignment = extras ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        IdleRow.Margin = extras ? new Thickness(SunColumn, 0, 0, 0) : new Thickness(0);
        double width = TimerPillActive ? 156 : 126;
        if (extras) width = Math.Max(width, Math.Ceiling((Desired(IdleRow) + 16) / 10) * 10);
        return Math.Min(580, width);
    }

    private static double Desired(FrameworkElement element)
    {
        element.InvalidateMeasure();
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return element.DesiredSize.Width;
    }

    private const double SunColumn = 36;
    private double _compactTarget;
    private bool? _night;

    private static readonly Brush SunGlow = Glow(Color.FromArgb(0x62, 0xFF, 0x74, 0x38));
    private static readonly Brush MoonGlow = Glow(Color.FromArgb(0x50, 0x86, 0x9C, 0xFF));

    /// <summary>Soft falloff measured from the reference: fast near the orb, a long faint tail.</summary>
    private static Brush Glow(Color centre)
    {
        var brush = new RadialGradientBrush();
        foreach (var (offset, strength) in new[] { (0.0, 1.0), (0.17, 0.78), (0.28, 0.50), (0.40, 0.28), (0.52, 0.15), (0.64, 0.08), (0.78, 0.035), (1.0, 0.0) })
            brush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(centre.A * strength), centre.R, centre.G, centre.B), offset));
        brush.Freeze();
        return brush;
    }

    private void UpdateCompact()
    {
        bool hud = HudActive;
        bool summary = !hud && _gameSummaryShown;
        bool health = !hud && !summary && _healthShown;
        bool usb = !hud && !summary && !health && _usbHudShown;
        bool shot = !hud && !summary && !health && !usb && _shotShown;
        bool toast = !hud && !summary && !health && !usb && !shot && _toast;
        bool call = !hud && !summary && !health && !usb && !shot && !toast && _call is not null;
        GameSummaryHud.Visibility = summary ? Visibility.Visible : Visibility.Collapsed;
        HealthHud.Visibility = health ? Visibility.Visible : Visibility.Collapsed;
        if (UsbHud is not null) UsbHud.Visibility = usb ? Visibility.Visible : Visibility.Collapsed;
        ShotHud.Visibility = shot ? Visibility.Visible : Visibility.Collapsed;
        ToastHud.Visibility = toast ? Visibility.Visible : Visibility.Collapsed;
        Hud.Visibility = hud ? Visibility.Visible : Visibility.Collapsed;
        CallHud.Visibility = call ? Visibility.Visible : Visibility.Collapsed;
        bool plain = !hud && !summary && !call && !toast && !shot && !usb && !health;
        CompactMain.Visibility = plain && !_vm.Playing ? Visibility.Visible : Visibility.Collapsed;
        MediaPill.Visibility = plain && _vm.Playing ? Visibility.Visible : Visibility.Collapsed;
        MediaDownload.Visibility = _download is null ? Visibility.Collapsed : Visibility.Visible;

        bool timerPill = !hud && TimerPillActive;
        PillClockText.Visibility = timerPill ? Visibility.Collapsed : Visibility.Visible;
        PillTimerBadge.Visibility = timerPill ? Visibility.Visible : Visibility.Collapsed;
        MediaClockText.Visibility = timerPill ? Visibility.Collapsed : Visibility.Visible;
        MediaTimerBadge.Visibility = timerPill ? Visibility.Visible : Visibility.Collapsed;
        if (!timerPill)
        {
            _pillTimerHover = false;
            PillTimerControls.Visibility = Visibility.Collapsed;
            MediaTimerControls.Visibility = Visibility.Collapsed;
        }
        if (!timerPill)
        {
            if (string.IsNullOrEmpty(_vm.PillClock)) _vm.PillClock = DateTime.Now.ToString("HH:mm");
            PillClockText.Opacity = 1;
            IdleRow.Opacity = 1;
        }
        // Keep the in-game pill strictly to the 4 HUD values (hide grass visualizer while collapsed in game).
        Grass.Visibility = _settings.Visualizer == "none" || (hud && !_expanded) ? Visibility.Collapsed : Visibility.Visible;
        // Moon at night and in do-not-disturb, sun during the day.
        bool moon = _settings.DoNotDisturb || DateTime.Now.Hour is < 7 or >= 18;
        if (_night != moon)
        {
            _night = moon;
            OrbMoon.Visibility = Stars.Visibility = moon ? Visibility.Visible : Visibility.Collapsed;
            OrbSun.Visibility = moon ? Visibility.Collapsed : Visibility.Visible;
            OrbGlow.Fill = moon ? MoonGlow : SunGlow;
        }
        Backdrop.Opacity = _settings.DoNotDisturb && !_expanded ? 0.72 : 1;

        double width = CompactWidth();
        if (!_expanded && Math.Abs(width - _compactTarget) > 1)
            SpringTo(WidthProperty, width, true);
        _compactTarget = width;
        AnimateFace();
    }

    private RectangleGeometry? _bodyClip;

    private void UpdateShape()
    {
        double w = Body.ActualWidth, h = Body.ActualHeight;
        if (w <= 0 || h <= 0) return;
        // 18 on the pill, easing to 26 as it grows into the panel.
        double radius = Math.Min(h / 2, 18 + 8 * Math.Clamp((h - CompactHeight) / 160, 0, 1));
        Backdrop.CornerRadius = new CornerRadius(radius);
        if (_bodyClip is null) { _bodyClip = new RectangleGeometry(); Body.Clip = _bodyClip; }
        _bodyClip.Rect = new Rect(0, 0, w, h);
        _bodyClip.RadiusX = _bodyClip.RadiusY = radius;
        Canvas.SetLeft(Panel, (w - Panel.Width) / 2);
        UpdateGlassRegion();
    }

    private static void Animate(FrameworkElement element, DependencyProperty property, double to, int ms, IEasingFunction? ease = null)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease ?? new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(animation, 60);
        element.BeginAnimation(property, animation);
    }

    private static void Fade(UIElement element, double to, int ms, int delay, Action? done = null)
    {
        var animation = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        Timeline.SetDesiredFrameRate(animation, 60);
        if (done is not null) animation.Completed += (_, _) => done();
        element.BeginAnimation(OpacityProperty, animation);
    }

    private void OnCollapse(object sender, RoutedEventArgs e)
    {
        SetPinned(false);
        Collapse();
    }
}
