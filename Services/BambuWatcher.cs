using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

public enum BambuLink { Off, Connecting, Connected, BadCode, Unreachable }

/// <summary>Snapshot of the printer. Reports from Bambu are partial, so values are merged into the last known state.</summary>
public sealed record BambuStatus(
    BambuLink Link,
    string State,
    int Percent,
    int RemainingMinutes,
    int Layer,
    int TotalLayers,
    double Nozzle,
    double Bed,
    string Job)
{
    public static readonly BambuStatus Off = new(BambuLink.Off, "", 0, 0, 0, 0, 0, 0, "");
    public bool Active => Link == BambuLink.Connected && State is "RUNNING" or "PREPARE" or "PAUSE";
    public bool Paused => State == "PAUSE";
}

/// <summary>
/// Minimal MQTT 3.1.1 client for a Bambu Lab printer in LAN mode (TLS port 8883, user "bblp",
/// password = LAN access code). Subscribes to device/{serial}/report and asks for a full push once.
/// Does nothing at all (no thread, no socket) while stopped.
/// </summary>
public sealed class BambuWatcher : IDisposable
{
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private BambuStatus _status = BambuStatus.Off;
    private string _key = "";

    /// <summary>Raised on a background thread whenever the status changes.</summary>
    public event Action<BambuStatus>? Changed;
    /// <summary>Raised on a background thread with (previous state, new state) when gcode_state changes after the first report.</summary>
    public event Action<string, string>? StateChanged;

    public BambuStatus Status { get { lock (_gate) return _status; } }
    public bool Running => _cts is not null;

    public void Start(string host, string serial, string code)
    {
        host = host.Trim(); serial = serial.Trim();
        var key = host + "|" + serial + "|" + code;
        if (_cts is not null && key == _key) return;
        Stop();
        if (host.Length == 0 || serial.Length == 0 || code.Length == 0) return;
        _key = key;
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = Task.Run(() => LoopAsync(host, serial, code, cts.Token));
    }

    public void Stop()
    {
        var cts = _cts;
        _cts = null;
        _key = "";
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
        Set(BambuStatus.Off);
    }

    public void Dispose() => Stop();

    private void Set(BambuStatus s)
    {
        bool changed;
        lock (_gate) { changed = !_status.Equals(s); _status = s; }
        if (changed) Changed?.Invoke(s);
    }

    private void SetLink(BambuLink link)
    {
        BambuStatus s;
        lock (_gate) s = _status;
        // Keep the last print data while reconnecting, but it is no longer "live".
        Set(s with { Link = link });
    }

