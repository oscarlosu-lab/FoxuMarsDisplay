using System.Collections.Concurrent;
using System.Diagnostics;
using FoxuMarsDisplay.Core.Backends;
using FoxuMarsDisplay.Core.Config;
using FoxuMarsDisplay.Core.Rendering;
using FoxuMarsDisplay.Core.Sensors;
using FoxuMarsDisplay.Core.Themes;

namespace FoxuMarsDisplay.Core.Host;

public sealed record ScreenRuntimeStatus(
    uint Handle,
    string SerialNumber,
    int Width,
    int Height,
    string ThemeName,
    string ThemePath,
    int Brightness,
    int Rotation,
    bool IsEnabled,
    bool IsAnimated,
    long FramesSent,
    long FramesSkipped,
    long KeepAlivesSent,
    long BusyDrops,
    long SendErrors,
    int HardwareRotationOffset = 0,
    ThemeScaleMode ScaleMode = ThemeScaleMode.Auto);

/// <summary>
/// Central orchestrator for USB LCD displays: manages device attach/detach,
/// sensor polling, SkiaSharp dirty-region rendering, 500ms USB keep-alive
/// (preventing MS9132 2500ms OSD watchdog reboots), fullscreen game pause,
/// slideshows, and Named Pipe IPC.
/// </summary>
public sealed class DisplayHost : IDisposable
{
    public const int KeepAliveIntervalMs = 500;
    private const int BufferBusyReturnCode = -5;

    private sealed class ScreenSession : IDisposable
    {
        public DisplayDeviceInfo Device { get; }
        public ScreenProfile Profile { get; }
        public SkiaThemeRenderer? Renderer { get; set; }
        public DisplayTheme? Theme { get; set; }
        public long FramesSent;
        public long FramesSkipped;
        public long KeepAlivesSent;
        public long BusyDrops;
        public long SendErrors;
        public long LastSendMs;
        public long LastSlideshowSwitchMs;
        public int SlideshowIndex;
        public bool IsDisposed;
        public bool SlideshowLoadInFlight;
        public long ThemeGeneration;
        public string? ActiveOverrideThemePath;
        public string? NormalThemePath;
        public bool BlackSent;
        public int LastAppliedBrightness = -1;
        public readonly object SyncRoot = new();

        public ScreenSession(DisplayDeviceInfo device, ScreenProfile profile)
        {
            Device = device;
            Profile = profile;
        }

        public void Dispose()
        {
            lock (SyncRoot)
            {
                IsDisposed = true;
                Renderer?.Dispose();
                Renderer = null;
            }
        }
    }

    private sealed record SlideshowLoadRequest(
        List<(int Index, string Path)> Candidates,
        long Generation,
        int NativeWidth,
        int NativeHeight,
        int Brightness,
        int Rotation,
        int HardwareOffset,
        ThemeScaleMode ScaleMode);

    private sealed record SlideshowLoadedTheme(
        int Index,
        string Path,
        DisplayTheme Theme,
        SkiaThemeRenderer Renderer);

    private readonly IDisplayBackend _backend;
    private readonly LightweightSensorProvider _sensors;
    private readonly FoxuDisplayConfigStore _configStore;
    private readonly ConcurrentDictionary<uint, ScreenSession> _sessions = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly string? _customCacheDir;

    private IpcPipeServer? _ipcServer;
    private LocalHttpRemoteServer? _httpServer;
    private WirelessPanelServer? _wirelessPanelServer;
    private HomeAssistantMqttPublisher? _mqttPublisher;
    private CancellationTokenSource? _cts;
    private Task? _renderLoopTask;
    private int _targetFps;
    private bool _dryRun;
    private volatile bool _isFullscreenPaused;
    private volatile bool _isFullscreenGameActive;
    private string _lastForegroundProcess = string.Empty;

    public FoxuDisplayConfig Config { get; }
    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;
    public bool IsFullscreenPaused => _isFullscreenPaused;
    public SensorSnapshot CurrentSensors => _sensors.Current;
    public string HttpRemoteUrl => $"http://127.0.0.1:{Math.Clamp(Config.HttpRemotePort, 1024, 65535)}/";
    public bool IsWirelessPanelRunning => _wirelessPanelServer?.IsListening == true;
    public int WirelessPanelClients => _wirelessPanelServer?.ActiveClientCount ?? 0;
    public string WirelessPanelUrl => _wirelessPanelServer?.PairingUrl
        ?? $"http://{WirelessPanelServer.GetLocalLanIpv4Address()}:{Math.Clamp(Config.WirelessPanelPort, 1024, 65535)}/panel?t={Uri.EscapeDataString(Config.WirelessPanelToken ?? string.Empty)}";
    public bool IsMqttConnected => _mqttPublisher?.IsConnected == true;
    public string MqttStatusText => _mqttPublisher?.LastStatus ?? "Stopped";

    public event Action? StateChanged;
    public event Action? ShowWindowRequested;

    public DisplayHost(
        IDisplayBackend? backend = null,
        LightweightSensorProvider? sensors = null,
        FoxuDisplayConfigStore? configStore = null,
        FoxuDisplayConfig? config = null,
        string? customCacheDir = null)
    {
        _backend = backend ?? new CompositeDisplayBackend();
        _sensors = sensors ?? new LightweightSensorProvider();
        _configStore = configStore ?? new FoxuDisplayConfigStore();
        Config = config ?? _configStore.LoadOrImportSoeyi();
        _targetFps = Math.Clamp(Config.TargetFps, 1, 60);
        _sensors.LyricsOffsetMs = Config.LyricsOffsetMs;
        _sensors.SetWeatherLocation(Config.WeatherCity, Config.WeatherLatitude, Config.WeatherLongitude);
        _customCacheDir = customCacheDir;

        _backend.DeviceAttached += OnDeviceAttached;
        _backend.DeviceDetached += OnDeviceDetached;
    }

    public void Start(bool dryRun = false, bool enableIpc = true)
    {
        if (_cts is not null) return;
        _dryRun = dryRun;
        _cts = new CancellationTokenSource();

        _sensors.Start(1000);

        if (!_dryRun)
        {
            _backend.Start(Config.NativeLogLevel);
            foreach (var dev in _backend.Devices)
                OnDeviceAttached(dev);
        }

        if (enableIpc)
        {
            _ipcServer = new IpcPipeServer(HandleIpcRequest);
            _ipcServer.Start();
        }

        if (Config.HttpRemoteEnabled)
            StartHttpRemoteInternal();

        if (Config.WirelessPanelEnabled)
            StartWirelessPanelInternal();

        if (Config.HomeAssistantMqttEnabled)
            StartMqttPublisherInternal();

        _renderLoopTask = Task.Run(() => RenderLoopAsync(_cts.Token), _cts.Token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _renderLoopTask?.Wait(1500); } catch { }
        _ipcServer?.Dispose();
        _ipcServer = null;
        _httpServer?.Dispose();
        _httpServer = null;
        _wirelessPanelServer?.Dispose();
        _wirelessPanelServer = null;
        _mqttPublisher?.Dispose();
        _mqttPublisher = null;

        foreach (var kv in _sessions)
            kv.Value.Dispose();
        _sessions.Clear();

        if (!_dryRun)
            _backend.Stop();

        _sensors.Dispose();
        _cts?.Dispose();
        _cts = null;
    }

