using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Controls;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>v3.1: camera and microphone indicators, screen OCR, VPN indicator and spring motion.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _privacyPoll = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _vpnPoll = new() { Interval = TimeSpan.FromSeconds(45) };
    private readonly DispatcherTimer _vpnSoon = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _vpnKey = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private SpringDriver? _spring;
    private bool _privacyBusy, _vpnBusy, _cameraOn, _micOn;
    private VpnState? _vpn;
    private string _mediaKey = "";

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

    private void InitPlus()
    {
        _spring = new SpringDriver(Pill);
        _privacyPoll.Tick += async (_, _) => await PollPrivacyAsync();
        _vpnPoll.Tick += async (_, _) => await PollVpnAsync();
        _vpnSoon.Tick += async (_, _) => { _vpnSoon.Stop(); await PollVpnAsync(); };
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        Loaded += (_, _) => ApplyPlus();
    }

    private void DisposePlus()
    {
        _privacyPoll.Stop(); _vpnPoll.Stop(); _vpnKey.Stop(); _vpnSoon.Stop();
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
    }

    private void ApplyPlus()
    {
        _privacyPoll.Start();
        _vpnPoll.IsEnabled = !string.IsNullOrWhiteSpace(_settings.VpnScriptPath);
        UpdateVpnTab();
        _ = PollVpnAsync();
    }

    // ---------- spring motion ----------

    /// <summary>Springs the pill to a size; compact morphs bounce a little, the panel opens and closes softly.</summary>
    private void SpringTo(DependencyProperty property, double to, bool bouncy)
    {
        if (_spring is null || !IsVisible) { Pill.BeginAnimation(property, null); Pill.SetValue(property, to); return; }
        _spring.To(property, to, bouncy);
    }

    private void TrackChanged(MediaState? m)
    {
        var key = m is null ? "" : m.Title + "|" + m.Artist;
        bool changed = key.Length > 0 && _mediaKey.Length > 0 && key != _mediaKey && !_expanded;
        _mediaKey = key;
        if (changed && MediaPill.Visibility == Visibility.Visible) { _face = ""; AnimateFace(); }
    }

    // ---------- camera and microphone ----------

    private async Task PollPrivacyAsync()
    {
        if (_privacyBusy) return;
        _privacyBusy = true;
        try
        {
            var state = await Task.Run(PrivacyWatcher.Read);
            SetPrivacy(state);
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _privacyBusy = false; }
    }

    private void SetPrivacy(PrivacyState state)
    {
        bool camera = state.Camera is not null, mic = state.Microphone is not null;
        if (camera == _cameraOn && mic == _micOn) return;
        if (camera && !_cameraOn) Toast("Camera", Loc.T("CameraOn") + ": " + state.Camera, duration: 2.5);
        else if (mic && !_micOn) Toast("MicLive", Loc.T("MicInUse") + ": " + state.Microphone, duration: 2.5);
        _cameraOn = camera;
        _micOn = mic;
    }


    // ---------- VPN ----------

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(ScheduleVpnCheck);

    private void ScheduleVpnCheck()
    {
        _vpnSoon.Stop();
        _vpnSoon.Start();
    }

    private void WatchVpnHotkey()
    {
        if (string.IsNullOrWhiteSpace(_settings.VpnScriptPath)) return;
    }

    private async Task PollVpnAsync()
    {
        if (string.IsNullOrWhiteSpace(_settings.VpnScriptPath)) return;
        if (_vpnBusy) return;
        _vpnBusy = true;
        try
        {
            var state = await Task.Run(VpnWatcher.ReadAsync);
            if (state is null) { if (_vpn is null) VpnWhereText.Text = Loc.T("VpnNoNet"); return; }
            var before = _vpn;
            _vpn = state;
            if (before is not null && before.On != state.On)
            {
                bool en = Loc.Language == "en";
                if (_settings.VpnIndicator)
                {
                    Toast(state.On ? "Shield" : "ShieldOff", state.On
                    ? Loc.T("VpnOn") + " · " + VpnWatcher.CountryName(state.Country, en)
                    : Loc.T("VpnOff"), duration: 3, priority: 2);
                }
            }
            if (before != state || (_expanded && Tabs.SelectedItem == VpnTab)) UpdateVpnTab();
        }
        finally { _vpnBusy = false; }
    }

    // ---------- screen OCR ----------

    private async void OnOcr(object sender, RoutedEventArgs e) => await RunOcrAsync();

    private async Task RunOcrAsync()
    {
        if (ScreenOcr.IsOpen || ScreenPicker.IsOpen) return;
        bool wasPinned = _pinned;
        SetPinned(false);
        Collapse();
        _picking = true;
        UpdateVisibility();
        await Task.Delay(150);
        var area = await ScreenOcr.SelectAsync(Loc.T("OcrHint"));
        _picking = false;
        UpdateVisibility();
        if (area is not { } r) return;
        await Task.Delay(120); // let the overlay disappear before the capture
        var (result, text) = await ScreenOcr.RecognizeAsync(r, Loc.Language);
        if (result != ScreenOcr.Outcome.Ok)
        {
            Toast("Scan", Loc.T(result switch { ScreenOcr.Outcome.NoLanguage => "OcrNoLang", ScreenOcr.Outcome.Empty => "OcrEmpty", _ => "OcrFail" }), duration: 3, priority: 2);
            return;
        }
        var flat = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        bool translate = _settings.OcrTranslate || _settings.AutoTranslate;
        if (translate)
        {
            var translated = await Translator.TranslateAsync(flat);
            if (translated is not null)
            {
                ShowTranslation(flat, translated);
                if (CopyText(translated))
                    Toast("Globe", Loc.T("OcrTranslated") + ": " + Short(translated), duration: 6, priority: 2);
                return;
            }
        }
        if (CopyText(text)) Toast("Scan", Loc.T("OcrCopied") + ": " + Short(flat), duration: 4, priority: 2);
        _ = wasPinned;
    }

    private static string Short(string text) => text.Length > 34 ? text[..34] + "…" : text;

    // ---------- VPN tab ----------

    private bool _vpnSwitching;

    private void UpdateVpnTab()
    {
        bool configured = !string.IsNullOrWhiteSpace(_settings.VpnScriptPath);
        MoreVpnTile.Visibility = configured ? Visibility.Visible : Visibility.Collapsed;
        if (!configured && Tabs.SelectedItem == VpnTab) Tabs.SelectedItem = HomeTab;
        if (!VpnScriptBox.IsKeyboardFocused) VpnScriptBox.Text = _settings.VpnScriptPath;
        bool on = _vpn is { On: true };
        var colour = _vpn is null ? Color.FromRgb(0x8E, 0x8E, 0x96) : on ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x6B, 0x72, 0x80);
        VpnHeroShield.Fill = Theme.Solid(colour);
        VpnHeroGlow.Fill = Theme.Solid(Color.FromArgb(_vpn is null ? (byte)0x18 : on ? (byte)0x38 : (byte)0x20, colour.R, colour.G, colour.B));
        VpnStatusText.Text = Loc.T(_vpn is null ? "VpnChecking" : on ? "VpnConnected" : "VpnDisconnected");
        if (_vpn is { } v)
        {
            bool en = Loc.Language == "en";
            VpnWhereText.Text = VpnWatcher.CountryName(v.Country, en) + (v.Ip.Length > 0 ? " · " + v.Ip : "");
        }
        VpnToggleButton.Content = _vpnSwitching ? Loc.T("VpnSwitching") : Loc.T(on ? "VpnTurnOff" : "VpnTurnOn");
        VpnToggleButton.IsEnabled = !_vpnSwitching;
        // connected -> secondary "turn off"; otherwise emerald primary "turn on"
        VpnToggleButton.Style = (Style)FindResource(on ? "SecondaryButton" : "SuccessButton");
    }

    private void VpnSay(string? text)
    {
        VpnMessage.Text = text ?? "";
        VpnMessage.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnVpnRefresh(object sender, RoutedEventArgs e)
    {
        VpnSay(null);
        VpnWhereText.Text = Loc.T("VpnChecking");
        await PollVpnAsync();
        UpdateVpnTab();
    }

    private string VpnScript()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var configured = Environment.ExpandEnvironmentVariables(_settings.VpnScriptPath);
        if (configured.Length == 0) return "";
        return Path.IsPathRooted(configured) ? configured : Path.Combine(profile, configured);
    }

    private void OnVpnScriptKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) OnVpnScriptDone(sender, e);
    }

    private void OnVpnScriptDone(object sender, RoutedEventArgs e)
    {
        _settings.VpnScriptPath = VpnScriptBox.Text.Trim();
    }

    private async void OnVpnToggle(object sender, RoutedEventArgs e)
    {
        if (_vpnSwitching) return;
        var script = VpnScript();
        if (!File.Exists(script)) { VpnSay(Loc.T("VpnNoScript")); return; }
        _vpnSwitching = true;
        VpnSay(null);
        UpdateVpnTab();
        try
        {
            // Allow the script to display its own dialogs while hiding the console.
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false };
            foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-WindowStyle", "Hidden", "-File", script }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is not null)
            {
                var exited = process.WaitForExitAsync();
                if (await Task.WhenAny(exited, Task.Delay(TimeSpan.FromSeconds(180))) != exited)
                    VpnSay(Loc.T("VpnSlow"));
            }
        }
        catch (Exception ex) { Storage.Log(ex); VpnSay(Loc.T("VpnSwitchFail")); }
        await Task.Delay(3000);
        await PollVpnAsync();
        await Task.Delay(5000);
        await PollVpnAsync();
        _vpnSwitching = false;
        UpdateVpnTab();
    }
}
