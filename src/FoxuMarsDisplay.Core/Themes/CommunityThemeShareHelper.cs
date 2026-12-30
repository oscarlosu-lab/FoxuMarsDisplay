using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using FoxuMarsDisplay.Core.Rendering;
using FoxuMarsDisplay.Core.Sensors;
using SkiaSharp;

namespace FoxuMarsDisplay.Core.Themes;

public sealed record ThemeShareMetadata(
    string ThemeName,
    string AuthorHandle,
    string Category,
    string Description,
    int Width,
    int Height,
    string Orientation,
    bool IsAnimated,
    int WidgetCount,
    long FileSizeBytes);

public sealed record ThemeSharePackageResult(
    string ShareDirectory,
    string ThemePackagePath,
    string? PreviewPngPath,
    ThemeShareMetadata Metadata,
    string SubmissionMarkdown,
    string GitHubIssueUrl,
    bool ExceedsRecommendedSize);

public static partial class CommunityThemeShareHelper
{
    public const string GitHubRepoIssuesNewUrl = "https://github.com/oscarlosu-lab/FoxuMarsDisplay/issues/new";
    public const string HuggingFaceDiscussionsUrl = "https://huggingface.co/datasets/snakefoxu/soeyi-themes/discussions/new";
    public const long MaxRecommendedFileSizeBytes = 25L * 1024 * 1024;
    private const int MaxIssueUrlLength = 3800;

    public static readonly IReadOnlyList<string> Categories =
    [
        "Gaming",
        "Anime",
        "Cyberpunk / Sci-Fi",
        "Minimal",
        "Hardware",
        "Nature / Space",
        "Other"
    ];

    public static ThemeShareMetadata InspectTheme(
        string themePath,
        string? themeNameOverride = null,
        string? authorHandle = null,
        string? category = null,
        string? description = null)
    {
        var theme = UnifiedThemeLoader.Load(themePath);
        int w = theme is not null ? Math.Max(1, (int)Math.Round(theme.CanvasWidth)) : 0;
        int h = theme is not null ? Math.Max(1, (int)Math.Round(theme.CanvasHeight)) : 0;
        string orientation = w == 0 || h == 0
            ? "Unknown"
            : w == h ? "Square" : (h > w ? "Vertical" : "Horizontal");

        int widgetCount = theme is null
            ? 0
            : theme.TextWidgets.Count +
              theme.BarWidgets.Count +
              theme.RadialWidgets.Count +
              theme.GraphWidgets.Count +
              theme.AudioVisualizers.Count +
              theme.AlbumArts.Count;

        bool isAnimated = theme is not null &&
                          theme.ImageLayers.Any(l =>
                              l.FilePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                              l.FilePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                              l.FilePath.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));

        long sizeBytes = 0;
        if (File.Exists(themePath))
        {
            sizeBytes = new FileInfo(themePath).Length;
        }
        else if (Directory.Exists(themePath))
        {
            foreach (var f in Directory.EnumerateFiles(themePath, "*", SearchOption.AllDirectories))
            {
                try { sizeBytes += new FileInfo(f).Length; } catch { }
            }
        }

        string fallbackName = Path.GetFileNameWithoutExtension(themePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string rawName = !string.IsNullOrWhiteSpace(themeNameOverride)
            ? themeNameOverride.Trim()
            : (!string.IsNullOrWhiteSpace(theme?.Name) ? theme!.Name.Trim() : fallbackName);

        return new ThemeShareMetadata(
            SanitizeText(rawName, "CommunityTheme"),
            SanitizeText(authorHandle, "Anonymous"),
            SanitizeText(category, "Other"),
            SanitizeText(description, string.Empty),
            w,
            h,
            orientation,
            isAnimated,
            widgetCount,
            sizeBytes);
    }

    public static string FormatSubmissionMarkdown(ThemeShareMetadata meta)
    {
        string sizeMb = (meta.FileSizeBytes / (1024.0 * 1024.0)).ToString("0.00", CultureInfo.InvariantCulture);
        string res = meta.Width > 0 && meta.Height > 0 ? $"{meta.Width}x{meta.Height}" : "Auto";
        string kind = meta.IsAnimated ? "Animated" : "Static";

        var sb = new StringBuilder();
        sb.AppendLine("### Community Theme Submission");
        sb.AppendLine();
        sb.AppendLine($"- **Theme Name:** {meta.ThemeName}");
        sb.AppendLine($"- **Author:** {meta.AuthorHandle}");
        sb.AppendLine($"- **Category:** {meta.Category}");
        sb.AppendLine($"- **Resolution:** {res} ({meta.Orientation})");
        sb.AppendLine($"- **Type:** {kind}");
        sb.AppendLine($"- **Widgets:** {meta.WidgetCount}");
        sb.AppendLine($"- **Package Size:** {sizeMb} MB");
        if (!string.IsNullOrWhiteSpace(meta.Description))
        {
            sb.AppendLine();
            sb.AppendLine($"**Description:** {meta.Description}");
        }
        sb.AppendLine();
        sb.AppendLine("### Attached Files");
        sb.AppendLine("- [ ] Drag and drop the `.smtheme` / `.photo` package here");
        sb.AppendLine("- [ ] Drag and drop `preview.png` here");
        return sb.ToString().TrimEnd();
    }

