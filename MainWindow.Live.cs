using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Live activities: downloads, copy and translation, layout, calls, games, USB, power and weather.</summary>
public partial class MainWindow
{
    private readonly DispatcherTimer _keys = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _callPoll = new() { Interval = TimeSpan.FromMilliseconds(5000) };
    private readonly DispatcherTimer _callBlink = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _gamePoll = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _weatherPoll = new() { Interval = TimeSpan.FromMinutes(30) };
    private readonly DispatcherTimer _translateDelay = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DownloadWatcher _downloads = new();
    private readonly CallWatcher _calls = new();
    private readonly GameDetector _games = new();

    private DownloadState? _download;
    private CallState? _call;
    private DateTime _callSince, _ownCopyUntil, _usbAt;
    private bool _callBusy, _gameRunning, _settingTranslation, _weatherBusy, _weatherStale;
    private string? _layout;
    private bool _caps, _usbArrived;
    private int _copySequence, _translateSequence, _acLine = -1;
    private IntPtr _usbNotification;

    private void InitLive()
    {
        _keys.Tick += (_, _) => PollKeyboard();
        _callPoll.Tick += async (_, _) => await PollCallAsync();
        _callBlink.Tick += (_, _) => { CallPulse.Opacity = CallPulse.Opacity > 0.5 ? 0.15 : 1; UpdateCallTime(); };
        _gamePoll.Tick += (_, _) => PollGame();
        _weatherPoll.Tick += async (_, _) => await RefreshWeatherAsync();
        _translateDelay.Tick += async (_, _) => { _translateDelay.Stop(); await TranslateInputAsync(); };
        _downloads.Changed += s => Dispatcher.BeginInvoke(() => ShowDownload(s));
        _downloads.Finished += name => Dispatcher.BeginInvoke(() => DownloadFinished(name));
        CityBox.Text = _settings.WeatherCity;
        _caps = KeyboardState.CapsLock();
        _layout = KeyboardState.Layout();
        _acLine = AcLine();
        Loaded += async (_, _) => { ApplyLive(); await RefreshWeatherAsync(); };
    }

    /// <summary>Starts and stops the watchers to match the settings, so a switched-off feature costs nothing.</summary>
    private void ApplyLive()
    {
        _keys.IsEnabled = _settings.LiveLayout;
        _callPoll.IsEnabled = _settings.LiveCalls;
        if (!_settings.LiveCalls) SetCall(null);
        _gamePoll.IsEnabled = _settings.AutoGameMode;
        if (!_settings.AutoGameMode && _gameRunning) { _gameRunning = false; ApplyGameMode(); }
        _weatherPoll.IsEnabled = _settings.Weather;
        try { if (_settings.LiveDownloads) _downloads.Start(); else _downloads.Stop(); }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private void DisposeLive()
    {
        _keys.Stop(); _callPoll.Stop(); _callBlink.Stop(); _gamePoll.Stop(); _weatherPoll.Stop();
        _downloads.Dispose();
        if (_usbNotification != IntPtr.Zero) UnregisterDeviceNotification(_usbNotification);
        _usbNotification = IntPtr.Zero;
    }

    // ---------- keyboard ----------

    private void PollKeyboard()
    {
        bool caps = KeyboardState.CapsLock();
        var layout = KeyboardState.Layout();
        if (caps != _caps) { _caps = caps; Toast(caps ? "Caps" : "CapsOff", caps ? "CAPS" : global::DynamicIsland.Core.Loc.T("S_Caps_cb22077b61"), duration: 1.4); }
        if (layout is null || layout == _layout) return;
        bool first = _layout is null;
        _layout = layout;
        if (!first) Toast("Layout", layout, duration: 1.4);
    }

    // ---------- clipboard and translation ----------

    private void OnCopied(string text)
    {
        int sequence = ++_copySequence;
        if (_settings.LiveCopy)
        {
            var line = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length > 34) line = line[..34] + "…";
            Toast("Clipboard", Loc.T("CopiedToast") + (line.Length > 0 ? ": " + line : ""), duration: 2);
        }
        if (_settings.AutoTranslate && Translator.LooksForeign(text)) _ = TranslateCopiedAsync(text, sequence, false);
    }

    private void OnCopiedOther(IDataObject data)
    {
        ++_copySequence;
        if (!_settings.LiveCopy) return;
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
            Toast("Clipboard", $"{Loc.T("CopiedFiles")} ({files.Length})", duration: 2);
        else if (data.GetDataPresent(DataFormats.Bitmap)) Toast("Clipboard", Loc.T("CopiedImage"), duration: 2);
    }

