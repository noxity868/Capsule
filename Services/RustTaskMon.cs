using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public enum TaskSort { Cpu, Ram, Time, Name }

public sealed class TaskProc
{
    [JsonPropertyName("pid")] public uint Pid { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("cpu")] public double Cpu { get; set; }
    [JsonPropertyName("ram_mb")] public double RamMb { get; set; }
    [JsonPropertyName("io_kbs")] public double IoKbs { get; set; }
    [JsonPropertyName("uptime_sec")] public ulong UptimeSec { get; set; }
    [JsonPropertyName("has_window")] public bool HasWindow { get; set; }
    [JsonPropertyName("protected")] public bool Protected { get; set; }
    [JsonPropertyName("path")] public string Path { get; set; } = "";
}

public sealed class TaskSnapshot
{
    [JsonPropertyName("v")] public uint Version { get; set; }
    [JsonPropertyName("cpu")] public double Cpu { get; set; }
    [JsonPropertyName("ram_used_mb")] public ulong RamUsedMb { get; set; }
    [JsonPropertyName("ram_total_mb")] public ulong RamTotalMb { get; set; }
    [JsonPropertyName("uptime_sec")] public ulong UptimeSec { get; set; }
    [JsonPropertyName("snapshot_ms")] public double SnapshotMs { get; set; }
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("procs")] public List<TaskProc> Procs { get; set; } = new();
}

public sealed class TaskRow
{
    public string DisplayName { get; init; } = "";
    public string RawName { get; init; } = "";
    public uint PrimaryPid { get; init; }
    public uint[] Pids { get; init; } = Array.Empty<uint>();
    public int Count { get; init; }
    public double Cpu { get; init; }
    public double RamMb { get; init; }
    public double IoKbs { get; init; }
    public int UsageSeconds { get; init; }
    public bool IsActiveUsage { get; init; }
    public bool HasWindow { get; init; }
    public bool Protected { get; init; }
    public bool IsGrouped { get; init; }
    public string Path { get; init; } = "";
    public ImageSource? Icon { get; init; }
    public int UptimeSeconds { get; init; }
}

/// <summary>
/// Native Rust Task Manager bridge. Extracts embedded di_taskmon.dll into %AppData%\Capsule
/// and calls its zero-dependency Win32 C ABI functions directly.
/// </summary>
internal static class RustTaskMon
{
    private const string ResourceName = "Capsule.Native.di_taskmon.dll";
    private static readonly object Sync = new();
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint VersionFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr SnapshotFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int KillPidFn(uint pid);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void FreeStrFn(IntPtr ptr);

    private static bool _initialized;
    private static IntPtr _lib;
    private static VersionFn? _version;
    private static SnapshotFn? _snapshot;
    private static KillPidFn? _killPid;
    private static FreeStrFn? _freeStr;

    public static bool IsAvailable { get { EnsureLoaded(); return _lib != IntPtr.Zero && _snapshot is not null; } }
    public static uint NativeVersion { get; private set; }
    public static string ExtractedPath { get; private set; } = "";
    public static string? LoadError { get; private set; }

    private static void EnsureLoaded()
    {
        if (_initialized) return;
        lock (Sync)
        {
            if (_initialized) return;
            _initialized = true;
            try
            {
                var path = ExtractDll();
                ExtractedPath = path;
                _lib = NativeLibrary.Load(path);
                _version = Marshal.GetDelegateForFunctionPointer<VersionFn>(NativeLibrary.GetExport(_lib, "di_taskmon_version"));
                _snapshot = Marshal.GetDelegateForFunctionPointer<SnapshotFn>(NativeLibrary.GetExport(_lib, "di_taskmon_snapshot_json"));
                _killPid = Marshal.GetDelegateForFunctionPointer<KillPidFn>(NativeLibrary.GetExport(_lib, "di_taskmon_kill_pid"));
                _freeStr = Marshal.GetDelegateForFunctionPointer<FreeStrFn>(NativeLibrary.GetExport(_lib, "di_taskmon_free_str"));
                NativeVersion = _version();
            }
            catch (Exception ex)
            {
                LoadError = ex.Message;
                Storage.Log(ex);
            }
        }
    }

