using System.Globalization;

namespace FoxuMarsDisplay.Core.Localization;

public sealed record LanguageOption(string Code, string NativeName, string ShortBadge, bool IsRtl = false);

public static class LanguageCatalog
{
    public static readonly IReadOnlyList<LanguageOption> SupportedLanguages =
    [
        new("en", "English", "EN"),
        new("es", "Español", "ES"),
        new("zh-CN", "简体中文", "ZH"),
        new("ja", "日本語", "JA"),
        new("ko", "한국어", "KO"),
        new("de", "Deutsch", "DE"),
        new("fr", "Français", "FR"),
        new("pt", "Português", "PT"),
        new("hi", "हिन्दी", "HI"),
        new("ar", "العربية", "AR", IsRtl: true),
        new("ru", "Русский", "RU"),
        new("it", "Italiano", "IT"),
        new("id", "Bahasa Indonesia", "ID"),
        new("tr", "Türkçe", "TR"),
        new("pl", "Polski", "PL")
    ];

    private static readonly Dictionary<string, LanguageOption> ByNormalizedCode =
        SupportedLanguages.ToDictionary(l => l.Code.ToLowerInvariant(), l => l, StringComparer.Ordinal);

    public static string? NormalizeLanguageTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string tag = raw.Trim().Replace('_', '-').ToLowerInvariant();
        if (tag == "auto")
            return null;

        if (ByNormalizedCode.TryGetValue(tag, out var exact))
            return exact.Code;

        if (tag == "zh" || tag.StartsWith("zh-hans", StringComparison.Ordinal) ||
            tag.StartsWith("zh-hant", StringComparison.Ordinal) ||
            tag is "zh-sg" or "zh-chs" or "zh-tw" or "zh-hk" or "zh-mo")
        {
            return "zh-CN";
        }

        if (tag is "in" or "in-id" || tag.StartsWith("in-", StringComparison.Ordinal))
            return "id";

        int dash = tag.IndexOf('-');
        string primary = dash > 0 ? tag[..dash] : tag;

        if (primary == "zh")
            return "zh-CN";
        if (primary == "in")
            return "id";

        return ByNormalizedCode.TryGetValue(primary, out var byPrimary) ? byPrimary.Code : null;
    }

    public static string GetSystemLanguageCode(CultureInfo? osCulture = null)
    {
        var culture = osCulture ?? CultureInfo.CurrentUICulture;
        return NormalizeLanguageTag(culture.Name)
               ?? NormalizeLanguageTag(culture.TwoLetterISOLanguageName)
               ?? "en";
    }

    public static string ResolveLanguageCode(string? configured, CultureInfo? osCulture = null)
    {
        if (!string.IsNullOrWhiteSpace(configured) &&
            !configured.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return NormalizeLanguageTag(configured) ?? "en";
        }

        return GetSystemLanguageCode(osCulture);
    }

    public static bool IsRightToLeft(string? code)
    {
        string? norm = NormalizeLanguageTag(code);
        return norm is not null && ByNormalizedCode[norm.ToLowerInvariant()].IsRtl;
    }

    public static string GetQuickToggleTarget(string? currentCode, CultureInfo? osCulture = null)
    {
        string cur = NormalizeLanguageTag(currentCode) ?? "en";
        string sys = GetSystemLanguageCode(osCulture);

        if (!sys.Equals("en", StringComparison.OrdinalIgnoreCase))
            return cur.Equals("en", StringComparison.OrdinalIgnoreCase) ? sys : "en";

        return cur.Equals("en", StringComparison.OrdinalIgnoreCase) ? "es" : "en";
    }

    public static LanguageOption GetOption(string? code)
    {
        string? norm = NormalizeLanguageTag(code);
        if (norm is not null && ByNormalizedCode.TryGetValue(norm.ToLowerInvariant(), out var opt))
            return opt;
        return SupportedLanguages[0];
    }

    public static string GetQuickToggleButtonText(string? currentCode, CultureInfo? osCulture = null)
    {
        string cur = NormalizeLanguageTag(currentCode) ?? "en";
        string target = GetQuickToggleTarget(cur, osCulture);
        return $"🌐 {GetOption(cur).ShortBadge} ⇄ {GetOption(target).ShortBadge}";
    }
}
