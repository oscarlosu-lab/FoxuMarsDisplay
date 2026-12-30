using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FoxuMarsDisplay.Core.Themes;

public enum AiPromptMode
{
    BackgroundArtUniversal,
    BackgroundArtMidjourney,
    CompleteFoxuJson
}

public sealed record AiPromptOptions(
    string Concept,
    int Width,
    int Height,
    string Style,
    string Palette,
    AiPromptMode Mode,
    bool LeaveHudSafeZones,
    bool NoEmbeddedText,
    IReadOnlyList<string> Sensors);

public sealed record AiPromptPreset(
    string Id,
    string Label,
    string Concept,
    string Style,
    string Palette);

public static class AiThemePromptGenerator
{
    public const int MaxRawJsonChars = 512 * 1024;
    public static readonly IReadOnlyList<AiPromptPreset> Presets =
    [
        new("cyberpunk", "Cyberpunk Neon", "rainy futuristic neon megacity street with holographic reflections", "Cyberpunk / Sci-Fi", "Electric Cyan & Magenta"),
        new("rpg", "Dark Fantasy RPG", "gothic obsidian cathedral archway with glowing embers and molten runes", "Dark Fantasy", "Crimson & Molten Gold"),
        new("minimal", "Minimal OLED", "subtle brushed carbon fiber and faint geometric light lines on pure black", "Minimalist Clean", "Monochrome OLED + Amber"),
        new("anime", "Anime Action", "dynamic anime warrior silhouette standing beneath dramatic lightning clouds", "Anime Illustration", "Deep Indigo & Solar Orange"),
        new("f1", "F1 Telemetry", "aerodynamic racing wind-tunnel airflow streamlines around a sleek carbon cockpit", "Technical Blueprint", "Racing Red & Carbon"),
        new("synthwave", "Retro Synthwave", "80s sunset horizon grid with distant chrome mountains and purple dusk sky", "Retro Synthwave", "Violet, Coral & Sunset Gold")
    ];

    public static readonly IReadOnlyList<string> Styles =
    [
        "Cyberpunk / Sci-Fi",
        "Dark Fantasy",
        "Minimalist Clean",
        "Anime Illustration",
        "Technical Blueprint",
        "Retro Synthwave",
        "Photorealistic 3D Render",
        "Pixel Art / Retro"
    ];

    public static readonly IReadOnlyList<string> Palettes =
    [
        "Crimson & Molten Gold",
        "Electric Cyan & Magenta",
        "Emerald & Obsidian",
        "Monochrome OLED + Amber",
        "Deep Indigo & Solar Orange",
        "Racing Red & Carbon",
        "Violet, Coral & Sunset Gold"
    ];

    public static readonly IReadOnlyList<string> DefaultSensors =
    [
        "CPUTemp", "CpuUsage", "GPUTemp", "GpuUsage", "MemoryUsage", "FPS", "Time", "AudioFFT"
    ];

