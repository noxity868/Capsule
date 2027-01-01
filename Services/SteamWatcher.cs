using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DynamicIsland.Services;

public sealed record SteamDownloadState(string AppId, string Name, long Downloaded, long Total, double BytesPerSec)
{
    public double Fraction => Total > 0 ? Math.Clamp((double)Downloaded / Total, 0, 1) : 0;
    public int Percent => (int)Math.Round(Fraction * 100);
}

/// <summary>Reads active Steam downloads directly from local appmanifest_*.acf files (no injection, no API keys).</summary>
internal sealed class SteamWatcher
{
    private static readonly Regex PathRx = new("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex FieldRx = new("\"([^\"]+)\"\\s+\"([^\"]*)\"", RegexOptions.Compiled);

    private string? _lastAppId;
    private long _lastBytes;
    private DateTime _lastAt = DateTime.MinValue;
    private List<string> _libs = new();
    private DateTime _libsScanned = DateTime.MinValue;

    public SteamDownloadState? Poll()
    {
        try
        {
            if (DateTime.UtcNow - _libsScanned > TimeSpan.FromMinutes(2))
            {
                _libs = DiscoverLibraries();
                _libsScanned = DateTime.UtcNow;
            }
            if (_libs.Count == 0) return null;

            foreach (var lib in _libs)
            {
                string appsDir = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(appsDir)) continue;
                foreach (var acf in Directory.EnumerateFiles(appsDir, "appmanifest_*.acf"))
                {
                    var st = TryParseActive(acf);
                    if (st is not null) return st;
                }
            }
            _lastAppId = null;
            return null;
        }
        catch { return null; }
    }

    private SteamDownloadState? TryParseActive(string acfPath)
    {
        try
        {
            string text = File.ReadAllText(acfPath);
            string appId = "", name = "";
            int flags = 0;
            long down = 0, total = 0;
            foreach (Match m in FieldRx.Matches(text))
            {
                string k = m.Groups[1].Value;
                string v = m.Groups[2].Value;
                if (k.Equals("appid", StringComparison.OrdinalIgnoreCase)) appId = v;
                else if (k.Equals("name", StringComparison.OrdinalIgnoreCase)) name = v;
                else if (k.Equals("StateFlags", StringComparison.OrdinalIgnoreCase)) int.TryParse(v, out flags);
                else if (k.Equals("BytesDownloaded", StringComparison.OrdinalIgnoreCase)) long.TryParse(v, out down);
                else if (k.Equals("BytesToDownload", StringComparison.OrdinalIgnoreCase)) long.TryParse(v, out total);
            }

            bool active = (flags & (1024 | 256)) != 0 && total > 0 && down < total;
            if (!active) return null;

            double bps = 0;
            var now = DateTime.UtcNow;
            if (_lastAppId == appId && _lastAt != DateTime.MinValue)
            {
                double dt = (now - _lastAt).TotalSeconds;
                if (dt > 0.5 && dt < 20 && down >= _lastBytes)
                    bps = (down - _lastBytes) / dt;
            }
            _lastAppId = appId;
            _lastBytes = down;
            _lastAt = now;

            return new SteamDownloadState(appId, string.IsNullOrWhiteSpace(name) ? $"Steam #{appId}" : name, down, total, bps);
        }
        catch { return null; }
    }

    private static List<string> DiscoverLibraries()
    {
        var result = new List<string>();
        try
        {
            string? root = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam")?.GetValue("SteamPath") as string
                ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam")?.GetValue("InstallPath") as string;
            if (string.IsNullOrWhiteSpace(root)) root = @"C:\Program Files (x86)\Steam";
            root = root.Replace('/', '\\');
            if (!Directory.Exists(root)) return result;
            result.Add(root);

            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                string txt = File.ReadAllText(vdf);
                foreach (Match m in PathRx.Matches(txt))
                {
                    string p = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(p) && !result.Contains(p, StringComparer.OrdinalIgnoreCase))
                        result.Add(p);
                }
            }
        }
        catch { }
        return result;
    }
}