    public static string BuildGitHubSubmissionUrl(ThemeShareMetadata meta)
    {
        string res = meta.Width > 0 && meta.Height > 0 ? $"{meta.Width}x{meta.Height}" : "Auto";
        string safeTitleName = TruncateUtf16Safe(meta.ThemeName, 100);
        string title = $"[Theme] {safeTitleName} ({res})";
        string body = FormatSubmissionMarkdown(meta);

        string prefix = $"{GitHubRepoIssuesNewUrl}?template=theme_submission.md&labels=community-theme" +
                        $"&title={Uri.EscapeDataString(title)}&body=";
        string fullEncoded = Uri.EscapeDataString(body);
        if (prefix.Length + fullEncoded.Length <= MaxIssueUrlLength)
            return prefix + fullEncoded;

        const string suffix = "\n\n*(truncated - paste full details from clipboard)*";
        int lo = 0;
        int hi = body.Length;
        int best = 0;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) / 2);
            string candidate = TruncateUtf16Safe(body, mid) + suffix;
            if (prefix.Length + Uri.EscapeDataString(candidate).Length <= MaxIssueUrlLength)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }

        string truncatedBody = TruncateUtf16Safe(body, best) + suffix;
        return prefix + Uri.EscapeDataString(truncatedBody);
    }

    public static ThemeSharePackageResult PrepareSharePackage(
        string sourceThemePath,
        string shareRootDir,
        string? themeNameOverride = null,
        string? authorHandle = null,
        string? category = null,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(sourceThemePath) || (!File.Exists(sourceThemePath) && !Directory.Exists(sourceThemePath)))
            throw new FileNotFoundException("Theme file or directory not found.", sourceThemePath);

        var baseMeta = InspectTheme(sourceThemePath, themeNameOverride, authorHandle, category, description);
        string safeFolder = $"{MakeSafeFileName(baseMeta.ThemeName)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        string shareDir = Path.Combine(shareRootDir, safeFolder);
        Directory.CreateDirectory(shareDir);

        string ext = File.Exists(sourceThemePath)
            ? Path.GetExtension(sourceThemePath).ToLowerInvariant()
            : ".smtheme";
        if (ext is not (".smtheme" or ".photo"))
            ext = ".smtheme";

        string targetPkg = Path.Combine(shareDir, MakeSafeFileName(baseMeta.ThemeName) + ext);

        if (File.Exists(sourceThemePath) &&
            sourceThemePath.EndsWith(".smtheme", StringComparison.OrdinalIgnoreCase))
        {
            CopyAndScrubSmthemeZip(sourceThemePath, targetPkg);
        }
        else if (File.Exists(sourceThemePath) &&
                 sourceThemePath.EndsWith(".photo", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(sourceThemePath, targetPkg, overwrite: true);
        }
        else
        {
            var theme = UnifiedThemeLoader.Load(sourceThemePath)
                        ?? throw new InvalidOperationException("Unable to load theme for packaging.");
            ThemeExporter.ExportToSmthemePackage(theme, targetPkg);
        }

        string? previewPath = null;
        try
        {
            var loaded = UnifiedThemeLoader.Load(targetPkg) ?? UnifiedThemeLoader.Load(sourceThemePath);
            if (loaded is not null)
            {
                int pw = Math.Clamp((int)Math.Round(loaded.CanvasWidth), 64, 1920);
                int ph = Math.Clamp((int)Math.Round(loaded.CanvasHeight), 64, 1920);
                using var renderer = new SkiaThemeRenderer(loaded, pw, ph, targetFps: 12, brightness: 100, rotationOverride: 0);
                var sample = new SensorSnapshot
                {
                    CpuTemp = 54,
                    CpuUsage = 38,
                    GpuTemp = 62,
                    GpuUsage = 71,
                    MemoryUsagePct = 48,
                    MemoryUsedGb = 15.4,
                    MemoryTotalGb = 32,
                    Fps = 120,
                    NetDownKbps = 4200,
                    NetUpKbps = 850
                };
                renderer.RenderIfDirty(sample, 1000);
                byte[]? png = renderer.CopyPreviewPngBytes(maxHeight: 640);
                if (png is { Length: > 0 })
                {
                    previewPath = Path.Combine(shareDir, "preview.png");
                    File.WriteAllBytes(previewPath, png);
                }
            }
        }
        catch
        {
            previewPath = null;
        }

        long finalSize = File.Exists(targetPkg) ? new FileInfo(targetPkg).Length : baseMeta.FileSizeBytes;
        var finalMeta = baseMeta with { FileSizeBytes = finalSize };
        string markdown = FormatSubmissionMarkdown(finalMeta);
        string issueUrl = BuildGitHubSubmissionUrl(finalMeta);

        return new ThemeSharePackageResult(
            shareDir,
            targetPkg,
            previewPath,
            finalMeta,
            markdown,
            issueUrl,
            finalSize > MaxRecommendedFileSizeBytes);
    }

    public static string MakeSafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var clean = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray()).Trim('_');
        return string.IsNullOrWhiteSpace(clean) ? "FoxuTheme" : clean;
    }

    private static void CopyAndScrubSmthemeZip(string sourcePath, string destPath)
    {
        string tmpPath = destPath + ".tmp";
        try
        {
            using (var src = ZipFile.OpenRead(sourcePath))
            using (var dst = ZipFile.Open(tmpPath, ZipArchiveMode.Create))
            {
                foreach (var entry in src.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        dst.CreateEntry(entry.FullName);
                        continue;
                    }

                    string entryExt = Path.GetExtension(entry.Name).ToLowerInvariant();
                    bool isTextEntry = entryExt is ".txt" or ".json" or ".yaml" or ".yml" or ".xml";
                    var outEntry = dst.CreateEntry(entry.FullName, CompressionLevel.Optimal);

                    if (isTextEntry)
                    {
                        using var inStream = entry.Open();
                        using var reader = new StreamReader(inStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                        string content = reader.ReadToEnd();
                        string scrubbed = ScrubPaths(content);
                        using var outStream = outEntry.Open();
                        using var writer = new StreamWriter(outStream, new UTF8Encoding(false));
                        writer.Write(scrubbed);
                    }
                    else
                    {
                        using var inStream = entry.Open();
                        using var outStream = outEntry.Open();
                        inStream.CopyTo(outStream);
                    }
                }
            }

            File.Move(tmpPath, destPath, overwrite: true);
        }
        catch (InvalidDataException)
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            File.Copy(sourcePath, destPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    private static string TruncateUtf16Safe(string text, int maxChars)
    {
        if (maxChars <= 0)
            return string.Empty;
        if (text.Length <= maxChars)
            return text;
        if (char.IsHighSurrogate(text[maxChars - 1]))
            maxChars--;
        return maxChars > 0 ? text[..maxChars] : string.Empty;
    }

    private static string SanitizeText(string? input, string fallback)
    {
        if (string.IsNullOrWhiteSpace(input))
            return fallback;

        return ScrubPaths(input.Trim());
    }

    private static string ScrubPaths(string text)
    {
        string scrubbed = WindowsUserPathWithSpacesRegex().Replace(text, "[path]");
        scrubbed = WindowsGeneralPathRegex().Replace(scrubbed, "[path]");
        scrubbed = UncPathRegex().Replace(scrubbed, "[path]");
        scrubbed = EnvVarPathRegex().Replace(scrubbed, "[path]");
        scrubbed = PosixHomePathRegex().Replace(scrubbed, "[path]");
        return scrubbed;
    }

    [GeneratedRegex(@"[A-Za-z]:[\\/](?:Users|Documents and Settings)[\\/][^<>:""|?*\r\n,;\)\]]+?(?=\s+(?:and|or|y|o)\s+|[\r\n,;\)\]""'<>|]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex WindowsUserPathWithSpacesRegex();

    [GeneratedRegex(@"[A-Za-z]:[\\/][^\s""'<>|]+", RegexOptions.Compiled)]
    private static partial Regex WindowsGeneralPathRegex();

    [GeneratedRegex(@"\\\\[^\s""'<>|\\]+[\\/][^\s""'<>|]+", RegexOptions.Compiled)]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"%[A-Za-z_][A-Za-z0-9_]*%[\\/][^\s""'<>|]+", RegexOptions.Compiled)]
    private static partial Regex EnvVarPathRegex();

    [GeneratedRegex(@"(?:^|(?<=[\s""'(\[]))(?:/Users/|/home/|~/)[^\s""'<>|]+", RegexOptions.Compiled)]
    private static partial Regex PosixHomePathRegex();
}
