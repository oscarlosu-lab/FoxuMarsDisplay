using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using FoxuMarsDisplay.Core.Sensors;

namespace FoxuMarsDisplay.Core.Host;

public sealed record MqttPublishSettings(
    string Host,
    int Port = 1883,
    bool UseTls = false,
    string? Username = null,
    string? Password = null,
    string? TopicPrefix = null,
    bool DiscoveryEnabled = true,
    string DiscoveryPrefix = "homeassistant",
    int PublishIntervalSec = 10);

/// <summary>
/// Minimal pure-.NET MQTT 3.1.1 publisher with Home Assistant auto-discovery.
/// Exports numeric hardware telemetry only (no titles, game names, songs, or IP addresses).
/// </summary>
public sealed class HomeAssistantMqttPublisher : IDisposable
{
    private readonly MqttPublishSettings _settings;
    private readonly Func<SensorSnapshot> _getSensors;
    private readonly Func<int> _getActiveDisplays;
    private readonly string _appVersion;
    private readonly string _deviceId;
    private readonly string _deviceName;
    private readonly string _topicPrefix;
    private readonly string _discoveryPrefix;

    private CancellationTokenSource? _cts;
    private Task? _loopTask;
    private volatile bool _isConnected;
    private volatile bool _disposed;
    private string _lastStatus = "Stopped";

    public bool IsConnected => _isConnected;
    public string LastStatus => Volatile.Read(ref _lastStatus);

    public HomeAssistantMqttPublisher(
        MqttPublishSettings settings,
        Func<SensorSnapshot> getSensors,
        Func<int> getActiveDisplays,
        string appVersion = AppVersionInfo.Current)
    {
        _settings = settings;
        _getSensors = getSensors;
        _getActiveDisplays = getActiveDisplays;
        _appVersion = string.IsNullOrWhiteSpace(appVersion) ? AppVersionInfo.Current : appVersion;

        string machine = SanitizeTopicSegment(Environment.MachineName);
        if (string.IsNullOrEmpty(machine)) machine = "pc";
        _deviceId = $"foxumars_{machine}";
        _deviceName = $"FoxuMarsDisplay ({Environment.MachineName})";
        _topicPrefix = string.IsNullOrWhiteSpace(settings.TopicPrefix)
            ? $"foxumars/{machine}"
            : settings.TopicPrefix.Trim().Trim('/');
        _discoveryPrefix = string.IsNullOrWhiteSpace(settings.DiscoveryPrefix)
            ? "homeassistant"
            : settings.DiscoveryPrefix.Trim().Trim('/');
    }

