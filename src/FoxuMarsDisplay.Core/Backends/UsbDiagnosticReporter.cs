using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FoxuMarsDisplay.Core.Host;
using Microsoft.Win32;

namespace FoxuMarsDisplay.Core.Backends;

public sealed record UsbDiagnosticDevice(
    string Name,
    string VidHex,
    string PidHex,
    string InstanceIdMasked,
    string MaskedSerial,
    string ClassName,
    string Manufacturer,
    string Service,
    string Status,
    string ComPort,
    string Classification,
    string KnownModel,
    IReadOnlyList<string> CompatibleIds);

public sealed record UsbDiagnosticReport(
    DateTime GeneratedUtc,
    string AppVersion,
    string OsDescription,
    IReadOnlyList<ScreenRuntimeStatus> ActiveScreens,
    IReadOnlyList<UsbDiagnosticDevice> DisplayAndCandidateDevices,
    int OtherUsbDeviceCount);

/// <summary>
/// Read-only USB display descriptor diagnostic report generator.
/// Enumerates connected PnP USB devices via pnputil and Windows Registry metadata
/// without opening or sending any packets to any device.
/// </summary>
public static class UsbDiagnosticReporter
{
    public sealed record ParsedPnputilEntry(
        string InstanceId,
        string Description,
        string ClassName,
        string Manufacturer,
        string DriverName,
        string Status);

    private static readonly HashSet<ushort> CandidateVids =
    [
        0x2E8A, // Raspberry Pi RP2040/RP2350 (Waveshare/custom)
        0x303A, // Espressif ESP32-S2/S3/C6
        0x0483, // STMicroelectronics
        0x1A86, // WCH CH340/CH341/CH552
        0x10C4, // Silicon Labs CP210x
        0x0403, // FTDI
        0x0EEF, // eGalax / Waveshare touch
        0x0416, // Winbond / Nuvoton / Thermalright
        0x1CBE, // Luminary / TURZX
        0x33C3, // HL-VMAX / SOEYI / ArtInChip
        0x345F, // MacroSilicon MS9132
        0x534D, // MacroSilicon MS912C
        0x87AD, // ChiZhu / Somore
        0x87CD, // ChiZhu variant
        0x5548, // MiraBox
        0x0525  // Linux USB gadget
    ];

    private static readonly string[] DisplayNameHints =
    [
        "display", "lcd", "screen", "panel", "waveshare", "monitor",
        "turing", "turzx", "soeyi", "jonsbo", "thermalright", "vmax",
        "weact", "kraken", "aorus", "mirabox", "chizhu", "somore", "ms9132"
    ];

    private static readonly string[] IgnoredClassNames =
    [
        "Keyboard", "Mouse", "Bluetooth", "AudioEndpoint", "Media", "HIDClass", "Biometric", "Camera"
    ];

