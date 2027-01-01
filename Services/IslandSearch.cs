using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

internal enum SearchKind { App, StoreApp, File, Folder }

internal sealed class SearchResultItem
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Target { get; init; } = "";
    public SearchKind Kind { get; init; }
    public int Score { get; init; }
    public ImageSource? Icon { get; set; }
    public string Badge => Kind switch
    {
        SearchKind.App => global::DynamicIsland.Core.Loc.T("S_App_fc4a695f02"),
        SearchKind.StoreApp => "Store",
        SearchKind.Folder => global::DynamicIsland.Core.Loc.T("S_Folder_30baa24967"),
        _ => Path.GetExtension(Target).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : (global::DynamicIsland.Core.Loc.T("S_File_2c3cafa4db")),
    };
}

/// <summary>
/// v3.7.0: Fast async search from the island.
/// Finds Start Menu programs, Microsoft Store apps (via Start/Appx/AppsFolder), and user files
/// (via Windows Search Index with a bounded fallback over Windows-resolved Known Folders including OneDrive Desktop).
/// Never blocks the UI; opens items only on explicit user action.
/// </summary>
internal sealed class IslandSearch
{
    private readonly object _cacheGate = new();
    private List<SearchResultItem>? _appsCache;
    private DateTime _appsCachedAt;

    public async Task<List<SearchResultItem>> SearchAsync(string query, CancellationToken ct)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return new List<SearchResultItem>();

