using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow
{
    private readonly BambuWatcher _bambu = new();
    private BambuStatus _bambuStatus = BambuStatus.Off;
    private bool _bambuReady;
    private bool _bambuFilling;
    private bool _bambuBadge;
    private int _bambuTestRun;
    private readonly System.Windows.Threading.DispatcherTimer _bambuRestart = new() { Interval = TimeSpan.FromMilliseconds(900) };

    private void InitBambu()
    {
        if (_bambuReady) return;
        _bambuReady = true;
        // Pre-fill the serial from Bambu Studio (non-secret) when the user has not entered one.
        if (_settings.BambuSerial.Length == 0 && BambuWatcher.FindStudioSerial() is { } serial)
            _settings.BambuSerial = serial;
        _bambuFilling = true;
        BambuIpBox.Text = _settings.BambuIp;
        BambuSerialBox.Text = _settings.BambuSerial;
        BambuCodeBox.Password = _settings.BambuAccessCode;
        _bambuFilling = false;
        _bambu.Changed += s => Dispatcher.BeginInvoke(() => OnBambuStatus(s));
        _bambu.StateChanged += (from, to) => Dispatcher.BeginInvoke(() => OnBambuStateChanged(from, to));
        _bambuRestart.Tick += (_, _) => { _bambuRestart.Stop(); ApplyBambuConnection(); };
        Closed += (_, _) => _bambu.Dispose();
        ApplyBambuSettings();
    }

    private void ApplyBambuSettings()
    {
        if (!_bambuReady) return;
        bool ru = Ru;
        BambuSettingsTitle.Text = global::DynamicIsland.Core.Loc.T("S_BambuLabDPrinter_55492136ae");
        BambuEnabledBox.Content = global::DynamicIsland.Core.Loc.T("S_BambuLabDPrinter_e2f1b45bc6");
        BambuPillBox.Content = global::DynamicIsland.Core.Loc.T("S_PrintProgressInThe_6562d07804");
        BambuIpLabel.Text = global::DynamicIsland.Core.Loc.T("S_PrinterIPAddress_3df4eb83f0");
        BambuSerialLabel.Text = global::DynamicIsland.Core.Loc.T("S_SerialNumber_a5349d62e6");
        BambuCodeLabel.Text = global::DynamicIsland.Core.Loc.T("S_AccessCode_dea26a0d53");
        BambuTestButton.Content = global::DynamicIsland.Core.Loc.T("S_TestConnection_ccf66f0746");
        BambuSaveButton.Content = global::DynamicIsland.Core.Loc.T("SaveCity");
        BambuUnsaved.Text = global::DynamicIsland.Core.Loc.T("S_UnsavedChangesPressSave_4a6fab6cdc");
        BambuHint.Text = global::DynamicIsland.Core.Loc.T("S_TheIPAndAccess_746b474a90");
        // Typing an address restarts the connection once, after a short pause.
        _bambuRestart.Stop();
        if (_settings.BambuEnabled && _bambu.Running) _bambuRestart.Start();
        else ApplyBambuConnection();
        RenderBambu();
    }

    private void ApplyBambuConnection()
    {
        if (_settings.BambuEnabled)
            _bambu.Start(_settings.BambuIp, _settings.BambuSerial, _settings.BambuAccessCode);
        else
            _bambu.Stop();
        if (!_settings.BambuEnabled || !_bambu.Running) _bambuStatus = BambuStatus.Off;
        RenderBambu();
    }

    // Typing never applies or saves IP, serial or access code: only "Save" does.
    private void OnBambuField(object sender, TextChangedEventArgs e) => UpdateBambuUnsaved();
    private void OnBambuCode(object sender, RoutedEventArgs e) => UpdateBambuUnsaved();

    private bool BambuFieldsDirty() =>
        BambuIpBox.Text.Trim() != _settings.BambuIp
        || BambuSerialBox.Text.Trim() != _settings.BambuSerial
        || BambuCodeBox.Password != _settings.BambuAccessCode;

    private void UpdateBambuUnsaved()
    {
        if (!_bambuReady || _bambuFilling) return;
        BambuUnsaved.Visibility = BambuFieldsDirty() ? Visibility.Visible : Visibility.Collapsed;
        if (BambuFieldsDirty() && BambuTestResult.Text == global::DynamicIsland.Core.Loc.T("S_Saved_c0ae8f6ea8")) BambuTestResult.Text = "";
    }

    private void OnBambuSave(object sender, RoutedEventArgs e)
    {
        string ip = BambuIpBox.Text.Trim(), serial = BambuSerialBox.Text.Trim(), code = BambuCodeBox.Password.Trim();
        bool changed = BambuFieldsDirty() || code != BambuCodeBox.Password;
        _bambuFilling = true;
        BambuIpBox.Text = ip;
        BambuSerialBox.Text = serial;
        if (code != BambuCodeBox.Password) BambuCodeBox.Password = code;
        _bambuFilling = false;
        _settings.BambuIp = ip;
        _settings.BambuSerial = serial;
        _settings.BambuAccessCode = code;
        Storage.Save("settings.json", _settings);
        if (changed || !_bambu.Running) { _bambuRestart.Stop(); ApplyBambuConnection(); }
        BambuUnsaved.Visibility = Visibility.Collapsed;
        BambuTestResult.Foreground = Theme.Solid(Color.FromRgb(0x30, 0xD1, 0x58));
        BambuTestResult.Text = global::DynamicIsland.Core.Loc.T("S_Saved_c0ae8f6ea8");
    }

    private async void OnBambuTest(object sender, RoutedEventArgs e)
    {
        int run = ++_bambuTestRun;
        string ip = BambuIpBox.Text.Trim(), serial = BambuSerialBox.Text.Trim(), code = BambuCodeBox.Password;
        if (ip.Length == 0 || serial.Length == 0 || code.Length == 0)
        {
            BambuTestResult.Foreground = Theme.Solid(Color.FromRgb(0xFF, 0xB3, 0x40));
            BambuTestResult.Text = global::DynamicIsland.Core.Loc.T("S_FillInTheIP_c2aca7e598");
            return;
        }
        BambuTestButton.IsEnabled = false;
        BambuTestResult.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        BambuTestResult.Text = global::DynamicIsland.Core.Loc.T("VpnChecking");
        // Always test what is typed now (even if not saved yet).
        BambuLink link;
        try { link = await BambuWatcher.TestAsync(ip, serial, code.Trim()); }
        catch { link = BambuLink.Unreachable; }
        if (run != _bambuTestRun) return;
        BambuTestButton.IsEnabled = true;
        ShowBambuTestResult(link);
    }

    private void ShowBambuTestResult(BambuLink link)
    {
        var (text, color) = link switch
        {
            BambuLink.Connected => (global::DynamicIsland.Core.Loc.T("S_Connected_c2f9b7b489"), Color.FromRgb(0x30, 0xD1, 0x58)),
            BambuLink.BadCode => (global::DynamicIsland.Core.Loc.T("S_WrongAccessCode_68a7a6a9ef"), Color.FromRgb(0xFF, 0x69, 0x61)),
            _ => (global::DynamicIsland.Core.Loc.T("S_PrinterUnavailable_95e4fbeece"), Color.FromRgb(0xFF, 0xB3, 0x40)),
        };
        BambuTestResult.Text = text;
        BambuTestResult.Foreground = Theme.Solid(color);
    }

    private void OnBambuStatus(BambuStatus s)
    {
        if (!_settings.BambuEnabled && s.Link != BambuLink.Off) return;
        _bambuStatus = s;
        RenderBambu();
    }

    private void OnBambuStateChanged(string from, string to)
    {
        if (!_settings.BambuEnabled) return;
        bool wasActive = from is "RUNNING" or "PREPARE" or "PAUSE";
        if (to == "FINISH" && wasActive)
            Toast("Cube", global::DynamicIsland.Core.Loc.T("S_PrintFinished_340c5b6dff"), duration: 5, priority: 3, color: Color.FromRgb(0x30, 0xD1, 0x58));
        else if (to == "PAUSE" && from != "PAUSE")
            Toast("Cube", global::DynamicIsland.Core.Loc.T("S_PrintPaused_5be3d23b56"), duration: 4, priority: 3, color: Color.FromRgb(0xFF, 0x9F, 0x0A));
        else if (to == "FAILED" && wasActive)
            Toast("Cube", global::DynamicIsland.Core.Loc.T("S_PrintStoppedError_06429b6248"), duration: 5, priority: 3, color: Color.FromRgb(0xFF, 0x69, 0x61));
    }

    private string BambuTime(int minutes)
    {
        if (minutes <= 0) return global::DynamicIsland.Core.Loc.T("S_M_4d2216bc6c");
        int h = minutes / 60, m = minutes % 60;
        if (h == 0) return m + (global::DynamicIsland.Core.Loc.T("S_M_6b0d31c0d5"));
        return h + (global::DynamicIsland.Core.Loc.T("S_H_dd74c8f792")) + m + (global::DynamicIsland.Core.Loc.T("S_M_6b0d31c0d5"));
    }

    private string BambuStateName(BambuStatus s) => s.State switch
    {
        "RUNNING" => global::DynamicIsland.Core.Loc.T("S_Printing_f16eadab2a"),
        "PREPARE" => global::DynamicIsland.Core.Loc.T("S_Preparing_96a9b7cdbe"),
        "PAUSE" => global::DynamicIsland.Core.Loc.T("TimerPaused"),
        "FINISH" => global::DynamicIsland.Core.Loc.T("S_Finished_355bcc577d"),
        "FAILED" => global::DynamicIsland.Core.Loc.T("S_Failed_09fef5d8d9"),
        "IDLE" => global::DynamicIsland.Core.Loc.T("S_Idle_cc1ebdd04e"),
        _ => s.Link == BambuLink.Connected ? global::DynamicIsland.Core.Loc.T("S_Connected_c2f9b7b489") : global::DynamicIsland.Core.Loc.T("S_Offline_e01fa717ba"),
    };

    private void RenderBambu()
    {
        if (!_bambuReady) return;
        var s = _bambuStatus;
        bool enabled = _settings.BambuEnabled;
        bool badge = enabled && _settings.BambuPillBadge && s.Active;
        _bambuBadge = badge;
        if (badge)
        {
            var text = s.State == "PREPARE" && s.Percent == 0
                ? global::DynamicIsland.Core.Loc.T("S_Preparing_96a9b7cdbe")
                : s.Percent + "% · " + BambuTime(s.RemainingMinutes);
            if (s.Paused) text = global::DynamicIsland.Core.Loc.T("S_Paused_ba3647bdb7") + text;
            BambuBadgeText.Text = text;
            var tint = Theme.Solid(s.Paused ? Color.FromRgb(0xFF, 0x9F, 0x0A) : Color.FromRgb(0x30, 0xD1, 0x58));
            var fill = Theme.Solid(s.Paused ? Color.FromArgb(0x33, 0xFF, 0x9F, 0x0A) : Color.FromArgb(0x33, 0x30, 0xD1, 0x58));
            BambuBadgeIcon.Stroke = MediaBambuIcon.Stroke = tint;
            BambuBadgeIcon.Fill = MediaBambuIcon.Fill = fill;
        }
        BambuBadge.Visibility = badge ? Visibility.Visible : Visibility.Collapsed;
        MediaBambu.Visibility = badge ? Visibility.Visible : Visibility.Collapsed;

        bool card = enabled && s.Link == BambuLink.Connected;
        BambuCard.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
        if (card)
        {
            var accent = s.State switch
            {
                "PAUSE" => Color.FromRgb(0xFF, 0x9F, 0x0A),
                "FAILED" => Color.FromRgb(0xFF, 0x69, 0x61),
                "FINISH" => Color.FromRgb(0x30, 0xD1, 0x58),
                _ => Color.FromRgb(0x30, 0xD1, 0x58),
            };
            if (!s.Active && s.State is not ("FINISH" or "FAILED")) accent = Color.FromRgb(0x8E, 0x8E, 0x96);
            BambuCardIcon.Stroke = Theme.Solid(accent);
            BambuCardState.Foreground = Theme.Solid(accent);
            BambuCardFill.Background = Theme.Solid(accent);
            BambuCardJob.Text = s.Job.Length > 0 ? s.Job : global::DynamicIsland.Core.Loc.T("S_BambuLabHC_0e6ffd879c");
            BambuCardState.Text = BambuStateName(s);
            BambuCardPercent.Text = s.Active || s.State == "FINISH" ? s.Percent + "%" : "";
            BambuCardTemps.Text = global::DynamicIsland.Core.Loc.T("S_Nozzle_1d2529e8c9") + Math.Round(s.Nozzle) + "° · " + global::DynamicIsland.Core.Loc.T("S_Bed_3219af56c5") + Math.Round(s.Bed) + "°";
            var info = new List<string>();
            if (s.TotalLayers > 0) info.Add(global::DynamicIsland.Core.Loc.T("S_Layer_24be5d8ee7") + s.Layer + " / " + s.TotalLayers);
            if (s.Active) info.Add(global::DynamicIsland.Core.Loc.T("S_Text_da39a3ee5e") + BambuTime(s.RemainingMinutes) + (global::DynamicIsland.Core.Loc.T("S_Left_305935c11d")));
            BambuCardInfo.Text = string.Join(" · ", info);
            double track = BambuCardFill.Parent is FrameworkElement p ? p.ActualWidth : 0;
            BambuCardFill.Width = Math.Max(0, track * Math.Clamp(s.Percent, 0, 100) / 100.0);
            if (track <= 0) Dispatcher.BeginInvoke(() =>
            {
                if (BambuCardFill.Parent is FrameworkElement q && q.ActualWidth > 0)
                    BambuCardFill.Width = q.ActualWidth * Math.Clamp(_bambuStatus.Percent, 0, 100) / 100.0;
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        UpdateCompact();
        if (_expanded) Dispatcher.BeginInvoke(ResizePanel, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Smoke test only: pretend the printer is connected and printing.</summary>
    private void SimulateBambu(BambuStatus s)
    {
        _bambuStatus = s;
        RenderBambu();
    }
}
