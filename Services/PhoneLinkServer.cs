using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DynamicIsland.Services;

public sealed record PhoneBatteryInfo(int Level, bool Charging, string DeviceName, DateTime UpdatedAt);
public sealed record PhoneStateDto(string Title, string Artist, bool Playing, int Volume, bool Muted, int ShutdownSecondsLeft, string ClipboardPreview);

/// <summary>
/// Stage C: LAN-only local HTTP server for Phone Link.
/// Enforces RFC1918/loopback client IPs, 6-digit pairing code with lockout, 100 MB upload cap, and confirmation for sleep/shutdown.
/// Never modifies Windows Firewall automatically; only detects whether a rule is needed.
/// </summary>
internal sealed class PhoneLinkServer : IDisposable
{
    private const long MaxUploadBytes = 100L * 1024 * 1024;
    private const int MaxFailedPairs = 5;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly ConcurrentDictionary<string, DateTime> _tokens = new();
    private readonly ConcurrentDictionary<string, (int Fails, DateTime LockUntil)> _rateLimit = new();

    public bool IsRunning => _listener is not null;
    public int Port { get; private set; } = 48730;
    public string PairingCode { get; private set; } = GenerateCode();
    public string LanIp { get; private set; } = "127.0.0.1";
    public string LanUrl => $"http://{LanIp}:{Port}";
    public PhoneBatteryInfo? PhoneBattery { get; private set; }
    public string LastError { get; private set; } = "";

    public Func<PhoneStateDto>? OnGetState { get; set; }
    public Func<string, Task>? OnMediaCommand { get; set; }
    public Action<int?, bool?>? OnVolumeCommand { get; set; }
    public Func<string, int, bool, (bool Ok, string Msg)>? OnPowerCommand { get; set; }
    public Func<string>? OnGetClipboard { get; set; }
    public Action<string>? OnSetClipboard { get; set; }
    public Action<string, long>? OnFileReceived { get; set; }
    public Action<PhoneBatteryInfo>? OnPhoneBatteryUpdated { get; set; }

    public string RegenerateCode()
    {
        PairingCode = GenerateCode();
        _tokens.Clear();
        return PairingCode;
    }

    private static string GenerateCode() => RandomNumberGenerator.GetInt32(100000, 1000000).ToString();

    public bool Start(int port)
    {
        Stop();
        Port = port is >= 1024 and <= 65535 ? port : 48730;
        LanIp = DetectLanIpv4();
        LastError = "";
        try
        {
            _listener = new TcpListener(IPAddress.Any, Port);
            _listener.Start();
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _listener = null;
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient? client = null;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { client?.Dispose(); }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                if (client.Client.RemoteEndPoint is not IPEndPoint ep || !IsLanOrLoopback(ep.Address))
                    return; // Hard reject non-LAN clients

                string ip = ep.Address.MapToIPv4().ToString();
                client.ReceiveTimeout = 15000;
                client.SendTimeout = 15000;
                using var stream = client.GetStream();

                // Read HTTP request headers (cap 16 KB)
                var headerBytes = new MemoryStream();
                var buf = new byte[4096];
                int headerEnd = -1;
                byte[] leftover = Array.Empty<byte>();

                while (headerBytes.Length < 16384)
                {
                    int n = await stream.ReadAsync(buf, 0, buf.Length, ct);
                    if (n <= 0) return;
                    headerBytes.Write(buf, 0, n);
                    var arr = headerBytes.ToArray();
                    headerEnd = FindHeaderEnd(arr);
                    if (headerEnd >= 0)
                    {
                        int bodyStart = headerEnd + 4;
                        if (bodyStart < arr.Length)
                        {
                            leftover = new byte[arr.Length - bodyStart];
                            Buffer.BlockCopy(arr, bodyStart, leftover, 0, leftover.Length);
                        }
                        break;
                    }
                }
                if (headerEnd < 0) return;

                string headerText = Encoding.ASCII.GetString(headerBytes.ToArray(), 0, headerEnd);
                var lines = headerText.Split("\r\n");
                if (lines.Length == 0) return;
                var reqParts = lines[0].Split(' ');
                if (reqParts.Length < 2) return;
                string method = reqParts[0].ToUpperInvariant();
                string path = reqParts[1].Split('?')[0];

                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 1; i < lines.Length; i++)
                {
                    int col = lines[i].IndexOf(':');
                    if (col > 0) headers[lines[i][..col].Trim()] = lines[i][(col + 1)..].Trim();
                }

                long contentLength = headers.TryGetValue("Content-Length", out var clStr) && long.TryParse(clStr, out var cl) ? cl : 0;

                if (method == "GET" && (path == "/" || path == "/index.html"))
                {
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(MobilePageHtml), ct);
                    return;
                }