    public void Start()
    {
        if (_disposed || _loopTask != null || string.IsNullOrWhiteSpace(_settings.Host))
            return;

        _cts = new CancellationTokenSource();
        Volatile.Write(ref _lastStatus, "Connecting...");
        _loopTask = Task.Run(() => RunLoopAsync(_cts.Token), _cts.Token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _loopTask?.Wait(1500); } catch { }
        _loopTask = null;
        _cts?.Dispose();
        _cts = null;
        _isConnected = false;
        Volatile.Write(ref _lastStatus, "Stopped");
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        int intervalSec = Math.Clamp(_settings.PublishIntervalSec, 2, 3600);
        int[] backoffSec = [5, 15, 30];
        int failCount = 0;

        string stateTopic = $"{_topicPrefix}/state";
        string availTopic = $"{_topicPrefix}/availability";
        string clientId = $"{_deviceId}_{Environment.ProcessId}";

        while (!ct.IsCancellationRequested)
        {
            TcpClient? tcp = null;
            Stream? stream = null;
            try
            {
                tcp = new TcpClient();
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(TimeSpan.FromSeconds(5));
                    await tcp.ConnectAsync(_settings.Host.Trim(), Math.Clamp(_settings.Port, 1, 65535), connectCts.Token)
                        .ConfigureAwait(false);
                }

                stream = tcp.GetStream();
                if (_settings.UseTls)
                {
                    var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                    await ssl.AuthenticateAsClientAsync(_settings.Host.Trim()).ConfigureAwait(false);
                    stream = ssl;
                }

                var connectPkt = BuildConnectPacket(
                    clientId,
                    _settings.Username,
                    _settings.Password,
                    availTopic,
                    "offline",
                    keepAliveSec: (ushort)Math.Clamp(intervalSec * 3, 30, 300));
                await stream.WriteAsync(connectPkt, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);

                byte[] connAck = new byte[4];
                int readTotal = 0;
                using (var ackCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    ackCts.CancelAfter(TimeSpan.FromSeconds(5));
                    while (readTotal < 4)
                    {
                        int n = await stream.ReadAsync(connAck.AsMemory(readTotal, 4 - readTotal), ackCts.Token)
                            .ConfigureAwait(false);
                        if (n <= 0)
                            throw new IOException("MQTT broker closed connection before CONNACK.");
                        readTotal += n;
                    }
                }

                if (connAck[0] != 0x20 || connAck[1] != 0x02 || connAck[3] != 0x00)
                    throw new InvalidOperationException($"MQTT CONNACK rejected (code={connAck[3]}).");

                _isConnected = true;
                failCount = 0;
                Volatile.Write(ref _lastStatus, $"Connected ({_settings.Host}:{_settings.Port})");

                // Availability online (retained)
                await WritePacketAsync(stream, BuildPublishPacket(availTopic, Encoding.UTF8.GetBytes("online"), retain: true), ct)
                    .ConfigureAwait(false);

                // Discovery config payloads (retained)
                int lastDiscoveredExtraGpus = -1;
                if (_settings.DiscoveryEnabled)
                {
                    int extraGpus = _getSensors().AdditionalGpus.Count;
                    await PublishDiscoveryAsync(stream, extraGpus, ct).ConfigureAwait(false);
                    lastDiscoveredExtraGpus = extraGpus;
                }

                long lastPingMs = Environment.TickCount64;
                while (!ct.IsCancellationRequested)
                {
                    var snap = _getSensors();
                    if (_settings.DiscoveryEnabled && snap.AdditionalGpus.Count != lastDiscoveredExtraGpus)
                    {
                        await PublishDiscoveryAsync(stream, snap.AdditionalGpus.Count, ct).ConfigureAwait(false);
                        lastDiscoveredExtraGpus = snap.AdditionalGpus.Count;
                    }

                    string payload = BuildStatePayloadJson(snap, _getActiveDisplays());
                    await WritePacketAsync(stream, BuildPublishPacket(stateTopic, Encoding.UTF8.GetBytes(payload), retain: false), ct)
                        .ConfigureAwait(false);

                    long nowMs = Environment.TickCount64;
                    if (nowMs - lastPingMs >= 25_000)
                    {
                        await WritePacketAsync(stream, BuildPingReqPacket(), ct).ConfigureAwait(false);
                        lastPingMs = nowMs;
                    }

                    await Task.Delay(TimeSpan.FromSeconds(intervalSec), ct).ConfigureAwait(false);
                }

                // Clean shutdown
                try
                {
                    await WritePacketAsync(stream, BuildPublishPacket(availTopic, Encoding.UTF8.GetBytes("offline"), retain: true), CancellationToken.None)
                        .ConfigureAwait(false);
                    await WritePacketAsync(stream, BuildDisconnectPacket(), CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch { }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                if (stream != null && _isConnected)
                {
                    try
                    {
                        await WritePacketAsync(stream, BuildPublishPacket(availTopic, Encoding.UTF8.GetBytes("offline"), retain: true), CancellationToken.None)
                            .ConfigureAwait(false);
                        await WritePacketAsync(stream, BuildDisconnectPacket(), CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch { }
                }
                break;
            }
            catch (Exception ex)
            {
                _isConnected = false;
                Volatile.Write(ref _lastStatus, $"Error: {ex.Message}");
                int waitSec = backoffSec[Math.Min(failCount, backoffSec.Length - 1)];
                failCount++;
                try { await Task.Delay(TimeSpan.FromSeconds(waitSec), ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            finally
            {
                _isConnected = false;
                try { stream?.Dispose(); } catch { }
                try { tcp?.Dispose(); } catch { }
            }
        }
    }

    private async Task PublishDiscoveryAsync(Stream stream, int extraGpus, CancellationToken ct)
    {
        var entries = BuildDiscoveryPayloads(
            _deviceId,
            _deviceName,
            _topicPrefix,
            _discoveryPrefix,
            _appVersion,
            extraGpus);

        foreach (var (topic, payload) in entries)
        {
            await WritePacketAsync(stream, BuildPublishPacket(topic, Encoding.UTF8.GetBytes(payload), retain: true), ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task WritePacketAsync(Stream stream, byte[] packet, CancellationToken ct)
    {
        await stream.WriteAsync(packet, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static string SanitizeTopicSegment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                sb.Append(c);
            else if (c == ' ' || c == '.')
                sb.Append('_');
        }
        return sb.ToString().Trim('_');
    }

    public static string BuildStatePayloadJson(SensorSnapshot snap, int activeDisplays)
    {
        var dict = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["cpu_temp"] = Math.Round(snap.CpuTemp, 1),
            ["cpu_usage"] = Math.Round(snap.CpuUsage, 1),
            ["cpu_power"] = Math.Round(snap.CpuPowerW, 1),
            ["gpu_temp"] = Math.Round(snap.GpuTemp, 1),
            ["gpu_usage"] = Math.Round(snap.GpuUsage, 1),
            ["gpu_power"] = Math.Round(snap.GpuPowerW, 1),
            ["gpu_vram_load"] = Math.Round(snap.GpuMemoryLoad, 1),
            ["gpu_fan"] = Math.Round(snap.GpuFanPct, 0),
            ["memory_usage"] = Math.Round(snap.MemoryUsagePct, 1),
            ["disk_usage"] = Math.Round(snap.DiskUsagePct, 1),
            ["net_down_kbps"] = Math.Round(snap.NetDownKbps, 1),
            ["net_up_kbps"] = Math.Round(snap.NetUpKbps, 1),
            ["fps"] = Math.Round(snap.Fps, 1),
            ["active_displays"] = activeDisplays
        };

        for (int i = 0; i < snap.AdditionalGpus.Count; i++)
        {
            int idx = i + 2;
            var g = snap.AdditionalGpus[i];
            dict[$"gpu{idx}_temp"] = Math.Round(g.Temp, 1);
            dict[$"gpu{idx}_usage"] = Math.Round(g.Usage, 1);
            dict[$"gpu{idx}_vram_load"] = Math.Round(g.MemoryLoad, 1);
        }

        return JsonSerializer.Serialize(dict);
    }

    public static IReadOnlyList<(string Topic, string PayloadJson)> BuildDiscoveryPayloads(
        string deviceId,
        string deviceName,
        string topicPrefix,
        string discoveryPrefix,
        string appVersion,
        int additionalGpuCount = 0)
    {
        string devId = SanitizeTopicSegment(deviceId);
        if (string.IsNullOrEmpty(devId)) devId = "foxumars_pc";
        string pref = topicPrefix.Trim().Trim('/');
        string disc = string.IsNullOrWhiteSpace(discoveryPrefix) ? "homeassistant" : discoveryPrefix.Trim().Trim('/');

        string stateTopic = $"{pref}/state";
        string availTopic = $"{pref}/availability";

        var device = new Dictionary<string, object>
        {
            ["identifiers"] = new[] { devId },
            ["name"] = deviceName,
            ["manufacturer"] = "FoxuMarsDisplay",
            ["model"] = "PC Hardware Monitor",
            ["sw_version"] = appVersion
        };

        var specs = new List<(string Key, string Name, string Unit, string? DeviceClass)>
        {
            ("cpu_temp", "CPU Temperature", "°C", "temperature"),
            ("cpu_usage", "CPU Load", "%", null),
            ("cpu_power", "CPU Power", "W", "power"),
            ("gpu_temp", "GPU Temperature", "°C", "temperature"),
            ("gpu_usage", "GPU Load", "%", null),
            ("gpu_power", "GPU Power", "W", "power"),
            ("gpu_vram_load", "GPU VRAM Load", "%", null),
            ("gpu_fan", "GPU Fan", "%", null),
            ("memory_usage", "Memory Load", "%", null),
            ("disk_usage", "Disk Load", "%", null),
            ("net_down_kbps", "Network Download", "kB/s", "data_rate"),
            ("net_up_kbps", "Network Upload", "kB/s", "data_rate"),
            ("fps", "Game FPS", "fps", null),
            ("active_displays", "Active Displays", "", null)
        };

        for (int i = 0; i < Math.Max(0, additionalGpuCount); i++)
        {
            int idx = i + 2;
            specs.Add(($"gpu{idx}_temp", $"GPU {idx} Temperature", "°C", "temperature"));
            specs.Add(($"gpu{idx}_usage", $"GPU {idx} Load", "%", null));
            specs.Add(($"gpu{idx}_vram_load", $"GPU {idx} VRAM Load", "%", null));
        }

        var list = new List<(string, string)>(specs.Count);
        foreach (var (key, name, unit, deviceClass) in specs)
        {
            string topic = $"{disc}/sensor/{devId}/{key}/config";
            var payload = new Dictionary<string, object>
            {
                ["name"] = name,
                ["unique_id"] = $"{devId}_{key}",
                ["state_topic"] = stateTopic,
                ["availability_topic"] = availTopic,
                ["value_template"] = $"{{{{ value_json.{key} }}}}",
                ["state_class"] = "measurement",
                ["device"] = device
            };
            if (!string.IsNullOrEmpty(unit))
                payload["unit_of_measurement"] = unit;
            if (!string.IsNullOrEmpty(deviceClass))
                payload["device_class"] = deviceClass;

            list.Add((topic, JsonSerializer.Serialize(payload)));
        }

        return list;
    }

    public static byte[] EncodeRemainingLength(int length)
    {
        if (length < 0)
            throw new ArgumentOutOfRangeException(nameof(length));

        var bytes = new List<byte>(4);
        int x = length;
        do
        {
            byte digit = (byte)(x % 128);
            x /= 128;
            if (x > 0)
                digit |= 0x80;
            bytes.Add(digit);
        } while (x > 0);
        return bytes.ToArray();
    }

    public static byte[] BuildConnectPacket(
        string clientId,
        string? username,
        string? password,
        string? willTopic,
        string? willPayload,
        ushort keepAliveSec = 60)
    {
        using var body = new MemoryStream();
        WriteMqttString(body, "MQTT");
        body.WriteByte(0x04); // Protocol level 4 (MQTT 3.1.1)

        byte flags = 0x02; // Clean session
        bool hasWill = !string.IsNullOrWhiteSpace(willTopic) && willPayload != null;
        bool hasUser = !string.IsNullOrEmpty(username);
        bool hasPass = !string.IsNullOrEmpty(password);

        if (hasWill) flags |= 0x04 | 0x20; // Will flag + Will retain (QoS 0)
        if (hasUser) flags |= 0x80;
        if (hasPass) flags |= 0x40;

        body.WriteByte(flags);
        body.WriteByte((byte)(keepAliveSec >> 8));
        body.WriteByte((byte)(keepAliveSec & 0xFF));

        WriteMqttString(body, string.IsNullOrWhiteSpace(clientId) ? "foxumars" : clientId);
        if (hasWill)
        {
            WriteMqttString(body, willTopic!);
            WriteMqttString(body, willPayload!);
        }
        if (hasUser) WriteMqttString(body, username!);
        if (hasPass) WriteMqttString(body, password!);

        byte[] varAndPayload = body.ToArray();
        return WrapFixedHeader(0x10, varAndPayload);
    }

    public static byte[] BuildPublishPacket(string topic, byte[] payload, bool retain = false)
    {
        using var body = new MemoryStream();
        WriteMqttString(body, topic);
        if (payload.Length > 0)
            body.Write(payload, 0, payload.Length);

        byte header = retain ? (byte)0x31 : (byte)0x30;
        return WrapFixedHeader(header, body.ToArray());
    }

    public static byte[] BuildPingReqPacket() => [0xC0, 0x00];

    public static byte[] BuildDisconnectPacket() => [0xE0, 0x00];

    private static byte[] WrapFixedHeader(byte typeAndFlags, byte[] body)
    {
        byte[] remLen = EncodeRemainingLength(body.Length);
        byte[] pkt = new byte[1 + remLen.Length + body.Length];
        pkt[0] = typeAndFlags;
        Buffer.BlockCopy(remLen, 0, pkt, 1, remLen.Length);
        Buffer.BlockCopy(body, 0, pkt, 1 + remLen.Length, body.Length);
        return pkt;
    }

    private static void WriteMqttString(Stream s, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length > 65535)
            throw new ArgumentException("MQTT string exceeds 65535 UTF-8 bytes.");
        s.WriteByte((byte)(utf8.Length >> 8));
        s.WriteByte((byte)(utf8.Length & 0xFF));
        s.Write(utf8, 0, utf8.Length);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }
}
