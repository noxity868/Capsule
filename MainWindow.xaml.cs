using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow : Window
{
    private readonly ViewModel _vm = new();
    private readonly Settings _settings = LoadSettings();

    private static Settings LoadSettings()
    {
        bool legacy = Storage.HasPlaintextSecret("settings.json", "BambuAccessCode");
        var s = Storage.Load<Settings>("settings.json");
        // Transparently migrate a plaintext access code to a DPAPI-protected value.
        if (legacy && s.BambuAccessCode.Length > 0) Storage.Save("settings.json", s);
        return s;
    }
    private readonly SystemStats _stats = new();
    private readonly DispatcherTimer _second = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _devices = new() { Interval = TimeSpan.FromSeconds(60) };
    private readonly DispatcherTimer _saveSettings = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int _cpu;

    public MainWindow()
    {
        Loc.Apply(_settings.Language);
        Theme.Apply(_settings);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(Loc.Culture.IetfLanguageTag);
        InitializeComponent();
        DataContext = _vm;
        InitV32();
        SettingsPanel.DataContext = StylesPanel.DataContext = DndOptions.DataContext = AutoTranslateBox.DataContext = OcrTranslateBox.DataContext = _settings;
        ScaleSlider.Value = _settings.Scale;

        InitContent();
        InitFeatures();
        InitShell();
        InitExtras();
        InitLive();
        InitMotion();
        InitPlus();
        ApplyScale();
        BuildSettingsButtons();
        UpdateStats();
        ShowMedia(null);
        if (_settings.Autostart && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DI_DATA_DIR"))) Autostart.Set(true); // refresh the path if the exe was moved

        _settings.PropertyChanged += OnSettingChanged;
        InitHealth();
        InitTasks();
        InitV35();
        InitV36();
        InitV37();
        InitV38A();
        InitV38B();
        InitV38C();
        InitPerformance();
        InitSettingsNav();
        RestoreLastTab();
        InitBambu(); // after the subscription, so a pre-filled serial is saved
        _saveSettings.Tick += (_, _) => { _saveSettings.Stop(); Storage.Save("settings.json", _settings); };
        _second.Tick += async (_, _) => await RefreshAsync();
        _devices.Tick += async (_, _) => await RefreshDevicesAsync();
        Loaded += async (_, _) =>
        {
            _second.Start();
            _devices.Start();
            await RefreshAsync();
            await RefreshDevicesAsync();
        };
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Settings.Theme):
            case nameof(Settings.Accent):
                Theme.Apply(_settings); BuildSettingsButtons(); break;
            case nameof(Settings.Opacity): Theme.Apply(_settings); break;
            case nameof(Settings.Language):
                Loc.Apply(_settings.Language); Theme.ApplyFont(_settings);
                BuildSettingsButtons(); UpdateStats(); UpdateFeatureTexts(); _ = RefreshWeatherAsync(); ApplyV32Settings(); ApplyBambuSettings(); ApplyHealthSettings(); ApplyTasksSettings(); BuildSettingsNav(); ApplyV36Settings(); ApplyV37Settings();
                Storage.Save("settings.json", _settings);
                Dispatcher.BeginInvoke(() =>
                {
                    if (MessageBox.Show(this, Loc.T("RestartLanguage"), "Capsule", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes
                        && Environment.ProcessPath is { } exe)
                    {
                        ((App)Application.Current).RestartPath = exe;
                        Exit();
                    }
                });
                break;
            case nameof(Settings.Visualizer): ApplyVisualizer(); BuildSettingsButtons(); break;
            case nameof(Settings.FontStyle): Theme.ApplyFont(_settings); BuildV38AButtons(); break;
            case nameof(Settings.Position): Reposition(); BuildV38AButtons(); break;
            case nameof(Settings.GlassPanel): Theme.Apply(_settings); ApplyGlassBackdrop(); break;
            case nameof(Settings.LiveBackground): UpdateLiveBackgroundState(); BuildV38AButtons(); break;
            case nameof(Settings.LiveWeatherPill): UpdateWeatherParticlesState(); break;
            case nameof(Settings.Lyrics):
            case nameof(Settings.LyricsOnPill): ResetLyrics(); break;
            case nameof(Settings.Scale): ApplyScale(); break;
            case nameof(Settings.TopOffset):
            case nameof(Settings.OffsetX): Reposition(); break;
            case nameof(Settings.Monitor): Reposition(); BuildSettingsButtons(); break;
            case nameof(Settings.Autostart): Autostart.Set(_settings.Autostart); break;
            case nameof(Settings.HideInFullscreen): CheckFullscreen(); break;
            case nameof(Settings.DoNotDisturb): ApplyDnd(); break;
            case nameof(Settings.DndMuteSound): DoNotDisturb.SyncSound(_settings, _settings.DoNotDisturb); break;
            case nameof(Settings.HudCorner): ApplyGameMode(); break;
            case nameof(Settings.LiveDownloads):
            case nameof(Settings.LiveCalls):
            case nameof(Settings.LiveLayout):
            case nameof(Settings.AutoGameMode): ApplyLive(); break;
            case nameof(Settings.Weather):
            case nameof(Settings.WeatherOnPill):
            case nameof(Settings.VpnIndicator): ApplyPlus(); break;
                case nameof(Settings.VpnScriptPath): _vpn = null; ApplyPlus(); break;
            case nameof(Settings.WeatherCity): ApplyLive(); _ = RefreshWeatherAsync(); break;
            case nameof(Settings.ShowAppMixer):
            case nameof(Settings.ShowCalculator):
            case nameof(Settings.CalculatorCurrency):
            case nameof(Settings.SmartScreenshotMenu):
            case nameof(Settings.ScreenshotMenuSeconds): ApplyV32Settings(); break;
            case nameof(Settings.BambuEnabled):
            case nameof(Settings.BambuPillBadge):
            case nameof(Settings.BambuIp):
            case nameof(Settings.BambuSerial):
            case nameof(Settings.BambuAccessCode): ApplyBambuSettings(); break;
            case nameof(Settings.DiskAlertEnabled):
            case nameof(Settings.DiskAlertGb):
            case nameof(Settings.LoadAlertEnabled):
            case nameof(Settings.LoadAlertPercent):
            case nameof(Settings.HealthQuietInGames): ApplyHealthSettings(); break;
            case nameof(Settings.ShowTaskManager): ApplyTasksSettings(); break;
            case nameof(Settings.ShowNetMonitor):
            case nameof(Settings.ShowNetInPill):
            case nameof(Settings.ShowGpuStats):
            case nameof(Settings.ShowCleaner): ApplyV35Settings(); break;
            case nameof(Settings.GameSummaryEnabled):
            case nameof(Settings.ShowTelemetryGraph): ApplyV36Settings(); break;
            case nameof(Settings.ShowStartupManager):
            case nameof(Settings.RainWarning):
            case nameof(Settings.SearchEnabled):
            case nameof(Settings.CoverAccent):
            case nameof(Settings.EconomyMode): ApplyV37Settings(); break;
        }
        if (e.PropertyName == nameof(Settings.LastTab))
        {
            _lastTabSave?.Stop();
            _lastTabSave?.Start();
            return;
        }
        _lastTabSave?.Stop();
        _saveSettings.Stop();
        _saveSettings.Start();
    }

    private void UpdateStats()
    {
        var now = DateTime.Now;
        _vm.Clock = now.ToString("HH:mm");
        _vm.PillClock = _vm.Clock;
        var date = now.ToString("dddd, d MMMM", Loc.Culture);
        _vm.Date = char.ToUpper(date[0], Loc.Culture) + date[1..];

        var memory = _stats.Memory();
        _vm.CpuText = _cpu + "%";
        _vm.CpuLine = "CPU " + _cpu + "%";
        _vm.CpuShort = _cpu + "%";
        _vm.CpuFraction = Math.Clamp(_cpu / 100.0, 0, 1);
        _vm.RamPercentText = memory.Percent + "%";
        _vm.RamLine = $"RAM {memory.Percent}% · {memory.UsedGb.ToString("0.0", Loc.Culture)} {Loc.T("Of")} {memory.TotalGb.ToString("0.0", Loc.Culture)} {Loc.T("Gb")}";
        _vm.RamShort = memory.Percent + "%";
        _vm.RamFraction = Math.Clamp(memory.Percent / 100.0, 0, 1);

        var power = _stats.Power();
        // A desktop PC has no battery: it is simply on mains power.
        _vm.BatteryText = power.HasBattery ? power.Percent + "%" : "AC";
    }

    private async Task RefreshAsync()
    {
        _cpu = _stats.Cpu();
        UpdateStats();
        TickFeatures();
        WakeVisualizerIfNeeded();
        bool pollMedia = _expanded || _vm.Playing ? (!EconomyActive || _ecoTicks % 2 == 0) : (_ticks % 4 == 0);
        if (pollMedia) await RefreshMediaAsync();
        UpdateCompact();
    }

    private async Task RefreshDevicesAsync()
    {
        var list = await Task.Run(BluetoothBattery.Read);
        if (list.SequenceEqual(_vm.Devices)) return;
        _vm.Devices.Clear();
        foreach (var d in list) _vm.Devices.Add(d);
    }

    private void OnExit(object sender, RoutedEventArgs e) => Exit();

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs || !IsInitialized) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            _mixerTimer.Stop();
            OnTasksHidden();
            if (Tabs.SelectedItem is TabItem sel && !string.IsNullOrEmpty(sel.Name) && sel.Visibility == Visibility.Visible)
                _settings.LastTab = sel.Name;
            if (_expanded) BeginTransition("tab " + (Tabs.SelectedItem as FrameworkElement)?.Name);
            SlideTabContent();
            if (_expanded) QueueTabRefresh();
            if (Math.Abs(Panel.Height - PanelTargetHeight()) >= 1)
                Dispatcher.BeginInvoke(ResizePanel, DispatcherPriority.Loaded);
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            EndTransition();
        }
        finally { PerfDuration("tab handler", started); }
    }

    public void SaveAll()
    {
        // Never leave Windows notifications switched off behind us.
        if (_settings.DoNotDisturb) _settings.DoNotDisturb = false;
        Storage.Save("settings.json", _settings);
        SaveClips();
        SaveShelf();
        _usage.Save();
        SaveV36();
    }

    // ---------- v3.6.0 quick-jump Settings sections & remembered tab ----------

    private int _settingsSection;

    private void InitSettingsNav()
    {
        BuildSettingsNav();
        ShowSettingsSection(0, animate: false);
    }

    private void BuildSettingsNav()
    {
        if (SettingsNavButtons is null) return;
        SettingsNavButtons.Children.Clear();
        var keys = new[] { "SetSecGeneral", "SetSecLive", "SetSecTools", "SetSecPrinter", "SetSecHealth" };
        for (int i = 0; i < keys.Length; i++)
        {
            int idx = i;
            SettingsNavButtons.Children.Add(Choice(Loc.T(keys[i]), _settingsSection == idx, () => ShowSettingsSection(idx, animate: true)));
        }
    }

    private void ShowSettingsSection(int index, bool animate = true)
    {
        _settingsSection = Math.Clamp(index, 0, 4);
        var sections = new[] { SettingsSecGeneral, SettingsSecLive, SettingsSecTools, SettingsSecPrinter, SettingsSecHealth };
        for (int i = 0; i < sections.Length; i++)
            sections[i].Visibility = i == _settingsSection ? Visibility.Visible : Visibility.Collapsed;
        BuildSettingsNav();
        SettingsScroll.ScrollToTop();
        if (animate) AnimateModeSwitch(sections[_settingsSection]);
    }

    private void RestoreLastTab()
    {
        if (string.IsNullOrWhiteSpace(_settings.LastTab)) return;
        foreach (var item in Tabs.Items.OfType<TabItem>())
        {
            if (item.Name == _settings.LastTab && item.Visibility == Visibility.Visible)
            {
                Tabs.SelectedItem = item;
                return;
            }
        }
        Tabs.SelectedItem = HomeTab;
    }

    private void Exit()
    {
        _second.Stop();
        _devices.Stop();
        _taskTimer.Stop();
        _fps.Dispose();
        SaveAll();
        DisposeV38A();
        DisposeV38B();
        DisposeV38C();
        DisposeShell();
        Application.Current.Shutdown();
    }
}
