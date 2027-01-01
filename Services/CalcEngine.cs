using System.Net.Http;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>Live calculator: arithmetic with percentages, currency and unit conversion.</summary>
internal static class CalcEngine
{
    public sealed record Result(bool Ok, string Text, string Detail = "");

    // ---------- currency rates: USD per one unit ----------

    private sealed class RateCache
    {
        public DateTime FetchedUtc { get; set; }
        public string Source { get; set; } = "";
        public Dictionary<string, double> Values { get; set; } = new();
    }

    private static RateCache? _rates;
    private static Task? _loading;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    public static event Action? RatesUpdated;

    public static bool RatesReady => _rates is { Values.Count: > 0 };

    /// <summary>Loads cached rates from disk and refreshes them in the background when older than 6 hours.</summary>
    public static void EnsureRates()
    {
        if (_rates is null)
        {
            try
            {
                var path = Path.Combine(Storage.Dir, "rates.json");
                if (File.Exists(path)) _rates = JsonSerializer.Deserialize<RateCache>(File.ReadAllText(path));
            }
            catch { }
        }
        if (_rates is { } r && DateTime.UtcNow - r.FetchedUtc < TimeSpan.FromHours(6) && r.Values.Count > 0) return;
        if (_loading is { IsCompleted: false }) return;
        _loading = Task.Run(FetchAsync);
    }

