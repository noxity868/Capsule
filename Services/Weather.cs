using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace DynamicIsland.Services;

public sealed record WeatherNow(double Temperature, int Code, string City);
public sealed record WeatherHour(DateTime Time, double Temperature, int Code, int RainProb, double PrecipMm);
public sealed record WeatherDay(DateTime Date, double TempMin, double TempMax, int Code, int RainProbMax);
public sealed record RainAlert(string EventKey, DateTime At, int RainProb, int Code);
public sealed record WeatherForecast(WeatherNow Now, IReadOnlyList<WeatherHour> HourlyToday, WeatherDay? Tomorrow, RainAlert? UpcomingRain);

/// <summary>Open-Meteo, free and without a key. The city is typed by the user (IP lookup would report the VPN exit).</summary>
public static class Weather
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<WeatherNow?> ReadAsync(string city, string language)
    {
        var f = await ReadForecastAsync(city, language);
        return f?.Now;
    }

    public static async Task<WeatherForecast?> ReadForecastAsync(string city, string language)
    {
        try
        {
            city = (city ?? "").Trim();
            if (city.Length == 0) return null;
            using var geo = JsonDocument.Parse(await Http.GetStringAsync(
                "https://geocoding-api.open-meteo.com/v1/search?count=1&language=" + (language == "zh-Hans" ? "zh" : language) + "&name=" + Uri.EscapeDataString(city)));
            if (!geo.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
            var first = results[0];
            double lat = first.GetProperty("latitude").GetDouble();
            double lon = first.GetProperty("longitude").GetDouble();
            var name = first.GetProperty("name").GetString() ?? city;
            var url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={lat}&longitude={lon}&current=temperature_2m,weather_code&hourly=temperature_2m,weather_code,precipitation_probability,precipitation&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=2&timezone=auto");
            using var json = JsonDocument.Parse(await Http.GetStringAsync(url));
            var root = json.RootElement;
            var current = root.GetProperty("current");
            var now = new WeatherNow(current.GetProperty("temperature_2m").GetDouble(), current.GetProperty("weather_code").GetInt32(), name);

            var localNow = DateTime.Now;
            var today = localNow.Date;
            var hourly = new List<WeatherHour>();
            RainAlert? rainAlert = null;

            if (root.TryGetProperty("hourly", out var h))
            {
                var times = h.GetProperty("time");
                var temps = h.GetProperty("temperature_2m");
                var codes = h.GetProperty("weather_code");
                var probs = h.GetProperty("precipitation_probability");
                var precips = h.GetProperty("precipitation");
                int n = times.GetArrayLength();
                for (int i = 0; i < n; i++)
                {
                    if (!DateTime.TryParse(times[i].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)) continue;
                    double t = temps[i].GetDouble();
                    int code = codes[i].GetInt32();
                    int prob = probs[i].ValueKind == JsonValueKind.Number ? probs[i].GetInt32() : 0;
                    double mm = precips[i].ValueKind == JsonValueKind.Number ? precips[i].GetDouble() : 0;

                    if (dt >= localNow.AddMinutes(-30) && (dt.Date == today || hourly.Count < 8))
                    {
                        if (hourly.Count < 12)
                            hourly.Add(new WeatherHour(dt, t, code, prob, mm));
                    }

                    // Rain warning: check upcoming rain within the next 2 hours (not already raining right now).
                    if (rainAlert is null && dt > localNow && dt <= localNow.AddHours(2) && !IsRainCode(now.Code))
                    {
                        if (IsRainCode(code) || prob >= 55 || mm >= 0.4)
                        {
                            // Event key groups into 3-hour blocks so we warn at most once per rain event.
                            string key = $"{dt:yyyy-MM-dd}-{dt.Hour / 3}";
                            rainAlert = new RainAlert(key, dt, prob, code);
                        }
                    }
                }
            }

            WeatherDay? tomorrow = null;
            if (root.TryGetProperty("daily", out var d))
            {
                var dTimes = d.GetProperty("time");
                if (dTimes.GetArrayLength() >= 2 &&
                    DateTime.TryParse(dTimes[1].GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var tDate))
                {
                    tomorrow = new WeatherDay(
                        tDate,
                        d.GetProperty("temperature_2m_min")[1].GetDouble(),
                        d.GetProperty("temperature_2m_max")[1].GetDouble(),
                        d.GetProperty("weather_code")[1].GetInt32(),
                        d.GetProperty("precipitation_probability_max")[1].ValueKind == JsonValueKind.Number
                            ? d.GetProperty("precipitation_probability_max")[1].GetInt32() : 0);
                }
            }

            return new WeatherForecast(now, hourly, tomorrow, rainAlert);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException) { return null; }
    }

    public static bool IsRainCode(int code) =>
        code is (>= 51 and <= 67) or (>= 80 and <= 82) or >= 95;

    public static string Glyph(int code) => code switch
    {
        0 => "☀",
        1 or 2 => "⛅",
        3 => "☁",
        45 or 48 => "🌫",
        >= 51 and <= 67 or >= 80 and <= 82 => "🌧",
        >= 71 and <= 77 or 85 or 86 => "❄",
        >= 95 => "⛈",
        _ => "☁",
    };

    public static string Describe(int code, bool en) => code switch
    {
        0 => global::DynamicIsland.Core.Loc.T("S_Clear_168cbb2ea5"),
        1 or 2 => global::DynamicIsland.Core.Loc.T("S_PartlyCloudy_1663506e11"),
        3 => global::DynamicIsland.Core.Loc.T("S_Overcast_7b77c51fb1"),
        45 or 48 => global::DynamicIsland.Core.Loc.T("S_Fog_dfebbda7af"),
        >= 51 and <= 57 => global::DynamicIsland.Core.Loc.T("S_Drizzle_e5b43dc70c"),
        >= 61 and <= 67 or >= 80 and <= 82 => global::DynamicIsland.Core.Loc.T("S_Rain_fbec17cb2f"),
        >= 71 and <= 77 or 85 or 86 => global::DynamicIsland.Core.Loc.T("S_Snow_b94e9f3d7e"),
        >= 95 => global::DynamicIsland.Core.Loc.T("S_Thunderstorm_f35ce8f01a"),
        _ => "",
    };
}
