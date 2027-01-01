using System.Globalization;
using System.Text.Json;
using System.Windows;

namespace DynamicIsland.Core;

internal static class Loc
{
    public sealed record LanguageInfo(string Code, string CultureName, string NativeName);

    public static readonly LanguageInfo[] Languages =
    {
        new("en", "en-US", "English"),
        new("es", "es-ES", "Español"),
        new("pt", "pt-BR", "Português"),
        new("fr", "fr-FR", "Français"),
        new("de", "de-DE", "Deutsch"),
        new("it", "it-IT", "Italiano"),
        new("tr", "tr-TR", "Türkçe"),
        new("pl", "pl-PL", "Polski"),
        new("ja", "ja-JP", "日本語"),
        new("ko", "ko-KR", "한국어"),
        new("zh-Hans", "zh-CN", "简体中文"),
        new("ru", "ru-RU", ""),
    };

    private static readonly object Sync = new();
    private static readonly Dictionary<string, Dictionary<string, string>> Tables = new();

    private static Dictionary<string, string> Table(string language)
    {
        language = Normalize(language);
        lock (Sync)
        {
            if (Tables.TryGetValue(language, out var table)) return table;
            using var stream = typeof(Loc).Assembly.GetManifestResourceStream("Capsule.Localization." + language + ".json")
                ?? throw new InvalidOperationException("Missing localization resource: " + language);
            table = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
            Tables[language] = table;
            return table;
        }
    }

    public static string Language { get; private set; } = "en";
    public static string Normalize(string? language) =>
        language is not null && Languages.Any(l => l.Code == language) ? language : "en";

    public static CultureInfo Culture =>
        CultureInfo.GetCultureInfo(Languages.First(l => l.Code == Language).CultureName);

    public static string NativeName(string code) =>
        code == "ru" ? R("Native_ru") : Languages.First(l => l.Code == Normalize(code)).NativeName;

    public static string T(string key)
    {
        if (Table(Language).TryGetValue(key, out var value)) return value;
        return Table("en").TryGetValue(key, out var fallback) ? fallback : key;
    }

    public static string F(string key, params object?[] args)
    {
        try { return string.Format(Culture, T(key), args); }
        catch (FormatException)
        {
            return string.Format(Culture, Table("en").TryGetValue(key, out var fallback) ? fallback : key, args);
        }
    }

    /// <summary>Constant Russian aliases used to recognise input and other applications.</summary>
    public static string R(string key) => Table("ru").TryGetValue(key, out var value) ? value : "";

    private static Dictionary<string, string>? _reverse;
    public static string FromEnglish(string value)
    {
        lock (Sync)
        {
            if (_reverse is null)
            {
                _reverse = new(StringComparer.Ordinal);
                foreach (var pair in Table("en"))
                    if (!pair.Key.StartsWith("Alias_", StringComparison.Ordinal))
                        _reverse.TryAdd(pair.Value, pair.Key);
            }
        }
        return _reverse.TryGetValue(value, out var key) ? T(key) : value;
    }

    public static string Country(string code)
    {
        code = code.ToUpperInvariant();
        if (Table(Language).TryGetValue("Country_" + code, out var translated)) return translated;
        try { return new RegionInfo(code).EnglishName; }
        catch { return code; }
    }

    public static string FileCountUnit(int count)
    {
        int m10 = count % 10, m100 = count % 100;
        if (Language is "ru" or "pl")
        {
            if (Language == "ru" && m10 == 1 && m100 != 11) return T("FilesOne");
            if (Language == "pl" && count == 1) return T("FilesOne");
            if (m10 is >= 2 and <= 4 && m100 is < 12 or > 14) return T("FilesFew");
            return T("FilesMany");
        }
        return T(count == 1 ? "FilesOne" : "FilesMany");
    }

    public static string Duration(int seconds) =>
        seconds < 60 ? $"{seconds} {T("Sec")}" :
        seconds < 3600 ? $"{seconds / 60} {T("Min")}" :
        $"{seconds / 3600} {T("Hour")} {seconds / 60 % 60} {T("Min")}";

    /// <summary>Publishes every string as a resource "L.Key" so XAML uses the selected language.</summary>
    public static void Apply(string language)
    {
        Language = Normalize(language);
        if (Application.Current is null) return;
        foreach (var key in Table("en").Keys) Application.Current.Resources["L." + key] = T(key);
    }
}
