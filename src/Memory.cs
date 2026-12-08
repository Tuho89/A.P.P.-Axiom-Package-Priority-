using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class Memory
{
    const double MB = 1 << 20;
    const uint Format = 0x200;
    static readonly string[] Paths = [@"\Memory\Standby Cache Reserve Bytes", @"\Memory\Standby Cache Normal Priority Bytes", @"\Memory\Standby Cache Core Bytes",
        @"\Memory\Modified Page List Bytes", @"\Memory\Free & Zero Page List Bytes", @"\Memory\Page Reads/sec", @"\Memory\Page Faults/sec"];
    static readonly object Gate = new();
    static readonly Dictionary<int, (long Created, long Stamp, uint Faults, ulong Read, ulong Write)> Last = [];
    static IntPtr query;
    static IntPtr[] counters = [];

    [StructLayout(LayoutKind.Sequential)]
    struct Status
    {
        public int Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Counters
    {
        public int Size;
        public uint PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Io
    {
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Value
    {
        public uint Status;
        public double Double;
    }

    public static MemoryReading Read()
    {
        lock (Gate)
        {
            var status = new Status { Length = Marshal.SizeOf<Status>() };
            if (!GlobalMemoryStatusEx(ref status)) throw new Win32Exception();
            if (query == IntPtr.Zero && Native.PdhOpenQuery(null, IntPtr.Zero, out query) == 0)
                counters = Paths.Select(path => Native.PdhAddEnglishCounter(query, path, IntPtr.Zero, out IntPtr counter) == 0 ? counter : IntPtr.Zero).ToArray();
            bool collected = query != IntPtr.Zero && Native.PdhCollectQueryData(query) == 0;
            double[] v = counters.Select(c => collected && c != IntPtr.Zero && PdhGetFormattedCounterValue(c, Format, IntPtr.Zero, out var value) == 0 && value.Status <= 1 ? value.Double : double.NaN).ToArray();
            if (v.Length != Paths.Length) v = [.. Paths.Select(_ => double.NaN)];
            return new MemoryReading((long)(status.TotalPhys >> 20), (long)(status.AvailPhys >> 20), Mb(v[4]), Mb(v[0] + v[1] + v[2]), Mb(v[3]),
                (long)((status.TotalPageFile - status.AvailPageFile) >> 20), (long)(status.TotalPageFile >> 20), v[5], v[6]);
        }
    }

    public static List<ProcessMemory> Processes(IReadOnlyList<Native.Proc> procs)
    {
        lock (Gate)
        {
            var list = new List<ProcessMemory>();
            var seen = new HashSet<int>();
            foreach (var p in procs)
            {
                IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Pid);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _) || !K32GetProcessMemoryInfo(handle, out var c, Marshal.SizeOf<Counters>()) || !GetProcessIoCounters(handle, out var io)) continue;
                    long stamp = Stopwatch.GetTimestamp();
                    double seconds = Last.TryGetValue(p.Pid, out var last) && last.Created == created && stamp > last.Stamp ? (double)(stamp - last.Stamp) / Stopwatch.Frequency : double.NaN;
                    Last[p.Pid] = (created, stamp, c.PageFaults, io.ReadBytes, io.WriteBytes);
                    seen.Add(p.Pid);
                    list.Add(new ProcessMemory(p.Pid, p.Name, (long)(c.WorkingSet >> 20), (long)(c.Private >> 20),
                        (c.PageFaults - last.Faults) / seconds, (io.ReadBytes - last.Read) / MB / seconds, (io.WriteBytes - last.Write) / MB / seconds));
                }
                finally
                {
                    Native.CloseHandle(handle);
                }
            }
            foreach (int pid in Last.Keys.Where(pid => !seen.Contains(pid)).ToList()) Last.Remove(pid);
            return list;
        }
    }

    public static long PrivateMB(int pid)
    {
        IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return 0;
        try
        {
            return K32GetProcessMemoryInfo(handle, out var c, Marshal.SizeOf<Counters>()) ? (long)(c.Private >> 20) : 0;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    static long Mb(double bytes) => double.IsNaN(bytes) ? -1 : (long)(bytes / MB);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref Status status);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool K32GetProcessMemoryInfo(IntPtr process, out Counters counters, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessIoCounters(IntPtr process, out Io counters);

    [DllImport("pdh.dll")]
    static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out Value value);
}
