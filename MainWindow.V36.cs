using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>v3.6.0: Post-game session summary & local history + 60-minute GPU/CPU telemetry graph.</summary>
public partial class MainWindow
{
    private readonly GameSessionTracker _gameSessions = new();
    private readonly TelemetryHistory _telemetry = new();
    private readonly DispatcherTimer _gameSummaryTimer = new() { Interval = TimeSpan.FromSeconds(7.5) };

    private bool _gameSummaryShown;
    private int _statsMode; // 0 = Apps, 1 = Games, 2 = 60m Graph

    private void InitV36()
    {
        _gameSessions.Load();
        _telemetry.Load();
        _gameSummaryTimer.Tick += (_, _) => HideGameSummary();
        TelemetryGraph.HoverChanged += text =>
        {
            if (text is not null) GraphHoverText.Text = text;
            else UpdateGraphLatestReadout();
        };
        ApplyV36Settings();
        RefreshGameSessions();
        RefreshTelemetryGraph();
    }

    private void SaveV36()
    {
        _gameSessions.Save();
        _telemetry.Save();
    }

    private void ApplyV36Settings()
    {
        if (!_settings.GameSummaryEnabled && _gameSummaryShown) HideGameSummary();
        if (_statsMode == 1 && !_settings.GameSummaryEnabled) _statsMode = 0;
        if (_statsMode == 2 && !_settings.ShowTelemetryGraph) _statsMode = 0;
        BuildStatsModeButtons();
        ShowStatsMode(_statsMode, animate: false);
        GameSummaryPingLbl.Text = global::DynamicIsland.Core.Loc.T("Ping");
        RefreshGameSessions();
        RefreshTelemetryGraph();
    }

    private void TickV36()
    {
        // 1) Game session tracker (survives brief Alt-Tab; finishes only when the game process actually exits).
        int? realFps = HudActive ? _fps.ReadFps() : null;
        int? realPing = HudActive ? _net.PingMs : null;
        var finished = _gameSessions.Tick(
            _games.ForegroundGamePid,
            _games.ForegroundGameName,
            _games.ForegroundGamePath,
            realFps,
            realPing);

        if (finished is not null)
        {
            RefreshGameSessions();
            // Never show over another active game!
            if (_settings.GameSummaryEnabled && !HudActive)
                ShowGameSummary(finished);
        }

        // 2) Last-hour telemetry sampling (every 15 s, bounded to 60 min).
        if (_settings.ShowTelemetryGraph)
        {
            int? gpuLoad = _gpu is { Utilization: >= 0 } g1 ? g1.Utilization : null;
            int? gpuTemp = _gpu is { Temperature: >= 0 } g2 ? g2.Temperature : null;
            if (_telemetry.MaybeSample(_cpu, gpuLoad, gpuTemp) && _expanded && Tabs.SelectedItem == StatsTab && _statsMode == 2)
                RefreshTelemetryGraph();
        }
    }

    // ---------- Game Summary pill ----------