                if (method == "POST" && path == "/api/pair")
                {
                    if (_rateLimit.TryGetValue(ip, out var rl) && DateTime.UtcNow < rl.LockUntil)
                    {
                        await WriteJsonAsync(stream, 429, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_TooManyAttemptsPlease_2faa985cb8") }, ct);
                        return;
                    }
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 4096), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string code = doc.RootElement.TryGetProperty("code", out var c) ? (c.GetString() ?? "").Trim() : "";
                    if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(PairingCode)))
                    {
                        _rateLimit.TryRemove(ip, out _);
                        string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
                        if (_tokens.Count >= 8) _tokens.Clear();
                        _tokens[token] = DateTime.UtcNow.AddHours(24);
                        await WriteJsonAsync(stream, 200, new { ok = true, token }, ct);
                    }
                    else
                    {
                        int fails = (_rateLimit.TryGetValue(ip, out var cur) ? cur.Fails : 0) + 1;
                        DateTime lockUntil = fails >= MaxFailedPairs ? DateTime.UtcNow.AddSeconds(60) : DateTime.MinValue;
                        _rateLimit[ip] = (fails >= MaxFailedPairs ? 0 : fails, lockUntil);
                        await WriteJsonAsync(stream, 401, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_InvalidPairingCode_fa05da4fcb") }, ct);
                    }
                    return;
                }

                // All other /api/* routes require a valid paired token
                string tok = headers.TryGetValue("X-DI-Token", out var tVal) ? tVal.Trim() : "";
                if (!IsValidToken(tok))
                {
                    await WriteJsonAsync(stream, 401, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_RequiresCodeConnection_b2962fe7d9") }, ct);
                    return;
                }

                if (method == "GET" && path == "/api/state")
                {
                    var st = OnGetState?.Invoke() ?? new PhoneStateDto("", "", false, 50, false, 0, "");
                    await WriteJsonAsync(stream, 200, new
                    {
                        ok = true,
                        title = st.Title,
                        artist = st.Artist,
                        playing = st.Playing,
                        volume = st.Volume,
                        muted = st.Muted,
                        shutdownSecondsLeft = st.ShutdownSecondsLeft,
                        clipboardPreview = st.ClipboardPreview,
                        phoneBattery = PhoneBattery?.Level,
                        phoneCharging = PhoneBattery?.Charging ?? false,
                    }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/media")
                {
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 4096), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string action = doc.RootElement.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
                    if (OnMediaCommand is not null) await OnMediaCommand(action);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/volume")
                {
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 4096), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    int? lvl = doc.RootElement.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Number ? lv.GetInt32() : null;
                    bool? mute = doc.RootElement.TryGetProperty("mute", out var mu) && mu.ValueKind is JsonValueKind.True or JsonValueKind.False ? mu.GetBoolean() : null;
                    OnVolumeCommand?.Invoke(lvl, mute);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/power")
                {
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 4096), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string action = doc.RootElement.TryGetProperty("action", out var a) ? (a.GetString() ?? "") : "";
                    int minutes = doc.RootElement.TryGetProperty("minutes", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt32() : 0;
                    bool confirm = doc.RootElement.TryGetProperty("confirm", out var cf) && cf.ValueKind == JsonValueKind.True;
                    if (action is "sleep" or "shutdown" && !confirm)
                    {
                        await WriteJsonAsync(stream, 400, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_ConfirmationRequired_9f088da791") }, ct);
                        return;
                    }
                    var res = OnPowerCommand?.Invoke(action, minutes, confirm) ?? (false, global::DynamicIsland.Core.Loc.T("S_Unavailable_2c9c1f7914"));
                    await WriteJsonAsync(stream, res.Ok ? 200 : 400, new { ok = res.Ok, message = res.Msg }, ct);
                    return;
                }

                if (method == "GET" && path == "/api/clipboard")
                {
                    string text = OnGetClipboard?.Invoke() ?? "";
                    await WriteJsonAsync(stream, 200, new { ok = true, text }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/clipboard")
                {
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 65536), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    string text = doc.RootElement.TryGetProperty("text", out var t) ? (t.GetString() ?? "") : "";
                    if (text.Length > 0) OnSetClipboard?.Invoke(text);
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/phone-battery")
                {
                    string body = await ReadBodyStringAsync(stream, leftover, Math.Min(contentLength, 4096), ct);
                    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                    int level = doc.RootElement.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.Number ? Math.Clamp(lv.GetInt32(), 0, 100) : -1;
                    bool charging = doc.RootElement.TryGetProperty("charging", out var ch) && ch.ValueKind == JsonValueKind.True;
                    string name = doc.RootElement.TryGetProperty("name", out var nm) ? (nm.GetString() ?? global::DynamicIsland.Core.Loc.T("S_Phone_77064d5265")) : global::DynamicIsland.Core.Loc.T("S_Phone_77064d5265");
                    if (level >= 0)
                    {
                        PhoneBattery = new PhoneBatteryInfo(level, charging, name, DateTime.Now);
                        OnPhoneBatteryUpdated?.Invoke(PhoneBattery);
                    }
                    await WriteJsonAsync(stream, 200, new { ok = true }, ct);
                    return;
                }

                if (method == "POST" && path == "/api/upload")
                {
                    if (contentLength <= 0 || contentLength > MaxUploadBytes)
                    {
                        await WriteJsonAsync(stream, 413, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_FileIsEmptyOr_89966ac66f") }, ct);
                        return;
                    }
                    string rawName = headers.TryGetValue("X-File-Name", out var fn) ? Uri.UnescapeDataString(fn) : "phone-file.bin";
                    string safeName = SanitizeFileName(rawName);
                    string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Capsule-Phone");
                    Directory.CreateDirectory(dir);
                    string target = UniquePath(dir, safeName);

                    long written = 0;
                    using (var fs = File.Create(target))
                    {
                        if (leftover.Length > 0)
                        {
                            int take = (int)Math.Min(leftover.Length, contentLength);
                            await fs.WriteAsync(leftover, 0, take, ct);
                            written += take;
                        }
                        var ioBuf = new byte[32768];
                        while (written < contentLength)
                        {
                            int want = (int)Math.Min(ioBuf.Length, contentLength - written);
                            int n = await stream.ReadAsync(ioBuf, 0, want, ct);
                            if (n <= 0) break;
                            await fs.WriteAsync(ioBuf, 0, n, ct);
                            written += n;
                        }
                    }
                    OnFileReceived?.Invoke(Path.GetFileName(target), written);
                    await WriteJsonAsync(stream, 200, new { ok = true, savedAs = Path.GetFileName(target), bytes = written }, ct);
                    return;
                }

                await WriteJsonAsync(stream, 404, new { ok = false, error = global::DynamicIsland.Core.Loc.T("S_NotFound_475c848673") }, ct);
            }
            catch { }
        }
    }

    private bool IsValidToken(string token) =>
        !string.IsNullOrEmpty(token) && _tokens.TryGetValue(token, out var exp) && DateTime.UtcNow < exp;

    private static bool IsLanOrLoopback(IPAddress addr)
    {
        if (IPAddress.IsLoopback(addr)) return true;
        var v4 = addr.IsIPv4MappedToIPv6 ? addr.MapToIPv4() : addr;
        if (v4.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = v4.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31);
    }

    public static string DetectLanIpv4()
    {
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily == AddressFamily.InterNetwork && IsLanOrLoopback(ua.Address) && !IPAddress.IsLoopback(ua.Address))
                        return ua.Address.ToString();
                }
            }
        }
        catch { }
        return "127.0.0.1";
    }

    /// <summary>Read-only Windows Firewall check: never modifies rules automatically.</summary>
    public static (bool RuleNeeded, string StatusText, string SuggestedCommand) CheckFirewallStatus(int port)
    {
        string cmd = $"netsh advfirewall firewall add rule name=\"Capsule Phone Link\" dir=in action=allow protocol=TCP localport={port} profile=private";
        try
        {
            string ruleOut = RunNetsh("advfirewall firewall show rule name=\"Capsule Phone Link\"");
            string legacyRule = RunNetsh("advfirewall firewall show rule name=\"Dynamic Island Phone Link\"");
            if ((ruleOut.Contains("Capsule Phone Link", StringComparison.OrdinalIgnoreCase) && ruleOut.Contains(port.ToString()))
                || (legacyRule.Contains("Dynamic Island Phone Link", StringComparison.OrdinalIgnoreCase) && legacyRule.Contains(port.ToString())))
                return (false, global::DynamicIsland.Core.Loc.T("S_WindowsFirewallRuleIs_c554543468"), cmd);

            string profOut = RunNetsh("advfirewall show privateprofile state");
            bool fwOn = profOut.Contains("ON", StringComparison.OrdinalIgnoreCase) || profOut.Contains(global::DynamicIsland.Core.Loc.R("Alias_On"), StringComparison.OrdinalIgnoreCase);
            if (!fwOn)
                return (false, global::DynamicIsland.Core.Loc.T("S_FirewallForPrivateNetwork_6c2f07ed67"), cmd);

            return (true, global::DynamicIsland.Core.Loc.F("S_IfThePhoneDoes_dd9f64ad54", port), cmd);
        }
        catch
        {
            return (true, global::DynamicIsland.Core.Loc.F("S_WhenBlockingOnThe_2dbb0096c6", port), cmd);
        }
    }

    private static string RunNetsh(string args)
    {
        using var p = Process.Start(new ProcessStartInfo("netsh", args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true });
        if (p is null) return "";
        string output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(2000);
        return output;
    }

    private static int FindHeaderEnd(byte[] arr)
    {
        for (int i = 0; i <= arr.Length - 4; i++)
            if (arr[i] == 13 && arr[i + 1] == 10 && arr[i + 2] == 13 && arr[i + 3] == 10) return i;
        return -1;
    }

    private static async Task<string> ReadBodyStringAsync(NetworkStream stream, byte[] leftover, long length, CancellationToken ct)
    {
        if (length <= 0) return "";
        using var ms = new MemoryStream((int)length);
        if (leftover.Length > 0) ms.Write(leftover, 0, (int)Math.Min(leftover.Length, length));
        var buf = new byte[4096];
        while (ms.Length < length)
        {
            int n = await stream.ReadAsync(buf, 0, (int)Math.Min(buf.Length, length - ms.Length), ct);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static Task WriteJsonAsync(NetworkStream stream, int code, object payload, CancellationToken ct) =>
        WriteResponseAsync(stream, code, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)), ct);

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string contentType, byte[] body, CancellationToken ct)
    {
        string status = code switch { 200 => "OK", 400 => "Bad Request", 401 => "Unauthorized", 404 => "Not Found", 413 => "Payload Too Large", 429 => "Too Many Requests", _ => "Error" };
        string head = $"HTTP/1.1 {code} {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        byte[] headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, 0, headBytes.Length, ct);
        await stream.WriteAsync(body, 0, body.Length, ct);
    }

    private static string SanitizeFileName(string name)
    {
        string clean = Path.GetFileName(name.Replace('\\', '/')).Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) clean = clean.Replace(c, '_');
        if (string.IsNullOrWhiteSpace(clean) || clean is "." or "..") clean = "phone-file.bin";
        return clean.Length > 120 ? clean[..120] : clean;
    }

    private static string UniquePath(string dir, string fileName)
    {
        string path = Path.Combine(dir, fileName);
        if (!File.Exists(path)) return path;
        string stem = Path.GetFileNameWithoutExtension(fileName);
        string ext = Path.GetExtension(fileName);
        for (int i = 1; i < 1000; i++)
        {
            string cand = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(cand)) return cand;
        }
        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private const string MobilePageHtmlTemplate = """
<!DOCTYPE html>
<html lang="@@LANG@@">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no">
<title>@@H:S_CapsulePhone_8fea36a7f4@@</title>
<style>
  :root{--bg:#090b10;--card:#131620;--card2:#191e2c;--line:#23293c;--text:#f2f5ff;--muted:#8f99b2;--acc:#4c8dff;--green:#30d158;--red:#ff453a;--amber:#ffb340}
  *{box-sizing:border-box;-webkit-tap-highlight-color:transparent}
  body{margin:0;background:radial-gradient(circle at 20% 0%,#15223b 0%,var(--bg) 52%);color:var(--text);font-family:-apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif;min-height:100vh;padding:16px 14px 32px}
  .wrap{max-width:420px;margin:0 auto}
  .top{display:flex;align-items:center;justify-content:space-between;margin-bottom:16px}
  .brand{display:flex;align-items:center;gap:10px}
  .pill{width:38px;height:20px;border-radius:10px;background:#000;border:1px solid #2e3650;display:flex;align-items:center;justify-content:center}
  .dot{width:8px;height:8px;border-radius:50%;background:var(--acc);box-shadow:0 0 8px var(--acc)}
  h1{font-size:18px;margin:0;font-weight:700;letter-spacing:-.2px}
  .badge{font-size:11.5px;padding:4px 10px;border-radius:999px;background:#142138;border:1px solid #27406b;color:#8cc8ff;font-weight:600}
  .card{background:var(--card);border:1px solid var(--line);border-radius:18px;padding:16px;margin-bottom:12px}
  .title{font-size:12px;color:var(--muted);text-transform:uppercase;letter-spacing:.6px;margin:0 0 10px;font-weight:600}
  .track{font-size:16px;font-weight:700;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .artist{font-size:13px;color:var(--muted);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}
  .row{display:flex;gap:8px;align-items:center}
  .btn{appearance:none;border:1px solid var(--line);background:var(--card2);color:var(--text);border-radius:13px;padding:11px 14px;font-size:13.5px;font-weight:600;cursor:pointer;flex:1;transition:transform .08s,background .15s}
  .btn:active{transform:scale(.97)}
  .btn.pri{background:var(--acc);border-color:var(--acc);color:#fff}
  .btn.warn{background:#2d2214;border-color:#59411f;color:var(--amber)}
  .btn.danger{background:#2e1619;border-color:#632830;color:#ff8078}
  input[type=range]{width:100%;accent-color:var(--acc);height:6px;margin:6px 0}
  input[type=text],textarea{width:100%;background:#0e1119;border:1px solid var(--line);border-radius:12px;color:var(--text);padding:11px 12px;font-size:14px;font-family:inherit;outline:none}
  input[type=text]:focus,textarea:focus{border-color:var(--acc)}
  .code-in{font-size:26px;letter-spacing:8px;text-align:center;font-weight:700;padding:14px}
  .drop{display:block;width:100%;border:1.5px dashed #323c59;border-radius:14px;padding:18px 14px;text-align:center;background:#0e1119;cursor:pointer}
  .prog{height:6px;border-radius:3px;background:#1d2436;overflow:hidden;margin-top:10px;display:none}
  .prog>div{height:100%;width:0;background:var(--acc);transition:width .15s}
  .muted{font-size:12px;color:var(--muted)}
  .status{font-size:12.5px;color:var(--green);margin-top:8px;min-height:18px}
  .err{color:#ff8078}
  .modal-bg{position:fixed;inset:0;background:rgba(0,0,0,.72);display:none;align-items:center;justify-content:center;padding:20px;z-index:99}
  .modal{background:var(--card);border:1px solid #354060;border-radius:20px;padding:18px;max-width:340px;width:100%}
  .modal h3{margin:0 0 8px;font-size:16px}
  .hide{display:none!important}
</style>
</head>
<body>
<div class="wrap">
  <div class="top">
    <div class="brand">
      <div class="pill"><div class="dot"></div></div>
      <h1>Capsule</h1>
    </div>
    <div id="batBadge" class="badge">@@H:S_LANLocal_c64282e8af@@</div>
  </div>

  <!-- Pairing card -->
  <div id="pairView" class="card">
    <div class="title">@@H:S_PCConnection_fdfe0c01d6@@</div>
    <p class="muted" style="margin:0 0 12px">@@H:S_EnterTheDigitCode_5af14d36e8@@</p>
    <input id="codeInput" class="code-in" type="text" inputmode="numeric" maxlength="6" placeholder="000000" autocomplete="off">
    <div class="row" style="margin-top:12px"><button class="btn pri" onclick="pair()">@@H:S_Connect_b65463cb6a@@</button></div>
    <div id="pairErr" class="status err"></div>
  </div>

  <!-- Main dashboard -->
  <div id="appView" class="hide">
    <div class="card">
      <div class="title">@@H:S_MediaAndSound_c1fbb7a9f4@@</div>
      <div id="trackTitle" class="track">@@H:S_NothingIsPlayingNow_07520e6e7e@@</div>
      <div id="trackArtist" class="artist">@@H:S_PCPlayerControl_22490738b9@@</div>
      <div class="row" style="margin-top:12px">
        <button class="btn" onclick="media('prev')">⏮</button>
        <button id="playBtn" class="btn pri" style="flex:1.7;white-space:nowrap" onclick="media('playpause')">@@H:S_PauseStart_704b461926@@</button>
        <button class="btn" onclick="media('next')">⏭</button>
      </div>
      <div class="row" style="margin-top:14px">
        <button id="muteBtn" class="btn" style="flex:0 0 54px" onclick="toggleMute()">🔊</button>
        <input id="volSlider" type="range" min="0" max="100" value="50" oninput="setVol(this.value)">
        <span id="volTxt" style="width:40px;text-align:right;font-size:13px;font-weight:600">50%</span>
      </div>
    </div>

    <div class="card">
      <div class="title">@@H:S_FilesOnPCUp_7ae9000f09@@</div>
      <label class="drop" for="fileIn">
        <div style="font-size:14px;font-weight:600">@@H:S_SendPhotoOrFile_a595d7185b@@</div>
        <div class="muted" style="margin-top:4px">@@H:S_SavedToDownloadsCapsule_1d04868d8b@@</div>
      </label>
      <input id="fileIn" type="file" class="hide" onchange="uploadFile(this.files[0])">
      <div id="upProg" class="prog"><div id="upBar"></div></div>
      <div id="upMsg" class="status"></div>
    </div>

    <div class="card">
      <div class="title">@@H:S_SharedClipboard_6b27d09ab9@@</div>
      <textarea id="clipBox" rows="2" placeholder="@@H:S_PasteTextOrLink_5fdc0b8d57@@"></textarea>
      <div class="row" style="margin-top:10px">
        <button class="btn pri" onclick="pushClip()">@@H:S_OnPC_456f929d95@@</button>
        <button class="btn" onclick="pullClip()">@@H:S_FromPC_29d8063421@@</button>
      </div>
      <div id="clipMsg" class="status"></div>
    </div>

    <div class="card">
      <div class="title">@@H:S_PCPower_d463bad014@@</div>
      <div class="row">
        <button class="btn" onclick="powerLock()">@@H:S_Block_baa4de3bf4@@</button>
        <button class="btn warn" onclick="askPower('sleep',0,'@@J:S_PutYourPCInto_030d031827@@')">@@H:S_Dream_46d58fdd4b@@</button>
      </div>
      <div class="row" style="margin-top:8px">
        <button class="btn danger" onclick="askPower('shutdown',15,'@@J:S_ShutDownPCAfter_4a2bd5e1ca@@')">@@H:S_Min_33e64b278a@@</button>
        <button class="btn danger" onclick="askPower('shutdown',30,'@@J:S_ShutDownPCAfter_6639ce8876@@')">@@H:S_Min_3138cd67af@@</button>
        <button class="btn danger" onclick="askPower('shutdown',60,'@@J:S_ShutDownPCAfter_6b78b4611a@@')">@@H:S_Min_aa617645cc@@</button>
      </div>
      <div id="shutRow" class="row hide" style="margin-top:8px">
        <button class="btn" onclick="cancelShutdown()">@@H:S_CancelSleepTimer_07f03a3742@@<span id="shutLeft"></span>)</button>
      </div>
      <div id="pwrMsg" class="status"></div>
    </div>
  </div>
</div>

<!-- Confirmation modal for sleep / shutdown -->
<div id="modalBg" class="modal-bg">
  <div class="modal">
    <h3>@@H:S_Confirmation_3424edc235@@</h3>
    <p id="modalText" class="muted" style="margin:0 0 14px;font-size:13.5px;color:#dce3f2"></p>
    <div class="row">
      <button class="btn" onclick="closeModal()">@@H:S_Cancel_77dfd2135f@@</button>
      <button class="btn danger" onclick="confirmPower()">@@H:S_Confirm_04a212215e@@</button>
    </div>
  </div>
</div>

<script>
let token = localStorage.getItem('di_tok') || '';
let muted = false, pendingPower = null;
const $ = id => document.getElementById(id);

function showApp(on){
  $('pairView').classList.toggle('hide', on);
  $('appView').classList.toggle('hide', !on);
}

async function api(path, opts={}){
  opts.headers = Object.assign({'X-DI-Token': token}, opts.headers||{});
  const r = await fetch(path, opts);
  if(r.status === 401){ token=''; localStorage.removeItem('di_tok'); showApp(false); throw new Error('401'); }
  return r.json();
}

async function pair(){
  $('pairErr').textContent = '';
  const code = $('codeInput').value.trim();
  const r = await fetch('/api/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({code})});
  const d = await r.json();
  if(d.ok){ token=d.token; localStorage.setItem('di_tok',token); showApp(true); refresh(); sendBattery(); }
  else $('pairErr').textContent = d.error || '@@S:S_ConnectionError_1dbb352187@@';
}

async function refresh(){
  if(!token) return;
  try{
    const s = await api('/api/state');
    $('trackTitle').textContent = s.title || '@@S:S_NothingIsPlayingNow_07520e6e7e@@';
    $('trackArtist').textContent = s.artist || '@@S:S_PCPlayerControl_22490738b9@@';
    $('playBtn').textContent = s.playing ? '@@S:S_Pause_6062b4783b@@' : '@@S:S_Play_5a57259359@@';
    $('volSlider').value = s.volume; $('volTxt').textContent = s.volume + '%';
    muted = !!s.muted; $('muteBtn').textContent = muted ? '🔇' : '🔊';
    $('shutRow').classList.toggle('hide', !(s.shutdownSecondsLeft > 0));
    if(s.shutdownSecondsLeft > 0){
      const m = Math.ceil(s.shutdownSecondsLeft / 60);
      $('shutLeft').textContent = m + ' @@S:Min@@';
    }
  }catch{}
}

async function media(action){ await api('/api/media',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action})}); setTimeout(refresh,250); }
let volT;
function setVol(v){
  $('volTxt').textContent = v + '%';
  clearTimeout(volT);
  volT = setTimeout(()=>api('/api/volume',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({level:+v})}),80);
}
async function toggleMute(){
  muted = !muted; $('muteBtn').textContent = muted ? '🔇' : '🔊';
  await api('/api/volume',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({mute:muted})});
}
async function pushClip(){
  const text = $('clipBox').value;
  if(!text.trim()) return;
  await api('/api/clipboard',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({text})});
  $('clipMsg').textContent = '@@S:S_SentToPCBuffer_2dbd0ef19d@@';
}
async function pullClip(){
  const d = await api('/api/clipboard');
  $('clipBox').value = d.text || '';
  $('clipMsg').textContent = d.text ? '@@S:S_RetrievedFromPC_a970b7483f@@' : '@@S:S_PCBufferIsEmpty_9af2d52a6f@@';
}
function uploadFile(f){
  if(!f) return;
  if(f.size > 100*1024*1024){ $('upMsg').textContent='@@S:S_FileLargerThanMB_05e4a57e66@@'; return; }
  $('upProg').style.display='block'; $('upBar').style.width='0%'; $('upMsg').textContent='@@S:S_Loading_b04ba49f84@@';
  const xhr = new XMLHttpRequest();
  xhr.open('POST','/api/upload');
  xhr.setRequestHeader('X-DI-Token', token);
  xhr.setRequestHeader('X-File-Name', encodeURIComponent(f.name));
  xhr.upload.onprogress = e => { if(e.lengthComputable) $('upBar').style.width = Math.round(e.loaded/e.total*100)+'%'; };
  xhr.onload = () => {
    try{ const d = JSON.parse(xhr.responseText); $('upMsg').textContent = d.ok ? '@@S:S_Saved_b4cd0b2b93@@ ' + d.savedAs : (d.error||'@@S:S_Error_7f2f6a15cf@@'); }
    catch{ $('upMsg').textContent='@@S:S_LoadingError_1b2e116754@@'; }
  };
  xhr.send(f);
}
async function powerLock(){
  const d = await api('/api/power',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action:'lock',confirm:true})});
  $('pwrMsg').textContent = d.message || '@@S:S_PCLocked_384597f511@@';
}
function askPower(action, minutes, text){ pendingPower={action,minutes}; $('modalText').textContent=text; $('modalBg').style.display='flex'; }
function closeModal(){ $('modalBg').style.display='none'; pendingPower=null; }
async function confirmPower(){
  if(!pendingPower) return;
  const p = pendingPower; closeModal();
  const d = await api('/api/power',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action:p.action,minutes:p.minutes,confirm:true})});
  $('pwrMsg').textContent = d.message || '@@S:S_Done_e9b450d14b@@';
  setTimeout(refresh, 300);
}
async function cancelShutdown(){
  const d = await api('/api/power',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action:'cancel',confirm:true})});
  $('pwrMsg').textContent = d.message || '@@S:S_TimerCanceled_2c425dfa74@@';
  refresh();
}
async function sendBattery(){
  if(!token || !navigator.getBattery) return;
  try{
    const b = await navigator.getBattery();
    const report = () => {
      const lvl = Math.round(b.level*100);
      $('batBadge').textContent = (b.charging?'⚡ ':'🔋 ') + lvl + '%';
      api('/api/phone-battery',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({level:lvl,charging:b.charging,name:'@@S:S_Phone_77064d5265@@'})}).catch(()=>{});
    };
    report(); b.addEventListener('levelchange',report); b.addEventListener('chargingchange',report);
  }catch{}
}
if(token){ showApp(true); refresh(); sendBattery(); }
setInterval(refresh, 3500);
</script>
</body>
</html>
""";

    public static string MobilePageHtml => System.Text.RegularExpressions.Regex.Replace(
        MobilePageHtmlTemplate.Replace("@@LANG@@", global::DynamicIsland.Core.Loc.Language),
        @"@@([HJS]):([A-Za-z0-9_]+)@@",
        m =>
        {
            var text = global::DynamicIsland.Core.Loc.T(m.Groups[2].Value );
            if (m.Groups[1].Value == "H") return System.Net.WebUtility.HtmlEncode(text );
            var encoded = System.Text.Json.JsonSerializer.Serialize(text );
            encoded = encoded[1..^1].Replace("'", "\\u0027");
            return m.Groups[1].Value == "J" ? System.Net.WebUtility.HtmlEncode(encoded) : encoded;
        });
}
