using System.Windows.Input;

namespace DynamicIsland.Core;

internal readonly record struct HotkeyBinding(uint Modifiers, Key Key)
{
    public const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_WIN = 8, MOD_NOREPEAT = 0x4000;

    public bool IsEmpty => Key == Key.None;

    public string Format()
    {
        if (IsEmpty) return "";
        var parts = new List<string>(4);
        if ((Modifiers & MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((Modifiers & MOD_ALT) != 0) parts.Add("Alt");
        if ((Modifiers & MOD_SHIFT) != 0) parts.Add("Shift");
        if ((Modifiers & MOD_WIN) != 0) parts.Add("Win");
        parts.Add(FormatKey(Key));
        return string.Join("+", parts);
    }

    public static bool TryParse(string? text, out HotkeyBinding binding)
    {
        binding = default;
        if (string.IsNullOrWhiteSpace(text)) return true; // empty = cleared
        uint mods = 0;
        Key key = Key.None;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToUpperInvariant())
            {
                case "CTRL": case "CONTROL": mods |= MOD_CONTROL; break;
                case "ALT": mods |= MOD_ALT; break;
                case "SHIFT": mods |= MOD_SHIFT; break;
                case "WIN": case "WINDOWS": mods |= MOD_WIN; break;
                default:
                    if (raw.Length == 1 && raw[0] is >= '0' and <= '9')
                        key = Key.D0 + (raw[0] - '0');
                    else if (!Enum.TryParse<Key>(raw, true, out key))
                        return false;
                    break;
            }
        }
        if (key == Key.None || mods == 0) return false;
        binding = new HotkeyBinding(mods, key);
        return true;
    }

    public uint VirtualKey => (uint)KeyInterop.VirtualKeyFromKey(Key);

    private static string FormatKey(Key k) => k switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (k - Key.D0))).ToString(),
        Key.Space => "Space",
        Key.OemTilde => "~",
        _ => k.ToString(),
    };
}

internal static class HotkeyDefaults
{
    public const string Expand = "Ctrl+Alt+I";
    public const string Hide = "Ctrl+Alt+H";
    public const string Translate = "Ctrl+Alt+T";
    public const string Ocr = "Ctrl+Alt+O";
    public const string Search = "Ctrl+Alt+F";
}
