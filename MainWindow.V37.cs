using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using DynamicIsland.Core;
using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>
/// v3.7.0: Startup Manager, Weather Forecast & Rain Warning, Island Search,
/// Cover-Based Colour, Custom Hotkeys, Settings Export/Import, and Economy Mode.
/// </summary>
public partial class MainWindow
{
    private readonly IslandSearch _search = new();
    private readonly EconomyMode _economy = new();
    private readonly DispatcherTimer _searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(130) };

    private CancellationTokenSource? _searchCts;
    private WeatherForecast? _forecast;
    private string _lastRainEventKey = "";
    private bool _taskStartupMode;
    private List<StartupEntry> _startupEntries = new();
    private string? _recordingHotkeyAction;
    private ImageSource? _lastCoverArt;
    private int _ecoTicks;

    public sealed class StartupRowVm
    {
        public StartupEntry Entry { get; init; } = null!;
        public string DisplayName => Entry.DisplayName;
        public string SubText => string.IsNullOrEmpty(Entry.Publisher) ? Entry.RegistryName : Entry.Publisher;
        public string ScopeLabel => Entry.ScopeLabel;
        public ImageSource? Icon => Entry.Icon;
        public bool Enabled => Entry.Enabled;
        public bool CanToggle => !Entry.NeedsAdmin;
        public Visibility AdminVisibility => Entry.NeedsAdmin ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SystemVisibility => Entry.IsSystemOrSecurity ? Visibility.Visible : Visibility.Collapsed;
        public string AdminBadge => global::DynamicIsland.Core.Loc.T("S_Admin_4e7afebcfb");
        public string SystemBadge => global::DynamicIsland.Core.Loc.T("S_WindowsSecurity_365d144cc7");
        public string ToggleTip => Entry.NeedsAdmin
            ? (global::DynamicIsland.Core.Loc.T("S_RequiresAdministratorRightsTo_67d04ee6d0"))
            : (global::DynamicIsland.Core.Loc.T("S_EnableOrDisableAt_5dba63966d"));
    }

    private void InitV37()
    {
        _searchDebounce.Tick += async (_, _) => { _searchDebounce.Stop(); await RunSearchAsync(); };
        ApplyV37Settings();
            ApplyV38ASettings();
        BuildEconomyButtons();
        BuildHotkeysUi();
    }

    private void ApplyV37Settings()
    {
        SearchButton.Visibility = _settings.SearchEnabled ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.SearchEnabled && SearchOverlay.Visibility == Visibility.Visible) CloseSearch();
        TaskModeStartup.Visibility = _settings.ShowStartupManager ? Visibility.Visible : Visibility.Collapsed;
        if (!_settings.ShowStartupManager && _taskStartupMode)
        {
            _taskStartupMode = false;
            StartupPanel.Visibility = Visibility.Collapsed;
            TaskHeader.Visibility = Visibility.Visible;
        }
        if (!_settings.CoverAccent)
        {
            _lastCoverArt = null;
            Theme.SetCoverAccent(null, _settings, animate: true);
        }
        else
        {
            UpdateCoverAccent(_now?.Art, _vm.Playing);
        }
        BuildEconomyButtons();
        BuildHotkeysUi();
        UpdateStartupLabels();
    }

    // ---------- 1) Startup Manager inside TasksTab ----------

    private void UpdateStartupLabels()
    {
        bool en = Loc.Language == "en";
        string lbl = global::DynamicIsland.Core.Loc.T("StartupTab");
        TaskModeStartup.Content = _startupEntries.Count > 0 ? $"{lbl} ({_startupEntries.Count})" : lbl;
        TaskModeStartup.Tag = _taskStartupMode ? "on" : null;
    }

    private async Task ShowStartupManagerAsync()
    {
        _taskStartupMode = true;
        TaskModeApps.Tag = null;
        TaskModeAll.Tag = null;
        TaskModeStartup.Tag = "on";
        TaskHeader.Visibility = Visibility.Collapsed;
        TaskInspectCard.Visibility = Visibility.Collapsed;
        StartupPanel.Visibility = Visibility.Visible;
        TaskHintFooter.Visibility = Visibility.Collapsed;
        TaskHintFooter.Text = global::DynamicIsland.Core.Loc.T("S_EnableOrDisablePrograms_6ad4f6c344");
        StartupStatusText.Text = global::DynamicIsland.Core.Loc.T("S_LoadingStartupItems_ec5970e7b9");
        try
        {
            var items = await Task.Run(StartupManager.ReadAll);
            _startupEntries = items;
            StartupList.ItemsSource = items.Select(e => new StartupRowVm { Entry = e }).ToList();
            UpdateStartupLabels();
            int adminCount = items.Count(i => i.NeedsAdmin);
            StartupStatusText.Text = (global::DynamicIsland.Core.Loc.F("S_ItemsReversibleViaWindows_a97462bce1", items.Count)) + (adminCount > 0 ? (global::DynamicIsland.Core.Loc.F("S_NeedAdmin_4aab0c1f17", adminCount)) : "");
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            StartupStatusText.Text = global::DynamicIsland.Core.Loc.T("S_CouldNotReadStartup_086a864f2e");
        }
    }

    private void OnStartupToggle(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox cb || cb.Tag is not StartupRowVm row) return;
        bool want = cb.IsChecked == true;
        if (!StartupManager.SetEnabled(row.Entry, want, out var err))
        {
            cb.IsChecked = row.Entry.Enabled;
            StartupStatusText.Text = err ?? "";
            return;
        }
        var startupState = want ? (global::DynamicIsland.Core.Loc.T("S_Enabled_3ea3f9802a")) : (global::DynamicIsland.Core.Loc.T("S_Disabled_07596f183f"));
        StartupStatusText.Text = global::DynamicIsland.Core.Loc.F("S_AtStartup_6d77b9e2c5", row.DisplayName, startupState);
    }

    // ---------- 2) Weather Forecast (hourly today + tomorrow + rain warning) ----------

    private void HandleWeatherForecast(WeatherForecast? f)
    {
        _forecast = f;
        if (f is null)
        {
            RenderForecastOverlay(null!);
            UpdateWeatherParticlesState();
            return;
        }
        RenderForecastOverlay(f);
        UpdateWeatherParticlesState();

        if (_settings.RainWarning && f.UpcomingRain is { } rain && rain.EventKey != _lastRainEventKey)
        {
            _lastRainEventKey = rain.EventKey;
            if (!HudActive && !_settings.DoNotDisturb)
            {
                bool en = Loc.Language == "en";
                string desc = Weather.Describe(rain.Code, en);
                string msg = global::DynamicIsland.Core.Loc.F("S_RainAround_716dc2965b", rain.At, rain.RainProb);
                Toast("Info", msg, duration: 4.0, priority: 2, color: Color.FromRgb(0x38, 0xBD, 0xF8));
            }
        }
    }

    private static string FormatTemp(double value)
    {
        var deg = Math.Round(value);
        if (deg == 0) deg = 0; // drop the sign of negative zero
        if (Math.Abs(deg) < 0.5) return "0°";
        return (deg > 0 ? "+" : "") + deg.ToString("0", Loc.Culture) + "°";
    }

    private void RenderForecastOverlay(WeatherForecast? f)
    {
        WeatherCityPrompt.Visibility = string.IsNullOrWhiteSpace(_settings.WeatherCity) ? Visibility.Visible : Visibility.Collapsed;
        bool en = Loc.Language == "en";
        if (f is null)
        {
            WeatherNowGlyph.Text = "☁";
            WeatherNowTemp.Text = "—";
            WeatherNowCity.Text = "";
            WeatherNowDesc.Text = "";
            WeatherEmptyText.Text = global::DynamicIsland.Core.Loc.T("S_ForecastIsNotAvailable_a04280f065");
            WeatherEmptyText.Visibility = string.IsNullOrWhiteSpace(_settings.WeatherCity) ? Visibility.Collapsed : Visibility.Visible;
            ForecastHourlyRow.Children.Clear();
            ForecastTomorrowCard.Visibility = Visibility.Collapsed;
            return;
        }
        WeatherEmptyText.Visibility = Visibility.Collapsed;
        WeatherNowGlyph.Text = Weather.Glyph(f.Now.Code);
        WeatherNowTemp.Text = FormatTemp(f.Now.Temperature);
        WeatherNowCity.Text = f.Now.City;
        WeatherNowDesc.Text = Weather.Describe(f.Now.Code, en);
        ForecastHourlyRow.Children.Clear();
        foreach (var h in f.HourlyToday)
        {
            var card = new Border
            {
                Background = Frozen(Color.FromRgb(0x16, 0x1A, 0x26)),
                BorderBrush = Frozen(Color.FromRgb(0x28, 0x30, 0x46)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Padding = new Thickness(4, 7, 4, 7),
                Margin = new Thickness(0, 0, 6, 0),
                Width = 66,
            };
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = h.Time.ToString(global::DynamicIsland.Core.Loc.T("S_HHMm_9668f5afb0")), FontSize = 10.5, Foreground = Frozen(Color.FromRgb(0x9A, 0xA4, 0xBA)), HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = Weather.Glyph(h.Code), FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) });
            sp.Children.Add(new TextBlock { Text = FormatTemp(h.Temperature), FontFamily = new FontFamily(DynamicIsland.Core.Theme.WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Mono, pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Consolas, Arial")), FontSize = 12.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = h.RainProb + "%", FontSize = 10, Foreground = Frozen(Color.FromRgb(0x38, 0xBD, 0xF8)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) });
            card.Child = sp;
            ForecastHourlyRow.Children.Add(card);
        }

        if (f.Tomorrow is { } tom)
        {
            ForecastTomorrowCard.Visibility = Visibility.Visible;
            ForecastTomorrowTemps.Text = $"{FormatTemp(tom.TempMin)} … {FormatTemp(tom.TempMax)}";
            ForecastTomorrowTitle.Text = $"{Loc.T("Tomorrow")} {Weather.Glyph(tom.Code)}";
            string rainTxt = global::DynamicIsland.Core.Loc.F("S_Text_9bb4092c99", (global::DynamicIsland.Core.Loc.T("S_Rain_fbec17cb2f")), tom.RainProbMax);
            ForecastTomorrowDesc.Text = Weather.Describe(tom.Code, en) + rainTxt;
        }
        else
        {
            ForecastTomorrowCard.Visibility = Visibility.Collapsed;
        }
    }

    private void OnWeatherForecastToggle(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        RenderForecastOverlay(_forecast);
        Tabs.SelectedItem = WeatherTab;
        if (!_expanded) Expand();
    }

    private void OnWeatherHourlyWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroll) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // ---------- 3) Island Quick Search ----------

    private void OpenSearch()
    {
        if (!_settings.SearchEnabled) return;
        if (!_expanded) { SetUserHidden(false); Expand(); }
        Activate();
        SearchOverlay.Visibility = Visibility.Visible;
        SearchInput.Text = "";
        SearchResultsList.ItemsSource = null;
        SearchStatusLine.Text = global::DynamicIsland.Core.Loc.T("S_TypeToSearchApps_1d82d497b4");
        AnimateModeSwitch(SearchOverlay);
        Dispatcher.BeginInvoke(() => { SearchInput.Focus(); Keyboard.Focus(SearchInput); }, DispatcherPriority.Input);
    }

    private void CloseSearch()
    {
        _searchCts?.Cancel();
        SearchOverlay.Visibility = Visibility.Collapsed;
    }

    private void OnSearchOpen(object sender, RoutedEventArgs e)
    {
        if (SearchOverlay.Visibility == Visibility.Visible) CloseSearch();
        else OpenSearch();
    }

    private void OnSearchClose(object sender, RoutedEventArgs e) => CloseSearch();

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e)
    {
        SearchPlaceholder.Visibility = SearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        var q = SearchInput.Text.Trim();
        if (q.Length == 0)
        {
            SearchResultsList.ItemsSource = null;
            SearchStatusLine.Text = global::DynamicIsland.Core.Loc.T("S_TypeToSearchApps_1d82d497b4");
            return;
        }
        var cts = _searchCts = new CancellationTokenSource();
        SearchStatusLine.Text = global::DynamicIsland.Core.Loc.T("S_Searching_1a6a5ba8c2");
        try
        {
            var items = await _search.SearchAsync(q, cts.Token);
            if (cts.IsCancellationRequested) return;
            foreach (var it in items)
            {
                if (it.Kind != SearchKind.StoreApp && File.Exists(it.Target))
                    it.Icon = IconFor(it.Target);
            }
            SearchResultsList.ItemsSource = items;
            if (items.Count > 0) SearchResultsList.SelectedIndex = 0;
            SearchStatusLine.Text = items.Count == 0
                ? (global::DynamicIsland.Core.Loc.T("S_NoResults_b993b0c537"))
                : (global::DynamicIsland.Core.Loc.F("S_ResultsNavigateEnterTo_e2c925e221", items.Count));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Storage.Log(ex); }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; CloseSearch(); return; }
        if (e.Key == Key.Down && SearchResultsList.Items.Count > 0)
        {
            e.Handled = true;
            SearchResultsList.SelectedIndex = Math.Min(SearchResultsList.Items.Count - 1, SearchResultsList.SelectedIndex + 1);
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
        }
        else if (e.Key == Key.Up && SearchResultsList.Items.Count > 0)
        {
            e.Handled = true;
            SearchResultsList.SelectedIndex = Math.Max(0, SearchResultsList.SelectedIndex - 1);
            SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem);
        }
        else if (e.Key == Key.Enter && SearchResultsList.SelectedItem is SearchResultItem chosen)
        {
            e.Handled = true;
            ActivateSearchResult(chosen);
        }
    }

    private void OnSearchItemActivate(object sender, MouseButtonEventArgs e)
    {
        if (SearchResultsList.SelectedItem is SearchResultItem chosen)
            ActivateSearchResult(chosen);
    }

    private void ActivateSearchResult(SearchResultItem item)
    {
        if (IslandSearch.OpenResult(item))
        {
            CloseSearch();
            Collapse();
        }
    }

    // ---------- 4) Cover-Based Colour ----------

    private void UpdateCoverAccent(ImageSource? art, bool playing)
    {
        if (!_settings.CoverAccent || !playing || art is null)
        {
            _lastCoverArt = null;
            Theme.SetCoverAccent(null, _settings, animate: true);
            return;
        }
        if (ReferenceEquals(art, _lastCoverArt)) return;
        _lastCoverArt = art;
        var extracted = CoverColor.Extract(art);
        Theme.SetCoverAccent(extracted, _settings, animate: true);
    }

    // ---------- 5) Custom Hotkeys (Ctrl+Alt+Z reserved for VPN) ----------

    private (string Id, string LabelKey, Func<string> Get, Action<string> Set)[] HotkeyItems => new (string, string, Func<string>, Action<string>)[]
    {
        ("expand", "HkExpand", () => _settings.HotkeyExpand, v => _settings.HotkeyExpand = v),
        ("hide", "HkHide", () => _settings.HotkeyHide, v => _settings.HotkeyHide = v),
        ("translate", "HkTranslate", () => _settings.HotkeyTranslate, v => _settings.HotkeyTranslate = v),
        ("ocr", "HkOcr", () => _settings.HotkeyOcr, v => _settings.HotkeyOcr = v),
        ("search", "HkSearch", () => _settings.HotkeySearch, v => _settings.HotkeySearch = v),
    };

    private void BuildHotkeysUi()
    {
        if (HotkeysRows is null) return;
        HotkeysRows.Children.Clear();
        bool en = Loc.Language == "en";
        foreach (var item in HotkeyItems)
        {
            var id = item.Id;
            bool rec = _recordingHotkeyAction == id;
            var current = item.Get();
            var row = new DockPanel { Margin = new Thickness(2, 3, 2, 3) };

            var clearBtn = new Button
            {
                Content = "✕",
                Width = 26,
                Height = 26,
                MinHeight = 26,
                Padding = new Thickness(0),
                FontSize = 11,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = global::DynamicIsland.Core.Loc.T("S_ClearHotkey_04c39a5552"),
            };
            clearBtn.Click += (_, _) =>
            {
                _recordingHotkeyAction = null;
                item.Set("");
                ReRegisterHotkeys();
                BuildHotkeysUi();
            };
            DockPanel.SetDock(clearBtn, Dock.Right);
            row.Children.Add(clearBtn);

            var recBtn = new Button
            {
                Content = rec ? Loc.T("HkPress") : (string.IsNullOrEmpty(current) ? (global::DynamicIsland.Core.Loc.T("S_NotSet_93039e609d")) : current),
                MinWidth = 118,
                MinHeight = 28,
                Padding = new Thickness(10, 4, 10, 4),
                FontFamily = new FontFamily(DynamicIsland.Core.Theme.WithCjk("pack://application:,,,/Capsule;component/Fonts/#Liberation Mono, pack://application:,,,/Capsule;component/Fonts/#Liberation Sans, pack://application:,,,/Capsule;component/Fonts/#DejaVu Sans, Consolas, Arial")),
                FontSize = 11.5,
                Style = (Style)FindResource(rec ? "PrimaryButton" : typeof(Button)),
            };
            recBtn.Click += (_, _) =>
            {
                _recordingHotkeyAction = rec ? null : id;
                HotkeyMessage.Visibility = Visibility.Collapsed;
                BuildHotkeysUi();
            };
            DockPanel.SetDock(recBtn, Dock.Right);
            row.Children.Add(recBtn);

            row.Children.Add(new TextBlock
            {
                Text = Loc.T(item.LabelKey),
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 12,
                Foreground = Frozen(Color.FromRgb(0xE2, 0xE8, 0xF0)),
            });
            HotkeysRows.Children.Add(row);
        }
    }

    private bool HandleHotkeyRecordKey(KeyEventArgs e)
    {
        if (_recordingHotkeyAction is null) return false;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _recordingHotkeyAction = null;
            HotkeyMessage.Visibility = Visibility.Collapsed;
            BuildHotkeysUi();
            return true;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return true;

        uint mods = 0;
        var km = Keyboard.Modifiers;
        if ((km & ModifierKeys.Control) != 0) mods |= HotkeyBinding.MOD_CONTROL;
        if ((km & ModifierKeys.Alt) != 0) mods |= HotkeyBinding.MOD_ALT;
        if ((km & ModifierKeys.Shift) != 0) mods |= HotkeyBinding.MOD_SHIFT;
        if ((km & ModifierKeys.Windows) != 0) mods |= HotkeyBinding.MOD_WIN;

        if (mods == 0)
        {
            ShowHotkeyError(global::DynamicIsland.Core.Loc.T("S_UseCtrlAltShift_d4d13477ea"));
            return true;
        }

        var binding = new HotkeyBinding(mods, key);
        string formatted = binding.Format();
        var targetId = _recordingHotkeyAction;
        foreach (var other in HotkeyItems)
        {
            if (other.Id != targetId && other.Get().Equals(formatted, StringComparison.OrdinalIgnoreCase))
            {
                ShowHotkeyError(Loc.T("HkConflict") + $" ({Loc.T(other.LabelKey)})");
                _recordingHotkeyAction = null;
                BuildHotkeysUi();
                return true;
            }
        }

        var target = HotkeyItems.First(h => h.Id == targetId);
        string previous = target.Get();
        target.Set(formatted);
        _recordingHotkeyAction = null;
        if (!ReRegisterHotkeys(out var busyId) && busyId == targetId)
        {
            target.Set(previous);
            ReRegisterHotkeys();
            ShowHotkeyError(Loc.T("HkOsBusy"));
        }
        else
        {
            HotkeyMessage.Visibility = Visibility.Collapsed;
        }
        BuildHotkeysUi();
        return true;
    }

    private void ShowHotkeyError(string msg)
    {
        HotkeyMessage.Text = msg;
        HotkeyMessage.Visibility = Visibility.Visible;
    }

    private void OnHotkeysReset(object sender, RoutedEventArgs e)
    {
        _recordingHotkeyAction = null;
        _settings.HotkeyExpand = HotkeyDefaults.Expand;
        _settings.HotkeyHide = HotkeyDefaults.Hide;
        _settings.HotkeyTranslate = HotkeyDefaults.Translate;
        _settings.HotkeyOcr = HotkeyDefaults.Ocr;
        _settings.HotkeySearch = HotkeyDefaults.Search;
        HotkeyMessage.Visibility = Visibility.Collapsed;
        ReRegisterHotkeys();
        BuildHotkeysUi();
    }

    private bool ReRegisterHotkeys() => ReRegisterHotkeys(out _);

    private bool ReRegisterHotkeys(out string? failedActionId)
    {
        failedActionId = null;
        if (_hwnd == IntPtr.Zero) return true;
        for (int id = 1; id <= 5; id++)
            try { Native.UnregisterHotKey(_hwnd, id); } catch { }

        bool allOk = true;
        string? firstFail = null;
        bool TryReg(int id, string actionId, string text, string? fallback = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return true;
            if (!HotkeyBinding.TryParse(text, out var b) || b.IsEmpty) return false;
            bool ok = Native.RegisterHotKey(_hwnd, id, b.Modifiers | HotkeyBinding.MOD_NOREPEAT, b.VirtualKey);
            if (!ok && fallback is not null && HotkeyBinding.TryParse(fallback, out var fb) && !fb.IsEmpty)
                ok = Native.RegisterHotKey(_hwnd, id, fb.Modifiers | HotkeyBinding.MOD_NOREPEAT, fb.VirtualKey);
            if (!ok && firstFail is null) firstFail = actionId;
            return ok;
        }

        allOk &= TryReg(1, "expand", _settings.HotkeyExpand);
        allOk &= TryReg(2, "hide", _settings.HotkeyHide);
        string? trFallback = _settings.HotkeyTranslate.Equals(HotkeyDefaults.Translate, StringComparison.OrdinalIgnoreCase) ? "Ctrl+Alt+Y" : null;
        allOk &= TryReg(3, "translate", _settings.HotkeyTranslate, trFallback);
        allOk &= TryReg(4, "ocr", _settings.HotkeyOcr);
        allOk &= TryReg(5, "search", _settings.HotkeySearch);
        failedActionId = firstFail;
        if (!allOk) _vm.Status = Loc.T("HotkeyBusy");
        return allOk;
    }

    // ---------- 6) Privacy-Safe Settings Export / Import ----------

    private void OnExportSettings(object sender, RoutedEventArgs e)
    {
        bool en = Loc.Language == "en";
        var dlg = new SaveFileDialog
        {
            Title = global::DynamicIsland.Core.Loc.T("S_ExportCapsuleSettings_821d9a7b0c"),
            Filter = "JSON (*.json)|*.json",
            FileName = "Capsule-settings.json",
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            SettingsTransfer.ExportToFile(_settings, dlg.FileName);
            TransferStatusText.Text = global::DynamicIsland.Core.Loc.T("S_ExportedPrivateFieldsExcluded_4f1d5bcf0e");
            TransferStatusText.Foreground = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            TransferStatusText.Text = global::DynamicIsland.Core.Loc.T("S_ExportFailed_d6c17e9bd7");
            TransferStatusText.Foreground = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
        }
    }

    private void OnImportSettings(object sender, RoutedEventArgs e)
    {
        bool en = Loc.Language == "en";
        var dlg = new OpenFileDialog
        {
            Title = global::DynamicIsland.Core.Loc.T("S_ImportCapsuleSettings_8dde06a23f"),
            Filter = "JSON (*.json)|*.json",
        };
        if (dlg.ShowDialog() != true) return;
        if (SettingsTransfer.ImportFromFile(dlg.FileName, _settings, out var msg))
        {
            TransferStatusText.Text = msg;
            TransferStatusText.Foreground = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
            Loc.Apply(_settings.Language);
            Theme.Apply(_settings);
            BuildSettingsButtons();
            BuildSettingsNav();
            ReRegisterHotkeys();
            ApplyLive();
            ApplyV32Settings();
            ApplyBambuSettings();
            ApplyHealthSettings();
            ApplyTasksSettings();
            ApplyV35Settings();
            ApplyV36Settings();
            ApplyV37Settings();
        }
        else
        {
            TransferStatusText.Text = msg;
            TransferStatusText.Foreground = Frozen(Color.FromRgb(0xFF, 0x45, 0x3A));
        }
    }

    // ---------- 7) Economy Mode (Off / Auto / Always with hysteresis) ----------

    private bool EconomyActive => _economy.IsActive;

    private void BuildEconomyButtons()
    {
        if (EconomyButtons is null) return;
        EconomyButtons.Children.Clear();
        foreach (var (id, key) in new[] { ("off", "EcoOff"), ("auto", "EcoAuto"), ("always", "EcoAlways") })
        {
            var mode = id;
            EconomyButtons.Children.Add(Choice(Loc.T(key), _settings.EconomyMode == mode, () =>
            {
                _settings.EconomyMode = mode;
                _economy.Update(_settings.EconomyMode, _cpu, _gpu?.Utilization);
                ApplyEconomyIntervals();
                BuildEconomyButtons();
            }));
        }
        UpdateEconomyStatusLabel();
    }

    private void TickEconomy()
    {
        _ecoTicks++;
        if (_economy.Update(_settings.EconomyMode, _cpu, _gpu?.Utilization))
        {
            ApplyEconomyIntervals();
            UpdateEconomyStatusLabel();
        }
    }

    private void ApplyEconomyIntervals()
    {
        bool eco = EconomyActive;
        _taskTimer.Interval = TimeSpan.FromMilliseconds(eco ? 3000 : 1500);
        UpdateLiveBackgroundState();
        UpdateWeatherParticlesState();
        _devices.Interval = TimeSpan.FromSeconds(eco ? 90 : 60);
    }

    private void UpdateEconomyStatusLabel()
    {
        if (EconomyStatusText is null) return;
        bool en = Loc.Language == "en";
        EconomyStatusText.Text = EconomyActive
            ? (global::DynamicIsland.Core.Loc.T("S_ActiveReducedAnimationsSlower_45dfa9da78"))
            : (global::DynamicIsland.Core.Loc.T("S_OffWhenIdleAuto_5d07160887"));
    }
}
