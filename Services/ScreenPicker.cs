using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Eyedropper: an almost invisible sheet over every monitor catches one click, then the pixel is read.</summary>
internal static class ScreenPicker
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);

    public static bool IsOpen { get; private set; }

    /// <summary>null = cancelled with Esc or the right button.</summary>
    public static async Task<Color?> PickAsync()
    {
        if (IsOpen) return null;
        IsOpen = true;
        try
        {
            var done = new TaskCompletionSource<Native.POINT?>();
            var sheet = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Topmost = true, ShowInTaskbar = false,
                Cursor = Cursors.Cross, Width = 200, Height = 200,
            };
            sheet.SourceInitialized += (_, _) => Cover(sheet);
            sheet.Loaded += (_, _) => Cover(sheet);
            sheet.MouseLeftButtonUp += (_, _) => done.TrySetResult(Native.GetCursorPos(out var p) ? p : null);
            sheet.MouseRightButtonUp += (_, _) => done.TrySetResult(null);
            sheet.KeyDown += (_, e) => { if (e.Key == Key.Escape) done.TrySetResult(null); };
            sheet.Deactivated += (_, _) => done.TrySetResult(null); // otherwise Esc would no longer reach us
            sheet.Closed += (_, _) => done.TrySetResult(null);
            sheet.Show();
            sheet.Activate();
            var point = await done.Task;
            sheet.Close();
            if (point is not { } at) return null;
            await Task.Delay(120); // let the sheet disappear from the screen

            var dc = GetDC(IntPtr.Zero);
            try
            {
                uint c = GetPixel(dc, at.X, at.Y);
                return c == 0xFFFFFFFF ? null : Color.FromRgb((byte)c, (byte)(c >> 8), (byte)(c >> 16));
            }
            finally { ReleaseDC(IntPtr.Zero, dc); }
        }
        catch (Exception ex) { Storage.Log(ex); return null; }
        finally { IsOpen = false; }
    }

    private static void Cover(Window sheet)
    {
        var hwnd = new WindowInteropHelper(sheet).Handle;
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79), 0);
    }
}
