using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DynamicIsland.Services;

internal enum FpsStatus
{
    Stopped,
    Running,
    NeedsPermission,
    Error,
}

/// <summary>
/// v3.6.0: Anti-cheat-safe real FPS reader using read-only Windows ETW (DXGI / D3D9 / DxgKrnl present events),
/// the same mechanism used by PresentMon. No DLL injection, no hooks, no game memory access.
/// Requires either Administrator privileges or membership in the "Performance Log Users" group;
/// otherwise degrades cleanly to NeedsPermission and the HUD displays "FPS —".
/// </summary>
internal sealed class FpsMonitor : IDisposable
{
    private const string SessionName = "CapsuleFpsEtw";
    private const uint ERROR_SUCCESS = 0;
    private const uint ERROR_ACCESS_DENIED = 5;
    private const uint ERROR_ALREADY_EXISTS = 183;
    private const uint WNODE_FLAG_TRACED_GUID = 0x00020000;
    private const uint EVENT_TRACE_REAL_TIME_MODE = 0x00000100;
    private const uint PROCESS_TRACE_MODE_REAL_TIME = 0x00000100;
    private const uint PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
    private const uint EVENT_CONTROL_CODE_ENABLE_PROVIDER = 1;
    private const uint EVENT_TRACE_CONTROL_STOP = 1;

    private static readonly Guid DxgiProvider = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9Provider = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProvider = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    private readonly object _gate = new();
    private readonly ConcurrentQueue<long> _frames = new();
    private readonly double _qpcFreq = Stopwatch.Frequency;

    private ulong _sessionHandle;
    private ulong _traceHandle = ulong.MaxValue;
    private Thread? _thread;
    private EventRecordCallback? _callbackPin;
    private volatile int _targetPid;
    private volatile bool _running;

    public FpsStatus Status { get; private set; } = FpsStatus.Stopped;

    public void SetTargetPid(int pid)
    {
        if (_targetPid == pid) return;
        _targetPid = pid;
        while (_frames.TryDequeue(out _)) { }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_running || Status == FpsStatus.NeedsPermission) return;
            StopSessionByName();

            var props = AllocProperties(out var propsPtr);
            try
            {
                uint err = StartTraceW(out _sessionHandle, SessionName, propsPtr);
                if (err == ERROR_ALREADY_EXISTS)
                {
                    StopSessionByName();
                    err = StartTraceW(out _sessionHandle, SessionName, propsPtr);
                }
                if (err == ERROR_ACCESS_DENIED)
                {
                    Status = FpsStatus.NeedsPermission;
                    return;
                }
                if (err != ERROR_SUCCESS)
                {
                    Status = FpsStatus.Error;
                    return;
                }
            }
            finally
            {
                Marshal.FreeHGlobal(propsPtr);
            }

            // Enable DXGI and D3D9 present providers (level 4 = informational).
            EnableTraceEx2(_sessionHandle, ref UnsafeGuid(DxgiProvider), EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, 0, 0, 0, IntPtr.Zero);
            EnableTraceEx2(_sessionHandle, ref UnsafeGuid(D3d9Provider), EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, 0, 0, 0, IntPtr.Zero);
            EnableTraceEx2(_sessionHandle, ref UnsafeGuid(DxgKrnlProvider), EVENT_CONTROL_CODE_ENABLE_PROVIDER, 4, 0x0000000000000040, 0, 0, IntPtr.Zero);

            _callbackPin = OnEventRecord;
            var logfile = new EVENT_TRACE_LOGFILEW
            {
                LoggerName = SessionName,
                ProcessTraceMode = PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD,
                EventRecordCallback = _callbackPin,
            };

            _traceHandle = OpenTraceW(ref logfile);
            if (_traceHandle == ulong.MaxValue || _traceHandle == 0)
            {
                StopSessionByName();
                Status = FpsStatus.Error;
                return;
            }

