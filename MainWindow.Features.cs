using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;
using MediaState = DynamicIsland.Services.MediaState;

namespace DynamicIsland;

/// <summary>Media and lyrics, app time tracker, timer, do not disturb, game mode, visualizer, microphone.</summary>
public partial class MainWindow
{
    private readonly MediaService _media = new();
    private readonly UsageTracker _usage = new();
    private readonly FpsMonitor _fps = new();
    private readonly Dictionary<string, ImageSource?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _animate = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(45) };
    private readonly DispatcherTimer _lyricTick = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private MediaState? _now;
    private bool _mediaBusy;
    private SongLyrics? _lyrics;
    private string _lyricsKey = "";
    private int _ticks;
    private bool? _micMuted;

    private void InitFeatures()
    {
        _animate.Tick += (_, _) => Animate();
        _animate.Start();
        _lyricTick.Tick += (_, _) => UpdateLyricLine();
        // A crash may have left do-not-disturb on: put Windows back the way it was.
        if (_settings.DoNotDisturb) { DoNotDisturb.Disable(_settings); _settings.DoNotDisturb = false; }
        ApplyVisualizer();
        BuildTimerButtons();
        BuildToolButtons();
        UpdateFeatureTexts();
    }

    private void UpdateFeatureTexts()
    {
        UpdateTimer();
        UpdateDndText();
        UpdateAppCard();
        BuildTimerButtons();
        BuildToolButtons();
        if (Tabs.SelectedItem == StatsTab) RefreshUsage();
    }

    private void TickFeatures()
    {
        _ticks++;
        _usage.Tick();
        UpdateAppCard();
        UpdateTimer();
        TickV35();
        if (_expanded) SyncVolume();
        if (_expanded && Tabs.SelectedItem == StatsTab && _ticks % 5 == 0) RefreshUsage();
        if (_ticks % 3 == 0) UpdateMic(CoreAudio.MicMuted());
        if (HudActive)
        {
            _fps.SetTargetPid(_games.ForegroundGamePid);
            UpdateHudValues();
        }
    }

    // ---------- media and lyrics ----------

    private async Task RefreshMediaAsync()
    {
        if (_mediaBusy) return;
        _mediaBusy = true;
        try { ShowMedia(await _media.ReadAsync()); }
        finally { _mediaBusy = false; }
    }

    private void ShowMedia(MediaState? m)
    {
        _now = m;
        _vm.HasMedia = m is not null;
        Dispatcher.BeginInvoke(() => TrackChanged(m));
        _vm.Title = m is null ? "" : m.Title.Length > 0 ? m.Title : Loc.T("NoTitle");
        _vm.Artist = m?.Artist ?? "";
        _vm.Source = m?.Source ?? "";
        _vm.Art = m?.Art;
        _vm.Playing = m?.Playing ?? false;
        _vm.PlayGeometry = (Geometry)FindResource(_vm.Playing ? "I.Pause" : "I.Play");
        _vm.CanPrevious = m?.CanPrevious ?? false;
        _vm.CanNext = m?.CanNext ?? false;
        _vm.CanShuffle = m?.CanShuffle ?? false;
        _vm.ShuffleActive = m?.ShuffleActive ?? false;
        _vm.CanRepeat = m?.CanRepeat ?? false;
        _vm.RepeatMode = m?.RepeatMode ?? 0;
        if (ShuffleButton is not null) ShuffleButton.Opacity = _vm.ShuffleActive ? 1.0 : 0.45;
        if (RepeatButton is not null) RepeatButton.Opacity = _vm.RepeatActive ? 1.0 : 0.45;
        _vm.HasTimeline = m is { Duration.TotalSeconds: > 1 };
        LoadLyrics(m);
        UpdateLyricLine();
        UpdateCoverAccent(m?.Art, _vm.Playing);
        if (_vm.Playing) _lyricTick.Start(); else _lyricTick.Stop();
        UpdateCompact();
    }

    private void ResetLyrics()
    {
        _lyricsKey = "";
        _lyrics = null;
        ShowMedia(_now);
    }

    private async void LoadLyrics(MediaState? m)
    {
        if (m is null || !_settings.Lyrics || m.Title.Length == 0) { _lyrics = null; _lyricsKey = ""; return; }
        var key = m.Artist + "|" + m.Title;
        if (key == _lyricsKey) return;
        _lyricsKey = key;
        _lyrics = null;
        var found = await Lyrics.GetAsync(m.Artist, m.Title, m.Duration);
        if (_lyricsKey != key) return; // the track changed meanwhile
        _lyrics = found;
        UpdateLyricLine();
    }

    private TimeSpan CurrentPosition()
    {
        if (_now is not { } m) return TimeSpan.Zero;
        var p = m.Playing ? m.Position + (DateTime.UtcNow - m.ReadAt) : m.Position;
        return m.Duration > TimeSpan.Zero && p > m.Duration ? m.Duration : p;
    }

    private void UpdateLyricLine()
    {
        var position = CurrentPosition();
        if (_vm.HasTimeline)
        {
            _vm.Progress = Math.Clamp(100 * position.TotalSeconds / _now!.Duration.TotalSeconds, 0, 100);
            _vm.Position = Format(position);
            _vm.Duration = Format(_now.Duration);
        }

        string previous = "", current = "", next = "";
        if (_lyrics is { } lyrics && _now is not null)
        {
            var lines = lyrics.Lines;
            int index;
            if (lyrics.Synced) index = lines.FindLastIndex(l => l.At <= position + TimeSpan.FromMilliseconds(250));
            else // no time stamps: scroll in proportion to the track
                index = _vm.HasTimeline ? (int)(position.TotalSeconds / _now.Duration.TotalSeconds * lines.Count) : 0;
            index = Math.Min(index, lines.Count - 1);
            current = index >= 0 ? lines[index].Text : "♪";
            previous = index > 0 ? lines[index - 1].Text : "";
            next = index + 1 < lines.Count ? lines[index + 1].Text : "";
        }

        _vm.LyricPrevious = previous;
        _vm.LyricCurrent = current;
        _vm.LyricNext = next;

        var pill = "";
        if (_vm.Playing) pill = _settings.LyricsOnPill && _lyrics is { Synced: true } && current.Length > 0 ? "♪ " + current.TrimStart('♪', ' ') : _vm.Title;
        _vm.PillText = pill;
        // No lyrics (a video, a podcast): the card simply stays small.
        _vm.LyricsEnabled = _settings.Lyrics && _lyrics is not null && _now is not null;
    }

    private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

    private async void OnPlayPause(object sender, RoutedEventArgs e) { await _media.PlayPauseAsync(); await AfterMediaCommand(); }
    private async void OnNext(object sender, RoutedEventArgs e) { await _media.NextAsync(); await AfterMediaCommand(); }
    private async void OnPrevious(object sender, RoutedEventArgs e) { await _media.PreviousAsync(); await AfterMediaCommand(); }

    private async Task AfterMediaCommand()
    {
        await Task.Delay(250);
        await RefreshMediaAsync();
    }

    // ---------- app time ----------

    private ImageSource? IconFor(string path)
    {
        if (!_icons.TryGetValue(path, out var icon)) _icons[path] = icon = FileIcons.Get(path);
        return icon;
    }

    private void UpdateAppCard()
    {
        var app = _usage.Current;
        _vm.AppName = app?.Name ?? Loc.T("NoApp");
        _vm.AppIcon = app is null ? null : IconFor(app.Path);
        _vm.AppToday = app is null ? "" : $"{Loc.T("Today")} {Loc.Duration(app.Seconds)}";
        _vm.AppSession = TimeSpan.FromSeconds(_usage.SessionSeconds).ToString(@"hh\:mm\:ss");
    }

    private void RefreshUsage()
    {
        var all = _usage.Today.Values.Where(a => a.Seconds > 0).OrderByDescending(a => a.Seconds).ToList();
        int top = all.Count > 0 ? all[0].Seconds : 1;
        _vm.StatsTotal = all.Count == 0 ? Loc.T("StatsEmpty") : Loc.Duration(all.Sum(a => a.Seconds));
        var rows = all.Take(25).Select(a => new UsageRow(a.Name, IconFor(a.Path), Loc.Duration(a.Seconds), 100.0 * a.Seconds / top)).ToList();
        if (rows.SequenceEqual(_vm.Usage)) return;
        _vm.Usage.Clear();
        foreach (var row in rows) _vm.Usage.Add(row);
    }

    // ---------- timer and stopwatch (v3.6.0 collapsed pill + finish animation) ----------

    private int _minutes = 25;
    private bool _stopwatch;
    private TimeSpan _accumulated;
    private DateTime? _runningSince;
    private bool _timerFinishFlash;
    private DateTime _timerFinishUntil;
    private bool _pillTimerHover;

    private TimeSpan Elapsed => _accumulated + (_runningSince is { } since ? DateTime.UtcNow - since : TimeSpan.Zero);
    private bool TimerActive => _runningSince is not null || _accumulated > TimeSpan.Zero;
    private bool TimerPillActive => TimerActive || _timerFinishFlash;

    private void UpdateTimer()
    {
        if (_timerFinishFlash && DateTime.UtcNow >= _timerFinishUntil)
        {
            _timerFinishFlash = false;
            _pillTimerHover = false;
            UpdateCompact();
        }

        var total = TimeSpan.FromMinutes(_minutes);
        var shown = _stopwatch ? Elapsed : total - Elapsed;
        if (!_stopwatch && _runningSince is not null && shown <= TimeSpan.Zero) { FinishTimer(); return; }
        if (shown < TimeSpan.Zero) shown = TimeSpan.Zero;
        if (!_stopwatch && !_timerFinishFlash) shown = TimeSpan.FromSeconds(Math.Ceiling(shown.TotalSeconds));

        string formatted = _timerFinishFlash ? "00:00" : (shown.TotalHours >= 1 ? shown.ToString(@"h\:mm\:ss") : shown.ToString(@"mm\:ss"));
        _vm.TimerText = formatted;
        _vm.PillTimerText = formatted;
        _vm.TimerProgress = _timerFinishFlash ? 1.0 : (_stopwatch ? Elapsed.TotalSeconds % 60 / 60 : Math.Clamp(Elapsed / total, 0, 1));
        bool paused = _runningSince is null && _accumulated > TimeSpan.Zero && !_timerFinishFlash;
        _vm.TimerButton = Loc.T(_runningSince is null ? "Start" : "Pause");
        _vm.PillTimerToggleIcon = (Geometry)FindResource(_runningSince is not null ? "I.Pause" : "I.Play");
        _vm.PillTimerToggleTip = Loc.T(_runningSince is not null ? "TimerPauseTip" : "TimerResumeTip");

        // Color & state semantics: amber for countdown/focus, cyan for stopwatch, muted slate for paused, emerald for finished.
        Color ringColor = _timerFinishFlash
            ? Color.FromRgb(0x30, 0xD1, 0x58)
            : paused
                ? Color.FromRgb(0x8E, 0x8E, 0x93)
                : (_stopwatch ? Color.FromRgb(0x32, 0xAD, 0xE6) : Color.FromRgb(0xFF, 0x9F, 0x0A));
        _vm.PillTimerRingBrush = Frozen(ringColor);
        _vm.PillTimerDigitBrush = Frozen(_timerFinishFlash
            ? Color.FromRgb(0x30, 0xD1, 0x58)
            : paused ? Color.FromRgb(0xB4, 0xBA, 0xC8) : Colors.White);

        PillTimerDot.Visibility = !_timerFinishFlash && !paused ? Visibility.Visible : Visibility.Collapsed;
        PillTimerPauseBars.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;
        PillTimerDoneMark.Visibility = _timerFinishFlash ? Visibility.Visible : Visibility.Collapsed;
        MediaTimerDot.Visibility = !_timerFinishFlash && !paused ? Visibility.Visible : Visibility.Collapsed;
        MediaTimerPauseBars.Visibility = paused ? Visibility.Visible : Visibility.Collapsed;

        if (_timerFinishFlash)
        {
            TimerStateBadge.Text = Loc.T("TimerDoneShort");
            TimerStateBadge.Foreground = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
            TimerStateBadge.Visibility = Visibility.Visible;
        }
        else if (paused)
        {
            TimerStateBadge.Text = Loc.T("TimerPaused");
            TimerStateBadge.Foreground = Frozen(Color.FromRgb(0xFF, 0x9F, 0x0A));
            TimerStateBadge.Visibility = Visibility.Visible;
        }
        else
        {
            TimerStateBadge.Visibility = Visibility.Collapsed;
        }

        // Home ring: the active timer, otherwise the seconds of the current minute.
        _vm.RingValue = TimerActive ? _vm.TimerProgress : DateTime.Now.Second / 60.0;
        _vm.RingText = !TimerActive ? "" : shown.TotalMinutes >= 1 ? ((int)shown.TotalMinutes) + "′" : shown.Seconds + "″";
        _vm.PillClock = DateTime.Now.ToString("HH:mm");
    }

    private void FinishTimer()
    {
        _runningSince = null;
        _accumulated = TimeSpan.Zero;
        _timerFinishFlash = true;
        _timerFinishUntil = DateTime.UtcNow.AddSeconds(3.2);
        _pillTimerHover = false;
        UpdateTimer();
        UpdateCompact();
        PlayTimerFinishAnimation();
        Alert(Loc.T("Timer"), Loc.T("TimerDone"));
    }

    private void PlayTimerFinishAnimation()
    {
        if (HudActive) return;
        try
        {
            // Tasteful 60 FPS GPU scale pulse on the progress ring + emerald sweep across the pill.
            var ease = new System.Windows.Media.Animation.SineEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseInOut };
            var pulseX = new System.Windows.Media.Animation.DoubleAnimation(1.0, 1.18, TimeSpan.FromMilliseconds(320))
            {
                AutoReverse = true,
                RepeatBehavior = new System.Windows.Media.Animation.RepeatBehavior(3),
                EasingFunction = ease,
            };
            var pulseY = pulseX.Clone();
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(pulseX, 60);
            System.Windows.Media.Animation.Timeline.SetDesiredFrameRate(pulseY, 60);
            PillTimerRingScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulseX);
            PillTimerRingScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulseY);
            if (!_expanded) Sweep(Color.FromRgb(0x30, 0xD1, 0x58));
        }
        catch { }
    }

    private void SetTimer(int minutes, bool stopwatch)
    {
        bool modeChanged = minutes != _minutes || stopwatch != _stopwatch;
        _minutes = minutes;
        _stopwatch = stopwatch;
        _runningSince = null;
        _accumulated = TimeSpan.Zero;
        _timerFinishFlash = false;
        _pillTimerHover = false;
        BuildTimerButtons();
        UpdateTimer();
        UpdateCompact();
        if (modeChanged && TimerTab.Content is FrameworkElement timerView) AnimateModeSwitch(timerView);
    }

    private void BuildTimerButtons()
    {
        TimerModes.Children.Clear();
        foreach (var (key, minutes) in new[] { ("Focus", 25), ("Break15", 15), ("Break", 5) })
            TimerModes.Children.Add(Choice(Loc.T(key), !_stopwatch && _minutes == minutes, () => SetTimer(minutes, false)));
        TimerModes.Children.Add(Choice(Loc.T("Stopwatch"), _stopwatch, () => SetTimer(_minutes, true)));
    }

    private void OnTimerStart(object sender, RoutedEventArgs e)
    {
        _timerFinishFlash = false;
        if (_runningSince is null) _runningSince = DateTime.UtcNow;
        else { _accumulated = Elapsed; _runningSince = null; }
        UpdateTimer();
        UpdateCompact();
    }

    private void OnTimerReset(object sender, RoutedEventArgs e) => SetTimer(_minutes, _stopwatch);
    private void OnTimerAdd1(object sender, RoutedEventArgs e) => AddTimerMinutes(1);
    private void OnTimerAdd5(object sender, RoutedEventArgs e) => AddTimerMinutes(5);

    private void AddTimerMinutes(int delta)
    {
        if (_stopwatch) { SetTimer(delta, false); return; }
        _minutes = Math.Clamp(_minutes + delta, 1, 999);
        _timerFinishFlash = false;
        BuildTimerButtons();
        UpdateTimer();
        UpdateCompact();
    }

    private void OnHomeRingClick(object sender, MouseButtonEventArgs e)
    {
        Tabs.SelectedItem = TimerTab;
    }

    private void OnPillTimerEnter(object sender, MouseEventArgs e)
    {
        if (_timerFinishFlash) return;
        _pillTimerHover = true;
        _hoverDelay.Stop();
        PillTimerControls.Visibility = Visibility.Visible;
        MediaTimerControls.Visibility = Visibility.Visible;
        UpdateCompact();
    }

    private void OnPillTimerLeave(object sender, MouseEventArgs e)
    {
        if (!_pillTimerHover) return;
        _pillTimerHover = false;
        PillTimerControls.Visibility = Visibility.Collapsed;
        MediaTimerControls.Visibility = Visibility.Collapsed;
        UpdateCompact();
    }

    private void OnPillTimerBadgeClick(object sender, MouseButtonEventArgs e)
    {
        if (_timerFinishFlash)
        {
            _timerFinishFlash = false;
            UpdateTimer();
            UpdateCompact();
            e.Handled = true;
            return;
        }
        // Clicking the timer digits toggles quick controls or pauses/resumes without dragging the pill.
        e.Handled = true;
        OnTimerStart(sender, e);
    }

    private void OnPillTimerToggle(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OnTimerStart(sender, e);
    }

    private void OnPillTimerStop(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SetTimer(_minutes, _stopwatch);
    }

    private void OnCustomKey(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) OnCustomTimer(sender, e); }
    private void OnCustomTimer(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(CustomMinutes.Text.Trim(), out var m) && m is > 0 and <= 999) SetTimer(m, false);
    }

    private void Alert(string title, string text)
    {
        _vm.Status = title + ": " + text;
        if (_settings.DoNotDisturb) return;
        try
        {
            System.Media.SystemSounds.Exclamation.Play();
            _tray?.Notify(title, text);
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    // ---------- do not disturb ----------

    private void ApplyDnd()
    {
        if (_settings.DoNotDisturb) DoNotDisturb.Enable(_settings);
        else DoNotDisturb.Disable(_settings);
        Storage.Save("settings.json", _settings); // remember what to restore even after a crash
        UpdateDndText();
        UpdateCompact();
    }

    private void UpdateDndText() => _vm.DndState = Loc.T(_settings.DoNotDisturb ? "DndOn" : "DndOff");

    private void OnOpenFocusSettings(object sender, RoutedEventArgs e) => Open("ms-settings:quiethours");

    private static void Open(string uri)
    {
        try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
        catch (Exception ex) { Storage.Log(ex); }
    }

    // ---------- quick actions ----------

    private void OnMic(object sender, RoutedEventArgs e)
    {
        var muted = CoreAudio.ToggleMic();
        UpdateMic(muted);
        Toast(muted == true ? "MicOff" : "Mic", Loc.T(muted is null ? "NoMic" : muted.Value ? "MicOff" : "MicOn"));
    }

    private void UpdateMic(bool? muted)
    {
        _micMuted = muted;
        bool off = muted == true;
        MicButton.Background = off ? Theme.Solid(Color.FromRgb(0xFF, 0x45, 0x3A)) : Brushes.Transparent;
        CompactMicDot.Visibility = MediaMicDot.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnSnip(object sender, RoutedEventArgs e)
    {
        SetPinned(false);
        Collapse();
        await Task.Delay(350); // let the panel get out of the picture
        Open("ms-screenclip:");
    }

    private void OnClose(object sender, RoutedEventArgs e) => SetUserHidden(true);

    // ---------- automatic foreground game HUD (v3.6.0) ----------

    private bool HudActive => _settings.AutoGameMode && _gameRunning;

    private void ApplyGameMode()
    {
        if (HudActive)
        {
            // Suppress any active toast / alert overlays immediately so ONLY the 4 HUD values show.
            _toast = false;
            _toastAction = null;
            _fps.SetTargetPid(_games.ForegroundGamePid);
            _fps.Start();
            UpdateHudValues();
        }
        else
        {
            _fps.Stop();
        }
        CheckFullscreen();
        UpdateCompact();
        Reposition();
    }

    private void UpdateHudValues()
    {
        int? fps = _fps.ReadFps();
        _vm.HudFpsText = fps is { } f ? f.ToString() : "—";
        _vm.HudFpsBrush = Frozen(fps switch
        {
            null => Color.FromRgb(0x9A, 0xA4, 0xBA),
            >= 60 => Color.FromRgb(0x30, 0xD1, 0x58),
            >= 30 => Color.FromRgb(0xFF, 0xB0, 0x2E),
            _ => Color.FromRgb(0xFF, 0x45, 0x3A),
        });
        _vm.HudPingText = _net.PingText;
        _vm.HudPingBrush = _vm.NetPingBrush;
        _vm.HudGpuText = _gpu is { Utilization: >= 0 } g ? g.Utilization + "%" : "—";
        _vm.HudCpuText = _cpu + "%";
        HudPingLabel.Text = global::DynamicIsland.Core.Loc.T("Ping");
        if (HudActive) UpdateCompact();
    }

    // ---------- grass, wave, equalizer ----------

    private void ApplyVisualizer()
    {
        Grass.Mode = _settings.Visualizer;
        Grass.Visibility = _settings.Visualizer == "none" ? Visibility.Collapsed : Visibility.Visible;
        Grass.Rest();
        WakeVisualizerIfNeeded();
    }

    private bool _animating;
    private int _silentFrames;
    private System.Windows.Shapes.Rectangle[]? _eqBars;
    private double _bar, _smoothLevel;

    private void WakeVisualizerIfNeeded()
    {
        if (!IsVisible) return;
        bool grass = _settings.Visualizer != "none";
        bool bars = _vm.Playing && !_expanded;
        if (!grass && !bars) { if (_animate.IsEnabled) _animate.Stop(); return; }
        if (!_animate.IsEnabled && (bars || CoreAudio.Peak() > 0.004f))
        {
            _silentFrames = 0;
            _animate.Interval = TimeSpan.FromMilliseconds(EconomyActive ? 90 : 33);
            _animate.Start();
        }
    }

    private void Animate()
    {
        if (!IsVisible) { _animate.Stop(); return; }
        bool grass = _settings.Visualizer != "none", bars = _vm.Playing && !_expanded;
        if (!grass && !bars) { _animating = false; _animate.Stop(); return; }
        double raw = Math.Sqrt(Math.Clamp(CoreAudio.Peak(), 0, 1));
        _smoothLevel = _smoothLevel * 0.52 + raw * 0.48;
        bool active = bars || _smoothLevel > 0.015 || _animating;
        if (!active)
        {
            _silentFrames++;
            if (_silentFrames >= 8)
            {
                _smoothLevel = 0;
                Grass.Rest();
                _animate.Stop();
                return;
            }
        }
        else _silentFrames = 0;
        var interval = TimeSpan.FromMilliseconds(EconomyActive ? (active ? 90 : 250) : (active ? 33 : 150));
        if (_animate.Interval != interval) _animate.Interval = interval;
        if (grass && (_smoothLevel > 0.015 || _animating)) _animating = Grass.Step(_smoothLevel);
        else if (!grass) _animating = false;
        if (!bars) return;
        _bar += 0.38;
        var rects = _eqBars ??= new[] { Eq1, Eq2, Eq3, Eq4 };
        for (int i = 0; i < rects.Length; i++)
            rects[i].Height = 4 + 11 * _smoothLevel * (0.45 + 0.55 * Math.Abs(Math.Sin(_bar * (1 + i * 0.17) + i * 1.7)));
    }
}