    private static async Task FetchAsync()
    {
        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["USD"] = 1 };
        string source = "";
        try
        {
            var json = await Http.GetStringAsync("https://open.er-api.com/v6/latest/USD");
            using var doc = JsonDocument.Parse(json);
            foreach (var v in doc.RootElement.GetProperty("rates").EnumerateObject())
                if (v.Value.GetDouble() > 0) values[v.Name] = 1 / v.Value.GetDouble();
            source = "open.er-api.com";
        }
        catch { }
        if (values.Count > 1)
        {
            _rates = new RateCache { FetchedUtc = DateTime.UtcNow, Source = source, Values = values };
            try
            {
                Directory.CreateDirectory(Storage.Dir);
                File.WriteAllText(Path.Combine(Storage.Dir, "rates.json"), JsonSerializer.Serialize(_rates));
            }
            catch { }
            RatesUpdated?.Invoke();
        }
    }

    public static string RatesInfo => _rates is { Values.Count: > 1 } r
        ? $"{r.Source}, {r.FetchedUtc.ToLocalTime().ToString("d MMM HH:mm", Loc.Culture)}"
        : "";

    // ---------- vocabulary ----------

    private static readonly Dictionary<string, string> Currencies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["$"] = "USD", ["usd"] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc7")] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc8")] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc9")] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc10")] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc11")] = "USD", [global::DynamicIsland.Core.Loc.R("Alias_Calc12")] = "USD", ["dollar"] = "USD", ["dollars"] = "USD",
        ["€"] = "EUR", ["eur"] = "EUR", [global::DynamicIsland.Core.Loc.R("Alias_Calc13")] = "EUR", ["euro"] = "EUR", ["euros"] = "EUR",
        ["₽"] = "RUB", ["rub"] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc14")] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc15")] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc16")] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc17")] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc18")] = "RUB", [global::DynamicIsland.Core.Loc.R("Alias_Calc19")] = "RUB", ["rur"] = "RUB", ["ruble"] = "RUB", ["rubles"] = "RUB",
        ["cny"] = "CNY", [global::DynamicIsland.Core.Loc.R("Alias_Calc20")] = "CNY", [global::DynamicIsland.Core.Loc.R("Alias_Calc21")] = "CNY", [global::DynamicIsland.Core.Loc.R("Alias_Calc22")] = "CNY", ["yuan"] = "CNY", ["¥"] = "CNY",
        ["£"] = "GBP", ["gbp"] = "GBP", [global::DynamicIsland.Core.Loc.R("Alias_Calc23")] = "GBP", [global::DynamicIsland.Core.Loc.R("Alias_Calc24")] = "GBP", [global::DynamicIsland.Core.Loc.R("Alias_Calc25")] = "GBP", ["pound"] = "GBP", ["pounds"] = "GBP",
        ["kzt"] = "KZT", [global::DynamicIsland.Core.Loc.R("Alias_Calc26")] = "KZT", ["₸"] = "KZT",
        ["try"] = "TRY", [global::DynamicIsland.Core.Loc.R("Alias_Calc27")] = "TRY", [global::DynamicIsland.Core.Loc.R("Alias_Calc28")] = "TRY", ["₺"] = "TRY",
    };

    private static readonly Dictionary<string, string> Symbols = new() { ["USD"] = "$", ["EUR"] = "€", ["RUB"] = "₽", ["GBP"] = "£", ["CNY"] = "¥", ["KZT"] = "₸", ["TRY"] = "₺" };

    private enum Kind { Length, Weight, Data, Temp }

    // factor to the base unit: metre, gram, byte
    private static readonly Dictionary<string, (Kind Kind, double Factor)> Units = new(StringComparer.OrdinalIgnoreCase)
    {
        [global::DynamicIsland.Core.Loc.R("Alias_Calc29")] = (Kind.Length, 0.001), ["mm"] = (Kind.Length, 0.001),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc30")] = (Kind.Length, 0.01), ["cm"] = (Kind.Length, 0.01),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc31")] = (Kind.Length, 1), ["m"] = (Kind.Length, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc32")] = (Kind.Length, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc33")] = (Kind.Length, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc34")] = (Kind.Length, 1),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc35")] = (Kind.Length, 1000), ["km"] = (Kind.Length, 1000),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc36")] = (Kind.Length, 0.0254), [global::DynamicIsland.Core.Loc.R("Alias_Calc37")] = (Kind.Length, 0.0254), [global::DynamicIsland.Core.Loc.R("Alias_Calc38")] = (Kind.Length, 0.0254), ["in"] = (Kind.Length, 0.0254), ["inch"] = (Kind.Length, 0.0254), ["inches"] = (Kind.Length, 0.0254), ["\""] = (Kind.Length, 0.0254),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc39")] = (Kind.Length, 0.3048), [global::DynamicIsland.Core.Loc.R("Alias_Calc40")] = (Kind.Length, 0.3048), [global::DynamicIsland.Core.Loc.R("Alias_Calc41")] = (Kind.Length, 0.3048), ["ft"] = (Kind.Length, 0.3048), ["feet"] = (Kind.Length, 0.3048),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc42")] = (Kind.Weight, 1), ["g"] = (Kind.Weight, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc43")] = (Kind.Weight, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc44")] = (Kind.Weight, 1),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc45")] = (Kind.Weight, 1000), ["kg"] = (Kind.Weight, 1000),
        ["lb"] = (Kind.Weight, 453.59237), ["lbs"] = (Kind.Weight, 453.59237), [global::DynamicIsland.Core.Loc.R("Alias_Calc46")] = (Kind.Weight, 453.59237),
        ["oz"] = (Kind.Weight, 28.349523125),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc47")] = (Kind.Data, 1), ["b"] = (Kind.Data, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc48")] = (Kind.Data, 1),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc49")] = (Kind.Data, 1024), ["kb"] = (Kind.Data, 1024), ["kib"] = (Kind.Data, 1024),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc50")] = (Kind.Data, 1024 * 1024), ["mb"] = (Kind.Data, 1024 * 1024), ["mib"] = (Kind.Data, 1024 * 1024),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc51")] = (Kind.Data, 1024L * 1024 * 1024), ["gb"] = (Kind.Data, 1024L * 1024 * 1024), ["gib"] = (Kind.Data, 1024L * 1024 * 1024),
        [global::DynamicIsland.Core.Loc.R("Alias_Calc52")] = (Kind.Data, 1024L * 1024 * 1024 * 1024), ["tb"] = (Kind.Data, 1024L * 1024 * 1024 * 1024), ["tib"] = (Kind.Data, 1024L * 1024 * 1024 * 1024),
        ["c"] = (Kind.Temp, 0), ["°c"] = (Kind.Temp, 0), [global::DynamicIsland.Core.Loc.R("Alias_Calc53")] = (Kind.Temp, 0), [global::DynamicIsland.Core.Loc.R("Alias_Calc54")] = (Kind.Temp, 0),
        ["f"] = (Kind.Temp, 1), ["°f"] = (Kind.Temp, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc55")] = (Kind.Temp, 1), [global::DynamicIsland.Core.Loc.R("Alias_Calc56")] = (Kind.Temp, 1),
    };

    private static readonly Regex ConvertRx = new(
        global::DynamicIsland.Core.Loc.R("Alias_CalcConvert"),
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AmountCurRx = new(
        @"^\s*(?<sym>[$€₽£¥₸₺])?\s*(?<n>[-+]?\d+(?:[.,]\d+)?)\s*(?<cur>[^\d\s]+)?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string Format(double v)
    {
        if (double.IsNaN(v) || double.IsInfinity(v)) return "—";
        double a = Math.Abs(v);
        string s = a != 0 && (a >= 1e12 || a < 1e-6)
            ? v.ToString("0.######e+0", CultureInfo.InvariantCulture)
            : Math.Round(v, 6).ToString("#,0.######", Loc.Culture);
        return s.Replace('\u00A0', ' ').Replace('\u202F', ' ');
    }

    private static string FormatMoney(double v) => Math.Abs(v) >= 1e12 ? Format(v) : Math.Round(v, 2).ToString("#,0.##", Loc.Culture).Replace('\u00A0', ' ').Replace('\u202F', ' ');

    private static double Num(string s) => double.Parse(s.Replace(',', '.'), CultureInfo.InvariantCulture);

    /// <summary>Evaluates one line. Returns Ok=false with an empty text while the input is incomplete.</summary>
    public static Result Evaluate(string input, string defaultCurrency)
    {
        var text = (input ?? "").Trim();
        if (text.Length == 0) return new Result(false, "");
        try
        {
            if (TryConvert(text, defaultCurrency) is { } converted) return converted;
            var expr = Normalize(text);
            if (expr is null) return new Result(false, "");
            var p = new Parser(expr);
            double value = p.ParseExpression();
            p.SkipSpaces();
            if (!p.AtEnd) return new Result(false, "");
            if (double.IsNaN(value)) return new Result(false, "—");
            return new Result(true, Format(value));
        }
        catch (DivideByZeroException) { return new Result(false, global::DynamicIsland.Core.Loc.T("S_DivisionByZero_50a314209c")); }
        catch { return new Result(false, ""); }
    }

    private static Result? TryConvert(string text, string defaultCurrency)
    {
        var m = ConvertRx.Match(text);
        if (m.Success)
        {
            double n = Num(m.Groups["n"].Value);
            string from = m.Groups["from"].Value.TrimEnd('.'), to = m.Groups["to"].Value.TrimEnd('.');
            if (Currencies.TryGetValue(from, out var cf) && Currencies.TryGetValue(to, out var ct)) return Currency(n, cf, ct);
            if (Units.TryGetValue(from, out var uf) && Units.TryGetValue(to, out var ut) && uf.Kind == ut.Kind) return Unit(n, from, to, uf, ut);
            return null;
        }
        // "50$" / "100 eur": convert into the default target currency.
        var a = AmountCurRx.Match(text);
        if (a.Success && (a.Groups["cur"].Success || a.Groups["sym"].Success))
        {
            string word = a.Groups["sym"].Success ? a.Groups["sym"].Value : a.Groups["cur"].Value.TrimEnd('.');
            if (a.Groups["sym"].Success && a.Groups["cur"].Success) return null;
            if (Currencies.TryGetValue(word, out var cf))
            {
                string target = cf == defaultCurrency ? (cf == "USD" ? "EUR" : "USD") : defaultCurrency;
                return Currency(Num(a.Groups["n"].Value), cf, target);
            }
        }
        return null;
    }

    private static Result Currency(double n, string from, string to)
    {
        EnsureRates();
        if (_rates is not { Values.Count: > 1 } r || !r.Values.TryGetValue(from, out var rf) || !r.Values.TryGetValue(to, out var rt))
            return new Result(false, global::DynamicIsland.Core.Loc.T("S_UploadingCourses_80095ffdb5"));
        double value = n * rf / rt;
        string sym = Symbols.GetValueOrDefault(to, to);
        return new Result(true, $"{FormatMoney(value)} {sym}", $"{Format(n)} {from} = {FormatMoney(value)} {to} · 1 {from} = {Format(rf / rt)} {to}");
    }

    private static Result Unit(double n, string fromName, string toName, (Kind Kind, double Factor) from, (Kind Kind, double Factor) to)
    {
        double value;
        if (from.Kind == Kind.Temp)
        {
            if (from.Factor == to.Factor) value = n;
            else value = from.Factor == 0 ? n * 9 / 5 + 32 : (n - 32) * 5 / 9;
        }
        else value = n * from.Factor / to.Factor;
        return new Result(true, $"{Format(value)} {toName}", $"{Format(n)} {fromName} → {toName}");
    }

    // ---------- arithmetic ----------

    private static string? Normalize(string text)
    {
        var s = text.ToLowerInvariant()
            .Replace('×', '*').Replace(global::DynamicIsland.Core.Loc.R("Alias_Multiplication")[0], 'x').Replace('÷', '/').Replace('−', '-').Replace('–', '-')
            .Replace("sqrt", "√").Replace(global::DynamicIsland.Core.Loc.R("Alias_Calc58"), "√").Replace(global::DynamicIsland.Core.Loc.R("Alias_Calc59"), "√");
        // "15% of 3200" / "15% of 3200"
        s = Regex.Replace(s, global::DynamicIsland.Core.Loc.R("Alias_CalcPercent"), "$1% * ");
        s = s.Replace("√", "sqrt");
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if (char.IsWhiteSpace(c) || c == '\u00A0') continue;
            if (c == ',') { sb.Append('.'); continue; }
            if (c == 'x' || c == '·') { sb.Append('*'); continue; }
            if ("0123456789.+-*/^%()".Contains(c) || sb.Length >= 0 && "sqrt".Contains(c)) sb.Append(c);
            else return null;
        }
        return sb.ToString();
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        public Parser(string s) => _s = s;
        public bool AtEnd => _i >= _s.Length;
        public void SkipSpaces() { }

        private char Peek => _i < _s.Length ? _s[_i] : '\0';

        // expr := term (('+'|'-') term)*   — a term that is a bare percentage is relative to the left side
        public double ParseExpression()
        {
            double left = ParseTerm();
            while (Peek is '+' or '-')
            {
                char op = _s[_i++];
                int start = _i;
                double right = ParseTerm();
                bool percent = _i > start && _s[_i - 1] == '%' && IsBarePercent(_s[start.._i]);
                if (percent) right = left * right;
                left = op == '+' ? left + right : left - right;
            }
            return left;
        }

        private static bool IsBarePercent(string t) => Regex.IsMatch(t, @"^\d+(?:\.\d+)?%$");

        private double ParseTerm()
        {
            double left = ParsePower();
            while (Peek is '*' or '/')
            {
                char op = _s[_i++];
                double right = ParsePower();
                if (op == '*') left *= right;
                else
                {
                    if (right == 0) throw new DivideByZeroException();
                    left /= right;
                }
            }
            return left;
        }

        private double ParsePower()
        {
            double b = ParseUnary();
            if (Peek == '^')
            {
                _i++;
                double e = ParsePower();
                return Math.Pow(b, e);
            }
            return b;
        }

        private double ParseUnary()
        {
            if (Peek == '-') { _i++; return -ParseUnary(); }
            if (Peek == '+') { _i++; return ParseUnary(); }
            return ParsePostfix();
        }

        private double ParsePostfix()
        {
            double v = ParsePrimary();
            while (Peek == '%') { _i++; v /= 100; }
            return v;
        }

        private double ParsePrimary()
        {
            if (_s.AsSpan(_i).StartsWith("sqrt"))
            {
                _i += 4;
                double arg;
                if (Peek == '(') { _i++; arg = ParseExpression(); if (Peek != ')') throw new FormatException(); _i++; }
                else arg = ParseUnary();
                return Math.Sqrt(arg);
            }
            if (Peek == '(')
            {
                _i++;
                double v = ParseExpression();
                if (Peek != ')') throw new FormatException();
                _i++;
                return v;
            }
            int start = _i;
            while (char.IsDigit(Peek) || Peek == '.') _i++;
            if (_i == start) throw new FormatException();
            return double.Parse(_s[start.._i], CultureInfo.InvariantCulture);
        }
    }
}
