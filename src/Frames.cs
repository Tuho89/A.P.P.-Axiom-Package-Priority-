using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

sealed class Frames : IDisposable
{
    const string SessionName = "AxiomPackagePriority-Frames";
    const uint TracedGuid = 0x20000, RealTimeMode = 0x100, ControlStop = 1, EnableProvider = 1, ParametersVersion2 = 2, IgnoreKeyword0 = 0x10, FilterTypeEventId = 0x80000200;
    const uint ProcessRealTime = 0x100, ProcessRawTimestamp = 0x1000, ProcessEventRecord = 0x10000000;
    const ulong InvalidTrace = ulong.MaxValue, DxgKrnlPresentAndBase = 0x8000001, DxgKrnlBase = 0x1, RuntimeKeywords = 0x8000000000000002;
    const byte LevelLogAlways = 0, LevelInformation = 4;
    const ushort Header32Bit = 0x20;
    const ushort D3D9PresentStart = 1, D3D9PresentStop = 2;
    const ushort DxgiPresentStart = 42, DxgiPresentStop = 43, DxgiPresentMultiplaneOverlayStart = 55, DxgiPresentMultiplaneOverlayStop = 56;
    const ushort BlitInfo = 166, FlipInfo = 168, PresentHistoryStart = 171, PresentInfo = 184, PresentHistoryDetailedStart = 215, FlipMultiPlaneOverlayInfo = 252;
    const uint DxgiPresentTest = 1, ModelRedirectedGdi = 1, ModelRedirectedComposition = 7;
    const uint DxgiStatusOccluded = 0x087A0001, DxgiStatusNoDesktopAccess = 0x087A0005, DxgiStatusModeChangeInProgress = 0x087A0008, PresentOccluded = 0x08760878;

    static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    sealed class Present
    {
        public int Pid, Tid, DriverTid;
        public bool Runtime, Mode, Token, Seen, Done, Counted;
    }

    readonly EventRecordCallback callback;
    readonly object gate = new();
    readonly Dictionary<int, Present> byThread = [];
    readonly Dictionary<int, List<Present>> byProcess = [];
    readonly Present?[] ring = new Present?[2048];
    readonly Dictionary<(int Pid, long Second), int> seconds = [];
    Dictionary<int, int> counts = [];
    long stamp, newest = long.MinValue;
    int next, disposed;
    ulong session, trace = InvalidTrace;
    IntPtr loggerName;
    Thread? thread;

    internal Frames() => callback = OnEvent;

    public static Frames? Start(out string error, string name = SessionName)
    {
        var frames = new Frames();
        error = frames.Open(name);
        if (error.Length == 0) return frames;
        frames.Dispose();
        return null;
    }

    public Dictionary<int, int> Take()
    {
        lock (gate)
        {
            var taken = counts;
            counts = [];
            return taken;
        }
    }

