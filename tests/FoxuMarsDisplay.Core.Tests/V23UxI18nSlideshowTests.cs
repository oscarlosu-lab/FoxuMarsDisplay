using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FoxuMarsDisplay.Core;
using FoxuMarsDisplay.Core.Backends;
using FoxuMarsDisplay.Core.Config;
using FoxuMarsDisplay.Core.Host;
using FoxuMarsDisplay.Core.Localization;
using FoxuMarsDisplay.Core.Sensors;
using FoxuMarsDisplay.Core.Themes;
using SkiaSharp;
using Xunit;

namespace FoxuMarsDisplay.Core.Tests;

public sealed class V23UxI18nSlideshowTests
{
    private static readonly string[] ExpectedLanguages =
    [
        "en", "es", "zh-CN", "ja", "ko", "de", "fr", "pt", "hi", "ar", "ru", "it", "id", "tr", "pl"
    ];

    private static readonly Regex PlaceholderRegex = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);

    [Fact]
    public void LanguageCatalog_ContainsAll15MandatoryLanguages_WithArabicRtlOnly()
    {
        var codes = LanguageCatalog.SupportedLanguages.Select(l => l.Code).ToList();
        Assert.Equal(15, codes.Count);
        foreach (var expected in ExpectedLanguages)
            Assert.Contains(expected, codes);

        foreach (var opt in LanguageCatalog.SupportedLanguages)
        {
            Assert.False(string.IsNullOrWhiteSpace(opt.NativeName));
            Assert.False(string.IsNullOrWhiteSpace(opt.ShortBadge));
            Assert.Equal(opt.Code == "ar", LanguageCatalog.IsRightToLeft(opt.Code));
            Assert.Equal(opt.Code == "ar", opt.IsRtl);
        }
    }

    [Theory]
    [InlineData("auto", "zh-Hans", "zh-CN")]
    [InlineData("auto", "zh-SG", "zh-CN")]
    [InlineData("auto", "zh-CN", "zh-CN")]
    [InlineData("auto", "zh-TW", "zh-CN")]
    [InlineData("auto", "es-ES", "es")]
    [InlineData("auto", "es-MX", "es")]
    [InlineData("auto", "pt-BR", "pt")]
    [InlineData("auto", "ar-SA", "ar")]
    [InlineData("auto", "hi-IN", "hi")]
    [InlineData("auto", "ja-JP", "ja")]
    [InlineData("auto", "ko-KR", "ko")]
    [InlineData("auto", "ru-RU", "ru")]
    [InlineData("auto", "tr-TR", "tr")]
    [InlineData("auto", "pl-PL", "pl")]
    [InlineData("auto", "id-ID", "id")]
    [InlineData("auto", "it-IT", "it")]
    [InlineData("auto", "de-AT", "de")]
    [InlineData("auto", "fr-CA", "fr")]
    [InlineData("auto", "sv-SE", "en")]
    [InlineData("", "da-DK", "en")]
    [InlineData("ja", "es-ES", "ja")]
    [InlineData("zh_CN", "en-US", "zh-CN")]
    [InlineData("in-ID", "en-US", "id")]
    [InlineData("unknown-lang", "es-ES", "en")]
    public void LanguageCatalog_ResolvesAutoAndSubtags_WithEnglishFallback(string configured, string osCultureName, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(osCultureName);
        Assert.Equal(expected, LanguageCatalog.ResolveLanguageCode(configured, culture));
    }

    [Theory]
    [InlineData("es", "es-ES", "en")]
    [InlineData("en", "es-ES", "es")]
    [InlineData("ja", "es-ES", "en")]
    [InlineData("zh-CN", "zh-CN", "en")]
    [InlineData("en", "zh-CN", "zh-CN")]
    [InlineData("ar", "ar-SA", "en")]
    [InlineData("en", "ar-SA", "ar")]
    [InlineData("en", "en-US", "es")]
    [InlineData("es", "en-US", "en")]
    [InlineData("fr", "en-US", "en")]
    public void LanguageCatalog_QuickToggle_AlternatesEnglishAndSystem(string current, string osCultureName, string expectedTarget)
    {
        var culture = CultureInfo.GetCultureInfo(osCultureName);
        Assert.Equal(expectedTarget, LanguageCatalog.GetQuickToggleTarget(current, culture));

        string badge = LanguageCatalog.GetQuickToggleButtonText(current, culture);
        Assert.Contains("⇄", badge);
        Assert.Contains(LanguageCatalog.GetOption(current).ShortBadge, badge);
        Assert.Contains(LanguageCatalog.GetOption(expectedTarget).ShortBadge, badge);
    }

    [Fact]
    public void LocalizationDictionaries_All15Languages_FullParityPlaceholdersNoBomAndScripts()
    {
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string resDir = Path.Combine(repoRoot, "src", "FoxuMarsDisplay", "Resources");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        Dictionary<string, string>? baseline = null;

        foreach (var lang in ExpectedLanguages)
        {
            string path = Path.Combine(resDir, $"Strings.{lang}.xaml");
            Assert.True(File.Exists(path), $"Missing dictionary: {path}");

            byte[] raw = File.ReadAllBytes(path);
            bool hasBom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
            Assert.False(hasBom, $"Strings.{lang}.xaml must not contain UTF-8 BOM.");

            var doc = XDocument.Parse(Encoding.UTF8.GetString(raw));
            var entries = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var el in doc.Root!.Elements())
            {
                string? key = el.Attribute(x + "Key")?.Value;
                Assert.False(string.IsNullOrEmpty(key), $"Empty x:Key in Strings.{lang}.xaml");
                Assert.True(entries.TryAdd(key!, el.Value), $"Duplicate key '{key}' in Strings.{lang}.xaml");
                Assert.False(string.IsNullOrWhiteSpace(el.Value), $"Empty value for '{key}' in Strings.{lang}.xaml");
            }

            if (baseline is null)
            {
                baseline = entries;
            }
            else
            {
                var missing = baseline.Keys.Except(entries.Keys).ToList();
                var extra = entries.Keys.Except(baseline.Keys).ToList();
                Assert.True(missing.Count == 0 && extra.Count == 0,
                    $"Strings.{lang}.xaml key mismatch. Missing=[{string.Join(",", missing)}] Extra=[{string.Join(",", extra)}]");

                foreach (var (k, baseVal) in baseline)
                {
                    var expectedPh = PlaceholderRegex.Matches(baseVal).Select(m => m.Groups[1].Value).OrderBy(v => v).ToList();
                    var actualPh = PlaceholderRegex.Matches(entries[k]).Select(m => m.Groups[1].Value).OrderBy(v => v).ToList();
                    Assert.True(expectedPh.SequenceEqual(actualPh),
                        $"Placeholder mismatch in Strings.{lang}.xaml for '{k}': expected [{string.Join(",", expectedPh)}], got [{string.Join(",", actualPh)}]");
                }
            }

            string joined = string.Concat(entries.Values);
            switch (lang)
            {
                case "zh-CN":
                    Assert.Matches(@"[\u4e00-\u9fff]", joined);
                    break;
                case "ja":
                    Assert.Matches(@"[\u3040-\u30ff]", joined);
                    break;
                case "ko":
                    Assert.Matches(@"[\uac00-\ud7af]", joined);
                    break;
                case "hi":
                    Assert.Matches(@"[\u0900-\u097f]", joined);
                    break;
                case "ar":
                    Assert.Matches(@"[\u0600-\u06ff]", joined);
                    break;
                case "ru":
                    Assert.Matches(@"[\u0400-\u04ff]", joined);
                    break;
            }
        }
    }

    [Fact]
    public void SlideshowConfig_RoundTripsShuffleAndThemes_AndDefaultsLegacyFalse()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"foxu_slide_cfg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string cfgPath = Path.Combine(tempDir, "config.json");
            var store = new FoxuDisplayConfigStore(cfgPath);
            var cfg = new FoxuDisplayConfig();
            cfg.Screens.Add(new ScreenProfile
            {
                SerialNumber = "TEST_SN_1",
                SlideshowEnabled = true,
                SlideshowIntervalSec = 60,
                SlideshowShuffle = true,
                SlideshowThemes = [@"C:\Themes\A.smtheme", @"C:\Themes\B.smtheme"]
            });
            store.Save(cfg);

            var loaded = store.LoadOrImportSoeyi();
            var prof = Assert.Single(loaded.Screens);
            Assert.True(prof.SlideshowEnabled);
            Assert.Equal(60, prof.SlideshowIntervalSec);
            Assert.True(prof.SlideshowShuffle);
            Assert.Equal(2, prof.SlideshowThemes.Count);

            // Legacy JSON without SlideshowShuffle defaults cleanly to false
            File.WriteAllText(cfgPath, """{"Screens":[{"SerialNumber":"LEGACY_1","SlideshowEnabled":true,"SlideshowIntervalSec":120}]}""");
            var legacy = store.LoadOrImportSoeyi();
            Assert.False(legacy.Screens[0].SlideshowShuffle);
            Assert.Empty(legacy.Screens[0].SlideshowThemes);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DisplayHost_SlideshowManagementApis_AddMoveRemoveConfigureAndAdvance()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"foxu_slide_host_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new FoxuDisplayConfigStore(Path.Combine(tempDir, "config.json"));
            using var host = new DisplayHost(configStore: store);
            const string sn = "SN_SLIDE_01";

            // Interval clamps to >= 5 seconds
            Assert.True(host.ConfigureSlideshow(sn, enabled: true, intervalSec: 1, shuffle: false));
            var profile = FoxuDisplayConfigStore.FindProfile(host.Config, sn);
            Assert.NotNull(profile);
            Assert.Equal(5, profile!.SlideshowIntervalSec);
            Assert.True(profile.SlideshowEnabled);
            Assert.False(profile.SlideshowShuffle);

            // Add themes and reject duplicates (case-insensitive)
            Assert.True(host.AddSlideshowTheme(sn, "theme_a.smtheme"));
            Assert.False(host.AddSlideshowTheme(sn, "THEME_A.SMTHEME"));
            Assert.True(host.AddSlideshowTheme(sn, "theme_b.smtheme"));
            Assert.True(host.AddSlideshowTheme(sn, "theme_c.smtheme"));
            Assert.Equal(3, profile.SlideshowThemes.Count);

            // Move C up to index 0
            Assert.True(host.MoveSlideshowTheme(sn, 2, 0));
            Assert.Equal("theme_c.smtheme", profile.SlideshowThemes[0]);

            // Advance sequentially (detached config mode)
            profile.ThemePath = "theme_c.smtheme";
            Assert.True(host.AdvanceSlideshowNow(sn));
            Assert.Equal("theme_a.smtheme", profile.ThemePath);
            Assert.True(host.AdvanceSlideshowNow(sn));
            Assert.Equal("theme_b.smtheme", profile.ThemePath);

            // Advance with shuffle always selects a different theme
            Assert.True(host.ConfigureSlideshow(sn, enabled: true, intervalSec: 60, shuffle: true));
            for (int i = 0; i < 10; i++)
            {
                string prev = profile.ThemePath;
                Assert.True(host.AdvanceSlideshowNow(sn));
                Assert.NotEqual(prev, profile.ThemePath);
            }

            // Remove item
            Assert.True(host.RemoveSlideshowTheme(sn, 1));
            Assert.Equal(2, profile.SlideshowThemes.Count);
            Assert.False(host.RemoveSlideshowTheme(sn, 99));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AiPromptGenerator_ComputesAspectRatios_AndGeneratesAllThreeModes()
    {
        Assert.Equal("3:8", AiThemePromptGenerator.ComputeAspectRatio(360, 960));
        Assert.Equal("3:4", AiThemePromptGenerator.ComputeAspectRatio(240, 320));
        Assert.Equal("1:1", AiThemePromptGenerator.ComputeAspectRatio(480, 480));
        Assert.Equal("5:3", AiThemePromptGenerator.ComputeAspectRatio(800, 480));

        var baseOpts = new AiPromptOptions(
            "gothic obsidian citadel with molten runes",
            360, 960, "Dark Fantasy", "Crimson & Molten Gold",
            AiPromptMode.BackgroundArtUniversal, true, true,
            ["CPUTemp", "GPUTemp", "FPS"]);

        string art = AiThemePromptGenerator.GeneratePrompt(baseOpts);
        Assert.Contains("360x960", art);
        Assert.Contains("3:8", art);
        Assert.Contains("gothic obsidian citadel", art);
        Assert.Contains("No text", art);
        Assert.Contains("legible", art);

        string mj = AiThemePromptGenerator.GeneratePrompt(baseOpts with { Mode = AiPromptMode.BackgroundArtMidjourney });
        Assert.Contains("--ar 3:8", mj);
        Assert.Contains("--no text", mj);

        string jsonPrompt = AiThemePromptGenerator.GeneratePrompt(baseOpts with { Mode = AiPromptMode.CompleteFoxuJson });
        Assert.Contains("foxu-theme-v1", jsonPrompt);
        Assert.Contains("\"Width\": 360", jsonPrompt);
        Assert.Contains("\"Height\": 960", jsonPrompt);
        Assert.Contains("CPUTemp", jsonPrompt);
        Assert.Contains("GPUTemp", jsonPrompt);
        Assert.Contains("Do NOT add the theme name/title", jsonPrompt);
    }

    [Fact]
    public void AiPromptGenerator_ExtractsAndValidatesJsonFromMarkdownFences()
    {
        const string fenced = """
            Here is your layout:
            ```json
            {
              "Name": "CyberTest",
              "Width": 360,
              "Height": 960,
              "widgets": [
                { "type": "text", "x": 20, "y": 40, "fontSize": 24, "color": "#FFFF6419", "sensor": "CPUTemp" }
              ]
            }
            ```
            Enjoy!
            """;

        Assert.True(AiThemePromptGenerator.TryExtractFoxuThemeJson(fenced, out string clean, out string err), err);
        Assert.Contains("foxu-theme-v1", clean);
        Assert.Contains("CyberTest", clean);

        Assert.False(AiThemePromptGenerator.TryExtractFoxuThemeJson("no json here", out _, out _));
        Assert.False(AiThemePromptGenerator.TryExtractFoxuThemeJson("{\"Name\":\"MissingWidgets\"}", out _, out _));
    }

    [Fact]
    public void CommunityThemeShareHelper_BuildsZeroLeakMarkdownAndUrl_AndPackagesTheme()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"foxu_share_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var theme = new DisplayTheme
            {
                Name = "CrimsonForge",
                CanvasWidth = 360,
                CanvasHeight = 960
            };
            theme.TextWidgets.Add(new TextWidgetSpec
            {
                X = 24, Y = 36, FontSize = 26, SensorKey = "CPUTemp", Prefix = "CPU ", Unit = "°C",
                Color = SKColor.Parse("#FFFF6419")
            });

            string srcPkg = Path.Combine(tempDir, "CrimsonForge.smtheme");
            ThemeExporter.ExportToSmthemePackage(theme, srcPkg);

            string shareRoot = Path.Combine(tempDir, "out");
            var res = CommunityThemeShareHelper.PrepareSharePackage(
                srcPkg, shareRoot,
                authorHandle: "tester",
                category: "Gaming",
                description: "Built from C:\\Users\\secret\\my_notes.txt test");

            Assert.True(File.Exists(res.ThemePackagePath));
            Assert.NotNull(res.PreviewPngPath);
            Assert.True(File.Exists(res.PreviewPngPath!));

            byte[] pngHead = File.ReadAllBytes(res.PreviewPngPath!);
            Assert.True(pngHead.Length > 8 && pngHead[0] == 0x89 && pngHead[1] == 0x50 && pngHead[2] == 0x4E && pngHead[3] == 0x47);

            Assert.Contains("CrimsonForge", res.SubmissionMarkdown);
            Assert.Contains("360x960", res.SubmissionMarkdown);
            Assert.Contains("Gaming", res.SubmissionMarkdown);
            Assert.DoesNotContain(@"C:\Users\", res.SubmissionMarkdown);
            Assert.DoesNotContain(tempDir, res.SubmissionMarkdown);

            Assert.Contains("template=theme_submission.md", res.GitHubIssueUrl);
            Assert.True(res.GitHubIssueUrl.Length <= 3800);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FakeSlideshowBackend : IDisplayBackend
    {
        private readonly List<DisplayDeviceInfo> _devices = [];
        public event Action<DisplayDeviceInfo>? DeviceAttached;
        public event Action<uint>? DeviceDetached;
        public IReadOnlyList<DisplayDeviceInfo> Devices => _devices;

        public void AddFakeDevice(DisplayDeviceInfo dev)
        {
            _devices.Add(dev);
            DeviceAttached?.Invoke(dev);
        }

        public bool Start(int logLevel = 0) => true;
        public bool SetResolution(uint handle, int width, int height, int refresh = 60) => true;
        public int SendBgraFrame(uint handle, SKBitmap bgraBitmap) => 0;

        public void Stop()
        {
            foreach (var d in _devices.ToArray())
                DeviceDetached?.Invoke(d.Handle);
            _devices.Clear();
        }

        public void Dispose() => Stop();
    }

    [Fact]
    public void AppVersionParity_MatchesAllCsprojAndInstallerEngine()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        Assert.Equal("2.3.0", AppVersionInfo.Current);

        string[] csprojs =
        [
            Path.Combine(root, "src", "FoxuMarsDisplay.Core", "FoxuMarsDisplay.Core.csproj"),
            Path.Combine(root, "src", "FoxuMarsDisplay", "FoxuMarsDisplay.csproj"),
            Path.Combine(root, "src", "FoxuMarsDisplay.Launcher", "FoxuMarsDisplay.Launcher.csproj"),
            Path.Combine(root, "src", "FoxuMarsDisplay.Setup", "FoxuMarsDisplay.Setup.csproj")
        ];

        foreach (var path in csprojs)
        {
            var doc = XDocument.Load(path);
            string? ver = doc.Descendants("Version").FirstOrDefault()?.Value?.Trim();
            Assert.Equal(AppVersionInfo.Current, ver);
        }

        string installerText = File.ReadAllText(Path.Combine(root, "src", "FoxuMarsDisplay.Setup", "InstallerEngine.cs"));
        var m = Regex.Match(installerText, @"public\s+const\s+string\s+AppVersion\s*=\s*""([^""]+)""");
        Assert.True(m.Success, "InstallerEngine.AppVersion constant not found.");
        Assert.Equal(AppVersionInfo.Current, m.Groups[1].Value);
    }

    [Fact]
    public async Task DisplayHost_ConnectedSlideshow_SyncsIndexMovesRemovesAdvancesAndPreservesOverride()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"foxu_conn_slide_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string MakeTheme(string name)
            {
                var t = new DisplayTheme { Name = name, CanvasWidth = 240, CanvasHeight = 320 };
                t.TextWidgets.Add(new TextWidgetSpec { X = 12, Y = 12, FontSize = 18, SensorKey = "CPUTemp", Color = SKColors.White });
                string p = Path.Combine(tempDir, $"{name}.smtheme");
                ThemeExporter.ExportToSmthemePackage(t, p);
                return p;
            }

            string themeA = MakeTheme("ThemeA");
            string themeB = MakeTheme("ThemeB");
            string themeC = MakeTheme("ThemeC");
            string overrideTheme = MakeTheme("OverrideTheme");
            string missingTheme = Path.Combine(tempDir, "DoesNotExist.smtheme");

            const string sn = "SN_CONN_SLIDE";
            var cfg = new FoxuDisplayConfig { TargetFps = 12, PauseOnFullscreen = false };
            cfg.Screens.Add(new ScreenProfile
            {
                SerialNumber = sn,
                ThemePath = themeB,
                IsEnabled = true,
                SlideshowEnabled = false,
                SlideshowIntervalSec = 5,
                SlideshowShuffle = false,
                SlideshowThemes = [themeA, themeB, themeC]
            });

            var backend = new FakeSlideshowBackend();
            var store = new FoxuDisplayConfigStore(Path.Combine(tempDir, "config.json"));
            using var sensors = new LightweightSensorProvider();
            using var host = new DisplayHost(backend, sensors, store, cfg, customCacheDir: Path.Combine(tempDir, "cache"));
            host.Start(dryRun: true, enableIpc: false);
            backend.AddFakeDevice(new DisplayDeviceInfo(7, sn, 240, 320, 60));

            // Attaching syncs SlideshowIndex to Profile.ThemePath (ThemeB => index 1)
            Assert.Equal(1, host.GetSlideshowIndexForTesting(sn));

            // Move ThemeB from 1 -> 0 adjusts index
            Assert.True(host.MoveSlideshowTheme(sn, 1, 0));
            Assert.Equal(0, host.GetSlideshowIndexForTesting(sn));
            // Move back ThemeB from 0 -> 1
            Assert.True(host.MoveSlideshowTheme(sn, 0, 1));
            Assert.Equal(1, host.GetSlideshowIndexForTesting(sn));

            // Add missing theme between ThemeB and ThemeC, AdvanceSlideshowNow skips missing file
            var prof = FoxuDisplayConfigStore.FindProfile(host.Config, sn)!;
            Assert.True(host.AddSlideshowTheme(sn, missingTheme));
            Assert.True(host.MoveSlideshowTheme(sn, 3, 2)); // [A, B, missing, C]
            Assert.True(host.AdvanceSlideshowNow(sn));
            Assert.Equal("ThemeC", host.GetStatuses()[0].ThemeName);
            Assert.Equal(3, host.GetSlideshowIndexForTesting(sn));

            // Remove missing theme at index 2 adjusts index from 3 -> 2
            Assert.True(host.RemoveSlideshowTheme(sn, 2));
            Assert.Equal(2, host.GetSlideshowIndexForTesting(sn));

            // Activate override; AdvanceSlideshowNow must keep OverrideTheme active while updating NormalThemePath
            host.SetActiveOverrideForTesting(sn, overrideTheme);
            Assert.Equal("OverrideTheme", host.GetStatuses()[0].ThemeName);
            Assert.True(host.AdvanceSlideshowNow(sn));
            Assert.Equal("OverrideTheme", host.GetStatuses()[0].ThemeName);
            Assert.Equal(themeA, prof.ThemePath);
            Assert.Equal(themeA, host.GetNormalThemePathForTesting(sn));

            // Clearing override restores the NEW slideshow theme (ThemeA), not the old ThemeC
            host.ClearActiveOverrideForTesting(sn);
            Assert.Equal("ThemeA", host.GetStatuses()[0].ThemeName);

            // Async render-loop slideshow advance executes outside SyncRoot without blocking
            Assert.True(host.ConfigureSlideshow(sn, enabled: true, intervalSec: 5, shuffle: false));
            host.ForceSlideshowDueForTesting(sn);

            var deadline = DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow < deadline && host.GetStatuses()[0].ThemeName == "ThemeA")
                await Task.Delay(50);

            Assert.Equal("ThemeB", host.GetStatuses()[0].ThemeName);
            host.Stop();
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CommunityThemeShareHelper_ScrubsComplexPaths_ZipTextEntries_AndEmojiUrls()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"foxu_scrub_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string dirtyDesc =
                @"From C:\Users\John Doe\Desktop\secret.smtheme and C:/Users/alice/img.png and \\fileserver\private\share and %USERPROFILE%\secret\a and /home/dev/file";

            var meta = new ThemeShareMetadata(
                "LeakTest", "tester", "Gaming", dirtyDesc, 360, 960, "Vertical", false, 3, 1024);

            // Scrubbing via InspectTheme + FormatSubmissionMarkdown
            var inspected = CommunityThemeShareHelper.InspectTheme(
                CreateDirtySmtheme(tempDir, out string dirtyPkg),
                themeNameOverride: "LeakTest",
                authorHandle: "tester",
                category: "Gaming",
                description: dirtyDesc);

            string md = CommunityThemeShareHelper.FormatSubmissionMarkdown(inspected);
            Assert.DoesNotContain("John Doe", md);
            Assert.DoesNotContain("alice", md);
            Assert.DoesNotContain("fileserver", md);
            Assert.DoesNotContain("%USERPROFILE%", md);
            Assert.DoesNotContain("/home/dev", md);

            // PrepareSharePackage scrubs text entries inside .smtheme ZIP
            string shareRoot = Path.Combine(tempDir, "shared");
            var pkgResult = CommunityThemeShareHelper.PrepareSharePackage(dirtyPkg, shareRoot, "LeakTest", "tester", "Gaming", dirtyDesc);
            using (var zip = ZipFile.OpenRead(pkgResult.ThemePackagePath))
            {
                var entry = zip.GetEntry("Setting.txt");
                Assert.NotNull(entry);
                using var sr = new StreamReader(entry!.Open(), Encoding.UTF8);
                string settingTxt = sr.ReadToEnd();
                Assert.DoesNotContain("John Doe", settingTxt);
                Assert.DoesNotContain(@"C:\Users", settingTxt);
                Assert.Contains("[path]", settingTxt);
            }

            // BuildGitHubSubmissionUrl with 400-char title + emojis + Arabic/CJK never throws and stays <= 3800
            string hugeTitle = new string('A', 200) + string.Concat(Enumerable.Repeat("🔥🎨", 50));
            string hugeEmojiDesc = string.Concat(Enumerable.Repeat("🚀✨العربية日本語 ", 160));
            var extremeMeta = meta with { ThemeName = hugeTitle, Description = hugeEmojiDesc };
            string url = CommunityThemeShareHelper.BuildGitHubSubmissionUrl(extremeMeta);
            Assert.True(url.Length <= 3800, $"Expected URL <= 3800 chars, got {url.Length}");
            Assert.True(Uri.TryCreate(url, UriKind.Absolute, out _), "Generated GitHub issue URL is not a valid absolute URI.");
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static string CreateDirtySmtheme(string tempDir, out string pkgPath)
    {
        var theme = new DisplayTheme { Name = "LeakTest", CanvasWidth = 360, CanvasHeight = 960 };
        theme.TextWidgets.Add(new TextWidgetSpec { X = 10, Y = 10, FontSize = 18, SensorKey = "CPUTemp", Color = SKColors.White });
        pkgPath = Path.Combine(tempDir, "LeakTest.smtheme");
        ThemeExporter.ExportToSmthemePackage(theme, pkgPath);

        using (var zip = ZipFile.Open(pkgPath, ZipArchiveMode.Update))
        {
            var old = zip.GetEntry("Setting.txt");
            old?.Delete();
            var entry = zip.CreateEntry("Setting.txt");
            using var sw = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            sw.WriteLine("name:LeakTest");
            sw.WriteLine("width:360");
            sw.WriteLine("height:960");
            sw.WriteLine(@"bg.png:x@0,y@0,z@-1,src@C:\Users\John Doe\bg.png");
        }
        return pkgPath;
    }

    [Fact]
    public void AiPromptGenerator_HandlesTrailingCommasCommentsCaseInsensitiveWidgetsAndTrailingBraces()
    {
        const string messy = """
            Sure! Here is your theme:
            {
              // comment allowed
              "Name": "MessyTheme",
              "Width": 360,
              "Height": 960,
              "Widgets": [
                { "type": "text", "x": 16, "y": 24, "fontSize": 22, "color": "#FFFF6419", "sensor": "CPUTemp", },
              ],
            }
            Note: you can tweak {colors} later!
            """;

        Assert.True(AiThemePromptGenerator.TryExtractFoxuThemeJson(messy, out string clean, out string err), err);
        Assert.Contains("\"widgets\"", clean);
        Assert.DoesNotContain("\"Widgets\"", clean);
        Assert.Contains("\"format\": \"foxu-theme-v1\"", clean);
        Assert.Contains("MessyTheme", clean);

        // Oversized input (> 512 KB) is rejected
        string oversized = new string('x', AiThemePromptGenerator.MaxRawJsonChars + 10);
        Assert.False(AiThemePromptGenerator.TryExtractFoxuThemeJson(oversized, out _, out string sizeErr));
        Assert.Contains("512", sizeErr);

        // Prompt lists AudioFFT for consistency with DefaultSensors and UI checkbox
        var opts = new AiPromptOptions(
            "neon visualizer", 360, 960, "Cyberpunk / Sci-Fi", "Electric Cyan & Magenta",
            AiPromptMode.CompleteFoxuJson, true, true, ["CPUTemp", "AudioFFT"]);
        string prompt = AiThemePromptGenerator.GeneratePrompt(opts);
        Assert.Contains("AudioFFT", prompt);
    }
}
