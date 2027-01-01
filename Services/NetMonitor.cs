using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DynamicIsland.Core;

namespace DynamicIsland.Services;

/// <summary>v3.5.0 / v3.6.0: live download/upload speed (1 s deltas) and real internet latency (TCP RTT with ICMP fallback).</summary>
internal sealed class NetMonitor
{
    private static readonly (string Host, int Port)[] TcpEndpoints =
    {
        ("1.1.1.1", 443),
        ("8.8.8.8", 443),
        ("9.9.9.9", 443),
    };

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Dictionary<string, (long Down, long Up)> _last = new();
    private double _lastAt;
    private int _pinging;
    private DateTime _lastPing = DateTime.MinValue;

    public double Down { get; private set; }
    public double Up { get; private set; }
    public bool HasSpeed { get; private set; }
    /// <summary>Last real internet round-trip in ms (>= 1); null = no reply or local 0 ms proxy.</summary>
    public int? PingMs { get; private set; }
    public bool PingMeasured { get; private set; }

    public void SampleSpeed()
    {
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                            && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel).ToList();
            var routed = all.Where(n => { try { return n.GetIPProperties().GatewayAddresses.Any(g => g.Address is { } a && !a.Equals(System.Net.IPAddress.Any) && !a.Equals(System.Net.IPAddress.IPv6Any)); } catch { return false; } }).ToList();
            var now = new Dictionary<string, (long, long)>();
            foreach (var n in routed.Count > 0 ? routed : all)
            {
                try { var s = n.GetIPStatistics(); now[n.Id] = (s.BytesReceived, s.BytesSent); } catch { }
            }
            double at = _clock.Elapsed.TotalSeconds, seconds = at - _lastAt;
            double down = 0, up = 0;
            foreach (var (id, v) in now)
                if (_last.TryGetValue(id, out var old)) { down += Math.Max(0, v.Item1 - old.Down); up += Math.Max(0, v.Item2 - old.Up); }
            bool first = _lastAt == 0 || seconds <= 0 || seconds > 10;
            _last = now; _lastAt = at;
            if (!first) { Down = down / seconds; Up = up / seconds; HasSpeed = true; }
        }
        catch { }
    }

    /// <summary>
    /// Starts a latency probe if the previous one is older than minIntervalSeconds. Never blocks the UI.
    /// Uses TCP SYN/SYN-ACK RTT first so VPNs/routers that locally answer ICMP echo with 0 ms cannot fake latency.
    /// </summary>
    public void MaybePing(double minIntervalSeconds = 5.0)
    {
        if ((DateTime.UtcNow - _lastPing).TotalSeconds < minIntervalSeconds) return;
        if (Interlocked.CompareExchange(ref _pinging, 1, 0) != 0) return;
        _lastPing = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            int? result = null;
            try
            {
                // 1) TCP connect RTT to public endpoints (real end-to-end handshake).
                foreach (var (host, port) in TcpEndpoints)
                {
                    var rtt = await MeasureTcpRttAsync(host, port, 1500);
                    if (rtt is >= 1) { result = rtt; break; }
                }
                // 2) ICMP fallback only if TCP failed; reject 0 ms replies from local proxies.
                if (result is null)
                {
                    using var ping = new Ping();
                    foreach (var host in new[] { "8.8.8.8", "1.1.1.1", "9.9.9.9" })
                    {
                        try
                        {
                            var reply = await ping.SendPingAsync(host, 1500);
                            if (reply.Status == IPStatus.Success && reply.RoundtripTime >= 1)
                            {
                                result = (int)reply.RoundtripTime;
                                break;
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally { PingMs = result; PingMeasured = true; Interlocked.Exchange(ref _pinging, 0); }
        });
    }

    private static async Task<int?> MeasureTcpRttAsync(string host, int port, int timeoutMs)
    {
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(timeoutMs);
            var sw = Stopwatch.StartNew();
            await tcp.ConnectAsync(host, port, cts.Token);
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds;
            if (ms < 1.0) return null; // impossible for a real public internet round-trip
            return (int)Math.Round(ms);
        }
        catch { return null; }
    }

    public static string Speed(double bytes)
    {
        bool en = Loc.Language == "en";
        if (bytes >= 1024 * 1024) return (bytes / 1024 / 1024).ToString("0.0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_MBS_d3c79e8b85"));
        if (bytes >= 100 * 1024) return (bytes / 1024).ToString("0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_KBS_f50a07eb67"));
        return (bytes / 1024).ToString("0", Loc.Culture) + (global::DynamicIsland.Core.Loc.T("S_KBS_f50a07eb67"));
    }

    public string DownText => "↓ " + (HasSpeed ? Speed(Down) : "—");
    public string UpText => "↑ " + (HasSpeed ? Speed(Up) : "—");
    public string PingText => PingMs is { } ms ? ms + (global::DynamicIsland.Core.Loc.T("S_Ms_c980fc9bd8")) : "—";

    public static System.Windows.Media.Color PingColor(int? ms) => ms switch
    {
        null => System.Windows.Media.Color.FromRgb(0x9A, 0xA4, 0xBA),
        < 45 => System.Windows.Media.Color.FromRgb(0x30, 0xD1, 0x58),
        <= 100 => System.Windows.Media.Color.FromRgb(0xFF, 0xB0, 0x2E),
        _ => System.Windows.Media.Color.FromRgb(0xFF, 0x45, 0x3A),
    };
}
