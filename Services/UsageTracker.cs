using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public sealed class AppUsage
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public int Seconds { get; set; }
}

/// <summary>Counts foreground time per app per day. Stored locally in usage.json.</summary>
internal sealed class UsageTracker
{
    [StructLayout(LayoutKind.Sequential)] private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);
    private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumProc proc, IntPtr data);

    private readonly Dictionary<string, Dictionary<string, AppUsage>> _days = Storage.Load<Dictionary<string, Dictionary<string, AppUsage>>>("usage.json");
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastTick = DateTime.UtcNow, _lastSave = DateTime.UtcNow;

    public AppUsage? Current { get; private set; }
    public int SessionSeconds { get; private set; }

    public Dictionary<string, AppUsage> Today
    {
        get
        {
            var key = DateTime.Now.ToString("yyyy-MM-dd");
            if (_days.TryGetValue(key, out var day)) return day;
            foreach (var old in _days.Keys.OrderByDescending(k => k).Skip(30).ToList()) _days.Remove(old);
            return _days[key] = new Dictionary<string, AppUsage>();
        }
    }

    public void Tick()
    {
        var now = DateTime.UtcNow;
        int elapsed = (int)Math.Round((now - _lastTick).TotalSeconds);
        if (elapsed < 1) return;
        _lastTick = now;
        if (elapsed > 5) { SessionSeconds = 0; return; } // the PC was asleep

        try
        {
            var path = ForegroundPath(out bool own);
            if (own) return;                       // using the island itself is not counted
            if (path is null) { Current = null; SessionSeconds = 0; return; }

            var key = path.ToLowerInvariant();
            var day = Today;
            if (!day.TryGetValue(key, out var usage)) day[key] = usage = new AppUsage { Name = NameOf(path), Path = path };
            if (!ReferenceEquals(Current, usage)) { Current = usage; SessionSeconds = 0; }

            if (IdleSeconds() < 300) { usage.Seconds += elapsed; SessionSeconds += elapsed; }
            if (now - _lastSave > TimeSpan.FromSeconds(30)) Save();
        }
        catch (Exception ex) { Storage.Log(ex); }
    }

    public void Save()
    {
        _lastSave = DateTime.UtcNow;
        Storage.Save("usage.json", _days);
    }

    private static int IdleSeconds()
    {
        var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? (int)(unchecked((uint)Environment.TickCount - info.dwTime) / 1000) : 0;
    }

    private static string? PathOf(uint pid)
    {
        var handle = OpenProcess(0x1000, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            var text = new StringBuilder(1024);
            int size = text.Capacity;
            return QueryFullProcessImageName(handle, 0, text, ref size) ? text.ToString() : null;
        }
        finally { CloseHandle(handle); }
    }

    private static string? ForegroundPath(out bool own)
    {
        own = false;
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(window, out var pid);
        if (pid == Environment.ProcessId) { own = true; return null; }
        var cls = new StringBuilder(128);
        Native.GetClassName(window, cls, cls.Capacity);
        if (cls.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd") return null;

        var path = PathOf(pid);
        // Store apps sit inside a generic frame window; the real process owns a child window.
        if (path is not null && path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            EnumChildWindows(window, (child, _) =>
            {
                Native.GetWindowThreadProcessId(child, out var other);
                if (other == pid || PathOf(other) is not { } real) return true;
                path = real;
                return false;
            }, IntPtr.Zero);
        }
        if (path is not null && path.EndsWith("LockApp.exe", StringComparison.OrdinalIgnoreCase)) return null;
        return path;
    }

    private string NameOf(string path)
    {
        if (_names.TryGetValue(path, out var cached)) return cached;
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (description is { Length: > 0 and < 40 }) name = description;
        }
        catch { }
        if (name.Length > 0) name = char.ToUpper(name[0]) + name[1..];
        return _names[path] = name;
    }
}
