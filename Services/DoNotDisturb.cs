using Microsoft.Win32;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Windows has no public Focus Assist API, so this switches toast pop-ups off and puts them back afterwards.</summary>
internal static class DoNotDisturb
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string Name = "ToastEnabled";

    public static void Enable(Settings s)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            s.DndPreviousToast = key.GetValue(Name) is int v ? v : -1;
            key.SetValue(Name, 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Storage.Log(ex); }
        SyncSound(s, true);
    }

    public static void Disable(Settings s)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (s.DndPreviousToast < 0) key.DeleteValue(Name, false);
            else key.SetValue(Name, s.DndPreviousToast, RegistryValueKind.DWord);
        }
        catch (Exception ex) { Storage.Log(ex); }
        SyncSound(s, false);
    }

    public static void SyncSound(Settings s, bool active)
    {
        bool want = active && s.DndMuteSound;
        if (want && !s.DndDidMute && CoreAudio.SpeakerMuted() == false) { CoreAudio.MuteSpeaker(true); s.DndDidMute = true; }
        else if (!want && s.DndDidMute) { CoreAudio.MuteSpeaker(false); s.DndDidMute = false; }
    }
}
