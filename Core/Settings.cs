namespace DynamicIsland.Core;

public sealed class Settings : Observable
{
    private string _theme = "black", _accent = "", _language = "en", _visualizer = "grass";
    private double _opacity = 1.0, _scale = 1.0, _topOffset = 8, _offsetX;
    private int _monitor = -1;
    private bool _hideFullscreen = true, _autostart, _hover = true, _clipboard = true;
    private bool _lyrics = true, _lyricsPill = true, _dnd, _dndMute, _game, _gameHud = true, _hudCorner = true;

    public string Theme { get => _theme; set => Set(ref _theme, value ?? "black"); }
    /// <summary>Custom accent as #RRGGBB; empty means "use the theme accent".</summary>
    public string Accent { get => _accent; set => Set(ref _accent, value ?? ""); }
    public string Language { get => _language; set => Set(ref _language, Loc.Normalize(value)); }
    /// <summary>none, grass or wave.</summary>
    public string Visualizer { get => _visualizer; set => Set(ref _visualizer, value is "none" or "wave" or "bars" or "pulse" ? value : "grass"); }
    public double Opacity { get => _opacity; set => Set(ref _opacity, Clamp(value, 0.5, 1.0, 1.0)); }
    public double Scale { get => _scale; set => Set(ref _scale, Clamp(value, 0.8, 1.4, 1.0)); }
    public double TopOffset { get => _topOffset; set => Set(ref _topOffset, Clamp(value, 0, 200, 8)); }
    /// <summary>Horizontal shift from the monitor centre, in device independent pixels.</summary>
    public double OffsetX { get => _offsetX; set => Set(ref _offsetX, double.IsFinite(value) ? value : 0); }
    /// <summary>-1 = primary monitor.</summary>
    public int Monitor { get => _monitor; set => Set(ref _monitor, value); }
    public bool HideInFullscreen { get => _hideFullscreen; set => Set(ref _hideFullscreen, value); }
    public bool Autostart { get => _autostart; set => Set(ref _autostart, value); }
    public bool ExpandOnHover { get => _hover; set => Set(ref _hover, value); }
    public bool ClipboardHistory { get => _clipboard; set => Set(ref _clipboard, value); }
    public bool Lyrics { get => _lyrics; set => Set(ref _lyrics, value); }
    public bool LyricsOnPill { get => _lyricsPill; set => Set(ref _lyricsPill, value); }

    public bool DoNotDisturb { get => _dnd; set => Set(ref _dnd, value); }
    public bool DndMuteSound { get => _dndMute; set => Set(ref _dndMute, value); }
    /// <summary>What to restore when do-not-disturb ends: -1 = the registry value did not exist.</summary>
    public int DndPreviousToast { get; set; } = -1;
    public bool DndDidMute { get; set; }
    /// <summary>Last colour taken with the eyedropper, #RRGGBB.</summary>
    public string LastColor { get; set; } = "";

    public bool GameMode { get => _game; set => Set(ref _game, value); }
    public bool GameHud { get => _gameHud; set => Set(ref _gameHud, value); }
    public bool HudCorner { get => _hudCorner; set => Set(ref _hudCorner, value); }

    // ---------- live activities ----------

    private bool _liveCopy = true, _liveLayout = true, _liveDownloads = true, _liveCalls = true, _liveUsb = true, _livePower = true;
    private bool _autoTranslate, _autoGame = true, _weather = true, _weatherPill;
    private string _city = "";

