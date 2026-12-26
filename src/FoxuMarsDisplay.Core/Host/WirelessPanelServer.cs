using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FoxuMarsDisplay.Core.Rendering;
using FoxuMarsDisplay.Core.Sensors;
using FoxuMarsDisplay.Core.Themes;
using SkiaSharp;

namespace FoxuMarsDisplay.Core.Host;

/// <summary>
/// Lightweight LAN HTTP server (TcpListener-based, no URL ACL elevation needed)
/// that exposes a virtual SkiaSharp display as a mobile/tablet browser panel via QR pairing.
/// Renders frames only while at least one client is actively viewing (0% idle CPU).
/// </summary>
public sealed class WirelessPanelServer : IDisposable
{
    private const string MjpegBoundary = "foxuframe";

    private readonly IPAddress _bindAddress;
    private readonly int _port;
    private readonly string _token;
    private readonly int _width;
    private readonly int _height;
    private readonly int _fps;
    private readonly string? _themePath;
    private readonly Func<SensorSnapshot> _getSensors;
    private readonly string? _customCacheDir;

    private readonly object _renderLock = new();
    private SkiaThemeRenderer? _renderer;
    private DisplayTheme? _theme;
    private byte[]? _cachedJpeg;
    private long _lastRenderTickMs;
    private readonly long _startTickMs = Environment.TickCount64;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _activeClients;
    private bool _disposed;

    public int Port => _port;
    public int Width => _width;
    public int Height => _height;
    public int Fps => _fps;
    public string Token => _token;
    public bool IsListening => _listener != null && _cts != null && !_cts.IsCancellationRequested;
    public int ActiveClientCount => Volatile.Read(ref _activeClients);
    public string PairingUrl => $"http://{GetLocalLanIpv4Address()}:{_port}/panel?t={Uri.EscapeDataString(_token)}";

    public WirelessPanelServer(
        int port,
        string token,
        int width,
        int height,
        int fps,
        string? themePath,
        Func<SensorSnapshot> getSensors,
        string? customCacheDir = null,
        IPAddress? bindAddress = null)
    {
        _bindAddress = bindAddress ?? IPAddress.Any;
        _port = Math.Clamp(port, 1024, 65535);
        _token = string.IsNullOrWhiteSpace(token) ? GeneratePairingToken() : token.Trim();
        _width = Math.Clamp(width, 160, 1920);
        _height = Math.Clamp(height, 160, 1920);
        _fps = Math.Clamp(fps, 1, 30);
        _themePath = themePath;
        _getSensors = getSensors;
        _customCacheDir = customCacheDir;
    }