    private static readonly string[] IgnoredNameTokens =
    [
        "root hub", "usb hub", "generic hub", "bluetooth", "keyboard", "mouse",
        "headset", "microphone", "webcam", "camera", "speaker", "audio", "controller"
    ];

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static UsbDiagnosticReport Collect(
        IReadOnlyList<ScreenRuntimeStatus>? activeScreens = null,
        string appVersion = AppVersionInfo.Current,
        int timeoutMs = 4500)
    {
        var screens = activeScreens ?? [];
        var rawEntries = RunPnputilEnumConnected(timeoutMs);

        var interesting = new List<UsbDiagnosticDevice>();
        int otherUsbCount = 0;

        foreach (var entry in rawEntries)
        {
            if (!entry.InstanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
                continue;

            if (!TryParseVidPid(entry.InstanceId, out ushort vid, out ushort pid))
            {
                otherUsbCount++;
                continue;
            }

            var reg = ReadRegistryMetadata(entry.InstanceId);
            string name = FirstNonEmpty(entry.Description, reg.DeviceDesc, "USB Device");
            string mfg = FirstNonEmpty(entry.Manufacturer, reg.Manufacturer, string.Empty);
            string service = reg.Service;
            string comPort = reg.PortName;
            var compat = reg.CompatibleIds;

            var known = UsbDisplayCatalog.FindByVidPid(vid, pid);
            if (known != null)
            {
                interesting.Add(BuildDeviceRecord(
                    name, vid, pid, entry.InstanceId, entry.ClassName, mfg,
                    service, entry.Status, comPort, "Supported", known.ModelName, compat));
                continue;
            }

            if (IsCandidateDisplayDevice(name, vid, entry.ClassName, service, compat))
            {
                interesting.Add(BuildDeviceRecord(
                    name, vid, pid, entry.InstanceId, entry.ClassName, mfg,
                    service, entry.Status, comPort, "Candidate", string.Empty, compat));
            }
            else
            {
                otherUsbCount++;
            }
        }

        var ordered = interesting
            .OrderBy(d => d.Classification.Equals("Supported", StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(d => d.VidHex, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.PidHex, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new UsbDiagnosticReport(
            DateTime.UtcNow,
            string.IsNullOrWhiteSpace(appVersion) ? AppVersionInfo.Current : appVersion,
            RuntimeInformation.OSDescription,
            screens,
            ordered,
            otherUsbCount);
    }

    public static IReadOnlyList<ParsedPnputilEntry> ParsePnputilOutput(string output)
    {
        var list = new List<ParsedPnputilEntry>();
        if (string.IsNullOrWhiteSpace(output))
            return list;

        string? curId = null;
        string desc = string.Empty;
        string cls = string.Empty;
        string mfg = string.Empty;
        string drv = string.Empty;
        string status = "Unknown";

        void Flush()
        {
            if (!string.IsNullOrWhiteSpace(curId))
            {
                list.Add(new ParsedPnputilEntry(
                    curId.Trim(),
                    desc.Trim(),
                    cls.Trim(),
                    mfg.Trim(),
                    drv.Trim(),
                    status.Trim()));
            }
            curId = null;
            desc = string.Empty;
            cls = string.Empty;
            mfg = string.Empty;
            drv = string.Empty;
            status = "Unknown";
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (string.IsNullOrEmpty(line))
            {
                Flush();
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon <= 0) continue;
            string key = line[..colon].Trim();
            string val = line[(colon + 1)..].Trim();

            if (key.Contains("Instance ID", StringComparison.OrdinalIgnoreCase) ||
                key.Contains("Id. de instancia", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(curId))
                    Flush();
                curId = val;
            }
            else if (key.Contains("Device Description", StringComparison.OrdinalIgnoreCase) ||
                     key.Contains("Descripción del dispositivo", StringComparison.OrdinalIgnoreCase))
            {
                desc = val;
            }
            else if (key.Contains("Class Name", StringComparison.OrdinalIgnoreCase) ||
                     key.Contains("Nombre de clase", StringComparison.OrdinalIgnoreCase))
            {
                cls = val;
            }
            else if (key.Contains("Manufacturer Name", StringComparison.OrdinalIgnoreCase) ||
                     key.Contains("Nombre del fabricante", StringComparison.OrdinalIgnoreCase))
            {
                mfg = val;
            }
            else if (key.Contains("Driver Name", StringComparison.OrdinalIgnoreCase) ||
                     key.Contains("Nombre de controlador", StringComparison.OrdinalIgnoreCase))
            {
                drv = val;
            }
            else if (key.Equals("Status", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Estado", StringComparison.OrdinalIgnoreCase))
            {
                status = val;
            }
        }

        Flush();
        return list;
    }

    public static string MaskSerial(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string s = raw.Trim();
        if (s.Length <= 8)
            return "****";

        return $"{s[..4]}****{s[^4..]}";
    }

    public static string MaskInstanceId(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
            return string.Empty;

        int lastSlash = instanceId.LastIndexOf('\\');
        if (lastSlash < 0 || lastSlash >= instanceId.Length - 1)
            return instanceId;

        string prefix = instanceId[..(lastSlash + 1)];
        string serialSegment = instanceId[(lastSlash + 1)..];
        return prefix + MaskSerial(serialSegment);
    }

    public static bool TryParseVidPid(string instanceId, out ushort vid, out ushort pid)
    {
        vid = 0;
        pid = 0;
        if (string.IsNullOrWhiteSpace(instanceId))
            return false;

        int vidIdx = instanceId.IndexOf("VID_", StringComparison.OrdinalIgnoreCase);
        int pidIdx = instanceId.IndexOf("PID_", StringComparison.OrdinalIgnoreCase);
        if (vidIdx < 0 || pidIdx < 0 || vidIdx + 8 > instanceId.Length || pidIdx + 8 > instanceId.Length)
            return false;

        return ushort.TryParse(instanceId.AsSpan(vidIdx + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out vid) &&
               ushort.TryParse(instanceId.AsSpan(pidIdx + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out pid);
    }

    public static string FormatMarkdown(UsbDiagnosticReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## FoxuMarsDisplay USB Diagnostic Report");
        sb.AppendLine();
        sb.AppendLine($"- **Generated (UTC):** {report.GeneratedUtc:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine($"- **App Version:** {report.AppVersion}");
        sb.AppendLine($"- **OS:** {report.OsDescription}");
        sb.AppendLine($"- **Supported / Candidate USB Devices:** {report.DisplayAndCandidateDevices.Count} (other USB devices omitted: {report.OtherUsbDeviceCount})");
        sb.AppendLine();

        sb.AppendLine("### Active Displays");
        if (report.ActiveScreens.Count == 0)
        {
            sb.AppendLine("_No active displays attached to DisplayHost._");
        }
        else
        {
            sb.AppendLine("| Serial (masked) | Native Size | Theme | Rotation | Brightness | Errors | Busy Drops |");
            sb.AppendLine("|---|---:|---|---:|---:|---:|---:|");
            foreach (var s in report.ActiveScreens)
            {
                string themeFile = string.IsNullOrWhiteSpace(s.ThemePath)
                    ? "(default)"
                    : Path.GetFileName(s.ThemePath);
                sb.AppendLine($"| `{MaskSerial(s.SerialNumber)}` | {s.Width}x{s.Height} | {EscapePipe(themeFile)} | {s.Rotation * 90}° | {s.Brightness}% | {s.SendErrors} | {s.BusyDrops} |");
            }
        }
        sb.AppendLine();

        sb.AppendLine("### Connected USB Display & Candidate Descriptors");
        if (report.DisplayAndCandidateDevices.Count == 0)
        {
            sb.AppendLine("_No matching USB display or candidate devices detected._");
        }
        else
        {
            sb.AppendLine("| Classification | VID:PID | Name | Known Model | Class / Driver | Port | Status | Serial (masked) | Compatible IDs |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var d in report.DisplayAndCandidateDevices)
            {
                string clsDrv = string.IsNullOrWhiteSpace(d.Service)
                    ? d.ClassName
                    : $"{d.ClassName} ({d.Service})";
                string compat = d.CompatibleIds.Count == 0
                    ? "-"
                    : string.Join(", ", d.CompatibleIds.Take(3));
                string model = string.IsNullOrWhiteSpace(d.KnownModel) ? "-" : d.KnownModel;
                string port = string.IsNullOrWhiteSpace(d.ComPort) ? "-" : d.ComPort;
                sb.AppendLine($"| {d.Classification} | `{d.VidHex}:{d.PidHex}` | {EscapePipe(d.Name)} | {EscapePipe(model)} | {EscapePipe(clsDrv)} | {port} | {EscapePipe(d.Status)} | `{d.MaskedSerial}` | `{EscapePipe(compat)}` |");
            }
        }
        sb.AppendLine();
        sb.AppendLine("_Serial numbers are partially masked and local folder paths are omitted for privacy. No packets were sent to any USB device._");
        return sb.ToString();
    }

    public static string FormatJson(UsbDiagnosticReport report)
    {
        var sanitizedScreens = report.ActiveScreens.Select(s => new
        {
            serialMasked = MaskSerial(s.SerialNumber),
            s.Width,
            s.Height,
            themeFile = string.IsNullOrWhiteSpace(s.ThemePath) ? "(default)" : Path.GetFileName(s.ThemePath),
            s.Rotation,
            s.Brightness,
            s.IsEnabled,
            s.IsAnimated,
            s.FramesSent,
            s.BusyDrops,
            s.SendErrors
        }).ToList();

        var sanitized = new
        {
            report.GeneratedUtc,
            report.AppVersion,
            report.OsDescription,
            activeScreens = sanitizedScreens,
            displayAndCandidateDevices = report.DisplayAndCandidateDevices,
            report.OtherUsbDeviceCount
        };

        return JsonSerializer.Serialize(sanitized, JsonOpts);
    }

    public static string BuildGitHubIssueUrl(UsbDiagnosticReport report)
    {
        string title = $"[USB Report] New panel diagnostic ({report.DisplayAndCandidateDevices.Count} device(s))";
        string fullBody = FormatMarkdown(report);
        const int maxBodyLen = 1400;
        string body = fullBody.Length <= maxBodyLen
            ? fullBody
            : fullBody[..maxBodyLen] + "\n\n_(Truncated — please paste the full report from your clipboard here.)_";

        return $"https://github.com/oscarlosu-lab/FoxuMarsDisplay/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
    }

    private static UsbDiagnosticDevice BuildDeviceRecord(
        string name,
        ushort vid,
        ushort pid,
        string instanceId,
        string className,
        string manufacturer,
        string service,
        string status,
        string comPort,
        string classification,
        string knownModel,
        IReadOnlyList<string> compatibleIds)
    {
        int lastSlash = instanceId.LastIndexOf('\\');
        string rawSerial = lastSlash >= 0 && lastSlash < instanceId.Length - 1
            ? instanceId[(lastSlash + 1)..]
            : string.Empty;

        return new UsbDiagnosticDevice(
            name,
            vid.ToString("X4"),
            pid.ToString("X4"),
            MaskInstanceId(instanceId),
            MaskSerial(rawSerial),
            className,
            manufacturer,
            service,
            status,
            comPort,
            classification,
            knownModel,
            compatibleIds);
    }

    private static bool IsCandidateDisplayDevice(
        string name,
        ushort vid,
        string className,
        string service,
        IReadOnlyList<string> compatibleIds)
    {
        bool hasDisplayName = DisplayNameHints.Any(h => name.Contains(h, StringComparison.OrdinalIgnoreCase));
        if (hasDisplayName)
            return true;

        bool isIgnoredName = IgnoredNameTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase));
        if (isIgnoredName)
            return false;

        if (CandidateVids.Contains(vid))
            return true;

        if (IgnoredClassNames.Any(c => c.Equals(className, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (service.Equals("WinUSB", StringComparison.OrdinalIgnoreCase) ||
            service.Equals("usbser", StringComparison.OrdinalIgnoreCase) ||
            service.Equals("libusbK", StringComparison.OrdinalIgnoreCase))
            return true;

        return compatibleIds.Any(id =>
            id.Contains("Class_FF", StringComparison.OrdinalIgnoreCase) ||
            id.Contains("Class_02", StringComparison.OrdinalIgnoreCase));
    }

    private static List<ParsedPnputilEntry> RunPnputilEnumConnected(int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo("pnputil.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/enum-devices");
            psi.ArgumentList.Add("/connected");

            using var proc = Process.Start(psi);
            if (proc is null) return [];

            string output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return [];
            }

            return [.. ParsePnputilOutput(output)];
        }
        catch
        {
            return [];
        }
    }

    private static (string Service, string PortName, string DeviceDesc, string Manufacturer, List<string> CompatibleIds) ReadRegistryMetadata(string instanceId)
    {
        if (!OperatingSystem.IsWindows())
            return (string.Empty, string.Empty, string.Empty, string.Empty, []);

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{instanceId}");
            if (key is null)
                return (string.Empty, string.Empty, string.Empty, string.Empty, []);

            string service = key.GetValue("Service") as string ?? string.Empty;
            string deviceDesc = CleanInfString(key.GetValue("DeviceDesc") as string);
            string mfg = CleanInfString(key.GetValue("Mfg") as string);

            var compat = new List<string>();
            if (key.GetValue("CompatibleIDs") is string[] arr)
            {
                foreach (var item in arr)
                {
                    if (!string.IsNullOrWhiteSpace(item))
                        compat.Add(item.Trim());
                }
            }

            string portName = string.Empty;
            using var devParams = key.OpenSubKey("Device Parameters");
            if (devParams?.GetValue("PortName") is string pn && !string.IsNullOrWhiteSpace(pn))
                portName = pn.Trim();

            return (service.Trim(), portName, deviceDesc, mfg, compat);
        }
        catch
        {
            return (string.Empty, string.Empty, string.Empty, string.Empty, []);
        }
    }

    private static string CleanInfString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;
        int semi = raw.IndexOf(';');
        return semi >= 0 && semi < raw.Length - 1 ? raw[(semi + 1)..].Trim() : raw.Trim();
    }

    private static string FirstNonEmpty(params string[] values)
    {
        foreach (var v in values)
        {
            if (!string.IsNullOrWhiteSpace(v))
                return v.Trim();
        }
        return string.Empty;
    }

    private static string EscapePipe(string s) => (s ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