    private bool _greeting = true;
    public bool Greeting { get => _greeting; set => Set(ref _greeting, value); }
    private bool _vpnIndicator = true, _ocrTranslate;
    public bool VpnIndicator { get => _vpnIndicator; set => Set(ref _vpnIndicator, value); }
    /// <summary>Translate recognised text and copy the translation instead.</summary>
    public bool OcrTranslate { get => _ocrTranslate; set => Set(ref _ocrTranslate, value); }
    public bool LiveCopy { get => _liveCopy; set => Set(ref _liveCopy, value); }
    public bool LiveLayout { get => _liveLayout; set => Set(ref _liveLayout, value); }
    public bool LiveDownloads { get => _liveDownloads; set => Set(ref _liveDownloads, value); }
    public bool LiveCalls { get => _liveCalls; set => Set(ref _liveCalls, value); }
    public bool LiveUsb { get => _liveUsb; set => Set(ref _liveUsb, value); }
    public bool LivePower { get => _livePower; set => Set(ref _livePower, value); }
    /// <summary>Off until the user turns it on: copied text is sent to Google.</summary>
    public bool AutoTranslate { get => _autoTranslate; set => Set(ref _autoTranslate, value); }
    public bool AutoGameMode { get => _autoGame; set => Set(ref _autoGame, value); }
    public bool Weather { get => _weather; set => Set(ref _weather, value); }
    public bool WeatherOnPill { get => _weatherPill; set => Set(ref _weatherPill, value); }
    /// <summary>Empty means no weather location has been chosen.</summary>
    public string WeatherCity { get => _city; set => Set(ref _city, value ?? ""); }


    // ---------- v3.2 tools ----------

    private bool _showMixer = true, _showCalc = true, _shotMenu = true;
    private string _calcCurrency = "EUR";
    private int _shotSeconds = 6;
    /// <summary>Per-app volume mixer in Tools.</summary>
    public bool ShowAppMixer { get => _showMixer; set => Set(ref _showMixer, value); }
    /// <summary>Calculator and converter in Tools.</summary>
    public bool ShowCalculator { get => _showCalc; set => Set(ref _showCalc, value); }
    /// <summary>Target currency when only the source currency is typed.</summary>
    public string CalculatorCurrency { get => _calcCurrency; set => Set(ref _calcCurrency, value is "USD" or "EUR" or "RUB" ? value : "EUR"); }
    /// <summary>Action pill after a screenshot lands in the clipboard.</summary>
    public bool SmartScreenshotMenu { get => _shotMenu; set => Set(ref _shotMenu, value); }
    public int ScreenshotMenuSeconds { get => _shotSeconds; set => Set(ref _shotSeconds, value is 4 or 10 ? value : 6); }

    // ---------- v3.2.1 Bambu Lab printer ----------

    private bool _bambu, _bambuPill = true;
    private string _bambuIp = "", _bambuSerial = "", _bambuCode = "";
    /// <summary>Live status of the Bambu Lab printer. Off until configured.</summary>
    public bool BambuEnabled { get => _bambu; set => Set(ref _bambu, value); }
    public bool BambuPillBadge { get => _bambuPill; set => Set(ref _bambuPill, value); }
    public string BambuIp { get => _bambuIp; set => Set(ref _bambuIp, (value ?? "").Trim()); }
    public string BambuSerial { get => _bambuSerial; set => Set(ref _bambuSerial, (value ?? "").Trim()); }
    /// <summary>LAN access code. Stored locally, protected with Windows DPAPI, never written to the log.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(DpapiConverter))]
    public string BambuAccessCode { get => _bambuCode; set => Set(ref _bambuCode, value ?? ""); }

    // ---------- v3.3.0 disk and load alerts ----------

    private bool _diskAlert = true, _loadAlert = true, _healthQuiet = true;
    private int _diskAlertGb = 10, _loadAlertPercent = 85;
    /// <summary>Warn when a fixed drive has little free space.</summary>
    public bool DiskAlertEnabled { get => _diskAlert; set => Set(ref _diskAlert, value); }
    public int DiskAlertGb { get => _diskAlertGb; set => Set(ref _diskAlertGb, value is 5 or 20 ? value : 10); }
    /// <summary>Warn about a runaway CPU process or very high RAM usage.</summary>
    public bool LoadAlertEnabled { get => _loadAlert; set => Set(ref _loadAlert, value); }
    public int LoadAlertPercent { get => _loadAlertPercent; set => Set(ref _loadAlertPercent, value is 80 or 90 ? value : 85); }
    /// <summary>No CPU/RAM alerts while Auto Game Mode sees a game.</summary>
    public bool HealthQuietInGames { get => _healthQuiet; set => Set(ref _healthQuiet, value); }

