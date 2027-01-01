using System.Windows;
using System.Windows.Controls;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Native Rust Task Manager tab (v3.4.1: real apps only, icons, friendly names, usage time, ? inspection).</summary>
public partial class MainWindow
{
    public sealed class TaskRowVm
    {
        public TaskRow Model { get; init; } = null!;
        public string Name => Model.DisplayName;
        public string SubLabel => Model.IsGrouped
            ? (Model.Count > 1 ? $"×{Model.Count}" : "")
            : $"PID {Model.PrimaryPid}";
        public Visibility SubVisibility => string.IsNullOrEmpty(SubLabel) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility WindowDotVisibility => Model.HasWindow ? Visibility.Visible : Visibility.Collapsed;
        public string CpuText => Model.Cpu < 0.1 ? "0%" : $"{Model.Cpu:0.0}%";
        public Brush CpuBrush => Model.Cpu >= 40 ? TaskRedBrush : Model.Cpu >= 12 ? TaskAmberBrush : TaskNormalBrush;
        public string RamText => Model.RamMb >= 1024 ? $"{Model.RamMb / 1024.0:0.0} {TaskGbUnit}" : $"{Math.Round(Model.RamMb):0} {TaskMbUnit}";
        public ImageSource? Icon => Model.Icon;
        public Visibility IconVisibility => Model.Icon is null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility IconFallbackVisibility => Model.Icon is null ? Visibility.Visible : Visibility.Collapsed;
        public string NameTip => string.IsNullOrEmpty(Model.Path) ? Model.RawName + ".exe" : Model.Path;
        public string InspectTip => global::DynamicIsland.Core.Loc.T("S_ClickToCheckSystem_200541da84");
        // Apps: today's active foreground time ("—" if not used yet). All: active time if tracked, else process uptime.
        public string TimeText => Model.IsActiveUsage ? FormatTaskTime(Model.UsageSeconds)
            : Model.IsGrouped ? "—"
            : FormatTaskTime(Model.UptimeSeconds);
        public Brush TimeBrush => Model.IsActiveUsage ? TaskActiveTimeBrush : TaskMutedTimeBrush;
        public string TimeTip => Model.IsActiveUsage
            ? (global::DynamicIsland.Core.Loc.T("S_ActiveUsageToday_eb26c9d7b5"))
            : Model.IsGrouped ? (global::DynamicIsland.Core.Loc.T("S_NotUsedActivelyToday_4ad6c70a4c"))
            : (global::DynamicIsland.Core.Loc.T("S_ProcessUptime_9a804c7651"));
        public Visibility KillVisibility => Model.Protected ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ProtectedVisibility => Model.Protected ? Visibility.Visible : Visibility.Collapsed;
        public string KillLabel => global::DynamicIsland.Core.Loc.T("S_End_a2bb9d34b8");
        public string ProtectedLabel => global::DynamicIsland.Core.Loc.T("S_Sys_eea5f6535c");
    }

    private static readonly SolidColorBrush TaskRedBrush = Freeze(Color.FromRgb(0xF8, 0x71, 0x71));
    private static readonly SolidColorBrush TaskAmberBrush = Freeze(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush TaskNormalBrush = Freeze(Color.FromRgb(0xE2, 0xE8, 0xF0));
    private static readonly SolidColorBrush TaskActiveTimeBrush = Freeze(Color.FromRgb(0x60, 0xA5, 0xFA));
    private static readonly SolidColorBrush TaskMutedTimeBrush = Freeze(Color.FromRgb(0x8E, 0x95, 0xA8));

    private static string TaskGbUnit => global::DynamicIsland.Core.Loc.T("Gb");
    private static string TaskMbUnit => global::DynamicIsland.Core.Loc.T("S_MB_6e979f426b");

    private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    private readonly DispatcherTimer _taskTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private TaskSnapshot? _lastTaskSnap;
    private bool _taskAppsOnly = true;
    private TaskSort _taskSort = TaskSort.Cpu;
    private bool _taskSortDesc = true;
    private int _taskAppsCount, _taskAllCount;
    private bool _taskBusy;

    private void InitTasks()
    {
        _taskTimer.Tick += async (_, _) => await RefreshTasksAsync();
        ApplyTasksSettings();
        UpdateTaskControls();
        // Pre-warm the Rust DLL on a background thread so opening the tab is instantaneous.
        _ = Task.Run(() =>
        {
            if (RustTaskMon.IsAvailable)
                _ = RustTaskMon.Snapshot();
        });
    }

    private void ApplyTasksSettings()
    {
        bool show = _settings.ShowTaskManager;
        TasksTab.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show && Tabs.SelectedItem == TasksTab) Tabs.SelectedItem = HomeTab;
        if (TaskSettingsCheck is not null)
            TaskSettingsCheck.Content = global::DynamicIsland.Core.Loc.T("S_ShowTaskManagerRust_3f34cd18eb");
        UpdateTaskControls();
    }

