using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public enum CallKind { Ringing, Call, Voice }
public sealed record CallState(CallKind Kind, string App, string Caller);

/// <summary>
/// Calls in messengers, found three ways: who is using the microphone (Windows' own privacy records),
/// window titles, and Windows notifications if that access was already granted. Nothing is injected.
/// </summary>
internal sealed class CallWatcher
{
    private static readonly (string Process, string Name)[] Apps =
    {
        ("Telegram", "Telegram"), ("AyuGram", "Telegram"), ("Discord", "Discord"), ("WhatsApp", "WhatsApp"), ("Zoom", "Zoom"),
        ("ms-teams", "Teams"), ("MSTeams", "Teams"), ("Teams", "Teams"), ("Telemost", "Telemost"), ("YandexTelemost", "Telemost"), ("Skype", "Skype"),
    };
    private static readonly Regex RingWords = new(global::DynamicIsland.Core.Loc.R("Alias_RingWords"), RegexOptions.IgnoreCase);
    private static readonly Regex CallTitles = new(global::DynamicIsland.Core.Loc.R("Alias_CallTitles"), RegexOptions.IgnoreCase);

    private readonly Dictionary<IntPtr, DateTime> _telegramWindows = new();
    private bool _primed;
    private DateTime _ringUntil = DateTime.MinValue;
    private CallState? _ring;
    private int _ringSamples;

    public delegate bool EnumWindowsProc(IntPtr window, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, StringBuilder text, int max);

    /// <param name="audio">System output level, used to tell a ringing Telegram window from a chat in its own window.</param>
    public async Task<CallState?> ReadAsync(float audio)
    {
        var processes = new Dictionary<int, string>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
                foreach (var (process, name) in Apps)
                    if (p.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase)) processes[p.Id] = name;
        }

        CallState? fromWindow = null;
        var telegram = new List<(IntPtr Window, string Title)>();
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window)) return true;
            var text = new StringBuilder(256);
            if (GetWindowText(window, text, text.Capacity) == 0) return true;
            var title = text.ToString();
            Native.GetWindowThreadProcessId(window, out var pid);
            if (processes.TryGetValue((int)pid, out var app))
            {
                if (app == "Telegram") telegram.Add((window, title));
                if (CallTitles.IsMatch(title)) fromWindow = new CallState(RingWords.IsMatch(title) ? CallKind.Ringing : CallKind.Call, app, "");
            }
            else if ((title.Contains(global::DynamicIsland.Core.Loc.R("Alias_Telemost"), StringComparison.OrdinalIgnoreCase) || title.Contains("Telemost", StringComparison.OrdinalIgnoreCase)) && MicrophoneUsers().Any(u => u.Contains("browser") || u.Contains("chrome") || u.Contains("msedge") || u.Contains("firefox")))
                fromWindow = new CallState(CallKind.Call, "Telemost", "");
            return true;
        }, IntPtr.Zero);

        var mic = MicrophoneUsers();
        CallState? fromMic = null;
        foreach (var (process, name) in Apps)
        {
            if (!processes.ContainsValue(name)) continue;
            if (!mic.Any(u => u.Contains(process.ToLowerInvariant()))) continue;
            fromMic = new CallState(name == "Discord" ? CallKind.Voice : CallKind.Call, name, "");
            break;
        }

        var ring = await ReadNotificationsAsync() ?? TelegramRing(telegram, audio);
        if (ring is not null) { _ring = ring; _ringUntil = DateTime.UtcNow.AddSeconds(4); }

        if (fromMic is not null)
        {
            var caller = _ring?.App == fromMic.App ? _ring.Caller : "";
            return fromMic with { Caller = caller };
        }
        if (_ring is not null && DateTime.UtcNow < _ringUntil) return _ring;
        _ring = null;
        return fromWindow;
    }

    /// <summary>
    /// Telegram rings in a separate window titled with the caller's name: a new extra window while sound plays.
    /// </summary>
    private CallState? TelegramRing(List<(IntPtr Window, string Title)> windows, float audio)
    {
        var now = DateTime.UtcNow;
        foreach (var gone in _telegramWindows.Keys.Where(k => windows.All(w => w.Window != k)).ToList()) _telegramWindows.Remove(gone);
        foreach (var w in windows) _telegramWindows.TryAdd(w.Window, _primed ? now : DateTime.MinValue); // windows open at start are not a ring
        _primed = true;
        if (windows.Count < 2) { _ringSamples = 0; return null; }
        var newest = windows.OrderByDescending(w => _telegramWindows[w.Window]).First();
        var title = newest.Title;
        bool candidate = (now - _telegramWindows[newest.Window]).TotalSeconds < 45
            && !title.Contains("Telegram", StringComparison.OrdinalIgnoreCase)
            && !title.Contains("viewer", StringComparison.OrdinalIgnoreCase) && !title.Contains(global::DynamicIsland.Core.Loc.R("Alias_Viewer"), StringComparison.OrdinalIgnoreCase);
        _ringSamples = candidate && audio > 0.02f ? _ringSamples + 1 : candidate ? _ringSamples : 0;
        return candidate && _ringSamples >= 2 ? new CallState(CallKind.Ringing, "Telegram", title) : null;
    }

    private static async Task<CallState?> ReadNotificationsAsync()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            // Only use access that already exists; an unpackaged program cannot prompt for it reliably.
            if (listener.GetAccessStatus() != UserNotificationListenerAccessStatus.Allowed) return null;
            foreach (var n in await listener.GetNotificationsAsync(NotificationKinds.Toast))
            {
                if (DateTimeOffset.Now - n.CreationTime > TimeSpan.FromSeconds(30)) continue;
                var lines = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text).ToList();
                if (lines is null || lines.Count == 0 || !RingWords.IsMatch(string.Join(" ", lines))) continue;
                var app = n.AppInfo.DisplayInfo.DisplayName;
                if (!Apps.Any(a => app.Contains(a.Name, StringComparison.OrdinalIgnoreCase))) continue;
                return new CallState(CallKind.Ringing, app, RingWords.IsMatch(lines[0]) ? "" : lines[0]);
            }
        }
        catch { }
        return null;
    }

    /// <summary>Lower-cased names of the programs that hold the microphone right now.</summary>
    private static List<string> MicrophoneUsers()
    {
        var users = new List<string>();
        try
        {
            const string root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
            foreach (var path in new[] { root, root + @"\NonPackaged" })
            {
                using var key = Registry.CurrentUser.OpenSubKey(path);
                if (key is null) continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    using var app = key.OpenSubKey(name);
                    if (app?.GetValue("LastUsedTimeStop") is long stop && stop == 0 && app.GetValue("LastUsedTimeStart") is long start && start > 0)
                        users.Add(name[(name.LastIndexOf('#') + 1)..].ToLowerInvariant());
                }
            }
        }
        catch (Exception ex) { Storage.Log(ex); }
        return users;
    }
}
