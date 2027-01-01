#if SMOKE
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Core;
using DynamicIsland.Services;
using MediaState = DynamicIsland.Services.MediaState;

namespace DynamicIsland;

/// <summary>Test build only: drives the panel with real mouse input and records what reacted.</summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);

    private async Task MouseAt(Point p, uint flags = 0)
    {
        SetCursorPos((int)p.X, (int)p.Y);
        await Task.Delay(120);
        if (flags != 0) mouse_event(flags, 0, 0, 0, IntPtr.Zero);
        await Task.Delay(120);
    }

    private async Task Click(FrameworkElement element)
    {
        UpdateLayout();
        if (PresentationSource.FromVisual(element) is null) return;
        var p = element.PointToScreen(new Point(element.ActualWidth / 2, element.ActualHeight / 2));
        await MouseAt(p, 2);
        await MouseAt(p, 4);
        await Task.Delay(350);
    }

    private async Task ClickTest(string dir)
    {
        var log = new StringBuilder();
        void Check(string name, bool ok) => log.AppendLine((ok ? "PASS " : "FAIL ") + name);
        _pinned = true;
        Expand();
        await Task.Delay(900);
        var tabs = Tabs.Items.Cast<TabItem>().ToList();
        foreach (var tab in tabs.Skip(1).Append(tabs[0]))
        {
            await Click(tab);
            Check("tab " + tabs.IndexOf(tab), Tabs.SelectedItem == tab);
        }
        await Click(tabs[4]);
        await Click((FrameworkElement)ToolButtons.Children[1]);
        Check("tools sub tab", ShelfView.Visibility == Visibility.Visible);
        await Click(tabs[1]);
        await Click((FrameworkElement)TimerModes.Children[2]);
        Check("timer preset", _vm.TimerText == "05:00");
        await Click(tabs[8]);
        bool before = _settings.ExpandOnHover;
        var box = Find<CheckBox>(SettingsPanel).ElementAt(2);
        await Click(box);
        Check("settings switch", _settings.ExpandOnHover != before);
        bool mic = MicButton.IsVisible;
        Check("quick buttons visible", mic);

        double offset = _settings.OffsetX;
        var from = Panel.PointToScreen(new Point(Panel.ActualWidth - 175, 8));
        await MouseAt(from, 2);
        await MouseAt(new Point(from.X - 40, from.Y));
        await MouseAt(new Point(from.X - 90, from.Y));
        await MouseAt(new Point(from.X - 90, from.Y), 4);
        Check("drag by empty header (" + offset + " -> " + _settings.OffsetX + ")", _settings.OffsetX != offset);

        // Drag well off centre, then press "Center" and check both the offset and the real window position.
        SetPinned(true);
        if (!_expanded) { Expand(); await Task.Delay(600); }
        await Click(tabs[8]);
        await Task.Delay(300);
        var dragFrom = Panel.PointToScreen(new Point(Panel.ActualWidth - 175, 8));
        await MouseAt(dragFrom, 2);
        for (int k = 1; k <= 6; k++) await MouseAt(new Point(dragFrom.X - 50 * k, dragFrom.Y));
        await MouseAt(new Point(dragFrom.X - 300, dragFrom.Y), 4);
        await Task.Delay(400);
        Native.GetWindowRect(_hwnd, out var draggedRect);
        double draggedOffset = _settings.OffsetX;
        var centerButton = MonitorButtons.Children.OfType<Button>().FirstOrDefault(b => (b.Content as string) == Loc.T("Center"));
        if (centerButton is not null) await Click(centerButton);
        await Task.Delay(400);
        Native.GetWindowRect(_hwnd, out var centeredRect);
        var mon = TargetMonitor();
        double expectLeft = mon is null ? 0 : mon.Rect.Left + ((mon.Rect.Right - mon.Rect.Left) - Width * mon.Dpi) / 2;
        Check($"drag left moved window (offset {draggedOffset}, left {draggedRect.Left})", Math.Abs(draggedOffset) > 1 && (mon is null || draggedRect.Left < expectLeft - 20));
        Check($"center button found", centerButton is not null);
        Check($"center resets OffsetX ({_settings.OffsetX})", Math.Abs(_settings.OffsetX) < 0.01);
        Check($"center moves window back (left {centeredRect.Left}, expected {expectLeft:0})", Math.Abs(centeredRect.Left - expectLeft) <= 2);
        // HUD corner pins the window to the left edge: centre must still bring it back.
        _settings.GameMode = true; _settings.GameHud = true; _settings.HudCorner = true;
        await Task.Delay(400);
        Native.GetWindowRect(_hwnd, out var hudRect);
        BuildSettingsButtons();
        centerButton = MonitorButtons.Children.OfType<Button>().FirstOrDefault(b => (b.Content as string) == Loc.T("Center"));
        if (centerButton is not null) await Click(centerButton);
        await Task.Delay(400);
        Native.GetWindowRect(_hwnd, out var hudCentered);
        Check($"center works from HUD corner (hud left {hudRect.Left} -> {hudCentered.Left})", Math.Abs(hudCentered.Left - expectLeft) <= 2 && Math.Abs(_settings.OffsetX) < 0.01);
        _settings.GameMode = false;
        await Task.Delay(300);

        SetPinned(false);
        await Click(PinButton);
        Check("pin on", _pinned);
        await Click(PinButton);
        Check("pin off", !_pinned);
        SetPinned(true);

        await Click(tabs[0]);
        Shot(dir, "home");
        var bar = VolumeSlider.PointToScreen(new Point(VolumeSlider.ActualWidth * 0.3, VolumeSlider.ActualHeight / 2));
        await MouseAt(bar, 2); await MouseAt(bar, 4);
        Check("volume slider (" + VolumeSlider.Value + ")", Math.Abs(VolumeSlider.Value - 30) < 8);
        await Click(SpeakerButton);
        Check("speaker button, device " + (CoreAudio.GetVolume() is not null) + ": " + _vm.Status, _vm.Status.Length > 0);
        var song = new MediaState("Video title", "Channel", "Google Chrome", true, true, true, null, TimeSpan.FromSeconds(62), TimeSpan.FromSeconds(200));
        ShowMedia(song);
        await Task.Delay(700);
        Shot(dir, "home-video");
        Check("no lyrics hides block, height " + Panel.Height, !_vm.LyricsEnabled);
        await MouseAt(SeekArea.PointToScreen(new Point(SeekArea.ActualWidth / 2, SeekArea.ActualHeight / 2)), 2);
        await MouseAt(SeekArea.PointToScreen(new Point(SeekArea.ActualWidth / 2, SeekArea.ActualHeight / 2)), 4);
        Check("seek click handled without a session", _vm.Status == Loc.T("NoSeek"));
        ShowMedia(null);

        await Click(tabs[4]);
        ShowTool(0);
        Remember("alpha one"); Remember("beta two");
        await Click(ClipSearch);
        ClipSearch.Text = "alp";
        Check("clip search", ClipSearch.IsKeyboardFocused && System.Windows.Data.CollectionViewSource.GetDefaultView(_vm.Clips).Cast<object>().Count() == 1);
        ClipSearch.Text = "";
        await Click(PickerButton);
        await Task.Delay(700);
        Check("eyedropper opens", DynamicIsland.Services.ScreenPicker.IsOpen);
        await MouseAt(new Point(100, 600), 2); await MouseAt(new Point(100, 600), 4);
        await Task.Delay(900);
        Check("eyedropper picked " + _settings.LastColor, !DynamicIsland.Services.ScreenPicker.IsOpen && _settings.LastColor.Length == 7 && _expanded);
        _pinned = true;
        await Click(tabs[4]);
        Shot(dir, "tools");

        for (int i = 6; i < 9; i++) { await Click(tabs[i]); Shot(dir, "t" + i); }
        await Click(tabs[2]); Check("tab after extras", Tabs.SelectedItem == tabs[2]);
        Shot(dir, "dnd");

        var header = Panel.PointToScreen(new Point(Panel.ActualWidth - 175, 8));
        await MouseAt(header, 8); await MouseAt(header, 0x10);
        await Task.Delay(300);
        Check("context menu", _menuOpen);
        System.Windows.Input.Mouse.Capture(null);
        await MouseAt(new Point(100, 700), 2); await MouseAt(new Point(100, 700), 4);
        await Task.Delay(400);
        _menuOpen = false;

        if (!_expanded) Expand();
        await Task.Delay(500);
        _pinned = true;
        await Click(CollapseButton);
        Check("collapse button", !_expanded && !_pinned);
        await Task.Delay(500);
        _settings.ExpandOnHover = false;
        await MouseAt(Pill.PointToScreen(new Point(Pill.ActualWidth / 2, 18)));
        mouse_event(0x800, 0, 0, 120, IntPtr.Zero);
        await Task.Delay(400);
        Check("wheel shows volume in pill", _toast && ToastHud.Visibility == Visibility.Visible);
        Shot(dir, "toast");
        await Task.Delay(1500);
        Check("toast goes away", !_toast && ToastHud.Visibility == Visibility.Collapsed);
        _settings.ExpandOnHover = true;
        await MouseAt(new Point(100, 700));
        await MouseAt(Pill.PointToScreen(new Point(Pill.ActualWidth / 2, 18)));
        await Task.Delay(800);
        Check("hover expands", _expanded);
        await MouseAt(new Point(100, 700));
        await Task.Delay(1500);
        Check("leaving collapses", !_expanded);
        foreach (var mode in new[] { "grass", "wave" })
        {
            _settings.Visualizer = mode;
            if (_expanded) { _pinned = false; Collapse(); }
            await Task.Delay(600);
            for (int k = 0; k < 30; k++) { Grass.Step(0.9); await Task.Delay(16); }
            Shot(dir, "vis-collapsed-" + mode);
            Check($"collapsed {mode}: grass bottom aligned, h={Grass.ActualHeight}, top={Grass.TranslatePoint(new Point(), Body).Y:0}, body h={Body.ActualHeight:0}",
                Math.Abs(Grass.ActualHeight - 10) < 0.5 && Grass.TranslatePoint(new Point(), Body).Y >= Body.ActualHeight - 10.5 && Body.ClipToBounds && Grass.ClipToBounds && Body.Clip is not null);
            _pinned = true; Expand();
            await Task.Delay(700);
            for (int k = 0; k < 30; k++) { Grass.Step(0.9); await Task.Delay(16); }
            Shot(dir, "vis-expanded-" + mode);
            Check($"expanded {mode}: grass bottom aligned, h={Grass.ActualHeight}, top={Grass.TranslatePoint(new Point(), Body).Y:0}, body h={Body.ActualHeight:0}",
                Math.Abs(Grass.ActualHeight - 20) < 0.5 && Grass.TranslatePoint(new Point(), Body).Y >= Body.ActualHeight - 20.5);
            var heights = new List<double>();
            foreach (var t in tabs) { Tabs.SelectedItem = t; await Task.Delay(350); heights.Add(Pill.ActualHeight); }
            Check($"steady height across tabs ({string.Join(",", heights.Select(h => h.ToString("0")))})", heights.Max() - heights.Min() < 1);
        }
        _settings.Visualizer = "grass";
        File.WriteAllText(Path.Combine(dir, "clicks.txt"), log.ToString());
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }
}
#endif