        return await Task.Run(() =>
        {
            var results = new List<SearchResultItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 1) Installed apps (Start menu + Store apps)
            foreach (var app in GetApps())
            {
                if (ct.IsCancellationRequested) return results;
                int score = MatchScore(app.Title, query);
                if (score > 0 && seen.Add(app.Target))
                {
                    results.Add(new SearchResultItem
                    {
                        Title = app.Title,
                        Subtitle = app.Subtitle,
                        Target = app.Target,
                        Kind = app.Kind,
                        Score = score + 20, // prefer apps on equal match
                    });
                }
            }

            // 2) Files: try Windows Search Index first, then bounded Known Folders fallback
            if (query.Length >= 2 && !ct.IsCancellationRequested)
            {
                var indexed = QueryWindowsSearchIndex(query, 12, ct);
                if (indexed.Count > 0)
                {
                    foreach (var item in indexed)
                        if (seen.Add(item.Target)) results.Add(item);
                }
                else
                {
                    foreach (var item in FallbackKnownFoldersScan(query, 12, ct))
                        if (seen.Add(item.Target)) results.Add(item);
                }
            }

            return results
                .OrderByDescending(r => r.Score)
                .ThenBy(r => r.Title.Length)
                .Take(14)
                .ToList();
        }, ct);
    }

    /// <summary>Explicit user launch only — never called automatically.</summary>
    public static bool OpenResult(SearchResultItem item)
    {
        try
        {
            if (item.Kind == SearchKind.StoreApp)
            {
                Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + item.Target) { UseShellExecute = true });
                return true;
            }
            if (string.IsNullOrWhiteSpace(item.Target)) return false;
            Process.Start(new ProcessStartInfo(item.Target) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) { Storage.Log(ex); return false; }
    }

    private List<SearchResultItem> GetApps()
    {
        lock (_cacheGate)
        {
            if (_appsCache is not null && (DateTime.UtcNow - _appsCachedAt).TotalMinutes < 5)
                return _appsCache;
        }

        var apps = new List<SearchResultItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Start Menu shortcuts (both user and All Users, resolved via Windows)
        foreach (var dir in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        })
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (string.IsNullOrWhiteSpace(name) || name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase)) continue;
                    if (seen.Add(name))
                    {
                        apps.Add(new SearchResultItem
                        {
                            Title = name,
                            Subtitle = global::DynamicIsland.Core.Loc.T("S_StartMenu_d49f885c4f"),
                            Target = file,
                            Kind = SearchKind.App,
                        });
                    }
                }
            }
            catch { }
        }

        // Microsoft Store / UWP apps via Windows Shell AppsFolder (COM Shell.Application, zero external processes)
        try
        {
            var shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is not null)
            {
                dynamic? shell = Activator.CreateInstance(shellType);
                dynamic? folder = shell?.NameSpace("shell:AppsFolder");
                if (folder is not null)
                {
                    foreach (dynamic item in folder.Items())
                    {
                        string name = item.Name?.ToString() ?? "";
                        string path = item.Path?.ToString() ?? "";
                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                        // Store/UWP AUMIDs contain '!' (e.g. Microsoft.WindowsCalculator_8wekyb3d8bbwe!App)
                        if (path.Contains('!') && seen.Add(name))
                        {
                            apps.Add(new SearchResultItem
                            {
                                Title = name,
                                Subtitle = "Microsoft Store",
                                Target = path,
                                Kind = SearchKind.StoreApp,
                            });
                        }
                    }
                }
            }
        }
        catch { }

        lock (_cacheGate)
        {
            _appsCache = apps;
            _appsCachedAt = DateTime.UtcNow;
        }
        return apps;
    }

    /// <summary>Queries the Windows Search Index via COM ADODB (zero NuGet dependencies).</summary>
    private static List<SearchResultItem> QueryWindowsSearchIndex(string query, int limit, CancellationToken ct)
    {
        var list = new List<SearchResultItem>();
        try
        {
            var connType = Type.GetTypeFromProgID("ADODB.Connection");
            var rsType = Type.GetTypeFromProgID("ADODB.Recordset");
            if (connType is null || rsType is null) return list;

            string safe = query.Replace("'", "''").Replace("%", "").Replace("_", "");
            if (safe.Length == 0) return list;

            dynamic? conn = Activator.CreateInstance(connType);
            dynamic? rs = Activator.CreateInstance(rsType);
            if (conn is null || rs is null) return list;
            try
            {
                conn.ConnectionTimeout = 2;
                conn.CommandTimeout = 2;
                conn.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
                string sql = $"SELECT TOP {limit} System.ItemNameDisplay, System.ItemPathDisplay, System.ItemType FROM SYSTEMINDEX WHERE System.ItemNameDisplay LIKE '%{safe}%'";
                rs.Open(sql, conn);
                while (!rs.EOF && !ct.IsCancellationRequested && list.Count < limit)
                {
                    string name = rs.Fields["System.ItemNameDisplay"]?.Value?.ToString() ?? "";
                    string path = rs.Fields["System.ItemPathDisplay"]?.Value?.ToString() ?? "";
                    string type = rs.Fields["System.ItemType"]?.Value?.ToString() ?? "";
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(path))
                    {
                        bool isDir = type.Equals("Directory", StringComparison.OrdinalIgnoreCase);
                        list.Add(new SearchResultItem
                        {
                            Title = name,
                            Subtitle = Path.GetDirectoryName(path) ?? "",
                            Target = path,
                            Kind = isDir ? SearchKind.Folder : SearchKind.File,
                            Score = MatchScore(name, query),
                        });
                    }
                    rs.MoveNext();
                }
            }
            finally
            {
                try { rs.Close(); } catch { }
                try { conn.Close(); } catch { }
            }
        }
        catch { }
        return list;
    }

    /// <summary>
    /// Bounded fallback scan over Windows-resolved Known Folders (Desktop including OneDrive redirection,
    /// Documents, Downloads, Pictures, Videos). Never hardcodes C:\Users\... paths.
    /// </summary>
    private static List<SearchResultItem> FallbackKnownFoldersScan(string query, int limit, CancellationToken ct)
    {
        var list = new List<SearchResultItem>();
        var folders = ResolveUserKnownFolders();
        var sw = Stopwatch.StartNew();
        int visited = 0;

        foreach (var root in folders)
        {
            if (ct.IsCancellationRequested || sw.ElapsedMilliseconds > 280 || list.Count >= limit) break;
            ScanBounded(root, 0, 3, query, limit, ref visited, sw, ct, list);
        }
        return list;
    }

    private static void ScanBounded(string dir, int depth, int maxDepth, string query, int limit, ref int visited, Stopwatch sw, CancellationToken ct, List<SearchResultItem> results)
    {
        if (depth > maxDepth || visited > 500 || sw.ElapsedMilliseconds > 280 || ct.IsCancellationRequested || results.Count >= limit) return;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                visited++;
                if (visited > 500 || sw.ElapsedMilliseconds > 280 || ct.IsCancellationRequested) return;
                var name = Path.GetFileName(f);
                int score = MatchScore(name, query);
                if (score > 0)
                {
                    results.Add(new SearchResultItem
                    {
                        Title = name,
                        Subtitle = Path.GetDirectoryName(f) ?? "",
                        Target = f,
                        Kind = SearchKind.File,
                        Score = score,
                    });
                    if (results.Count >= limit) return;
                }
            }
            if (depth < maxDepth)
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                {
                    var name = Path.GetFileName(sub);
                    if (name.StartsWith('.') || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) continue;
                    int score = MatchScore(name, query);
                    if (score > 0 && results.Count < limit)
                    {
                        results.Add(new SearchResultItem
                        {
                            Title = name,
                            Subtitle = Path.GetDirectoryName(sub) ?? "",
                            Target = sub,
                            Kind = SearchKind.Folder,
                            Score = score,
                        });
                    }
                    ScanBounded(sub, depth + 1, maxDepth, query, limit, ref visited, sw, ct, results);
                }
            }
        }
        catch { }
    }

    private static List<string> ResolveUserKnownFolders()
    {
        // Known Folder GUIDs: Desktop (handles OneDrive redirection!), Documents, Downloads, Pictures, Videos
        var guids = new[]
        {
            new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Desktop
            new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documents
            new Guid("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
            new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Pictures
            new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Videos
        };
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in guids)
        {
            if (SHGetKnownFolderPath(g, 0, IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
            {
                try
                {
                    var p = Marshal.PtrToStringUni(ptr);
                    if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p) && seen.Add(p))
                        result.Add(p);
                }
                finally { Marshal.FreeCoTaskMem(ptr); }
            }
        }
        return result;
    }

    private static int MatchScore(string text, string query)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (text.Equals(query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (text.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 75;
        int idx = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return idx > 0 && (text[idx - 1] is ' ' or '-' or '_' or '.') ? 55 : 35;
        return 0;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);
}
