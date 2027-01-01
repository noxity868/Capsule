using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow
{
    private HealthWatcher? _health;
    private readonly DispatcherTimer _healthTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _healthWatch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Queue<HealthAlert> _healthQueue = new();
    private readonly GameDetector _healthGames = new();
    private HealthAlert? _healthAlert;
    private bool _healthShown;
    private bool _healthWasDown;
    private bool _healthGame;
    private DateTime _healthShownAt;
    private DateTime _healthGameChecked;

    private void InitHealth()
    {
        _healthTimer.Tick += (_, _) => { _healthTimer.Stop(); HideHealthAlert(false); };
        _healthWatch.Tick += (_, _) => WatchHealthClicks();
        var watcher = new HealthWatcher
        {
            DiskEnabled = () => _settings.DiskAlertEnabled,
            LoadEnabled = () => _settings.LoadAlertEnabled,
            DiskThresholdGb = () => _settings.DiskAlertGb,
            LoadThreshold = () => _settings.LoadAlertPercent,
            Quiet = GameQuiet,
        };
        watcher.Alert += a => Dispatcher.BeginInvoke(() => QueueHealthAlert(a));
        _health = watcher;
        ApplyHealthSettings();
    }

    private void DisposeHealth()
    {
        _healthTimer.Stop();
        _healthWatch.Stop();
        _health?.Dispose();
        _health = null;
    }

    /// <summary>Quiet while Auto Game Mode (or our own check, when that mode is off) sees a running game.</summary>
    private bool GameQuiet()
    {
        if (!_settings.HealthQuietInGames) return false;
        if (_settings.AutoGameMode) return _gameRunning;
        if ((DateTime.UtcNow - _healthGameChecked).TotalSeconds > 5)
        {
            _healthGameChecked = DateTime.UtcNow;
            try { _healthGame = _healthGames.Detect(_hwnd); } catch { _healthGame = false; }
        }
        return _healthGame;
    }

    private void ApplyHealthSettings()
    {
        bool ru = Ru;
        if (_settings.DiskAlertEnabled) _health?.RecheckDisks();
        HealthSettingsTitle.Text = global::DynamicIsland.Core.Loc.T("S_DiskAndLoadMonitoring_387d8f9a2d");
        DiskAlertBox.Content = global::DynamicIsland.Core.Loc.T("S_WarnAboutLowDisk_fa245983b0");
        DiskThresholdLabel.Text = global::DynamicIsland.Core.Loc.T("S_FreeSpaceThreshold_bcce1c3c45");
        LoadAlertBox.Content = global::DynamicIsland.Core.Loc.T("S_WarnAboutHighCPU_ea71eb280a");
        LoadThresholdLabel.Text = global::DynamicIsland.Core.Loc.T("S_LoadThreshold_b662c3d7cc");
        HealthQuietBox.Content = global::DynamicIsland.Core.Loc.T("S_DoNotDisturbWhile_00ba9afa5d");
        HealthHint.Text = global::DynamicIsland.Core.Loc.T("S_WindowsSystemProcessesAre_2111a5cf4f");
        HealthCloseButton.ToolTip = global::DynamicIsland.Core.Loc.T("S_Dismiss_70afe9eff3");
        DiskThresholdButtons.Children.Clear();
        foreach (var gb in new[] { 5, 10, 20 })
        {
            var g = gb;
            DiskThresholdButtons.Children.Add(Choice(g + (global::DynamicIsland.Core.Loc.T("S_GB_6d4fcd1b16")), _settings.DiskAlertGb == g, () => { _settings.DiskAlertGb = g; }));
        }
        LoadThresholdButtons.Children.Clear();
        foreach (var pct in new[] { 80, 85, 90 })
        {
            var p = pct;
            LoadThresholdButtons.Children.Add(Choice(p + "%", _settings.LoadAlertPercent == p, () => { _settings.LoadAlertPercent = p; }));
        }
        if (_healthAlert is { } current && ((current.Kind == HealthKind.Disk && !_settings.DiskAlertEnabled) || (current.Kind != HealthKind.Disk && !_settings.LoadAlertEnabled)))
            HideHealthAlert(false);
        if (_healthShown && _healthAlert is { } shown) RenderHealthAlert(shown);
    }

    private void QueueHealthAlert(HealthAlert alert)
    {
        if (alert.Kind == HealthKind.Disk ? !_settings.DiskAlertEnabled : !_settings.LoadAlertEnabled) return;
        if (_healthShown || _shotShown || _expanded) { if (_healthQueue.Count < 4) _healthQueue.Enqueue(alert); ScheduleHealthRetry(); return; }
        ShowHealthAlert(alert);
    }

    private readonly DispatcherTimer _healthRetry = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _healthRetryHooked;

    private void ScheduleHealthRetry()
    {
        if (!_healthRetryHooked) { _healthRetryHooked = true; _healthRetry.Tick += (_, _) => RetryHealthQueue(); }
        _healthRetry.Start();
    }

    private void RetryHealthQueue()
    {
        if (_healthQueue.Count == 0) { _healthRetry.Stop(); return; }
        if (_healthShown || _shotShown || _expanded) return;
        var next = _healthQueue.Dequeue();
        if (next.Kind == HealthKind.Disk ? !_settings.DiskAlertEnabled : !_settings.LoadAlertEnabled) return;
        if (next.Kind != HealthKind.Disk && GameQuiet()) return;
        ShowHealthAlert(next);
    }

    private static string Gb(double value) => value.ToString(value < 10 ? "0.0" : "0", Loc.Culture);

    private static string Pretty(string name) => name.Length > 0 && char.IsLower(name[0]) ? char.ToUpper(name[0], CultureInfo.InvariantCulture) + name[1..] : name;

    private string HealthLine(HealthAlert a) => a.Kind switch
    {
        HealthKind.Disk => global::DynamicIsland.Core.Loc.F("S_LowSpaceOnGB_8853a0b344", a.Drive, Gb(a.FreeGb)),
        HealthKind.Cpu => $"{Pretty(a.ProcessName)} · {Math.Round(a.Value)}% CPU",
        _ => global::DynamicIsland.Core.Loc.F("S_RAM_ffa6e54e7d", Math.Round(a.Value), Pretty(a.ProcessName), Gb(a.ProcessGb), global::DynamicIsland.Core.Loc.T("S_Nested_505a44faca")),
    };

    private void RenderHealthAlert(HealthAlert a)
    {
        bool disk = a.Kind == HealthKind.Disk;
        HealthText.Text = HealthLine(a);
        HealthActionButton.Content = disk ? global::DynamicIsland.Core.Loc.T("UsbOpen") : global::DynamicIsland.Core.Loc.T("S_Close_bbfa773e5a");
        HealthActionButton.Style = (Style)FindResource(disk ? "SecondaryButton" : "DangerButton");
        HealthActionButton.Padding = new Thickness(11, 3, 11, 3);
        HealthDiskIcon.Visibility = HealthDiskDot.Visibility = disk ? Visibility.Visible : Visibility.Collapsed;
        HealthLoadIcon.Visibility = disk ? Visibility.Collapsed : Visibility.Visible;
        HealthBadge.Fill = disk ? Theme.Solid(Color.FromArgb(0x33, 0xFF, 0x9F, 0x0A))
            : a.Kind == HealthKind.Cpu ? Theme.Solid(Color.FromArgb(0x38, 0xFF, 0x45, 0x3A)) : Theme.Solid(Color.FromArgb(0x38, 0xFF, 0x9F, 0x0A));
        HealthLoadIcon.Fill = a.Kind == HealthKind.Cpu ? Theme.Solid(Color.FromRgb(0xFF, 0x69, 0x61)) : Theme.Solid(Color.FromRgb(0xFF, 0xB3, 0x40));
    }

    private void ShowHealthAlert(HealthAlert alert)
    {
        if (_expanded) Collapse();
        _healthAlert = alert;
        _healthShown = true;
        _healthShownAt = DateTime.UtcNow;
        _healthWasDown = HealthMouseDown();
        RenderHealthAlert(alert);
        HealthHud.Visibility = Visibility.Visible;
        _healthTimer.Stop();
        _healthTimer.Start();
        _healthWatch.Start();
        UpdateCompact();
    }

    /// <summary>Hides the pill. <paramref name="snooze"/> when the user dismissed it with ✕.</summary>
    private void HideHealthAlert(bool snooze)
    {
        if (!_healthShown) return;
        if (snooze && _healthAlert is { } a) _health?.Snooze(a);
        _healthShown = false;
        _healthAlert = null;
        _healthTimer.Stop();
        _healthWatch.Stop();
        HealthHud.Visibility = Visibility.Collapsed;
        UpdateCompact();
        if (_healthQueue.Count > 0) ScheduleHealthRetry();
    }

    private static bool HealthMouseDown() => MouseButtonsDown();

    private void WatchHealthClicks()
    {
        if (!_healthShown) { _healthWatch.Stop(); return; }
        bool down = HealthMouseDown();
        if (down && !_healthWasDown && !CursorOverPill() && (DateTime.UtcNow - _healthShownAt).TotalMilliseconds > 400) HideHealthAlert(false);
        _healthWasDown = down;
    }

    private void OnHealthEnter(object sender, MouseEventArgs e) => _healthTimer.Stop();

    private void OnHealthLeave(object sender, MouseEventArgs e)
    {
        if (!_healthShown) return;
        _healthTimer.Stop();
        _healthTimer.Start();
    }

    private void OnHealthClose(object sender, RoutedEventArgs e) => HideHealthAlert(true);

    private async void OnHealthAction(object sender, RoutedEventArgs e)
    {
        var alert = _healthAlert;
        if (alert is null) return;
        HideHealthAlert(true);
        if (alert.Kind == HealthKind.Disk)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", alert.Drive + "\\") { UseShellExecute = true }); }
            catch (Exception ex) { Storage.Log(ex); }
            return;
        }
        if (HealthWatcher.IsProtected(alert.ProcessName, alert.Pid)) return;
        bool closed = await Task.Run(() => HealthWatcher.CloseProcess(alert.Pid, alert.ProcessName));
        Toast(closed ? "Check" : "Shield", closed ? global::DynamicIsland.Core.Loc.T("S_Closed_f2ba069613") + alert.ProcessName : global::DynamicIsland.Core.Loc.T("S_CouldNotClose_d836842c91") + alert.ProcessName, duration: 2.5, priority: 3);
    }
}