            _running = true;
            Status = FpsStatus.Running;
            _thread = new Thread(ConsumeLoop) { IsBackground = true, Name = "DI.FpsEtw" };
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _running = false;
            if (_traceHandle != ulong.MaxValue && _traceHandle != 0)
            {
                try { CloseTrace(_traceHandle); } catch { }
                _traceHandle = ulong.MaxValue;
            }
            if (_sessionHandle != 0)
            {
                StopSessionByName();
                _sessionHandle = 0;
            }
            while (_frames.TryDequeue(out _)) { }
            if (Status == FpsStatus.Running) Status = FpsStatus.Stopped;
        }
    }

    /// <summary>Returns the real measured FPS for the current target PID over the last 1 second, or null if unavailable.</summary>
    public int? ReadFps()
    {
        if (Status != FpsStatus.Running || _targetPid == 0) return null;
        long now = Stopwatch.GetTimestamp();
        long cutoff = now - (long)_qpcFreq;
        while (_frames.TryPeek(out var oldest) && oldest < cutoff)
            _frames.TryDequeue(out _);
        int count = _frames.Count;
        return count > 0 ? count : null;
    }

    private void ConsumeLoop()
    {
        try
        {
            var handles = new[] { _traceHandle };
            ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
    }

    private void OnEventRecord(ref EVENT_RECORD record)
    {
        int target = _targetPid;
        if (target == 0 || (int)record.EventHeader.ProcessId != target) return;

        ushort id = record.EventHeader.EventDescriptor.Id;
        var provider = record.EventHeader.ProviderId;
        bool isPresent =
            (provider == DxgiProvider && (id == 42 || id == 55)) ||   // Present_Start / PresentMultiplaneOverlay_Start
            (provider == D3d9Provider && id == 1) ||                  // D3D9 Present_Start
            (provider == DxgKrnlProvider && id == 184);               // DxgKrnl Present (fallback for Vulkan/OpenGL/D3D12)

        if (isPresent)
            _frames.Enqueue(Stopwatch.GetTimestamp());
    }

    private static Guid _tmpGuid;
    private static ref Guid UnsafeGuid(Guid g) { _tmpGuid = g; return ref _tmpGuid; }

    private static int AllocProperties(out IntPtr ptr)
    {
        int structSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        int nameBytes = (SessionName.Length + 1) * 2;
        int total = structSize + nameBytes + 64;
        ptr = Marshal.AllocHGlobal(total);
        Marshal.Copy(new byte[total], 0, ptr, total);
        var p = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new WNODE_HEADER
            {
                BufferSize = (uint)total,
                Flags = WNODE_FLAG_TRACED_GUID,
                ClientContext = 1, // QPC clock
            },
            BufferSize = 64,
            MinimumBuffers = 4,
            MaximumBuffers = 16,
            LogFileMode = EVENT_TRACE_REAL_TIME_MODE,
            FlushTimer = 1,
            LoggerNameOffset = (uint)structSize,
        };
        Marshal.StructureToPtr(p, ptr, false);
        return total;
    }

    private static void StopSessionByName()
    {
        AllocProperties(out var ptr);
        try { ControlTraceW(0, SessionName, ptr, EVENT_TRACE_CONTROL_STOP); }
        catch { }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    public void Dispose() => Stop();

    // ---------- Win32 ETW P/Invoke ----------

    private delegate void EventRecordCallback(ref EVENT_RECORD eventRecord);

    [StructLayout(LayoutKind.Sequential)]
    private struct WNODE_HEADER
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
    private struct EVENT_TRACE_PROPERTIES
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

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_DESCRIPTOR
    {
        public ushort Id;
        public byte Version;
        public byte Channel;
        public byte Level;
        public byte Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_HEADER
    {
        public ushort Size;
        public ushort HeaderType;
        public ushort Flags;
        public ushort EventProperty;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ETW_BUFFER_CONTEXT
    {
        public byte ProcessorNumber;
        public byte Alignment;
        public ushort LoggerId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
        public ETW_BUFFER_CONTEXT BufferContext;
        public ushort ExtendedDataCount;
        public ushort UserDataLength;
        public IntPtr ExtendedData;
        public IntPtr UserData;
        public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct EVENT_TRACE_LOGFILEW
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string? LogFileName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? LoggerName;
        public long CurrentTime;
        public uint BuffersRead;
        public uint ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize;
        public uint Filled;
        public uint EventsLost;
        public EventRecordCallback? EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE
    {
        public EVENT_TRACE_HEADER Header;
        public uint InstanceId;
        public uint ParentInstanceId;
        public Guid ParentGuid;
        public IntPtr MofData;
        public uint MofLength;
        public uint BufferContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EVENT_TRACE_HEADER
    {
        public ushort Size;
        public ushort FieldTypeFlags;
        public uint Version;
        public uint ThreadId;
        public uint ProcessId;
        public long TimeStamp;
        public Guid Guid;
        public ulong ProcessorTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACE_LOGFILE_HEADER
    {
        public uint BufferSize;
        public uint Version;
        public uint ProviderVersion;
        public uint NumberOfProcessors;
        public long EndTime;
        public uint TimerResolution;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint BuffersWritten;
        public Guid LogInstanceGuid;
        public IntPtr LoggerName;
        public IntPtr LogFileName;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 172)] public byte[] TimeZone;
        public long BootTime;
        public long PerfFreq;
        public long StartTime;
        public uint ReservedFlags;
        public uint BuffersLost;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint StartTraceW(out ulong sessionHandle, string instanceName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ControlTraceW(ulong sessionHandle, string instanceName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong traceHandle, ref Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, IntPtr enableParameters);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong traceHandle);
}
