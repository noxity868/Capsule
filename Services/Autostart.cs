using Microsoft.Win32;

namespace DynamicIsland.Services;

internal static class Autostart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = "Capsule";
    private const string LegacyName = "DynamicIsland";

    public static void Migrate()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key, writable: true);
            if (key is null || Environment.ProcessPath is not { } exe) return;
            if (!key.GetValueNames().Contains(LegacyName, StringComparer.OrdinalIgnoreCase)) return;

            // Preserve the enabled/disabled state chosen in Windows Task Manager.
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedRun, writable: true);
            bool hadApproved = approved is not null && approved.GetValueNames().Contains(LegacyName, StringComparer.OrdinalIgnoreCase);
            if (hadApproved && !approved!.GetValueNames().Contains(Name, StringComparer.OrdinalIgnoreCase))
            {
                if (approved.GetValue(LegacyName) is byte[] bytes)
                    approved.SetValue(Name, bytes, RegistryValueKind.Binary);
            }

            if (!key.GetValueNames().Contains(Name, StringComparer.OrdinalIgnoreCase))
                key.SetValue(Name, $"\"{exe}\"");
            key.DeleteValue(LegacyName, false);
            if (hadApproved) approved!.DeleteValue(LegacyName, false);
            Core.Storage.Info("Migration: autostart entry moved from DynamicIsland to Capsule.");
        }
        catch (Exception ex) { Core.Storage.Log(ex); }
    }

    public static void Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (enabled && Environment.ProcessPath is { } exe)
            {
                Migrate();
                key.SetValue(Name, $"\"{exe}\"");
            }
            else
            {
                key.DeleteValue(Name, false);
                key.DeleteValue(LegacyName, false);
            }
        }
        catch (Exception ex) { Core.Storage.Log(ex); }
    }
}
