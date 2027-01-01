using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using System.Windows.Media;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public sealed class ClipItem : Observable
{
    private bool _pinned;
    public string Text { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;
    public bool Pinned { get => _pinned; set { if (Set(ref _pinned, value)) Raise(nameof(PinFill)); } }
    private bool _copied;
    /// <summary>Briefly true after a click, for the "copied" mark.</summary>
    [JsonIgnore] public bool Copied { get => _copied; set { if (Set(ref _copied, value)) Raise(nameof(Stamp)); } }
    [JsonIgnore] public string Stamp => Copied ? Loc.T("Copied") + " ✓" : TimeText;

    [JsonIgnore] public string Preview
    {
        get
        {
            var head = Text.Length > 300 ? Text[..300] : Text;
            return head.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        }
    }
    [JsonIgnore] public string TimeText => At.ToString("HH:mm");
    [JsonIgnore] public Brush PinFill => Pinned ? Brushes.White : Brushes.Transparent;
}

public sealed class ShelfItem
{
    public string Path { get; init; } = "";
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : Path;
    public ImageSource? Icon { get; init; }
}

public sealed record UsageRow(string Name, ImageSource? Icon, string Time, double Share);
public sealed record GameSessionRow(string Name, ImageSource? Icon, string When, string Duration, string FpsText, string PingText);

/// <summary>Bindable state: every change notification goes through one dictionary-free base.</summary>
public sealed class ViewModel : Observable
{
    public ObservableCollection<ClipItem> Clips { get; } = new();
    public ObservableCollection<ShelfItem> Shelf { get; } = new();
    public ObservableCollection<BtDevice> Devices { get; } = new();
    public ObservableCollection<UsageRow> Usage { get; } = new();
    public ObservableCollection<GameSessionRow> GameSessions { get; } = new();

    private string _clock = "", _pillClock = "", _pillText = "", _hud = "", _date = "", _cpuText = "0%", _cpuLine = "CPU 0%", _ramLine = "", _ramPercent = "", _battery = "";
    private string _ringText = "", _appName = "", _appToday = "", _appSession = "00:00:00", _statsTotal = "", _timerText = "25:00", _timerButton = "", _dndState = "";
    private string _ping = "—", _refresh = "—", _title = "", _artist = "", _source = "", _position = "", _duration = "", _lyricPrev = "", _lyric = "", _lyricNext = "", _status = "";
    private bool _hasMedia, _playing, _canPrev, _canNext, _hasTimeline, _lyricsEnabled = true;
    private double _progress, _ring, _timerProgress;
    private ImageSource? _art, _appIcon;
    private Geometry? _playGeometry;

    public string Clock { get => _clock; set => Set(ref _clock, value); }
    public string PillClock { get => _pillClock; set => Set(ref _pillClock, value); }
    public string PillText { get => _pillText; set => Set(ref _pillText, value); }
    public string HudText { get => _hud; set => Set(ref _hud, value); }
    public string Date { get => _date; set => Set(ref _date, value); }
    public string CpuText { get => _cpuText; set => Set(ref _cpuText, value); }
    private double _cpuFrac, _ramFrac, _gpuFrac;
    private string _cpuShort = "0%", _ramShort = "0%", _gpuShort = "—";
    public double CpuFraction { get => _cpuFrac; set => Set(ref _cpuFrac, value); }
    public double RamFraction { get => _ramFrac; set => Set(ref _ramFrac, value); }
    public double GpuFraction { get => _gpuFrac; set => Set(ref _gpuFrac, value); }
    public string CpuShort { get => _cpuShort; set => Set(ref _cpuShort, value); }
    public string RamShort { get => _ramShort; set => Set(ref _ramShort, value); }
    public string GpuShort { get => _gpuShort; set => Set(ref _gpuShort, value); }
    public string CpuLine { get => _cpuLine; set => Set(ref _cpuLine, value); }
    public string RamLine { get => _ramLine; set => Set(ref _ramLine, value); }
    public string RamPercentText { get => _ramPercent; set => Set(ref _ramPercent, value); }
    public string BatteryText { get => _battery; set => Set(ref _battery, value); }
    public double RingValue { get => _ring; set => Set(ref _ring, value); }
    public string RingText { get => _ringText; set => Set(ref _ringText, value); }
    public ImageSource? AppIcon { get => _appIcon; set => Set(ref _appIcon, value); }
    public string AppName { get => _appName; set => Set(ref _appName, value); }
    public string AppToday { get => _appToday; set => Set(ref _appToday, value); }
    public string AppSession { get => _appSession; set => Set(ref _appSession, value); }
    public string StatsTotal { get => _statsTotal; set => Set(ref _statsTotal, value); }
    public string TimerText { get => _timerText; set => Set(ref _timerText, value); }
    public double TimerProgress { get => _timerProgress; set => Set(ref _timerProgress, value); }
    public string TimerButton { get => _timerButton; set => Set(ref _timerButton, value); }
    public string DndState { get => _dndState; set => Set(ref _dndState, value); }
    public string PingText { get => _ping; set => Set(ref _ping, value); }
    public string RefreshText { get => _refresh; set => Set(ref _refresh, value); }

    public bool HasMedia { get => _hasMedia; set { if (Set(ref _hasMedia, value)) Raise(nameof(NoMedia)); } }
    public bool NoMedia => !HasMedia;
    public bool Playing { get => _playing; set => Set(ref _playing, value); }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Artist { get => _artist; set => Set(ref _artist, value); }
    public string Source { get => _source; set => Set(ref _source, value); }
    public ImageSource? Art { get => _art; set => Set(ref _art, value); }
    public Geometry? PlayGeometry { get => _playGeometry; set => Set(ref _playGeometry, value); }
    public bool CanPrevious { get => _canPrev; set => Set(ref _canPrev, value); }
    public bool CanNext { get => _canNext; set => Set(ref _canNext, value); }
    private bool _canShuffle, _shuffleActive, _canRepeat;
    private int _repeatMode;
    public bool CanShuffle { get => _canShuffle; set => Set(ref _canShuffle, value); }
    public bool ShuffleActive { get => _shuffleActive; set => Set(ref _shuffleActive, value); }
    public bool CanRepeat { get => _canRepeat; set => Set(ref _canRepeat, value); }
    public int RepeatMode { get => _repeatMode; set { if (Set(ref _repeatMode, value)) { Raise(nameof(RepeatActive)); Raise(nameof(RepeatOne)); } } }
    public bool RepeatActive => _repeatMode > 0;
    public bool RepeatOne => _repeatMode == 2;
    public bool HasTimeline { get => _hasTimeline; set => Set(ref _hasTimeline, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }
    public string Position { get => _position; set => Set(ref _position, value); }
    public string Duration { get => _duration; set => Set(ref _duration, value); }
    public bool LyricsEnabled { get => _lyricsEnabled; set => Set(ref _lyricsEnabled, value); }
    public string LyricPrevious { get => _lyricPrev; set => Set(ref _lyricPrev, value); }
    public string LyricCurrent { get => _lyric; set => Set(ref _lyric, value); }
    public string LyricNext { get => _lyricNext; set => Set(ref _lyricNext, value); }

    private string _net = "↓ —   ↑ —";
    public string NetText { get => _net; set => Set(ref _net, value); }
    // v3.5.0
    private string _gpuLine = "", _netDown = "↓ —", _netUp = "↑ —", _netPing = "—", _pillNet = "";
    private System.Windows.Media.Brush _gpuBrush = System.Windows.Media.Brushes.White, _pingBrush = System.Windows.Media.Brushes.White;
    private System.Windows.Visibility _gpuVis = System.Windows.Visibility.Collapsed, _netVis = System.Windows.Visibility.Visible;
    public string GpuLine { get => _gpuLine; set => Set(ref _gpuLine, value); }
    public System.Windows.Media.Brush GpuBrush { get => _gpuBrush; set => Set(ref _gpuBrush, value); }
    public System.Windows.Visibility GpuVisibility { get => _gpuVis; set => Set(ref _gpuVis, value); }
    public string NetDownText { get => _netDown; set => Set(ref _netDown, value); }
    public string NetUpText { get => _netUp; set => Set(ref _netUp, value); }
    public string NetPingText { get => _netPing; set => Set(ref _netPing, value); }
    public System.Windows.Media.Brush NetPingBrush { get => _pingBrush; set => Set(ref _pingBrush, value); }
    public System.Windows.Visibility NetVisibility { get => _netVis; set => Set(ref _netVis, value); }
    public string PillNetText { get => _pillNet; set => Set(ref _pillNet, value); }

    // v3.6.0 collapsed timer pill + 4-value game HUD
    private string _pillTimerText = "25:00", _hudFps = "—", _hudPing = "—", _hudGpu = "—", _hudCpu = "0%";
    private System.Windows.Media.Brush _pillTimerRingBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x9F, 0x0A));
    private System.Windows.Media.Brush _pillTimerDigitBrush = System.Windows.Media.Brushes.White;
    private System.Windows.Media.Brush _hudFpsBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9A, 0xA4, 0xBA));
    private System.Windows.Media.Brush _hudPingBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9A, 0xA4, 0xBA));
    private Geometry? _pillTimerToggleIcon;
    private string _pillTimerToggleTip = "";
    public string PillTimerText { get => _pillTimerText; set => Set(ref _pillTimerText, value); }
    public System.Windows.Media.Brush PillTimerRingBrush { get => _pillTimerRingBrush; set => Set(ref _pillTimerRingBrush, value); }
    public System.Windows.Media.Brush PillTimerDigitBrush { get => _pillTimerDigitBrush; set => Set(ref _pillTimerDigitBrush, value); }
    public Geometry? PillTimerToggleIcon { get => _pillTimerToggleIcon; set => Set(ref _pillTimerToggleIcon, value); }
    public string PillTimerToggleTip { get => _pillTimerToggleTip; set => Set(ref _pillTimerToggleTip, value); }
    public string HudFpsText { get => _hudFps; set => Set(ref _hudFps, value); }
    public System.Windows.Media.Brush HudFpsBrush { get => _hudFpsBrush; set => Set(ref _hudFpsBrush, value); }
    public string HudPingText { get => _hudPing; set => Set(ref _hudPing, value); }
    public System.Windows.Media.Brush HudPingBrush { get => _hudPingBrush; set => Set(ref _hudPingBrush, value); }
    public string HudGpuText { get => _hudGpu; set => Set(ref _hudGpu, value); }
    public string HudCpuText { get => _hudCpu; set => Set(ref _hudCpu, value); }

    /// <summary>Short message shown in the panel footer.</summary>
    public string Status { get => _status; set => Set(ref _status, value); }
}
