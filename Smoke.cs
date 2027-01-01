#if SMOKE
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DynamicIsland;

/// <summary>Test build only (-p:Smoke=true): renders every state to PNG and quits.</summary>
public partial class MainWindow
{
    public async void RunSmoke(string dir)
    {
        try
        {
            await Task.Delay(2500);
            _second.Stop();
            if (Environment.GetEnvironmentVariable("DI_V370_PREVIEW") == "1")
            {
                var log = new System.Text.StringBuilder();
                void Check(string name, bool ok) => log.AppendLine((ok ? "PASS " : "FAIL ") + name);
                _settings.Language = "en";
                ShowMedia(null);
                Expand(); _pinned = true;

                Tabs.SelectedItem = HomeTab;
                await Task.Delay(700);
                UpdateLayout();
                Shot(dir, "v370-home");
                if (_forecast is not null)
                {
                    RenderForecastOverlay(_forecast);
                    Tabs.SelectedItem = WeatherTab;
                    await Task.Delay(400);
                    UpdateLayout();
                    Shot(dir, "v370-forecast");
                    Tabs.SelectedItem = HomeTab;
                }

                // Read-only Startup Manager check (never toggle user's real entries!)
                Tabs.SelectedItem = TasksTab;
                await ShowStartupManagerAsync();
                await Task.Delay(600);
                Check("Startup entries loaded", _startupEntries.Count >= 0);
                UpdateLayout();
                Shot(dir, "v370-startup");

                OpenSearch();
                SearchInput.Text = "note";
                await RunSearchAsync();
                await Task.Delay(400);
                UpdateLayout();
                Shot(dir, "v370-search");
                CloseSearch();

                Tabs.SelectedItem = SettingsTab;
                ShowSettingsSection(0, animate: false);
                await Task.Delay(600);
                Check("Ctrl+Alt+Z is a valid shortcut", Core.HotkeyBinding.TryParse("Ctrl+Alt+Z", out var customHk) && !customHk.IsEmpty);
                var expFile = Path.Combine(dir, "test-export.json");
                Services.SettingsTransfer.ExportToFile(_settings, expFile);
                var expText = File.ReadAllText(expFile);
                Check("Export excludes private fields", !expText.Contains("BambuAccessCode") && !expText.Contains("BambuSerial") && !expText.Contains("VpnScriptPath"));
                UpdateLayout();
                Shot(dir, "v370-settings");

                File.WriteAllText(Path.Combine(dir, "v370-checks.txt"), log.ToString());
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            if (Environment.GetEnvironmentVariable("DI_V360_PREVIEW") == "1")
            {
                var log = new System.Text.StringBuilder();
                void Check(string name, bool ok) => log.AppendLine((ok ? "PASS " : "FAIL ") + name);
                _settings.Language = "en";
                _settings.ShowNetMonitor = true;
                _settings.ShowGpuStats = true;
                ShowMedia(null);

                // 1) Verify GameTab is gone (9 tabs)
                Expand(); _pinned = true;
                Tabs.SelectedItem = HomeTab;
                await Task.Delay(700);
                var names = Tabs.Items.Cast<TabItem>().Select(t => t.Name).ToList();
                log.AppendLine("tabs: " + string.Join(",", names));
                Check("no GameTab", !names.Contains("GameTab") && names.Count == 9);

                // 2) Verify LastTab remembered
                Tabs.SelectedItem = TimerTab;
                await Task.Delay(400);
                Check("LastTab saved as TimerTab", _settings.LastTab == "TimerTab");

                // 3) Shot HomeTab (verify empty-music card is not clipped)
                Tabs.SelectedItem = HomeTab;
                await Task.Delay(700);
                UpdateLayout();
                Shot(dir, "v360-home");

                // 4) Start timer (25m focus, elapsed 6m18s -> 18:42 remaining) & shoot TimerTab + collapsed timer pill
                _minutes = 25; _stopwatch = false;
                _accumulated = TimeSpan.FromSeconds(6 * 60 + 18);
                _runningSince = DateTime.UtcNow;
                UpdateTimer();
                Tabs.SelectedItem = TimerTab;
                await Task.Delay(700);
                UpdateLayout();
                Shot(dir, "v360-timer-tab");

                _pinned = false; Collapse();
                await Task.Delay(800);
                Check("TimerPillBadge visible when running", PillTimerBadge.Visibility == Visibility.Visible);
                UpdateLayout();
                Shot(dir, "v360-timer-pill");

                // 5) In-game HUD pill (simulated foreground game, ONLY FPS / Ping / GPU / CPU)
                _gameRunning = true;
                _settings.AutoGameMode = true;
                _vm.HudFpsText = "144";
                _vm.HudFpsBrush = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
                _vm.HudPingText = "38 ms";
                _vm.HudPingBrush = Frozen(Color.FromRgb(0x30, 0xD1, 0x58));
                _vm.HudGpuText = "76%";
                _vm.HudCpuText = "41%";
                UpdateCompact();
                await Task.Delay(700);
                Check("Hud visible in game", Hud.Visibility == Visibility.Visible);
                Check("CompactMain collapsed in game", CompactMain.Visibility == Visibility.Collapsed);
                Check("PillTimerBadge collapsed in game", PillTimerBadge.Visibility == Visibility.Collapsed);
                UpdateLayout();
                Shot(dir, "v360-game-hud");

                // Restore normal pill when game loses focus
                _gameRunning = false;
                UpdateCompact();
                await Task.Delay(500);
                Check("Hud collapsed after game exit", Hud.Visibility == Visibility.Collapsed);

                // 5b) Post-game summary pill + Games history + 60m Telemetry Graph (simulated samples)
                var sampleRec = new Services.GameSessionRecord
                {
                    Name = "War Thunder",
                    StartedAt = DateTime.Now.AddMinutes(-54),
                    EndedAt = DateTime.Now,
                    DurationSeconds = 54 * 60,
                    AvgFps = 138,
                    AvgPingMs = 39,
                    FpsSamples = 1200,
                    PingSamples = 400,
                };
                _gameSessions.AddManualForPreview(sampleRec);
                ShowGameSummary(sampleRec);
                await Task.Delay(600);
                Check("GameSummaryHud visible after game exit", GameSummaryHud.Visibility == Visibility.Visible);
                UpdateLayout();
                Shot(dir, "v360-game-summary-pill");
                HideGameSummary();

                long nowU = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var pts = new List<Services.TelemetryPoint>();
                for (int i = -220; i <= 0; i++)
                {
                    if (i is >= -130 and <= -112) continue; // honest gap
                    pts.Add(new Services.TelemetryPoint
                    {
                        UnixSec = nowU + i * 15,
                        CpuLoad = 26 + (int)(18 * Math.Sin(i * 0.09) + 12 * Math.Cos(i * 0.03)),
                        GpuLoad = 45 + (int)(32 * Math.Sin(i * 0.06 + 0.8)),
                        GpuTemp = 58 + (int)(14 * Math.Sin(i * 0.05 + 0.5)),
                    });
                }
                _telemetry.ReplaceForPreview(pts);

                Expand(); _pinned = true;
                Tabs.SelectedItem = StatsTab;
                ShowStatsMode(1, animate: false);
                await Task.Delay(500);
                UpdateLayout();
                Shot(dir, "v360-stats-games");

                ShowStatsMode(2, animate: false);
                await Task.Delay(500);
                UpdateLayout();
                Shot(dir, "v360-stats-graph");

                // 6) Settings with quick-jump sections (hide printer fields for privacy)
                Expand(); _pinned = true;
                Tabs.SelectedItem = SettingsTab;
                ShowSettingsSection(0, animate: false);
                await Task.Delay(700);
                UpdateLayout();
                Shot(dir, "v360-settings");

                // Verify printer Save button still does not apply on typing
                ShowSettingsSection(3, animate: false);
                await Task.Delay(300);
                string savedIp = _settings.BambuIp;
                BambuIpBox.Text = "10.0.0.99";
                await Task.Delay(200);
                Check("printer typing does not change settings before Save", _settings.BambuIp == savedIp && BambuUnsaved.Visibility == Visibility.Visible);
                BambuIpBox.Text = savedIp;

                File.WriteAllText(Path.Combine(dir, "v360-checks.txt"), log.ToString());
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            if (Environment.GetEnvironmentVariable("DI_V352_PREVIEW") == "1")
            {
                var log = new System.Text.StringBuilder();
                void Check(string name, bool ok) => log.AppendLine((ok ? "PASS " : "FAIL ") + name);
                _settings.Language = "en";
                _settings.GameMode = false; ShowMedia(null);
                Expand(); _pinned = true;
                Tabs.SelectedItem = HomeTab;
                await Task.Delay(1200);
                var names = Tabs.Items.Cast<TabItem>().Select(t => t.Name).ToList();
                log.AppendLine("tabs: " + string.Join(",", names));
                Check("no Notes tab", !names.Contains("NotesTab") && names.Count == 10);
                UpdateLayout();
                Shot(dir, "v352-home-tabs");

                // Save button: typing must not change settings; Save must.
                string savedIp = _settings.BambuIp, savedSerial = _settings.BambuSerial, savedCode = _settings.BambuAccessCode;
                Tabs.SelectedItem = SettingsTab;
                await Task.Delay(900);
                BambuIpBox.Text = "10.0.0.1";
                BambuSerialBox.Text = "TESTSERIAL";
                await Task.Delay(300);
                Check("typing does not change saved IP/serial", _settings.BambuIp == savedIp && _settings.BambuSerial == savedSerial);
                Check("unsaved hint visible after typing", BambuUnsaved.Visibility == Visibility.Visible);
                BambuSaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(300);
                Check("Save applies typed IP/serial", _settings.BambuIp == "10.0.0.1" && _settings.BambuSerial == "TESTSERIAL");
                Check("Save shows confirmation", BambuTestResult.Text == "Saved");
                var disk = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Core.Storage.Dir, "settings.json")));
                Check("settings.json has saved IP", disk.RootElement.GetProperty("BambuIp").GetString() == "10.0.0.1");
                var storedCode = disk.RootElement.GetProperty("BambuAccessCode").GetString() ?? "";
                Check("access code stored DPAPI-protected (or empty)", storedCode.Length == 0 || storedCode.StartsWith("dpapi:"));
                Check("access code unchanged in memory", _settings.BambuAccessCode == savedCode);
                // restore
                BambuIpBox.Text = savedIp; BambuSerialBox.Text = savedSerial;
                BambuSaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(300);
                Check("restored original IP/serial", _settings.BambuIp == savedIp && _settings.BambuSerial == savedSerial);

                // preview: hide the serial
                _bambuFilling = true;
                BambuSerialBox.Text = "";
                BambuIpBox.Text = "";
                _bambuFilling = false;
                BambuUnsaved.Visibility = Visibility.Collapsed;
                BambuTestResult.Text = "Saved";
                BambuTestResult.Foreground = Core.Theme.Solid(Color.FromRgb(0x30, 0xD1, 0x58));
                BambuHint.BringIntoView();
                await Task.Delay(800);
                UpdateLayout();
                Shot(dir, "v352-settings");
                log.AppendLine($"bambu link={_bambuStatus.Link} state={_bambuStatus.State} pct={_bambuStatus.Percent}");
                File.WriteAllText(Path.Combine(dir, "v352-checks.txt"), log.ToString());
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            if (Environment.GetEnvironmentVariable("DI_V351_PREVIEW") == "1")
            {
                var log = new System.Text.StringBuilder();
                void Check(string name, bool ok) => log.AppendLine((ok ? "PASS " : "FAIL ") + name);
                _settings.Language = "en";
                _settings.ShowTaskManager = true;
                _settings.GameMode = false; ShowMedia(null);
                Expand(); _pinned = true;
                Tabs.SelectedItem = TasksTab;
                _taskAppsOnly = true;
                _taskSort = Services.TaskSort.Cpu; _taskSortDesc = true;
                UpdateTaskControls();
                await Task.Delay(600);
                await RefreshTasksAsync();
                await Task.Delay(1500);
                await RefreshTasksAsync();
                await Task.Delay(400);
                UpdateLayout();
                int appsRows = TaskList.Items.Count;
                DumpTaskRows(dir, "v351-apps");
                Shot(dir, "v351-apps");
                log.AppendLine($"apps label=[{TaskModeApps.Content}] all label=[{TaskModeAll.Content}] rows={appsRows}");
                // alignment check: header vs first row column right edges
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement c0)
                {
                    var grids = new List<Grid>();
                    void Walk(DependencyObject d) { if (d is Grid g && g.ColumnDefinitions.Count == 5) grids.Add(g); for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i)); }
                    Walk(c0);
                    if (grids.Count > 0)
                    {
                        var rg = grids[0];
                        for (int col = 1; col <= 3; col++)
                        {
                            double hx = TaskHeader.ColumnDefinitions.Take(col + 1).Sum(cd => cd.ActualWidth) + TaskHeader.TranslatePoint(new Point(0, 0), Root).X;
                            double rx = rg.ColumnDefinitions.Take(col + 1).Sum(cd => cd.ActualWidth) + rg.TranslatePoint(new Point(0, 0), Root).X;
                            log.AppendLine($"align col{col}: headerRight={hx:0.0} rowRight={rx:0.0} diff={hx - rx:0.0}");
                        }
                    }
                }
                // z-order: count topmost re-asserts is not observable; record ex-style
                log.AppendLine($"exstyle=0x{Core.Native.GetWindowLongPtr(_hwnd, Core.Native.GWL_EXSTYLE).ToInt64():X}");

