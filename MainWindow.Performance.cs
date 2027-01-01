using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DynamicIsland.Core;

namespace DynamicIsland;

public partial class MainWindow
{
    private DispatcherTimer? _transitionTimer;
    private DispatcherTimer? _lastTabSave;
    private int _transitionGeneration;
    private bool _transitionBusy;

    private bool _perfEnabled;
    private readonly Stopwatch _perfClock = Stopwatch.StartNew();
    private readonly List<double> _perfFrames = new();
    private readonly List<string> _perfLines = new();
    private string? _perfAction;
    private double _perfStart, _perfLastFrame;
    private TimeSpan _perfLastRendering = TimeSpan.MinValue;
    private double _perfFirstFrame;
    private int _perfFirstChanceCount;
    private readonly object _perfLock = new();
    private readonly Dictionary<DispatcherOperation, double> _perfOps = new();

    private bool SimpleMotion => EconomyActive || (RenderCapability.Tier >> 16) == 0;

    private void InitPerformance()
    {
        _lastTabSave = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        _lastTabSave.Tick += (_, _) => { _lastTabSave.Stop(); Storage.Save("settings.json", _settings); };

        _transitionTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(650) };
        _transitionTimer.Tick += (_, _) => EndTransition();

        QuickActionsBar.SizeChanged += (_, _) => UpdateHeaderLayout();
        Tabs.Loaded += (_, _) => { ShowSelectedTabContent(); UpdateHeaderLayout(); };

