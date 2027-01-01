using System.Diagnostics;
using System.Net.NetworkInformation;

namespace DynamicIsland.Services;

/// <summary>Bytes per second over the adapters that carry the default route (avoids counting virtual switches twice).</summary>
internal static class NetSpeed
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static Dictionary<string, (long Down, long Up)> _last = new();
    private static double _lastAt;

    public static (double Down, double Up)? Sample()
    {
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback).ToList();
            var routed = all.Where(n => n.GetIPProperties().GatewayAddresses.Count > 0).ToList();
            var now = new Dictionary<string, (long, long)>();
            foreach (var n in routed.Count > 0 ? routed : all)
            {
                var s = n.GetIPStatistics();
                now[n.Id] = (s.BytesReceived, s.BytesSent);
            }
            double at = Clock.Elapsed.TotalSeconds, seconds = at - _lastAt;
            double down = 0, up = 0;
            foreach (var (id, v) in now)
                if (_last.TryGetValue(id, out var old)) { down += Math.Max(0, v.Item1 - old.Down); up += Math.Max(0, v.Item2 - old.Up); }
            bool first = _lastAt == 0 || seconds <= 0 || seconds > 10;
            _last = now; _lastAt = at;
            return first ? null : (down / seconds, up / seconds);
        }
        catch { return null; }
    }
}
