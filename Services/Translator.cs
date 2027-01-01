using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland.Services;

/// <summary>Free Google translate endpoint (no key). The text leaves the PC, so callers skip private clipboard data.</summary>
public static class Translator
{
    public const int MaxLength = 3000;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    public static bool IsCyrillic(string text)
    {
        int cyr = 0, letters = 0;
        foreach (var c in text)
        {
            if (!char.IsLetter(c)) continue;
            letters++;
            if (c is >= '\u0400' and <= '\u04FF') cyr++;
        }
        return letters > 0 && cyr * 3 >= letters;
    }

    /// <summary>
    /// Whether a copied text is worth sending for automatic translation: foreign prose or a plain word.
    /// Links, paths, code, keys and passwords are left alone (and never leave the PC).
    /// </summary>
    public static bool LooksForeign(string text)
    {
        var t = text.Trim();
        if (t.Length < 2 || t.Length > 1500 || IsCyrillic(t) || !t.Any(char.IsLetter)) return false;
        if (Regex.IsMatch(t, @"://|www\.|\S@\S|\\|[{}<>=;|$]|^[A-Za-z]:|^/|--\w")) return false;
        var words = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        // Tokens with digits, inner capitals or symbols look like secrets or identifiers.
        if (words.Any(w => w.Length > 30 || Regex.IsMatch(w, @"\p{L}.*\d|\d.*\p{L}|\p{Ll}\p{Lu}|_"))) return false;
        return words.Length > 1 || Regex.IsMatch(t, @"^\p{L}[\p{Ll}'’-]{1,29}[.!?]?$");
    }

    /// <summary>Returns null when the service cannot be reached or answers with something unexpected.</summary>
    public static async Task<string?> TranslateAsync(string text, CancellationToken cancel = default)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (text.Length > MaxLength) text = text[..MaxLength];
        var targetLanguage = DynamicIsland.Core.Loc.Language == "zh-Hans" ? "zh-CN" : DynamicIsland.Core.Loc.Language;
        var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl=" + targetLanguage + "&dt=t";
        try
        {
            using var response = text.Length <= 600
                ? await Http.GetAsync(url + "&q=" + Uri.EscapeDataString(text), cancel)
                : await Http.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string> { ["q"] = text }), cancel);
            if (!response.IsSuccessStatusCode) return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancel));
            var result = new StringBuilder();
            foreach (var part in json.RootElement[0].EnumerateArray())
                if (part[0].ValueKind == JsonValueKind.String) result.Append(part[0].GetString());
            return result.Length > 0 ? result.ToString() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or IndexOutOfRangeException) { return null; }
    }
}