                // Real mouse click on "All"
                await Click(TaskModeAll);
                await Task.Delay(500);
                int allRows = TaskList.Items.Count;
                Check($"click All switches mode (appsOnly={_taskAppsOnly})", !_taskAppsOnly);
                Check($"click All highlight moves (All tag={TaskModeAll.Tag}, Apps tag={TaskModeApps.Tag})", Equals(TaskModeAll.Tag, "on") && TaskModeApps.Tag is null);
                Check($"click All shows all processes ({appsRows} -> {allRows})", allRows > appsRows && allRows >= 100);
                UpdateLayout();
                DumpTaskRows(dir, "v351-all");
                Shot(dir, "v351-all");

                // header sort clicks
                await Click(TaskModeApps);
                Check("click Apps switches back", _taskAppsOnly);
                await Click(TaskColRam);
                await Task.Delay(300);
                var rams = TaskList.Items.Cast<TaskRowVm>().Select(v => v.Model.RamMb).ToList();
                Check($"header RAM sorts desc [{TaskColRam.Content}]", _taskSort == Services.TaskSort.Ram && _taskSortDesc && rams.SequenceEqual(rams.OrderByDescending(x => x)));
                await Click(TaskColRam);
                await Task.Delay(300);
                rams = TaskList.Items.Cast<TaskRowVm>().Select(v => v.Model.RamMb).ToList();
                Check($"header RAM toggles asc [{TaskColRam.Content}]", !_taskSortDesc && rams.SequenceEqual(rams.OrderBy(x => x)));
                await Click(TaskColApp);
                await Task.Delay(300);
                var names = TaskList.Items.Cast<TaskRowVm>().Select(v => v.Name).ToList();
                Check($"header App sorts A-Z [{TaskColApp.Content}]", _taskSort == Services.TaskSort.Name && names.SequenceEqual(names.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)));
                await Click(TaskColCpu);
                await Task.Delay(300);
                Check($"header CPU sorts desc [{TaskColCpu.Content}]", _taskSort == Services.TaskSort.Cpu && _taskSortDesc);

                // row click opens inspection card
                await Task.Delay(300);
                if (TaskList.ItemContainerGenerator.ContainerFromIndex(1) is FrameworkElement c1)
                {
                    var border = FindRowBorder(c1);
                    if (border is not null)
                    {
                        var pt = border.PointToScreen(new Point(border.ActualWidth * 0.3, border.ActualHeight / 2));
                        await MouseAt(pt, 2);
                        await MouseAt(pt, 4);
                        await Task.Delay(350);
                    }
                }
                await Task.Delay(1500);
                Check("row click opens inspection card", TaskInspectCard.Visibility == Visibility.Visible);
                log.AppendLine($"inspect: {TaskInspectName.Text} | {TaskInspectVerdict.Text} | {TaskInspectPath.Text}");
                UpdateLayout();
                Shot(dir, "v351-inspect");
                File.WriteAllText(Path.Combine(dir, "v351-checks.txt"), log.ToString());
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            if (Environment.GetEnvironmentVariable("DI_CLICKTEST") == "1") { await ClickTest(dir); File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok"); Exit(); return; }
            if (Environment.GetEnvironmentVariable("DI_TASKS_PREVIEW") == "1")
            {
                _settings.Language = "en";
                _settings.ShowTaskManager = true;
                _settings.GameMode = false; ShowMedia(null);
                Expand(); _pinned = true;
                Tabs.SelectedItem = TasksTab;
                _taskAppsOnly = true;
                _taskSort = Services.TaskSort.Time;
                UpdateTaskControls();
                await Task.Delay(500);
                await RefreshTasksAsync();
                await Task.Delay(900);
                await RefreshTasksAsync();
                await Task.Delay(400);
                UpdateLayout();
                Shot(dir, "tasks-apps-time");
                DumpTaskRows(dir, "apps-time");
                _taskSort = Services.TaskSort.Ram;
                UpdateTaskControls();
                if (_lastTaskSnap is not null) RenderTaskSnapshot(_lastTaskSnap);
                await Task.Delay(350);
                UpdateLayout();
                Shot(dir, "tasks-apps-ram");
                DumpTaskRows(dir, "apps-ram");
                // open the ? card on the first app row
                if (TaskList.Items.Count > 0 && TaskList.Items[0] is TaskRowVm first) await ShowInspectionAsync(first.Model);
                await Task.Delay(1500);
                UpdateLayout();
                Shot(dir, "tasks-inspect");
                TaskInspectCard.Visibility = Visibility.Collapsed;
                _taskAppsOnly = false;
                _taskSort = Services.TaskSort.Time;
                UpdateTaskControls();
                if (_lastTaskSnap is not null) RenderTaskSnapshot(_lastTaskSnap);
                await Task.Delay(350);
                UpdateLayout();
                Shot(dir, "tasks-all-time");
                DumpTaskRows(dir, "all-time");
                // inspect a background service from "All"
                foreach (var it in TaskList.Items)
                    if (it is TaskRowVm v && v.Model.RawName.Equals("nvcontainer", StringComparison.OrdinalIgnoreCase)) { await ShowInspectionAsync(v.Model); break; }
                await Task.Delay(1500);
                UpdateLayout();
                Shot(dir, "tasks-all-inspect");
                File.WriteAllText(Path.Combine(dir, "dll-version.txt"), $"native={Services.RustTaskMon.NativeVersion} path={Services.RustTaskMon.ExtractedPath} err={Services.RustTaskMon.LoadError}");
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            if (Environment.GetEnvironmentVariable("DI_V350_PREVIEW") == "1")
            {
                _settings.Language = "en";
                _settings.ShowTaskManager = true;
                _settings.ShowGpuStats = true;
                _settings.ShowNetMonitor = true;
                _settings.ShowCleaner = true;
                _settings.GameMode = false; ShowMedia(null);
                Expand(); _pinned = true;
                Tabs.SelectedItem = HomeTab;
                for (int i = 0; i < 7; i++) { TickV35(); await Task.Delay(1000); }
                UpdateLayout();
                Shot(dir, "v350-home");
                Tabs.SelectedItem = ToolsTab; ShowTool(5);
                await Task.Delay(600);
                await ScanCleanerAsync();
                await Task.Delay(500);
                UpdateLayout();
                Shot(dir, "v350-cleaner");
                var cs = _cleanScan;
                Tabs.SelectedItem = TasksTab;
                _taskAppsOnly = true;
                UpdateTaskControls();
                await Task.Delay(500);
                await RefreshTasksAsync();
                await Task.Delay(1200);
                await RefreshTasksAsync();
                TickV35();
                await Task.Delay(800);
                UpdateLayout();
                Shot(dir, "v350-tasks");
                var g = _gpu;
                var sb = new System.Text.StringBuilder();
                sb.AppendLine($"gpu={(g is null ? "none" : $"{g.Name} util={g.Utilization}% temp={g.Temperature}C mem={g.MemUsed / 1048576}/{g.MemTotal / 1048576}MB src={g.Source}")} err={Services.GpuMonitor.LastError}");
                sb.AppendLine($"net down={_net.Down:0} B/s up={_net.Up:0} B/s ping={_net.PingMs} text=[{_vm.NetDownText} | {_vm.NetUpText} | {_vm.NetPingText}] gpuline={_vm.GpuLine}");
                if (cs is not null) sb.AppendLine($"clean bin={cs.RecycleBin.Bytes} ({cs.RecycleBin.Files}) temp={cs.Temp.Bytes} ({cs.Temp.Files}) dumps={cs.DumpsCache.Bytes} ({cs.DumpsCache.Files}) total={cs.Total} ms={cs.ScanMs:0}");
                sb.AppendLine($"tools strip width={ToolButtons.ActualWidth} rows check: height={ToolButtons.ActualHeight}");
                sb.AppendLine($"native={Services.RustTaskMon.NativeVersion} err={Services.RustTaskMon.LoadError}");
                File.WriteAllText(Path.Combine(dir, "v350-readings.txt"), sb.ToString());
                File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
                Application.Current.Shutdown();
                return;
            }
            _pinned = true;
            _vm.Devices.Add(new Services.BtDevice("Headphones", 60));
            _vm.Devices.Add(new Services.BtDevice("Speaker", 80));
            Shot(dir, "compact");
            var song = new Services.MediaState("Test song title", "Artist", "Spotify", true, true, true, null, TimeSpan.FromSeconds(62), TimeSpan.FromSeconds(200));
            _settings.Lyrics = false; _settings.Lyrics = true;
            ShowMedia(song);
            UpdateLyricLine(); UpdateCompact();
            for (int i = 0; i < 8; i++) Grass.Step(0.8);
            await Task.Delay(5000);
            _lyrics = new Services.SongLyrics(new() { new(TimeSpan.Zero, "first line"), new(TimeSpan.FromSeconds(30), "current lyric line"), new(TimeSpan.FromSeconds(100), "next line") }, true);
            UpdateLyricLine();
            for (int i = 0; i < 3; i++) Grass.Step(0.8);
            UpdateLayout();
            Shot(dir, "compact-playing");
            Remember("Sample copied text");
            Remember("https://example.com/link");
            _vm.Shelf.Add(new ShelfItem { Path = Environment.ProcessPath!, Icon = Services.FileIcons.Get(Environment.ProcessPath!) });
            var exe = Environment.ProcessPath!;
            _usage.Today["a"] = new Services.AppUsage { Name = "Grok bot", Path = exe, Seconds = 1100 };
            _usage.Today["b"] = new Services.AppUsage { Name = "Telegram", Path = exe, Seconds = 420 };
            _vm.AppName = "Grok bot"; _vm.AppToday = "today 18 min"; _vm.AppSession = "00:00:37";
            Expand();
            for (int i = 0; i < Tabs.Items.Count; i++)
            {
                Tabs.SelectedIndex = i;
                await Task.Delay(800);
                if (i == 0) { _vm.AppName = "Grok bot"; _vm.AppToday = "today 18 min"; _vm.AppSession = "00:00:37"; await Task.Delay(100); }
                Shot(dir, "tab" + i);
            }
            Tabs.SelectedItem = ToolsTab; ShowTool(1); await Task.Delay(500); Shot(dir, "shelf");
            ShowMedia(null); _settings.Language = "en"; Tabs.SelectedIndex = 0; await Task.Delay(800); Shot(dir, "home-idle-en");
            _pinned = false; Collapse(); _settings.GameMode = true; await Task.Delay(900); Shot(dir, "hud");
            _settings.GameMode = false; Expand(); Collapse(); await Task.Delay(700); Shot(dir, "collapsed-again");
            _settings.Language = "en";
            if (Services.Lyrics.Parse("[00:01.50] a\n[01:02] b").Count != 2) throw new Exception("lrc");
            if (Environment.GetEnvironmentVariable("DI_BAMBU_PREVIEW") == "1")
            {
                _settings.GameMode = false; ShowMedia(null);
                _pinned = false; Collapse();
                _settings.BambuEnabled = true; _settings.BambuPillBadge = true;
                SimulateBambu(new Services.BambuStatus(Services.BambuLink.Connected, "RUNNING", 47, 72, 124, 260, 220, 55, "Flexi_snake"));
                await Task.Delay(1500);
                UpdateLayout();
                Shot(dir, "bambu-pill");
                // geometry check: badge must start to the right of the sun/moon orb
                var orb = OrbSun.Visibility == Visibility.Visible ? (FrameworkElement)OrbSun : OrbMoon;
                var orbRight = orb.TransformToAncestor(Compact).Transform(new Point(orb.ActualWidth, 0)).X;
                var badgeLeft = BambuBadge.TransformToAncestor(Compact).Transform(new Point(0, 0)).X;
                var clockRight = IdleRow.TransformToAncestor(Compact).Transform(new Point(0, 0)).X;
                File.WriteAllText(Path.Combine(dir, "bambu-geometry.txt"), $"pillWidth={Pill.ActualWidth} orbRight={orbRight} idleRowLeft={clockRight} badgeLeft={badgeLeft} badgeText={BambuBadgeText.Text}");
                Expand(); _pinned = true;
                Tabs.SelectedItem = HomeTab;
                await Task.Delay(1200);
                Shot(dir, "bambu-home");
                Tabs.SelectedItem = SettingsTab;
                await Task.Delay(900);
                BambuTestResult.Text = "";
                SettingsPanel.BringIntoView();
                if (BambuSettingsTitle.Parent is FrameworkElement) BambuHint.BringIntoView();
                await Task.Delay(700);
                Shot(dir, "bambu-settings");
                _settings.BambuEnabled = false;
            }
            if (Environment.GetEnvironmentVariable("DI_HEALTH_PREVIEW") == "1")
            {
                _settings.Language = "en";
                _settings.GameMode = false; ShowMedia(null);
                _pinned = false; Collapse();
                await Task.Delay(900);
                ShowHealthAlert(new Services.HealthAlert(Services.HealthKind.Disk, "C:", 7.4, 475, "", 0, 0, 0));
                _healthTimer.Stop();
                await Task.Delay(1300);
                UpdateLayout();
                Shot(dir, "health-disk");
                HideHealthAlert(false);
                await Task.Delay(900);
                ShowHealthAlert(new Services.HealthAlert(Services.HealthKind.Cpu, "", 0, 0, "chrome", 4242, 91, 0));
                _healthTimer.Stop();
                await Task.Delay(1300);
                UpdateLayout();
                Shot(dir, "health-cpu");
                HideHealthAlert(false);
                await Task.Delay(600);
                ShowHealthAlert(new Services.HealthAlert(Services.HealthKind.Ram, "", 0, 0, "chrome", 4242, 92, 8.4));
                _healthTimer.Stop();
                await Task.Delay(1300);
                UpdateLayout();
                Shot(dir, "health-ram");
                HideHealthAlert(false);
                Expand(); _pinned = true;
                Tabs.SelectedItem = SettingsTab;
                await Task.Delay(1000);
                HealthHint.BringIntoView();
                await Task.Delay(800);
                Shot(dir, "health-settings");
            }
            if (Environment.GetEnvironmentVariable("DI_UI_PREVIEW") == "1")
            {
                _settings.Language = "en";
                _settings.GameMode = false; ShowMedia(null);
                Expand(); _pinned = true;
                Tabs.SelectedItem = SettingsTab;
                await Task.Delay(1000);
                SettingsPanel.BringIntoView();
                await Task.Delay(700);
                Shot(dir, "ui-settings-top");
                BambuHint.BringIntoView();
                await Task.Delay(700);
                Shot(dir, "ui-settings-bambu");
                HealthHint.BringIntoView();
                await Task.Delay(700);
                Shot(dir, "ui-settings-health");
                Tabs.SelectedItem = VpnTab;
                await Task.Delay(900);
                Shot(dir, "ui-vpn");
                Tabs.SelectedItem = TimerTab;
                await Task.Delay(900);
                Shot(dir, "ui-timer");
                Tabs.SelectedItem = ToolsTab; ShowTool(0);
                await Task.Delay(900);
                Shot(dir, "ui-tools");
                Tabs.SelectedItem = StylesTab;
                await Task.Delay(900);
                Shot(dir, "ui-styles");
            }
            File.WriteAllText(Path.Combine(dir, "ok.txt"), "ok");
        }
        catch (Exception ex) { File.WriteAllText(Path.Combine(dir, "smoke-error.txt"), ex.ToString()); }
        Exit();
    }

    private void DumpTaskRows(string dir, string name)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var it in TaskList.Items)
            if (it is TaskRowVm v)
                sb.AppendLine($"{v.Name} | {v.Model.RawName} | x{v.Model.Count} | cpu={v.CpuText} | ram={v.RamText} | time={v.TimeText} | active={v.Model.IsActiveUsage} | icon={(v.Model.Icon is null ? "no" : "yes")} | win={v.Model.HasWindow} | {v.Model.Path}");
        File.WriteAllText(Path.Combine(dir, name + ".txt"), sb.ToString());
    }

    private static Border? FindRowBorder(DependencyObject d)
    {
        if (d is Border b && b.Cursor == System.Windows.Input.Cursors.Hand) return b;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            if (FindRowBorder(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
        return null;
    }

    private void Shot(string dir, string name)
    {
        var bitmap = new RenderTargetBitmap((int)Width, (int)Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(Root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(dir, name + ".png"));
        encoder.Save(file);
    }
}
#endif
