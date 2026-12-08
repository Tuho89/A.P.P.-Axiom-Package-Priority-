using System.ComponentModel;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class Power
{
    static readonly Guid Processor = new("54533251-82be-4824-96c1-47b60b740d00");
    static readonly Guid[] MinCores = [new("0cc5b647-c1df-4637-891a-dec35c318583"), new("0cc5b647-c1df-4637-891a-dec35c318584")];
    static readonly Dictionary<(Guid Scheme, Guid Setting), (uint Ac, uint Dc)> Original = [];
    static readonly HashSet<(Guid Scheme, Guid Setting)> Failed = [];

    public static void Unpark(bool hybrid)
    {
        Guid scheme = Active();
        bool written = false;
        foreach (var setting in hybrid ? MinCores : MinCores[..1])
        {
            if (Read(scheme, setting) is not (uint ac, uint dc) || (ac == 100 && dc == 100) || Failed.Contains((scheme, setting))) continue;
            Original.TryAdd((scheme, setting), (ac, dc));
            var (acError, dcError) = Write(scheme, setting, 100, 100);
            if (acError != 0 || dcError != 0) Failed.Add((scheme, setting));
            written = true;
        }
        if (written) Apply(scheme);
    }

    public static void Restore()
    {
        if (Original.Count == 0) return;
        foreach (var ((scheme, setting), (ac, dc)) in Original)
            Write(scheme, setting, ac, dc);
        Original.Clear();
        Apply(Active());
    }

    public static string PlanName()
    {
        Guid scheme = Active();
        uint size = 0;
        if (Native.PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, null, ref size) != 0 || size == 0) return "unknown";
        var buffer = new byte[size];
        return Native.PowerReadFriendlyName(IntPtr.Zero, ref scheme, IntPtr.Zero, IntPtr.Zero, buffer, ref size) == 0
            ? System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0') : "unknown";
    }

    public static bool Unparked(bool hybrid)
    {
        Guid scheme = Active();
        return (hybrid ? MinCores : MinCores[..1]).All(m => Read(scheme, m) is (100, 100));
    }

    public static ulong Parked()
    {
        Native.GetSystemCpuSetInformation(IntPtr.Zero, 0, out int length, IntPtr.Zero, 0);
        IntPtr buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!Native.GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) throw new Win32Exception();
            ulong parked = 0;
            for (int offset = 0; offset < length; offset += Marshal.ReadInt32(buffer, offset))
                if (Marshal.ReadInt32(buffer, offset + 4) == 0 && (Marshal.ReadByte(buffer, offset + 19) & 1) != 0)
                    parked |= 1UL << Marshal.ReadByte(buffer, offset + 14);
            return parked;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    static Guid Active()
    {
        uint error = Native.PowerGetActiveScheme(IntPtr.Zero, out IntPtr pointer);
        if (error != 0) throw new Win32Exception((int)error);
        try
        {
            return Marshal.PtrToStructure<Guid>(pointer);
        }
        finally
        {
            Native.LocalFree(pointer);
        }
    }

    static void Apply(Guid scheme) => Native.PowerSetActiveScheme(IntPtr.Zero, ref scheme);

    static (uint Ac, uint Dc)? Read(Guid scheme, Guid setting)
    {
        Guid subgroup = Processor;
        return Native.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint ac) == 0 &&
               Native.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, out uint dc) == 0 ? (ac, dc) : null;
    }

    static (uint Ac, uint Dc) Write(Guid scheme, Guid setting, uint ac, uint dc)
    {
        Guid subgroup = Processor;
        return (Native.PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, ac),
                Native.PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref subgroup, ref setting, dc));
    }
}
