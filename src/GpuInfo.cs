using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AxiomPackagePriority;

static class GpuInfo
{
    const int PhysicalAdapterDeviceIds = 31, Wddm27Caps = 70;
    const uint NvidiaVendor = 0x10DE;
    static IntPtr query, engines, dedicated, shared;

    public static List<GpuProcess> Processes(IReadOnlyList<Native.Proc> procs)
    {
        if (query == IntPtr.Zero && Native.PdhOpenQuery(null, IntPtr.Zero, out query) == 0)
        {
            Native.PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out engines);
            Native.PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out dedicated);
            Native.PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Shared Usage", IntPtr.Zero, out shared);
        }
        if (query == IntPtr.Zero || Native.PdhCollectQueryData(query) != 0) return [];
        return Combine(procs, Items(engines), Items(dedicated), Items(shared));
    }

    internal static List<GpuProcess> Combine(IReadOnlyList<Native.Proc> procs, List<(string Name, double Value)> engines, List<(string Name, double Value)> dedicated, List<(string Name, double Value)> shared)
    {
        var load = engines.GroupBy(e => (Pid: Pid(e.Name), Type: EngineType(e.Name)))
            .GroupBy(t => t.Key.Pid, t => t.Sum(e => e.Value))
            .ToDictionary(g => g.Key, g => Math.Min(100, g.Max()));
        var dedicatedMB = Megabytes(dedicated);
        var sharedMB = Megabytes(shared);
        return procs.DistinctBy(p => p.Pid)
            .Where(p => load.ContainsKey(p.Pid) || dedicatedMB.ContainsKey(p.Pid) || sharedMB.ContainsKey(p.Pid))
            .Select(p => new GpuProcess(p.Pid, p.Name, load.GetValueOrDefault(p.Pid), dedicatedMB.GetValueOrDefault(p.Pid), sharedMB.GetValueOrDefault(p.Pid)))
            .OrderByDescending(p => p.LoadPercent).ThenByDescending(p => p.DedicatedMB + p.SharedMB).ToList();
    }

    public static string HardwareScheduling()
    {
        var list = new EnumAdapters();
        if (D3DKMTEnumAdapters2(ref list) != 0) return "Unknown";
        var adapters = new AdapterInfo[list.Count];
        var pin = GCHandle.Alloc(adapters, GCHandleType.Pinned);
        try
        {
            list.Adapters = pin.AddrOfPinnedObject();
            if (D3DKMTEnumAdapters2(ref list) != 0) return "Unknown";
            string state = "Unknown";
            for (int i = 0; i < list.Count; i++)
            {
                uint adapter = adapters[i].Adapter;
                if (state == "Unknown" && Query(adapter, PhysicalAdapterDeviceIds, 7) is [_, NvidiaVendor, ..])
                    state = Query(adapter, Wddm27Caps, 1) is [uint caps] ? Scheduling(caps) : "Unknown";
                D3DKMTCloseAdapter(ref adapter);
            }
            return state;
        }
        finally
        {
            pin.Free();
        }
    }

    internal static string Scheduling(uint caps) => (caps & 1) == 0 ? "Not supported" : (caps & 2) != 0 ? "On" : "Off";

    public static string GameMode() => GameMode(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar");

    internal static string GameMode(string key) => Registry.GetValue(key, "AutoGameModeEnabled", null) switch
    {
        null => "On (Windows default)",
        0 => "Off",
        1 => "On",
        _ => "Unknown",
    };

    static int Pid(string name) => name.StartsWith("pid_", StringComparison.Ordinal) && int.TryParse(name.AsSpan(4, Math.Max(0, name.IndexOf('_', 4) - 4)), out int pid) ? pid : -1;

    static string EngineType(string name) => name.IndexOf("_engtype_", StringComparison.Ordinal) is int at and >= 0 ? name[(at + 9)..] : "";

    static Dictionary<int, long> Megabytes(List<(string Name, double Value)> items) =>
        items.GroupBy(i => Pid(i.Name)).ToDictionary(g => g.Key, g => (long)(g.Sum(i => i.Value) / (1 << 20)));

    static List<(string Name, double Value)> Items(IntPtr counter)
    {
        var items = new List<(string Name, double Value)>();
        uint size = 0;
        if (counter == IntPtr.Zero || Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, IntPtr.Zero) != 0x800007D2) return items;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out uint count, buffer) != 0) return items;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * 24;
                if ((uint)Marshal.ReadInt32(item, 8) > 1) continue;
                items.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16))));
            }
            return items;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    static uint[]? Query(uint adapter, int type, int words)
    {
        var data = new uint[words];
        var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            var info = new QueryInfo { Adapter = adapter, Type = type, Data = pin.AddrOfPinnedObject(), Size = (uint)(words * sizeof(uint)) };
            return D3DKMTQueryAdapterInfo(ref info) == 0 ? data : null;
        }
        finally
        {
            pin.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct EnumAdapters
    {
        public uint Count;
        public IntPtr Adapters;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AdapterInfo
    {
        public uint Adapter, LuidLow;
        public int LuidHigh;
        public uint Sources;
        public int PrecisePresentRegionsPreferred;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct QueryInfo
    {
        public uint Adapter;
        public int Type;
        public IntPtr Data;
        public uint Size;
    }

    [DllImport("gdi32.dll")]
    static extern int D3DKMTEnumAdapters2(ref EnumAdapters adapters);

    [DllImport("gdi32.dll")]
    static extern int D3DKMTQueryAdapterInfo(ref QueryInfo info);

    [DllImport("gdi32.dll")]
    static extern int D3DKMTCloseAdapter(ref uint adapter);
}