    public bool Start()
    {
        if (_disposed || IsListening)
            return IsListening;

        try
        {
            var listener = new TcpListener(_bindAddress, _port);
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token), _cts.Token);
            return true;
        }
        catch
        {
            Stop();
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        try { _acceptTask?.Wait(500); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        _acceptTask = null;

        lock (_renderLock)
        {
            _renderer?.Dispose();
            _renderer = null;
            _cachedJpeg = null;
        }
    }

    public byte[] RenderQrPngBytes(int pixelsPerModule = 6) =>
        QrCodeMatrix.Encode(PairingUrl).RenderPngBytes(pixelsPerModule);

    public static string GeneratePairingToken()
    {
        Span<byte> raw = stackalloc byte[8];
        RandomNumberGenerator.Fill(raw);
        return Convert.ToHexString(raw).ToLowerInvariant()[..12];
    }

    public static string GetLocalLanIpv4Address()
    {
        try
        {
            string? fallback = null;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .ThenBy(n => n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                              n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase) ||
                              n.Description.Contains("Loopback", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    string ip = addr.Address.ToString();
                    if (ip.StartsWith("169.254.", StringComparison.Ordinal) ||
                        ip.Equals("127.0.0.1", StringComparison.Ordinal))
                        continue;

                    if (ni.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                        return ip;

                    fallback ??= ip;
                }
            }
            return fallback ?? "127.0.0.1";
        }
        catch
        {
            return "127.0.0.1";
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.NoDelay = true;
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 5000;

            try
            {
                using var stream = client.GetStream();
                string? requestLine = await ReadHeaderLineAsync(stream, ct).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;

                string[] parts = requestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    await WriteSimpleResponseAsync(stream, "400 Bad Request", "text/plain", Encoding.UTF8.GetBytes("Bad Request"), ct)
                        .ConfigureAwait(false);
                    return;
                }

                string method = parts[0].ToUpperInvariant();
                string rawTarget = parts[1];
                string? authHeader = null;

                while (true)
                {
                    string? hdr = await ReadHeaderLineAsync(stream, ct).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(hdr))
                        break;
                    if (hdr.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))
                        authHeader = hdr["Authorization:".Length..].Trim();
                }

                if (method != "GET" && method != "HEAD")
                {
                    await WriteSimpleResponseAsync(stream, "405 Method Not Allowed", "text/plain", Encoding.UTF8.GetBytes("Method Not Allowed"), ct)
                        .ConfigureAwait(false);
                    return;
                }

                SplitPathAndQuery(rawTarget, out string path, out string? queryToken);
                string? candidateToken = ExtractToken(authHeader, queryToken);

                if (path.Equals("/favicon.ico", StringComparison.OrdinalIgnoreCase))
                {
                    await WriteSimpleResponseAsync(stream, "204 No Content", "image/x-icon", [], ct, "max-age=86400")
                        .ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/", StringComparison.Ordinal) || path.Equals("/panel", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] html = Encoding.UTF8.GetBytes(BuildViewerHtml());
                    await WriteSimpleResponseAsync(stream, "200 OK", "text/html; charset=utf-8", method == "HEAD" ? [] : html, ct)
                        .ConfigureAwait(false);
                    return;
                }

                if (!IsAuthorized(candidateToken))
                {
                    byte[] body = Encoding.UTF8.GetBytes("{\"ok\":false,\"error\":\"Unauthorized\"}");
                    await WriteSimpleResponseAsync(stream, "401 Unauthorized", "application/json; charset=utf-8", body, ct)
                        .ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/panel/status", StringComparison.OrdinalIgnoreCase))
                {
                    string themeName;
                    lock (_renderLock)
                    {
                        EnsureRendererLocked();
                        themeName = _theme?.Name ?? "Default";
                    }

                    string json = JsonSerializer.Serialize(new
                    {
                        ok = true,
                        width = _width,
                        height = _height,
                        fps = _fps,
                        themeName,
                        clients = ActiveClientCount
                    });
                    await WriteSimpleResponseAsync(stream, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json), ct)
                        .ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/panel/frame", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] jpeg = GetOrRenderJpegFrame();
                    await WriteSimpleResponseAsync(stream, "200 OK", "image/jpeg", method == "HEAD" ? [] : jpeg, ct, "no-store, no-cache, must-revalidate")
                        .ConfigureAwait(false);
                    return;
                }

                if (path.Equals("/panel/stream", StringComparison.OrdinalIgnoreCase))
                {
                    await StreamMjpegAsync(stream, ct).ConfigureAwait(false);
                    return;
                }

                await WriteSimpleResponseAsync(stream, "404 Not Found", "text/plain", Encoding.UTF8.GetBytes("Not Found"), ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Ignore client disconnect errors.
            }
        }
    }

    private async Task StreamMjpegAsync(NetworkStream stream, CancellationToken ct)
    {
        Interlocked.Increment(ref _activeClients);
        try
        {
            string headers =
                "HTTP/1.1 200 OK\r\n" +
                $"Content-Type: multipart/x-mixed-replace; boundary={MjpegBoundary}\r\n" +
                "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                "Pragma: no-cache\r\n" +
                "Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
            await stream.WriteAsync(headerBytes, ct).ConfigureAwait(false);

            int intervalMs = Math.Max(33, 1000 / _fps);
            while (!ct.IsCancellationRequested)
            {
                byte[] jpeg = GetOrRenderJpegFrame();
                string partHeader =
                    $"--{MjpegBoundary}\r\n" +
                    "Content-Type: image/jpeg\r\n" +
                    $"Content-Length: {jpeg.Length}\r\n\r\n";
                byte[] partBytes = Encoding.ASCII.GetBytes(partHeader);

                await stream.WriteAsync(partBytes, ct).ConfigureAwait(false);
                await stream.WriteAsync(jpeg, ct).ConfigureAwait(false);
                await stream.WriteAsync("\r\n"u8.ToArray(), ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                await Task.Delay(intervalMs, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _activeClients);
        }
    }

    private byte[] GetOrRenderJpegFrame()
    {
        lock (_renderLock)
        {
            long nowMs = Environment.TickCount64;
            int minFrameMs = Math.Max(33, 1000 / _fps);
            if (_cachedJpeg != null && nowMs - _lastRenderTickMs < minFrameMs)
                return _cachedJpeg;

            EnsureRendererLocked();
            var renderer = _renderer!;
            var snap = _getSensors();
            long elapsed = Math.Max(0, nowMs - _startTickMs);
            renderer.RenderIfDirty(snap, elapsed);

            using var img = SKImage.FromBitmap(renderer.OutputBitmap);
            using var data = img.Encode(SKEncodedImageFormat.Jpeg, 82);
            _cachedJpeg = data.ToArray();
            _lastRenderTickMs = nowMs;
            return _cachedJpeg;
        }
    }

    private void EnsureRendererLocked()
    {
        if (_renderer != null)
            return;

        DisplayTheme? loaded = null;
        if (!string.IsNullOrWhiteSpace(_themePath) && File.Exists(_themePath))
        {
            try { loaded = UnifiedThemeLoader.Load(_themePath); }
            catch { loaded = null; }
        }

        _theme = loaded ?? UnifiedThemeLoader.CreateBuiltInDefaultTheme(_width, _height);
        _renderer = new SkiaThemeRenderer(_theme, _width, _height, _fps, brightness: 100, rotationOverride: 0, customCacheDir: _customCacheDir);
    }

    private bool IsAuthorized(string? candidate)
    {
        if (string.IsNullOrEmpty(candidate))
            return false;

        byte[] expected = Encoding.UTF8.GetBytes(_token);
        byte[] actual = Encoding.UTF8.GetBytes(candidate);
        return expected.Length == actual.Length &&
               CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    private static string? ExtractToken(string? authHeader, string? queryToken)
    {
        if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return authHeader["Bearer ".Length..].Trim();
        return string.IsNullOrWhiteSpace(queryToken) ? null : queryToken.Trim();
    }

    private static void SplitPathAndQuery(string rawTarget, out string path, out string? token)
    {
        token = null;
        int qIdx = rawTarget.IndexOf('?');
        if (qIdx < 0)
        {
            path = rawTarget;
            return;
        }

        path = rawTarget[..qIdx];
        string query = rawTarget[(qIdx + 1)..];
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            string k = pair[..eq];
            if (k.Equals("t", StringComparison.OrdinalIgnoreCase) || k.Equals("token", StringComparison.OrdinalIgnoreCase))
            {
                token = Uri.UnescapeDataString(pair[(eq + 1)..]);
                break;
            }
        }
    }

    private static async Task<string?> ReadHeaderLineAsync(NetworkStream stream, CancellationToken ct)
    {
        var sb = new StringBuilder(128);
        byte[] buf = new byte[1];
        while (sb.Length < 4096)
        {
            int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n == 0)
                return sb.Length > 0 ? sb.ToString() : null;

            char c = (char)buf[0];
            if (c == '\n')
                return sb.ToString().TrimEnd('\r');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static async Task WriteSimpleResponseAsync(
        NetworkStream stream,
        string status,
        string contentType,
        byte[] body,
        CancellationToken ct,
        string cacheControl = "no-store")
    {
        string hdr =
            $"HTTP/1.1 {status}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Cache-Control: {cacheControl}\r\n" +
            "Connection: close\r\n\r\n";
        byte[] hdrBytes = Encoding.ASCII.GetBytes(hdr);
        await stream.WriteAsync(hdrBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private string BuildViewerHtml()
    {
        return """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no,viewport-fit=cover" />
              <meta name="apple-mobile-web-app-capable" content="yes" />
              <meta name="mobile-web-app-capable" content="yes" />
              <title>FoxuMarsDisplay Wireless Panel</title>
              <style>
                html, body { margin: 0; padding: 0; width: 100%; height: 100%; background: #000; overflow: hidden; font-family: system-ui, Segoe UI, sans-serif; }
                #wrap { width: 100%; height: 100%; display: flex; align-items: center; justify-content: center; }
                #panel { width: 100%; height: 100%; object-fit: contain; touch-action: manipulation; }
                #panel.fill { object-fit: cover; }
                #hint { position: fixed; bottom: 12px; left: 50%; transform: translateX(-50%); background: rgba(15,12,24,.78); color: #F2EFF7; border: 1px solid #FF6419; border-radius: 16px; padding: 6px 14px; font-size: 12px; pointer-events: none; transition: opacity .4s; }
                #hint.hide { opacity: 0; }
              </style>
            </head>
            <body>
              <div id="wrap"><img id="panel" alt="Display Panel" /></div>
              <div id="hint">Tap to toggle fullscreen / fit mode</div>
              <script>
                const q = new URLSearchParams(location.search);
                const tok = q.get('t') || q.get('token') || '';
                const img = document.getElementById('panel');
                const hint = document.getElementById('hint');
                let mode = 0;
                let pollTimer = null;

                function startStream() {
                  if (!tok) { hint.textContent = 'Missing pairing token'; hint.classList.remove('hide'); return; }
                  img.src = '/panel/stream?t=' + encodeURIComponent(tok) + '&ts=' + Date.now();
                }

                function startPollFallback() {
                  if (pollTimer) return;
                  pollTimer = setInterval(() => {
                    img.src = '/panel/frame?t=' + encodeURIComponent(tok) + '&ts=' + Date.now();
                  }, 120);
                }

                img.onerror = () => {
                  startPollFallback();
                  setTimeout(() => {
                    if (pollTimer) { clearInterval(pollTimer); pollTimer = null; }
                    startStream();
                  }, 3000);
                };

                document.body.addEventListener('click', () => {
                  mode = (mode + 1) % 3;
                  if (mode === 1) {
                    img.classList.add('fill');
                    document.documentElement.requestFullscreen?.().catch(() => {});
                  } else if (mode === 2) {
                    img.classList.remove('fill');
                  } else {
                    document.exitFullscreen?.().catch(() => {});
                  }
                  if ('wakeLock' in navigator) {
                    navigator.wakeLock.request('screen').catch(() => {});
                  }
                });

                setTimeout(() => hint.classList.add('hide'), 3500);
                if ('wakeLock' in navigator) { navigator.wakeLock.request('screen').catch(() => {}); }
                startStream();
              </script>
            </body>
            </html>
            """;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
