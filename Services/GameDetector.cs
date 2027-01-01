using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>
/// Detects when a game is in the foreground by checking the active window process name or exclusive Direct3D full screen.
/// Restores normal state as soon as the game exits or loses focus.
/// Nothing is injected and no game memory is opened, so anti-cheat has nothing to object to.
/// </summary>
internal sealed class GameDetector
{
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "cs2", "csgo", "aces", "GTA5", "GTA5_Enhanced", "RobloxPlayerBeta", "Borderlands3", "Fallout4", "dota2",
        "VALORANT-Win64-Shipping", "Valorant", "FortniteClient-Win64-Shipping", "FortniteClient", "RainbowSix",
        "r5apex", "r5apex_dx12", "TslGame", "RustClient", "witcher3", "Cyberpunk2077", "eldenring",
        "Minecraft.Windows", "WorldOfTanks", "Overwatch", "RocketLeague", "EscapeFromTarkov",
        "BeamNG.drive.x64", "hl2", "left4dead2", "Terraria", "Stardew Valley", "Factorio",
        "ForzaHorizon5", "helldivers2", "bg3", "bg3_dx11", "Deadlock", "PathOfExile", "PathOfExileSteam",
    };

    private static readonly Dictionary<string, string> PrettyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["aces"] = "War Thunder",
        ["cs2"] = "Counter-Strike 2",
        ["csgo"] = "CS:GO",
        ["GTA5"] = "Grand Theft Auto V",
        ["GTA5_Enhanced"] = "GTA V Enhanced",
        ["RobloxPlayerBeta"] = "Roblox",
        ["dota2"] = "Dota 2",
        ["VALORANT-Win64-Shipping"] = "VALORANT",
        ["FortniteClient-Win64-Shipping"] = "Fortnite",
        ["r5apex"] = "Apex Legends",
        ["r5apex_dx12"] = "Apex Legends",
        ["TslGame"] = "PUBG",
        ["RustClient"] = "Rust",
        ["witcher3"] = "The Witcher 3",
        ["Cyberpunk2077"] = "Cyberpunk 2077",
        ["eldenring"] = "Elden Ring",
        ["Minecraft.Windows"] = "Minecraft",
        ["javaw"] = "Minecraft",
        ["WorldOfTanks"] = "World of Tanks",
        ["RocketLeague"] = "Rocket League",
        ["EscapeFromTarkov"] = "Escape from Tarkov",
        ["helldivers2"] = "Helldivers 2",
    };

    private int _pid;
    private string _name = "";
    private string _path = "";

    /// <summary>PID of the foreground game, or 0 when no game is in the foreground.</summary>
    public int ForegroundGamePid => _pid;
    public string ForegroundGameName => _name;
    public string ForegroundGamePath => _path;

    /// <summary>True only while a game window is in the foreground (or while the island itself is focused over it).</summary>
    public bool Detect(IntPtr own)
    {
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            Clear();
            return false;
        }
        Native.GetWindowThreadProcessId(window, out var pid);
        if (window == own || pid == Environment.ProcessId)
        {
            // Keep the HUD steady while the user hovers/clicks the island itself, as long as the game is still alive.
            if (_pid != 0 && Alive(_pid)) return true;
            Clear();
            return false;
        }
        if (pid == 0)
        {
            Clear();
            return false;
        }

        string procName;
        string procPath;
        long now = Environment.TickCount64;
        if (_cachedPid == pid && now - _cachedAt < 10000)
        {
            procName = _cachedName;
            procPath = _cachedPath;
        }
        else
        {
            try
            {
                procPath = "";
                IntPtr handle = OpenProcess(0x1000, false, pid);
                if (handle != IntPtr.Zero)
                {
                    try
                    {
                        var buffer = new StringBuilder(1024);
                        int size = buffer.Capacity;
                        if (QueryFullProcessImageName(handle, 0, buffer, ref size)) procPath = buffer.ToString();
                    }
                    finally { CloseHandle(handle); }
                }
                if (procPath.Length > 0) procName = Path.GetFileNameWithoutExtension(procPath);
                else
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                _cachedPid = pid;
                _cachedName = procName;
                _cachedPath = procPath;
                _cachedAt = now;
            }
            catch { Clear(); return false; }
        }

        bool game = Known.Contains(procName);
        string titleText = "";
        if (!game && procName.Equals("javaw", StringComparison.OrdinalIgnoreCase))
        {
            var title = new StringBuilder(128);
            CallWatcher.GetWindowText(window, title, title.Capacity);
            titleText = title.ToString();
            game = titleText.Contains("Minecraft", StringComparison.OrdinalIgnoreCase);
        }
        // 3 = QUNS_RUNNING_D3D_FULL_SCREEN (exclusive fullscreen Direct3D game)
        if (!game) game = Native.SHQueryUserNotificationState(out var state) == 0 && state == 3;

        if (game)
        {
            _pid = (int)pid;
            _path = procPath;
            _name = ResolvePrettyName(procName, procPath, titleText);
        }
        else
        {
            Clear();
        }
        return game;
    }

    private uint _cachedPid;
    private string _cachedName = "", _cachedPath = "";
    private long _cachedAt;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private void Clear() { _pid = 0; _name = ""; _path = ""; }

    private static string ResolvePrettyName(string procName, string path, string title)
    {
        if (PrettyNames.TryGetValue(procName, out var pretty)) return pretty;
        if (!string.IsNullOrEmpty(path))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.ProductName) && info.ProductName.Length <= 40)
                    return info.ProductName.Trim();
                if (!string.IsNullOrWhiteSpace(info.FileDescription) && info.FileDescription.Length <= 40)
                    return info.FileDescription.Trim();
            }
            catch { }
        }
        if (!string.IsNullOrWhiteSpace(title) && title.Length <= 40) return title.Trim();
        return procName;
    }

    internal static bool Alive(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch { return true; }
    }
}
