using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>Clipboard history, file shelf and the settings tab.</summary>
public partial class MainWindow
{
    private const int MaxClips = 50, MaxClipLength = 100_000, MaxShelf = 40;

    private readonly DispatcherTimer _clipboardDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly DispatcherTimer _statusClear = new() { Interval = TimeSpan.FromSeconds(3) };
    private int _clipboardAttempts;
    private bool _draggingOut, _syncingAccent;
    private Point _shelfPress;
    private ShelfItem? _shelfPressed;

    private void InitContent()
    {
        foreach (var clip in Storage.Load<List<ClipItem>>("clips.json")) _vm.Clips.Add(clip);
        foreach (var path in Storage.Load<List<string>>("shelf.json")) _vm.Shelf.Add(new ShelfItem { Path = path, Icon = FileIcons.Get(path) });

        _clipboardDelay.Tick += (_, _) => ReadClipboard();
        _statusClear.Tick += (_, _) => { _statusClear.Stop(); _vm.Status = ""; };
        _vm.Clips.CollectionChanged += OnListChanged;
        _vm.Shelf.CollectionChanged += OnListChanged;
        UpdateEmptyHints();

        PreviewDragEnter += OnDragOverIsland;
        PreviewDragOver += OnDragOverIsland;
        PreviewDrop += OnDropFiles;
    }

    private void OnListChanged(object? sender, NotifyCollectionChangedEventArgs e) => UpdateEmptyHints();

    private void UpdateEmptyHints()
    {
        static Visibility When(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClipsEmpty.Visibility = When(_vm.Clips.Count);
        ShelfEmpty.Visibility = When(_vm.Shelf.Count);
    }

    private void Notify(string key)
    {
        _vm.Status = Loc.T(key);
        _statusClear.Stop();
        _statusClear.Start();
    }

    private static T? ItemOf<T>(object sender) where T : class => (sender as FrameworkElement)?.DataContext as T;

    // ---------- clipboard ----------

    private void QueueClipboardRead()
    {
        if (!_settings.ClipboardHistory && !_settings.LiveCopy && !_settings.AutoTranslate && !_settings.SmartScreenshotMenu) return;
        _clipboardAttempts = 0;
        _clipboardDelay.Stop();
        _clipboardDelay.Start();
    }

    private void ReadClipboard()
    {
        _clipboardDelay.Stop();
        try
        {
            var data = Clipboard.GetDataObject();
            if (data is null || IsPrivate(data)) return; // never preview or translate secrets
            if (!Clipboard.ContainsText()) CheckScreenshot();
            bool own = DateTime.UtcNow < _ownCopyUntil;
            if (!Clipboard.ContainsText()) { if (!own) OnCopiedOther(data); return; }
            var text = Clipboard.GetText();
            if (_settings.ClipboardHistory) Remember(text);
            if (!own) OnCopied(text);
        }
        catch (Exception ex)
        {
            // Another program still holds the clipboard open: try again shortly.
            if (++_clipboardAttempts < 6) _clipboardDelay.Start();
            else Storage.Log(ex);
        }
    }

    /// <summary>Password managers mark secrets with these formats; respect that.</summary>
    private static bool IsPrivate(IDataObject data)
    {
        if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return true;
        if (!data.GetDataPresent("CanIncludeInClipboardHistory")) return false;
        return data.GetData("CanIncludeInClipboardHistory") is MemoryStream s && s.Length >= 4 && s.ToArray().Take(4).All(b => b == 0);
    }

    private void Remember(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxClipLength) return;
        var existing = _vm.Clips.FirstOrDefault(c => c.Text == text);
        if (existing is { Pinned: true }) return;
        if (existing is not null) _vm.Clips.Remove(existing);
        int pinned = _vm.Clips.Count(c => c.Pinned);
        _vm.Clips.Insert(pinned, new ClipItem { Text = text });
        while (_vm.Clips.Count - pinned > MaxClips) _vm.Clips.RemoveAt(_vm.Clips.Count - 1);
    }