    public void SetTargetFps(int fps)
    {
        _targetFps = Math.Clamp(fps, 1, 60);
        Config.TargetFps = _targetFps;
        SaveConfig();
    }

    public void SetLyricsOffsetMs(int offsetMs)
    {
        int clamped = Math.Clamp(offsetMs, -10_000, 10_000);
        Config.LyricsOffsetMs = clamped;
        _sensors.LyricsOffsetMs = clamped;
        SaveConfig();
    }

    public void SetWeatherLocation(string? city, double? latitude, double? longitude)
    {
        if (latitude.HasValue && longitude.HasValue &&
            double.IsFinite(latitude.Value) && double.IsFinite(longitude.Value) &&
            latitude.Value is >= -90.0 and <= 90.0 &&
            longitude.Value is >= -180.0 and <= 180.0)
        {
            Config.WeatherCity = (city ?? string.Empty).Trim();
            Config.WeatherLatitude = Math.Round(latitude.Value, 6);
            Config.WeatherLongitude = Math.Round(longitude.Value, 6);
        }
        else
        {
            Config.WeatherCity = string.Empty;
            Config.WeatherLatitude = null;
            Config.WeatherLongitude = null;
        }

        _sensors.SetWeatherLocation(Config.WeatherCity, Config.WeatherLatitude, Config.WeatherLongitude);
        SaveConfig();
    }

    public bool SetHttpRemoteEnabled(bool enabled, int? port = null)
    {
        if (port.HasValue)
            Config.HttpRemotePort = Math.Clamp(port.Value, 1024, 65535);
        Config.HttpRemoteEnabled = enabled;
        SaveConfig();

        if (!IsRunning)
            return true;

        _httpServer?.Dispose();
        _httpServer = null;
        return !enabled || StartHttpRemoteInternal();
    }

    public bool ConfigureWirelessPanel(
        bool enabled,
        int? port = null,
        int? width = null,
        int? height = null,
        int? fps = null,
        string? themePath = null)
    {
        if (port.HasValue) Config.WirelessPanelPort = Math.Clamp(port.Value, 1024, 65535);
        if (width.HasValue) Config.WirelessPanelWidth = Math.Clamp(width.Value, 160, 1920);
        if (height.HasValue) Config.WirelessPanelHeight = Math.Clamp(height.Value, 160, 1920);
        if (fps.HasValue) Config.WirelessPanelFps = Math.Clamp(fps.Value, 1, 30);
        if (themePath != null) Config.WirelessPanelThemePath = themePath.Trim();
        if (string.IsNullOrWhiteSpace(Config.WirelessPanelToken))
            Config.WirelessPanelToken = WirelessPanelServer.GeneratePairingToken();

        Config.WirelessPanelEnabled = enabled;
        SaveConfig();

        if (!IsRunning)
            return true;

        _wirelessPanelServer?.Dispose();
        _wirelessPanelServer = null;
        return !enabled || StartWirelessPanelInternal();
    }

    public bool RegenerateWirelessPanelToken()
    {
        Config.WirelessPanelToken = WirelessPanelServer.GeneratePairingToken();
        SaveConfig();

        if (!IsRunning || !Config.WirelessPanelEnabled)
            return true;

        _wirelessPanelServer?.Dispose();
        _wirelessPanelServer = null;
        return StartWirelessPanelInternal();
    }

    public byte[] GetWirelessPanelQrPngBytes(int pixelsPerModule = 6)
    {
        if (string.IsNullOrWhiteSpace(Config.WirelessPanelToken))
        {
            Config.WirelessPanelToken = WirelessPanelServer.GeneratePairingToken();
            SaveConfig();
        }
        return _wirelessPanelServer?.RenderQrPngBytes(pixelsPerModule)
               ?? QrCodeMatrix.Encode(WirelessPanelUrl).RenderPngBytes(pixelsPerModule);
    }

    public void ConfigureHomeAssistantMqtt(
        bool enabled,
        string host,
        int port,
        bool useTls,
        string username,
        string password,
        bool discoveryEnabled,
        string discoveryPrefix,
        int intervalSec)
    {
        Config.HomeAssistantMqttEnabled = enabled;
        Config.MqttHost = (host ?? string.Empty).Trim();
        Config.MqttPort = Math.Clamp(port, 1, 65535);
        Config.MqttUseTls = useTls;
        Config.MqttUsername = (username ?? string.Empty).Trim();
        Config.MqttPassword = password ?? string.Empty;
        Config.MqttDiscoveryEnabled = discoveryEnabled;
        Config.MqttDiscoveryPrefix = string.IsNullOrWhiteSpace(discoveryPrefix) ? "homeassistant" : discoveryPrefix.Trim().Trim('/');
        Config.MqttPublishIntervalSec = Math.Clamp(intervalSec, 2, 3600);
        SaveConfig();

        _mqttPublisher?.Dispose();
        _mqttPublisher = null;

        if (IsRunning && Config.HomeAssistantMqttEnabled && !string.IsNullOrWhiteSpace(Config.MqttHost))
            StartMqttPublisherInternal();
    }

