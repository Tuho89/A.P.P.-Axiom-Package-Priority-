using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class FramesTests
{
    static readonly Guid DxgKrnl = new("802EC45A-1E99-4B83-9920-87C98277BA9D");
    static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");

    readonly record struct Event(Guid Provider, ushort Id, byte Version, int Tid, int[] Payload, ushort Flags = 0x40, long Stamp = 0);

    static Event Start(int tid, int flags = 0) => new(Dxgi, 42, 0, tid, [0, 0, flags]);
    static Event Stop(int tid, uint result = 0) => new(Dxgi, 43, 0, tid, [(int)result]);
    static Event Start9(int tid) => new(D3D9, 1, 0, tid, [0, 0, 0]);
    static Event Stop9(int tid, uint result = 0) => new(D3D9, 2, 0, tid, [(int)result]);
    static Event History(int tid, int model = 2) => new(DxgKrnl, 215, 2, tid, [0, 0, 0, 0, model]);
    static Event Info(int tid) => new(DxgKrnl, 184, 1, tid, []);
    static Event Blit(int tid) => new(DxgKrnl, 166, 0, tid, []);
    static Event Flip(int tid) => new(DxgKrnl, 168, 0, tid, []);
    static Event Mpo(int tid) => new(DxgKrnl, 252, 0, tid, []);
    static Event[] Times(int count, params Event[] events) => Enumerable.Repeat(events, count).SelectMany(e => e).ToArray();

    static void Send(Frames frames, int pid, params Event[] events)
    {
        IntPtr data = Marshal.AllocHGlobal(64);
        try
        {
            foreach (var e in events)
            {
                for (int i = 0; i < e.Payload.Length; i++) Marshal.WriteInt32(data, 4 * i, e.Payload[i]);
                var record = new Frames.EVENT_RECORD
                {
                    EventHeader = new() { Flags = e.Flags, ThreadId = (uint)e.Tid, ProcessId = (uint)pid, ProviderId = e.Provider, EventDescriptor = new() { Id = e.Id, Version = e.Version }, TimeStamp = e.Stamp },
                    UserData = data,
                    UserDataLength = (ushort)(4 * e.Payload.Length),
                };
                frames.OnEvent(ref record);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    static string Text(Dictionary<int, int> counts) => counts.Count == 0 ? "none" : string.Join(", ", counts.OrderBy(c => c.Key).Select(c => $"pid {c.Key}: {c.Value}"));

    static int Offset<T>(string field) => (int)Marshal.OffsetOf<T>(field);

    public static void Run(Action<bool, string> check)
    {
        check(Marshal.SizeOf<Frames.WNODE_HEADER>() == 48 && Offset<Frames.WNODE_HEADER>("HistoricalContext") == 8 && Offset<Frames.WNODE_HEADER>("Guid") == 24 && Offset<Frames.WNODE_HEADER>("Flags") == 44,
            "WNODE_HEADER on x64: 48 bytes, HistoricalContext at 8, Guid at 24, Flags at 44");
        check(Marshal.SizeOf<Frames.EVENT_TRACE_PROPERTIES>() == 120 && Offset<Frames.EVENT_TRACE_PROPERTIES>("BufferSize") == 48 && Offset<Frames.EVENT_TRACE_PROPERTIES>("LogFileMode") == 64 &&
            Offset<Frames.EVENT_TRACE_PROPERTIES>("LoggerThreadId") == 104 && Offset<Frames.EVENT_TRACE_PROPERTIES>("LogFileNameOffset") == 112 && Offset<Frames.EVENT_TRACE_PROPERTIES>("LoggerNameOffset") == 116,
            "EVENT_TRACE_PROPERTIES on x64: 120 bytes, BufferSize at 48, LogFileMode at 64, LoggerThreadId at 104, LogFileNameOffset at 112, LoggerNameOffset at 116");
        check(Marshal.SizeOf<Frames.SessionProperties>() == 120 + 2048 && Offset<Frames.SessionProperties>("LoggerName") == 120,
            "session properties: the 1,024-character session name follows the 120-byte EVENT_TRACE_PROPERTIES");
        check(Marshal.SizeOf<Frames.EVENT_TRACE>() == 88 && Marshal.SizeOf<Frames.TRACE_LOGFILE_HEADER>() == 280, "EVENT_TRACE 88 bytes, TRACE_LOGFILE_HEADER 280 bytes on x64");
        check(Marshal.SizeOf<Frames.EVENT_TRACE_LOGFILEW>() == 448 && Offset<Frames.EVENT_TRACE_LOGFILEW>("LoggerName") == 8 && Offset<Frames.EVENT_TRACE_LOGFILEW>("ProcessTraceMode") == 28 &&
            Offset<Frames.EVENT_TRACE_LOGFILEW>("CurrentEvent") == 32 && Offset<Frames.EVENT_TRACE_LOGFILEW>("LogfileHeader") == 120 && Offset<Frames.EVENT_TRACE_LOGFILEW>("BufferCallback") == 400 &&
            Offset<Frames.EVENT_TRACE_LOGFILEW>("EventRecordCallback") == 424 && Offset<Frames.EVENT_TRACE_LOGFILEW>("IsKernelTrace") == 432 && Offset<Frames.EVENT_TRACE_LOGFILEW>("Context") == 440,
            "EVENT_TRACE_LOGFILEW on x64: 448 bytes, LoggerName at 8, ProcessTraceMode at 28, CurrentEvent at 32, LogfileHeader at 120, BufferCallback at 400, EventRecordCallback at 424, IsKernelTrace at 432, Context at 440");
        check(Marshal.SizeOf<Frames.EVENT_DESCRIPTOR>() == 16 && Offset<Frames.EVENT_DESCRIPTOR>("Version") == 2 && Offset<Frames.EVENT_DESCRIPTOR>("Task") == 6 && Offset<Frames.EVENT_DESCRIPTOR>("Keyword") == 8,
            "EVENT_DESCRIPTOR: 16 bytes, Version at 2, Task at 6, Keyword at 8");
        check(Marshal.SizeOf<Frames.EVENT_HEADER>() == 80 && Offset<Frames.EVENT_HEADER>("Flags") == 4 && Offset<Frames.EVENT_HEADER>("ThreadId") == 8 && Offset<Frames.EVENT_HEADER>("ProcessId") == 12 &&
            Offset<Frames.EVENT_HEADER>("TimeStamp") == 16 && Offset<Frames.EVENT_HEADER>("ProviderId") == 24 && Offset<Frames.EVENT_HEADER>("EventDescriptor") == 40 &&
            Offset<Frames.EVENT_HEADER>("ProcessorTime") == 56 && Offset<Frames.EVENT_HEADER>("ActivityId") == 64,
            "EVENT_HEADER on x64: 80 bytes, Flags at 4, ThreadId at 8, ProcessId at 12, TimeStamp at 16, ProviderId at 24, EventDescriptor at 40, ProcessorTime at 56, ActivityId at 64");
        check(Marshal.SizeOf<Frames.EVENT_RECORD>() == 112 && Offset<Frames.EVENT_RECORD>("ExtendedDataCount") == 84 && Offset<Frames.EVENT_RECORD>("UserDataLength") == 86 &&
            Offset<Frames.EVENT_RECORD>("ExtendedData") == 88 && Offset<Frames.EVENT_RECORD>("UserData") == 96 && Offset<Frames.EVENT_RECORD>("UserContext") == 104,
            "EVENT_RECORD on x64: 112 bytes, ExtendedDataCount at 84, UserDataLength at 86, ExtendedData at 88, UserData at 96, UserContext at 104");
        check(Marshal.SizeOf<Frames.ENABLE_TRACE_PARAMETERS>() == 48 && Offset<Frames.ENABLE_TRACE_PARAMETERS>("SourceId") == 12 && Offset<Frames.ENABLE_TRACE_PARAMETERS>("EnableFilterDesc") == 32 &&
            Offset<Frames.ENABLE_TRACE_PARAMETERS>("FilterDescCount") == 40,
            "ENABLE_TRACE_PARAMETERS on x64: 48 bytes, SourceId at 12, EnableFilterDesc at 32, FilterDescCount at 40");
        check(Marshal.SizeOf<Frames.EVENT_FILTER_DESCRIPTOR>() == 16 && Offset<Frames.EVENT_FILTER_DESCRIPTOR>("Size") == 8 && Offset<Frames.EVENT_FILTER_DESCRIPTOR>("Type") == 12,
            "EVENT_FILTER_DESCRIPTOR: 16 bytes, Size at 8, Type at 12");

        var advapi = NativeLibrary.Load("advapi32.dll");
        string[] exports = [nameof(Frames.StartTraceW), nameof(Frames.ControlTraceW), nameof(Frames.EnableTraceEx2), nameof(Frames.OpenTraceW), nameof(Frames.ProcessTrace), nameof(Frames.CloseTrace)];
        var missing = exports.Where(e => !NativeLibrary.TryGetExport(advapi, e, out _)).ToList();
        NativeLibrary.Free(advapi);
        check(missing.Count == 0, "advapi32.dll exports all six functions: " + (missing.Count == 0 ? string.Join(", ", exports) : "missing " + string.Join(", ", missing)));
        check(Frames.CloseTrace(ulong.MaxValue) == 6, "CloseTrace of INVALID_PROCESSTRACE_HANDLE: ERROR_INVALID_HANDLE (6)");
        check(Frames.ProcessTrace([ulong.MaxValue], 1, IntPtr.Zero, IntPtr.Zero) == 6, "ProcessTrace of INVALID_PROCESSTRACE_HANDLE: ERROR_INVALID_HANDLE (6)");
        uint enable = Frames.EnableTraceEx2(0, DxgKrnl, 1, 4, 0x8000001, 0x8000001, 0, new Frames.ENABLE_TRACE_PARAMETERS { Version = 2 });
        check(enable == 87, $"EnableTraceEx2 on session handle 0: ERROR_INVALID_PARAMETER (87), got {enable}");
        var nameless = new Frames.EVENT_TRACE_LOGFILEW { ProcessTraceMode = 0x10000000 };
        ulong opened = Frames.OpenTraceW(ref nameless);
        int openError = Marshal.GetLastWin32Error();
        if (opened != ulong.MaxValue) Frames.CloseTrace(opened);
        check(opened == ulong.MaxValue && openError != 0, $"OpenTraceW with neither LoggerName nor LogFileName: INVALID_PROCESSTRACE_HANDLE and an error, got 0x{opened:X} and error {Native.Error(openError)}");

        void Case(string expected, string what, params Event[] events)
        {
            string got = Text(Feed(events));
            check(got == expected, $"{what}: {got}");
        }

        static Dictionary<int, int> Feed(Event[] events)
        {
            var frames = new Frames();
            Send(frames, 7, events);
            return frames.Take();
        }

        Case("pid 7: 1", "DXGI present with DxgKrnl present history and Present_Info on the same thread: counted once", Start(1), History(1), Info(1), Stop(1));
        Case("pid 7: 3", "three DXGI presents in a row: three", Times(3, Start(1), History(1), Info(1), Stop(1)));
        Case("none", "DXGI present with DXGI_PRESENT_TEST: not counted", Start(1, 1), Stop(1));
        Case("none", "DXGI present that failed (DXGI_ERROR_WAS_STILL_DRAWING): not counted", Start(1), Stop(1, 0x887A000A));
        Case("pid 7: 1", "DXGI present while occluded (DXGI_STATUS_OCCLUDED): counted, as PresentMon reports it as discarded", Start(1), Stop(1, 0x087A0001));
        Case("pid 7: 2", "DXGI present while occluded is finished at Present_Stop and not matched by a later present history on another thread: two", Start(1), Stop(1, 0x087A0001), History(3), Info(3));
        Case("pid 7: 1", "DXGI present with two MultiPlaneOverlay flips: counted once", new Event(Dxgi, 55, 0, 1, [0, 0, 0]), Mpo(1), Mpo(1), new Event(Dxgi, 56, 0, 1, [0]));
        Case("pid 7: 2", "two DXGI presents whose DxgKrnl events come later on a driver thread: two, not four", Start(1), Stop(1), Start(1), Stop(1), History(3), Info(3), History(3), Info(3));
        Case("pid 7: 1", "DXGI present whose DxgKrnl events come on a driver thread before Present_Stop: counted once", Start(1), History(3), Info(3), Stop(1));
        Case("pid 7: 2", "DXGI present that already had its DxgKrnl Present_Info is not matched by a later present history on another thread: two", Start(1), Info(1), Stop(1), History(3), Info(3));
        Case("pid 7: 3", "presents seen only by DxgKrnl (Vulkan, OpenGL), present history then Present_Info: one each", Times(3, History(2), Info(2)));
        Case("pid 7: 3", "presents seen only by DxgKrnl, present history without Present_Info: one each", Times(3, History(2)));
        Case("pid 7: 1", "present seen only by the older PresentHistory_Start event: counted", new Event(DxgKrnl, 171, 2, 2, [0, 0, 0, 0, 2]));
        Case("pid 7: 3", "fullscreen flips seen only by DxgKrnl: one each", Times(3, Flip(2)));
        Case("pid 7: 3", "three blits seen only by DxgKrnl, with and without Present_Info between them: one each", Blit(2), Info(2), Blit(2), Blit(2));
        Case("none", "GDI present history (D3DKMT_PM_REDIRECTED_GDI): ignored", History(2, 1));
        Case("none", "DirectComposition present history (D3DKMT_PM_REDIRECTED_COMPOSITION): dropped as PresentMon drops it", Start(1), History(1, 7), Stop(1), History(2, 7));
        Case("pid 7: 1", "D3D9 present with a DxgKrnl blit: counted once", Start9(1), Blit(1), Info(1), Stop9(1));
        Case("pid 7: 1", "D3D9 present while occluded (S_PRESENT_OCCLUDED): counted", Start9(1), Stop9(1, 0x08760878));
        Case("none", "D3D9 present that failed: not counted", Start9(1), Stop9(1, 0x88760868));
        Case("none", "32-bit DXGI present with DXGI_PRESENT_TEST (Flags at offset 4): not counted", new Event(Dxgi, 42, 0, 1, [0, 1], 0x20), Stop(1));
        Case("pid 7: 1", "32-bit DXGI present: counted", new Event(Dxgi, 42, 0, 1, [0, 0], 0x20), Stop(1));
        Case("pid 7: 1", "DXGI Present_Start of an unknown version: its Flags are not read", new Event(Dxgi, 42, 1, 1, [0, 0, 1]), Stop(1));
        Case("none", "unrelated events (DxgKrnl VSyncDPC, an unknown provider, a stop without a start): ignored", new Event(DxgKrnl, 17, 0, 2, []), new Event(Guid.NewGuid(), 166, 0, 2, []), Stop(1));

        var two = new Frames();
        Send(two, 7, Start(1), History(1));
        Send(two, 8, History(5), Info(5));
        Send(two, 7, Info(1), Stop(1));
        var first = two.Take();
        var second = two.Take();
        check(Text(first) == "pid 7: 1, pid 8: 1" && second.Count == 0, $"two processes counted apart, then Take starts again from zero: {Text(first)}; then {Text(second)}");

        var wrapped = new Frames();
        Send(wrapped, 7, Start(1), Stop(1));
        Send(wrapped, 8, Times(2048, History(5), Info(5)));
        Send(wrapped, 7, History(3), Info(3));
        check(Text(wrapped.Take()) == "pid 7: 2, pid 8: 2048", "a DXGI present without DxgKrnl events stops waiting for a driver thread after 2,048 newer presents");

        long f = Stopwatch.Frequency;
        Event[] At(long at, int count) => Enumerable.Range(0, count).SelectMany(i => new[] { History(2) with { Stamp = at * f + i * (f / 200) }, Info(2) with { Stamp = at * f + i * (f / 200) } }).ToArray();
        var timed = new Frames();
        Send(timed, 7, [.. At(5, 40), .. At(6, 20)]);
        int arrived = timed.Take().GetValueOrDefault(7);
        int five = timed.InSecond([7], 5), six = timed.InSecond([7], 6);
        Send(timed, 7, At(6, 25));
        Send(timed, 8, At(6, 10));
        int sixLate = timed.InSecond([7], 6), both = timed.InSecond([7, 8], 6);
        Send(timed, 7, At(20, 3));
        check(arrived == 60 && five == 40 && six == 20 && sixLate == 45 && both == 55 && timed.InSecond([7], 5) == 0 && timed.InSecond([7], 20) == 3,
            $"frames are filed under the second they happened, not when they arrived: one batch of 40 + 20 frames gives second 5: {five}, second 6: {six} (Take: {arrived}); 25 late frames of second 6 join it: {sixLate}; another process adds 10: {both}; " +
            $"seconds more than 10 s older than the newest are dropped: second 5 after second 20: {timed.InSecond([7], 5)}, second 20: {timed.InSecond([7], 20)}");

        var idle = new Frames();
        idle.Dispose();
        idle.Dispose();
        check(idle.Take().Count == 0, "Dispose twice on a counter that never started: no error");

        var started = Frames.Start(out string error, "AxiomPackagePriority-FramesTest");
        if (Environment.IsPrivilegedProcess)
        {
            check(started != null, "elevated: Start returns a counter" + (started == null ? ", but it failed: " + error : ""));
            started?.Dispose();
            started?.Dispose();
        }
        else
            check(started == null && error == "StartTraceW failed, error " + Native.Error(5), "not elevated: Start returns null with: " + error);
    }

    public static int Manual(string[] args)
    {
        using var frames = Frames.Start(out string error, "AxiomPackagePriority-FramesTest");
        if (frames == null)
        {
            Console.WriteLine("frame counter not started: " + error);
            return 1;
        }
        string? only = args.Length > 2 ? args[2] : null;
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} start");
        for (int second = 0; second < int.Parse(args[1]); second++)
        {
            Thread.Sleep(1000);
            var counts = frames.Take();
            string time = $"{DateTime.Now:HH:mm:ss.fff}";
            var names = Native.Snapshot().ToDictionary(p => p.Pid, p => p.Name);
            if (only != null)
            {
                var pids = names.Where(n => n.Value.Equals(only, StringComparison.OrdinalIgnoreCase)).Select(n => n.Key).ToList();
                long complete = Stopwatch.GetTimestamp() / Stopwatch.Frequency - 3;
                Console.WriteLine($"{time} {only}: {counts.Where(c => pids.Contains(c.Key)).Sum(c => c.Value)} arrived, second {complete}: {frames.InSecond(pids, complete)}");
                continue;
            }
            var top = counts.OrderByDescending(c => c.Value).Take(5).Select(c => $"{names.GetValueOrDefault(c.Key, "?")} pid {c.Key}: {c.Value}");
            Console.WriteLine($"{time} " + (counts.Count == 0 ? "no presents" : string.Join(", ", top)));
        }
        return 0;
    }
}
