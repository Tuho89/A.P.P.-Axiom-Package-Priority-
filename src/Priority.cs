using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class Priority
{
    public const int MemoryVeryLow = 1, MemoryLow = 2, MemoryMedium = 3, MemoryBelowNormal = 4, MemoryNormal = 5;
    public const int IoVeryLow = 0, IoLow = 1, IoNormal = 2, IoHigh = 3;
    public const int GpuIdle = 0, GpuBelowNormal = 1, GpuNormal = 2, GpuAboveNormal = 3, GpuHigh = 4, GpuRealtime = 5;
    const int ProcessMemoryPriority = 0, ProcessIoPriority = 33;
    const uint PROCESS_SET_QUOTA = 0x0100;

    public static string? GetMemory(IntPtr process, out int value) =>
        GetProcessInformation(process, ProcessMemoryPriority, out value, sizeof(int)) ? null : Error("GetProcessInformation");

    public static string? SetMemory(IntPtr process, int value) =>
        SetProcessInformation(process, ProcessMemoryPriority, ref value, sizeof(int)) ? null : Error("SetProcessInformation");

    public static string? GetIo(IntPtr process, out int value) =>
        Status("NtQueryInformationProcess", NtQueryInformationProcess(process, ProcessIoPriority, out value, sizeof(int), IntPtr.Zero));

    public static string? SetIo(IntPtr process, int value) =>
        Status("NtSetInformationProcess", NtSetInformationProcess(process, ProcessIoPriority, ref value, sizeof(int)));

    public static string? GetGpu(IntPtr process, out int value) =>
        Status("D3DKMTGetProcessSchedulingPriorityClass", D3DKMTGetProcessSchedulingPriorityClass(process, out value));

    public static string? SetGpu(IntPtr process, int value) =>
        Status("D3DKMTSetProcessSchedulingPriorityClass", D3DKMTSetProcessSchedulingPriorityClass(process, value));

    public static long Trim(int pid)
    {
        IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_QUOTA, false, pid);
        if (handle == IntPtr.Zero) return 0;
        try
        {
            int size = Marshal.SizeOf<Memory.Counters>();
            if (!Memory.K32GetProcessMemoryInfo(handle, out var before, size) || !K32EmptyWorkingSet(handle) || !Memory.K32GetProcessMemoryInfo(handle, out var after, size)) return 0;
            return ((long)before.WorkingSet - (long)after.WorkingSet) / (1 << 20);
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    static string Error(string call) => $"{call} failed, error {Native.Error(Marshal.GetLastWin32Error())}";

    static string? Status(string call, int status) => status >= 0 ? null : $"{call} failed, NTSTATUS 0x{status:X8}, error {Native.Error((int)RtlNtStatusToDosError(status))}";

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetProcessInformation(IntPtr process, int informationClass, out int information, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetProcessInformation(IntPtr process, int informationClass, ref int information, int size);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int informationClass, out int information, int length, IntPtr returnLength);

    [DllImport("ntdll.dll")]
    static extern int NtSetInformationProcess(IntPtr process, int informationClass, ref int information, int length);

    [DllImport("ntdll.dll")]
    static extern uint RtlNtStatusToDosError(int status);

    [DllImport("gdi32.dll")]
    static extern int D3DKMTGetProcessSchedulingPriorityClass(IntPtr process, out int priority);

    [DllImport("gdi32.dll")]
    static extern int D3DKMTSetProcessSchedulingPriorityClass(IntPtr process, int priority);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool K32EmptyWorkingSet(IntPtr process);
}

sealed class PriorityBook
{
    sealed record Entry(long Created, string Name, int[] Original);

    const uint Access = Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION, StillActive = 259;
    static readonly string[] Names = ["memory", "I/O", "GPU"];
    static readonly int[] Mine = [Priority.MemoryNormal, Priority.IoNormal, Priority.GpuHigh];
    static readonly int[] Others = [Priority.MemoryLow, Priority.IoLow, Priority.GpuBelowNormal];
    static readonly HashSet<string> Never = new(["dwm.exe", "csrss.exe"], StringComparer.OrdinalIgnoreCase);

    readonly Dictionary<int, Entry> entries = [];
    readonly Dictionary<int, string> failed = [];
    long session;

    public string Apply(Native.Proc p, bool mine)
    {
        if (p.Pid is 0 or 4 || Never.Contains(p.Name) || failed.TryGetValue(p.Pid, out string? name) && name == p.Name) return "";
        failed.Remove(p.Pid);
        if (session == 0) session = DateTime.UtcNow.ToFileTimeUtc();
        IntPtr handle = Native.OpenProcess(Access, false, p.Pid);
        if (handle == IntPtr.Zero) return Skip(p);
        try
        {
            if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _)) return Skip(p);
            int[] now = new int[3], target = mine ? Mine : Others;
            if (Get(handle, now) != null) return "";
            if (entries.TryGetValue(p.Pid, out var entry) && entry.Created != created) entries.Remove(p.Pid);
            if (!entries.TryGetValue(p.Pid, out entry))
            {
                if (now[0] == target[0] && now[1] == target[1] && (now[2] < 0 || now[2] == target[2])) return "";
                int[] original = [.. now];
                if (created > session && now[0] == Others[0] && now[1] == Others[1])
                    (original[0], original[1]) = entries.TryGetValue(p.ParentPid, out var parent) && parent.Created <= created ? (parent.Original[0], parent.Original[1]) : (Priority.MemoryNormal, Priority.IoNormal);
                entries[p.Pid] = new Entry(created, p.Name, original);
            }
            else if (entry.Original[2] < 0) entry.Original[2] = now[2];
            return Set(handle, now, target);
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    public List<string> Restore()
    {
        var restored = new List<string>();
        foreach (var (pid, entry) in entries)
        {
            IntPtr handle = Native.OpenProcess(Access, false, pid);
            if (handle == IntPtr.Zero) continue;
            try
            {
                int[] now = new int[3];
                if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _) || created != entry.Created || !GetExitCodeProcess(handle, out uint code) || code != StillActive) continue;
                string changed = Get(handle, now) != null ? "" : Set(handle, now, entry.Original);
                if (changed.Length > 0) restored.Add($"{entry.Name} pid {pid}: {changed}");
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }
        entries.Clear();
        failed.Clear();
        session = 0;
        return restored;
    }

    static string? Get(IntPtr handle, int[] values)
    {
        if ((Priority.GetMemory(handle, out values[0]) ?? Priority.GetIo(handle, out values[1])) is string error) return error;
        if (Priority.GetGpu(handle, out values[2]) != null) values[2] = -1;
        return null;
    }

    static string Set(IntPtr handle, int[] now, int[] target)
    {
        var changed = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            if (now[i] < 0 || target[i] < 0 || now[i] == target[i]) continue;
            string? error = i == 0 ? Priority.SetMemory(handle, target[i]) : i == 1 ? Priority.SetIo(handle, target[i]) : Priority.SetGpu(handle, target[i]);
            if (error != null) break;
            changed.Add($"{Names[i]} {now[i]} -> {target[i]}");
        }
        return string.Join(", ", changed);
    }

    string Skip(Native.Proc p)
    {
        failed[p.Pid] = p.Name;
        return "";
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetExitCodeProcess(IntPtr process, out uint code);
}
