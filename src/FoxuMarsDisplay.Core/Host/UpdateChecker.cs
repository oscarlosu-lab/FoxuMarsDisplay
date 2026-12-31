using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FoxuMarsDisplay.Core.Host;

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string LatestTag,
    string ReleaseUrl,
    string? InstallerDownloadUrl,
    string? ExpectedSha256,
    string? Sha256SumsUrl = null,
    string? InstallerAssetName = null);

/// <summary>
/// Checks GitHub Releases for newer FoxuMarsDisplay versions and verifies downloaded installer SHA-256 hashes.
/// </summary>
public static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/oscarlosu-lab/FoxuMarsDisplay/releases/latest";
    public static readonly TimeSpan DefaultAutoCheckCooldown = TimeSpan.FromHours(12);
    public static readonly TimeSpan DefaultPostponeDuration = TimeSpan.FromHours(24);
    private static readonly Regex Sha256Regex = new(@"\b[0-9a-fA-F]{64}\b", RegexOptions.Compiled);
    private static readonly Regex Sha256ExactRegex = new(@"^[0-9a-fA-F]{64}$", RegexOptions.Compiled);
    private static readonly string[] AllowedHosts = ["github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    public static bool IsTrustedReleaseUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort) return false;
        if (uri.AbsolutePath.Contains("..", StringComparison.Ordinal)) return false;
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return uri.AbsolutePath.StartsWith("/oscarlosu-lab/FoxuMarsDisplay/releases/", StringComparison.OrdinalIgnoreCase);
        return AllowedHosts.Any(h => uri.Host.Equals(h, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizeVersion(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? string.Empty : raw.Trim().TrimStart('v', 'V');

    public static bool ShouldRunAutomaticCheck(
        bool autoCheckEnabled,
        DateTime? lastCheckUtc,
        DateTime nowUtc,
        TimeSpan? cooldown = null)
    {
        if (!autoCheckEnabled) return false;
        if (lastCheckUtc is null) return true;
        if (nowUtc < lastCheckUtc.Value) return true; // Clock moved backwards
        return (nowUtc - lastCheckUtc.Value) >= (cooldown ?? DefaultAutoCheckCooldown);
    }

    public static bool ShouldPromptForUpdate(
        string currentVersion,
        string latestTag,
        bool autoCheckEnabled,
        string? skippedVersion,
        DateTime? snoozeUntilUtc,
        DateTime nowUtc,
        bool isManualCheck)
    {
        if (!IsNewerVersion(currentVersion, latestTag)) return false;
        if (isManualCheck) return true;
        if (!autoCheckEnabled) return false;
        if (snoozeUntilUtc is not null && nowUtc < snoozeUntilUtc.Value) return false;
        string normSkipped = NormalizeVersion(skippedVersion);
        string normLatest = NormalizeVersion(latestTag);
        if (normSkipped.Length > 0 && string.Equals(normLatest, normSkipped, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static async Task<UpdateCheckResult?> CheckLatestAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FoxuMarsDisplay-Updater/1.0");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseReleaseJson(json, currentVersion);
        }
        catch
        {
            return null;
        }
    }

    public static UpdateCheckResult ParseReleaseJson(string json, string currentVersion)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tag = root.TryGetProperty("tag_name", out var tEl) ? (tEl.GetString() ?? "") : "";
        string htmlUrl = root.TryGetProperty("html_url", out var uEl) ? (uEl.GetString() ?? "") : "";
        string body = root.TryGetProperty("body", out var bEl) ? (bEl.GetString() ?? "") : "";

        string? installerUrl = null;
        string? installerAssetName = null;
        string? sha256SumsUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            string? fallbackExeName = null;
            string? fallbackExeUrl = null;
            foreach (var asset in assets.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                string? dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    sha256SumsUrl = dl;
                }
                else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        installerAssetName = name;
                        installerUrl = dl;
                    }
                    else if (fallbackExeUrl is null)
                    {
                        fallbackExeName = name;
                        fallbackExeUrl = dl;
                    }
                }
            }
            if (installerUrl is null)
            {
                installerAssetName = fallbackExeName;
                installerUrl = fallbackExeUrl;
            }
        }

        string? sha = null;
        var m = Sha256Regex.Match(body);
        if (m.Success)
            sha = m.Value.ToUpperInvariant();

        bool newer = IsNewerVersion(currentVersion, tag);
        return new UpdateCheckResult(newer, tag, htmlUrl, installerUrl, sha, sha256SumsUrl, installerAssetName);
    }

    public static string? ParseExpectedSha256(string sumsContent, string assetName)
    {
        if (string.IsNullOrWhiteSpace(sumsContent) || string.IsNullOrWhiteSpace(assetName))
            return null;

        foreach (var rawLine in sumsContent.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawLine.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2) continue;
            string hash = parts[0].Trim();
            string candidate = Path.GetFileName(parts[1].TrimStart('*', ' ').Trim());
            if (Sha256ExactRegex.IsMatch(hash) && string.Equals(candidate, Path.GetFileName(assetName), StringComparison.OrdinalIgnoreCase))
                return hash.ToUpperInvariant();
        }
        return null;
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        static Version? ParseSemver(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string clean = raw.Trim().TrimStart('v', 'V');
            int dash = clean.IndexOf('-');
            if (dash > 0) clean = clean[..dash];
            return Version.TryParse(clean, out var v) ? v : null;
        }

        var cur = ParseSemver(currentVersion);
        var lat = ParseSemver(latestTag);
        return cur != null && lat != null && lat > cur;
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256)
    {
        if (!File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedSha256))
            return false;

        using var fs = File.OpenRead(filePath);
        string actual = Convert.ToHexString(SHA256.HashData(fs));
        return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
