using Microsoft.Win32;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public sealed record PrivacyState(string? Camera, string? Microphone);

/// <summary>Which apps hold the webcam or microphone, from Windows' own privacy records. Read-only registry checks.</summary>
internal static class PrivacyWatcher
{
    public static PrivacyState Read() => new(InUse("webcam"), InUse("microphone"));

    private static string? InUse(string capability)
    {
        try
        {
            string root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\" + capability;
            foreach (var path in new[] { root, root + @"\NonPackaged" })
            {
                using var key = Registry.CurrentUser.OpenSubKey(path);
                if (key is null) continue;
                foreach (var name in key.GetSubKeyNames())
                {
                    if (name == "NonPackaged") continue;
                    using var app = key.OpenSubKey(name);
                    if (app?.GetValue("LastUsedTimeStop") is long stop && stop == 0 && app.GetValue("LastUsedTimeStart") is long start && start > 0)
                        return Friendly(name);
                }
            }
        }
        catch (Exception ex) { Storage.Log(ex); }
        return null;
    }

    private static string Friendly(string key)
    {
        var name = key[(key.LastIndexOf('#') + 1)..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        // Packaged apps: Microsoft.WindowsCamera_8wekyb3d8bbwe -> WindowsCamera
        int underscore = name.LastIndexOf('_');
        if (underscore > 0) name = name[..underscore];
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length > 0 ? name : key;
    }
}
