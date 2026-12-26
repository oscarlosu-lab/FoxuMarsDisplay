using FoxuMarsDisplay.Core.Config;

namespace FoxuMarsDisplay.Core.Host;

/// <summary>
/// Resolves per-game theme overrides while excluding web browsers and Windows shell
/// processes so fullscreen video playback does not accidentally trigger Game Mode.
/// </summary>
public static class GameProfileMatcher
{
    private static readonly HashSet<string> ExcludedBrowsersAndShell = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome",
        "msedge",
        "firefox",
        "brave",
        "opera",
        "opera_gx",
        "vivaldi",
        "arc",
        "waterfox",
        "librewolf",
        "floorp",
        "zen",
        "thorium",
        "maxthon",
        "palemoon",
        "duckduckgo",
        "iexplore",
        "qqbrowser",
        "360se",
        "360chrome",
        "sogouexplorer",
        "chromium",
        "safari",
        "explorer",
        "searchhost",
        "shellexperiencehost",
        "startmenuexperiencehost",
        "dwm",
        "lockapp",
        "applicationframehost",
        "foxumarsdisplay"
    };

    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return Path.GetFileNameWithoutExtension(trimmed).Trim();

        return trimmed;
    }

    public static bool IsExcludedBrowserOrShell(string? processName)
    {
        string norm = NormalizeProcessName(processName);
        return !string.IsNullOrEmpty(norm) && ExcludedBrowsersAndShell.Contains(norm);
    }

    public static string? ResolveGameThemeOverride(
        ScreenProfile profile,
        bool isFullscreenD3D,
        string? foregroundProcessName,
        Func<string, bool>? fileExists = null)
    {
        if (!profile.AutoSwitchOnGame)
            return null;

        var exists = fileExists ?? File.Exists;
        string fg = NormalizeProcessName(foregroundProcessName);

        if (!string.IsNullOrEmpty(fg) && profile.GameThemeRules is { Count: > 0 })
        {
            foreach (var rule in profile.GameThemeRules)
            {
                if (!rule.Enabled || string.IsNullOrWhiteSpace(rule.ThemePath))
                    continue;

                if (NormalizeProcessName(rule.ProcessName).Equals(fg, StringComparison.OrdinalIgnoreCase) &&
                    exists(rule.ThemePath))
                {
                    return rule.ThemePath;
                }
            }
        }

        if (IsExcludedBrowserOrShell(fg))
            return null;

        bool genericActive = isFullscreenD3D ||
                             (!string.IsNullOrEmpty(fg) &&
                              profile.GameProcessNames is { Count: > 0 } &&
                              profile.GameProcessNames.Any(g => NormalizeProcessName(g).Equals(fg, StringComparison.OrdinalIgnoreCase)));

        if (genericActive &&
            !string.IsNullOrWhiteSpace(profile.GameModeThemePath) &&
            exists(profile.GameModeThemePath))
        {
            return profile.GameModeThemePath;
        }

        return null;
    }
}