    private void OnTasksShown()
    {
        _taskTimer.Start();
        _ = RefreshTasksAsync();
    }

    private void OnTasksHidden()
    {
        _taskTimer.Stop();
    }

    private async Task RefreshTasksAsync()
    {
        if (_taskBusy || !_expanded || Tabs.SelectedItem != TasksTab) return;
        _taskBusy = true;
        try
        {
            bool appsOnly = _taskAppsOnly;
            string search = TaskSearchBox.Text;
            var sort = _taskSort;
            bool reverse = sort == TaskSort.Name ? _taskSortDesc : !_taskSortDesc;
            var usageSnapshot = new Dictionary<string, AppUsage>(_usage.Today, StringComparer.OrdinalIgnoreCase);
            var result = await Task.Run(() =>
            {
                var snap = RustTaskMon.Snapshot();
                if (snap is null) return (snap, (List<TaskRow>?)null, 0);
                var rows = RustTaskMon.BuildRows(snap, usageSnapshot, appsOnly, search, sort, !reverse);
                int appsCount = appsOnly && string.IsNullOrWhiteSpace(search)
                    ? rows.Count
                    : RustTaskMon.BuildRows(snap, usageSnapshot, true, null, sort).Count;
                return (snap, rows, appsCount);
            });
            if (result.snap is null || result.Item2 is null)
            {
                TaskRustBadge.Text = "Rust · err";
                return;
            }
            _lastTaskSnap = result.snap;
            RenderTaskSnapshot(result.snap, result.Item2, result.Item3);
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _taskBusy = false; }
    }

