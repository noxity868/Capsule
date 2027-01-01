using System.Diagnostics;
using System.Windows.Media;
using Microsoft.Win32;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public enum StartupScope { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }

public sealed class StartupEntry
{
    public string Id { get; init; } = "";
    public string RegistryName { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string Command { get; init; } = "";
    public string FilePath { get; init; } = "";
    public StartupScope Scope { get; init; }
    public bool Enabled { get; set; }
    public bool NeedsAdmin { get; init; }
    public bool IsSystemOrSecurity { get; init; }
    public ImageSource? Icon { get; init; }

    public string ScopeLabel => Scope switch
    {
        StartupScope.UserRun => "HKCU",
        StartupScope.MachineRun or StartupScope.MachineRun32 => "HKLM",
        StartupScope.UserFolder => global::DynamicIsland.Core.Loc.T("S_UserFolder_3a1168e38a"),
        StartupScope.CommonFolder => global::DynamicIsland.Core.Loc.T("S_AllUsers_b4f25a1426"),
        _ => "",
    };
}

/// <summary>
/// v3.7.0: Lists Windows startup items (HKCU/HKLM Run keys & Startup folders) and toggles them
/// reversibly using Task Manager's StartupApproved registry mechanism. Never deletes entries, never elevates.
/// </summary>
internal static class StartupManager
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32SubKey = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32 = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private static readonly HashSet<string> SecurityNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SecurityHealth", "WindowsDefender", "MSASCuiL", "RtkAudUService", "OneDrive",
    };

    public static List<StartupEntry> ReadAll()
    {
        var list = new List<StartupEntry>();
        ReadRunKey(Registry.CurrentUser, RunSubKey, ApprovedRun, StartupScope.UserRun, needsAdmin: false, list);
        ReadRunKey(Registry.LocalMachine, RunSubKey, ApprovedRun, StartupScope.MachineRun, needsAdmin: !CanWriteHklmApproved(ApprovedRun), list);
        ReadRunKey(Registry.LocalMachine, Run32SubKey, ApprovedRun32, StartupScope.MachineRun32, needsAdmin: !CanWriteHklmApproved(ApprovedRun32), list);
        ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, ApprovedFolder, StartupScope.UserFolder, needsAdmin: false, list);
        ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, ApprovedFolder, StartupScope.CommonFolder, needsAdmin: !CanWriteHklmApproved(ApprovedFolder), list);
        return list.OrderBy(e => e.IsSystemOrSecurity ? 1 : 0).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reversibly enables or disables a startup entry via StartupApproved (identical to Windows Task Manager).</summary>
    public static bool SetEnabled(StartupEntry entry, bool enabled, out string? error)
    {
        error = null;
        if (entry.NeedsAdmin)
        {
            error = global::DynamicIsland.Core.Loc.T("S_RequiresAdministratorRights_995ee754f9");
            return false;
        }
        try
        {
            var (root, subKey) = entry.Scope switch
            {
                StartupScope.UserRun => (Registry.CurrentUser, ApprovedRun),
                StartupScope.MachineRun => (Registry.LocalMachine, ApprovedRun),
                StartupScope.MachineRun32 => (Registry.LocalMachine, ApprovedRun32),
                StartupScope.UserFolder => (Registry.CurrentUser, ApprovedFolder),
                StartupScope.CommonFolder => (Registry.LocalMachine, ApprovedFolder),
                _ => (Registry.CurrentUser, ApprovedRun),
            };
            using var key = root.CreateSubKey(subKey, writable: true);
            if (key is null) { error = global::DynamicIsland.Core.Loc.T("S_RegistryUnavailable_feeb103a7c"); return false; }

            var bytes = new byte[12];
            if (enabled)
            {
                bytes[0] = 0x02; // Enabled
            }
            else
            {
                bytes[0] = 0x03; // Disabled (with Windows FILETIME timestamp at offset 4)
                long ft = DateTime.UtcNow.ToFileTimeUtc();
                BitConverter.GetBytes(ft).CopyTo(bytes, 4);
            }
            key.SetValue(entry.RegistryName, bytes, RegistryValueKind.Binary);
            entry.Enabled = enabled;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = global::DynamicIsland.Core.Loc.T("S_RequiresAdministratorRights_995ee754f9");
            return false;
        }
        catch (Exception ex)
        {
            Storage.Log(ex);
            error = ex.Message;
            return false;
        }
    }

    private static void ReadRunKey(RegistryKey root, string runKey, string approvedKey, StartupScope scope, bool needsAdmin, List<StartupEntry> list)
    {
        try
        {
            using var key = root.OpenSubKey(runKey, writable: false);
            if (key is null) return;
            var approved = ReadApprovedMap(root, approvedKey);
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                var cmd = key.GetValue(name)?.ToString()?.Trim() ?? "";
                if (cmd.Length == 0) continue;
                string exe = ExtractExecutable(cmd);
                bool enabled = !approved.TryGetValue(name, out var st) || st;
                list.Add(BuildEntry(scope + ":" + name, name, cmd, exe, scope, enabled, needsAdmin));
            }
        }
        catch { }
    }

    private static void ReadFolder(string folder, RegistryKey approvedRoot, string approvedKey, StartupScope scope, bool needsAdmin, List<StartupEntry> list)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        try
        {
            var approved = ReadApprovedMap(approvedRoot, approvedKey);
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                bool enabled = !approved.TryGetValue(fileName, out var st) || st;
                list.Add(BuildEntry(scope + ":" + fileName, fileName, file, file, scope, enabled, needsAdmin));
            }
        }
        catch { }
    }

    private static Dictionary<string, bool> ReadApprovedMap(RegistryKey root, string subKey)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var key = root.OpenSubKey(subKey, writable: false);
            if (key is null) return map;
            foreach (var name in key.GetValueNames())
            {
                if (key.GetValue(name) is byte[] b && b.Length > 0)
                {
                    // Even first byte (0x02, 0x06) = enabled; odd (0x03, 0x07) = disabled.
                    map[name] = (b[0] & 1) == 0;
                }
            }
        }
        catch { }
        return map;
    }

    private static bool CanWriteHklmApproved(string subKey)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(subKey, writable: true);
            return k is not null;
        }
        catch { return false; }
    }

    private static StartupEntry BuildEntry(string id, string regName, string cmd, string filePath, StartupScope scope, bool enabled, bool needsAdmin)
    {
        string display = Path.GetFileNameWithoutExtension(regName);
        if (string.IsNullOrWhiteSpace(display)) display = regName;
        string publisher = "";
        bool isSys = SecurityNames.Contains(regName) || SecurityNames.Contains(display);

        if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(filePath);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription) && vi.FileDescription.Length <= 48)
                    display = vi.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(vi.ProductName) && vi.ProductName.Length <= 48)
                    display = vi.ProductName.Trim();
                publisher = (vi.CompanyName ?? "").Trim();
            }
            catch { }

            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(winDir) && filePath.StartsWith(winDir, StringComparison.OrdinalIgnoreCase))
                isSys = true;
            if (publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) &&
                (display.Contains("Security", StringComparison.OrdinalIgnoreCase) || display.Contains("Defender", StringComparison.OrdinalIgnoreCase) || display.Contains("Windows", StringComparison.OrdinalIgnoreCase)))
                isSys = true;
        }

        ImageSource? icon = null;
        if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
        {
            try { icon = FileIcons.Get(filePath); } catch { }
        }

        return new StartupEntry
        {
            Id = id,
            RegistryName = regName,
            DisplayName = display,
            Publisher = publisher.Length > 0 ? publisher : (isSys ? "Microsoft Windows" : ""),
            Command = cmd,
            FilePath = filePath,
            Scope = scope,
            Enabled = enabled,
            NeedsAdmin = needsAdmin,
            IsSystemOrSecurity = isSys,
            Icon = icon,
        };
    }

    private static string ExtractExecutable(string command)
    {
        var s = command.Trim();
        if (s.StartsWith('"'))
        {
            int end = s.IndexOf('"', 1);
            if (end > 1) return Environment.ExpandEnvironmentVariables(s[1..end]);
        }
        int sp = s.IndexOf(' ');
        var candidate = sp > 0 ? s[..sp] : s;
        return Environment.ExpandEnvironmentVariables(candidate.Trim('"'));
    }
}