    private async Task TranslateCopiedAsync(string text, int sequence, bool manual)
    {
        var result = await Translator.TranslateAsync(text);
        if (sequence != _copySequence) return; // something newer was copied meanwhile
        if (result is null) { if (manual) Toast("Globe", Loc.T("TranslateFail"), duration: 3, priority: 2); return; }
        if (!manual && string.Equals(result.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase)) return;
        ShowTranslation(text, result);
        var line = result.Replace("\r", " ").Replace("\n", " ");
        Toast("Globe", line, duration: 7, priority: 2, action: () =>
        {
            if (CopyText(result)) Toast("Check", Loc.T("TranslationCopied"), priority: 3);
        });
    }

    private void TranslateClipboard()
    {
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || IsPrivate(data) || !Clipboard.ContainsText() || Clipboard.GetText() is not { } text || string.IsNullOrWhiteSpace(text))
            {
                Toast("Globe", Loc.T("NothingToTranslate"), duration: 2, priority: 2);
                return;
            }
            Toast("Globe", Loc.T("Translating"), duration: 4);
            _ = TranslateCopiedAsync(text, ++_copySequence, true);
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private void ShowTranslation(string source, string result)
    {
        _settingTranslation = true;
        _translateDelay.Stop();
        ++_translateSequence;
        TranslateInput.Text = source.Length > Translator.MaxLength ? source[..Translator.MaxLength] : source;
        TranslateOutput.Text = result;
        TranslateHint.Visibility = Visibility.Collapsed;
        _settingTranslation = false;
    }