    // ---------- v3.4.0 native Rust task manager ----------

    private bool _showTaskManager = true;
    /// <summary>Show the native Rust Task Manager tab.</summary>
    public bool ShowTaskManager { get => _showTaskManager; set => Set(ref _showTaskManager, value); }

    // ---------- v3.5.0 network, GPU and cleaner ----------

    private bool _showNetMonitor = true, _showNetInPill, _showGpuStats = true, _showCleaner = true;
    /// <summary>Live download/upload speed and ping on the Home tab.</summary>
    public bool ShowNetMonitor { get => _showNetMonitor; set => Set(ref _showNetMonitor, value); }
    /// <summary>Compact speed and ping in the collapsed pill.</summary>
    public bool ShowNetInPill { get => _showNetInPill; set => Set(ref _showNetInPill, value); }
    /// <summary>GPU load and temperature next to CPU/RAM.</summary>
    public bool ShowGpuStats { get => _showGpuStats; set => Set(ref _showGpuStats, value); }
    /// <summary>Smart temp files and Recycle Bin cleaner in Tools.</summary>
    public bool ShowCleaner { get => _showCleaner; set => Set(ref _showCleaner, value); }

    // ---------- v3.5.2 personal, local-only preferences ----------

    private string _greetingName = "", _vpnScript = "";
    /// <summary>Name used in the greeting. Empty means the Windows user name.</summary>
    public string GreetingName { get => _greetingName; set => Set(ref _greetingName, (value ?? "").Trim()); }
    /// <summary>Optional PowerShell script for toggling a VPN. Relative paths are resolved against the user profile.</summary>
    public string VpnScriptPath { get => _vpnScript; set => Set(ref _vpnScript, (value ?? "").Trim()); }

    // ---------- v3.6.0 navigation ----------

    private bool _gameSummary = true, _showTelemetryGraph = true;
    /// <summary>Show a summary pill after a detected game exits and keep local session history.</summary>
    public bool GameSummaryEnabled { get => _gameSummary; set => Set(ref _gameSummary, value); }
    /// <summary>Sample and show the 60-minute GPU temp / GPU load / CPU load graph in Statistics.</summary>
    public bool ShowTelemetryGraph { get => _showTelemetryGraph; set => Set(ref _showTelemetryGraph, value); }

    private string _lastTab = "HomeTab";
    /// <summary>Last active tab name, restored on startup.</summary>
    public string LastTab { get => _lastTab; set => Set(ref _lastTab, string.IsNullOrWhiteSpace(value) ? "HomeTab" : value); }

    // ---------- v3.7.0 startup, forecast, search, cover colour, custom hotkeys, economy ----------

    private bool _showStartup = true, _rainWarning = true, _searchEnabled = true, _coverAccent = true;
    private string _economyMode = "auto";
    private string _hkExpand = HotkeyDefaults.Expand, _hkHide = HotkeyDefaults.Hide, _hkTranslate = HotkeyDefaults.Translate,
                   _hkOcr = HotkeyDefaults.Ocr, _hkSearch = HotkeyDefaults.Search;

    public bool ShowStartupManager { get => _showStartup; set => Set(ref _showStartup, value); }
    public bool RainWarning { get => _rainWarning; set => Set(ref _rainWarning, value); }
    public bool SearchEnabled { get => _searchEnabled; set => Set(ref _searchEnabled, value); }
    public bool CoverAccent { get => _coverAccent; set => Set(ref _coverAccent, value); }
    /// <summary>"off", "auto" or "always".</summary>
    public string EconomyMode { get => _economyMode; set => Set(ref _economyMode, value is "off" or "always" ? value : "auto"); }

    public string HotkeyExpand { get => _hkExpand; set => Set(ref _hkExpand, value ?? ""); }
    public string HotkeyHide { get => _hkHide; set => Set(ref _hkHide, value ?? ""); }
    public string HotkeyTranslate { get => _hkTranslate; set => Set(ref _hkTranslate, value ?? ""); }
    public string HotkeyOcr { get => _hkOcr; set => Set(ref _hkOcr, value ?? ""); }
    public string HotkeySearch { get => _hkSearch; set => Set(ref _hkSearch, value ?? ""); }

