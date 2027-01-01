using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

/// <summary>Minimal Core Audio interop: microphone mute, speaker mute and the output peak meter.</summary>
internal static class CoreAudio
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    private const int Render = 0, Capture = 1, Console = 0, Communications = 2;

    private static T? Activate<T>(int flow, int role) where T : class
    {
        var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        if (enumerator.GetDefaultAudioEndpoint(flow, role, out var device) != 0 || device is null) return null;
        var iid = typeof(T).GUID;
        return device.Activate(ref iid, 23, IntPtr.Zero, out var instance) == 0 ? instance as T : null;
    }

    private static List<IAudioEndpointVolume> Microphones()
    {
        var list = new List<IAudioEndpointVolume>();
        foreach (var role in new[] { Communications, Console })
            if (Activate<IAudioEndpointVolume>(Capture, role) is { } v) list.Add(v);
        return list;
    }

    /// <summary>null = no microphone.</summary>
    public static bool? MicMuted()
    {
        try
        {
            var mics = Microphones();
            if (mics.Count == 0) return null;
            return mics.All(m => m.GetMute(out var muted) == 0 && muted);
        }
        catch { return null; }
    }

    public static bool? ToggleMic()
    {
        try
        {
            if (MicMuted() is not { } muted) return null;
            var context = Guid.Empty;
            foreach (var mic in Microphones()) mic.SetMute(!muted, ref context);
            return MicMuted();
        }
        catch (Exception ex) { Core.Storage.Log(ex); return null; }
    }

    public static bool? SpeakerMuted()
    {
        try { return Activate<IAudioEndpointVolume>(Render, Console) is { } v && v.GetMute(out var m) == 0 ? m : null; }
        catch { return null; }
    }

    public static void MuteSpeaker(bool mute)
    {
        try
        {
            var context = Guid.Empty;
            Activate<IAudioEndpointVolume>(Render, Console)?.SetMute(mute, ref context);
        }
        catch (Exception ex) { Core.Storage.Log(ex); }
    }

    private static IAudioEndpointVolume? Speaker() => Activate<IAudioEndpointVolume>(Render, Console);

    /// <summary>Master volume 0..1, null when there is no output device.</summary>
    public static float? GetVolume()
    {
        try { return Speaker() is { } v && v.GetMasterVolumeLevelScalar(out var level) == 0 ? level : null; }
        catch { return null; }
    }

    public static void SetVolume(float level)
    {
        try
        {
            var context = Guid.Empty;
            Speaker()?.SetMasterVolumeLevelScalar(Math.Clamp(level, 0, 1), ref context);
        }
        catch (Exception ex) { Core.Storage.Log(ex); }
    }

    /// <summary>Returns the new mute state, null when there is no output device.</summary>
    public static bool? ToggleSpeaker()
    {
        if (SpeakerMuted() is not { } muted) return null;
        MuteSpeaker(!muted);
        return SpeakerMuted();
    }

    private static IAudioMeterInformation? _meter;
    private static DateTime _meterAt;

    /// <summary>Current output level 0..1.</summary>
    public static float Peak()
    {
        try
        {
            if (DateTime.UtcNow - _meterAt > TimeSpan.FromSeconds(3))
            {
                _meter = Activate<IAudioMeterInformation>(Render, Console); // the default device can change
                _meterAt = DateTime.UtcNow;
            }
            return _meter is { } m && m.GetPeakValue(out var p) == 0 ? p : 0;
        }
        catch { _meter = null; return 0; }
    }
}