    private async Task LoopAsync(string host, string serial, string code, CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            SetLink(BambuLink.Connecting);
            BambuLink result;
            try { result = await SessionAsync(host, serial, code, ct); }
            catch (OperationCanceledException) { break; }
            catch (AuthenticationException) { result = BambuLink.Unreachable; }
            catch (Exception) { result = BambuLink.Unreachable; }
            if (ct.IsCancellationRequested) break;
            SetLink(result == BambuLink.Connected ? BambuLink.Unreachable : result);
            failures = result == BambuLink.Connected ? 0 : failures + 1;
            // 5, 10, 20, 40, 60 s; a wrong access code is retried slowly so the printer is not hammered.
            int delay = result == BambuLink.BadCode ? 120 : Math.Min(60, 5 << Math.Min(failures, 4));
            if (failures == 0) delay = 3;
            try { await Task.Delay(TimeSpan.FromSeconds(delay), ct); } catch { break; }
        }
    }

    /// <summary>One connection. Returns Connected if it was connected and then dropped, otherwise the failure reason.</summary>
    private async Task<BambuLink> SessionAsync(string host, string serial, string code, CancellationToken ct, bool testOnly = false)
    {
        using var tcp = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await tcp.ConnectAsync(host, 8883, timeout.Token);
        await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true); // printer uses a self-signed LAN certificate
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = host,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck,
        }, timeout.Token);

        var clientId = "Capsule" + Random.Shared.Next(1000, 9999);
        await ssl.WriteAsync(Connect(clientId, "bblp", code), ct);
        var (type, body) = await ReadPacketAsync(ssl, ct);
        if ((type >> 4) != 2 || body.Length < 2) return BambuLink.Unreachable;
        if (body[1] != 0) return body[1] is 4 or 5 ? BambuLink.BadCode : BambuLink.Unreachable;

        await ssl.WriteAsync(Subscribe(1, $"device/{serial}/report"), ct);
        await ssl.WriteAsync(Publish($"device/{serial}/request", "{\"pushing\":{\"sequence_id\":\"0\",\"command\":\"pushall\"}}"), ct);

        var current = Status with { Link = BambuLink.Connected };
        Set(current);
        if (testOnly) return BambuLink.Connected;
        string? lastState = null;
        var lastRx = DateTime.UtcNow;
        var lastPing = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(10));
            (byte Type, byte[] Body) packet;
            try { packet = await ReadPacketAsync(ssl, readTimeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Nothing received: ping, and give up if the printer stayed silent for 90 s.
                if ((DateTime.UtcNow - lastRx).TotalSeconds > 90) return BambuLink.Connected;
                if ((DateTime.UtcNow - lastPing).TotalSeconds >= 20)
                {
                    await ssl.WriteAsync(new byte[] { 0xC0, 0x00 }, ct);
                    lastPing = DateTime.UtcNow;
                }
                continue;
            }
            lastRx = DateTime.UtcNow;
            if ((packet.Type >> 4) != 3) continue;
            var payload = Payload(packet.Type, packet.Body);
            if (payload is null) continue;
            var merged = Merge(current, payload);
            if (merged is null) continue;
            if (lastState is not null && merged.State.Length > 0 && merged.State != lastState)
                StateChanged?.Invoke(lastState, merged.State);
            if (merged.State.Length > 0) lastState = merged.State;
            current = merged;
            Set(current);
            if ((DateTime.UtcNow - lastPing).TotalSeconds >= 30)
            {
                await ssl.WriteAsync(new byte[] { 0xC0, 0x00 }, ct);
                lastPing = DateTime.UtcNow;
            }
        }
        return BambuLink.Connected;
    }

    /// <summary>One-shot connection test for the settings button. Opens no lasting socket.</summary>
    public static async Task<BambuLink> TestAsync(string host, string serial, string code)
    {
        host = host.Trim(); serial = serial.Trim();
        if (host.Length == 0 || serial.Length == 0 || code.Length == 0) return BambuLink.Unreachable;
        var probe = new BambuWatcher();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await probe.SessionAsync(host, serial, code, cts.Token, testOnly: true);
        }
        catch (OperationCanceledException) { return probe.Status.Link == BambuLink.Connected ? BambuLink.Connected : BambuLink.Unreachable; }
        catch { return BambuLink.Unreachable; }
    }

    // ---------- report parsing ----------

    private static BambuStatus? Merge(BambuStatus s, byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("print", out var p) || p.ValueKind != JsonValueKind.Object) return null;
            return s with
            {
                Link = BambuLink.Connected,
                State = Str(p, "gcode_state") ?? s.State,
                Percent = Int(p, "mc_percent") ?? s.Percent,
                RemainingMinutes = Int(p, "mc_remaining_time") ?? s.RemainingMinutes,
                Layer = Int(p, "layer_num") ?? s.Layer,
                TotalLayers = Int(p, "total_layer_num") ?? s.TotalLayers,
                Nozzle = Num(p, "nozzle_temper") ?? s.Nozzle,
                Bed = Num(p, "bed_temper") ?? s.Bed,
                Job = Str(p, "subtask_name") ?? s.Job,
            };
        }
        catch { return null; }
    }

    private static string? Str(JsonElement p, string name) =>
        p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement p, string name)
    {
        if (!p.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    private static int? Int(JsonElement p, string name) => Num(p, name) is { } d ? (int)Math.Round(d) : null;

    // ---------- MQTT 3.1.1 framing ----------

    private static void Remaining(List<byte> into, int length)
    {
        do
        {
            int b = length % 128;
            length /= 128;
            if (length > 0) b |= 0x80;
            into.Add((byte)b);
        } while (length > 0);
    }

    private static void Str(List<byte> into, string s)
    {
        var b = Encoding.UTF8.GetBytes(s);
        into.Add((byte)(b.Length >> 8));
        into.Add((byte)b.Length);
        into.AddRange(b);
    }

    private static byte[] Frame(byte header, List<byte> body)
    {
        var packet = new List<byte> { header };
        Remaining(packet, body.Count);
        packet.AddRange(body);
        return packet.ToArray();
    }

    private static byte[] Connect(string clientId, string user, string password)
    {
        var body = new List<byte>();
        Str(body, "MQTT");
        body.Add(4);          // protocol level 3.1.1
        body.Add(0xC2);       // clean session, username, password
        body.Add(0); body.Add(60); // keep alive 60 s
        Str(body, clientId);
        Str(body, user);
        Str(body, password);
        return Frame(0x10, body);
    }

    private static byte[] Subscribe(ushort id, string topic)
    {
        var body = new List<byte> { (byte)(id >> 8), (byte)id };
        Str(body, topic);
        body.Add(0);
        return Frame(0x82, body);
    }

    private static byte[] Publish(string topic, string payload)
    {
        var body = new List<byte>();
        Str(body, topic);
        body.AddRange(Encoding.UTF8.GetBytes(payload));
        return Frame(0x30, body);
    }

    private static async Task<(byte Type, byte[] Body)> ReadPacketAsync(Stream s, CancellationToken ct)
    {
        var one = new byte[1];
        await ReadExactAsync(s, one, ct);
        byte type = one[0];
        int length = 0, mul = 1;
        for (int i = 0; i < 4; i++)
        {
            await ReadExactAsync(s, one, ct);
            length += (one[0] & 0x7F) * mul;
            if ((one[0] & 0x80) == 0) break;
            mul *= 128;
        }
        if (length > 4 * 1024 * 1024) throw new IOException("packet too large");
        var body = new byte[length];
        if (length > 0) await ReadExactAsync(s, body, ct);
        return (type, body);
    }

    private static async Task ReadExactAsync(Stream s, byte[] buffer, CancellationToken ct)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) throw new IOException("closed");
            read += n;
        }
    }

    private static byte[]? Payload(byte type, byte[] body)
    {
        if (body.Length < 2) return null;
        int topicLength = (body[0] << 8) | body[1];
        int start = 2 + topicLength;
        int qos = (type >> 1) & 3;
        if (qos > 0) start += 2;
        if (start > body.Length) return null;
        return body[start..];
    }

    // ---------- Bambu Studio config (read-only, non-secret fields only) ----------

    /// <summary>
    /// Reads the last selected printer serial from Bambu Studio's config, if present.
    /// Access codes stored next to it are never read out or returned.
    /// </summary>
    public static string? FindStudioSerial()
    {
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BambuStudio", "BambuStudio.conf");
            if (!File.Exists(path)) return null;
            var lines = File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("# MD5", StringComparison.Ordinal));
            using var doc = JsonDocument.Parse(string.Join("\n", lines));
            if (doc.RootElement.TryGetProperty("app", out var app) && app.ValueKind == JsonValueKind.Object
                && app.TryGetProperty("user_last_selected_machine", out var m) && m.ValueKind == JsonValueKind.String)
            {
                var serial = m.GetString()?.Trim() ?? "";
                if (serial.Length is >= 8 and <= 32 && serial.All(char.IsLetterOrDigit)) return serial;
            }
        }
        catch { }
        return null;
    }
}
