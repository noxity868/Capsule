using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Stage C: LAN-only Phone Link wiring (pairing code, files, remote media/volume/power, phone battery, two-way clipboard, firewall check).</summary>
public partial class MainWindow
{
    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    private readonly PhoneLinkServer _phone = new();
    private DateTime? _shutdownAt;
    private readonly DispatcherTimer _shutdownWatch = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _fwCommand = "";

    private void InitV38C()
    {
        _phone.OnGetState = () => Dispatcher.Invoke(() =>
        {
            int left = _shutdownAt.HasValue ? Math.Max(0, (int)Math.Ceiling((_shutdownAt.Value - DateTime.UtcNow).TotalSeconds)) : 0;
            string clip = "";
            try { if (Clipboard.ContainsText()) clip = Clipboard.GetText(); } catch { }
            if (clip.Length > 140) clip = clip[..140];
            return new PhoneStateDto(_vm.Title, _vm.Artist, _vm.Playing, (int)Math.Round(VolumeSlider.Value), (CoreAudio.SpeakerMuted() ?? false), left, clip);
        });

        _phone.OnMediaCommand = async action =>
        {
            if (action == "playpause") await _media.PlayPauseAsync();
            else if (action == "next") await _media.NextAsync();
            else if (action == "prev") await _media.PreviousAsync();
            await Dispatcher.InvokeAsync(async () => await RefreshMediaAsync());
        };

        _phone.OnVolumeCommand = (lvl, mute) => Dispatcher.BeginInvoke(() =>
        {
            if (lvl.HasValue) CoreAudio.SetVolume(Math.Clamp(lvl.Value, 0, 100) / 100f);
            if (mute.HasValue) CoreAudio.MuteSpeaker(mute.Value);
            SyncVolume();
        });

        _phone.OnPowerCommand = (action, minutes, confirm) =>
        {
            if (action == "lock")
            {
                LockWorkStation();
                return (true, global::DynamicIsland.Core.Loc.T("S_PCLocked_384597f511"));
            }
            if (action == "sleep" && confirm)
            {
                _ = Task.Run(() => { Thread.Sleep(400); SetSuspendState(false, false, false); });
                return (true, global::DynamicIsland.Core.Loc.T("S_EnteringSleepMode_75ca213ed1"));
            }
            if (action == "shutdown" && confirm)
            {
                int mins = Math.Clamp(minutes, 1, 240);
                _shutdownAt = DateTime.UtcNow.AddMinutes(mins);
                Dispatcher.BeginInvoke(() =>
                {
                    _shutdownWatch.Start();
                    Toast("Bolt", global::DynamicIsland.Core.Loc.F("S_PCShutdownInMin_6f985ebb67", mins), duration: 3.0);
                });
                return (true, global::DynamicIsland.Core.Loc.F("S_ShutdownTimerMin_bcf94a9ba4", mins));
            }
            if (action == "cancel")
            {
                _shutdownAt = null;
                Dispatcher.BeginInvoke(() =>
                {
                    _shutdownWatch.Stop();
                    Toast("Check", global::DynamicIsland.Core.Loc.T("S_ShutdownTimerCanceled_16b09e2765"), duration: 2.2);
                });
                return (true, global::DynamicIsland.Core.Loc.T("S_ShutdownTimerCanceled_16b09e2765"));
            }
            return (false, global::DynamicIsland.Core.Loc.T("S_UnknownCommand_73aec899dd"));
        };

        _phone.OnGetClipboard = () => Dispatcher.Invoke(() =>
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch { return ""; }
        });

