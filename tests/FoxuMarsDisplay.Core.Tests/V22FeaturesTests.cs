using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FoxuMarsDisplay.Core.Backends;
using FoxuMarsDisplay.Core.Config;
using FoxuMarsDisplay.Core.Host;
using FoxuMarsDisplay.Core.Sensors;
using FoxuMarsDisplay.Core.Themes;
using Xunit;

namespace FoxuMarsDisplay.Core.Tests;

public sealed class V22FeaturesTests
{
    [Fact]
    public void UsbDiagnosticReporter_ParsesEnglishAndSpanishPnputil_AndMasksSecretsAndPaths()
    {
        string enOutput = """
            Instance ID:                USB\VID_33C3&PID_F101\VMAXC2303600960S252800005
            Device Description:         USB Serial Device (COM4)
            Class Name:                 Ports
            Manufacturer Name:          Microsoft
            Driver Name:                usbser.inf
            Status:                     Started
            """;

        var enParsed = UsbDiagnosticReporter.ParsePnputilOutput(enOutput);
        Assert.Single(enParsed);
        Assert.Equal(@"USB\VID_33C3&PID_F101\VMAXC2303600960S252800005", enParsed[0].InstanceId);
        Assert.Equal("Started", enParsed[0].Status);
        Assert.Equal("Ports", enParsed[0].ClassName);

        string esOutput = """
            Id. de instancia:           USB\VID_2E8A&PID_0005\E6614103E7498629
            Descripción del dispositivo: Dispositivo serie USB (COM7)
            Nombre de clase:            Ports
            Nombre del fabricante:      Microsoft
            Nombre de controlador:      usbser.inf
            Estado:                     Iniciado
            """;

        var esParsed = UsbDiagnosticReporter.ParsePnputilOutput(esOutput);
        Assert.Single(esParsed);
        Assert.Equal(@"USB\VID_2E8A&PID_0005\E6614103E7498629", esParsed[0].InstanceId);
        Assert.Equal("Iniciado", esParsed[0].Status);

        Assert.Equal("VMAX****0005", UsbDiagnosticReporter.MaskSerial("VMAXC2303600960S252800005"));
        Assert.Equal("****", UsbDiagnosticReporter.MaskSerial("123456"));
        Assert.Equal(string.Empty, UsbDiagnosticReporter.MaskSerial(""));
        Assert.Equal(@"USB\VID_33C3&PID_F101\VMAX****0005", UsbDiagnosticReporter.MaskInstanceId(@"USB\VID_33C3&PID_F101\VMAXC2303600960S252800005"));

        var report = new UsbDiagnosticReport(
            DateTime.UtcNow,
            "2.1.2",
            "Windows Test",
            [
                new ScreenRuntimeStatus(
                    1, "SUPERSECRET123456", 360, 960, "Demo", @"C:\Users\PrivateUser\themes\MyDemo.smtheme",
                    100, 0, true, true, 10, 0, 0, 0, 0)
            ],
            [
                new UsbDiagnosticDevice(
                    "Waveshare RP2040 LCD", "2E8A", "0005", @"USB\VID_2E8A&PID_0005\E661****8629",
                    "E661****8629", "Ports", "Waveshare", "usbser", "Started", "COM7",
                    "Candidate", "", ["USB\\Class_02&SubClass_02"])
            ],
            42);

        string md = UsbDiagnosticReporter.FormatMarkdown(report);
        Assert.DoesNotContain("SUPERSECRET123456", md);
        Assert.DoesNotContain(@"C:\Users\PrivateUser", md);
        Assert.Contains("MyDemo.smtheme", md);
        Assert.Contains("2E8A:0005", md);
        Assert.Contains("SUPE****3456", md);

        string json = UsbDiagnosticReporter.FormatJson(report);
        Assert.DoesNotContain("SUPERSECRET123456", json);
        Assert.DoesNotContain("PrivateUser", json);

        string url = UsbDiagnosticReporter.BuildGitHubIssueUrl(report);
        Assert.StartsWith("https://github.com/oscarlosu-lab/FoxuMarsDisplay/issues/new?", url);
        Assert.True(url.Length < 4500);
    }

