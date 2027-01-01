using System.Text.Json;

namespace DynamicIsland.Core;

internal static class Storage
{
    public static readonly string Dir = ResolveDir();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string ResolveDir()
    {
        var custom = Environment.GetEnvironmentVariable("DI_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Migrate(appData);
    }

    private static string Migrate(string appData)
    {
        var target = Path.Combine(appData, "Capsule");
        var legacy = Path.Combine(appData, "DynamicIsland");
        if (Directory.Exists(target) || !Directory.Exists(legacy)) return target;

        // Copy into a temporary sibling and commit with one rename, so an interrupted
        // copy never leaves a partial data folder that would prevent the next retry.
        var staging = Path.Combine(appData, ".Capsule-migration-" + Guid.NewGuid().ToString("N"));
        try
        {
            int count = CopyDirectory(legacy, staging);
            RewriteShelfPaths(staging, legacy, target);
            File.AppendAllText(Path.Combine(staging, "log.txt"),
                $"{DateTime.Now:s} Migration: copied {count} files from \"{legacy}\" to \"{target}\". The previous folder was kept as a backup.{Environment.NewLine}");
            Directory.Move(staging, target);
            return target;
        }
        catch (Exception ex)
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    foreach (var file in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
                        File.SetAttributes(file, FileAttributes.Normal);
                    Directory.Delete(staging, true);
                }
            }
            catch { }
            if (Directory.Exists(target)) return target;
            // Keep using the original data for this run and retry on the next start.
            try
            {
                File.AppendAllText(Path.Combine(legacy, "log.txt"),
                    $"{DateTime.Now:s} Migration to Capsule failed; using the previous data folder.{Environment.NewLine}{ex}{Environment.NewLine}");
            }
            catch { }
            return legacy;
        }
    }

    private static int CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        int count = 0;
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var info = new FileInfo(file);
            var destination = Path.Combine(target, info.Name);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
            File.SetCreationTimeUtc(destination, info.CreationTimeUtc);
            File.SetLastWriteTimeUtc(destination, info.LastWriteTimeUtc);
            var attributes = info.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.Archive);
            if (attributes != 0) File.SetAttributes(destination, attributes);
            count++;
        }
        foreach (var dir in Directory.EnumerateDirectories(source))
            count += CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        return count;
    }

    // The shelf stores absolute paths, including screenshots saved inside the data folder.
    private static void RewriteShelfPaths(string staging, string legacy, string target)
    {
        var shelf = Path.Combine(staging, "shelf.json");
        if (!File.Exists(shelf)) return;
        try
        {
            var items = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(shelf));
            if (items is null) return;
            bool changed = false;
            var prefix = legacy.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is { } path && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    items[i] = Path.Combine(target, path[prefix.Length..]);
                    changed = true;
                }
            }
            if (changed)
            {
                var attributes = File.GetAttributes(shelf);
                File.SetAttributes(shelf, FileAttributes.Normal);
                File.WriteAllText(shelf, JsonSerializer.Serialize(items, Options));
                File.SetAttributes(shelf, attributes);
            }
        }
        catch (JsonException)
        {
            // Preserve an unreadable shelf exactly as copied; normal loading handles it later.
        }
    }

    public static T Load<T>(string file) where T : new()
    {
        var path = Path.Combine(Dir, file);
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception ex)
        {
            Log(ex);
            // Keep the unreadable file so nothing the user typed is silently lost.
            try { File.Copy(path, path + ".bad", true); } catch { }
        }
        return new T();
    }

    /// <summary>True when the JSON file stores the named property as a non-empty value without the DPAPI prefix.</summary>
    public static bool HasPlaintextSecret(string file, string property)
    {
        try
        {
            var path = Path.Combine(Dir, file);
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
                && v.GetString() is { Length: > 0 } s && !Dpapi.IsProtected(s);
        }
        catch { return false; }
    }

    public static void Save<T>(string file, T value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, file);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, true);
        }
        catch (Exception ex) { Log(ex); }
    }

    public static void Info(string message)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(Path.Combine(Dir, "log.txt"), $"{DateTime.Now:s} {message}{Environment.NewLine}");
        }
        catch (Exception ex) { Log(ex); }
    }

    public static void Log(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var path = Path.Combine(Dir, "log.txt");
            if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
            File.AppendAllText(path, $"{DateTime.Now:s} {ex}{Environment.NewLine}");
        }
        catch { }
    }
}
