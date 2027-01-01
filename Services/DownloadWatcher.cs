using System.Runtime.InteropServices;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Current download: received size and speed. Browsers do not publish the total size, so there is no percentage.</summary>
public sealed record DownloadState(string Name, long Bytes, double Speed, int Count);

/// <summary>Watches the Downloads folder for partial files (.crdownload, .part, ...). Events arrive on worker threads.</summary>
public sealed class DownloadWatcher : IDisposable
{
    private static readonly string[] Partial = { ".crdownload", ".part", ".partial", ".opdownload", ".download", ".tmp", ".aria2" };
    private sealed class Track { public long Size; public DateTime Seen, Grew; public double Speed; public bool Active; }

    private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private Timer? _timer;
    private bool _primed, _busy, _showing;

    public event Action<DownloadState?>? Changed;
    public event Action<string>? Finished;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    public static string Folder()
    {
        try
        {
            if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var p) == 0)
            {
                var path = Marshal.PtrToStringUni(p);
                Marshal.FreeCoTaskMem(p);
                if (!string.IsNullOrEmpty(path)) return path;
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    public void Start()
    {
        if (_timer is not null) return;
        var folder = Folder();
        if (!Directory.Exists(folder)) return;
        _primed = false;
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
        _watcher.Renamed += OnRenamed;
        _watcher.Error += (_, e) => Storage.Log(e.GetException());
        _watcher.EnableRaisingEvents = true;
        _timer = new Timer(_ => Poll(folder), null, 0, 1000);
    }

    public void Stop()
    {
        _timer?.Dispose();
        _watcher?.Dispose();
        _timer = null;
        _watcher = null;
        lock (_gate) _tracks.Clear();
        _showing = false;
        Changed?.Invoke(null);
    }

    public void Dispose() => Stop();

    private static bool IsPartial(string path) => Partial.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Browsers finish a download by renaming the partial file to its real name.</summary>
    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (!IsPartial(e.OldFullPath) || IsPartial(e.FullPath)) return;
        var ext = Path.GetExtension(e.OldFullPath).ToLowerInvariant();
        bool seen;
        lock (_gate) seen = _tracks.Remove(e.OldFullPath, out var t) && t.Active;
        // .tmp is also used by ordinary "save" operations: only report one we watched growing.
        if (ext == ".tmp" && !seen) return;
        Finished?.Invoke(Path.GetFileName(e.FullPath));
    }

    private static long Length(string path)
    {
        try
        {
            // The size in the directory listing lags behind for files that are still open.
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return s.Length;
        }
        catch { try { return new FileInfo(path).Length; } catch { return 0; } }
    }

    private void Poll(string folder)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var now = DateTime.UtcNow;
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var done = new List<string>();
            DownloadState? state = null;
            lock (_gate)
            {
                foreach (var path in Directory.EnumerateFiles(folder))
                {
                    if (!IsPartial(path)) continue;
                    present.Add(path);
                    // aria2 keeps a control file next to the data file: measure the data.
                    var data = path.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase) ? path[..^6] : path;
                    long size = Length(data);
                    if (!_tracks.TryGetValue(path, out var t))
                    {
                        // Leftovers found at start-up stay quiet until they grow.
                        bool fresh = _primed && !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase);
                        _tracks[path] = new Track { Size = size, Seen = now, Grew = fresh ? now : DateTime.MinValue, Active = fresh };
                        continue;
                    }
                    double seconds = Math.Max(0.2, (now - t.Seen).TotalSeconds);
                    long delta = size - t.Size;
                    if (delta > 0) { t.Grew = now; t.Active = true; }
                    t.Speed = t.Speed * 0.5 + Math.Max(0, delta) / seconds * 0.5;
                    t.Size = size;
                    t.Seen = now;
                }
                foreach (var path in _tracks.Keys.Where(k => !present.Contains(k)).ToList())
                {
                    if (path.EndsWith(".aria2", StringComparison.OrdinalIgnoreCase) && _tracks[path].Active && File.Exists(path[..^6])) done.Add(path[..^6]);
                    // Renames are handled by the watcher; anything else gone was cancelled.
                    if ((now - _tracks[path].Seen).TotalSeconds > 2.5) _tracks.Remove(path);
                }
                var active = _tracks.Where(p => present.Contains(p.Key) && (now - p.Value.Grew).TotalSeconds < 8).ToList();
                if (active.Count > 0)
                {
                    var top = active.OrderByDescending(p => p.Value.Speed).First();
                    state = new DownloadState(Path.GetFileNameWithoutExtension(top.Key), top.Value.Size, active.Sum(p => p.Value.Speed), active.Count);
                }
                _primed = true;
            }
            foreach (var path in done) Finished?.Invoke(Path.GetFileName(path));
            if (state is not null || _showing) Changed?.Invoke(state);
            _showing = state is not null;
        }
        catch (Exception ex) { Storage.Log(ex); }
        finally { _busy = false; }
    }
}