    private static string ExtractDll()
    {
        Directory.CreateDirectory(Storage.Dir);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new FileNotFoundException("Embedded Rust engine not found: " + ResourceName);
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        byte[] bytes = ms.ToArray();
        string expectedHash = Convert.ToHexString(SHA256.HashData(bytes));

        string primary = Path.Combine(Storage.Dir, "di_taskmon.dll");
        if (FileMatches(primary, expectedHash)) return primary;

        try
        {
            string tmp = primary + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            File.Move(tmp, primary, true);
            return primary;
        }
        catch
        {
            // If primary DLL is locked by another running instance, fall back to a hash-tagged copy.
            string fallback = Path.Combine(Storage.Dir, $"di_taskmon_{expectedHash[..8].ToLowerInvariant()}.dll");
            if (!FileMatches(fallback, expectedHash))
                File.WriteAllBytes(fallback, bytes);
            return fallback;
        }
    }

    private static bool FileMatches(string path, string expectedSha256)
    {
        try
        {
            if (!File.Exists(path)) return false;
            return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == expectedSha256;
        }
        catch { return false; }
    }

    public static TaskSnapshot? Snapshot()
    {
        EnsureLoaded();
        if (_snapshot is null || _freeStr is null) return null;
        IntPtr ptr = _snapshot();
        if (ptr == IntPtr.Zero) return null;
        try
        {
            string? json = Marshal.PtrToStringUTF8(ptr);
            if (string.IsNullOrEmpty(json)) return null;
            return JsonSerializer.Deserialize<TaskSnapshot>(json, JsonOpts);
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            return null;
        }
        finally
        {
            _freeStr(ptr);
        }
    }

    public static int KillPid(uint pid)
    {
        EnsureLoaded();
        if (_killPid is null) return -99;
        try { return _killPid(pid); }
        catch (Exception ex) { Storage.Log(ex); return -99; }
    }

    public static bool KillPids(IEnumerable<uint> pids)
    {
        bool any = false;
        foreach (var pid in pids)
        {
            if (KillPid(pid) == 0) any = true;
        }
        return any;
    }

    // ---------- friendly names (cached: no per-refresh file reads) ----------

