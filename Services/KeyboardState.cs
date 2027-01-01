using System.Globalization;
using System.Runtime.InteropServices;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Reads the layout of the foreground window and Caps Lock. Polling only: no keyboard hook.</summary>
internal static class KeyboardState
{
    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public Native.RECT rcCaret;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetKeyboardLayout(uint thread);
    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);

    /// <summary>"RU", "EN", ... or null when the window does not tell (for example a console).</summary>
    public static string? Layout()
    {
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        uint thread = Native.GetWindowThreadProcessId(window, out _);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        // Store apps keep the typing focus on another thread than their frame window.
        if (GetGUIThreadInfo(thread, ref info) && info.hwndFocus != IntPtr.Zero) thread = Native.GetWindowThreadProcessId(info.hwndFocus, out _);
        int language = (int)(GetKeyboardLayout(thread).ToInt64() & 0xFFFF);
        if (language == 0) return null;
        try { return CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName.ToUpperInvariant(); }
        catch (CultureNotFoundException) { return null; }
    }

    public static bool CapsLock()
    {
        GetKeyState(0); // refreshes this thread's view of the keyboard
        return (GetKeyState(0x14) & 1) != 0;
    }
}
