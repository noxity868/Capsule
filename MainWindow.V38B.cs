using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DynamicIsland.Controls;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public sealed class TodoItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Text { get; set; } = "";
    public bool Done { get; set; }
}

/// <summary>v3.8.0-b: Scenes, To-Do with growing sprout, Holiday effects, Steam download progress, USB open/eject HUD, Telegram/Discord UserNotificationListener.</summary>
public partial class MainWindow
{
    private readonly SteamWatcher _steam = new();
    private readonly NotificationWatcher _notif = new();
    private readonly DispatcherTimer _v38bPoll = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly DispatcherTimer _usbHudTimer = new() { Interval = TimeSpan.FromSeconds(7) };

    private readonly ObservableCollection<TodoItem> _todos = new();
    private bool _v38bBusy;
    private SteamDownloadState? _steamDownload;
    private UsbDriveInfo? _usbHudDrive;
    private bool _usbHudShown;

    // Saved state before entering a non-normal scene so returning to "normal" restores cleanly
    private bool _sceneSaved;
    private bool _scenePrevDnd, _scenePrevGame, _scenePrevHideFs;
    private double _scenePrevOpacity = 1.0;

    private void InitV38B()
    {
        LoadTodos();
        if (TodoList is not null) TodoList.ItemsSource = _todos;
        RefreshTodoUi();

        _v38bPoll.Tick += async (_, _) => await PollV38BAsync();
        _v38bPoll.Start();

        _usbHudTimer.Tick += (_, _) => HideUsbHud();

        BuildV38BButtons();
        UpdateHolidayState();
        UpdateNotifPermissionUi();
        RefreshUsbDrivesPanel();
        UpdateHomeV38BChips();
        if (BirthdayBox is not null) BirthdayBox.Text = _settings.BirthdayDate;
    }

    private void OnBirthdayLostFocus(object sender, RoutedEventArgs e)
    {
        if (BirthdayBox is null) return;
        _settings.BirthdayDate = BirthdayBox.Text.Trim();
        UpdateHolidayState();
    }

    private void DisposeV38B()
    {
        _v38bPoll.Stop();
        _usbHudTimer.Stop();
        SaveTodos();
    }

    private void ApplyV38BSettings()
    {
        BuildV38BButtons();
        UpdateHolidayState();
        UpdateNotifPermissionUi();
        UpdateHomeV38BChips();
    }

    private void BuildV38BButtons()
    {
        if (HolidayButtons is not null)
        {
            HolidayButtons.Children.Clear();
            foreach (var (id, key) in new[]
            {
                ("auto", "HolidayAuto"),
                ("fireworks", "HolidayFireworks"),
                ("newyear", "HolidayNewYear"),
                ("none", "HolidayOff"),
            })
            {
                var h = id;
                HolidayButtons.Children.Add(Choice(Loc.T(key), _settings.HolidayPreview == h, () => _settings.HolidayPreview = h));
            }
        }

        if (SceneCardsPanel is not null)
        {
            foreach (var btn in SceneCardsPanel.Children.OfType<Button>())
            {
                bool active = btn.Tag is string s && s == _settings.ActiveScene;
                btn.BorderBrush = active ? (System.Windows.Media.Brush)FindResource("AccentBrush") : Theme.Solid(System.Windows.Media.Color.FromRgb(0x22, 0x28, 0x3A));
                btn.BorderThickness = new Thickness(active ? 1.5 : 1);
            }
        }
    }

    // ---------- 1. Scenes (Normal / Work / Gaming / Cinema / Night) ----------

