using System.Runtime.InteropServices;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Plain Shell_NotifyIcon wrapper, so Windows Forms is not needed.</summary>
internal sealed class TrayIcon : IDisposable
{
    public const int CallbackMessage = 0x8000 + 42;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")] private static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

    private readonly IntPtr _hwnd;
    private IntPtr _icon;

    public TrayIcon(IntPtr hwnd)
    {
        _hwnd = hwnd;
        var large = new IntPtr[1];
        var small = new IntPtr[1];
        if (Environment.ProcessPath is { } exe && ExtractIconEx(exe, 0, large, small, 1) > 0)
        {
            _icon = small[0];
            if (large[0] != IntPtr.Zero) Native.DestroyIcon(large[0]);
        }
        Add();
    }

    private NOTIFYICONDATA Data() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _hwnd, uID = 1,
        uFlags = 1 | 2 | 4, uCallbackMessage = CallbackMessage, hIcon = _icon,
        szTip = "Capsule", szInfo = "", szInfoTitle = "",
    };

    /// <summary>Also called again after Explorer restarts.</summary>
    public void Add() { var d = Data(); Shell_NotifyIcon(0, ref d); }

    /// <summary>Windows shows this as a toast next to the clock.</summary>
    public void Notify(string title, string text)
    {
        var d = Data();
        d.uFlags |= 0x10; // NIF_INFO
        d.szInfoTitle = title.Length > 63 ? title[..63] : title;
        d.szInfo = text.Length > 255 ? text[..255] : text;
        d.dwInfoFlags = 1;
        Shell_NotifyIcon(1, ref d);
    }

    public void Dispose()
    {
        var d = Data();
        Shell_NotifyIcon(2, ref d);
        if (_icon != IntPtr.Zero) Native.DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }
}
