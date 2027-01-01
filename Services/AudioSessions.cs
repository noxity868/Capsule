using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

/// <summary>Per-application volume sessions of the default output device (Core Audio, no external libraries).</summary>
internal static class AudioSessions
{

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, out IntPtr instance);
    }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr session, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr session, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessions);
        [PreserveSig] int RegisterSessionNotification(IntPtr notify);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notify);
        [PreserveSig] int RegisterDuckNotification(IntPtr id, IntPtr notify);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notify);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object? session);
    }
    // IAudioSessionControl followed by the IAudioSessionControl2 methods, in vtable order.
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string? path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    public sealed class AppSession
    {
        public string Key = "";
        public string Name = "";
        public uint Pid;
        public float Volume;
        public bool Muted;
        public bool Active;
    }

    private static void Release(object? o)
    {
        if (o is not null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o);
    }

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome", ["msedge"] = "Microsoft Edge", ["firefox"] = "Firefox", ["opera"] = "Opera", ["opera_gx"] = "Opera GX",
        ["browser"] = "Yandex Browser", ["yandex"] = "Yandex Browser", ["discord"] = "Discord", ["spotify"] = "Spotify",
        ["yandexmusic"] = "Yandex Music", ["telegram"] = "Telegram", ["vlc"] = "VLC", ["steam"] = "Steam", ["steamwebhelper"] = "Steam",
        ["wmplayer"] = "Windows Media Player", ["mpc-hc64"] = "MPC-HC", ["foobar2000"] = "foobar2000", ["aimp"] = "AIMP",
        ["zoom"] = "Zoom", ["teams"] = "Microsoft Teams", ["ms-teams"] = "Microsoft Teams", ["skype"] = "Skype",
        ["obs64"] = "OBS Studio", ["audacity"] = "Audacity", ["minecraft.windows"] = "Minecraft", ["javaw"] = "Java",
        ["gta5"] = "GTA V", ["warthunder"] = "War Thunder", ["aces"] = "War Thunder", ["robloxplayerbeta"] = "Roblox",
        ["capsule"] = "Capsule",
        ["dynamicisland"] = "Capsule",
    };

    private static string Friendly(string process, string? display)
    {
        if (!string.IsNullOrWhiteSpace(display) && !display.StartsWith("@", StringComparison.Ordinal)) return display;
        if (Names.TryGetValue(process, out var known)) return known;
        return process.Length == 0 ? "?" : char.ToUpperInvariant(process[0]) + process[1..];
    }

    /// <summary>Runs <paramref name="visit"/> for every live session; every COM object is released afterwards.</summary>
    private static void ForEach(Action<IAudioSessionControl2, ISimpleAudioVolume?, string, uint, int> visit)
    {
        object? enumerator = null, device = null, manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            enumerator = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!);
            if (enumerator is not IMMDeviceEnumerator enumApi) { return; }
            int hrD = enumApi.GetDefaultAudioEndpoint(0, 0, out var dev); if (hrD != 0 || dev is null) return;
            device = dev;
            var iid = typeof(IAudioSessionManager2).GUID;
            int hrA = dev.Activate(ref iid, 23, IntPtr.Zero, out var managerPtr); if (hrA == 0 && managerPtr != IntPtr.Zero) { manager = Marshal.GetObjectForIUnknown(managerPtr); Marshal.Release(managerPtr); } if (hrA != 0 || manager is not IAudioSessionManager2 mgr) return;
            if (mgr.GetSessionEnumerator(out sessions) != 0 || sessions is null) { return; }
            sessions.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                object? raw = null;
                try
                {
                    if (sessions.GetSession(i, out raw) != 0 || raw is null) { continue; }
                    if (raw is not IAudioSessionControl2 control) { continue; }
                    if (control.GetState(out int state) != 0 || state == 2) continue; // expired
                    control.GetProcessId(out uint pid);
                    bool system = control.IsSystemSoundsSession() == 0;
                    string process = system ? "system" : "";
                    if (!system && pid != 0)
                    {
                        try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; }
                        catch { process = "pid" + pid; }
                    }
                    control.GetDisplayName(out var display);
                    visit(control, raw as ISimpleAudioVolume, system ? "system" : Friendly(process, display), pid, state);
                }
                catch { }
                finally { Release(raw); }
            }
        }
        finally
        {
            Release(sessions);
            Release(manager);
            Release(device);
            Release(enumerator);
        }
    }

    /// <summary>One entry per application (sessions of the same program are grouped).</summary>
    public static List<AppSession> List()
    {
        var map = new Dictionary<string, AppSession>(StringComparer.OrdinalIgnoreCase);
        try
        {
            ForEach((control, volume, name, pid, state) =>
            {
                if (volume is null) return;
                volume.GetMasterVolume(out float level);
                volume.GetMute(out bool muted);
                string key = name == "system" ? "system" : ProcessKey(pid, name);
                if (map.TryGetValue(key, out var existing))
                {
                    existing.Active |= state == 1;
                    existing.Muted &= muted;
                    return;
                }
                map[key] = new AppSession { Key = key, Name = name == "system" ? global::DynamicIsland.Core.Loc.T("S_SystemSounds_f73eafbfde") : name, Pid = pid, Volume = level, Muted = muted, Active = state == 1 };
            });
        }
        catch { }
        return map.Values.OrderByDescending(s => s.Active).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string ProcessKey(uint pid, string name)
    {
        try { using var p = Process.GetProcessById((int)pid); return p.ProcessName; }
        catch { return name; }
    }

    public static void SetVolume(string key, float level)
    {
        level = Math.Clamp(level, 0, 1);
        try
        {
            ForEach((control, volume, name, pid, state) =>
            {
                if (volume is null) return;
                string k = name == "system" ? "system" : ProcessKey(pid, name);
                if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return;
                var context = Guid.Empty;
                volume.SetMasterVolume(level, ref context);
            });
        }
        catch { }
    }

    public static void SetMute(string key, bool mute)
    {
        try
        {
            ForEach((control, volume, name, pid, state) =>
            {
                if (volume is null) return;
                string k = name == "system" ? "system" : ProcessKey(pid, name);
                if (!string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return;
                var context = Guid.Empty;
                volume.SetMute(mute, ref context);
            });
        }
        catch { }
    }
}
