using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

internal enum HealthKind { Disk, Cpu, Ram }

internal sealed record HealthAlert(HealthKind Kind, string Drive, double FreeGb, double TotalGb, string ProcessName, int Pid, double Value, double ProcessGb)
{
    /// <summary>Key used for cooldowns: the drive letter or the process name.</summary>
    public string Key => Kind == HealthKind.Disk ? Drive : Kind + ":" + ProcessName;
}

/// <summary>
/// Lightweight background monitor: free space on fixed drives (every 5 minutes) and runaway CPU / high RAM
/// (every 8 seconds). Only reads counters; it never touches other processes by itself.
/// </summary>
internal sealed class HealthWatcher : IDisposable
{
    private static readonly HashSet<string> Protected = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "System Idle Process", "Registry", "smss", "csrss", "wininit", "wininit.exe", "services", "lsass", "svchost",
        "winlogon", "dwm", "explorer", "fontdrvhost", "Memory Compression", "MemCompression", "SearchHost", "StartMenuExperienceHost",
        "ShellExperienceHost", "RuntimeBroker", "audiodg", "MsMpEng", "Capsule", "DynamicIsland", "Secure System", "LsaIso", "sihost", "ctfmon",
        "WmiPrvSE", "spoolsv", "SearchIndexer", "dllhost", "taskhostw", "conhost", "WerFault", "SecurityHealthService", "NisSrv",
    };

    private const double SampleSeconds = 8;
    private static readonly TimeSpan DiskEvery = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DiskCooldown = TimeSpan.FromHours(6);
    private static readonly TimeSpan LoadSnooze = TimeSpan.FromMinutes(30);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    public Func<bool> DiskEnabled { get; set; } = () => true;
    public Func<bool> LoadEnabled { get; set; } = () => true;
    public Func<double> DiskThresholdGb { get; set; } = () => 10;
    public Func<double> LoadThreshold { get; set; } = () => 85;
    /// <summary>True while alerts must stay quiet (a game is running).</summary>
    public Func<bool> Quiet { get; set; } = () => false;

    public event Action<HealthAlert>? Alert;

    private readonly System.Threading.Timer _timer;
    private readonly Dictionary<int, (TimeSpan Cpu, long Stamp)> _prev = new();
    private readonly Dictionary<int, (int Count, long Since)> _cpuStreak = new();
    private readonly Dictionary<string, DateTime> _snooze = new(StringComparer.OrdinalIgnoreCase);
    private long _ramSince;
    private DateTime _nextDisk = DateTime.UtcNow.AddSeconds(20);
    private int _busy;
    private bool _disposed;

    public HealthWatcher()
    {
        _timer = new System.Threading.Timer(_ => Tick(), null, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(SampleSeconds));
    }

    public static bool IsProtected(string name, int pid)
    {
        if (pid <= 4 || pid == Environment.ProcessId) return true;
        name = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return Protected.Contains(name);
    }

    /// <summary>Snoozes the alert's drive (6 h) or process (30 min).</summary>
    public void Snooze(HealthAlert alert)
    {
        lock (_snooze) _snooze[alert.Key] = DateTime.UtcNow + (alert.Kind == HealthKind.Disk ? DiskCooldown : LoadSnooze);
    }

    /// <summary>Checks the drives again soon, e.g. after the threshold changed.</summary>
    public void RecheckDisks() => _nextDisk = DateTime.UtcNow.AddSeconds(2);

    private bool Snoozed(string key)
    {
        lock (_snooze) return _snooze.TryGetValue(key, out var until) && until > DateTime.UtcNow;
    }

    private void Tick()
    {
        if (_disposed || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (DateTime.UtcNow >= _nextDisk)
            {
                _nextDisk = DateTime.UtcNow + DiskEvery;
                if (DiskEnabled()) CheckDisks();
            }
            if (LoadEnabled()) CheckLoad();
            else { _cpuStreak.Clear(); _prev.Clear(); _ramSince = 0; }
        }
        catch { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    private void CheckDisks()
    {
        double limit = DiskThresholdGb();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                const double gb = 1024d * 1024 * 1024;
                double free = d.AvailableFreeSpace / gb, total = d.TotalSize / gb;
                if (total <= 0 || free >= limit) continue;
                string letter = d.Name.TrimEnd('\\');
                if (Snoozed(letter)) continue;
                var alert = new HealthAlert(HealthKind.Disk, letter, free, total, "", 0, 0, 0);
                Snooze(alert); // at most once per 6 hours per drive
                Alert?.Invoke(alert);
            }
            catch { }
        }
    }

    private void CheckLoad()
    {
        double threshold = LoadThreshold();
        int cores = Math.Max(1, Environment.ProcessorCount);
        long now = Stopwatch.GetTimestamp();
        var seen = new HashSet<int>();
        int topPid = 0; string topName = ""; double topCpu = 0;
        int memPid = 0; string memName = ""; long memBytes = 0;
        var procs = Process.GetProcesses();
        foreach (var p in procs)
        {
            try
            {
                int pid = p.Id;
                string name = p.ProcessName;
                if (IsProtected(name, pid)) continue;
                seen.Add(pid);
                long ws = p.WorkingSet64;
                if (ws > memBytes) { memBytes = ws; memPid = pid; memName = name; }
                var cpu = p.TotalProcessorTime;
                if (_prev.TryGetValue(pid, out var prev))
                {
                    double wall = (now - prev.Stamp) / (double)Stopwatch.Frequency;
                    if (wall > 0.5)
                    {
                        double pct = (cpu - prev.Cpu).TotalSeconds / wall / cores * 100.0;
                        if (pct > topCpu) { topCpu = pct; topPid = pid; topName = name; }
                        if (pct >= threshold)
                        {
                            var s = _cpuStreak.TryGetValue(pid, out var old) ? old : (Count: 0, Since: now);
                            _cpuStreak[pid] = (s.Count + 1, s.Since);
                        }
                        else _cpuStreak.Remove(pid);
                    }
                }
                _prev[pid] = (cpu, now);
            }
            catch { }
            finally { p.Dispose(); }
        }
        foreach (var pid in _prev.Keys.Where(k => !seen.Contains(k)).ToList()) { _prev.Remove(pid); _cpuStreak.Remove(pid); }

        bool quiet = Quiet();

        // CPU: 3 consecutive samples above the threshold and at least ~24 s of sustained load.
        foreach (var (pid, s) in _cpuStreak.ToList())
        {
            double held = (now - s.Since) / (double)Stopwatch.Frequency;
            if (s.Count < 3 || held < 22) continue;
            if (quiet) continue;
            string name = pid == topPid ? topName : SafeName(pid);
            if (name.Length == 0 || IsProtected(name, pid)) continue;
            var alert = new HealthAlert(HealthKind.Cpu, "", 0, 0, name, pid, Math.Min(100, Math.Round(CurrentCpu(pid, cores, threshold))), 0);
            if (Snoozed(alert.Key)) continue;
            Snooze(alert);
            _cpuStreak.Remove(pid);
            Alert?.Invoke(alert);
            break;
        }

        // RAM: overall usage above the threshold for ~20 s.
        int ramPercent = RamPercent();
        if (ramPercent >= threshold)
        {
            if (_ramSince == 0) _ramSince = now;
            double held = (now - _ramSince) / (double)Stopwatch.Frequency;
            if (held >= 20 && !quiet && memPid != 0)
            {
                var alert = new HealthAlert(HealthKind.Ram, "", 0, 0, memName, memPid, ramPercent, memBytes / (1024d * 1024 * 1024));
                if (!Snoozed(alert.Key))
                {
                    Snooze(alert);
                    _ramSince = now;
                    Alert?.Invoke(alert);
                }
            }
        }
        else _ramSince = 0;
    }

    private double CurrentCpu(int pid, int cores, double fallback)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var a = p.TotalProcessorTime; long t0 = Stopwatch.GetTimestamp();
            Thread.Sleep(400);
            var b = p.TotalProcessorTime; long t1 = Stopwatch.GetTimestamp();
            double wall = (t1 - t0) / (double)Stopwatch.Frequency;
            return wall > 0 ? (b - a).TotalSeconds / wall / cores * 100.0 : fallback;
        }
        catch { return fallback; }
    }

    private static string SafeName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; } catch { return ""; }
    }

    private static int RamPercent()
    {
        try
        {
            var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref m) ? (int)m.dwMemoryLoad : 0;
        }
        catch { return 0; }
    }

    /// <summary>Closes the process politely, then ends it if it is still running. Refuses protected processes.</summary>
    public static bool CloseProcess(int pid, string expectedName)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!string.Equals(p.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsProtected(p.ProcessName, pid)) return false;
            try { if (p.CloseMainWindow() && p.WaitForExit(2500)) return true; } catch { }
            if (IsProtected(p.ProcessName, pid)) return false;
            p.Kill();
            return p.WaitForExit(2500);
        }
        catch { return false; }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
