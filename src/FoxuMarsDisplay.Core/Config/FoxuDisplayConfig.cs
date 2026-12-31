using System.Text.Json;
using FoxuMarsDisplay.Core.Themes;

namespace FoxuMarsDisplay.Core.Config;

public sealed class FoxuDisplayConfig
{
    public int TargetFps { get; set; } = 12;
    public bool PauseOnFullscreen { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoStartWithWindows { get; set; } = false;
    public bool AutoCheckUpdates { get; set; } = true;
    public string SkippedUpdateVersion { get; set; } = string.Empty;
    public DateTime? UpdateSnoozeUntilUtc { get; set; }
    public DateTime? LastUpdateCheckUtc { get; set; }
    public int NativeLogLevel { get; set; } = 0;
    public string Language { get; set; } = "auto";
    public int LyricsOffsetMs { get; set; } = 0;
    public bool NightBrightnessEnabled { get; set; } = false;
    public int NightStartHour { get; set; } = 22;
    public int NightEndHour { get; set; } = 7;
    public int NightBrightnessPct { get; set; } = 30;
    public bool HttpRemoteEnabled { get; set; } = false;
    public int HttpRemotePort { get; set; } = 47821;
    public string HttpRemoteToken { get; set; } = string.Empty;
    public bool WirelessPanelEnabled { get; set; } = false;
    public int WirelessPanelPort { get; set; } = 47822;
    public string WirelessPanelToken { get; set; } = string.Empty;
    public int WirelessPanelWidth { get; set; } = 480;
    public int WirelessPanelHeight { get; set; } = 800;
    public int WirelessPanelFps { get; set; } = 12;
    public string WirelessPanelThemePath { get; set; } = string.Empty;
    public bool HomeAssistantMqttEnabled { get; set; } = false;
    public string MqttHost { get; set; } = string.Empty;
    public int MqttPort { get; set; } = 1883;
    public bool MqttUseTls { get; set; } = false;
    public string MqttUsername { get; set; } = string.Empty;
    public string MqttPassword { get; set; } = string.Empty;
    public string MqttTopicPrefix { get; set; } = string.Empty;
    public bool MqttDiscoveryEnabled { get; set; } = true;
    public string MqttDiscoveryPrefix { get; set; } = "homeassistant";
    public int MqttPublishIntervalSec { get; set; } = 10;
    public string WeatherCity { get; set; } = string.Empty;
    public double? WeatherLatitude { get; set; }
    public double? WeatherLongitude { get; set; }
    public List<string> ExtraThemeFolders { get; set; } = [];
    public List<ScreenProfile> Screens { get; set; } = [];
}

public sealed class GameThemeRule
{
    public string ProcessName { get; set; } = string.Empty;
    public string ThemePath { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class ScreenProfile
{
    public string SerialNumber { get; set; } = string.Empty;
    public string ThemePath { get; set; } = string.Empty;
    public string? SchemeJsonPath { get; set; }
    public int Brightness { get; set; } = 100;
    public int Rotation { get; set; } = -1;
    public ThemeScaleMode ScaleMode { get; set; } = ThemeScaleMode.Auto;
    public int? HardwareRotationOffset { get; set; }
    public int CalibrationVersion { get; set; } = 0;
    public bool IsEnabled { get; set; } = true;
    public bool SlideshowEnabled { get; set; } = false;
    public int SlideshowIntervalSec { get; set; } = 300;
    public bool SlideshowShuffle { get; set; } = false;
    public List<string> SlideshowThemes { get; set; } = [];
    public bool AutoSwitchOnGame { get; set; } = false;
    public string? GameModeThemePath { get; set; }
    public List<string> GameProcessNames { get; set; } = [];
    public List<GameThemeRule> GameThemeRules { get; set; } = [];
    public int IdleTimeoutSec { get; set; } = 0;
    public string? IdleScreensaverThemePath { get; set; }
}

public sealed class FoxuDisplayConfigStore
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string ConfigPath { get; }

    public FoxuDisplayConfigStore(string? customConfigPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customConfigPath))
        {
            ConfigPath = customConfigPath;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            ConfigPath = Path.Combine(localAppData, "FoxuMarsDisplay", "config.json");
        }
    }

    public FoxuDisplayConfig LoadOrImportSoeyi(SoeyiConfigReader? soeyiReader = null)
    {
        if (File.Exists(ConfigPath))
        {
            try
            {
                var cfg = JsonSerializer.Deserialize<FoxuDisplayConfig>(File.ReadAllText(ConfigPath), JsonOpts);
                if (cfg != null)
                {
                    cfg.Screens ??= [];
                    cfg.ExtraThemeFolders ??= [];
                    foreach (var s in cfg.Screens)
                    {
                        s.GameThemeRules ??= [];
                        s.GameProcessNames ??= [];
                        s.SlideshowThemes ??= [];
                    }
                    return cfg;
                }
            }
            catch { }
        }

        var imported = new FoxuDisplayConfig();
        var reader = soeyiReader ?? new SoeyiConfigReader();
        foreach (var s in reader.ReadDeviceSettings())
        {
            var (themePath, schemeJson) = reader.ResolveSkinPaths(s.SerialNumber, s.SkinName);
            imported.Screens.Add(new ScreenProfile
            {
                SerialNumber = s.SerialNumber,
                ThemePath = themePath ?? string.Empty,
                SchemeJsonPath = schemeJson,
                Brightness = Math.Clamp(s.Brightness, 0, 100),
                IsEnabled = s.IsDisplay
            });
        }

        return imported;
    }

    private readonly object _saveLock = new();

    public void Save(FoxuDisplayConfig config)
    {
        lock (_saveLock)
        {
            var dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var tmp = $"{ConfigPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(config, JsonOpts));
                File.Move(tmp, ConfigPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }
    }

    public static ScreenProfile? FindProfile(FoxuDisplayConfig config, string serialNumber)
    {
        var norm = NormalizeSn(serialNumber);
        return config.Screens.FirstOrDefault(s => NormalizeSn(s.SerialNumber) == norm);
    }

    public static ScreenProfile GetOrCreateProfile(FoxuDisplayConfig config, string serialNumber)
    {
        var existing = FindProfile(config, serialNumber);
        if (existing != null) return existing;

        var created = new ScreenProfile { SerialNumber = serialNumber };
        config.Screens.Add(created);
        return created;
    }

    public static string NormalizeSn(string sn) =>
        (sn ?? string.Empty).Replace('*', '_').Trim().ToUpperInvariant();
}