    private void SaveClips() => Storage.Save("clips.json", _vm.Clips.Where(c => c.Pinned).ToList());

    private bool CopyText(string text)
    {
        _ownCopyUntil = DateTime.UtcNow.AddMilliseconds(700); // do not announce the island's own copies
        try { Clipboard.SetDataObject(text, true); return true; }
        catch (Exception ex) { Storage.Log(ex); return false; }
    }

    private void OnCopyClip(object sender, RoutedEventArgs e)
    {
        if (ItemOf<ClipItem>(sender) is not { } clip || !CopyText(clip.Text)) return;
        Notify("Copied");
        clip.Copied = true;
        var reset = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        reset.Tick += (_, _) => { reset.Stop(); clip.Copied = false; };
        reset.Start();
    }

    private void OnPinClip(object sender, RoutedEventArgs e)
    {
        if (ItemOf<ClipItem>(sender) is not { } clip) return;
        clip.Pinned = !clip.Pinned;
        int from = _vm.Clips.IndexOf(clip);
        int to = clip.Pinned ? 0 : _vm.Clips.Count(c => c.Pinned);
        if (from >= 0 && from != to) _vm.Clips.Move(from, to);
        SaveClips();
    }

    private void OnDeleteClip(object sender, RoutedEventArgs e)
    {
        if (ItemOf<ClipItem>(sender) is { } clip && _vm.Clips.Remove(clip)) SaveClips();
    }

    /// <summary>Clears the history but keeps pinned entries.</summary>
    private void OnClearClips(object sender, RoutedEventArgs e)
    {
        foreach (var clip in _vm.Clips.Where(c => !c.Pinned).ToList()) _vm.Clips.Remove(clip);
    }

    // ---------- file shelf ----------

    private void OnDragOverIsland(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return; // text drags still reach the text boxes
        e.Effects = DragDropEffects.None;
        e.Handled = true;
        if (_draggingOut) return;
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
        Expand();
        Tabs.SelectedItem = ToolsTab;
        ShowTool(1);
    }