    private void OnScenePick(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string scene) ApplyScene(scene);
    }

    private void OnHomeSceneChipClick(object sender, MouseButtonEventArgs e)
    {
        Tabs.SelectedItem = ScenesTab;
    }

    private void OnHomeTodoChipClick(object sender, MouseButtonEventArgs e)
    {
        Tabs.SelectedItem = TodosTab;
    }

    private void ApplyScene(string scene)
    {
        if (scene != "normal" && !_sceneSaved)
        {
            _scenePrevDnd = _settings.DoNotDisturb;
            _scenePrevGame = _settings.GameMode;
            _scenePrevHideFs = _settings.HideInFullscreen;
            _scenePrevOpacity = _settings.Opacity;
            _sceneSaved = true;
        }

        _settings.ActiveScene = scene;
        switch (scene)
        {
            case "study":
                _settings.GameMode = false;
                if (!_settings.DoNotDisturb) { DoNotDisturb.Enable(_settings); _settings.DoNotDisturb = true; }
                _settings.Opacity = 1.0;
                break;
            case "game":
                if (_settings.DoNotDisturb) { DoNotDisturb.Disable(_settings); _settings.DoNotDisturb = false; }
                _settings.GameMode = true;
                _settings.GameHud = true;
                break;
            case "cinema":
                _settings.GameMode = false;
                _settings.HideInFullscreen = true;
                if (!_settings.DoNotDisturb) { DoNotDisturb.Enable(_settings); _settings.DoNotDisturb = true; }
                _settings.LiveBackground = "none";
                break;
            case "night":
                _settings.GameMode = false;
                _settings.Opacity = 0.86;
                break;
            default: // normal
                if (_sceneSaved)
                {
                    if (_settings.DoNotDisturb != _scenePrevDnd)
                    {
                        if (_scenePrevDnd) DoNotDisturb.Enable(_settings); else DoNotDisturb.Disable(_settings);
                        _settings.DoNotDisturb = _scenePrevDnd;
                    }
                    _settings.GameMode = _scenePrevGame;
                    _settings.HideInFullscreen = _scenePrevHideFs;
                    _settings.Opacity = _scenePrevOpacity;
                    _sceneSaved = false;
                }
                break;
        }

        Theme.Apply(_settings);
        BuildV38BButtons();
        UpdateHomeV38BChips();
        Toast("Check", SceneDisplayName(scene), duration: 1.8);
    }

    private static string SceneDisplayName(string scene) => scene switch
    {
        "study" => Loc.T("SceneStudy"),
        "game" => Loc.T("SceneGame"),
        "cinema" => Loc.T("SceneCinema"),
        "night" => Loc.T("SceneNight"),
        _ => Loc.T("SceneNormal"),
    };

    // ---------- 2. To-Do List with Growing Sprout ----------

    private void LoadTodos()
    {
        _todos.Clear();
        var items = Storage.Load<List<TodoItem>>("todos.json");
        foreach (var it in items)
            if (!string.IsNullOrWhiteSpace(it.Text)) _todos.Add(it);
    }

    private void SaveTodos() => Storage.Save("todos.json", _todos.ToList());

    private void OnTodoAddClick(object sender, RoutedEventArgs e) => AddTodoFromBox();

    private void OnTodoKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { AddTodoFromBox(); e.Handled = true; }
    }

    private void AddTodoFromBox()
    {
        if (TodoInputBox is null) return;
        string text = (TodoInputBox.Text ?? "").Trim();
        if (text.Length == 0) return;
        _todos.Insert(0, new TodoItem { Text = text, Done = false });
        TodoInputBox.Text = "";
        SaveTodos();
        RefreshTodoUi();
    }

    private void OnTodoToggle(object sender, RoutedEventArgs e)
    {
        SaveTodos();
        RefreshTodoUi();
    }

    private void OnTodoDelete(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is TodoItem item)
        {
            _todos.Remove(item);
            SaveTodos();
            RefreshTodoUi();
        }
    }

    private void OnTodoClearDone(object sender, RoutedEventArgs e)
    {
        var done = _todos.Where(t => t.Done).ToList();
        foreach (var it in done) _todos.Remove(it);
        SaveTodos();
        RefreshTodoUi();
    }

    private void RefreshTodoUi()
    {
        int total = _todos.Count;
        int done = _todos.Count(t => t.Done);
        double frac = total > 0 ? (double)done / total : 0.0;
        if (TodoSprout is not null) TodoSprout.Progress = frac;
        if (TodoStatsText is not null)
        {
            bool en = Loc.Language == "en";
            TodoStatsText.Text = total == 0
                ? (global::DynamicIsland.Core.Loc.T("S_AddATaskTo_6664956a98"))
                : (done == total
                    ? (global::DynamicIsland.Core.Loc.F("S_AllDoneInFull_5f7f8c360e", total))
                    : (global::DynamicIsland.Core.Loc.F("S_OfDone_4abfcf63a3", done, total, (int)Math.Round(frac * 100))));
        }
        if (TodoEmptyText is not null) TodoEmptyText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateHomeV38BChips();
    }

    private void UpdateHomeV38BChips()
    {
        if (HomeSceneChip is not null)
        {
            HomeSceneChip.Visibility = _settings.ShowScenes ? Visibility.Visible : Visibility.Collapsed;
            if (HomeSceneText is not null) HomeSceneText.Text = SceneDisplayName(_settings.ActiveScene) + " ▾";
        }
        if (HomeTodoChip is not null)
        {
            HomeTodoChip.Visibility = _settings.ShowTodos ? Visibility.Visible : Visibility.Collapsed;
            int total = _todos.Count, done = _todos.Count(t => t.Done);
            if (HomeTodoText is not null)
                HomeTodoText.Text = total > 0 ? $"{done}/{total}" : (global::DynamicIsland.Core.Loc.T("Todos"));
        }
    }

    // ---------- 3. Holiday Effects ----------

    private void UpdateHolidayState()
    {
        if (HolidayFx is null) return;
        string kind = "none";
        if (_settings.HolidayEffects && !EconomyActive && !HudActive && IsVisible)
        {
            kind = _settings.HolidayPreview == "auto"
                ? HolidayOverlay.DetectForDate(DateTime.Now, _settings.BirthdayDate, _settings.HolidayExtras)
                : _settings.HolidayPreview;
        }
        HolidayFx.Kind = kind;
        HolidayFx.Visibility = kind == "none" ? Visibility.Collapsed : Visibility.Visible;
        SyncEffectsTimer();
    }

    // ---------- 4 & 6. Background Poll: Steam Downloads + Telegram/Discord Notifications ----------

    private async Task PollV38BAsync()
    {
        if (_v38bBusy || !IsVisible) return;
        _v38bBusy = true;
        try
        {
            if (_settings.LiveSteamDownloads)
            {
                var st = await Task.Run(() => _steam.Poll());
                _steamDownload = st;
                UpdateSteamUi();
            }
            else if (_steamDownload is not null)
            {
                _steamDownload = null;
                UpdateSteamUi();
            }

            if (_settings.LiveMessengerNotifications && !HudActive && !_settings.DoNotDisturb)
            {
                var toasts = await _notif.PollNewAsync();
                if (toasts.Count > 0)
                {
                    var latest = toasts[^1];
                    string text = string.IsNullOrWhiteSpace(latest.Body)
                        ? $"{latest.App}: {latest.Title}"
                        : $"{latest.App} · {latest.Title}: {latest.Body}";
                    Toast("Globe", text, duration: 3.4, priority: 2);
                }
            }
        }
        catch { }
        finally { _v38bBusy = false; }
    }

    private void UpdateSteamUi()
    {
        if (SteamPillBar is null || SteamPillText is null) return;
        if (_steamDownload is { } s && !HudActive)
        {
            string spd = s.BytesPerSec > 1048576 ? global::DynamicIsland.Core.Loc.F("S_MBS_74367e0fdd", s.BytesPerSec / 1048576.0) : "";
            SteamPillText.Text = $"Steam: {s.Name} {s.Percent}%{spd}";
            SteamPillBar.Visibility = Visibility.Visible;
        }
        else
        {
            SteamPillBar.Visibility = Visibility.Collapsed;
        }
    }

    // ---------- 5. USB Drive Open / Safe Eject ----------

    private void OnUsbVolumeArrived()
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(700);
            var drives = await Task.Run(UsbDriveService.ListRemovable);
            RefreshUsbDrivesPanel(drives);
            if (drives.Count > 0 && !_expanded && !HudActive)
                ShowUsbHud(drives[^1]);
        });
    }

    private void OnUsbVolumeRemoved()
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(400);
            var drives = await Task.Run(UsbDriveService.ListRemovable);
            RefreshUsbDrivesPanel(drives);
            if (_usbHudShown && _usbHudDrive is not null && !drives.Any(d => d.Letter == _usbHudDrive.Letter))
                HideUsbHud();
        });
    }

    private void ShowUsbHud(UsbDriveInfo drive)
    {
        _usbHudDrive = drive;
        _usbHudShown = true;
        if (UsbHudLabel is not null) UsbHudLabel.Text = drive.DisplayName;
        UpdateCompact();
        _usbHudTimer.Stop();
        _usbHudTimer.Start();
    }

    private void HideUsbHud()
    {
        _usbHudTimer.Stop();
        if (!_usbHudShown) return;
        _usbHudShown = false;
        _usbHudDrive = null;
        UpdateCompact();
    }

    private void OnUsbHudOpen(object sender, RoutedEventArgs e)
    {
        if (_usbHudDrive is not null) UsbDriveService.OpenDrive(_usbHudDrive.Root);
        HideUsbHud();
    }

    private async void OnUsbHudEject(object sender, RoutedEventArgs e)
    {
        if (_usbHudDrive is null) return;
        var letter = _usbHudDrive.Letter;
        HideUsbHud();
        bool ok = await Task.Run(() => UsbDriveService.TryEject(letter));
        Toast("Usb", Loc.T(ok ? "UsbEjected" : "UsbEjectBusy"), duration: 2.6);
        RefreshUsbDrivesPanel();
    }

    private void OnUsbHudClose(object sender, RoutedEventArgs e) => HideUsbHud();

    private void RefreshUsbDrivesPanel(List<UsbDriveInfo>? preloaded = null)
    {
        if (UsbDrivesPanel is null) return;
        var drives = preloaded ?? UsbDriveService.ListRemovable();
        UsbDrivesPanel.Children.Clear();
        if (UsbSectionCard is not null)
            UsbSectionCard.Visibility = drives.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in drives)
        {
            var drive = d;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            var ejectBtn = new Button { Content = Loc.T("UsbEject"), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0) };
            ejectBtn.Click += async (_, _) =>
            {
                bool ok = await Task.Run(() => UsbDriveService.TryEject(drive.Letter));
                Toast("Usb", Loc.T(ok ? "UsbEjected" : "UsbEjectBusy"), duration: 2.6);
                RefreshUsbDrivesPanel();
            };
            DockPanel.SetDock(ejectBtn, Dock.Right);
            var openBtn = new Button { Content = Loc.T("UsbOpen"), Padding = new Thickness(10, 4, 10, 4), FontSize = 11.5 };
            openBtn.Click += (_, _) => UsbDriveService.OpenDrive(drive.Root);
            DockPanel.SetDock(openBtn, Dock.Right);
            var txt = new TextBlock { Text = $"{drive.DisplayName}  {drive.SizeText}", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(ejectBtn);
            row.Children.Add(openBtn);
            row.Children.Add(txt);
            UsbDrivesPanel.Children.Add(row);
        }
    }

    // ---------- 6. Telegram / Discord UserNotificationListener Grant UI ----------

    private void UpdateNotifPermissionUi()
    {
        if (NotifStatusText is null) return;
        _notif.CheckAccess();
        bool en = Loc.Language == "en";
        NotifStatusText.Text = _notif.Status switch
        {
            "allowed" => global::DynamicIsland.Core.Loc.T("S_StatusAllowedTelegramDiscord_9d5e21482d"),
            "denied" => global::DynamicIsland.Core.Loc.T("S_StatusDeniedEnableIn_9b61dc0b4a"),
            "unsupported" => global::DynamicIsland.Core.Loc.T("S_StatusWindowsRequiresPackaged_4c164e50e3"),
            _ => global::DynamicIsland.Core.Loc.T("S_StatusPermissionNotRequested_757d451c92"),
        };
        if (OpenNotifSettingsBtn is not null)
            OpenNotifSettingsBtn.Visibility = _notif.Status is "denied" or "unsupported" ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnGrantNotifAccess(object sender, RoutedEventArgs e)
    {
        await _notif.RequestAccessAsync();
        UpdateNotifPermissionUi();
        if (_notif.Status == "allowed")
            Toast("Check", global::DynamicIsland.Core.Loc.T("S_NotificationAccessGranted_312cf6f98b"), duration: 2.2);
    }

    private void OnOpenNotifSettings(object sender, RoutedEventArgs e)
    {
        NotificationWatcher.OpenWindowsNotificationPrivacy();
    }
}