    [Fact]
    public void GameProfileMatcher_ResolvesPerGameRules_AndExcludesBrowsers()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\themes\cyberpunk.smtheme",
            @"C:\themes\elden.smtheme",
            @"C:\themes\generic_game.smtheme"
        };

        var profile = new ScreenProfile
        {
            SerialNumber = "TEST01",
            AutoSwitchOnGame = true,
            GameModeThemePath = @"C:\themes\generic_game.smtheme",
            GameProcessNames = ["hl2.exe"],
            GameThemeRules =
            [
                new GameThemeRule { ProcessName = "Cyberpunk2077.exe", ThemePath = @"C:\themes\cyberpunk.smtheme", Enabled = true },
                new GameThemeRule { ProcessName = "eldenring", ThemePath = @"C:\themes\elden.smtheme", Enabled = false }
            ]
        };

        // Per-game rule match (case-insensitive, .exe stripped)
        Assert.Equal(@"C:\themes\cyberpunk.smtheme",
            GameProfileMatcher.ResolveGameThemeOverride(profile, false, "cyberpunk2077", existing.Contains));

        // Disabled per-game rule falls back to generic when D3D fullscreen
        Assert.Equal(@"C:\themes\generic_game.smtheme",
            GameProfileMatcher.ResolveGameThemeOverride(profile, true, "eldenring.exe", existing.Contains));

        // Legacy GameProcessNames match
        Assert.Equal(@"C:\themes\generic_game.smtheme",
            GameProfileMatcher.ResolveGameThemeOverride(profile, false, "HL2", existing.Contains));

        // Browser exclusion prevents accidental fullscreen Game Mode trigger
        foreach (var browser in new[] { "chrome", "msedge.exe", "firefox", "brave", "thorium", "palemoon", "maxthon", "duckduckgo", "qqbrowser", "360se", "sogouexplorer" })
        {
            Assert.True(GameProfileMatcher.IsExcludedBrowserOrShell(browser), $"Expected {browser} excluded");
            Assert.Null(GameProfileMatcher.ResolveGameThemeOverride(profile, true, browser, existing.Contains));
        }

        // Disabled AutoSwitchOnGame always returns null
        profile.AutoSwitchOnGame = false;
        Assert.Null(GameProfileMatcher.ResolveGameThemeOverride(profile, true, "Cyberpunk2077", existing.Contains));
    }

    [Fact]
    public void ConfigStore_RoundTrips_GameThemeRules_Mqtt_AndWirelessPanel()
    {
        string tmpPath = Path.Combine(Path.GetTempPath(), $"foxu_cfg_v22_{Guid.NewGuid():N}.json");
        try
        {
            var store = new FoxuDisplayConfigStore(tmpPath);
            var cfg = new FoxuDisplayConfig
            {
                WirelessPanelEnabled = true,
                WirelessPanelPort = 47999,
                WirelessPanelToken = "abc123def456",
                WirelessPanelWidth = 800,
                WirelessPanelHeight = 480,
                HomeAssistantMqttEnabled = true,
                MqttHost = "broker.local",
                MqttPort = 1884,
                MqttUseTls = false,
                MqttPublishIntervalSec = 5,
                Screens =
                [
                    new ScreenProfile
                    {
                        SerialNumber = "SN01",
                        AutoSwitchOnGame = true,
                        GameThemeRules =
                        [
                            new GameThemeRule { ProcessName = "poe2", ThemePath = "poe2.smtheme", Enabled = true }
                        ]
                    }
                ]
            };

            store.Save(cfg);
            var loaded = store.LoadOrImportSoeyi();
            Assert.True(loaded.WirelessPanelEnabled);
            Assert.Equal(47999, loaded.WirelessPanelPort);
            Assert.Equal("abc123def456", loaded.WirelessPanelToken);
            Assert.True(loaded.HomeAssistantMqttEnabled);
            Assert.Equal("broker.local", loaded.MqttHost);
            Assert.Equal(1884, loaded.MqttPort);
            Assert.Single(loaded.Screens[0].GameThemeRules);
            Assert.Equal("poe2", loaded.Screens[0].GameThemeRules[0].ProcessName);
        }
        finally
        {
            if (File.Exists(tmpPath)) File.Delete(tmpPath);
        }
    }

    [Fact]
    public void HomeAssistantMqtt_PacketBuilders_AndPrivacyPayload_AreValid()
    {
        Assert.Equal(new byte[] { 0x00 }, HomeAssistantMqttPublisher.EncodeRemainingLength(0));
        Assert.Equal(new byte[] { 0x7F }, HomeAssistantMqttPublisher.EncodeRemainingLength(127));
        Assert.Equal(new byte[] { 0x80, 0x01 }, HomeAssistantMqttPublisher.EncodeRemainingLength(128));
        Assert.Equal(new byte[] { 0xFF, 0x7F }, HomeAssistantMqttPublisher.EncodeRemainingLength(16383));

        byte[] connect = HomeAssistantMqttPublisher.BuildConnectPacket("cid", "usr", "pwd", "t/avail", "offline", 60);
        Assert.Equal(0x10, connect[0]);
        Assert.Contains((byte)'M', connect);
        Assert.Contains((byte)'Q', connect);
        Assert.Contains((byte)'T', connect);

        byte[] pub = HomeAssistantMqttPublisher.BuildPublishPacket("t/state", Encoding.UTF8.GetBytes("{}"), retain: true);
        Assert.Equal(0x31, pub[0]);

        Assert.Equal(new byte[] { 0xC0, 0x00 }, HomeAssistantMqttPublisher.BuildPingReqPacket());
        Assert.Equal(new byte[] { 0xE0, 0x00 }, HomeAssistantMqttPublisher.BuildDisconnectPacket());

        var snap = new SensorSnapshot
        {
            CpuTemp = 55.4,
            CpuUsage = 32.1,
            GpuTemp = 61.8,
            GpuUsage = 80.2,
            Fps = 120.4,
            SongTitle = "PRIVATE_SONG_TITLE",
            Artist = "PRIVATE_ARTIST",
            WeatherCity = "PRIVATE_CITY",
            AdditionalGpus =
            [
                new GpuSensorReading("Second GPU", 48.2, 15.0, 900, 18.5, 22.0, 4000, 2.0, 8.0, 30)
            ]
        };

        string json = HomeAssistantMqttPublisher.BuildStatePayloadJson(snap, 2);
        Assert.DoesNotContain("PRIVATE_SONG_TITLE", json);
        Assert.DoesNotContain("PRIVATE_ARTIST", json);
        Assert.DoesNotContain("PRIVATE_CITY", json);

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(55.4, doc.RootElement.GetProperty("cpu_temp").GetDouble());
        Assert.Equal(120.4, doc.RootElement.GetProperty("fps").GetDouble());
        Assert.Equal(48.2, doc.RootElement.GetProperty("gpu2_temp").GetDouble());
        Assert.Equal(2, doc.RootElement.GetProperty("active_displays").GetInt32());

        var discovery = HomeAssistantMqttPublisher.BuildDiscoveryPayloads(
            "foxumars_test", "Test PC", "foxumars/test", "homeassistant", "2.1.2", additionalGpuCount: 1);
        Assert.True(discovery.Count >= 17);
        Assert.Contains(discovery, d => d.Topic == "homeassistant/sensor/foxumars_test/cpu_temp/config");
        Assert.Contains(discovery, d => d.Topic == "homeassistant/sensor/foxumars_test/gpu2_temp/config");
    }

    [Fact]
    public async Task HomeAssistantMqtt_PublishesOnlineDiscoveryAndState_ToLoopbackBroker()
    {
        using var broker = new TcpListener(IPAddress.Loopback, 0);
        broker.Start();
        int port = ((IPEndPoint)broker.LocalEndpoint).Port;

        var pubConnected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var brokerDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedTypes = new List<byte>();
        var brokerTask = Task.Run(async () =>
        {
            using var client = await broker.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            byte[] buf = new byte[8192];

            // Read CONNECT and reply CONNACK (accepted)
            int n = await stream.ReadAsync(buf);
            Assert.True(n > 10);
            Assert.Equal(0x10, buf[0]);
            receivedTypes.Add(buf[0]);
            await stream.WriteAsync(new byte[] { 0x20, 0x02, 0x00, 0x00 });
            await stream.FlushAsync();

            // Read subsequent PUBLISH / DISCONNECT packets until test finishes
            using var readCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                while (!readCts.IsCancellationRequested)
                {
                    int r = await stream.ReadAsync(buf, readCts.Token);
                    if (r <= 0) break;
                    receivedTypes.Add(buf[0]);
                    if ((buf[0] & 0xF0) == 0x30)
                        pubConnected.TrySetResult(true);
                    if (buf[0] == 0xE0) break;
                }
            }
            catch
            {
                // Timeout or peer closed cleanly
            }
            finally
            {
                brokerDone.TrySetResult(true);
            }
        });

        using var pub = new HomeAssistantMqttPublisher(
            new MqttPublishSettings("127.0.0.1", port, false, null, null, "foxumars/unit", true, "homeassistant", 2),
            () => new SensorSnapshot { CpuTemp = 50, GpuTemp = 60, CpuUsage = 20 },
            () => 1,
            "2.1.2");

        pub.Start();
        var gotPublish = await Task.WhenAny(pubConnected.Task, Task.Delay(4000)) == pubConnected.Task;
        Assert.True(gotPublish, $"MQTT publisher did not publish: {pub.LastStatus}");
        pub.Stop();
        await Task.WhenAny(brokerDone.Task, Task.Delay(2000));

        Assert.Contains((byte)0x10, receivedTypes);
        Assert.Contains(receivedTypes, b => (b & 0xF0) == 0x30);
    }

    [Fact]
    public async Task LocalHttpRemoteServer_ExposesHomeAssistantEndpoint_WithAuth()
    {
        int port = GetFreePort();
        using var server = new LocalHttpRemoteServer(
            port,
            "secret-ha",
            "2.1.2",
            () => [new ScreenRuntimeStatus(1, "SN1", 360, 960, "Demo", "demo.smtheme", 80, 0, true, false, 5, 0, 0, 0, 0)],
            () => new SensorSnapshot { CpuTemp = 47.5, GpuUsage = 66, Fps = 95 },
            _ => true);

        Assert.True(server.Start());
        using var http = new HttpClient();

        var unauth = await http.GetAsync($"{server.BaseUrl}api/homeassistant");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var ok = await http.GetAsync($"{server.BaseUrl}api/homeassistant?token=secret-ha");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        string body = await ok.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(47.5, doc.RootElement.GetProperty("cpu_temp").GetDouble());
        Assert.Equal(95, doc.RootElement.GetProperty("fps").GetDouble());
        Assert.Equal(1, doc.RootElement.GetProperty("active_displays").GetInt32());
    }

    [Theory]
    [InlineData("http://192.168.1.50:47822/panel?t=a1b2c3d4e5f6")]
    [InlineData("http://10.0.0.10:47822/panel?t=0123456789abcdef0123456789abcdef")]
    [InlineData("https://example.local/panel?t=short")]
    [InlineData("http://192.168.100.200:47822/panel?t=verylongtoken_0123456789_ABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789_abcdefghijklmnopqrstuvwxyz_end")]
    public void QrCodeMatrix_EncodesValidIsoPatterns_AndPngHeader(string url)
    {
        var qr = QrCodeMatrix.Encode(url);
        Assert.Equal(17 + qr.Version * 4, qr.Size);
        Assert.InRange(qr.Version, 1, 10);

        // Verify top-left, top-right, bottom-left finder patterns (7x7 outer ring)
        AssertFinderPattern(qr, 0, 0);
        AssertFinderPattern(qr, qr.Size - 7, 0);
        AssertFinderPattern(qr, 0, qr.Size - 7);

        // Verify timing patterns (row 6 and col 6 alternate dark/light starting dark at index 8)
        for (int i = 8; i < qr.Size - 8; i++)
        {
            bool expected = (i & 1) == 0;
            Assert.Equal(expected, qr[6, i]);
            Assert.Equal(expected, qr[i, 6]);
        }

        // Verify dark module at (4*V + 9, 8)
        Assert.True(qr[4 * qr.Version + 9, 8]);

        // Verify Reed-Solomon generator produces zero remainder on valid codeword
        byte[] gen = QrCodeMatrix.BuildRsGenerator(10);
        byte[] sampleData = [0x40, 0xD2, 0x75, 0x47, 0x76, 0x17, 0x32, 0x06, 0x27, 0x26, 0x96, 0xC6, 0xC6, 0x96, 0x70, 0xEC];
        byte[] ecc = QrCodeMatrix.ComputeRsRemainder(sampleData, gen);
        byte[] full = [.. sampleData, .. ecc];
        byte[] syndrome = QrCodeMatrix.ComputeRsRemainder(full, gen);
        Assert.All(syndrome, b => Assert.Equal(0, b));

        // Verify PNG output signature
        byte[] png = qr.RenderPngBytes(pixelsPerModule: 4);
        Assert.True(png.Length > 200);
        Assert.Equal(0x89, png[0]);
        Assert.Equal((byte)'P', png[1]);
        Assert.Equal((byte)'N', png[2]);
        Assert.Equal((byte)'G', png[3]);
    }

    [Fact]
    public async Task WirelessPanelServer_ServesHtml_EnforcesToken_AndStreamsJpeg()
    {
        int port = GetFreePort();
        using var server = new WirelessPanelServer(
            port,
            "pairtoken123",
            320,
            240,
            10,
            themePath: null,
            () => new SensorSnapshot { CpuTemp = 44, CpuUsage = 33, GpuTemp = 52, GpuUsage = 61, MemoryUsagePct = 48 },
            bindAddress: IPAddress.Loopback);

        Assert.True(server.Start());
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        string baseUrl = $"http://127.0.0.1:{port}";

        var htmlResp = await http.GetAsync($"{baseUrl}/panel?t=pairtoken123");
        Assert.Equal(HttpStatusCode.OK, htmlResp.StatusCode);
        string html = await htmlResp.Content.ReadAsStringAsync();
        Assert.Contains("/panel/stream", html);

        var unauth = await http.GetAsync($"{baseUrl}/panel/frame");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        var frameResp = await http.GetAsync($"{baseUrl}/panel/frame?t=pairtoken123");
        Assert.Equal(HttpStatusCode.OK, frameResp.StatusCode);
        byte[] jpeg = await frameResp.Content.ReadAsByteArrayAsync();
        Assert.True(jpeg.Length > 100);
        Assert.Equal(0xFF, jpeg[0]);
        Assert.Equal(0xD8, jpeg[1]);

        var statusResp = await http.GetAsync($"{baseUrl}/panel/status?t=pairtoken123");
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        string statusJson = await statusResp.Content.ReadAsStringAsync();
        Assert.Contains("\"ok\":true", statusJson);

        using var streamReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/panel/stream?t=pairtoken123");
        using var streamResp = await http.SendAsync(streamReq, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, streamResp.StatusCode);
        Assert.Contains("multipart/x-mixed-replace", streamResp.Content.Headers.ContentType?.ToString() ?? string.Empty);

        using var s = await streamResp.Content.ReadAsStreamAsync();
        byte[] chunk = new byte[512];
        int read = await s.ReadAsync(chunk);
        Assert.True(read > 30);
        string head = Encoding.ASCII.GetString(chunk, 0, read);
        Assert.Contains("--foxuframe", head);
        Assert.Contains("image/jpeg", head);
    }

    [Fact]
    public void MultiGpuSensors_AndRtssFpsParser_WorkAccurately()
    {
        var snap = new SensorSnapshot
        {
            GpuName = "Primary GPU",
            GpuTemp = 60,
            GpuUsage = 70,
            AdditionalGpus =
            [
                new GpuSensorReading("Secondary GPU", 51, 25, 1100, 32, 40, 5000, 3.2, 8.0, 42),
                new GpuSensorReading("Third GPU", 45, 10, 800, 12, 15, 3000, 1.5, 10.0, 20)
            ]
        };

        Assert.Equal(51, snap.GetNumericValue("GPU2T"));
        Assert.Equal(51, snap.GetNumericValue("gpu2.temp"));
        Assert.Equal(25, snap.GetNumericValue("gpu2.load"));
        Assert.Equal(40, snap.GetNumericValue("GPU2MEMLOAD"));
        Assert.Equal(3.2, snap.GetNumericValue("GPU2MEMUSED"));
        Assert.Equal("3.2GB", snap.FormatValue("GPU2MEMUSED", "GB"));
        Assert.Equal("Secondary GPU", snap.FormatValue("GPU2NAME", ""));
        Assert.Equal(45, snap.GetNumericValue("GPU3_TEMP"));
        Assert.Equal(15, snap.GetNumericValue("gpu3.vram"));
        Assert.Equal(0, snap.GetNumericValue("GPU4T"));

        // Synthetic RTSS shared memory v2 buffer
        byte[] rtss = new byte[256 + 320];
        BitConverter.GetBytes(0x52545353u).CopyTo(rtss, 0); // "RTSS"
        BitConverter.GetBytes(0x0002000Eu).CopyTo(rtss, 4); // v2.14
        BitConverter.GetBytes(320u).CopyTo(rtss, 8);        // appEntrySize
        BitConverter.GetBytes(256u).CopyTo(rtss, 12);       // appArrOffset
        BitConverter.GetBytes(1u).CopyTo(rtss, 16);         // appArrSize

        int e = 256;
        BitConverter.GetBytes(4242u).CopyTo(rtss, e + 0);   // PID
        BitConverter.GetBytes(1000u).CopyTo(rtss, e + 268); // dwTime0
        BitConverter.GetBytes(2000u).CopyTo(rtss, e + 272); // dwTime1 (1000ms)
        BitConverter.GetBytes(144u).CopyTo(rtss, e + 276);  // dwFrames => 144 FPS

        Assert.True(LightweightFpsProvider.TryParseRtssSharedMemoryV2(rtss, 4242u, out double fps));
        Assert.Equal(144.0, fps, 1);
        Assert.False(LightweightFpsProvider.TryParseRtssSharedMemoryV2(rtss, 9999u, out _));

        Assert.Equal(0, LightweightFpsProvider.ComputeFpsFromDelta(0, 1.0));
        Assert.Equal(0, LightweightFpsProvider.ComputeFpsFromDelta(10, 0.01));
        Assert.Equal(1000.0, LightweightFpsProvider.ComputeFpsFromDelta(5000, 1.0));
    }

    [Fact]
    public void LocalizationDictionaries_HaveFullKeyParityAcrossAllFiveLanguages()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string resDir = Path.Combine(repoRoot, "src", "FoxuMarsDisplay", "Resources");
        string[] langs = ["en", "es", "fr", "de", "pt"];
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        HashSet<string>? baselineKeys = null;
        foreach (var lang in langs)
        {
            string path = Path.Combine(resDir, $"Strings.{lang}.xaml");
            Assert.True(File.Exists(path), $"Missing localization file: {path}");
            var doc = XDocument.Load(path);
            var keys = doc.Descendants()
                .Select(el => el.Attribute(x + "Key")?.Value)
                .Where(k => !string.IsNullOrEmpty(k))
                .Select(k => k!)
                .ToHashSet(StringComparer.Ordinal);

            if (baselineKeys is null)
                baselineKeys = keys;
            else
            {
                var missing = baselineKeys.Except(keys).ToList();
                var extra = keys.Except(baselineKeys).ToList();
                Assert.True(missing.Count == 0 && extra.Count == 0,
                    $"Strings.{lang}.xaml key mismatch. Missing=[{string.Join(",", missing)}] Extra=[{string.Join(",", extra)}]");
            }
        }
    }

    private static void AssertFinderPattern(QrCodeMatrix qr, int ox, int oy)
    {
        for (int dy = 0; dy < 7; dy++)
        {
            for (int dx = 0; dx < 7; dx++)
            {
                bool expected = dx == 0 || dx == 6 || dy == 0 || dy == 6 ||
                                (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4);
                Assert.Equal(expected, qr[oy + dy, ox + dx]);
            }
        }
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
