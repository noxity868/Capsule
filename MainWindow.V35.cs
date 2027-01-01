using System.Windows;
using System.Windows.Media;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>v3.5.0: live internet speed and ping, GPU load/temperature, smart cleaner.</summary>
public partial class MainWindow
{
    private readonly NetMonitor _net = new();
    private GpuReading? _gpu;
    private bool _gpuKnown;
    private CleanScan? _cleanScan;
    private bool _cleanBusy;

    private void InitV35()
    {
        ApplyV35Settings();
    }

    private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private void ApplyV35Settings()
    {
        _vm.NetVisibility = _settings.ShowNetMonitor ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.ShowGpuStats) _vm.GpuVisibility = Visibility.Collapsed;
        else if (_gpu is not null) _vm.GpuVisibility = Visibility.Visible;
        if (_tool == 5 && !_settings.ShowCleaner) ShowTool(0);
        else BuildToolButtons();
        UpdatePillNet();
        UpdateGpuViews();
        UpdateCompact();
    }

    private bool _v35Busy;

    /// <summary>Called once per second.</summary>
    private async void TickV35()
    {
        if (_v35Busy) return;
        _v35Busy = true;
        try
        {
            bool needLiveNet = _expanded || _settings.ShowNetInPill || HudActive;
            bool sampleNetNow = needLiveNet || (_ticks % 10 == 0);
            bool wantGpu = (_settings.ShowGpuStats && _expanded) || HudActive || (_settings.ShowTelemetryGraph && _ticks % 5 == 0);
            var (speed, gpu) = await Task.Run(() =>
            {
                if (sampleNetNow) _net.SampleSpeed();
                GpuReading? g = wantGpu ? GpuMonitor.Read() : null;
                return ((_net.Down, _net.Up, _net.HasSpeed), g);
            });
            _net.MaybePing(HudActive ? 2.5 : (needLiveNet ? (EconomyActive ? 12.0 : 5.0) : 20.0));
            bool en = Loc.Language == "en";
            _vm.NetDownText = _net.DownText;
            _vm.NetUpText = _net.UpText;
            _vm.NetPingText = _net.PingText;
            _vm.NetPingBrush = Frozen(NetMonitor.PingColor(_net.PingMs));
            _vm.NetText = $"{_net.DownText} · {_net.UpText} · {_net.PingText}";
            if (wantGpu)
            {
                if (gpu is not null) { _gpu = gpu; _gpuKnown = true; }
                else if (_gpuKnown) { /* keep last */ }
            }
            UpdateGpuViews();
            UpdatePillNet();
            if (HudActive) UpdateHudValues();
            TickV36();
            TickEconomy();
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _v35Busy = false; }
    }

    private void UpdateGpuViews()
    {
        bool en = Loc.Language == "en";
        var g = _gpu;
        bool show = _settings.ShowGpuStats && g is not null;
        if (show && g is not null)
        {
            string util = g.Utilization >= 0 ? g.Utilization + "%" : "—";
            string temp = g.Temperature >= 0 ? g.Temperature + "°C" : "—";
            _vm.GpuLine = $"GPU {util} · {temp}";
            _vm.GpuShort = g.Utilization >= 0 ? g.Utilization + "%" : "—";
            _vm.GpuFraction = g.Utilization >= 0 ? Math.Clamp(g.Utilization / 100.0, 0, 1) : 0;
            _vm.GpuBrush = Frozen(GpuMonitor.TempColor(g.Temperature));
            _vm.GpuVisibility = Visibility.Visible;
            TaskGpuPanel.Visibility = Visibility.Visible;
            TaskSysGpu.Text = util;
            TaskSysGpuTemp.Text = temp;
            TaskSysGpuTemp.Foreground = _vm.GpuBrush;
            string mem = g.MemTotal > 0 ? global::DynamicIsland.Core.Loc.F("S_Text_ecab2df24e", g.MemUsed / 1073741824.0, g.MemTotal / 1073741824.0, (global::DynamicIsland.Core.Loc.T("Gb"))) : "";
            TaskGpuPanel.ToolTip = $"{g.Name}{mem}";
            HomeGpuLine.ToolTip = $"{g.Name}{mem}";
        }
        else
        {
            _vm.GpuVisibility = Visibility.Collapsed;
            TaskGpuPanel.Visibility = Visibility.Collapsed;
        }
    }

    private bool _pillNetShown;
    private void UpdatePillNet()
    {
        bool show = _settings.ShowNetInPill;
        string text = _net.HasSpeed
            ? $"↓{NetMonitor.Speed(_net.Down)}  ↑{NetMonitor.Speed(_net.Up)}" + (_net.PingMs is { } ms ? $"  {ms}" + (global::DynamicIsland.Core.Loc.T("S_Ms_26cc3217be")) : "")
            : "↓— ↑—";
        if (_vm.PillNetText != text) _vm.PillNetText = text;
        var vis = show ? Visibility.Visible : Visibility.Collapsed;
        if (PillNet.Visibility != vis) PillNet.Visibility = vis;
        if (show != _pillNetShown) { _pillNetShown = show; UpdateCompact(); }
    }

    // ---------- cleaner ----------

    private async Task ScanCleanerAsync()
    {
        if (_cleanBusy) return;
        _cleanBusy = true;
        bool en = Loc.Language == "en";
        CleanStatus.Text = global::DynamicIsland.Core.Loc.T("S_Scanning_36c4a06fc2");
        CleanRefreshButton.IsEnabled = false;
        try
        {
            var scan = await Task.Run(CleanerService.Scan);
            _cleanScan = scan;
            RenderCleanScan(scan);
            CleanStatus.Text = "";
        }
        catch (Exception ex) { Storage.Log(ex); CleanStatus.Text = global::DynamicIsland.Core.Loc.T("S_ScanFailed_944d285fd1"); }
        finally { _cleanBusy = false; CleanRefreshButton.IsEnabled = true; }
    }

    private void RenderCleanScan(CleanScan s)
    {
        bool en = Loc.Language == "en";
        CleanTotalLabel.Text = global::DynamicIsland.Core.Loc.T("S_CanBeFreed_157fe10858");
        CleanTotalText.Text = CleanerService.FormatSize(SelectedCleanBytes(s));
        CleanScanInfo.Text = (global::DynamicIsland.Core.Loc.T("S_ScannedIn_52dd7cff98")) + (s.ScanMs < 1000 ? $"{Math.Round(s.ScanMs)} " + (global::DynamicIsland.Core.Loc.T("S_Ms_26cc3217be")) : $"{s.ScanMs / 1000:0.0} " + (global::DynamicIsland.Core.Loc.T("Sec")));
        void Set(System.Windows.Controls.TextBlock size, System.Windows.Controls.TextBlock count, CleanCategory c)
        {
            size.Text = CleanerService.FormatSize(c.Bytes);
            count.Text = c.Files + " " + (global::DynamicIsland.Core.Loc.FileCountUnit(c.Files));
        }
        Set(CleanBinSize, CleanBinCount, s.RecycleBin);
        Set(CleanTempSize, CleanTempCount, s.Temp);
        Set(CleanDumpsSize, CleanDumpsCount, s.DumpsCache);
        CleanBinTitle.Text = global::DynamicIsland.Core.Loc.T("S_RecycleBin_93777acb37");
        CleanBinSub.Text = global::DynamicIsland.Core.Loc.T("S_DeletedFilesInThe_c3934a4048");
        CleanTempTitle.Text = global::DynamicIsland.Core.Loc.T("S_TemporaryFiles_8e2754fc91");
        CleanTempSub.Text = global::DynamicIsland.Core.Loc.T("S_TEMPFolderTemporaryProgram_686f920a1e");
        CleanDumpsTitle.Text = global::DynamicIsland.Core.Loc.T("S_CrashDumpsAndCache_4c7da96f05");
        CleanDumpsSub.Text = global::DynamicIsland.Core.Loc.T("S_CrashReportsAndThe_a4112b8f0d");
        CleanRunButton.Content = global::DynamicIsland.Core.Loc.T("S_Clean_fa893d87e1");
        CleanRefreshButton.Content = global::DynamicIsland.Core.Loc.T("S_Refresh_56e3badc4e");
        CleanRunButton.IsEnabled = SelectedCleanBytes(s) > 0;
    }

    private static string Plural(int n, string one, string few, string many)
    {
        int m10 = n % 10, m100 = n % 100;
        if (m10 == 1 && m100 != 11) return one;
        if (m10 is >= 2 and <= 4 && m100 is < 12 or > 14) return few;
        return many;
    }

    private long SelectedCleanBytes(CleanScan s) =>
        (CleanBinBox.IsChecked == true ? s.RecycleBin.Bytes : 0) + (CleanTempBox.IsChecked == true ? s.Temp.Bytes : 0) + (CleanDumpsBox.IsChecked == true ? s.DumpsCache.Bytes : 0);

    private void OnCleanerChecked(object sender, RoutedEventArgs e)
    {
        if (_cleanScan is not null && CleanTotalText is not null) RenderCleanScan(_cleanScan);
    }

    private void OnCleanRefresh(object sender, RoutedEventArgs e) => _ = ScanCleanerAsync();

    private async void OnCleanRun(object sender, RoutedEventArgs e)
    {
        if (_cleanBusy) return;
        bool bin = CleanBinBox.IsChecked == true, temp = CleanTempBox.IsChecked == true, dumps = CleanDumpsBox.IsChecked == true;
        if (!bin && !temp && !dumps) return;
        _cleanBusy = true;
        bool en = Loc.Language == "en";
        CleanRunButton.IsEnabled = false;
        CleanStatus.Text = global::DynamicIsland.Core.Loc.T("S_Cleaning_5ca99266c1");
        try
        {
            long freed = await Task.Run(() => CleanerService.Clean(bin, temp, dumps));
            var scan = await Task.Run(CleanerService.Scan);
            _cleanScan = scan;
            _cleanBusy = false;
            RenderCleanScan(scan);
            string msg = (global::DynamicIsland.Core.Loc.T("S_Freed_4f9dd17a0c")) + CleanerService.FormatSize(freed);
            CleanStatus.Text = msg;
            Toast("Trash", msg, duration: 2.2);
        }
        catch (Exception ex) { Storage.Log(ex); CleanStatus.Text = global::DynamicIsland.Core.Loc.T("S_CleanupFailed_2700ef39cb"); }
        finally { _cleanBusy = false; CleanRunButton.IsEnabled = true; }
    }
}
