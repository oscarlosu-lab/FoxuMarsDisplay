using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace FoxuMarsDisplay.Core.Sensors;

/// <summary>
/// Tiered low-overhead Windows frame-rate reader:
/// 1. RTSS Shared Memory v2 (zero-elevation, sub-millisecond)
/// 2. Optional native DXGI ETW real-time trace (elevated-only, ~10x lower CPU than PresentMon)
/// 3. DWM composition frame delta fallback for non-browser foreground apps
/// </summary>
public sealed class LightweightFpsProvider : IDisposable
{
    private const string EtwSessionName = "FoxuMarsDisplay_DXGI_FPS";
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");

    private const uint RtssSignature = 0x52545353; // "RTSS"
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceRealTimeMode = 0x00000100;
    private const uint ProcessTraceModeRealTime = 0x00000100;
    private const uint ProcessTraceModeEventRecord = 0x10000000;
    private const uint EventControlCodeEnableProvider = 1;
    private const ulong InvalidTraceHandle = ulong.MaxValue;

    private readonly object _etwLock = new();
    private ulong _etwSessionHandle;
    private ulong _etwTraceHandle = InvalidTraceHandle;
    private Task? _etwTask;
    private EtwNative.EventRecordCallback? _etwCallback;
    private int _targetPid;
    private long _etwFrameCount;
    private long _lastEtwSampleTickMs;
    private long _lastDwmFrames;
    private long _lastDwmTickMs;
    private uint _lastDwmPid;
    private double _smoothedFps;
    private bool _etwStarted;
    private volatile bool _disposed;

    public bool IsEtwActive => _etwStarted;