    private void OnDropFiles(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (_draggingOut || e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        // The shelf only remembers paths, so tell the source to leave the files where they are.
        e.Effects = (e.AllowedEffects & DragDropEffects.Copy) != 0 ? DragDropEffects.Copy : DragDropEffects.Link;
        foreach (var path in files)
        {
            if (_vm.Shelf.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase))) continue;
            _vm.Shelf.Insert(0, new ShelfItem { Path = path, Icon = FileIcons.Get(path) });
        }
        while (_vm.Shelf.Count > MaxShelf) _vm.Shelf.RemoveAt(_vm.Shelf.Count - 1);
        SaveShelf();
        _lastInside = DateTime.UtcNow;
    }

    private void SaveShelf() => Storage.Save("shelf.json", _vm.Shelf.Select(s => s.Path).ToList());

    private static bool FromButton(object source)
    {
        for (var node = source as DependencyObject; node is Visual; node = VisualTreeHelper.GetParent(node))
            if (node is Button) return true;
        return false;
    }

    private void OnShelfDown(object sender, MouseButtonEventArgs e)
    {
        _shelfPressed = FromButton(e.OriginalSource) ? null : ItemOf<ShelfItem>(sender);
        _shelfPress = e.GetPosition(this);
    }

    private void OnShelfMove(object sender, MouseEventArgs e)
    {
        if (_shelfPressed is not { } item || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(this) - _shelfPress;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _shelfPressed = null;
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) { Notify("Missing"); return; }
        _draggingOut = true;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
            // Copy or link only: dragging from the shelf must never move the original.
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy | DragDropEffects.Link);
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _draggingOut = false; _lastInside = DateTime.UtcNow; }
    }

    private void OnShelfUp(object sender, MouseButtonEventArgs e)
    {
        var item = _shelfPressed;
        _shelfPressed = null;
        if (item is null || item != ItemOf<ShelfItem>(sender)) return;
        if (!File.Exists(item.Path) && !Directory.Exists(item.Path)) { Notify("Missing"); return; }
        try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private void OnCopyPath(object sender, RoutedEventArgs e)
    {
        if (ItemOf<ShelfItem>(sender) is { } item && CopyText(item.Path)) Notify("Copied");
    }

    private void OnRemoveShelf(object sender, RoutedEventArgs e)
    {
        if (ItemOf<ShelfItem>(sender) is { } item && _vm.Shelf.Remove(item)) SaveShelf();
    }

    private void OnClearShelf(object sender, RoutedEventArgs e)
    {
        _vm.Shelf.Clear();
        SaveShelf();
    }

    private int _tool; // 0 clipboard, 1 shelf, 2 translator

    private void ShowTool(int tool)
    {
        if (tool == 3 && !_settings.ShowAppMixer) tool = 0;
        if (tool == 4 && !_settings.ShowCalculator) tool = 0;
        if (tool == 5 && !_settings.ShowCleaner) tool = 0;
        bool toolChanged = tool != _tool;
        _tool = tool;
        MixerView.Visibility = tool == 3 ? Visibility.Visible : Visibility.Collapsed;
        CalcView.Visibility = tool == 4 ? Visibility.Visible : Visibility.Collapsed;
        CleanerView.Visibility = tool == 5 ? Visibility.Visible : Visibility.Collapsed;
        OnToolsShown();
        ShelfView.Visibility = tool == 1 ? Visibility.Visible : Visibility.Collapsed;
        ClipView.Visibility = tool == 0 ? Visibility.Visible : Visibility.Collapsed;
        TranslateView.Visibility = tool == 2 ? Visibility.Visible : Visibility.Collapsed;
        BuildToolButtons();
        if (toolChanged)
            AnimateModeSwitch(tool switch { 1 => ShelfView, 2 => TranslateView, 3 => MixerView, 4 => CalcView, 5 => CleanerView, _ => ClipView });
    }

    private void BuildToolButtons()
    {
        ToolButtons.Children.Clear();
        ToolButtons.Children.Add(Choice(Loc.T("Clipboard"), _tool == 0, () => ShowTool(0)));
        ToolButtons.Children.Add(Choice(Loc.T("Shelf"), _tool == 1, () => ShowTool(1)));
        ToolButtons.Children.Add(Choice(Loc.T("Translator"), _tool == 2, () => ShowTool(2)));
        if (_settings.ShowAppMixer) ToolButtons.Children.Add(Choice(global::DynamicIsland.Core.Loc.T("S_Mixer_7f45fc57bb"), _tool == 3, () => ShowTool(3)));
        if (_settings.ShowCalculator) ToolButtons.Children.Add(Choice(global::DynamicIsland.Core.Loc.T("S_Calculator_16b6e0c696"), _tool == 4, () => ShowTool(4)));
        if (_settings.ShowCleaner) ToolButtons.Children.Add(Choice(global::DynamicIsland.Core.Loc.T("S_Cleanup_11c1cbf354"), _tool == 5, () => ShowTool(5)));
        foreach (var child in ToolButtons.Children)
            if (child is Button tb) { tb.Padding = new Thickness(ToolButtons.Children.Count >= 6 ? 6 : 10, 4, ToolButtons.Children.Count >= 6 ? 6 : 10, 4); tb.FontSize = 12.5; }
    }

    // ---------- settings ----------

    private static readonly string[] Accents = { "#4C8DFF", "#8FD3FF", "#C05CFF", "#2EE6A8", "#FF8A4C", "#FF4D6D", "#FFD60A", "#FFFFFF" };

    private void BuildSettingsButtons()
    {
        ThemeButtons.Children.Clear();
        foreach (var theme in Theme.All)
        {
            var swatch = new Ellipse { Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), Stroke = Brushes.White, StrokeThickness = 1,
                Fill = new LinearGradientBrush(Theme.Parse(theme.Top, Colors.Black), Theme.Parse(theme.Accent, Colors.White), 45) };
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(swatch);
            content.Children.Add(new TextBlock { Text = global::DynamicIsland.Core.Loc.T(theme.Ru) });
            ThemeButtons.Children.Add(Choice(content, _settings.Theme == theme.Id, () => { _settings.Accent = ""; _settings.Theme = theme.Id; }));
        }

        AccentButtons.Children.Clear();
        AccentButtons.Children.Add(Choice(Loc.T("FromTheme"), _settings.Accent == "", () => _settings.Accent = ""));
        foreach (var hex in Accents)
        {
            var dot = new Ellipse { Width = 16, Height = 16, Fill = Theme.Solid(Theme.Parse(hex, Colors.White)) };
            AccentButtons.Children.Add(Choice(dot, _settings.Accent.Equals(hex, StringComparison.OrdinalIgnoreCase), () => _settings.Accent = hex));
        }

        MonitorButtons.Children.Clear();
        var monitors = Monitors();
        MonitorButtons.Children.Add(Choice(Loc.T("Primary"), _settings.Monitor < 0, () => _settings.Monitor = -1));
        for (int i = 0; i < monitors.Count && monitors.Count > 1; i++)
        {
            int index = i;
            var r = monitors[i].Rect;
            MonitorButtons.Children.Add(Choice($"{i + 1}: {r.Right - r.Left}×{r.Bottom - r.Top}", _settings.Monitor == i, () => _settings.Monitor = index));
        }
        MonitorButtons.Children.Add(Choice(Loc.T("Center"), Math.Abs(_settings.OffsetX) < 0.5 && !(HudActive && _settings.HudCorner), CenterIsland));

        VisualizerButtons.Children.Clear();
        foreach (var (id, key) in new[] { ("grass", "VisGrass"), ("wave", "VisWave"), ("bars", "VisBars"), ("pulse", "VisPulse"), ("none", "VisNone") })
            VisualizerButtons.Children.Add(Choice(Loc.T(key), _settings.Visualizer == id, () => _settings.Visualizer = id));
        BuildV38AButtons();

        LanguageButtons.Children.Clear();
        foreach (var language in Loc.Languages)
            {
                var code = language.Code;
                LanguageButtons.Children.Add(Choice(Loc.NativeName(code), _settings.Language == code, () => _settings.Language = code));
            }

        if (!AccentHex.IsKeyboardFocused)
        {
            _syncingAccent = true;
            AccentHex.Text = _settings.Accent;
            _syncingAccent = false;
        }
    }

    private Button Choice(object content, bool selected, Action action)
    {
        var button = new Button { Content = content, Style = (Style)FindResource("SegmentButton") };
        if (selected) button.Tag = "on";
        // Deferred: the action rebuilds the panel that owns this button.
        button.Click += (_, _) => Dispatcher.BeginInvoke(action);
        return button;
    }

    private void OnAccentHex(object sender, TextChangedEventArgs e)
    {
        if (_syncingAccent) return;
        var match = Regex.Match(AccentHex.Text.Trim(), "^#?([0-9a-fA-F]{6})$");
        if (match.Success) _settings.Accent = "#" + match.Groups[1].Value.ToUpperInvariant();
    }

    private void OnHue(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        // Fully bright colour with 70% saturation.
        double h = e.NewValue / 60, x = 1 - Math.Abs(h % 2 - 1);
        var (r, g, b) = (int)h switch { 0 => (1d, x, 0d), 1 => (x, 1d, 0d), 2 => (0d, 1d, x), 3 => (0d, x, 1d), 4 => (x, 0d, 1d), _ => (1d, 0d, x) };
        static byte C(double v) => (byte)Math.Round(255 * (0.3 + 0.7 * v));
        _settings.Accent = $"#{C(r):X2}{C(g):X2}{C(b):X2}";
    }

    private void OnScaleReleased(object sender, MouseButtonEventArgs e) =>
        Dispatcher.BeginInvoke(() => _settings.Scale = ScaleSlider.Value, DispatcherPriority.Background);
}