    private void OnTranslateInput(object sender, TextChangedEventArgs e)
    {
        TranslateHint.Visibility = TranslateInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_settingTranslation) return;
        ++_translateSequence;
        _translateDelay.Stop();
        if (TranslateInput.Text.Trim().Length == 0) TranslateOutput.Text = "";
        else _translateDelay.Start();
    }

    private async Task TranslateInputAsync()
    {
        int sequence = _translateSequence;
        TranslateOutput.Text = Loc.T("Translating");
        var result = await Translator.TranslateAsync(TranslateInput.Text);
        if (sequence == _translateSequence) TranslateOutput.Text = result ?? Loc.T("TranslateFail");
    }

    private void OnPasteTranslate(object sender, RoutedEventArgs e)
    {
        try { if (Clipboard.ContainsText()) TranslateInput.Text = Clipboard.GetText(); }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private void OnCopyTranslation(object sender, RoutedEventArgs e)
    {
        var text = TranslateOutput.Text;
        if (text.Length == 0 || text == Loc.T("Translating") || text == Loc.T("TranslateFail")) return;
        if (CopyText(text)) Notify("TranslationCopied");
    }

    // ---------- downloads ----------

    private void ShowDownload(DownloadState? state)
    {
        if (state is not null && !_settings.LiveDownloads) return;
        _download = state;
        if (state is not null)
        {
            var text = state.Speed >= 1024 ? Speed(state.Speed) : Size(state.Bytes);
            DownloadText.Text = state.Count > 1 ? state.Count + " · " + text : text;
        }
        DownloadBadge.Visibility = state is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateCompact();
    }

    private static string Size(long bytes) => bytes >= 1L << 30
        ? (bytes / 1073741824.0).ToString("0.0", Loc.Culture) + " " + Loc.T("Gb")
        : (bytes / 1048576.0).ToString("0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_MB_cbb86104b4"));

    private void DownloadFinished(string name)
    {
        var path = Path.Combine(DownloadWatcher.Folder(), name);
        var shown = name.Length > 40 ? name[..28] + "…" + name[^10..] : name;
        Toast("Check", Loc.T("Downloaded") + ": " + shown, duration: 4.5, priority: 2, color: Color.FromRgb(0x30, 0xD1, 0x58), action: () =>
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); }
            catch (Exception ex) { Storage.Log(ex); }
        });
    }

    // ---------- calls ----------

    private async Task PollCallAsync()
    {
        if (_callBusy) return;
        _callBusy = true;
        try
        {
            float audio = CoreAudio.Peak();
            var call = await Task.Run(() => _calls.ReadAsync(audio));
            if (_settings.LiveCalls) SetCall(call);
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _callBusy = false; }
    }

    private void SetCall(CallState? call)
    {
        if (call == _call) return;
        // The clock runs from the moment the call is answered, not from the first ring.
        if (call is not null && (_call is null || _call.App != call.App || _call.Kind == CallKind.Ringing)) _callSince = DateTime.UtcNow;
        _call = call;
        _callBlink.IsEnabled = call is not null;
        if (call is not null)
        {
            var kind = Loc.T(call.Kind switch { CallKind.Ringing => "Incoming", CallKind.Voice => "Voice", _ => "Call" });
            CallText.Text = kind + " · " + call.App + (call.Caller.Length > 0 ? " · " + call.Caller : "");
            UpdateCallTime();
        }
        UpdateCompact();
    }

    private void UpdateCallTime()
    {
        if (_call is null) return;
        var t = DateTime.UtcNow - _callSince;
        CallTime.Text = _call.Kind == CallKind.Ringing ? "" : t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss");
    }

    // ---------- games ----------

    private void PollGame()
    {
        if (_pressed) return;
        bool game = false;
        try { game = _games.Detect(_hwnd); }
        catch (Exception ex) { Storage.Log(ex); }
        if (game == _gameRunning) return;
        _gameRunning = game;
        ApplyGameMode();
    }

    // ---------- USB and power ----------

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterfaceFilter { public int Size, DeviceType, Reserved; public Guid ClassGuid; public short Name; }
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus { public byte AcLine, BatteryFlag, BatteryPercent, Saver; public int Life, FullLife; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr RegisterDeviceNotification(IntPtr window, ref DeviceInterfaceFilter filter, int flags);
    [DllImport("user32.dll")] private static extern bool UnregisterDeviceNotification(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private void RegisterUsb()
    {
        var filter = new DeviceInterfaceFilter { DeviceType = 5, ClassGuid = new Guid("A5DCBF10-6530-11D2-901F-00C04FB951ED") };
        filter.Size = Marshal.SizeOf<DeviceInterfaceFilter>();
        _usbNotification = RegisterDeviceNotification(_hwnd, ref filter, 0);
    }

    private void OnDeviceChange(int change, IntPtr data)
    {
        if (!_settings.LiveUsb || change is not (0x8000 or 0x8004) || data == IntPtr.Zero || Marshal.ReadInt32(data, 4) != 5) return;
        bool arrived = change == 0x8000;
        // A hub or a composite device reports several times in a row.
        if (arrived == _usbArrived && DateTime.UtcNow - _usbAt < TimeSpan.FromSeconds(1.5)) return;
        _usbArrived = arrived;
        _usbAt = DateTime.UtcNow;
        Toast("Usb", Loc.T(arrived ? "UsbOn" : "UsbOff"), duration: 2.2);
        if (arrived) OnUsbVolumeArrived(); else OnUsbVolumeRemoved();
    }

    /// <summary>1 = mains, 0 = battery, -1 = no battery at all.</summary>
    private static int AcLine() => GetSystemPowerStatus(out var s) && (s.BatteryFlag & 128) == 0 && s.AcLine <= 1 ? s.AcLine : -1;

    private void OnPowerChange()
    {
        int line = AcLine();
        if (line == _acLine) return;
        _acLine = line;
        if (line < 0 || !_settings.LivePower) return;
        var percent = GetSystemPowerStatus(out var s) && s.BatteryPercent <= 100 ? "  " + s.BatteryPercent + "%" : "";
        Toast(line == 1 ? "Bolt" : "Battery", Loc.T(line == 1 ? "Charging" : "OnBattery") + percent, duration: 2.5);
    }

    // ---------- weather ----------

    private async Task RefreshWeatherAsync()
    {
        if (_weatherBusy) { _weatherStale = true; return; }
        _weatherBusy = true;
        try
        {
            do
            {
                _weatherStale = false;
                var forecast = _settings.Weather ? await Weather.ReadForecastAsync(_settings.WeatherCity, Loc.Language) : null;
                var now = forecast?.Now;
                if (now is null)
                {
                    HomeWeather.Text = PillWeather.Text = "";
                    HandleWeatherForecast(null);
                }
                else
                {
                    var degrees = Math.Round(now.Temperature);
                    PillWeather.Text = (degrees > 0 ? "+" : "") + degrees.ToString("0", Loc.Culture) + "°";
                    HomeWeather.Text = $"{PillWeather.Text}, {Weather.Describe(now.Code, Loc.Language == "en")} · {now.City} ▾";
                    HandleWeatherForecast(forecast);
                }
            } while (_weatherStale);
            PillWeather.Visibility = _settings.WeatherOnPill && PillWeather.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCompact();
        }
        finally { _weatherBusy = false; }
    }

    private void OnWeatherCityKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnWeatherCitySave(sender, e); }
    private void OnWeatherCitySave(object sender, RoutedEventArgs e)
    {
        var city = WeatherCityInput.Text.Trim();
        if (city.Length == 0) return;
        CityBox.Text = city;
        _settings.WeatherCity = city;
        WeatherCityInput.Clear();
    }

    private void OnCityKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnCityDone(sender, e); }
    private void OnCityDone(object sender, RoutedEventArgs e)
    {
        var city = CityBox.Text.Trim();
        if (city != _settings.WeatherCity) _settings.WeatherCity = city;
    }
}