        _perfEnabled = Environment.GetEnvironmentVariable("DI_PERF") == "1";
        AppDomain.CurrentDomain.FirstChanceException += OnFirstChanceException;
        if (_perfEnabled)
        {
            PerfLine($"render tier={RenderCapability.Tier >> 16}; process rendering={RenderOptions.ProcessRenderMode}");
            Dispatcher.Hooks.OperationStarted += PerfOperationStarted;
            Dispatcher.Hooks.OperationCompleted += PerfOperationFinished;
            Dispatcher.Hooks.OperationAborted += PerfOperationFinished;
        }
        Closed += (_, _) =>
        {
            AppDomain.CurrentDomain.FirstChanceException -= OnFirstChanceException;
            CompositionTarget.Rendering -= PerfFrame;
            _transitionTimer?.Stop();
            _lastTabSave?.Stop();
        };
    }


    private void UpdateHeaderLayout()
    {
        if (Tabs.Template?.FindName("NavHeader", Tabs) is not FrameworkElement nav) return;
        double width = QuickActionsBar.ActualWidth;
        if (width <= 0) return;
        // Panel is 560 wide; tabs end 14 from its right edge, quick actions end 9 from it.
        double reserve = Math.Ceiling(width - Tabs.Margin.Right + QuickActionsBar.Margin.Right + 7);
        if (Math.Abs(nav.Margin.Right - reserve) > 0.1)
            nav.Margin = new Thickness(0, 0, reserve, 0);
    }

    private FrameworkElement? ShowSelectedTabContent()
    {
        Tabs.ApplyTemplate();
        return Tabs.Template?.FindName("PART_SelectedContentHost", Tabs) as FrameworkElement;
    }

    private void BeginTransition(string action)
    {
        _transitionGeneration++;
        _transitionBusy = true;
        if (_transitionTimer is not null) { _transitionTimer.Stop(); _transitionTimer.Start(); }
        if (_perfEnabled) PerfStart(action);
    }

    private void EndTransition()
    {
        _transitionTimer?.Stop();
        _transitionBusy = false;
        Panel.CacheMode = null;
        if (ShowSelectedTabContent() is FrameworkElement host)
        {
            host.CacheMode = null;
            host.BeginAnimation(OpacityProperty, null);
            host.Opacity = 1;
            if (host.RenderTransform is TranslateTransform tr)
            {
                tr.BeginAnimation(TranslateTransform.XProperty, null);
                tr.X = 0;
            }
        }
        Tabs.ApplyTemplate();
        foreach (var item in Tabs.Items.OfType<TabItem>())
        {
            if (item.Template?.FindName("B", item) is not Border b) continue;
            b.BeginAnimation(WidthProperty, null);
            b.Width = double.NaN;
            if (b.Child is UIElement content)
            {
                content.BeginAnimation(OpacityProperty, null);
                content.Opacity = 1;
            }
        }
        if (!_expanded)
        {
            Compact.BeginAnimation(OpacityProperty, null);
            Compact.Opacity = 1;
            Compact.Visibility = Visibility.Visible;
        }
        if (_expanded)
        {
            if (Panel.HasAnimatedProperties && Panel.Opacity < 0.99)
            {
                Panel.BeginAnimation(OpacityProperty, null);
                Panel.Opacity = 1;
            }
            Panel.Visibility = Visibility.Visible;
        }
        PerfStop();
    }

    private async void QueueTabRefresh()
    {
        int generation = _transitionGeneration;
        var selected = Tabs.SelectedItem;
        try
        {
            await Task.Delay(240);
            if (_shellClosed || generation != _transitionGeneration || Tabs.SelectedItem != selected || !_expanded) return;
            long start = Stopwatch.GetTimestamp();
            if (selected == StatsTab)
            {
                if (_statsMode == 0) RefreshUsage();
                else if (_statsMode == 1) RefreshGameSessions();
                else RefreshTelemetryGraph();
            }
            if (selected == ToolsTab) OnToolsShown();
            if (selected == TasksTab) OnTasksShown();
            PerfDuration("deferred tab data " + (selected as FrameworkElement)?.Name, start);
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private async void QueueExpandRefresh()
    {
        try
        {
            await Task.Delay(420);
            if (_shellClosed || !_expanded) return;
            long start = Stopwatch.GetTimestamp();
            SyncVolume();
            if (Tabs.SelectedItem == TasksTab) OnTasksShown();
            TickFeatures();
            if (Tabs.SelectedItem == StatsTab)
            {
                if (_statsMode == 0) RefreshUsage();
                else if (_statsMode == 1) RefreshGameSessions();
                else RefreshTelemetryGraph();
            }
            if (Tabs.SelectedItem == ToolsTab) OnToolsShown();
            PerfDuration("deferred expand data", start);
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    [ThreadStatic] private static bool _loggingFirstChance;

    private void OnFirstChanceException(object? sender, System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs e)
    {
        if (_loggingFirstChance) return;
        _loggingFirstChance = true;
        try
        {
            var ex = e.Exception;
            if (ex is OperationCanceledException) return;
            lock (_perfLock) { if (_perfFirstChanceCount >= 20) return; }
            bool fontCandidate = ex is FileNotFoundException or IOException or FileFormatException;
            bool ui = Dispatcher.CheckAccess() && (_transitionBusy || _perfEnabled);
            if (!fontCandidate && !ui) return;
            var trace = new StackTrace(1, false).ToString();
            bool font = fontCandidate && (trace.Contains("MS.Internal.Text", StringComparison.Ordinal)
                || trace.Contains("GlyphTypeface", StringComparison.Ordinal)
                || trace.Contains("System.Windows.Media.Font", StringComparison.Ordinal));
            if (!font && !(ui && _transitionBusy)) return;
            lock (_perfLock)
            {
                if (_perfFirstChanceCount >= 20) return;
                _perfFirstChanceCount++;
            }
            string tab = Dispatcher.CheckAccess() ? ((Tabs.SelectedItem as FrameworkElement)?.Name ?? "") : "background";
            string entry = $"First-chance {ex.GetType().FullName}; tab={tab}\n{trace}";
            Task.Run(() => Storage.Log(new Exception(entry)));
        }
        catch { }
        finally { _loggingFirstChance = false; }
    }

    private void PerfLine(string line)
    {
        if (!_perfEnabled) return;
        try
        {
            Directory.CreateDirectory(Storage.Dir);
            File.AppendAllText(Path.Combine(Storage.Dir, "perf.txt"), $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    private void PerfDuration(string name, long start)
    {
        if (_perfEnabled)
            _perfLines.Add($"{name}: {Stopwatch.GetElapsedTime(start).TotalMilliseconds.ToString("F1", CultureInfo.InvariantCulture)} ms");
    }

    private void PerfStart(string action)
    {
        if (!_perfEnabled) return;
        PerfStop();
        _perfAction = action;
        _perfStart = _perfClock.Elapsed.TotalMilliseconds;
        _perfLastFrame = 0;
        _perfFirstFrame = -1;
        _perfLastRendering = TimeSpan.MinValue;
        _perfFrames.Clear();
        CompositionTarget.Rendering -= PerfFrame;
        CompositionTarget.Rendering += PerfFrame;
    }

    private void PerfFrame(object? sender, EventArgs e)
    {
        if (e is RenderingEventArgs r)
        {
            if (r.RenderingTime == _perfLastRendering) return;
            _perfLastRendering = r.RenderingTime;
        }
        double now = _perfClock.Elapsed.TotalMilliseconds;
        if (_perfFirstFrame < 0) _perfFirstFrame = now - _perfStart;
        if (_perfLastFrame > 0 && now - _perfStart <= 400) _perfFrames.Add(now - _perfLastFrame);
        _perfLastFrame = now;
    }

    private void PerfStop()
    {
        if (!_perfEnabled) return;
        CompositionTarget.Rendering -= PerfFrame;
        if (_perfAction is not null)
        {
            var sorted = _perfFrames.OrderBy(x => x).ToArray();
            double avg = sorted.Length > 0 ? sorted.Average() : 0;
            double p95 = sorted.Length > 0 ? sorted[(int)((sorted.Length - 1) * .95)] : 0;
            double max = sorted.Length > 0 ? sorted[^1] : 0;
            PerfLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: first render callback={1:F1} ms; frames={2}; avg={3:F1} ms; p95={4:F1} ms; max={5:F1} ms",
                _perfAction, _perfFirstFrame, sorted.Length + (_perfFirstFrame >= 0 ? 1 : 0), avg, p95, max));
            _perfAction = null;
        }
        foreach (var line in _perfLines) PerfLine("  " + line);
        _perfLines.Clear();
    }

    private void PerfOperationStarted(object? sender, DispatcherHookEventArgs e)
        => _perfOps[e.Operation] = _perfClock.Elapsed.TotalMilliseconds;

    private void PerfOperationFinished(object? sender, DispatcherHookEventArgs e)
    {
        if (!_perfOps.Remove(e.Operation, out var start)) return;
        double ms = _perfClock.Elapsed.TotalMilliseconds - start;
        if (ms >= 40)
        {
            string method = "?";
            try
            {
                var field = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (field?.GetValue(e.Operation) is Delegate d)
                    method = (d.Method.DeclaringType?.Name ?? "") + "." + d.Method.Name;
            }
            catch { }
            _perfLines.Add(string.Format(CultureInfo.InvariantCulture, "slow dispatcher operation {0} ({1}): {2:F1} ms", method, e.Operation.Priority, ms));
            if (_perfAction is null)
            {
                foreach (var line in _perfLines) PerfLine(line);
                _perfLines.Clear();
            }
        }
    }
}