    private static readonly Dictionary<string, string> PrettyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome",
        ["msedge"] = "Microsoft Edge",
        ["firefox"] = "Firefox",
        ["opera"] = "Opera",
        ["brave"] = "Brave",
        ["yandex"] = "Yandex Browser",
        ["telegram"] = "Telegram",
        ["discord"] = "Discord",
        ["steam"] = "Steam",
        ["steamwebhelper"] = "Steam WebHelper",
        ["bambu-studio"] = "Bambu Studio",
        ["explorer"] = "File Explorer",
        ["code"] = "VS Code",
        ["cursor"] = "Cursor",
        ["grok bot"] = "Grok Bot",
        ["spotify"] = "Spotify",
        ["notepad"] = "Notepad",
        ["taskmgr"] = "Windows Task Manager",
        ["obs64"] = "OBS Studio",
        ["javaw"] = "Minecraft / Java",
        ["java"] = "Java",
        ["robloxplayerbeta"] = "Roblox",
        ["aces"] = "War Thunder",
        ["gta5"] = "GTA V",
        ["capsule"] = "Capsule",
        ["dynamicisland"] = "Capsule",
        // background / system processes: readable names for the "All" list and the inspection card
        ["msedgewebview2"] = "Edge WebView2 (background)",
        ["phoneexperiencehost"] = "Phone Link",
        ["widgetboard"] = "Windows Widgets",
        ["widgets"] = "Windows Widgets",
        ["nvcontainer"] = "NVIDIA Service",
        ["crossdeviceservice"] = "Windows Device Service",
        ["crossdeviceresume"] = "Windows Device Service",
        ["svchost"] = "Windows Service",
        ["dwm"] = "Desktop Window Manager",
        ["runtimebroker"] = "Runtime Broker",
        ["searchhost"] = "Windows Search",
        ["startmenuexperiencehost"] = "Start Menu",
        ["shellexperiencehost"] = "Windows Shell",
        ["textinputhost"] = "Windows Input",
        ["applicationframehost"] = "Windows Application Windows",
        ["audiodg"] = "Windows Sound",
        ["ctfmon"] = "Language Bar",
        ["sihost"] = "Windows Shell (sihost)",
        ["csrss"] = "Windows Subsystem",
        ["winlogon"] = "Windows Logon",
        ["system"] = "System",
        ["registry"] = "Registry",
        ["memory compression"] = "Memory Compression",
        ["smartscreen"] = "SmartScreen",
        ["securityhealthsystray"] = "Windows Security",
        ["lockapp"] = "Lock Screen",
    };

    /// <summary>Processes that are never "apps" even if they own a window (they still appear in "All").</summary>
    private static readonly HashSet<string> BackgroundApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "nvcontainer", "nvsphelper64", "nvidia overlay", "nvidia share", "nvidia app", "crossdeviceservice", "crossdeviceresume",
        "widgetboard", "widgets", "msedgewebview2", "phoneexperiencehost", "textinputhost", "applicationframehost",
        "lockapp", "searchhost", "shellexperiencehost", "startmenuexperiencehost", "runtimebroker", "backgroundtaskhost",
        "dllhost", "conhost", "openconsole", "ctfmon", "sihost", "taskhostw", "fontdrvhost", "dwm",
        "winlogon", "csrss", "smartscreen", "securityhealthsystray", "capsule", "dynamicisland", "systemsettingsbroker",
        "useroobebroker", "crashpad_handler", "svchost", "audiodg", "wmiprvse", "searchindexer",
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public static string Stem(string name)
    {
        string s = name ?? "";
        return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
    }

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Human-readable name: known-name dictionary → FileDescription of the exe → capitalized exe name.</summary>
    public static string FriendlyName(string rawName, string? path)
    {
        string stem = Stem(rawName);
        string key = string.IsNullOrEmpty(path) ? stem : path!;
        if (NameCache.TryGetValue(key, out var cached)) return global::DynamicIsland.Core.Loc.FromEnglish(cached);
        string result;
        if (PrettyNames.TryGetValue(stem, out var pretty)) result = pretty;
        else
        {
            result = "";
            if (!string.IsNullOrEmpty(path))
            {
                try
                {
                    var desc = System.Diagnostics.FileVersionInfo.GetVersionInfo(path!).FileDescription?.Trim();
                    if (desc is { Length: > 1 and < 42 } && !desc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        && !desc.Equals(stem, StringComparison.OrdinalIgnoreCase))
                        result = desc;
                    else if (desc is { Length: > 1 and < 42 })
                        result = Capitalize(desc);
                }
                catch { }
            }
            if (result.Length == 0) result = Capitalize(stem);
        }
        NameCache[key] = result;
        return global::DynamicIsland.Core.Loc.FromEnglish(result);
    }

    public static ImageSource? IconFor(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        return IconCache.GetOrAdd(path!, p =>
        {
            try { return File.Exists(p) ? FileIcons.Get(p) : null; }
            catch { return null; }
        });
    }

    /// <summary>v3.5.1: helper / updater / service executables that are never shown as "Apps" on their own.</summary>
    private static readonly string[] HelperTokens =
    {
        "crashpad", "updater", "webview", "helper", "service", "agent", "broker", "daemon", "elevat",
        "nvcontainer", "msedgewebview2", "widgetboard", "phoneexperiencehost", "crossdeviceservice", "crashhandler",
        "installer", "setup", "unins", "notification_helper", "launcher_helper", "renderer",
        "server", "icon", "proxy", "engine", "framework", "tabtip", "cefview", "splash", "runtime",
    };

    private static bool IsHelper(string stem)
    {
        string s = stem.ToLowerInvariant();
        foreach (var t in HelperTokens) if (s.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>v3.5.1: executable lives where user-installed desktop apps live (not in the Windows folder).</summary>
    public static bool IsUserInstalledPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string p = path!.Replace('/', '\\').ToLowerInvariant();
        if (p.Contains("\\windows\\", StringComparison.Ordinal)) return false;
        if (p.Contains("\\windowsapps\\microsoft.", StringComparison.Ordinal)) return false;
        return p.Contains("\\program files\\", StringComparison.Ordinal)
            || p.Contains("\\program files (x86)\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\local\\programs\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\roaming\\telegram desktop\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\local\\discord\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\roaming\\discord\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\local\\yandex\\", StringComparison.Ordinal)
            || p.Contains("\\appdata\\roaming\\yandex\\", StringComparison.Ordinal)
            || p.Contains("\\steam\\", StringComparison.Ordinal)
            || p.Contains("\\steamlibrary\\", StringComparison.Ordinal)
            || p.Contains("\\games\\", StringComparison.Ordinal)
            || p.Contains("\\windowsapps\\", StringComparison.Ordinal)
            || (p.Length > 3 && p[1] == ':' && p[0] != 'c' && p[2] == '\\');
    }

    /// <summary>Vendor driver / device utilities that live in Program Files but are not apps the user opens.</summary>
    private static bool IsDriverishPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string p = path!.ToLowerInvariant();
        foreach (var t in new[] { "\\3dconnexion\\", "\\armourydevice\\", "\\intel(r) rapid storage", "\\common files\\", "\\microsoft gameinput\\", "\\nvidia corporation\\", "\\realtek\\" })
            if (p.Contains(t, StringComparison.Ordinal)) return true;
        return false;
    }

    private static bool IsBackground(string raw) => BackgroundApps.Contains(Stem(raw));

    public static List<TaskRow> BuildRows(
        TaskSnapshot snap,
        IReadOnlyDictionary<string, AppUsage>? todayUsage,
        bool appsOnly,
        string? search,
        TaskSort sort,
        bool descending = true)
    {
        // usage keyed by exe stem and by full path
        var usageByStem = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (todayUsage is not null)
        {
            foreach (var u in todayUsage.Values)
            {
                if (u.Seconds <= 0) continue;
                var stem = Stem(Path.GetFileName(u.Path ?? ""));
                if (!string.IsNullOrEmpty(stem))
                    usageByStem[stem] = usageByStem.TryGetValue(stem, out var cur) ? cur + u.Seconds : u.Seconds;
            }
        }

        string q = (search ?? "").Trim();
        bool hasQuery = q.Length > 0;
        var rows = new List<TaskRow>(128);

        if (appsOnly)
        {
            foreach (var g in snap.Procs.GroupBy(p => Stem(p.Name), StringComparer.OrdinalIgnoreCase))
            {
                string raw = g.Key;
                if (IsBackground(raw)) continue;

                bool hasWindow = false, anyProtected = false;
                double cpu = 0, ram = 0, io = 0;
                ulong maxUp = 0;
                uint firstPid = 0;
                string path = "";
                var pids = new List<uint>();
                foreach (var p in g)
                {
                    if (firstPid == 0 || (p.HasWindow && !hasWindow)) firstPid = p.Pid;
                    pids.Add(p.Pid);
                    cpu += p.Cpu;
                    ram += p.RamMb;
                    io += p.IoKbs;
                    if (p.UptimeSec > maxUp) maxUp = p.UptimeSec;
                    if (p.HasWindow) hasWindow = true;
                    if (p.Protected) anyProtected = true;
                    if (path.Length == 0 && !string.IsNullOrEmpty(p.Path)) path = p.Path;
                }
                // v3.5.1: apps like Windows Task Manager's "Apps" plus tray apps: a visible window, OR used
                // actively today (and still running), OR a user-installed desktop app that is not a helper.
                bool usedToday = usageByStem.TryGetValue(raw, out int todaySec) && todaySec > 0;
                bool installed = !IsHelper(raw) && IsUserInstalledPath(path) && !anyProtected && !IsDriverishPath(path);
                bool shellApp = raw.Equals("explorer", StringComparison.OrdinalIgnoreCase);
                if (!hasWindow && !usedToday && !installed && !shellApp) continue;
                if (!hasWindow && IsHelper(raw) && !usedToday) continue;

                string display = FriendlyName(raw, path);
                if (hasQuery
                    && !raw.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !display.Contains(q, StringComparison.OrdinalIgnoreCase))
                    continue;

                bool hasActive = usedToday;
                int activeSec = todaySec;
                rows.Add(new TaskRow
                {
                    DisplayName = display,
                    RawName = raw,
                    Path = path,
                    Icon = IconFor(path),
                    PrimaryPid = firstPid,
                    Pids = pids.ToArray(),
                    Count = pids.Count,
                    Cpu = Math.Min(100, cpu),
                    RamMb = ram,
                    IoKbs = io,
                    UsageSeconds = hasActive ? activeSec : 0,
                    UptimeSeconds = (int)Math.Min(maxUp, int.MaxValue),
                    IsActiveUsage = hasActive,
                    HasWindow = hasWindow,
                    Protected = anyProtected,
                    IsGrouped = true,
                });
            }
        }
        else
        {
            foreach (var p in snap.Procs)
            {
                string raw = Stem(p.Name);
                string display = FriendlyName(raw, p.Path);
                if (hasQuery
                    && !raw.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !display.Contains(q, StringComparison.OrdinalIgnoreCase)
                    && !p.Pid.ToString().Contains(q, StringComparison.Ordinal))
                    continue;

                bool hasActive = usageByStem.TryGetValue(raw, out int activeSec);
                rows.Add(new TaskRow
                {
                    DisplayName = display,
                    RawName = raw,
                    Path = p.Path ?? "",
                    Icon = IconFor(p.Path),
                    PrimaryPid = p.Pid,
                    Pids = new[] { p.Pid },
                    Count = 1,
                    Cpu = p.Cpu,
                    RamMb = p.RamMb,
                    IoKbs = p.IoKbs,
                    UsageSeconds = hasActive ? activeSec : 0,
                    UptimeSeconds = (int)Math.Min(p.UptimeSec, int.MaxValue),
                    IsActiveUsage = hasActive,
                    HasWindow = p.HasWindow && !IsBackground(raw),
                    Protected = p.Protected,
                    IsGrouped = false,
                });
            }
        }

        rows.Sort((a, b) => descending ? CompareTaskRows(a, b, sort, appsOnly) : CompareTaskRows(b, a, sort, appsOnly));
        return rows;
    }

    private static int CompareTaskRows(TaskRow a, TaskRow b, TaskSort sort, bool appsOnly)
    {
        if (sort == TaskSort.Time)
        {
            if (!appsOnly && a.IsActiveUsage != b.IsActiveUsage) return a.IsActiveUsage ? -1 : 1;
            int t = appsOnly || a.IsActiveUsage
                ? b.UsageSeconds.CompareTo(a.UsageSeconds)
                : b.UptimeSeconds.CompareTo(a.UptimeSeconds);
            if (t != 0) return t;
            if (!appsOnly && a.IsActiveUsage)
            {
                int up = b.UptimeSeconds.CompareTo(a.UptimeSeconds);
                if (up != 0) return up;
            }
            return b.RamMb.CompareTo(a.RamMb);
        }
        return sort switch
        {
            TaskSort.Cpu => CompareDesc(a.Cpu, b.Cpu, a.RamMb, b.RamMb),
            TaskSort.Ram => CompareDesc(a.RamMb, b.RamMb, a.Cpu, b.Cpu),
            TaskSort.Name => string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase),
            _ => 0,
        };
    }

    private static int CompareDesc(double a1, double b1, double a2, double b2)
    {
        int c = b1.CompareTo(a1);
        return c != 0 ? c : b2.CompareTo(a2);
    }
}
