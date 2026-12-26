using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using FoxuMarsDisplay.Core.Host;
using LibreHardwareMonitor.Hardware;

namespace FoxuMarsDisplay.Core.Sensors;

/// <summary>
/// Low-overhead hardware sensor provider:
/// - NVIDIA GPU via direct nvml.dll P/Invoke (sub-millisecond)
/// - CPU &amp; RAM via LibreHardwareMonitorLib 0.9.6 (PawnIO native) with unused subsystems disabled
/// - Network throughput via NetworkInterface delta bytes/sec
/// </summary>
public sealed class LightweightSensorProvider : IDisposable
{
    private Computer? _computer;
    private bool _nvmlAvailable;
    private readonly List<(IntPtr Handle, string Name)> _nvmlDevices = [];
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private SensorSnapshot _current = new();
    private long _prevNetSent;
    private long _prevNetRecv;
    private long _prevNetTickMs;
    private long _lastDiskTickMs;
    private double _diskUsagePct;
    private double _diskUsedGb;
    private double _diskFreeGb;
    private double _diskTotalGb;
    private double _diskCUsagePct;
    private double _diskDUsagePct;
    private readonly SystemStatusProvider _systemStatus = new();
    private readonly WeatherAndNetProvider _weatherAndNet = new();
    private readonly WasapiLoopbackFftProvider _fftProvider = new();
    private readonly MediaArtAndLyricsProvider _mediaArtLyrics = new();
    private readonly AiQuotaSensorProvider _aiQuota = new();
    private readonly LightweightFpsProvider _fpsProvider = new();
    private volatile bool _disposed;

    public SensorSnapshot Current => Volatile.Read(ref _current);

    public int LyricsOffsetMs
    {
        get => _mediaArtLyrics.LyricsOffsetMs;
        set => _mediaArtLyrics.LyricsOffsetMs = value;
    }

    public void SetWeatherLocation(string? city, double? latitude, double? longitude) =>
        _weatherAndNet.ConfigureLocation(city, latitude, longitude);

