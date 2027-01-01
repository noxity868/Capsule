using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

internal sealed record LyricLine(TimeSpan At, string Text);
/// <summary>Synced is true when the lines carry real time stamps.</summary>
internal sealed record SongLyrics(List<LyricLine> Lines, bool Synced);

/// <summary>Free lyrics from lrclib.net. Only the track title, artist and length are sent.</summary>
internal static class Lyrics
{
    private static readonly HttpClient Http = Create();
    private static readonly Dictionary<string, SongLyrics?> Cache = new();

    private static HttpClient Create()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12), BaseAddress = new Uri("https://lrclib.net/") };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Capsule/3.8.0");
        return client;
    }

    public static async Task<SongLyrics?> GetAsync(string artist, string title, TimeSpan duration)
    {
        var (a, t) = Clean(artist, title);
        if (t.Length == 0) return null;
        var key = a + "|" + t;
        if (Cache.TryGetValue(key, out var cached)) return cached;
        try
        {
            SongLyrics? found = null;
            var query = $"track_name={Uri.EscapeDataString(t)}&artist_name={Uri.EscapeDataString(a)}";
            var seconds = (int)duration.TotalSeconds;
            if (a.Length > 0 && seconds > 0)
            {
                using var exact = await Http.GetAsync($"api/get?{query}&duration={seconds}");
                if (exact.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await exact.Content.ReadAsStringAsync());
                    found = Read(doc.RootElement);
                }
            }
            if (found is null)
            {
                using var search = await Http.GetAsync("api/search?" + query);
                search.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await search.Content.ReadAsStringAsync());
                var hits = doc.RootElement.EnumerateArray()
                    .Where(h => seconds <= 0 || !h.TryGetProperty("duration", out var d) || d.ValueKind != JsonValueKind.Number || Math.Abs(d.GetDouble() - seconds) < 8)
                    .Select(Read).Where(x => x is not null).ToList();
                found = hits.FirstOrDefault(x => x!.Synced) ?? hits.FirstOrDefault();
            }
            if (Cache.Count > 60) Cache.Clear();
            Cache[key] = found;
            return found;
        }
        catch (Exception ex) { Core.Storage.Log(ex); return null; } // offline: try again next time
    }

    private static (string Artist, string Title) Clean(string artist, string title)
    {
        title = Regex.Replace(title, global::DynamicIsland.Core.Loc.R("Alias_LyricsTags"), "", RegexOptions.IgnoreCase).Trim();
        artist = Regex.Replace(artist, @"\s*-\s*Topic$|VEVO$", "", RegexOptions.IgnoreCase).Trim();
        // Browser videos usually come as "Artist - Song" with the channel name as artist.
        var parts = title.Split(new[] { " - ", " — ", " – " }, 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2) return (parts[0], parts[1]);
        return (artist, title);
    }

    private static SongLyrics? Read(JsonElement e)
    {
        static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        if (Text(e, "syncedLyrics") is { Length: > 0 } synced)
        {
            var lines = Parse(synced);
            if (lines.Count > 0) return new SongLyrics(lines, true);
        }
        if (Text(e, "plainLyrics") is { Length: > 0 } plain)
            return new SongLyrics(plain.Split('\n').Select(l => new LyricLine(TimeSpan.Zero, l.Trim())).Where(l => l.Text.Length > 0).ToList(), false);
        return null;
    }

    internal static List<LyricLine> Parse(string lrc)
    {
        var lines = new List<LyricLine>();
        var tsRx = new Regex(@"\[(\d+):(\d+(?:\.\d+)?)\]", RegexOptions.Compiled);
        foreach (var raw in lrc.Split('\n'))
        {
            var trimmed = raw.Trim();
            var matches = tsRx.Matches(trimmed);
            if (matches.Count == 0) continue;
            var text = tsRx.Replace(trimmed, "").Trim();
            if (text.Length == 0) text = "♪";
            foreach (Match m in matches)
            {
                var at = TimeSpan.FromMinutes(int.Parse(m.Groups[1].Value)) + TimeSpan.FromSeconds(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
                lines.Add(new LyricLine(at, text));
            }
        }
        return lines.OrderBy(l => l.At).ToList();
    }
}