    public bool SetAutoSwitchOnGame(string serialNumber, bool enabled, string? fallbackThemePath = null)
    {
        var profile = FoxuDisplayConfigStore.FindProfile(Config, serialNumber);
        if (profile is null) return false;

        profile.AutoSwitchOnGame = enabled;
        if (fallbackThemePath != null)
            profile.GameModeThemePath = string.IsNullOrWhiteSpace(fallbackThemePath) ? null : fallbackThemePath.Trim();

        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool UpsertGameThemeRule(string serialNumber, string processName, string themePath, bool enabled = true)
    {
        var profile = FoxuDisplayConfigStore.FindProfile(Config, serialNumber);
        if (profile is null) return false;

        string norm = GameProfileMatcher.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(norm) || string.IsNullOrWhiteSpace(themePath))
            return false;

        profile.GameThemeRules ??= [];
        var existing = profile.GameThemeRules.FirstOrDefault(r =>
            GameProfileMatcher.NormalizeProcessName(r.ProcessName).Equals(norm, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            existing.ProcessName = norm;
            existing.ThemePath = themePath.Trim();
            existing.Enabled = enabled;
        }
        else
        {
            profile.GameThemeRules.Add(new GameThemeRule
            {
                ProcessName = norm,
                ThemePath = themePath.Trim(),
                Enabled = enabled
            });
        }

        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool RemoveGameThemeRule(string serialNumber, string processName)
    {
        var profile = FoxuDisplayConfigStore.FindProfile(Config, serialNumber);
        if (profile is null) return false;

        string norm = GameProfileMatcher.NormalizeProcessName(processName);
        int removed = profile.GameThemeRules.RemoveAll(r =>
            GameProfileMatcher.NormalizeProcessName(r.ProcessName).Equals(norm, StringComparison.OrdinalIgnoreCase));
        if (removed > 0)
        {
            SaveConfig();
            StateChanged?.Invoke();
        }
        return removed > 0;
    }

    private bool StartWirelessPanelInternal()
    {
        if (string.IsNullOrWhiteSpace(Config.WirelessPanelToken))
        {
            Config.WirelessPanelToken = WirelessPanelServer.GeneratePairingToken();
            SaveConfig();
        }

        _wirelessPanelServer = new WirelessPanelServer(
            Config.WirelessPanelPort,
            Config.WirelessPanelToken,
            Config.WirelessPanelWidth,
            Config.WirelessPanelHeight,
            Config.WirelessPanelFps,
            string.IsNullOrWhiteSpace(Config.WirelessPanelThemePath) ? null : Config.WirelessPanelThemePath,
            () => _sensors.Current,
            _customCacheDir);
        return _wirelessPanelServer.Start();
    }

    private void StartMqttPublisherInternal()
    {
        if (string.IsNullOrWhiteSpace(Config.MqttHost))
            return;

        _mqttPublisher = new HomeAssistantMqttPublisher(
            new MqttPublishSettings(
                Config.MqttHost,
                Config.MqttPort,
                Config.MqttUseTls,
                Config.MqttUsername,
                Config.MqttPassword,
                Config.MqttTopicPrefix,
                Config.MqttDiscoveryEnabled,
                Config.MqttDiscoveryPrefix,
                Config.MqttPublishIntervalSec),
            () => _sensors.Current,
            () => _sessions.Values.Count(s => s.Profile.IsEnabled),
            AppVersionInfo.Current);
        _mqttPublisher.Start();
    }

    public void ApplyNightBrightnessScheduleNow(DateTime? nowOverride = null)
    {
        int hour = (nowOverride ?? DateTime.Now).Hour;
        foreach (var session in _sessions.Values)
        {
            int effective = BrightnessSchedule.ComputeEffectiveBrightness(
                session.Profile.Brightness,
                Config.NightBrightnessEnabled,
                Config.NightStartHour,
                Config.NightEndHour,
                Config.NightBrightnessPct,
                hour);

            if (session.LastAppliedBrightness == effective)
                continue;

            bool hwOk = !_dryRun && _backend.TrySetHardwareBrightness(session.Device.Handle, effective);
            lock (session.SyncRoot)
            {
                session.LastAppliedBrightness = effective;
                if (session.Renderer is not null)
                    session.Renderer.Brightness = hwOk ? 100 : effective;
                session.LastSendMs = 0;
            }
        }
    }

    private bool StartHttpRemoteInternal()
    {
        _httpServer = new LocalHttpRemoteServer(
            Config.HttpRemotePort,
            Config.HttpRemoteToken,
            AppVersionInfo.Current,
            GetStatuses,
            () => _sensors.Current,
            HandleRemoteCommand);
        return _httpServer.Start();
    }

    private bool HandleRemoteCommand(LocalHttpRemoteServer.RemoteCommand cmd)
    {
        return cmd.Action switch
        {
            "set_brightness" when !string.IsNullOrWhiteSpace(cmd.Serial) && cmd.IntValue.HasValue =>
                SetBrightness(cmd.Serial, cmd.IntValue.Value),
            "set_rotation" when !string.IsNullOrWhiteSpace(cmd.Serial) && cmd.IntValue.HasValue =>
                SetRotation(cmd.Serial, cmd.IntValue.Value),
            "set_enabled" when !string.IsNullOrWhiteSpace(cmd.Serial) && cmd.FlagValue.HasValue =>
                SetScreenEnabled(cmd.Serial, cmd.FlagValue.Value),
            "apply_theme" when !string.IsNullOrWhiteSpace(cmd.Serial) && !string.IsNullOrWhiteSpace(cmd.StringValue) =>
                ApplyTheme(cmd.Serial, cmd.StringValue),
            "set_fps" when cmd.IntValue.HasValue =>
                RunOk(() => SetTargetFps(cmd.IntValue.Value)),
            _ => false
        };
    }

    private static bool RunOk(Action action)
    {
        action();
        return true;
    }

    public void SaveConfig() => _configStore.Save(Config);

    public IReadOnlyList<ScreenRuntimeStatus> GetStatuses()
    {
        var list = new List<ScreenRuntimeStatus>(_sessions.Count);
        foreach (var s in _sessions.Values.OrderBy(x => x.Device.SerialNumber, StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new ScreenRuntimeStatus(
                s.Device.Handle,
                s.Device.SerialNumber,
                s.Device.NativeWidth,
                s.Device.NativeHeight,
                s.Theme?.Name ?? "(No theme)",
                s.Profile.ThemePath,
                s.Profile.Brightness,
                s.Renderer?.EffectiveRotation ?? s.Profile.Rotation,
                s.Profile.IsEnabled,
                s.Renderer?.IsAnimated ?? false,
                Interlocked.Read(ref s.FramesSent),
                Interlocked.Read(ref s.FramesSkipped),
                Interlocked.Read(ref s.KeepAlivesSent),
                Interlocked.Read(ref s.BusyDrops),
                Interlocked.Read(ref s.SendErrors),
                s.Renderer?.HardwareRotationOffset ?? ResolveHardwareOffset(s.Device, s.Profile),
                s.Profile.ScaleMode));
        }
        return list;
    }

    public bool ApplyTheme(string serialNumber, string themePath, string? schemeJsonPath = null)
    {
        var session = FindSession(serialNumber);
        if (session is null) return false;

        var theme = UnifiedThemeLoader.Load(themePath, schemeJsonPath);
        if (theme is null) return false;

        lock (session.SyncRoot)
        {
            session.ThemeGeneration++;
            session.Renderer?.Dispose();
            session.Theme = theme;
            session.Profile.ThemePath = themePath;
            session.Profile.SchemeJsonPath = schemeJsonPath;
            if (session.Profile.SlideshowThemes is { Count: > 0 } slideList)
            {
                int idx = slideList.FindIndex(p => string.Equals(p, themePath, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    session.SlideshowIndex = idx;
                    session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
                }
            }
            session.Renderer = new SkiaThemeRenderer(
                theme,
                session.Device.NativeWidth,
                session.Device.NativeHeight,
                _targetFps,
                session.Profile.Brightness,
                session.Profile.Rotation,
                _customCacheDir,
                ResolveHardwareOffset(session.Device, session.Profile),
                session.Profile.ScaleMode);
            session.BlackSent = false;
            session.LastSendMs = 0; // force immediate send
        }

        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool SetBrightness(string serialNumber, int brightness)
    {
        var session = FindSession(serialNumber);
        if (session is null) return false;

        int clamped = Math.Clamp(brightness, 0, 100);
        int effective = BrightnessSchedule.ComputeEffectiveBrightness(
            clamped,
            Config.NightBrightnessEnabled,
            Config.NightStartHour,
            Config.NightEndHour,
            Config.NightBrightnessPct,
            DateTime.Now.Hour);
        bool hwOk = !_dryRun && _backend.TrySetHardwareBrightness(session.Device.Handle, effective);
        lock (session.SyncRoot)
        {
            session.Profile.Brightness = clamped;
            session.LastAppliedBrightness = effective;
            if (session.Renderer is not null)
                session.Renderer.Brightness = hwOk ? 100 : effective;
            session.LastSendMs = 0;
        }
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool SetRotation(string serialNumber, int rotation)
    {
        var session = FindSession(serialNumber);
        if (session is null) return false;

        int norm = ((rotation % 4) + 4) % 4;
        lock (session.SyncRoot)
        {
            session.Profile.Rotation = norm;
            session.Renderer?.SetRotation(norm);
            session.LastSendMs = 0;
        }
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool SetScaleMode(string serialNumber, ThemeScaleMode mode)
    {
        var session = FindSession(serialNumber);
        if (session is null) return false;

        lock (session.SyncRoot)
        {
            session.Profile.ScaleMode = mode;
            session.Renderer?.SetScaleMode(mode);
            session.LastSendMs = 0;
        }
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool SetScreenEnabled(string serialNumber, bool enabled)
    {
        var session = FindSession(serialNumber);
        if (session is null) return false;

        lock (session.SyncRoot)
        {
            session.Profile.IsEnabled = enabled;
            session.BlackSent = false;
            session.LastSendMs = 0;
        }
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool ConfigureSlideshow(string serialNumber, bool enabled, int intervalSec, bool shuffle)
    {
        if (string.IsNullOrWhiteSpace(serialNumber)) return false;

        var profile = FoxuDisplayConfigStore.GetOrCreateProfile(Config, serialNumber);
        int clampedInterval = Math.Clamp(intervalSec, 5, 86400);
        var session = FindSession(serialNumber);

        if (session is not null)
        {
            lock (session.SyncRoot)
            {
                session.Profile.SlideshowEnabled = enabled;
                session.Profile.SlideshowIntervalSec = clampedInterval;
                session.Profile.SlideshowShuffle = shuffle;
                if (enabled)
                    session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
            }
        }
        else
        {
            profile.SlideshowEnabled = enabled;
            profile.SlideshowIntervalSec = clampedInterval;
            profile.SlideshowShuffle = shuffle;
        }

        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool AddSlideshowTheme(string serialNumber, string themePath)
    {
        if (string.IsNullOrWhiteSpace(serialNumber) || string.IsNullOrWhiteSpace(themePath))
            return false;

        string cleaned = themePath.Trim();
        var profile = FoxuDisplayConfigStore.GetOrCreateProfile(Config, serialNumber);
        var session = FindSession(serialNumber);

        bool added = false;
        if (session is not null)
        {
            lock (session.SyncRoot)
            {
                session.Profile.SlideshowThemes ??= [];
                if (!session.Profile.SlideshowThemes.Any(p => string.Equals(p, cleaned, StringComparison.OrdinalIgnoreCase)))
                {
                    session.Profile.SlideshowThemes.Add(cleaned);
                    added = true;
                }
            }
        }
        else
        {
            profile.SlideshowThemes ??= [];
            if (!profile.SlideshowThemes.Any(p => string.Equals(p, cleaned, StringComparison.OrdinalIgnoreCase)))
            {
                profile.SlideshowThemes.Add(cleaned);
                added = true;
            }
        }

        if (!added) return false;
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool RemoveSlideshowTheme(string serialNumber, int index)
    {
        if (string.IsNullOrWhiteSpace(serialNumber)) return false;

        var profile = FoxuDisplayConfigStore.GetOrCreateProfile(Config, serialNumber);
        var session = FindSession(serialNumber);

        bool removed = false;
        if (session is not null)
        {
            lock (session.SyncRoot)
            {
                var list = session.Profile.SlideshowThemes;
                if (list is not null && index >= 0 && index < list.Count)
                {
                    list.RemoveAt(index);
                    if (list.Count == 0)
                        session.SlideshowIndex = 0;
                    else if (session.SlideshowIndex >= list.Count)
                        session.SlideshowIndex = list.Count - 1;
                    removed = true;
                }
            }
        }
        else if (profile.SlideshowThemes is not null && index >= 0 && index < profile.SlideshowThemes.Count)
        {
            profile.SlideshowThemes.RemoveAt(index);
            removed = true;
        }

        if (!removed) return false;
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool MoveSlideshowTheme(string serialNumber, int oldIndex, int newIndex)
    {
        if (string.IsNullOrWhiteSpace(serialNumber) || oldIndex == newIndex) return false;

        var profile = FoxuDisplayConfigStore.GetOrCreateProfile(Config, serialNumber);
        var session = FindSession(serialNumber);

        bool moved = false;
        if (session is not null)
        {
            lock (session.SyncRoot)
            {
                var list = session.Profile.SlideshowThemes;
                if (list is not null && oldIndex >= 0 && oldIndex < list.Count && newIndex >= 0 && newIndex < list.Count)
                {
                    string item = list[oldIndex];
                    list.RemoveAt(oldIndex);
                    list.Insert(newIndex, item);

                    if (session.SlideshowIndex == oldIndex)
                        session.SlideshowIndex = newIndex;
                    else if (oldIndex < session.SlideshowIndex && newIndex >= session.SlideshowIndex)
                        session.SlideshowIndex--;
                    else if (oldIndex > session.SlideshowIndex && newIndex <= session.SlideshowIndex)
                        session.SlideshowIndex++;
                    moved = true;
                }
            }
        }
        else if (profile.SlideshowThemes is not null &&
                 oldIndex >= 0 && oldIndex < profile.SlideshowThemes.Count &&
                 newIndex >= 0 && newIndex < profile.SlideshowThemes.Count)
        {
            string item = profile.SlideshowThemes[oldIndex];
            profile.SlideshowThemes.RemoveAt(oldIndex);
            profile.SlideshowThemes.Insert(newIndex, item);
            moved = true;
        }

        if (!moved) return false;
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    public bool AdvanceSlideshowNow(string serialNumber)
    {
        if (string.IsNullOrWhiteSpace(serialNumber)) return false;

        var session = FindSession(serialNumber);
        bool advanced = false;
        if (session is not null)
        {
            SlideshowLoadRequest? req;
            bool hasOverride;
            lock (session.SyncRoot)
            {
                if (session.IsDisposed || session.Profile.SlideshowThemes is not { Count: > 1 })
                    return false;

                hasOverride = session.ActiveOverrideThemePath is not null;
                req = BuildSlideshowLoadRequestLocked(session);
            }

            if (req is null || req.Candidates.Count == 0)
                return false;

            if (hasOverride)
            {
                (int Index, string Path)? chosen = PickFirstValidSlideshowCandidate(req.Candidates);
                if (chosen is null)
                {
                    lock (session.SyncRoot)
                    {
                        if (!session.IsDisposed)
                            session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
                    }
                    return false;
                }

                bool needNormalLoad = false;
                lock (session.SyncRoot)
                {
                    if (session.IsDisposed)
                        return false;

                    if (session.ActiveOverrideThemePath is not null)
                    {
                        UpdateSlideshowSelectionMetadataLocked(session, chosen.Value.Index, chosen.Value.Path, _clock.ElapsedMilliseconds);
                        session.NormalThemePath = chosen.Value.Path;
                        advanced = true;
                    }
                    else
                    {
                        needNormalLoad = true;
                    }
                }

                if (needNormalLoad)
                {
                    var loaded = LoadFirstValidSlideshowTheme(req);
                    if (loaded is not null)
                    {
                        lock (session.SyncRoot)
                        {
                            if (!session.IsDisposed && session.ActiveOverrideThemePath is not null)
                            {
                                loaded.Renderer.Dispose();
                                UpdateSlideshowSelectionMetadataLocked(session, loaded.Index, loaded.Path, _clock.ElapsedMilliseconds);
                                session.NormalThemePath = loaded.Path;
                                advanced = true;
                            }
                            else
                            {
                                advanced = TryCommitSlideshowRendererLocked(session, loaded, req.Generation, _clock.ElapsedMilliseconds);
                            }
                        }
                    }
                }
            }
            else
            {
                var loaded = LoadFirstValidSlideshowTheme(req);
                if (loaded is null)
                {
                    lock (session.SyncRoot)
                    {
                        if (!session.IsDisposed)
                            session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
                    }
                    return false;
                }

                lock (session.SyncRoot)
                {
                    if (!session.IsDisposed && session.ActiveOverrideThemePath is not null)
                    {
                        loaded.Renderer.Dispose();
                        UpdateSlideshowSelectionMetadataLocked(session, loaded.Index, loaded.Path, _clock.ElapsedMilliseconds);
                        session.NormalThemePath = loaded.Path;
                        advanced = true;
                    }
                    else
                    {
                        advanced = TryCommitSlideshowRendererLocked(session, loaded, req.Generation, _clock.ElapsedMilliseconds);
                    }
                }
            }
        }
        else
        {
            var profile = FoxuDisplayConfigStore.FindProfile(Config, serialNumber);
            if (profile?.SlideshowThemes is not { Count: > 1 } list)
                return false;

            int curIdx = list.FindIndex(p => string.Equals(p, profile.ThemePath, StringComparison.OrdinalIgnoreCase));
            int nextIdx = profile.SlideshowShuffle
                ? PickNextShuffleIndex(list.Count, curIdx < 0 ? 0 : curIdx)
                : (curIdx + 1) % list.Count;
            profile.ThemePath = list[nextIdx];
            advanced = true;
        }

        if (!advanced) return false;
        SaveConfig();
        StateChanged?.Invoke();
        return true;
    }

    private static int PickNextShuffleIndex(int count, int currentIndex)
    {
        if (count <= 1) return 0;
        int offset = Random.Shared.Next(1, count);
        return (Math.Max(0, currentIndex) + offset) % count;
    }

    private SlideshowLoadRequest? BuildSlideshowLoadRequestLocked(ScreenSession session)
    {
        var list = session.Profile.SlideshowThemes;
        if (list is null || list.Count <= 1)
            return null;

        int count = list.Count;
        int startIndex = Math.Clamp(session.SlideshowIndex, 0, count - 1);
        int candidateStart = session.Profile.SlideshowShuffle
            ? PickNextShuffleIndex(count, startIndex)
            : (startIndex + 1) % count;

        var candidates = new List<(int Index, string Path)>(count);
        for (int attempt = 0; attempt < count; attempt++)
        {
            int idx = (candidateStart + attempt) % count;
            if (idx == startIndex && count > 1 && attempt < count - 1)
                continue;

            string nextPath = list[idx];
            if (string.IsNullOrWhiteSpace(nextPath))
                continue;

            candidates.Add((idx, nextPath));
        }

        if (candidates.Count == 0)
            return null;

        int effectiveBrightness = session.LastAppliedBrightness >= 0
            ? session.LastAppliedBrightness
            : session.Profile.Brightness;

        return new SlideshowLoadRequest(
            candidates,
            session.ThemeGeneration,
            session.Device.NativeWidth,
            session.Device.NativeHeight,
            effectiveBrightness,
            session.Profile.Rotation,
            ResolveHardwareOffset(session.Device, session.Profile),
            session.Profile.ScaleMode);
    }

    private static (int Index, string Path)? PickFirstValidSlideshowCandidate(IReadOnlyList<(int Index, string Path)> candidates)
    {
        foreach (var (idx, path) in candidates)
        {
            try
            {
                if (UnifiedThemeLoader.Load(path) is not null)
                    return (idx, path);
            }
            catch
            {
            }
        }
        return null;
    }

    private SlideshowLoadedTheme? LoadFirstValidSlideshowTheme(SlideshowLoadRequest req)
    {
        foreach (var (idx, path) in req.Candidates)
        {
            DisplayTheme? nextTheme;
            try
            {
                nextTheme = UnifiedThemeLoader.Load(path);
            }
            catch
            {
                nextTheme = null;
            }

            if (nextTheme is null)
                continue;

            var renderer = new SkiaThemeRenderer(
                nextTheme,
                req.NativeWidth,
                req.NativeHeight,
                _targetFps,
                req.Brightness,
                req.Rotation,
                _customCacheDir,
                req.HardwareOffset,
                req.ScaleMode);
            return new SlideshowLoadedTheme(idx, path, nextTheme, renderer);
        }

        return null;
    }

    private static void UpdateSlideshowSelectionMetadataLocked(ScreenSession session, int fallbackIndex, string path, long nowMs)
    {
        var list = session.Profile.SlideshowThemes;
        int actualIdx = list is { Count: > 0 }
            ? list.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
            : -1;
        session.SlideshowIndex = actualIdx >= 0
            ? actualIdx
            : (list is { Count: > 0 } ? Math.Clamp(fallbackIndex, 0, list.Count - 1) : 0);
        session.LastSlideshowSwitchMs = nowMs;
        session.Profile.ThemePath = path;
    }

    private bool TryCommitSlideshowRendererLocked(
        ScreenSession session,
        SlideshowLoadedTheme loaded,
        long expectedGeneration,
        long nowMs)
    {
        if (session.IsDisposed || session.ThemeGeneration != expectedGeneration || session.ActiveOverrideThemePath is not null)
        {
            loaded.Renderer.Dispose();
            return false;
        }

        int currentHwOffset = ResolveHardwareOffset(session.Device, session.Profile);
        int currentBrightness = session.LastAppliedBrightness >= 0
            ? session.LastAppliedBrightness
            : session.Profile.Brightness;

        SkiaThemeRenderer targetRenderer = loaded.Renderer;
        if (targetRenderer.HardwareRotationOffset != currentHwOffset ||
            session.Profile.ScaleMode != targetRenderer.ScaleMode ||
            (session.Profile.Rotation >= 0 && (session.Profile.Rotation & 3) != targetRenderer.EffectiveRotation))
        {
            targetRenderer = new SkiaThemeRenderer(
                loaded.Theme,
                session.Device.NativeWidth,
                session.Device.NativeHeight,
                _targetFps,
                currentBrightness,
                session.Profile.Rotation,
                _customCacheDir,
                currentHwOffset,
                session.Profile.ScaleMode);
            loaded.Renderer.Dispose();
        }
        else if (targetRenderer.Brightness != currentBrightness)
        {
            targetRenderer.Brightness = currentBrightness;
        }

        UpdateSlideshowSelectionMetadataLocked(session, loaded.Index, loaded.Path, nowMs);
        session.Renderer?.Dispose();
        session.Theme = loaded.Theme;
        session.Renderer = targetRenderer;
        session.BlackSent = false;
        session.LastSendMs = 0;
        return true;
    }

    private void RunAsyncSlideshowSwitch(ScreenSession session, SlideshowLoadRequest req, CancellationToken ct)
    {
        bool committed = false;
        SlideshowLoadedTheme? loaded = null;
        try
        {
            if (!ct.IsCancellationRequested)
                loaded = LoadFirstValidSlideshowTheme(req);

            lock (session.SyncRoot)
            {
                if (!ct.IsCancellationRequested && loaded is not null)
                {
                    committed = TryCommitSlideshowRendererLocked(session, loaded, req.Generation, _clock.ElapsedMilliseconds);
                    loaded = null;
                }
                else if (!session.IsDisposed)
                {
                    session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
                }
            }
        }
        finally
        {
            loaded?.Renderer.Dispose();
            lock (session.SyncRoot)
            {
                session.SlideshowLoadInFlight = false;
            }
        }

        if (committed)
        {
            try { SaveConfig(); } catch { }
            StateChanged?.Invoke();
        }
    }

    internal int GetSlideshowIndexForTesting(string serialNumber)
    {
        var session = FindSession(serialNumber) ?? throw new InvalidOperationException($"Session not found: {serialNumber}");
        lock (session.SyncRoot) return session.SlideshowIndex;
    }

    internal string? GetNormalThemePathForTesting(string serialNumber)
    {
        var session = FindSession(serialNumber) ?? throw new InvalidOperationException($"Session not found: {serialNumber}");
        lock (session.SyncRoot) return session.NormalThemePath;
    }

    internal void SetActiveOverrideForTesting(string serialNumber, string overrideThemePath)
    {
        var session = FindSession(serialNumber) ?? throw new InvalidOperationException($"Session not found: {serialNumber}");
        var ovTheme = UnifiedThemeLoader.Load(overrideThemePath) ?? throw new InvalidOperationException($"Override theme failed to load: {overrideThemePath}");
        lock (session.SyncRoot)
        {
            session.NormalThemePath ??= session.Profile.ThemePath;
            session.Renderer?.Dispose();
            session.Theme = ovTheme;
            session.Renderer = new SkiaThemeRenderer(
                ovTheme,
                session.Device.NativeWidth,
                session.Device.NativeHeight,
                _targetFps,
                session.Profile.Brightness,
                session.Profile.Rotation,
                _customCacheDir,
                ResolveHardwareOffset(session.Device, session.Profile),
                session.Profile.ScaleMode);
            session.ActiveOverrideThemePath = overrideThemePath;
            session.LastSendMs = 0;
        }
    }

    internal void ClearActiveOverrideForTesting(string serialNumber)
    {
        var session = FindSession(serialNumber) ?? throw new InvalidOperationException($"Session not found: {serialNumber}");
        string restorePath;
        string? schemeJsonPath;
        int w, h;
        lock (session.SyncRoot)
        {
            restorePath = session.NormalThemePath ?? session.Profile.ThemePath;
            schemeJsonPath = session.Profile.SchemeJsonPath;
            w = session.Device.NativeWidth;
            h = session.Device.NativeHeight;
        }

        var normTheme = !string.IsNullOrWhiteSpace(restorePath) && File.Exists(restorePath)
            ? UnifiedThemeLoader.Load(restorePath, schemeJsonPath)
            : UnifiedThemeLoader.CreateBuiltInDefaultTheme(w, h);

        lock (session.SyncRoot)
        {
            session.Renderer?.Dispose();
            session.Theme = normTheme;
            session.Renderer = new SkiaThemeRenderer(
                normTheme,
                session.Device.NativeWidth,
                session.Device.NativeHeight,
                _targetFps,
                session.Profile.Brightness,
                session.Profile.Rotation,
                _customCacheDir,
                ResolveHardwareOffset(session.Device, session.Profile),
                session.Profile.ScaleMode);
            session.ActiveOverrideThemePath = null;
            session.NormalThemePath = null;
            session.LastSendMs = 0;
        }
    }

    internal void ForceSlideshowDueForTesting(string serialNumber)
    {
        var session = FindSession(serialNumber) ?? throw new InvalidOperationException($"Session not found: {serialNumber}");
        lock (session.SyncRoot)
        {
            session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds - 600_000;
        }
    }

    public byte[]? CapturePreviewPng(string serialNumber, int maxHeight = 240)
    {
        var session = FindSession(serialNumber);
        if (session is null) return null;

        lock (session.SyncRoot)
        {
            return session.Renderer?.CopyPreviewPngBytes(maxHeight);
        }
    }

    public static int ClearAnimCache(string? customCacheDir = null)
    {
        string dir = customCacheDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FoxuMarsDisplay", "cache", "anim");
        if (!Directory.Exists(dir)) return 0;

        int deleted = 0;
        foreach (var f in Directory.EnumerateFiles(dir, "*.sdac"))
        {
            try { File.Delete(f); deleted++; } catch { }
        }
        return deleted;
    }

    private ScreenSession? FindSession(string serialNumber)
    {
        string norm = FoxuDisplayConfigStore.NormalizeSn(serialNumber);
        return _sessions.Values.FirstOrDefault(s =>
            FoxuDisplayConfigStore.NormalizeSn(s.Device.SerialNumber) == norm ||
            s.Device.SerialNumber.Equals(serialNumber, StringComparison.OrdinalIgnoreCase));
    }

    private static int ResolveHardwareOffset(DisplayDeviceInfo device, ScreenProfile profile) =>
        (((profile.HardwareRotationOffset ?? device.HardwareRotationOffset) % 4) + 4) % 4;

    private void OnDeviceAttached(DisplayDeviceInfo device)
    {
        if (!_dryRun)
            _backend.SetResolution(device.Handle, device.NativeWidth, device.NativeHeight, device.RefreshHz);

        var profile = FoxuDisplayConfigStore.GetOrCreateProfile(Config, device.SerialNumber);
        int hwOffset = ResolveHardwareOffset(device, profile);
        bool configMigrated = false;
        if (profile.CalibrationVersion < 1)
        {
            if (hwOffset != 0 && profile.Rotation >= 0)
                profile.Rotation = (((profile.Rotation - hwOffset) % 4) + 4) % 4;
            profile.CalibrationVersion = 1;
            configMigrated = true;
        }

        var session = new ScreenSession(device, profile);
        session.LastSlideshowSwitchMs = _clock.ElapsedMilliseconds;
        if (profile.SlideshowThemes is { Count: > 0 } slideThemes && !string.IsNullOrWhiteSpace(profile.ThemePath))
        {
            int foundIdx = slideThemes.FindIndex(p => string.Equals(p, profile.ThemePath, StringComparison.OrdinalIgnoreCase));
            if (foundIdx >= 0)
                session.SlideshowIndex = foundIdx;
        }

        DisplayTheme? theme = null;
        if (!string.IsNullOrWhiteSpace(profile.ThemePath))
        {
            try
            {
                theme = UnifiedThemeLoader.Load(profile.ThemePath, profile.SchemeJsonPath);
            }
            catch
            {
                theme = null;
            }
        }

        theme ??= UnifiedThemeLoader.CreateBuiltInDefaultTheme(device.NativeWidth, device.NativeHeight);

        session.Theme = theme;
        session.Renderer = new SkiaThemeRenderer(
            theme,
            device.NativeWidth,
            device.NativeHeight,
            _targetFps,
            profile.Brightness,
            profile.Rotation,
            _customCacheDir,
            hwOffset,
            profile.ScaleMode);

        _sessions[device.Handle] = session;
        if (configMigrated)
        {
            try { SaveConfig(); } catch { }
        }
        StateChanged?.Invoke();
    }

    private void OnDeviceDetached(uint handle)
    {
        if (_sessions.TryRemove(handle, out var session))
        {
            session.Dispose();
            StateChanged?.Invoke();
        }
    }

    private async Task RenderLoopAsync(CancellationToken ct)
    {
        long lastFullscreenCheckMs = 0;
        long lastScheduleCheckMs = -30_000;

        while (!ct.IsCancellationRequested)
        {
            long tickStart = _clock.ElapsedMilliseconds;

            if (tickStart - lastScheduleCheckMs >= 30_000)
            {
                lastScheduleCheckMs = tickStart;
                ApplyNightBrightnessScheduleNow();
            }

            if ((Config.PauseOnFullscreen || _sessions.Values.Any(s => s.Profile.AutoSwitchOnGame)) &&
                tickStart - lastFullscreenCheckMs >= 1000)
            {
                lastFullscreenCheckMs = tickStart;
                _lastForegroundProcess = IdleDetector.GetForegroundProcessName();
                bool isBrowserOrShell = GameProfileMatcher.IsExcludedBrowserOrShell(_lastForegroundProcess);
                bool d3dFull = FullscreenDetector.IsFullscreenGameActive();
                _isFullscreenGameActive = d3dFull && !isBrowserOrShell;
                _isFullscreenPaused = Config.PauseOnFullscreen && _isFullscreenGameActive;
            }
            else if (!Config.PauseOnFullscreen && !_sessions.Values.Any(s => s.Profile.AutoSwitchOnGame))
            {
                _isFullscreenPaused = false;
                _isFullscreenGameActive = false;
            }

            var snapshot = _sensors.Current;

            foreach (var session in _sessions.Values)
            {
                if (ct.IsCancellationRequested) break;
                ProcessScreenTick(session, snapshot, tickStart);
            }

            int frameBudgetMs = Math.Max(16, 1000 / Math.Max(1, _targetFps));
            long elapsed = _clock.ElapsedMilliseconds - tickStart;
            int delayMs = Math.Max(8, frameBudgetMs - (int)elapsed);

            try { await Task.Delay(delayMs, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    public static IReadOnlyList<UsbDisplayPnpStatus> GetConnectedUsbDiagnostics() =>
        UsbRecoveryHelper.EnumerateDisplayDevices();

    public UsbDiagnosticReport CollectUsbDiagnosticReport() =>
        UsbDiagnosticReporter.Collect(GetStatuses(), AppVersionInfo.Current);

    private void ProcessScreenTick(ScreenSession session, SensorSnapshot snapshot, long nowMs)
    {
        SlideshowLoadRequest? pendingSlideshowReq = null;
        lock (session.SyncRoot)
        {
            var renderer = session.Renderer;
            if (renderer is null) return;

            // Handle auto-game (per-game rule + browser exclusion) / idle screensaver override
            string? desiredOverride = GameProfileMatcher.ResolveGameThemeOverride(
                session.Profile,
                _isFullscreenGameActive,
                _lastForegroundProcess);
            if (desiredOverride is null && session.Profile.IdleTimeoutSec > 0 &&
                !string.IsNullOrWhiteSpace(session.Profile.IdleScreensaverThemePath) &&
                File.Exists(session.Profile.IdleScreensaverThemePath) &&
                IdleDetector.GetIdleTime().TotalSeconds >= session.Profile.IdleTimeoutSec)
            {
                desiredOverride = session.Profile.IdleScreensaverThemePath;
            }

            if (!string.Equals(desiredOverride, session.ActiveOverrideThemePath, StringComparison.OrdinalIgnoreCase))
            {
                if (desiredOverride != null)
                {
                    session.NormalThemePath ??= session.Profile.ThemePath;
                    var ovTheme = UnifiedThemeLoader.Load(desiredOverride);
                    if (ovTheme != null)
                    {
                        renderer.Dispose();
                        session.Theme = ovTheme;
                        renderer = new SkiaThemeRenderer(
                            ovTheme,
                            session.Device.NativeWidth,
                            session.Device.NativeHeight,
                            _targetFps,
                            session.Profile.Brightness,
                            session.Profile.Rotation,
                            _customCacheDir,
                            ResolveHardwareOffset(session.Device, session.Profile),
                            session.Profile.ScaleMode);
                        session.Renderer = renderer;
                        session.ActiveOverrideThemePath = desiredOverride;
                        session.LastSendMs = 0;
                    }
                }
                else
                {
                    string restorePath = session.NormalThemePath ?? session.Profile.ThemePath;
                    var normTheme = !string.IsNullOrWhiteSpace(restorePath) && File.Exists(restorePath)
                        ? UnifiedThemeLoader.Load(restorePath, session.Profile.SchemeJsonPath)
                        : UnifiedThemeLoader.CreateBuiltInDefaultTheme(session.Device.NativeWidth, session.Device.NativeHeight);
                    renderer.Dispose();
                    session.Theme = normTheme;
                    renderer = new SkiaThemeRenderer(
                        normTheme,
                        session.Device.NativeWidth,
                        session.Device.NativeHeight,
                        _targetFps,
                        session.Profile.Brightness,
                        session.Profile.Rotation,
                        _customCacheDir,
                        ResolveHardwareOffset(session.Device, session.Profile),
                        session.Profile.ScaleMode);
                    session.Renderer = renderer;
                    session.ActiveOverrideThemePath = null;
                    session.NormalThemePath = null;
                    session.LastSendMs = 0;
                }
            }

            if (!session.Profile.IsEnabled)
            {
                bool dueKeepAlive = !session.BlackSent || (nowMs - session.LastSendMs >= KeepAliveIntervalMs);
                if (dueKeepAlive)
                {
                    if (!session.BlackSent)
                    {
                        renderer.RenderBlackFrame();
                        session.BlackSent = true;
                    }
                    SendFrame(session, renderer, nowMs, isKeepAlive: session.FramesSent > 0);
                }
                else
                {
                    Interlocked.Increment(ref session.FramesSkipped);
                }
                return;
            }

            // Schedule slideshow load outside SyncRoot so slow theme I/O never blocks keep-alives or UI
            if (!session.SlideshowLoadInFlight &&
                session.Profile.SlideshowEnabled &&
                session.ActiveOverrideThemePath is null &&
                session.Profile.SlideshowThemes is { Count: > 1 })
            {
                long intervalMs = Math.Max(5, session.Profile.SlideshowIntervalSec) * 1000L;
                if (nowMs - session.LastSlideshowSwitchMs >= intervalMs)
                {
                    pendingSlideshowReq = BuildSlideshowLoadRequestLocked(session);
                    if (pendingSlideshowReq is not null)
                        session.SlideshowLoadInFlight = true;
                }
            }

            bool dirty = !_isFullscreenPaused && renderer.RenderIfDirty(snapshot, nowMs);

            if (dirty)
            {
                SendFrame(session, renderer, nowMs, isKeepAlive: false);
            }
            else if (nowMs - session.LastSendMs >= KeepAliveIntervalMs)
            {
                // Keep-alive resend of already-rendered OutputBitmap prevents MS9132
                // hardware OSD watchdog (2500ms) from rebooting static/paused panels.
                SendFrame(session, renderer, nowMs, isKeepAlive: true);
            }
            else
            {
                Interlocked.Increment(ref session.FramesSkipped);
            }
        }

        if (pendingSlideshowReq is not null)
        {
            var token = _cts?.Token ?? CancellationToken.None;
            _ = Task.Run(() => RunAsyncSlideshowSwitch(session, pendingSlideshowReq, token));
        }
    }

    private void SendFrame(ScreenSession session, SkiaThemeRenderer renderer, long nowMs, bool isKeepAlive)
    {
        if (_dryRun)
        {
            session.LastSendMs = nowMs;
            Interlocked.Increment(ref session.FramesSent);
            if (isKeepAlive) Interlocked.Increment(ref session.KeepAlivesSent);
            return;
        }

        int rc = _backend.SendBgraFrame(session.Device.Handle, renderer.OutputBitmap);
        if (rc == 0)
        {
            session.LastSendMs = nowMs;
            Interlocked.Increment(ref session.FramesSent);
            if (isKeepAlive) Interlocked.Increment(ref session.KeepAlivesSent);
        }
        else if (rc == BufferBusyReturnCode)
        {
            Interlocked.Increment(ref session.BusyDrops);
        }
        else
        {
            Interlocked.Increment(ref session.SendErrors);
        }
    }

    private IpcResponse HandleIpcRequest(IpcRequest req)
    {
        try
        {
            return req.Command.ToLowerInvariant() switch
            {
                "ping" => new IpcResponse(true, "pong"),
                "show_window" => RunAndOk(() => ShowWindowRequested?.Invoke(), "Window shown"),
                "get_status" => new IpcResponse(true, null, GetStatuses()),
                "apply_theme" => (!string.IsNullOrWhiteSpace(req.SerialNumber) && !string.IsNullOrWhiteSpace(req.ThemePath))
                    ? (ApplyTheme(req.SerialNumber, req.ThemePath, req.SchemeJsonPath)
                        ? new IpcResponse(true, "Theme applied")
                        : new IpcResponse(false, "Failed to apply theme or screen not found"))
                    : new IpcResponse(false, "Missing serialNumber or themePath"),
                "set_brightness" => (!string.IsNullOrWhiteSpace(req.SerialNumber) && req.Value.HasValue)
                    ? new IpcResponse(SetBrightness(req.SerialNumber, req.Value.Value))
                    : new IpcResponse(false, "Missing serialNumber or value"),
                "set_rotation" => (!string.IsNullOrWhiteSpace(req.SerialNumber) && req.Value.HasValue)
                    ? new IpcResponse(SetRotation(req.SerialNumber, req.Value.Value))
                    : new IpcResponse(false, "Missing serialNumber or value"),
                "set_enabled" => (!string.IsNullOrWhiteSpace(req.SerialNumber) && req.Flag.HasValue)
                    ? new IpcResponse(SetScreenEnabled(req.SerialNumber, req.Flag.Value))
                    : new IpcResponse(false, "Missing serialNumber or flag"),
                "set_fps" => req.Value.HasValue
                    ? RunAndOk(() => SetTargetFps(req.Value.Value))
                    : new IpcResponse(false, "Missing value"),
                _ => new IpcResponse(false, $"Unknown command: {req.Command}")
            };
        }
        catch (Exception ex)
        {
            return new IpcResponse(false, ex.Message);
        }
    }

    private static IpcResponse RunAndOk(Action action, string? message = null)
    {
        action();
        return new IpcResponse(true, message);
    }

    public void Dispose()
    {
        Stop();
    }
}
