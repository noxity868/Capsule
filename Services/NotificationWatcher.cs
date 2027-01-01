using System.Diagnostics;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicIsland.Services;

public sealed record MessengerToast(uint Id, string App, string Title, string Body);

/// <summary>Reads Telegram / Discord toast notifications via Windows UserNotificationListener with explicit permission handling.</summary>
internal sealed class NotificationWatcher
{
    private readonly HashSet<uint> _seen = new();
    private bool _primed;

    public string Status { get; private set; } = "unknown"; // allowed, denied, unspecified, unsupported

    public UserNotificationListenerAccessStatus CheckAccess()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var st = listener.GetAccessStatus();
            Status = MapStatus(st);
            return st;
        }
        catch
        {
            Status = "unsupported";
            return UserNotificationListenerAccessStatus.Denied;
        }
    }

    public async Task<string> RequestAccessAsync()
    {
        try
        {
            var listener = UserNotificationListener.Current;
            var st = await listener.RequestAccessAsync();
            Status = MapStatus(st);
            return Status;
        }
        catch
        {
            Status = "unsupported";
            return Status;
        }
    }

    public static void OpenWindowsNotificationPrivacy()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:privacy-notifications") { UseShellExecute = true }); }
        catch { }
    }

    public async Task<List<MessengerToast>> PollNewAsync()
    {
        var fresh = new List<MessengerToast>();
        try
        {
            var listener = UserNotificationListener.Current;
            var st = listener.GetAccessStatus();
            Status = MapStatus(st);
            if (st != UserNotificationListenerAccessStatus.Allowed) return fresh;

            var list = await listener.GetNotificationsAsync(NotificationKinds.Toast);
            foreach (var n in list)
            {
                uint id = n.Id;
                if (!_seen.Add(id)) continue;
                if (!_primed) continue;

                string appName = n.AppInfo?.DisplayInfo?.DisplayName ?? "";
                string? matched = MatchMessenger(appName);
                if (matched is null) continue;

                var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
                var texts = binding?.GetTextElements()?.Select(e => e.Text?.Trim() ?? "").Where(s => s.Length > 0).ToList();
                if (texts is null || texts.Count == 0) continue;

                string title = texts[0];
                string body = texts.Count > 1 ? string.Join(" · ", texts.Skip(1)) : "";
                fresh.Add(new MessengerToast(id, matched, title, body));
            }
            _primed = true;
            if (_seen.Count > 400) _seen.Clear();
        }
        catch
        {
            Status = "unsupported";
        }
        return fresh;
    }

    private static string? MatchMessenger(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) return null;
        if (app.Contains("Telegram", StringComparison.OrdinalIgnoreCase) || app.Contains("AyuGram", StringComparison.OrdinalIgnoreCase)) return "Telegram";
        if (app.Contains("Discord", StringComparison.OrdinalIgnoreCase)) return "Discord";
        return null;
    }

    private static string MapStatus(UserNotificationListenerAccessStatus st) => st switch
    {
        UserNotificationListenerAccessStatus.Allowed => "allowed",
        UserNotificationListenerAccessStatus.Denied => "denied",
        _ => "unspecified",
    };
}
