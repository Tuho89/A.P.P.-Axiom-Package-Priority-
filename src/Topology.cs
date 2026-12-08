using System.ComponentModel;
using System.Numerics;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

sealed record Core(ulong Mask, int Efficiency, long L3);

sealed class Topology(Core[] cores)
{
    public Core[] Cores { get; } = cores;
    public ulong All { get; } = cores.Aggregate(0UL, (all, core) => all | core.Mask);
    public Core[] Fast { get; } = cores.OrderByDescending(c => c.Efficiency).ThenByDescending(c => c.L3).ThenBy(c => (c.Mask & 1) != 0).ThenBy(c => c.Mask).ToArray();

    public ulong Prefix(int count) => Fast.Take(count).Aggregate(0UL, (mask, core) => mask | core.Mask);

    public int CoresIn(ulong mask) => Fast.Count(c => (c.Mask & mask) != 0);

    public static Topology Read()
    {
        int length = 0;
        Native.GetLogicalProcessorInformationEx(0xFFFF, IntPtr.Zero, ref length);
        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!Native.GetLogicalProcessorInformationEx(0xFFFF, buffer, ref length)) throw new Win32Exception();
            var cores = new List<(ulong Mask, int Efficiency)>();
            var caches = new List<(ulong Mask, long Size)>();
            for (int offset = 0; offset < length; offset += Marshal.ReadInt32(buffer, offset + 4))
            {
                int relationship = Marshal.ReadInt32(buffer, offset);
                if (relationship == 0)
                    cores.Add(((ulong)Marshal.ReadInt64(buffer, offset + 32), Marshal.ReadByte(buffer, offset + 9)));
                if (relationship == 2 && Marshal.ReadByte(buffer, offset + 8) == 3)
                    caches.Add(((ulong)Marshal.ReadInt64(buffer, offset + 40), (uint)Marshal.ReadInt32(buffer, offset + 12)));
            }
            return new Topology(cores.Select(c => new Core(c.Mask, c.Efficiency, caches.FirstOrDefault(l3 => (l3.Mask & c.Mask) == c.Mask).Size)).ToArray());
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public (ulong Program, ulong Others) Split(bool single, int percent)
    {
        var order = single ? Fast : Enumerable.Reverse(Fast).ToArray();
        double target = percent * BitOperations.PopCount(All) / 100.0;
        int count = 0, lps = 0;
        double best = double.MaxValue;
        for (int i = 0; i < order.Length - 1; i++)
        {
            lps += BitOperations.PopCount(order[i].Mask);
            if (Math.Abs(lps - target) < best)
            {
                best = Math.Abs(lps - target);
                count = i + 1;
            }
        }
        ulong small = order.Take(count).Aggregate(0UL, (mask, core) => mask | core.Mask);
        return single ? (small, All & ~small) : (All & ~small, small);
    }

    public static string Lps(ulong mask)
    {
        var parts = new List<string>();
        for (int i = 0; i < 64; i++)
        {
            if ((mask >> i & 1) == 0) continue;
            int j = i;
            while (j < 63 && (mask >> (j + 1) & 1) != 0) j++;
            parts.Add(i == j ? $"{i}" : $"{i}-{j}");
            i = j;
        }
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }
}
