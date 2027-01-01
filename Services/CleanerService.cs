using System.Runtime.InteropServices;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

public sealed record CleanCategory(long Bytes, int Files);

public sealed class CleanScan
{
    public CleanCategory RecycleBin { get; init; } = new(0, 0);
    public CleanCategory Temp { get; init; } = new(0, 0);
    public CleanCategory DumpsCache { get; init; } = new(0, 0);
    public long Total => RecycleBin.Bytes + Temp.Bytes + DumpsCache.Bytes;
    public double ScanMs { get; init; }
}

/// <summary>v3.5.0: measures and safely clears the Recycle Bin, %TEMP% and crash dumps / web cache.
/// Never touches Documents, Desktop, Downloads, games or %AppData%\Capsule.</summary>
internal static class CleanerService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? pszRootPath, ref SHQUERYRBINFO pSHQueryRBInfo);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    private const uint SHERB_NOCONFIRMATION = 0x1, SHERB_NOPROGRESSUI = 0x2, SHERB_NOSOUND = 0x4;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string TempDir => Path.GetTempPath();
    public static string[] DumpDirs => new[]
    {
        Path.Combine(LocalAppData, "CrashDumps"),
        Path.Combine(LocalAppData, "Microsoft", "Windows", "INetCache"),
    };

    private static bool IsProtected(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            string data = Path.GetFullPath(Storage.Dir);
            return full.StartsWith(data, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }

    private static (long Bytes, int Files) Measure(string dir, int depth = 0)
    {
        long bytes = 0; int files = 0;
        if (depth > 24 || !Directory.Exists(dir) || IsProtected(dir)) return (0, 0);
        DirectoryInfo info;
        try { info = new DirectoryInfo(dir); if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return (0, 0); } catch { return (0, 0); }
        try
        {
            foreach (var f in info.EnumerateFiles())
            {
                try { if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue; bytes += f.Length; files++; } catch { }
            }
        }
        catch { }
        try
        {
            foreach (var d in info.EnumerateDirectories())
            {
                var (b, n) = Measure(d.FullName, depth + 1);
                bytes += b; files += n;
            }
        }
        catch { }
        return (bytes, files);
    }

    private static CleanCategory RecycleBin()
    {
        try
        {
            var q = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(null, ref q) == 0) return new CleanCategory(Math.Max(0, q.i64Size), (int)Math.Clamp(q.i64NumItems, 0, int.MaxValue));
        }
        catch { }
        return new CleanCategory(0, 0);
    }

    /// <summary>Read-only scan.</summary>
    public static CleanScan Scan()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var temp = Measure(TempDir);
        long db = 0; int dn = 0;
        foreach (var d in DumpDirs) { var (b, n) = Measure(d); db += b; dn += n; }
        return new CleanScan
        {
            RecycleBin = RecycleBin(),
            Temp = new CleanCategory(temp.Bytes, temp.Files),
            DumpsCache = new CleanCategory(db, dn),
            ScanMs = sw.Elapsed.TotalMilliseconds,
        };
    }

    private static long DeleteContents(string dir, int depth = 0)
    {
        long freed = 0;
        if (depth > 24 || !Directory.Exists(dir) || IsProtected(dir)) return 0;
        DirectoryInfo info;
        try { info = new DirectoryInfo(dir); if ((info.Attributes & FileAttributes.ReparsePoint) != 0) return 0; } catch { return 0; }
        try
        {
            foreach (var f in info.EnumerateFiles())
            {
                try
                {
                    if ((f.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (IsProtected(f.FullName)) continue;
                    long len = f.Length;
                    if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                    f.Delete();
                    freed += len;
                }
                catch { } // locked or in use: skip
            }
        }
        catch { }
        try
        {
            foreach (var d in info.EnumerateDirectories())
            {
                try { if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue; } catch { continue; }
                freed += DeleteContents(d.FullName, depth + 1);
                try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(); } catch { }
            }
        }
        catch { }
        return freed;
    }

    /// <summary>Cleans the selected categories. Call from a background thread only.</summary>
    public static long Clean(bool recycleBin, bool temp, bool dumps)
    {
        long freed = 0;
        if (recycleBin)
        {
            var before = RecycleBin();
            try
            {
                SHEmptyRecycleBinW(IntPtr.Zero, null, SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND);
                var after = RecycleBin();
                freed += Math.Max(0, before.Bytes - after.Bytes);
            }
            catch { }
        }
        if (temp) freed += DeleteContents(TempDir);
        if (dumps) foreach (var d in DumpDirs) freed += DeleteContents(d);
        return freed;
    }

    public static string FormatSize(long bytes)
    {
        bool en = Loc.Language == "en";
        double gb = bytes / 1024.0 / 1024 / 1024;
        if (gb >= 1) return gb.ToString("0.00", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_GB_6d4fcd1b16"));
        double mb = bytes / 1024.0 / 1024;
        if (mb >= 1) return mb.ToString(mb >= 100 ? "0" : "0.0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_MB_cbb86104b4"));
        double kb = bytes / 1024.0;
        return kb.ToString("0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_KB_428ba1fc56"));
    }
}
