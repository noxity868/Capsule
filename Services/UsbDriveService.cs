using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

public sealed record UsbDriveInfo(string Root, string Letter, string Label, long TotalBytes, long FreeBytes)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? $"USB ({Letter}:)" : $"{Label} ({Letter}:)";
    public string SizeText => TotalBytes > 0 ? global::DynamicIsland.Core.Loc.F("S_GB_db573484e9", FreeBytes / 1073741824.0, TotalBytes / 1073741824.0) : "";
}

/// <summary>Enumerates removable USB drives, opens them in Explorer, and safely ejects via native Win32 IOCTLs.</summary>
internal static class UsbDriveService
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_LOCK_VOLUME = 0x00090018;
    private const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    private const uint IOCTL_STORAGE_MEDIA_REMOVAL = 0x002D4804;
    private const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(IntPtr h, uint code, IntPtr inBuf, uint inSize, IntPtr outBuf, uint outSize, out uint bytes, IntPtr ov);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    public static List<UsbDriveInfo> ListRemovable()
    {
        var list = new List<UsbDriveInfo>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Removable) continue;
                try
                {
                    if (!d.IsReady) continue;
                    string letter = d.Name.TrimEnd('\\', ':');
                    list.Add(new UsbDriveInfo(d.RootDirectory.FullName, letter, d.VolumeLabel ?? "", d.TotalSize, d.AvailableFreeSpace));
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public static void OpenDrive(string root)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true }); }
        catch { }
    }

    public static bool TryEject(string letter)
    {
        if (string.IsNullOrWhiteSpace(letter)) return false;
        char c = char.ToUpperInvariant(letter.Trim()[0]);
        IntPtr h = CreateFileW($@"\\.\{c}:", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h == IntPtr.Zero || h == new IntPtr(-1)) return false;
        try
        {
            uint ret;
            bool locked = false;
            for (int i = 0; i < 4; i++)
            {
                if (DeviceIoControl(h, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out ret, IntPtr.Zero)) { locked = true; break; }
                Thread.Sleep(150);
            }
            if (!locked) return false;
            DeviceIoControl(h, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out ret, IntPtr.Zero);
            IntPtr allow = Marshal.AllocHGlobal(1);
            try
            {
                Marshal.WriteByte(allow, 0);
                DeviceIoControl(h, IOCTL_STORAGE_MEDIA_REMOVAL, allow, 1, IntPtr.Zero, 0, out ret, IntPtr.Zero);
            }
            finally { Marshal.FreeHGlobal(allow); }
            return DeviceIoControl(h, IOCTL_STORAGE_EJECT_MEDIA, IntPtr.Zero, 0, IntPtr.Zero, 0, out ret, IntPtr.Zero);
        }
        catch { return false; }
        finally { CloseHandle(h); }
    }
}