    public int InSecond(IEnumerable<int> pids, long second)
    {
        lock (gate) return pids.Sum(pid => seconds.GetValueOrDefault((pid, second)));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1) return;
        if (session != 0)
        {
            var properties = Properties();
            ControlTraceW(session, null, ref properties, ControlStop);
        }
        if (trace != InvalidTrace) CloseTrace(trace);
        thread?.Join();
        Marshal.FreeHGlobal(loggerName);
    }

    string Open(string name)
    {
        var properties = Properties();
        ControlTraceW(0, name, ref properties, ControlStop);
        properties = Properties();
        properties.Properties.LogFileMode = RealTimeMode;
        uint status = StartTraceW(out ulong handle, name, ref properties);
        if (status != 0) return "StartTraceW failed, error " + Native.Error((int)status);
        session = handle;
        var source = properties.Properties.Wnode.Guid;
        ulong all = Environment.OSVersion.Version.Build >= 22000 ? DxgKrnlPresentAndBase : DxgKrnlBase;
        string? failed = Enable("Microsoft-Windows-DxgKrnl", DxgKrnl, LevelInformation, DxgKrnlPresentAndBase, all, source, [PresentHistoryStart, BlitInfo, FlipInfo, FlipMultiPlaneOverlayInfo, PresentInfo, PresentHistoryDetailedStart])
            ?? Enable("Microsoft-Windows-DXGI", Dxgi, LevelLogAlways, RuntimeKeywords, RuntimeKeywords, source, [DxgiPresentStart, DxgiPresentStop, DxgiPresentMultiplaneOverlayStart, DxgiPresentMultiplaneOverlayStop])
            ?? Enable("Microsoft-Windows-D3D9", D3D9, LevelLogAlways, RuntimeKeywords, RuntimeKeywords, source, [D3D9PresentStart, D3D9PresentStop]);
        if (failed != null) return failed;
        loggerName = Marshal.StringToHGlobalUni(name);
        var logfile = new EVENT_TRACE_LOGFILEW { LoggerName = loggerName, ProcessTraceMode = ProcessRealTime | ProcessRawTimestamp | ProcessEventRecord, EventRecordCallback = Marshal.GetFunctionPointerForDelegate(callback) };
        trace = OpenTraceW(ref logfile);
        if (trace == InvalidTrace) return "OpenTraceW failed, error " + Native.Error(Marshal.GetLastWin32Error());
        thread = new Thread(() => ProcessTrace([trace], 1, IntPtr.Zero, IntPtr.Zero)) { IsBackground = true, Name = "Frames" };
        thread.Start();
        return "";
    }

    string? Enable(string name, Guid provider, byte level, ulong any, ulong all, Guid source, ushort[] ids)
    {
        int head = Marshal.SizeOf<EVENT_FILTER_DESCRIPTOR>(), size = 4 + 2 * ids.Length;
        IntPtr block = Marshal.AllocHGlobal(head + size);
        try
        {
            Marshal.StructureToPtr(new EVENT_FILTER_DESCRIPTOR { Ptr = (ulong)(block + head), Size = (uint)size, Type = FilterTypeEventId }, block, false);
            Marshal.WriteByte(block, head, 1);
            Marshal.WriteByte(block, head + 1, 0);
            Marshal.WriteInt16(block, head + 2, (short)ids.Length);
            for (int i = 0; i < ids.Length; i++) Marshal.WriteInt16(block, head + 4 + 2 * i, (short)ids[i]);
            var parameters = new ENABLE_TRACE_PARAMETERS { Version = ParametersVersion2, EnableProperty = IgnoreKeyword0, SourceId = source, EnableFilterDesc = block, FilterDescCount = 1 };
            uint status = EnableTraceEx2(session, provider, EnableProvider, level, any, all, 0, parameters);
            return status == 0 ? null : $"EnableTraceEx2 for {name} failed, error {Native.Error((int)status)}";
        }
        finally
        {
            Marshal.FreeHGlobal(block);
        }
    }

    static SessionProperties Properties() => new()
    {
        Properties = new()
        {
            Wnode = new() { BufferSize = (uint)Marshal.SizeOf<SessionProperties>(), Flags = TracedGuid, ClientContext = 1 },
            LoggerNameOffset = (uint)Marshal.OffsetOf<SessionProperties>(nameof(SessionProperties.LoggerName)),
        },
        LoggerName = "",
    };

    internal void OnEvent(ref EVENT_RECORD record)
    {
        ref var header = ref record.EventHeader;
        stamp = header.TimeStamp;
        int pid = (int)header.ProcessId, tid = (int)header.ThreadId, pointer = (header.Flags & Header32Bit) != 0 ? 4 : 8;
        ushort id = header.EventDescriptor.Id;
        if (header.ProviderId == DxgKrnl)
        {
            if (id is PresentHistoryStart or PresentHistoryDetailedStart) History(pid, tid, Field(ref record, 2, 2 * pointer));
            else if (id == BlitInfo) Blit(pid, tid);
            else if (id is FlipInfo or FlipMultiPlaneOverlayInfo) Flip(pid, tid);
            else if (id == PresentInfo) KernelPresent(tid);
        }
        else if (header.ProviderId == Dxgi)
        {
            if (id is DxgiPresentStart or DxgiPresentMultiplaneOverlayStart)
            {
                if ((Field(ref record, 0, pointer) & DxgiPresentTest) == 0) Track(new Present { Pid = pid, Tid = tid, Runtime = true });
            }
            else if (id is DxgiPresentStop or DxgiPresentMultiplaneOverlayStop)
            {
                uint result = Field(ref record, 0, 0);
                Stop(tid, result, result is DxgiStatusOccluded or DxgiStatusModeChangeInProgress or DxgiStatusNoDesktopAccess);
            }
        }
        else if (header.ProviderId == D3D9)
        {
            if (id == D3D9PresentStart) Track(new Present { Pid = pid, Tid = tid, Runtime = true });
            else if (id == D3D9PresentStop)
            {
                uint result = Field(ref record, 0, 0);
                Stop(tid, result, result == PresentOccluded);
            }
        }
    }

    static uint Field(ref EVENT_RECORD record, byte version, int offset) =>
        record.EventHeader.EventDescriptor.Version == version && record.UserDataLength >= offset + 4 ? (uint)Marshal.ReadInt32(record.UserData, offset) : 0;

    void Stop(int tid, uint result, bool hidden)
    {
        if (!byThread.Remove(tid, out var present)) return;
        present.Runtime = true;
        if ((int)result < 0)
        {
            End(present);
            return;
        }
        Count(present);
        if (hidden) End(present);
    }

    void History(int pid, int tid, uint model)
    {
        if (model == ModelRedirectedGdi) return;
        var present = FindOrCreate(pid, tid);
        while (present.Token)
        {
            End(present);
            present = FindOrCreate(pid, tid);
        }
        present.Token = true;
        if (!present.Mode && model == ModelRedirectedComposition)
        {
            End(present);
            return;
        }
        present.Mode = true;
        if (!present.Runtime) Count(present);
    }

    void Blit(int pid, int tid)
    {
        var present = FindOrCreate(pid, tid);
        while (present.Mode)
        {
            End(present);
            present = FindOrCreate(pid, tid);
        }
        present.Mode = true;
        if (!present.Runtime) Count(present);
    }

    void Flip(int pid, int tid)
    {
        if (byThread.TryGetValue(tid, out var present) && present.Seen)
        {
            End(present);
            present = null;
        }
        if (present is { Runtime: true })
        {
            if (present.Mode) return;
        }
        else
        {
            byThread.Remove(tid);
            present = new Present { Pid = pid, Tid = tid };
            Track(present);
        }
        present.Mode = true;
        if (!present.Runtime) Count(present);
    }

    void KernelPresent(int tid)
    {
        if (!byThread.TryGetValue(tid, out var present)) return;
        present.Seen = true;
        if (!present.Runtime || present.Tid != tid) byThread.Remove(tid);
    }

    Present FindOrCreate(int pid, int tid)
    {
        if (byThread.TryGetValue(tid, out var present)) return present;
        if (byProcess.TryGetValue(pid, out var waiting))
            while (waiting.Count > 0)
            {
                present = waiting[0];
                waiting.RemoveAt(0);
                if (Waiting(present))
                {
                    present.DriverTid = tid;
                    byThread[tid] = present;
                    return present;
                }
            }
        present = new Present { Pid = pid, Tid = tid };
        Track(present);
        return present;
    }

    static bool Waiting(Present present) => present.DriverTid == 0 && !present.Seen && !present.Mode && !present.Done;

    void Track(Present present)
    {
        if (ring[next] is { Done: false } old) End(old);
        ring[next] = present;
        next = (next + 1) % ring.Length;
        if (present.Runtime)
        {
            if (!byProcess.TryGetValue(present.Pid, out var waiting)) byProcess[present.Pid] = waiting = [];
            waiting.RemoveAll(p => !Waiting(p));
            waiting.Add(present);
        }
        if (byThread.TryGetValue(present.Tid, out var previous)) End(previous);
        byThread[present.Tid] = present;
    }

    void End(Present present)
    {
        present.Done = true;
        if (byThread.GetValueOrDefault(present.Tid) == present) byThread.Remove(present.Tid);
        if (byThread.GetValueOrDefault(present.DriverTid) == present) byThread.Remove(present.DriverTid);
    }

    void Count(Present present)
    {
        if (present.Counted) return;
        present.Counted = true;
        long second = stamp / Stopwatch.Frequency;
        lock (gate)
        {
            counts[present.Pid] = counts.GetValueOrDefault(present.Pid) + 1;
            seconds[(present.Pid, second)] = seconds.GetValueOrDefault((present.Pid, second)) + 1;
            if (second <= newest) return;
            newest = second;
            foreach (var key in seconds.Keys.Where(k => k.Second < second - 10).ToList()) seconds.Remove(key);
        }
    }

    internal delegate void EventRecordCallback(ref EVENT_RECORD record);

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNODE_HEADER
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int AgeLimit;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct SessionProperties
    {
        public EVENT_TRACE_PROPERTIES Properties;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 1024)]
        public string LoggerName;
    }

    [StructLayout(LayoutKind.Sequential, Size = 88)]
    internal struct EVENT_TRACE
    {
    }

    [StructLayout(LayoutKind.Sequential, Size = 280)]
    internal struct TRACE_LOGFILE_HEADER
    {
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_LOGFILEW
    {
        public IntPtr LogFileName, LoggerName;
        public long CurrentTime;
        public uint BuffersRead, ProcessTraceMode;
        public EVENT_TRACE CurrentEvent;
        public TRACE_LOGFILE_HEADER LogfileHeader;
        public IntPtr BufferCallback;
        public uint BufferSize, Filled, EventsLost;
        public IntPtr EventRecordCallback;
        public uint IsKernelTrace;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_DESCRIPTOR
    {
        public ushort Id;
        public byte Version, Channel, Level, Opcode;
        public ushort Task;
        public ulong Keyword;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_HEADER
    {
        public ushort Size, HeaderType, Flags, EventProperty;
        public uint ThreadId, ProcessId;
        public long TimeStamp;
        public Guid ProviderId;
        public EVENT_DESCRIPTOR EventDescriptor;
        public ulong ProcessorTime;
        public Guid ActivityId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_RECORD
    {
        public EVENT_HEADER EventHeader;
        public ushort ProcessorIndex, LoggerId, ExtendedDataCount, UserDataLength;
        public IntPtr ExtendedData, UserData, UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ENABLE_TRACE_PARAMETERS
    {
        public uint Version, EnableProperty, ControlFlags;
        public Guid SourceId;
        public IntPtr EnableFilterDesc;
        public uint FilterDescCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_FILTER_DESCRIPTOR
    {
        public ulong Ptr;
        public uint Size, Type;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint StartTraceW(out ulong traceId, string instanceName, ref SessionProperties properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint ControlTraceW(ulong traceId, string? instanceName, ref SessionProperties properties, uint controlCode);

    [DllImport("advapi32.dll")]
    internal static extern uint EnableTraceEx2(ulong traceId, in Guid providerId, uint controlCode, byte level, ulong matchAnyKeyword, ulong matchAllKeyword, uint timeout, in ENABLE_TRACE_PARAMETERS enableParameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    internal static extern ulong OpenTraceW(ref EVENT_TRACE_LOGFILEW logfile);

    [DllImport("advapi32.dll")]
    internal static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll")]
    internal static extern uint CloseTrace(ulong traceHandle);
}
