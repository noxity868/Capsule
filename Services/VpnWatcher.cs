using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace DynamicIsland.Services;

public sealed record VpnState(bool On, string Country, string Ip);

/// <summary>Detects VPN network adapters and reads the public exit address from api.country.is.</summary>
internal static class VpnWatcher
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    public static async Task<VpnState?> ReadAsync()
    {
        if (!NetworkInterface.GetIsNetworkAvailable()) return null;
        try
        {
            using var json = JsonDocument.Parse(await Http.GetStringAsync("https://api.country.is/"));
            var country = json.RootElement.GetProperty("country").GetString() ?? "";
            var ip = json.RootElement.TryGetProperty("ip", out var i) ? i.GetString() ?? "" : "";
            if (country.Length == 0) return null;
            bool connected = NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            {
                if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) return false;
                var description = (n.Name + " " + n.Description).ToLowerInvariant();
                return new[] { "vpn", "wireguard", "openvpn", "wintun", "tap-windows", "tailscale", "zerotier", "amnezia" }
                    .Any(marker => description.Contains(marker)) || n.NetworkInterfaceType == NetworkInterfaceType.Ppp;
            });
            return new VpnState(connected, country.ToUpperInvariant(), ip);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    public static string CountryName(string code, bool en)
    {
        try { return DynamicIsland.Core.Loc.Country(code); }
        catch { return code; }
    }

    /// <summary>Regional indicator symbols; Windows draws them as letters, other systems as a flag.</summary>
    public static string Flag(string code) => code.Length == 2
        ? string.Concat(code.ToUpperInvariant().Select(c => char.ConvertFromUtf32(0x1F1E6 + c - 'A'))) : "";
}
