using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

public partial class MainWindow
{
    private bool _v32Ready;
    private readonly DispatcherTimer _mixerTimer = new() { Interval = TimeSpan.FromSeconds(1.5) };
    private readonly DispatcherTimer _shotTimer = new();
    private readonly DispatcherTimer _shotWatch = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string _mixerSignature = "";
    private bool _mixerSliding;
    private readonly List<(string Input, string Result)> _calcHistory = new();
    private string _calcLast = "";
    private BitmapSource? _shotImage;
    private long _shotHash;
    private bool _shotShown;
    private bool _shotHover;
    private bool _shotWasDown;
    private DateTime _shotShownAt;

    private bool Ru => _settings.Language == "ru";
    private string L(string ru, string en) => Ru ? ru : en;

    private void InitV32()
    {
        if (_v32Ready) return;
        _v32Ready = true;
        _mixerTimer.Tick += (_, _) => RefreshMixer();
        _shotTimer.Tick += (_, _) => { _shotTimer.Stop(); HideShotMenu(); };
        _shotWatch.Tick += (_, _) => WatchShotClicks();
        CalcEngine.RatesUpdated += () => Dispatcher.BeginInvoke(() => { if (_tool == 4) OnCalcChanged(this, null!); });
        // Whatever image is already in the clipboard is not a new screenshot.
        try { if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } img) _shotHash = ImageHash(img); } catch { }
        ApplyV32Settings();
    }

    private void ApplyV32Settings()
    {
        if (!_v32Ready) return;
        HomeMixerButton.Visibility = _settings.ShowAppMixer ? Visibility.Visible : Visibility.Collapsed;
        if ((_tool == 3 && !_settings.ShowAppMixer) || (_tool == 4 && !_settings.ShowCalculator) || (_tool == 5 && !_settings.ShowCleaner)) ShowTool(0);
        else BuildToolButtons();
        if (!_settings.SmartScreenshotMenu && _shotShown) HideShotMenu();
        BuildV32SettingsButtons();
        ShotOcrButton.Content = "OCR";
        ShotTranslateButton.Content = global::DynamicIsland.Core.Loc.T("S_Translate_2be17aa181");
        ShotShelfButton.Content = global::DynamicIsland.Core.Loc.T("S_ToShelf_65074903f4");
        CalcCopyButton.Content = global::DynamicIsland.Core.Loc.T("Copy");
        HomeMixerButton.Content = global::DynamicIsland.Core.Loc.T("S_Mixer_7f45fc57bb");
        MixerEmpty.Text = global::DynamicIsland.Core.Loc.T("S_NoApplicationIsPlaying_65769232e4");
    }

    private void BuildV32SettingsButtons()
    {
        CalcCurrencyButtons.Children.Clear();
        foreach (var c in new[] { "EUR", "USD", "RUB" })
        {
            var code = c;
            CalcCurrencyButtons.Children.Add(Choice(code, _settings.CalculatorCurrency == code, () => { _settings.CalculatorCurrency = code; BuildV32SettingsButtons(); }));
        }
        ShotDurationButtons.Children.Clear();
        foreach (var sec in new[] { 4, 6, 10 })
        {
            var s = sec;
            ShotDurationButtons.Children.Add(Choice(s + global::DynamicIsland.Core.Loc.T("S_S_06d1d860e2"), _settings.ScreenshotMenuSeconds == s, () => { _settings.ScreenshotMenuSeconds = s; BuildV32SettingsButtons(); }));
        }
    }

    // ---------- tools: mixer and calculator ----------

    private void OnToolsShown()
    {
        if (_tool == 5 && Tabs.SelectedItem == ToolsTab) _ = ScanCleanerAsync();
        if (_tool == 3) { _mixerSignature = ""; RefreshMixer(); _mixerTimer.Start(); }
        else _mixerTimer.Stop();
        if (_tool == 4)
        {
            CalcEngine.EnsureRates();
            Dispatcher.BeginInvoke(() => { CalcBox.Focus(); Keyboard.Focus(CalcBox); }, DispatcherPriority.Input);
        }
    }

    private void OnHomeMixer(object sender, RoutedEventArgs e)
    {
        Tabs.SelectedItem = ToolsTab;
        ShowTool(3);
    }

    private void RefreshMixer()
    {
        if (_tool != 3 || !_expanded || _mixerSliding) return;
        var sessions = AudioSessions.List();
        var signature = string.Join("|", sessions.Select(s => $"{s.Key}:{Math.Round(s.Volume * 100)}:{s.Muted}"));
        if (signature == _mixerSignature) return;
        _mixerSignature = signature;
        MixerList.Children.Clear();
        MixerEmpty.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in sessions)
        {
            var key = s.Key;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var mute = new Button { Content = s.Muted ? "🔇" : "🔊", Width = 34, Padding = new Thickness(0, 3, 0, 3), Margin = new Thickness(0, 0, 8, 0),
                ToolTip = s.Muted ? global::DynamicIsland.Core.Loc.T("S_Unmute_7044c31040") : global::DynamicIsland.Core.Loc.T("S_Mute_0f0973483d") };
            bool muted = s.Muted;
            mute.Click += (_, _) => { AudioSessions.SetMute(key, !muted); _mixerSignature = ""; RefreshMixer(); };
            DockPanel.SetDock(mute, Dock.Left);
            row.Children.Add(mute);
            var pct = new TextBlock { Text = Math.Round(s.Volume * 100) + "%", Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            DockPanel.SetDock(pct, Dock.Right);
            row.Children.Add(pct);
            var name = new TextBlock { Text = s.Name, Width = 130, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold };
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);
            var slider = new Slider { Minimum = 0, Maximum = 100, Value = Math.Round(s.Volume * 100), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0), IsMoveToPointEnabled = true };
            slider.ValueChanged += (_, e) =>
            {
                pct.Text = Math.Round(e.NewValue) + "%";
                AudioSessions.SetVolume(key, (float)(e.NewValue / 100));
            };
            slider.PreviewMouseLeftButtonDown += (_, _) => _mixerSliding = true;
            slider.PreviewMouseLeftButtonUp += (_, _) => { _mixerSliding = false; _mixerSignature = ""; };
            row.Children.Add(slider);
            var card = new Border { Child = row, Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(12) };
            card.SetResourceReference(Border.BackgroundProperty, "CardBrush");
            MixerList.Children.Add(card);
        }
    }

    private void OnCalcChanged(object sender, TextChangedEventArgs? e)
    {
        var r = CalcEngine.Evaluate(CalcBox.Text, _settings.CalculatorCurrency);
        CalcResult.Text = r.Text;
        CalcDetail.Text = r.Ok ? (r.Detail.Length > 0 ? r.Detail : CalcEngine.RatesInfo.Length > 0 && r.Detail.Length > 0 ? CalcEngine.RatesInfo : "") : "";
        if (r.Ok && r.Detail.Length > 0 && r.Detail.Contains('=')) CalcDetail.Text = r.Detail + (CalcEngine.RatesInfo.Length > 0 ? "  ·  " + CalcEngine.RatesInfo : "");
        _calcLast = r.Ok ? r.Text : "";
    }

    private void RememberCalc()
    {
        var input = CalcBox.Text.Trim();
        if (_calcLast.Length == 0 || input.Length == 0) return;
        _calcHistory.RemoveAll(h => h.Input == input);
        _calcHistory.Insert(0, (input, _calcLast));
        while (_calcHistory.Count > 5) _calcHistory.RemoveAt(_calcHistory.Count - 1);
        CalcHistory.Children.Clear();
        foreach (var (inp, res) in _calcHistory)
        {
            var b = new Button { Content = $"{inp}  =  {res}", HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(10, 4, 10, 4) };
            var text = inp;
            b.Click += (_, _) => { CalcBox.Text = text; CalcBox.CaretIndex = text.Length; };
            CalcHistory.Children.Add(b);
        }
    }

    private void OnCalcKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { RememberCalc(); e.Handled = true; }
        else if (e.Key == Key.Escape && CalcBox.Text.Length > 0) { CalcBox.Clear(); e.Handled = true; }
    }

    private void OnCalcCopy(object sender, RoutedEventArgs e)
    {
        if (_calcLast.Length == 0) return;
        RememberCalc();
        if (CopyText(_calcLast)) { CalcCopyButton.Content = global::DynamicIsland.Core.Loc.T("Copied"); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) }; t.Tick += (_, _) => { t.Stop(); CalcCopyButton.Content = global::DynamicIsland.Core.Loc.T("Copy"); }; t.Start(); }
    }

    // ---------- smart screenshot menu ----------

    private void CheckScreenshot()
    {
        if (!_settings.SmartScreenshotMenu) return;
        try
        {
            if (!Clipboard.ContainsImage()) return;
            if (Clipboard.GetImage() is not { } image) return;
            long hash = ImageHash(image);
            if (hash == _shotHash) return;
            _shotHash = hash;
            if (DateTime.UtcNow < _ownCopyUntil) return;
            if (image.CanFreeze) image.Freeze();
            _shotImage = image;
            ShowShotMenu();
        }
        catch { }
    }

    private static long ImageHash(BitmapSource source)
    {
        var bgra = source.Format == PixelFormats.Bgra32 || source.Format == PixelFormats.Pbgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        int stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        long hash = 1469598103934665603L;
        void Mix(int v) { hash ^= v; hash *= 1099511628211L; }
        Mix(w); Mix(h);
        // Sample a grid of pixels: fast even for full-screen shots.
        for (int gy = 0; gy < 24; gy++)
            for (int gx = 0; gx < 24; gx++)
            {
                int x = Math.Min(w - 1, gx * w / 24), y = Math.Min(h - 1, gy * h / 24);
                int i = y * stride + x * 4;
                Mix(px[i]); Mix(px[i + 1]); Mix(px[i + 2]);
            }
        return hash;
    }

    private void ShowShotMenu()
    {
        if (_shotImage is null) return;
        if (_expanded) Collapse();
        _toast = false;
        _toastTimer.Stop();
        var thumb = new TransformedBitmap(_shotImage, new ScaleTransform(Math.Min(1, 92.0 / Math.Max(1, _shotImage.PixelWidth)), Math.Min(1, 56.0 / Math.Max(1, _shotImage.PixelHeight))));
        ShotThumb.Source = _shotImage.PixelWidth > 92 || _shotImage.PixelHeight > 56 ? thumb : _shotImage;
        _shotShown = true;
        _shotHover = false;
        _shotShownAt = DateTime.UtcNow;
        _shotWasDown = MouseButtonsDown();
        ShotHud.Visibility = Visibility.Visible;
        _shotTimer.Stop();
        _shotTimer.Interval = TimeSpan.FromSeconds(_settings.ScreenshotMenuSeconds);
        _shotTimer.Start();
        _shotWatch.Start();
        UpdateCompact();
    }

    private void HideShotMenu()
    {
        if (!_shotShown) return;
        _shotShown = false;
        _shotTimer.Stop();
        _shotWatch.Stop();
        ShotHud.Visibility = Visibility.Collapsed;
        UpdateCompact();
    }


    private static bool MouseButtonsDown() => (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0;

    private void WatchShotClicks()
    {
        if (!_shotShown) { _shotWatch.Stop(); return; }
        bool down = MouseButtonsDown();
        // A click that starts outside the island dismisses the menu.
        if (down && !_shotWasDown && !CursorOverPill() && (DateTime.UtcNow - _shotShownAt).TotalMilliseconds > 400) HideShotMenu();
        _shotWasDown = down;
    }

    private void OnShotEnter(object sender, MouseEventArgs e)
    {
        _shotHover = true;
        _shotTimer.Stop();
    }

    private void OnShotLeave(object sender, MouseEventArgs e)
    {
        _shotHover = false;
        if (!_shotShown) return;
        _shotTimer.Stop();
        _shotTimer.Interval = TimeSpan.FromSeconds(_settings.ScreenshotMenuSeconds);
        _shotTimer.Start();
    }

    private void OnShotClose(object sender, RoutedEventArgs e) => HideShotMenu();

    private byte[]? ShotPixels(out int w, out int h)
    {
        w = h = 0;
        if (_shotImage is null) return null;
        var bgra = _shotImage.Format == PixelFormats.Bgra32 ? _shotImage : new FormatConvertedBitmap(_shotImage, PixelFormats.Bgra32, null, 0);
        w = bgra.PixelWidth; h = bgra.PixelHeight;
        var px = new byte[w * 4 * h];
        bgra.CopyPixels(px, w * 4, 0);
        return px;
    }

    private async void OnShotOcr(object sender, RoutedEventArgs e) => await ShotRecognize(false);

    private async void OnShotTranslate(object sender, RoutedEventArgs e) => await ShotRecognize(true);

    private async Task ShotRecognize(bool translate)
    {
        var px = ShotPixels(out int w, out int h);
        HideShotMenu();
        if (px is null) return;
        var (result, text) = await ScreenOcr.RecognizePixelsAsync(px, w, h, _settings.Language);
        if (result != ScreenOcr.Outcome.Ok)
        {
            Toast("Scan", result == ScreenOcr.Outcome.NoLanguage ? global::DynamicIsland.Core.Loc.T("S_NoOCRLanguageInstalled_96f99bcd4d") : global::DynamicIsland.Core.Loc.T("S_NoTextFound_d36e64a5fe"), duration: 2.5, priority: 3);
            return;
        }
        if (translate)
        {
            var translated = await Translator.TranslateAsync(text);
            if (translated is null) { Toast("Globe", Loc.T("TranslateFail"), duration: 3, priority: 3); return; }
            text = translated;
        }
        if (CopyText(text))
        {
            var line = text.Replace("\r", " ").Replace("\n", " ");
            if (line.Length > 60) line = line[..60] + "…";
            Toast(translate ? "Globe" : "Scan", (translate ? global::DynamicIsland.Core.Loc.T("S_TranslationCopied_2ec1113531") : global::DynamicIsland.Core.Loc.T("S_TextCopied_72502d54f5")) + line, duration: 4, priority: 3);
        }
    }

    private void OnShotShelf(object sender, RoutedEventArgs e)
    {
        var image = _shotImage;
        HideShotMenu();
        if (image is null) return;
        try
        {
            var dir = Path.Combine(Storage.Dir, "screenshots");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, $"shot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(path)) encoder.Save(fs);
            if (!_vm.Shelf.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
                _vm.Shelf.Insert(0, new ShelfItem { Path = path, Icon = FileIcons.Get(path) });
            while (_vm.Shelf.Count > MaxShelf) _vm.Shelf.RemoveAt(_vm.Shelf.Count - 1);
            SaveShelf();
            Toast("Check", global::DynamicIsland.Core.Loc.T("S_SavedToShelf_717231db95"), duration: 2.2, priority: 3);
        }
        catch (Exception ex) { Storage.Log(ex); }
    }
}