    private void RenderTaskSnapshot(TaskSnapshot snap, List<TaskRow>? prebuiltRows = null, int? prebuiltAppsCount = null)
    {
        bool en = Loc.Language == "en";
        TaskSysCpu.Text = $"{snap.Cpu:0.0}%";
        TaskSysCpu.Foreground = snap.Cpu >= 85 ? TaskRedBrush : snap.Cpu >= 60 ? TaskAmberBrush : Brushes.White;
        double usedGb = snap.RamUsedMb / 1024.0;
        double totalGb = snap.RamTotalMb / 1024.0;
        TaskSysRam.Text = global::DynamicIsland.Core.Loc.F("S_Text_c22ac10b08", usedGb, totalGb, (global::DynamicIsland.Core.Loc.T("Gb")));
        TaskSysProcs.Text = snap.Count.ToString();
        string ms = snap.SnapshotMs < 10 ? $"{snap.SnapshotMs:0.0}" : $"{Math.Round(snap.SnapshotMs):0}";
        TaskRustBadge.Text = global::DynamicIsland.Core.Loc.F("S_Rust_b2c0bd4f18", ms, (global::DynamicIsland.Core.Loc.T("S_Ms_26cc3217be")));

        List<TaskRow> rows;
        if (prebuiltRows is not null)
        {
            rows = prebuiltRows;
            _taskAppsCount = prebuiltAppsCount ?? rows.Count;
        }
        else
        {
            bool reverse = _taskSort == TaskSort.Name ? _taskSortDesc : !_taskSortDesc;
            rows = RustTaskMon.BuildRows(snap, _usage.Today, _taskAppsOnly, TaskSearchBox.Text, _taskSort, !reverse);
            _taskAppsCount = _taskAppsOnly && string.IsNullOrWhiteSpace(TaskSearchBox.Text)
                ? rows.Count
                : RustTaskMon.BuildRows(snap, _usage.Today, true, null, _taskSort).Count;
        }
        _taskAllCount = snap.Count > 0 ? snap.Count : snap.Procs.Count;
        UpdateTaskModeLabels();
        var vms = new List<TaskRowVm>(rows.Count);
        foreach (var r in rows) vms.Add(new TaskRowVm { Model = r });
        TaskList.ItemsSource = vms;
        TaskEmptyText.Visibility = vms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateTaskModeLabels()
    {
        bool en = Loc.Language == "en";
        TaskModeApps.Content = (global::DynamicIsland.Core.Loc.T("StatsApps")) + (_lastTaskSnap is null ? "" : $" ({_taskAppsCount})");
        TaskModeAll.Content = (global::DynamicIsland.Core.Loc.T("S_All_6a72085653")) + (_lastTaskSnap is null ? "" : $" ({_taskAllCount})");
    }

    private void UpdateTaskControls()
    {
        bool en = Loc.Language == "en";
        UpdateTaskModeLabels();
        TaskModeApps.Tag = !_taskStartupMode && _taskAppsOnly ? "on" : null;
        TaskModeAll.Tag = !_taskStartupMode && !_taskAppsOnly ? "on" : null;

        string arrow = _taskSortDesc ? "  ▼" : "  ▲";
        void Head(System.Windows.Controls.Button b, string text, TaskSort sort)
        {
            bool on = _taskSort == sort;
            b.Content = on ? text + arrow : text;
            b.Foreground = on ? TaskActiveTimeBrush : TaskMutedTimeBrush;
        }
        Head(TaskColApp, global::DynamicIsland.Core.Loc.T("S_Application_b291beb879"), TaskSort.Name);
        Head(TaskColCpu, "CPU", TaskSort.Cpu);
        Head(TaskColRam, "RAM", TaskSort.Ram);
        Head(TaskColTime, global::DynamicIsland.Core.Loc.T("S_Time_6c82e6dd86"), TaskSort.Time);

        TaskSearchHint.Text = global::DynamicIsland.Core.Loc.T("S_Search_6d7a30a931");
        TaskLabelProcs.Text = global::DynamicIsland.Core.Loc.T("S_Procs_9afbe384e2");
        TaskEmptyText.Text = global::DynamicIsland.Core.Loc.T("S_NoMatchingProcesses_133fc08627");
        TaskHintFooter.Text = global::DynamicIsland.Core.Loc.T("S_ClickAProgramTo_036e666c01");
        if (_taskStartupMode)
            TaskHintFooter.Text = global::DynamicIsland.Core.Loc.T("S_EnableOrDisablePrograms_6ad4f6c344");
    }

    /// <summary>
    /// v3.5.1: switch mode on mouse-down as well as on Click. A Click only fires when press and release land on the
    /// same button; if the desktop cat overlay (or anything else) sits over the pill, the release can be lost and the
    /// mode never changed. Acting on the press makes "All" / "Apps" switch reliably.
    /// </summary>
    private void OnTaskModePreviewDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender == TaskModeStartup) { _ = ShowStartupManagerAsync(); return; }
        SetTaskMode(sender == TaskModeApps);
    }

    private void SetTaskMode(bool appsOnly)
    {
        bool wasStartup = _taskStartupMode;
        _taskStartupMode = false;
        StartupPanel.Visibility = Visibility.Collapsed;
        TaskHintFooter.Visibility = Visibility.Visible;
        TaskHeader.Visibility = Visibility.Visible;
        if (!wasStartup && appsOnly == _taskAppsOnly) return;
        _taskAppsOnly = appsOnly;
        TaskInspectCard.Visibility = Visibility.Collapsed;
        UpdateTaskControls();
        UpdateStartupLabels();
        if (_lastTaskSnap is not null) RenderTaskSnapshot(_lastTaskSnap);
        AnimateModeSwitch(TaskList);
    }

    private void OnTaskMode(object sender, RoutedEventArgs e)
    {
        if (sender == TaskModeStartup) { _ = ShowStartupManagerAsync(); return; }
        SetTaskMode(sender == TaskModeApps);
    }

    private void OnTaskHeaderSort(object sender, RoutedEventArgs e)
    {
        var sort = sender == TaskColRam ? TaskSort.Ram
            : sender == TaskColTime ? TaskSort.Time
            : sender == TaskColApp ? TaskSort.Name
            : TaskSort.Cpu;
        if (sort == _taskSort) _taskSortDesc = !_taskSortDesc;
        else { _taskSort = sort; _taskSortDesc = sort != TaskSort.Name; }
        UpdateTaskControls();
        if (_lastTaskSnap is not null) RenderTaskSnapshot(_lastTaskSnap);
        AnimateModeSwitch(TaskList);
    }

    private void OnTaskRowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Clicks on "End" are handled by the button itself.
        for (DependencyObject? n = e.OriginalSource as DependencyObject; n is not null && n != sender; n = n is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(n) : LogicalTreeHelper.GetParent(n))
            if (n is System.Windows.Controls.Primitives.ButtonBase) return;
        if (sender is FrameworkElement { DataContext: TaskRowVm vm })
        {
            e.Handled = true;
            _ = ShowInspectionAsync(vm.Model);
        }
    }

    private void OnTaskSearchChanged(object sender, TextChangedEventArgs e)
    {
        TaskSearchHint.Visibility = string.IsNullOrEmpty(TaskSearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_lastTaskSnap is not null) RenderTaskSnapshot(_lastTaskSnap);
    }

    private async void OnTaskKill(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TaskRowVm vm }) return;
        var row = vm.Model;
        if (row.Protected || row.Pids.Length == 0) return;

        bool ok = await Task.Run(() => RustTaskMon.KillPids(row.Pids));
        bool en = Loc.Language == "en";
        Toast(
            ok ? "Check" : "Shield",
            (ok ? (global::DynamicIsland.Core.Loc.T("S_Ended_a4c35b77c5")) : (global::DynamicIsland.Core.Loc.T("S_CouldNotEnd_546248c671"))) + row.DisplayName,
            duration: 2.2,
            priority: 3);
        await Task.Delay(180);
        await RefreshTasksAsync();
    }

    /// <summary>Soft 130 ms crossfade (0.45 → 1) + 4 px slide when a mode/sort pill changes the list.</summary>
    internal static void AnimateModeSwitch(FrameworkElement? view)
    {
        if (view is null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        view.Opacity = 1;
        var fade = new DoubleAnimation(0.65, 1, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        var slide = new TranslateTransform(0, 0);
        view.RenderTransform = slide;
        var move = new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(130)) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        Timeline.SetDesiredFrameRate(fade, 60);
        Timeline.SetDesiredFrameRate(move, 60);
        view.BeginAnimation(UIElement.OpacityProperty, fade);
        slide.BeginAnimation(TranslateTransform.YProperty, move);
    }

    private string _inspectPath = "";
    private int _inspectSeq;

    private async void OnTaskInspect(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TaskRowVm vm }) return;
        await ShowInspectionAsync(vm.Model);
    }

    internal async Task ShowInspectionAsync(TaskRow row)
    {
        int seq = ++_inspectSeq;
        bool en = Loc.Language == "en";
        _inspectPath = row.Path;
        TaskInspectName.Text = row.DisplayName;
        TaskInspectExe.Text = row.RawName + ".exe" + (row.Count > 1 ? $"  ×{row.Count}" : global::DynamicIsland.Core.Loc.F("S_PID_cf77950a89", row.PrimaryPid));
        TaskInspectIcon.Source = row.Icon;
        TaskInspectIconFallback.Visibility = row.Icon is null ? Visibility.Visible : Visibility.Collapsed;
        SetVerdictBadge(InspectVerdict.Unknown, global::DynamicIsland.Core.Loc.T("VpnChecking"));
        TaskInspectDesc.Text = "";
        TaskInspectSigner.Text = "";
        TaskInspectPath.Text = row.Path;
        TaskInspectWhy.Text = "";
        TaskInspectFolderBtn.Content = global::DynamicIsland.Core.Loc.T("S_OpenFolder_f963014162");
        bool wasHidden = TaskInspectCard.Visibility != Visibility.Visible;
        TaskInspectCard.Visibility = Visibility.Visible;
        if (wasHidden) AnimateModeSwitch(TaskInspectCard);

        string raw = row.RawName, path = row.Path;
        double cpu = row.Cpu;
        bool prot = row.Protected;
        InspectResult res;
        try { res = await Task.Run(() => ProcessInspect.Inspect(raw, path, cpu, prot)); }
        catch (Exception ex) { Storage.Log(ex); return; }
        if (seq != _inspectSeq) return;
        _inspectPath = res.Path.Length > 2 && res.Path[1] == ':' ? res.Path : path;
        SetVerdictBadge(res.Verdict, res.VerdictText);
        TaskInspectDesc.Text = res.Description;
        TaskInspectSigner.Text = res.SignerText;
        TaskInspectPath.Text = res.Path;
        TaskInspectWhy.Text = res.Why;
        bool hasFile = !string.IsNullOrEmpty(_inspectPath) && File.Exists(_inspectPath);
        TaskInspectFolderBtn.IsEnabled = hasFile;
        TaskInspectVtBtn.IsEnabled = hasFile;
    }

    private void SetVerdictBadge(InspectVerdict v, string text)
    {
        (string bg, string border, string fg) = v switch
        {
            InspectVerdict.System => ("#0F2E1C", "#22C55E", "#86EFAC"),
            InspectVerdict.Normal => ("#122846", "#3B82F6", "#93C5FD"),
            InspectVerdict.Unsigned => ("#332A0B", "#EAB308", "#FDE047"),
            InspectVerdict.Suspicious => ("#3A1516", "#EF4444", "#FCA5A5"),
            _ => ("#1B2030", "#3A4358", "#CBD5E1"),
        };
        TaskInspectBadge.Background = BrushOf(bg);
        TaskInspectBadge.BorderBrush = BrushOf(border);
        TaskInspectVerdict.Foreground = BrushOf(fg);
        TaskInspectVerdict.Text = text;
    }

    private static Brush BrushOf(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private void OnTaskInspectClose(object sender, RoutedEventArgs e)
    {
        _inspectSeq++;
        TaskInspectCard.Visibility = Visibility.Collapsed;
    }

    private void OnTaskInspectFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!string.IsNullOrEmpty(_inspectPath) && File.Exists(_inspectPath))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select," + (char)34 + _inspectPath + (char)34) { UseShellExecute = true });
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private async void OnTaskInspectVirusTotal(object sender, RoutedEventArgs e)
    {
        string path = _inspectPath;
        if (string.IsNullOrEmpty(path)) return;
        TaskInspectVtBtn.IsEnabled = false;
        try
        {
            string? sha = await Task.Run(() => ProcessInspect.Sha256Of(path));
            if (sha is null) return;
            Process.Start(new ProcessStartInfo("https://www.virustotal.com/gui/file/" + sha) { UseShellExecute = true });
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { TaskInspectVtBtn.IsEnabled = true; }
    }

    private static string FormatTaskTime(int seconds)
    {
        bool en = Loc.Language == "en";
        if (seconds < 60) return global::DynamicIsland.Core.Loc.T("S_M_fe59a37b60");
        int mins = seconds / 60;
        int hours = mins / 60;
        mins %= 60;
        if (hours >= 24)
        {
            int days = hours / 24;
            hours %= 24;
            return global::DynamicIsland.Core.Loc.F("S_DH_cc6a87801d", days, hours);
        }
        if (hours > 0) return global::DynamicIsland.Core.Loc.F("S_HM_54699855d3", hours, mins);
        return global::DynamicIsland.Core.Loc.F("S_M_41750c594a", mins);
    }
}