    // ---------- v3.8.0-a fonts, position, Win11 glass panel, live backgrounds, live weather pill ----------

    private string _fontStyle = "classic", _position = "top-center", _liveBackground = "none";
    private bool _glassPanel = false, _liveWeatherPill = true;

    /// <summary>"classic", "mono", "strict", "handwritten", "bold" or "thin".</summary>
    public string FontStyle { get => _fontStyle; set => Set(ref _fontStyle, value is "mono" or "strict" or "handwritten" or "bold" or "thin" ? value : "classic"); }
    /// <summary>"top-center", "top-left", "top-right" or "bottom".</summary>
    public string Position { get => _position; set => Set(ref _position, value is "top-left" or "top-right" or "bottom" ? value : "top-center"); }
    /// <summary>Translucent Windows 11 glass backdrop using acrylic accent policy (falls back cleanly).</summary>
    public bool GlassPanel { get => _glassPanel; set => Set(ref _glassPanel, value); }
    /// <summary>"none", "rain", "lava" or "aurora".</summary>
    public string LiveBackground { get => _liveBackground; set => Set(ref _liveBackground, value is "rain" or "lava" or "aurora" ? value : "none"); }
    /// <summary>Subtle snow or rain particles in the collapsed pill matching current weather.</summary>
    public bool LiveWeatherPill { get => _liveWeatherPill; set => Set(ref _liveWeatherPill, value); }

    private static double Clamp(double v, double min, double max, double fallback) =>
        double.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    // ---------- v3.8.0-b scenes, to-do sprout, holiday effects, Steam downloads, messenger notifications ----------

    private string _activeScene = "normal", _holidayPreview = "auto", _birthdayDate = "";
    private bool _showScenes = true, _showTodos = true, _holidayEffects = true, _holidayExtras = false, _liveSteamDownloads = true, _liveMessengerNotifications = true;
    private bool _phoneLinkEnabled = false;
    private int _phoneLinkPort = 48730;

    /// <summary>"normal", "study", "game", "cinema" or "night".</summary>
    public string ActiveScene { get => _activeScene; set => Set(ref _activeScene, value == "work" ? "study" : (value is "study" or "game" or "cinema" or "night" ? value : "normal")); }
    public bool ShowScenes { get => _showScenes; set => Set(ref _showScenes, value); }
    public bool ShowTodos { get => _showTodos; set => Set(ref _showTodos, value); }
    public bool HolidayEffects { get => _holidayEffects; set => Set(ref _holidayEffects, value); }
    /// <summary>Optional extra seasonal effects (Valentine, Spring, May 9, Halloween). Off by default; New Year & Birthday fireworks stay on.</summary>
    public bool HolidayExtras { get => _holidayExtras; set => Set(ref _holidayExtras, value); }
    /// <summary>"auto", "fireworks", "newyear", "spring" or "none".</summary>
    public string HolidayPreview { get => _holidayPreview; set => Set(ref _holidayPreview, value is "fireworks" or "newyear" or "valentine" or "spring" or "halloween" or "none" ? value : "auto"); }
    /// <summary>Local-only birthday date as DD.MM (e.g. "15.05") for birthday fireworks. Excluded from settings export.</summary>
    public string BirthdayDate { get => _birthdayDate; set => Set(ref _birthdayDate, (value ?? "").Trim()); }
    public bool LiveSteamDownloads { get => _liveSteamDownloads; set => Set(ref _liveSteamDownloads, value); }
    public bool LiveMessengerNotifications { get => _liveMessengerNotifications; set => Set(ref _liveMessengerNotifications, value); }

    // ---------- v3.8.0 Stage C: LAN-only Phone Link ----------
    public bool PhoneLinkEnabled { get => _phoneLinkEnabled; set => Set(ref _phoneLinkEnabled, value); }
    public int PhoneLinkPort { get => _phoneLinkPort; set => Set(ref _phoneLinkPort, value is >= 1024 and <= 65535 ? value : 48730); }
}