    public static string ComputeAspectRatio(int width, int height)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        int g = Gcd(w, h);
        return $"{w / g}:{h / g}";
    }

    public static string GeneratePrompt(AiPromptOptions options)
    {
        int w = Math.Max(64, options.Width);
        int h = Math.Max(64, options.Height);
        string ratio = ComputeAspectRatio(w, h);
        string orientation = w == h ? "square" : (h > w ? "tall vertical" : "wide horizontal");
        string concept = string.IsNullOrWhiteSpace(options.Concept)
            ? "sleek futuristic hardware dashboard backdrop"
            : options.Concept.Trim();
        string style = string.IsNullOrWhiteSpace(options.Style) ? Styles[0] : options.Style.Trim();
        string palette = string.IsNullOrWhiteSpace(options.Palette) ? Palettes[0] : options.Palette.Trim();

        return options.Mode switch
        {
            AiPromptMode.BackgroundArtMidjourney => BuildMidjourneyPrompt(concept, w, h, ratio, orientation, style, palette, options.LeaveHudSafeZones, options.NoEmbeddedText),
            AiPromptMode.CompleteFoxuJson => BuildFoxuJsonPrompt(concept, w, h, ratio, orientation, style, palette, options.Sensors),
            _ => BuildUniversalArtPrompt(concept, w, h, ratio, orientation, style, palette, options.LeaveHudSafeZones, options.NoEmbeddedText)
        };
    }

    private static string BuildUniversalArtPrompt(
        string concept, int w, int h, string ratio, string orientation,
        string style, string palette, bool hudSafeZones, bool noText)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Create a crisp {orientation} background artwork ({w}x{h} px, aspect ratio {ratio}) designed for a PC case / AIO USB LCD screen.");
        sb.AppendLine($"Subject / Concept: {concept}.");
        sb.AppendLine($"Visual Style: {style}, high contrast, sharp focal detail, rich depth, OLED-friendly dark blacks.");
        sb.AppendLine($"Color Palette: {palette}.");
        if (hudSafeZones)
            sb.AppendLine("Composition: Leave clean, darker, low-clutter negative space zones (top/bottom or side panels) so live CPU/GPU/RAM telemetry numbers overlaid later remain highly legible.");
        if (noText)
            sb.AppendLine("Strict Rule: No text, no letters, no numbers, no HUD gauges, no watermark, no logo, and no embedded title on the artwork.");
        return sb.ToString().TrimEnd();
    }

    private static string BuildMidjourneyPrompt(
        string concept, int w, int h, string ratio, string orientation,
        string style, string palette, bool hudSafeZones, bool noText)
    {
        var parts = new List<string>
        {
            $"{concept}",
            $"{style} aesthetic",
            $"{palette} color palette",
            $"{orientation} wallpaper composition for {w}x{h} LCD screen",
            "OLED dark shadows",
            "sharp contrast",
            "clean focal subject"
        };
        if (hudSafeZones)
            parts.Add("dark minimalist negative space zones for UI overlay");

        string prompt = string.Join(", ", parts) + $" --ar {ratio} --v 6.1 --style raw";
        if (noText)
            prompt += " --no text, letters, numbers, watermark, logo, title, gauges, HUD";
        return prompt;
    }

    private static string BuildFoxuJsonPrompt(
        string concept, int w, int h, string ratio, string orientation,
        string style, string palette, IReadOnlyList<string> sensors)
    {
        var activeSensors = sensors is { Count: > 0 } ? sensors : DefaultSensors;
        string safeName = SanitizeThemeName(concept);
        string sensorList = string.Join(", ", activeSensors);

        var sb = new StringBuilder();
        sb.AppendLine("You are a UI layout designer for FoxuMarsDisplay USB LCD PC case screens.");
        sb.AppendLine($"Output ONLY a single valid JSON object using the exact `foxu-theme-v1` schema for a {orientation} display ({w}x{h} px, aspect ratio {ratio}).");
        sb.AppendLine();
        sb.AppendLine($"Theme concept: {concept}");
        sb.AppendLine($"Visual style: {style}");
        sb.AppendLine($"Color palette: {palette}");
        sb.AppendLine($"Required sensors: {sensorList}");
        sb.AppendLine();
        sb.AppendLine("Design Rules:");
        sb.AppendLine($"- Canvas bounds: x in [0..{w}], y in [0..{h}]. Keep every widget cleanly inside bounds with consistent margins.");
        sb.AppendLine("- All colors must use 8-digit hex format `#AARRGGBB` (e.g. `#FFFF6419`, `#C814111D`).");
        sb.AppendLine("- Ensure strong WCAG contrast between text and dark semi-transparent backing cards.");
        sb.AppendLine("- Do NOT add the theme name/title as static text on the screen (redundant). Only short sensor labels like `CPU`, `GPU`, `RAM`, `FPS` are allowed.");
        sb.AppendLine("- Supported widget `type` values: `card`, `text`, `bar`, `radial`, `graph`, `audiovisualizer`, `albumart`.");
        sb.AppendLine("- Supported sensor keys: `CPUTemp`, `CpuUsage`, `GPUTemp`, `GpuUsage`, `GPUMemoryLoad`, `MemoryUsage`, `MemoryUsed`, `DiskCUsed`, `NetDown`, `NetUp`, `FPS`, `Time`, `CurrentDateS`, `WEATHER_TEMP`, `WEATHER_CITY`, `SongTitle`, `Artist`, `AudioFFT` (for `audiovisualizer` widget).");
        sb.AppendLine();
        sb.AppendLine("Required JSON structure:");
        sb.AppendLine("```json");
        sb.AppendLine("{");
        sb.AppendLine("  \"format\": \"foxu-theme-v1\",");
        sb.AppendLine($"  \"Name\": \"{safeName}\",");
        sb.AppendLine($"  \"Width\": {w},");
        sb.AppendLine($"  \"Height\": {h},");
        sb.AppendLine("  \"widgets\": [");
        sb.AppendLine("    { \"type\": \"card\", \"x\": 16, \"y\": 16, \"z\": 1, \"width\": 200, \"height\": 88, \"radius\": 12, \"color\": \"#C8161420\" },");
        sb.AppendLine("    { \"type\": \"text\", \"x\": 28, \"y\": 28, \"z\": 3, \"fontSize\": 24, \"color\": \"#FFFF6419\", \"sensor\": \"CPUTemp\", \"prefix\": \"CPU \", \"unit\": \"°C\", \"isBold\": true },");
        sb.AppendLine("    { \"type\": \"bar\", \"x\": 28, \"y\": 68, \"z\": 3, \"width\": 176, \"height\": 10, \"max\": 100, \"radius\": 5, \"color\": \"#FFFF1F4B\", \"backColor\": \"#FF261F33\", \"sensor\": \"CpuUsage\" }");
        sb.AppendLine("  ]");
        sb.AppendLine("}");
        sb.AppendLine("```");
        sb.AppendLine("Respond with ONLY the valid JSON object — no commentary or extra markdown.");
        return sb.ToString().TrimEnd();
    }

    public static bool TryExtractFoxuThemeJson(string? rawResponse, out string cleanJson, out string error)
    {
        cleanJson = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(rawResponse))
        {
            error = "Input is empty.";
            return false;
        }

        if (rawResponse.Length > MaxRawJsonChars)
        {
            error = "Input exceeds maximum allowed size (512 KB).";
            return false;
        }

        string text = rawResponse.Trim();

        // Strip markdown code fences if present
        int fenceStart = text.IndexOf("```", StringComparison.Ordinal);
        if (fenceStart >= 0)
        {
            int afterFence = text.IndexOf('\n', fenceStart);
            int fenceEnd = afterFence >= 0 ? text.IndexOf("```", afterFence, StringComparison.Ordinal) : -1;
            if (afterFence >= 0 && fenceEnd > afterFence)
                text = text[(afterFence + 1)..fenceEnd].Trim();
        }

        int objStart = text.IndexOf('{');
        int objEnd = objStart >= 0 ? FindBalancedJsonObjectEnd(text, objStart) : -1;
        if (objStart < 0 || objEnd <= objStart)
        {
            error = "No JSON object found in the pasted text.";
            return false;
        }

        string candidate = text[objStart..(objEnd + 1)];
        try
        {
            var docOptions = new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            };
            var node = JsonNode.Parse(candidate, documentOptions: docOptions);
            if (node is not JsonObject obj)
            {
                error = "Root JSON value must be an object.";
                return false;
            }

            var widgetsEntry = obj.FirstOrDefault(kv => kv.Key.Equals("widgets", StringComparison.OrdinalIgnoreCase));
            if (widgetsEntry.Key is null || widgetsEntry.Value is not JsonArray widgetsArray)
            {
                error = "Missing required 'widgets' array.";
                return false;
            }

            if (!string.Equals(widgetsEntry.Key, "widgets", StringComparison.Ordinal))
            {
                var detached = widgetsArray.DeepClone();
                obj.Remove(widgetsEntry.Key);
                obj["widgets"] = detached;
            }

            if (obj["format"] is null)
                obj["format"] = "foxu-theme-v1";

            cleanJson = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid JSON: {ex.Message}";
            return false;
        }
    }

    private static int FindBalancedJsonObjectEnd(string text, int startIndex)
    {
        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (c == '\\')
                {
                    escaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (c == '"')
            {
                inString = true;
            }
            else if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return i;
            }
        }

        return -1;
    }

    private static string SanitizeThemeName(string concept)
    {
        var words = concept.Split([' ', '\t', '\r', '\n', ',', '.', '/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Take(3)
            .Select(w => new string(w.Where(char.IsLetterOrDigit).ToArray()))
            .Where(w => w.Length > 0);
        string joined = string.Concat(words);
        return string.IsNullOrEmpty(joined) ? "FoxuAITheme" : joined;
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0)
        {
            int t = b;
            b = a % b;
            a = t;
        }
        return Math.Max(1, a);
    }
}
