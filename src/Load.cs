using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class Load
{
    static long idle, total;
    static IntPtr gpuQuery, gpuCounter, processQuery, processCounter;

    public static double Cpu()
    {
        Native.GetSystemTimes(out long i, out long kernel, out long user);
        long t = kernel + user;
        double load = t == total ? 0 : 100.0 * (1 - (double)(i - idle) / (t - total));
        (idle, total) = (i, t);
        return Math.Clamp(load, 0, 100);
    }

    public static double? Gpu()
    {
        if (gpuQuery == IntPtr.Zero && Native.PdhOpenQuery(null, IntPtr.Zero, out gpuQuery) == 0)
            Native.PdhAddEnglishCounter(gpuQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out gpuCounter);
        return Engines(gpuQuery, gpuCounter)?.Values.DefaultIfEmpty(0).Max() is double max ? Math.Min(100, max) : null;
    }

    public static Dictionary<string, double>? Engines(IntPtr query, IntPtr counter)
    {
        var items = Read(query, counter, 0x200);
        if (items == null) return null;
        var engines = new Dictionary<string, double>();
        foreach (var (name, value) in items)
        {
            string engine = name[Math.Max(0, name.IndexOf("_luid_", StringComparison.Ordinal))..];
            engines[engine] = engines.GetValueOrDefault(engine) + value;
        }
        return engines;
    }

    public static List<(string Name, double Percent)> Processes()
    {
        if (processQuery == IntPtr.Zero && Native.PdhOpenQuery(null, IntPtr.Zero, out processQuery) == 0)
            Native.PdhAddEnglishCounter(processQuery, @"\Process(*)\% Processor Time", IntPtr.Zero, out processCounter);
        var items = Read(processQuery, processCounter, 0x200 | 0x8000);
        if (items == null) return [];
        return items.Where(i => i.Name != "_Total" && i.Name != "Idle")
            .GroupBy(i => i.Name.Split('#')[0], StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Percent: g.Sum(i => i.Value) / Environment.ProcessorCount))
            .OrderByDescending(p => p.Percent).ToList();
    }

    static List<(string Name, double Value)>? Read(IntPtr query, IntPtr counter, uint format)
    {
        if (counter == IntPtr.Zero || Native.PdhCollectQueryData(query) != 0) return null;
        uint size = 0;
        if (Native.PdhGetFormattedCounterArray(counter, format, ref size, out _, IntPtr.Zero) != 0x800007D2) return null;
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Native.PdhGetFormattedCounterArray(counter, format, ref size, out uint count, buffer) != 0) return null;
            var items = new List<(string, double)>();
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buffer + i * 24;
                if ((uint)Marshal.ReadInt32(item, 8) > 1) continue;
                items.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16))));
            }
            return items.Count == 0 ? null : items;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