        _phone.OnSetClipboard = text => Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Clipboard.SetText(text);
                Toast("Clipboard", global::DynamicIsland.Core.Loc.T("S_TextFromPhoneIn_344b90d6ad"), duration: 2.2);
            }
            catch { }
        });

        _phone.OnFileReceived = (fileName, bytes) => Dispatcher.BeginInvoke(() =>
        {
            string mb = bytes >= 1048576 ? global::DynamicIsland.Core.Loc.F("S_MB_722286b532", bytes / 1048576.0) : global::DynamicIsland.Core.Loc.F("S_KB_49102c787f", Math.Max(1, bytes / 1024));
            Toast("Check", global::DynamicIsland.Core.Loc.F("S_FromPhone_f81b09639c", fileName, mb), duration: 3.2);
            if (PhoneLastFileText is not null) PhoneLastFileText.Text = global::DynamicIsland.Core.Loc.F("S_LastFile_93c8103057", fileName, mb);
        });

        _phone.OnPhoneBatteryUpdated = info => Dispatcher.BeginInvoke(() => UpdatePhoneBatteryUi(info));

        _shutdownWatch.Tick += (_, _) =>
        {
            if (!_shutdownAt.HasValue) { _shutdownWatch.Stop(); return; }
            if (DateTime.UtcNow >= _shutdownAt.Value)
            {
                _shutdownAt = null;
                _shutdownWatch.Stop();
                try { Process.Start(new ProcessStartInfo("shutdown", "/s /t 5") { CreateNoWindow = true, UseShellExecute = false }); } catch { }
            }
        };

        ApplyV38CSettings();
    }

    private void DisposeV38C()
    {
        _shutdownWatch.Stop();
        _phone.Dispose();
    }

    private void ApplyV38CSettings()
    {
        if (_settings.PhoneLinkEnabled)
        {
            if (!_phone.IsRunning || _phone.Port != _settings.PhoneLinkPort)
                _phone.Start(_settings.PhoneLinkPort);
        }
        else if (_phone.IsRunning)
        {
            _phone.Stop();
        }
        UpdatePhoneTabUi();
    }

    private void UpdatePhoneTabUi()
    {
        if (PhoneUrlText is null) return;
        if (_phone.IsRunning)
        {
            PhoneUrlText.Text = _phone.LanUrl;
            PhoneCodeText.Text = $"{_phone.PairingCode[..3]} {_phone.PairingCode[3..]}";
            PhoneStateBadge.Text = global::DynamicIsland.Core.Loc.T("S_ActiveOnLocalNetwork_31db186f96");
            _ = Task.Run(() => PhoneLinkServer.CheckFirewallStatus(_phone.Port)).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully)
                {
                    var (needed, status, cmd) = t.Result;
                    _fwCommand = cmd;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (PhoneFwText is not null) PhoneFwText.Text = status;
                        if (PhoneFwCmdBox is not null) { PhoneFwCmdBox.Text = cmd; PhoneFwCmdBox.Visibility = needed ? Visibility.Visible : Visibility.Collapsed; }
                        if (PhoneCopyFwBtn is not null) PhoneCopyFwBtn.Visibility = needed ? Visibility.Visible : Visibility.Collapsed;
                    });
                }
            });
        }
        else
        {
            PhoneUrlText.Text = string.IsNullOrEmpty(_phone.LastError) ? global::DynamicIsland.Core.Loc.T("S_Disabled_f4f4473df8") : global::DynamicIsland.Core.Loc.F("S_Error_f93e652fe6", _phone.LastError);
            PhoneCodeText.Text = "— — —";
            PhoneStateBadge.Text = global::DynamicIsland.Core.Loc.T("S_EnableTheToggleAbove_4eb94ae91e");
            if (PhoneFwCmdBox is not null) PhoneFwCmdBox.Visibility = Visibility.Collapsed;
            if (PhoneCopyFwBtn is not null) PhoneCopyFwBtn.Visibility = Visibility.Collapsed;
        }
        UpdatePhoneBatteryUi(_phone.PhoneBattery);
    }

    private void UpdatePhoneBatteryUi(PhoneBatteryInfo? info)
    {
        if (PhoneBatteryText is null) return;
        PhoneBatteryText.Text = info is null
            ? global::DynamicIsland.Core.Loc.T("S_PhoneHasNotTransferred_45c2845057")
            : global::DynamicIsland.Core.Loc.F("S_Updated_92c4e9a95a", info.DeviceName, (info.Charging ? "⚡ " : ""), info.Level, info.UpdatedAt);
    }

    private void OnPhoneNewCode(object sender, RoutedEventArgs e)
    {
        _phone.RegenerateCode();
        UpdatePhoneTabUi();
        Toast("Check", global::DynamicIsland.Core.Loc.T("S_NewPairingCodeGenerated_dcd87b244a"), duration: 1.8);
    }

    private void OnPhoneCopyFwCmd(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_fwCommand))
        {
            try { Clipboard.SetText(_fwCommand); Toast("Clipboard", global::DynamicIsland.Core.Loc.T("S_FirewallCommandCopied_e1e6e51034"), duration: 2.0); } catch { }
        }
    }
}