    public void Start(bool enableEtw = false)
    {
        if (_disposed || !enableEtw || _etwStarted || !OperatingSystem.IsWindows())
            return;

        lock (_etwLock)
        {
            if (_etwStarted || _disposed)
                return;

            try
            {
                StopStaleEtwSession();

                int propsSize = Marshal.SizeOf<EtwNative.EVENT_TRACE_PROPERTIES>() + 512;
                IntPtr propsPtr = Marshal.AllocHGlobal(propsSize);
                try
                {
                    ZeroMemory(propsPtr, propsSize);
                    var props = new EtwNative.EVENT_TRACE_PROPERTIES
                    {
                        Wnode = new EtwNative.WNODE_HEADER
                        {
                            BufferSize = (uint)propsSize,
                            Flags = 0x00020000 // WNODE_FLAG_TRACED_GUID
                        },
                        LogFileMode = EventTraceRealTimeMode,
                        LoggerNameOffset = (uint)Marshal.SizeOf<EtwNative.EVENT_TRACE_PROPERTIES>()
                    };
                    Marshal.StructureToPtr(props, propsPtr, false);

                    uint startStatus = EtwNative.StartTraceW(out ulong sessionHandle, EtwSessionName, propsPtr);
                    if (startStatus != 0)
                        return;

                    _etwSessionHandle = sessionHandle;
                    uint enableStatus = EtwNative.EnableTraceEx2(
                        sessionHandle,
                        DxgiProviderGuid,
                        EventControlCodeEnableProvider,
                        level: 4, // TRACE_LEVEL_INFORMATION
                        matchAnyKeyword: 0,
                        matchAllKeyword: 0,
                        timeout: 0,
                        enableParameters: IntPtr.Zero);
                    if (enableStatus != 0)
                    {
                        EtwNative.ControlTraceW(sessionHandle, null, propsPtr, EventTraceControlStop);
                        _etwSessionHandle = 0;
                        return;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(propsPtr);
                }

                _etwCallback = OnEtwEventRecord;
                var logFile = new EtwNative.EVENT_TRACE_LOGFILEW
                {
                    LoggerName = EtwSessionName,
                    ProcessTraceMode = ProcessTraceModeRealTime | ProcessTraceModeEventRecord,
                    EventRecordCallback = _etwCallback
                };

                ulong traceHandle = EtwNative.OpenTraceW(ref logFile);
                if (traceHandle == InvalidTraceHandle)
                {
                    StopStaleEtwSession();
                    _etwSessionHandle = 0;
                    return;
                }

                _etwTraceHandle = traceHandle;
                _etwStarted = true;
                _lastEtwSampleTickMs = Environment.TickCount64;
                _etwTask = Task.Run(() =>
                {
                    try
                    {
                        ulong[] handles = [traceHandle];
                        EtwNative.ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
                    }
                    catch
                    {
                        // Trace closed during shutdown.
                    }
                });
            }
            catch
            {
                _etwStarted = false;
            }
        }
    }

    public double SampleFps(uint foregroundPid, bool isGameCandidate)
    {
        if (_disposed)
            return 0;

        Volatile.Write(ref _targetPid, isGameCandidate ? unchecked((int)foregroundPid) : 0);

        if (!isGameCandidate || foregroundPid == 0)
        {
            _smoothedFps = 0;
            _lastDwmPid = 0;
            _lastDwmFrames = 0;
            Interlocked.Exchange(ref _etwFrameCount, 0);
            return 0;
        }

        // Tier 1: RTSS Shared Memory v2 (zero-elevation, sub-ms)
        if (TryReadRtssSharedMemoryV2(foregroundPid, out double rtssFps) && rtssFps > 0)
        {
            _smoothedFps = Smooth(_smoothedFps, rtssFps);
            return _smoothedFps;
        }

        // Tier 2: Native DXGI ETW (elevated-only)
        if (_etwStarted)
        {
            long nowMs = Environment.TickCount64;
            long prevMs = Interlocked.Exchange(ref _lastEtwSampleTickMs, nowMs);
            long frames = Interlocked.Exchange(ref _etwFrameCount, 0);
            double dt = (nowMs - prevMs) / 1000.0;
            double etwFps = ComputeFpsFromDelta(frames, dt);
            if (etwFps > 0)
            {
                _smoothedFps = Smooth(_smoothedFps, etwFps);
                return _smoothedFps;
            }
        }

        // Tier 3: DWM composition frame delta fallback (non-browser foreground apps)
        if (TrySampleDwmFps(foregroundPid, out double dwmFps) && dwmFps > 0)
        {
            _smoothedFps = Smooth(_smoothedFps, dwmFps);
            return _smoothedFps;
        }

        _smoothedFps *= 0.5;
        if (_smoothedFps < 1.0) _smoothedFps = 0;
        return _smoothedFps;
    }

    public static double ComputeFpsFromDelta(long framesDelta, double elapsedSeconds)
    {
        if (framesDelta <= 0 || elapsedSeconds <= 0.05 || !double.IsFinite(elapsedSeconds))
            return 0;
        return Math.Clamp(framesDelta / elapsedSeconds, 0.0, 1000.0);
    }

    public static bool TryReadRtssSharedMemoryV2(uint targetPid, out double fps)
    {
        fps = 0;
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var mmf = MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2", MemoryMappedFileRights.Read);
            using var view = mmf.CreateViewStream(0, 0, MemoryMappedFileAccess.Read);
            int maxRead = (int)Math.Min(view.Length, 256 * 1024);
            if (maxRead < 32)
                return false;

            byte[] buffer = new byte[maxRead];
            int total = 0;
            while (total < maxRead)
            {
                int n = view.Read(buffer, total, maxRead - total);
                if (n <= 0) break;
                total += n;
            }

            return TryParseRtssSharedMemoryV2(buffer.AsSpan(0, total), targetPid, out fps);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Pure parser for RivaTuner Statistics Server shared memory v2 header &amp; app entries.
    /// </summary>
    public static bool TryParseRtssSharedMemoryV2(ReadOnlySpan<byte> data, uint targetPid, out double fps)
    {
        fps = 0;
        if (data.Length < 32)
            return false;

        uint signature = BitConverter.ToUInt32(data[0..4]);
        uint version = BitConverter.ToUInt32(data[4..8]);
        if (signature != RtssSignature || version < 0x00020000)
            return false;

        uint appEntrySize = BitConverter.ToUInt32(data[8..12]);
        uint appArrOffset = BitConverter.ToUInt32(data[12..16]);
        uint appArrSize = BitConverter.ToUInt32(data[16..20]);

        if (appEntrySize < 280 || appArrSize == 0 || appArrSize > 512)
            return false;

        double bestFallbackFps = 0;
        uint bestTime1 = 0;

        for (uint i = 0; i < appArrSize; i++)
        {
            long offset = (long)appArrOffset + (long)i * appEntrySize;
            if (offset < 0 || offset + 280 > data.Length)
                break;

            var entry = data.Slice((int)offset, (int)Math.Min(appEntrySize, data.Length - offset));
            uint pid = BitConverter.ToUInt32(entry[0..4]);
            if (pid == 0)
                continue;

            // Offsets in RTSS_SHARED_MEMORY_APP_ENTRY:
            //   0: dwProcessID (4)
            //   4: szName (260)
            // 264: dwFlags (4)
            // 268: dwTime0 (4)
            // 272: dwTime1 (4)
            // 276: dwFrames (4)
            uint time0 = BitConverter.ToUInt32(entry[268..272]);
            uint time1 = BitConverter.ToUInt32(entry[272..276]);
            uint frames = BitConverter.ToUInt32(entry[276..280]);

            double candidateFps = 0;
            if (time1 > time0 && frames > 0)
                candidateFps = Math.Clamp(1000.0 * frames / (time1 - time0), 0.0, 1000.0);

            if (targetPid != 0 && pid == targetPid)
            {
                if (candidateFps > 0)
                {
                    fps = candidateFps;
                    return true;
                }
                return false;
            }

            if (targetPid == 0 && candidateFps > 0 && time1 >= bestTime1)
            {
                bestTime1 = time1;
                bestFallbackFps = candidateFps;
            }
        }

        if (targetPid == 0 && bestFallbackFps > 0)
        {
            fps = bestFallbackFps;
            return true;
        }

        return false;
    }

    private bool TrySampleDwmFps(uint pid, out double fps)
    {
        fps = 0;
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var info = new DwmNative.DWM_TIMING_INFO { cbSize = Marshal.SizeOf<DwmNative.DWM_TIMING_INFO>() };
            if (DwmNative.DwmGetCompositionTimingInfo(IntPtr.Zero, ref info) != 0)
                return false;

            long nowMs = Environment.TickCount64;
            long frames = unchecked((long)info.cFramesDisplayed);

            if (_lastDwmPid != pid || _lastDwmTickMs == 0 || frames < _lastDwmFrames)
            {
                _lastDwmPid = pid;
                _lastDwmTickMs = nowMs;
                _lastDwmFrames = frames;
                return false;
            }

            double dt = (nowMs - _lastDwmTickMs) / 1000.0;
            long delta = frames - _lastDwmFrames;
            _lastDwmTickMs = nowMs;
            _lastDwmFrames = frames;

            fps = ComputeFpsFromDelta(delta, dt);
            return fps > 0;
        }
        catch
        {
            return false;
        }
    }

    private void OnEtwEventRecord(IntPtr eventRecordPtr)
    {
        try
        {
            // Minimal fixed-offset read of EVENT_RECORD.EventHeader:
            //   EventHeader.ProcessId at offset 16 (uint32)
            //   EventHeader.EventDescriptor.Id at offset 24 (uint16)
            int target = Volatile.Read(ref _targetPid);
            if (target == 0)
                return;

            ushort eventId = unchecked((ushort)Marshal.ReadInt16(eventRecordPtr, 24));
            if (eventId != 42)
                return;

            int pid = Marshal.ReadInt32(eventRecordPtr, 16);
            if (pid == target)
                Interlocked.Increment(ref _etwFrameCount);
        }
        catch
        {
            // Never throw across native ETW callback boundary.
        }
    }

    private static double Smooth(double previous, double current) =>
        previous <= 0 ? current : previous * 0.6 + current * 0.4;

    private static void StopStaleEtwSession()
    {
        int propsSize = Marshal.SizeOf<EtwNative.EVENT_TRACE_PROPERTIES>() + 512;
        IntPtr propsPtr = Marshal.AllocHGlobal(propsSize);
        try
        {
            ZeroMemory(propsPtr, propsSize);
            var props = new EtwNative.EVENT_TRACE_PROPERTIES
            {
                Wnode = new EtwNative.WNODE_HEADER { BufferSize = (uint)propsSize },
                LoggerNameOffset = (uint)Marshal.SizeOf<EtwNative.EVENT_TRACE_PROPERTIES>()
            };
            Marshal.StructureToPtr(props, propsPtr, false);
            EtwNative.ControlTraceW(0, EtwSessionName, propsPtr, EventTraceControlStop);
        }
        catch
        {
            // Ignore when session does not exist.
        }
        finally
        {
            Marshal.FreeHGlobal(propsPtr);
        }
    }

    private static void ZeroMemory(IntPtr ptr, int size)
    {
        for (int i = 0; i < size; i++)
            Marshal.WriteByte(ptr, i, 0);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        lock (_etwLock)
        {
            if (_etwTraceHandle != InvalidTraceHandle)
            {
                try { EtwNative.CloseTrace(_etwTraceHandle); } catch { }
                _etwTraceHandle = InvalidTraceHandle;
            }

            if (_etwSessionHandle != 0 || _etwStarted)
            {
                StopStaleEtwSession();
                _etwSessionHandle = 0;
            }

            _etwStarted = false;
            try { _etwTask?.Wait(500); } catch { }
            _etwTask = null;
            _etwCallback = null;
        }
    }

    private static class DwmNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct UNSIGNED_RATIO
        {
            public uint uiNumerator;
            public uint uiDenominator;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct DWM_TIMING_INFO
        {
            public int cbSize;
            public UNSIGNED_RATIO rateRefresh;
            public ulong qpcRefreshPeriod;
            public UNSIGNED_RATIO rateCompose;
            public ulong qpcVBlank;
            public ulong cRefresh;
            public uint cDXRefresh;
            public ulong qpcCompose;
            public ulong cFrame;
            public uint cDXPresent;
            public ulong cRefreshFrame;
            public ulong cFrameSubmitted;
            public uint cDXPresentSubmitted;
            public ulong cFrameConfirmed;
            public uint cDXPresentConfirmed;
            public ulong cRefreshConfirmed;
            public uint cDXRefreshConfirmed;
            public ulong cFramesLate;
            public uint cFramesOutstanding;
            public ulong cFrameDisplayed;
            public ulong qpcFrameDisplayed;
            public ulong cRefreshFrameDisplayed;
            public ulong cFrameComplete;
            public ulong qpcFrameComplete;
            public ulong cFramePending;
            public ulong qpcFramePending;
            public ulong cFramesDisplayed;
            public ulong cFramesComplete;
            public ulong cFramesPending;
            public ulong cFramesAvailable;
            public ulong cFramesDropped;
            public ulong cFramesMissed;
            public ulong cRefreshNextDisplayed;
            public ulong cRefreshNextPresented;
            public ulong cRefreshesDisplayed;
            public ulong cRefreshesPresented;
            public ulong cRefreshStarted;
            public ulong cPixelsReceived;
            public ulong cPixelsDrawn;
            public ulong cBuffersEmpty;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DWM_TIMING_INFO pTimingInfo);
    }

    private static class EtwNative
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        public delegate void EventRecordCallback(IntPtr eventRecord);

        [StructLayout(LayoutKind.Sequential)]
        public struct WNODE_HEADER
        {
            public uint BufferSize;
            public uint ProviderId;
            public ulong HistoricalContext;
            public long TimeStamp;
            public Guid Guid;
            public uint ClientContext;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct EVENT_TRACE_PROPERTIES
        {
            public WNODE_HEADER Wnode;
            public uint BufferSize;
            public uint MinimumBuffers;
            public uint MaximumBuffers;
            public uint MaximumFileSize;
            public uint LogFileMode;
            public uint FlushTimer;
            public uint EnableFlags;
            public int AgeLimit;
            public uint NumberOfBuffers;
            public uint FreeBuffers;
            public uint EventsLost;
            public uint BuffersWritten;
            public uint LogBuffersLost;
            public uint RealTimeBuffersLost;
            public IntPtr LoggerThreadId;
            public uint LogFileNameOffset;
            public uint LoggerNameOffset;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct EVENT_TRACE_LOGFILEW
        {
            public string? LogFileName;
            public string? LoggerName;
            public long CurrentTime;
            public uint BuffersRead;
            public uint ProcessTraceMode;
            public IntPtr CurrentEvent_Header;
            public IntPtr CurrentEvent_Header_Pad1;
            public IntPtr CurrentEvent_Header_Pad2;
            public IntPtr CurrentEvent_Header_Pad3;
            public IntPtr CurrentEvent_Header_Pad4;
            public IntPtr CurrentEvent_Header_Pad5;
            public IntPtr CurrentEvent_Header_Pad6;
            public IntPtr CurrentEvent_Header_Pad7;
            public IntPtr CurrentEvent_Header_Pad8;
            public IntPtr CurrentEvent_Header_Pad9;
            public IntPtr CurrentEvent_Header_Pad10;
            public IntPtr CurrentEvent_Header_Pad11;
            public IntPtr CurrentEvent_Header_Pad12;
            public IntPtr CurrentEvent_Header_Pad13;
            public IntPtr BufferCallback;
            public uint BufferSize;
            public uint Filled;
            public uint EventsLost;
            public EventRecordCallback? EventRecordCallback;
            public uint IsKernelTrace;
            public IntPtr Context;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ControlTraceW(ulong sessionHandle, string? sessionName, IntPtr properties, uint controlCode);

        [DllImport("advapi32.dll")]
        public static extern uint EnableTraceEx2(
            ulong traceHandle,
            in Guid providerId,
            uint controlCode,
            byte level,
            ulong matchAnyKeyword,
            ulong matchAllKeyword,
            uint timeout,
            IntPtr enableParameters);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

        [DllImport("advapi32.dll")]
        public static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

        [DllImport("advapi32.dll")]
        public static extern uint CloseTrace(ulong traceHandle);
    }
}