    public void Start(int pollIntervalMs = 1000)
    {
        if (_disposed || _pollTask != null)
            return;

        InitNvml();
        InitLhm();
        _fftProvider.Start();
        _fpsProvider.Start(enableEtw: IsCurrentProcessElevated());
        SampleNetworkDelta(out _, out _); // Prime baseline
        SampleOnce();

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _pollTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(250, pollIntervalMs)));
            try
            {
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    SampleOnce();
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
        }, token);
    }

    private void InitNvml()
    {
        try
        {
            _nvmlDevices.Clear();
            if (NvmlNative.nvmlInit_v2() == 0)
            {
                _nvmlAvailable = true;
                uint count = 1;
                if (NvmlNative.nvmlDeviceGetCount_v2(out uint detected) == 0 && detected > 0)
                    count = Math.Min(detected, 4u);

                var nameBuf = new byte[96];
                for (uint i = 0; i < count; i++)
                {
                    if (NvmlNative.nvmlDeviceGetHandleByIndex_v2(i, out IntPtr dev) == 0 && dev != IntPtr.Zero)
                    {
                        string name = $"NVIDIA GPU {i + 1}";
                        if (NvmlNative.nvmlDeviceGetName(dev, nameBuf, (uint)nameBuf.Length) == 0)
                        {
                            int nul = Array.IndexOf(nameBuf, (byte)0);
                            string parsed = Encoding.UTF8.GetString(nameBuf, 0, nul >= 0 ? nul : nameBuf.Length).Trim();
                            if (!string.IsNullOrEmpty(parsed))
                                name = parsed;
                        }
                        _nvmlDevices.Add((dev, name));
                    }
                }
            }
        }
        catch
        {
            _nvmlAvailable = false;
            _nvmlDevices.Clear();
        }
    }

    private void InitLhm()
    {
        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsMemoryEnabled = true,
                IsGpuEnabled = true,
                IsMotherboardEnabled = false,
                IsStorageEnabled = false,
                IsNetworkEnabled = false,
                IsControllerEnabled = false,
                IsPsuEnabled = false,
                IsBatteryEnabled = false
            };
            computer.Open();
            foreach (var hw in computer.Hardware)
                DisableSensorHistory(hw);
            _computer = computer;
        }
        catch
        {
            _computer = null;
        }
    }

    private static void DisableSensorHistory(IHardware hw)
    {
        foreach (var sensor in hw.Sensors)
            sensor.ValuesTimeWindow = TimeSpan.Zero;
        foreach (var sub in hw.SubHardware)
            DisableSensorHistory(sub);
    }

    public void SampleOnce()
    {
        double cpuTemp = 0, cpuUsage = 0, cpuFreq = 0, cpuPower = 0, cpuVolt = 0;
        double memPct = 0, memUsedGb = 0, memFreeGb = 0, memTotalGb = 0;
        var gpuReadings = new List<GpuSensorReading>(4);

        if (_nvmlAvailable && _nvmlDevices.Count > 0)
        {
            foreach (var (dev, devName) in _nvmlDevices)
            {
                double gTemp = 0, gUsage = 0, gFreq = 0, gPower = 0, gMemLoad = 0;
                double gMemFreq = 0, gMemUsedGb = 0, gMemTotalGb = 0, gFan = 0;
                try
                {
                    if (NvmlNative.nvmlDeviceGetTemperature(dev, 0, out uint t) == 0)
                        gTemp = t;
                    if (NvmlNative.nvmlDeviceGetUtilizationRates(dev, out var util) == 0)
                        gUsage = util.gpu;
                    if (NvmlNative.nvmlDeviceGetPowerUsage(dev, out uint mw) == 0)
                        gPower = mw / 1000.0;
                    if (NvmlNative.nvmlDeviceGetClockInfo(dev, 0, out uint mhz) == 0)
                        gFreq = mhz;
                    if (NvmlNative.nvmlDeviceGetClockInfo(dev, 2, out uint memMhz) == 0)
                        gMemFreq = memMhz;
                    if (NvmlNative.nvmlDeviceGetMemoryInfo(dev, out var mem) == 0 && mem.total > 0)
                    {
                        gMemLoad = (mem.used * 100.0) / mem.total;
                        gMemUsedGb = mem.used / (1024.0 * 1024.0 * 1024.0);
                        gMemTotalGb = mem.total / (1024.0 * 1024.0 * 1024.0);
                    }
                    if (NvmlNative.nvmlDeviceGetFanSpeed(dev, out uint fanPct) == 0)
                        gFan = fanPct;
                }
                catch
                {
                    // Ignore transient NVML read errors.
                }

                gpuReadings.Add(new GpuSensorReading(
                    devName, gTemp, gUsage, gFreq, gPower, gMemLoad, gMemFreq, gMemUsedGb, gMemTotalGb, gFan));
            }
        }

        if (_computer != null)
        {
            try
            {
                int cpuTempRank = int.MaxValue;
                int cpuPowerRank = int.MaxValue;

                foreach (var hw in _computer.Hardware)
                {
                    try
                    {
                        hw.Update();
                        DisableSensorHistory(hw);
                    }
                    catch
                    {
                        continue;
                    }
                    if (hw.HardwareType == HardwareType.Cpu)
                    {
                        foreach (var s in hw.Sensors)
                        {
                            if (!s.Value.HasValue) continue;
                            float v = s.Value.Value;

                            switch (s.SensorType)
                            {
                                case SensorType.Temperature when v > 0:
                                {
                                    int rank = GetCpuTempPriority(s.Name);
                                    if (rank < cpuTempRank)
                                    {
                                        cpuTempRank = rank;
                                        cpuTemp = v;
                                    }
                                    break;
                                }
                                case SensorType.Load when s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase):
                                    cpuUsage = v;
                                    break;
                                case SensorType.Clock when !s.Name.Contains("Bus", StringComparison.OrdinalIgnoreCase):
                                    if (s.Name.Contains("Core #1", StringComparison.OrdinalIgnoreCase) || cpuFreq == 0)
                                        cpuFreq = v;
                                    break;
                                case SensorType.Power when v > 0:
                                {
                                    int rank = GetCpuPowerPriority(s.Name);
                                    if (rank < cpuPowerRank)
                                    {
                                        cpuPowerRank = rank;
                                        cpuPower = v;
                                    }
                                    break;
                                }
                                case SensorType.Voltage when cpuVolt == 0 && v > 0:
                                    cpuVolt = v;
                                    break;
                            }
                        }
                    }
                    else if (hw.HardwareType == HardwareType.Memory)
                    {
                        foreach (var s in hw.Sensors)
                        {
                            if (!s.Value.HasValue) continue;
                            if (s.SensorType == SensorType.Load && s.Name.Equals("Memory", StringComparison.OrdinalIgnoreCase))
                                memPct = s.Value.Value;
                            else if (s.SensorType == SensorType.Data && s.Name.Equals("Memory Used", StringComparison.OrdinalIgnoreCase))
                                memUsedGb = s.Value.Value;
                        }
                    }
                    else if ((hw.HardwareType == HardwareType.GpuNvidia && _nvmlDevices.Count == 0) ||
                             hw.HardwareType == HardwareType.GpuAmd ||
                             hw.HardwareType == HardwareType.GpuIntel)
                    {
                        double gTemp = 0, gUsage = 0, gFreq = 0, gPower = 0, gMemLoad = 0;
                        double gMemFreq = 0, gMemUsedGb = 0, gMemTotalGb = 0, gFan = 0;

                        foreach (var s in hw.Sensors)
                        {
                            if (!s.Value.HasValue) continue;
                            float v = s.Value.Value;
                            switch (s.SensorType)
                            {
                                case SensorType.Temperature when gTemp == 0 && v > 0:
                                    gTemp = v;
                                    break;
                                case SensorType.Load when s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase):
                                    gUsage = v;
                                    break;
                                case SensorType.Load when s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase):
                                    gMemLoad = v;
                                    break;
                                case SensorType.Power when gPower == 0 && v > 0:
                                    gPower = v;
                                    break;
                                case SensorType.Clock when s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase):
                                    gFreq = v;
                                    break;
                                case SensorType.Clock when s.Name.Contains("Memory", StringComparison.OrdinalIgnoreCase):
                                    gMemFreq = v;
                                    break;
                                case SensorType.SmallData when s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase):
                                    gMemUsedGb = v / 1024.0;
                                    break;
                                case SensorType.SmallData when s.Name.Contains("Memory Total", StringComparison.OrdinalIgnoreCase):
                                    gMemTotalGb = v / 1024.0;
                                    break;
                                case SensorType.Control when s.Name.Contains("Fan", StringComparison.OrdinalIgnoreCase):
                                    gFan = v;
                                    break;
                            }
                        }

                        if (gMemLoad <= 0 && gMemTotalGb > 0)
                            gMemLoad = Math.Clamp(gMemUsedGb * 100.0 / gMemTotalGb, 0.0, 100.0);

                        gpuReadings.Add(new GpuSensorReading(
                            hw.Name, gTemp, gUsage, gFreq, gPower, gMemLoad, gMemFreq, gMemUsedGb, gMemTotalGb, gFan));
                    }
                }
            }
            catch
            {
                // Ignore LHM transient errors.
            }
        }

        if (cpuTemp <= 0)
        {
            double tzTemp = TryReadAcpiThermalZoneCelsius();
            if (tzTemp > 0)
                cpuTemp = tzTemp;
        }

        var memStatus = MemoryStatusEx.Query();
        if (memStatus.dwMemoryLoad > 0)
        {
            memTotalGb = memStatus.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
            memFreeGb = memStatus.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            if (memPct <= 0)
            {
                memPct = memStatus.dwMemoryLoad;
                memUsedGb = memTotalGb - memFreeGb;
            }
        }

        SampleDiskInfoIfDue();
        SampleNetworkDelta(out double netUpKbps, out double netDownKbps);
        _weatherAndNet.TriggerRefreshIfDue();
        _aiQuota.SampleIfDue();
        _systemStatus.Sample(
            out double volumePct,
            out bool isMuted,
            out float audioPeak,
            out bool numLockOn,
            out bool capsLockOn,
            out bool netConnected,
            out string songTitle,
            out string artist);
        float[]? fftBands = _fftProvider.GetBandsCopy(out float fftPeak);
        if (fftPeak > audioPeak)
            audioPeak = fftPeak;
        _mediaArtLyrics.UpdateAndGet(artist, songTitle, out byte[]? albumArtBytes, out string currentLyric);

        IdleDetector.GetForegroundProcessInfo(out uint fgPid, out string fgName);
        bool isGameCandidate = fgPid > 0 && !GameProfileMatcher.IsExcludedBrowserOrShell(fgName);
        double fps = _fpsProvider.SampleFps(fgPid, isGameCandidate);

        var primaryGpu = gpuReadings.Count > 0 ? gpuReadings[0] : null;
        var extraGpus = gpuReadings.Count > 1 ? gpuReadings.Skip(1).ToArray() : [];

        Volatile.Write(ref _current, new SensorSnapshot
        {
            CpuTemp = cpuTemp,
            CpuUsage = cpuUsage,
            CpuFrequencyMhz = cpuFreq,
            CpuPowerW = cpuPower,
            CpuVoltageV = cpuVolt,
            GpuName = primaryGpu?.Name ?? string.Empty,
            GpuTemp = primaryGpu?.Temp ?? 0,
            GpuUsage = primaryGpu?.Usage ?? 0,
            GpuFrequencyMhz = primaryGpu?.FrequencyMhz ?? 0,
            GpuPowerW = primaryGpu?.PowerW ?? 0,
            GpuMemoryLoad = primaryGpu?.MemoryLoad ?? 0,
            GpuMemoryFreqMhz = primaryGpu?.MemoryFreqMhz ?? 0,
            GpuMemoryUsedGb = primaryGpu?.MemoryUsedGb ?? 0,
            GpuMemoryTotalGb = primaryGpu?.MemoryTotalGb ?? 0,
            GpuFanPct = primaryGpu?.FanPct ?? 0,
            AdditionalGpus = extraGpus,
            Fps = fps,
            MemoryUsagePct = memPct,
            MemoryUsedGb = memUsedGb,
            MemoryFreeGb = memFreeGb,
            MemoryTotalGb = memTotalGb,
            DiskUsagePct = _diskUsagePct,
            DiskUsedGb = _diskUsedGb,
            DiskFreeGb = _diskFreeGb,
            DiskTotalGb = _diskTotalGb,
            DiskCUsagePct = _diskCUsagePct,
            DiskDUsagePct = _diskDUsagePct,
            NetUpKbps = netUpKbps,
            NetDownKbps = netDownKbps,
            PingMs = _weatherAndNet.PingMs,
            HasWeather = _weatherAndNet.HasWeather,
            WeatherTempC = _weatherAndNet.WeatherTempC,
            WeatherFeelsLikeC = _weatherAndNet.WeatherFeelsLikeC,
            WeatherHumidityPct = _weatherAndNet.WeatherHumidityPct,
            WeatherHighC = _weatherAndNet.WeatherHighC,
            WeatherLowC = _weatherAndNet.WeatherLowC,
            WeatherDescription = _weatherAndNet.WeatherDescription,
            WeatherCity = _weatherAndNet.WeatherCity,
            AiClaudePct = _aiQuota.ClaudePct,
            AiCodexPct = _aiQuota.CodexPct,
            AiGeminiPct = _aiQuota.GeminiPct,
            AiActiveTasks = _aiQuota.ActiveTasks,
            VolumePct = volumePct,
            IsMuted = isMuted,
            AudioPeak = audioPeak,
            AudioBands = fftBands,
            AlbumArtBytes = albumArtBytes,
            CurrentLyricLine = currentLyric,
            NumLockOn = numLockOn,
            CapsLockOn = capsLockOn,
            NetworkConnected = netConnected,
            SongTitle = songTitle,
            Artist = artist,
            Now = DateTime.Now
        });
    }

    private static int GetCpuTempPriority(string name)
    {
        if (name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Contains("Package", StringComparison.OrdinalIgnoreCase)) return 1;
        if (name.Contains("Core Average", StringComparison.OrdinalIgnoreCase)) return 2;
        if (name.Contains("Core Max", StringComparison.OrdinalIgnoreCase)) return 3;
        if (name.Contains("Tctl", StringComparison.OrdinalIgnoreCase)) return 4;
        if (name.Contains("Core", StringComparison.OrdinalIgnoreCase)) return 5;
        return 10;
    }

    private static int GetCpuPowerPriority(string name)
    {
        if (name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)) return 0;
        if (name.Contains("Package", StringComparison.OrdinalIgnoreCase)) return 1;
        if (name.Contains("Cores", StringComparison.OrdinalIgnoreCase)) return 2;
        return 10;
    }

    private void SampleDiskInfoIfDue()
    {
        long nowMs = Environment.TickCount64;
        if (_lastDiskTickMs > 0 && nowMs - _lastDiskTickMs < 10_000)
            return;
        _lastDiskTickMs = nowMs;

        try
        {
            var root = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var di = new DriveInfo(root);
            if (di.IsReady && di.TotalSize > 0)
            {
                double totalGb = di.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                _diskTotalGb = totalGb;
                _diskFreeGb = freeGb;
                _diskUsedGb = Math.Max(0, totalGb - freeGb);
                _diskUsagePct = Math.Clamp((_diskUsedGb * 100.0) / totalGb, 0, 100);
                _diskCUsagePct = _diskUsagePct;
            }

            var sec = DriveInfo.GetDrives().FirstOrDefault(d =>
                d.DriveType == DriveType.Fixed &&
                d.IsReady &&
                d.TotalSize > 0 &&
                !d.Name.Equals(root, StringComparison.OrdinalIgnoreCase));
            if (sec != null)
            {
                double sTotal = sec.TotalSize / (1024.0 * 1024.0 * 1024.0);
                double sFree = sec.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                _diskDUsagePct = Math.Clamp(((sTotal - sFree) * 100.0) / sTotal, 0, 100);
            }
            else
            {
                _diskDUsagePct = _diskCUsagePct;
            }
        }
        catch { }
    }

    private void SampleNetworkDelta(out double upKbps, out double downKbps)
    {
        upKbps = 0;
        downKbps = 0;
        try
        {
            long sent = 0, recv = 0;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var stats = ni.GetIPv4Statistics();
                sent += stats.BytesSent;
                recv += stats.BytesReceived;
            }

            long nowMs = Environment.TickCount64;
            if (_prevNetTickMs > 0 && nowMs > _prevNetTickMs)
            {
                double dt = (nowMs - _prevNetTickMs) / 1000.0;
                upKbps = Math.Max(0, (sent - _prevNetSent) / 1024.0 / dt);
                downKbps = Math.Max(0, (recv - _prevNetRecv) / 1024.0 / dt);
            }

            _prevNetSent = sent;
            _prevNetRecv = recv;
            _prevNetTickMs = nowMs;
        }
        catch
        {
            // Ignore transient NIC enumeration errors.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { _cts?.Cancel(); } catch { }
        try { _pollTask?.Wait(500); } catch { }
        _cts?.Dispose();

        try { _computer?.Close(); } catch { }
        _computer = null;

        try { _systemStatus.Dispose(); } catch { }
        try { _weatherAndNet.Dispose(); } catch { }
        try { _fftProvider.Dispose(); } catch { }
        try { _mediaArtLyrics.Dispose(); } catch { }
        try { _fpsProvider.Dispose(); } catch { }

        if (_nvmlAvailable)
        {
            try { NvmlNative.nvmlShutdown(); } catch { }
            _nvmlAvailable = false;
            _nvmlDevices.Clear();
        }

        if (_pdhQuery != IntPtr.Zero)
        {
            try { PdhNative.PdhCloseQuery(_pdhQuery); } catch { }
            _pdhQuery = IntPtr.Zero;
            _pdhCounter = IntPtr.Zero;
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private static class NvmlNative
    {
        private const string Dll = "nvml.dll";

        [StructLayout(LayoutKind.Sequential)]
        public struct NvmlUtilization
        {
            public uint gpu;
            public uint memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct NvmlMemory
        {
            public ulong total;
            public ulong free;
            public ulong used;
        }

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlInit_v2();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlShutdown();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint powerMw);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint clockMhz);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speedPct);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

        public static MemoryStatusEx Query()
        {
            var s = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            GlobalMemoryStatusEx(ref s);
            return s;
        }
    }

    private IntPtr _pdhQuery;
    private IntPtr _pdhCounter;
    private bool _pdhInitAttempted;

    private double TryReadAcpiThermalZoneCelsius()
    {
        try
        {
            if (!_pdhInitAttempted)
            {
                _pdhInitAttempted = true;
                if (PdhNative.PdhOpenQueryW(null, IntPtr.Zero, out _pdhQuery) == 0)
                {
                    if (PdhNative.PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(\_TZ.TZ00)\High Precision Temperature", IntPtr.Zero, out _pdhCounter) != 0)
                    {
                        PdhNative.PdhAddEnglishCounterW(_pdhQuery, @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out _pdhCounter);
                    }
                    PdhNative.PdhCollectQueryData(_pdhQuery);
                }
            }

            if (_pdhQuery != IntPtr.Zero && _pdhCounter != IntPtr.Zero &&
                PdhNative.PdhCollectQueryData(_pdhQuery) == 0 &&
                PdhNative.PdhGetFormattedCounterValue(_pdhCounter, 0x00000200, out _, out var val) == 0 &&
                val.CStatus == 0 && val.DoubleValue > 2000)
            {
                return (val.DoubleValue - 2731.5) / 10.0;
            }
        }
        catch
        {
            // Non-fatal fallback
        }
        return 0;
    }

    private static class PdhNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct PdhFmtCounterValue
        {
            public uint CStatus;
            public double DoubleValue;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern int PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern int PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

        [DllImport("pdh.dll")]
        public static extern int PdhCollectQueryData(IntPtr hQuery);

        [DllImport("pdh.dll")]
        public static extern int PdhGetFormattedCounterValue(IntPtr hCounter, uint dwFormat, out uint lpdwType, out PdhFmtCounterValue pValue);

        [DllImport("pdh.dll")]
        public static extern int PdhCloseQuery(IntPtr hQuery);
    }
}