    private void ShowGameSummary(GameSessionRecord rec)
    {
        if (HudActive) return;
        bool en = Loc.Language == "en";
        var icon = string.IsNullOrEmpty(rec.Path) ? null : IconFor(rec.Path);
        GameSummaryIcon.Source = icon;
        GameSummaryFallbackIcon.Visibility = icon is null ? Visibility.Visible : Visibility.Collapsed;
        GameSummaryName.Text = rec.Name;
        GameSummaryTime.Text = Loc.Duration(rec.DurationSeconds);
        GameSummaryFps.Text = rec.AvgFps is { } f ? f.ToString() : "—";
        GameSummaryPingLbl.Text = global::DynamicIsland.Core.Loc.T("Ping");
        GameSummaryPing.Text = rec.AvgPingMs is { } p ? p + (global::DynamicIsland.Core.Loc.T("S_Ms_c980fc9bd8")) : "—";
        _gameSummaryShown = true;
        _gameSummaryTimer.Stop();
        _gameSummaryTimer.Start();
        UpdateCompact();
        if (!_expanded) Sweep(System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58));
    }

    private void HideGameSummary()
    {
        _gameSummaryTimer.Stop();
        if (!_gameSummaryShown) return;
        _gameSummaryShown = false;
        UpdateCompact();
    }

    private void OnGameSummaryClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HideGameSummary();
        Expand();
        Tabs.SelectedItem = StatsTab;
        if (_settings.GameSummaryEnabled) ShowStatsMode(1, animate: true);
    }

    private void OnGameSummaryClose(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        HideGameSummary();
    }

    // ---------- StatsTab 3-way switcher (Apps | Games | 60m Graph) ----------

    private void BuildStatsModeButtons()
    {
        if (StatsModeButtons is null) return;
        StatsModeButtons.Children.Clear();
        StatsModeButtons.Children.Add(Choice(Loc.T("StatsApps"), _statsMode == 0, () => ShowStatsMode(0, true)));
        if (_settings.GameSummaryEnabled)
            StatsModeButtons.Children.Add(Choice(Loc.T("StatsGames"), _statsMode == 1, () => ShowStatsMode(1, true)));
        if (_settings.ShowTelemetryGraph)
            StatsModeButtons.Children.Add(Choice(Loc.T("StatsGraph"), _statsMode == 2, () => ShowStatsMode(2, true)));
    }

    private void ShowStatsMode(int mode, bool animate)
    {
        _statsMode = mode;
        StatsAppsView.Visibility = mode == 0 ? Visibility.Visible : Visibility.Collapsed;
        StatsGamesView.Visibility = mode == 1 ? Visibility.Visible : Visibility.Collapsed;
        StatsGraphView.Visibility = mode == 2 ? Visibility.Visible : Visibility.Collapsed;
        BuildStatsModeButtons();
        if (mode == 0) RefreshUsage();
        else if (mode == 1) RefreshGameSessions();
        else if (mode == 2) RefreshTelemetryGraph();

        if (animate)
        {
            FrameworkElement view = mode == 0 ? StatsAppsView : mode == 1 ? StatsGamesView : StatsGraphView;
            AnimateModeSwitch(view);
        }
    }

    private void RefreshGameSessions()
    {
        bool en = Loc.Language == "en";
        _vm.GameSessions.Clear();
        foreach (var r in _gameSessions.History)
        {
            var icon = string.IsNullOrEmpty(r.Path) ? null : IconFor(r.Path);
            string when = r.EndedAt.Date == DateTime.Today
                ? r.EndedAt.ToString("HH:mm")
                : r.EndedAt.ToString("d MMM, HH:mm", Loc.Culture);
            string fps = "FPS " + (r.AvgFps is { } f ? f.ToString() : "—");
            string ping = (global::DynamicIsland.Core.Loc.T("S_Ping_da0f6b9f4a")) + (r.AvgPingMs is { } p ? p + (global::DynamicIsland.Core.Loc.T("S_Ms_c980fc9bd8")) : "—");
            _vm.GameSessions.Add(new GameSessionRow(r.Name, icon, when, Loc.Duration(r.DurationSeconds), fps, ping));
        }
        GamesEmptyText.Visibility = _vm.GameSessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshTelemetryGraph()
    {
        TelemetryGraph.SetData(_telemetry.Points);
        UpdateGraphLatestReadout();
    }

    private void UpdateGraphLatestReadout()
    {
        if (_telemetry.Points.Count == 0)
        {
            GraphHoverText.Text = "";
            return;
        }
        var last = _telemetry.Points[^1];
        string tStr = last.GpuTemp is { } t ? t + "°C" : "—";
        string gStr = last.GpuLoad is { } g ? g + "%" : "—";
        string cStr = last.CpuLoad is { } c ? c + "%" : "—";
        GraphHoverText.Text = global::DynamicIsland.Core.Loc.F("S_GPUCPU_db0b88609e", tStr, gStr, cStr);
    }
}
