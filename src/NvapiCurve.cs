using System.Runtime.InteropServices;
using System.Text;

namespace AxiomPackagePriority;

sealed class CurveControl : ICurveControl
{
    public const int Points = 128, MaskBytes = 32, MaxAdapters = 8, MaxGpuHandles = 64, Missing = -999998, PlaceholderKHz = 500000, FallbackKHz = 1000000, BudgetMs = 20000 - 6000;
    public const int StatusSize = 0x1C28, StatusMask = 0x04, StatusEntries = 0x48, StatusStride = 0x1C, InfoSize = 0x182C, InfoMask = 0x04;
    public const int ControlSize = 0x2420, ControlMask = 0x04, ControlEntries = 0x44, ControlStride = 0x24, ControlDelta = 0x14;
    public const int Pstates20Size = 7416, NumPstates = 8, NumClocks = 12, MaxPstates = 16, MaxClocks = 8, PstateList = 20, PstateSize = 456, PstateClocks = 8, ClockSize = 44, ClockFlags = 8, ClockDelta = 12;
    public const uint Initialize = 0x0150E828, EnumPhysicalGpus = 0xE5AC921F, ErrorMessage = 0x6C2D048C, PciIdentifiers = 0x2DDFB66E, BusId = 0x1BE0B8E5, BusSlotId = 0x2A0A350F, ArchInfo = 0xD8265D24, Pstates20 = 0x6FF81213;
    public const uint VfStatus = 0x21537AD4, VfInfo = 0x507B4B59, VfControl = 0x23F1B133, VfSetControl = 0x0733E009;
    public const uint ArchInfoV2 = (2u << 16) | 16, ClockOffsetV1 = (1u << 24) | 24, Pascal = 0x130, Turing = 0x160, Ampere = 0x170, Lovelace = 0x190, Blackwell = 0x1B0;

    [StructLayout(LayoutKind.Sequential)]
    public struct NvArchInfo { public uint Version, Architecture, Implementation, Revision; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct NvmlPciInfo
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 16)] public string? BusIdLegacy;
        public uint Domain, Bus, Device, PciDeviceId, PciSubSystemId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? BusId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NvmlClockOffset { public uint Version, Type, Pstate; public int ClockOffsetMHz, MinClockOffsetMHz, MaxClockOffsetMHz; }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr QueryCall(uint id);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int InitCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int EnumCall([Out] IntPtr[] handles, out int count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int BufferCall(IntPtr handle, [In, Out] byte[] buffer);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NumberCall(IntPtr gpu, out uint value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int PciCall(IntPtr gpu, out uint device, out uint subsystem, out uint revision, out uint extended);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int ArchCall(IntPtr gpu, ref NvArchInfo info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int MessageCall(int status, [Out] byte[] text);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NvmlIndexCall(uint index, out IntPtr device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NvmlPciCall(IntPtr device, ref NvmlPciInfo pci);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NvmlOffsetCall(IntPtr device, ref NvmlClockOffset info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NvmlValueCall(IntPtr device, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int NvmlRangeCall(IntPtr device, out int min, out int max);

    public sealed record Driver(Func<byte[], int> Info, Func<byte[], int> Status, Func<byte[], int> Control, Func<byte[], int> Set, Func<(int Min, int Max, string Source)> Range, Func<int, string> Message, int Scale);
    public sealed record Startup(Driver? Driver, string Error);
    public sealed record Nvml(IntPtr Handle, NvmlOffsetCall? Offsets, NvmlValueCall? Value, NvmlRangeCall? MinMax);
    public readonly record struct Adapter(bool PciValid, uint DeviceId, uint SubsystemId, bool Located, uint Bus, uint Slot);
    public readonly record struct Identity(uint DeviceId, uint SubsystemId, uint Domain, uint Bus, uint Slot, bool HaveFunction, uint Function);

    sealed class Table
    {
        public readonly uint[] Freq = new uint[Points], Volt = new uint[Points];
        public readonly int[] Raw = new int[Points];
        public byte[] Control = [];
    }

    static readonly Lazy<Startup> Opened = new(() => Open(Path.Combine(Environment.SystemDirectory, "nvapi64.dll")));
    public static bool Available => Opened.Value.Driver != null;

    readonly Startup startup;
    public CurveControl() : this(Opened.Value) { }
    public CurveControl(Startup startup) => this.startup = startup;

    public IReadOnlyList<VfPoint>? ReadCurve() => Read(out _);

    public IReadOnlyList<VfPoint>? Read(out string? error)
    {
        if (startup.Driver is not { } d)
        {
            error = startup.Error;
            return null;
        }
        var t = new Table();
        var mask = Mask(d);
        error = ReadStatus(d, mask, t) ?? ReadRaw(d, mask, t);
        return error == null ? Populated(t).Select(i => new VfPoint((int)t.Volt[i], (int)t.Freq[i], t.Raw[i] / d.Scale)).ToList() : null;
    }

    public string? WriteOffsets(IReadOnlyList<int> offsetsKHz) => Write(offsetsKHz, Environment.TickCount64 + BudgetMs);

    public string? ResetCurve() => Write(null, 0);

    public string? Write(IReadOnlyList<int>? offsetsKHz, long deadline)
    {
        if (startup.Driver is not { } d) return startup.Error;
        var t = new Table();
        var mask = Mask(d);
        if ((ReadStatus(d, mask, t) ?? ReadRaw(d, mask, t)) is { } error) return error;
        int[] points = Populated(t).ToArray(), target = new int[Points];
        if (offsetsKHz != null)
        {
            var (min, max, _) = d.Range();
            if (Validate(offsetsKHz, points.Length, min, max) is { } invalid) return invalid;
            for (int k = 0; k < points.Length; k++) target[points[k]] = offsetsKHz[k];
        }
        var desired = new bool[Points];
        foreach (int i in points)
        {
            if (InMask(mask, i)) desired[i] = true;
            else if ((long)target[i] * d.Scale != t.Raw[i]) return $"VF point {i} is not in the driver's VF mask, so its offset of {t.Raw[i] / d.Scale} kHz cannot change";
        }
        return Apply(d, mask, t, target, desired, deadline);
    }

    public static string? Validate(IReadOnlyList<int> offsetsKHz, int count, int minKHz, int maxKHz)
    {
        if (offsetsKHz.Count != count) return $"{offsetsKHz.Count} offsets given for {count} VF points";
        for (int k = 0; k < count; k++)
            if (offsetsKHz[k] < minKHz || offsetsKHz[k] > maxKHz) return $"offset {offsetsKHz[k]} kHz for curve point {k} is outside {minKHz}..{maxKHz} kHz";
        return null;
    }

    static string? Apply(Driver d, byte[] mask, Table t, int[] target, bool[] desired, long deadline)
    {
        int[] points = Enumerable.Range(0, Points).Where(i => desired[i]).ToArray();
        if (points.Length == 0) return "no VF point can be written";
        if (points.FirstOrDefault(i => (long)target[i] * d.Scale is < int.MinValue or > int.MaxValue, -1) is int wide and >= 0) return $"offset {target[wide]} kHz for VF point {wide} exceeds the driver unit range";
        var pending = (bool[])desired.Clone();
        var refused = new bool[Points];
        string? failure = null;
        bool wrote = false;
        for (int pass = 0; pass < (points.Length > 1 ? 2 : 0); pass++)
        {
            var buffer = (byte[])t.Control.Clone();
            var writeMask = new byte[MaskBytes];
            foreach (int i in points.Where(i => pending[i] && Delta(buffer, i) != target[i] * d.Scale))
            {
                BitConverter.TryWriteBytes(buffer.AsSpan(DeltaAt(i)), target[i] * d.Scale);
                writeMask[i / 8] |= (byte)(1 << (i % 8));
            }
            if (writeMask.All(b => b == 0)) break;
            writeMask.CopyTo(buffer, ControlMask);
            int ret = d.Set(buffer);
            if (ret != 0)
            {
                failure = Failed(d, "VF control write (SetControl)", ret);
                break;
            }
            wrote = true;
            if ((failure = Verify(d, mask, t) ?? ReadStatus(d, mask, t)) != null) break;
            foreach (int i in points)
            {
                bool converged = t.Raw[i] == target[i] * d.Scale, benign = !converged && target[i] > 0 && t.Raw[i] / d.Scale == 0 && t.Freq[i] > 0 && t.Freq[i] < PlaceholderKHz;
                refused[i] |= benign;
                pending[i] = !converged && !benign;
            }
        }
        var left = points.Where(i => !refused[i] && t.Raw[i] != target[i] * d.Scale).ToArray();
        foreach (int i in left)
        {
            if (deadline != 0 && Environment.TickCount64 >= deadline) failure ??= $"the {BudgetMs} ms VF write budget ran out before point {i}";
            else if (SetPoint(d, mask, i, target[i] * d.Scale) is { } error) failure ??= error;
            else wrote = true;
        }
        if (left.Length > 0 && Verify(d, mask, t) is { } read) failure ??= read;
        if (wrote && ReadStatus(d, mask, t) is { } curve) failure ??= curve;
        var missed = points.Where(i => !refused[i] && t.Raw[i] != target[i] * d.Scale).ToArray();
        return failure ?? (missed.Length == 0 ? null : $"{missed.Length} VF point(s) did not take the offset; point {missed[0]}: wrote {target[missed[0]]} kHz, read back {t.Raw[missed[0]] / d.Scale} kHz");
    }

    static string? SetPoint(Driver d, byte[] mask, int i, int raw)
    {
        if (ControlBuffer(d, mask, out string? error) is not { } buffer) return error;
        Array.Clear(buffer, ControlMask, MaskBytes);
        buffer[ControlMask + i / 8] = (byte)(1 << (i % 8));
        BitConverter.TryWriteBytes(buffer.AsSpan(DeltaAt(i)), raw);
        int ret = d.Set(buffer);
        return ret == 0 ? null : Failed(d, $"VF control write of point {i} (SetControl)", ret);
    }

    static string? Verify(Driver d, byte[] mask, Table t)
    {
        string? error = null;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0) Thread.Sleep(10);
            if ((error = ReadRaw(d, mask, t)) == null) break;
        }
        return error;
    }

    static byte[] Request(int size, int maskOffset, byte[] mask)
    {
        var buffer = new byte[size];
        BitConverter.TryWriteBytes(buffer, (1u << 16) | (uint)size);
        mask.CopyTo(buffer, maskOffset);
        return buffer;
    }

    static byte[] Mask(Driver d)
    {
        var mask = new byte[MaskBytes];
        Array.Fill(mask, (byte)0xFF, 0, Points / 8);
        var buffer = Request(InfoSize, InfoMask, Enumerable.Repeat((byte)0xFF, MaskBytes).ToArray());
        if (d.Info(buffer) == 0) Array.Copy(buffer, InfoMask, mask, 0, MaskBytes);
        return mask;
    }

    static string? ReadStatus(Driver d, byte[] mask, Table t)
    {
        var bounded = new byte[MaskBytes];
        Array.Copy(mask, bounded, Points / 8);
        var buffer = Request(StatusSize, StatusMask, bounded);
        int ret = d.Status(buffer);
        if (ret != 0) return Failed(d, "VF status read (GetStatus)", ret);
        for (int i = 0; i < Points; i++)
        {
            t.Freq[i] = BitConverter.ToUInt32(buffer, StatusEntries + i * StatusStride);
            t.Volt[i] = BitConverter.ToUInt32(buffer, StatusEntries + i * StatusStride + 4);
        }
        int end = GraphicsEnd(t.Freq, t.Volt);
        for (int i = 0; i < Points; i++)
        {
            if (i < end) t.Freq[i] /= (uint)d.Scale;
            else t.Freq[i] = t.Volt[i] = 0;
        }
        return null;
    }

    static byte[]? ControlBuffer(Driver d, byte[] mask, out string? error)
    {
        var buffer = Request(ControlSize, ControlMask, mask);
        int ret = d.Control(buffer);
        error = ret == 0 ? null : Failed(d, "VF control read (GetControl)", ret);
        return error == null ? buffer : null;
    }

    static string? ReadRaw(Driver d, byte[] mask, Table t)
    {
        if (ControlBuffer(d, mask, out string? error) is not { } buffer) return error;
        for (int i = 0; i < Points; i++) t.Raw[i] = Delta(buffer, i);
        t.Control = buffer;
        return null;
    }

    public static int GraphicsEnd(uint[] freq, uint[] volt)
    {
        uint previous = 0;
        for (int i = 0; i < Points; i++)
        {
            if (freq[i] == 0 || volt[i] == 0) continue;
            if (previous != 0 && volt[i] < previous) return i;
            previous = volt[i];
        }
        return Points;
    }

    static int DeltaAt(int i) => ControlEntries + i * ControlStride + ControlDelta;
    static int Delta(byte[] control, int i) => BitConverter.ToInt32(control, DeltaAt(i));
    static bool InMask(byte[] mask, int point) => (mask[point / 8] & (1 << (point % 8))) != 0;
    static IEnumerable<int> Populated(Table t) => Enumerable.Range(0, Points).Where(i => t.Freq[i] != 0);
    static string Failed(Driver d, string what, int ret) => $"{what} returned {ret} {d.Message(ret)}".TrimEnd();

    static string Text(byte[] bytes)
    {
        int end = Array.IndexOf(bytes, (byte)0);
        return Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    static T? Bind<T>(QueryCall qi, uint id) where T : Delegate
    {
        IntPtr pointer = qi(id);
        return pointer == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    static T? Export<T>(IntPtr library, string name) where T : Delegate => NativeLibrary.TryGetExport(library, name, out IntPtr pointer) ? Marshal.GetDelegateForFunctionPointer<T>(pointer) : null;

    public static Startup Open(string nvapiPath)
    {
        static Startup Fail(string error) => new(null, error);
        if (!NativeLibrary.TryLoad(nvapiPath, out IntPtr library)) return Fail($"{nvapiPath} could not be loaded");
        if (Export<QueryCall>(library, "nvapi_QueryInterface") is not { } qi) return Fail($"{nvapiPath} does not export nvapi_QueryInterface");
        var errorText = Bind<MessageCall>(qi, ErrorMessage);
        string Message(int status)
        {
            var text = new byte[64];
            return status == Missing ? "(entry point missing)" : errorText?.Invoke(status, text) == 0 ? Text(text) : "";
        }
        int ret = Bind<InitCall>(qi, Initialize)?.Invoke() ?? Missing;
        if (ret != 0) return Fail($"NvAPI_Initialize returned {ret} {Message(ret)}");
        var handles = new IntPtr[MaxGpuHandles];
        int count = 0;
        ret = Bind<EnumCall>(qi, EnumPhysicalGpus)?.Invoke(handles, out count) ?? Missing;
        if (ret != 0 || count < 1) return Fail($"NvAPI_EnumPhysicalGPUs returned {ret} {Message(ret)} with {count} GPU");
        var getPci = Bind<PciCall>(qi, PciIdentifiers);
        var getBus = Bind<NumberCall>(qi, BusId);
        var getSlot = Bind<NumberCall>(qi, BusSlotId);
        var adapters = new List<Adapter>();
        for (int i = 0; i < Math.Min(count, MaxAdapters); i++)
        {
            uint deviceId = 0, subsystem = 0, bus = 0, slot = 0;
            bool pci = getPci?.Invoke(handles[i], out deviceId, out subsystem, out _, out _) == 0;
            bool located = getBus?.Invoke(handles[i], out bus) == 0 && getSlot?.Invoke(handles[i], out slot) == 0 && Located(bus, slot);
            adapters.Add(new(pci, deviceId, subsystem, located, bus, slot));
        }
        var (nvml, pciInfo, nvmlNote) = OpenNvml();
        Identity? identity = pciInfo is { } p ? new Identity(p.PciDeviceId, p.PciSubSystemId, p.Domain, p.Bus, p.Device, ParseBdf(nvmlNote, out _, out _, out _, out uint function), function) : null;
        int index = Select(adapters, identity, out string how);
        if (index < 0) return Fail($"{how} (NVML device 0: {nvmlNote})");
        IntPtr gpu = handles[index];
        var arch = new NvArchInfo { Version = ArchInfoV2 };
        ret = Bind<ArchCall>(qi, ArchInfo)?.Invoke(gpu, ref arch) ?? Missing;
        uint architecture = ret == 0 ? arch.Architecture : 0;
        int scale = Scale(architecture);
        Func<byte[], int> On(uint id) => Bind<BufferCall>(qi, id) is { } call ? buffer => call(gpu, buffer) : _ => Missing;
        var pstates = On(Pstates20);
        var driver = new Driver(On(VfInfo), On(VfStatus), On(VfControl), On(VfSetControl), () => NvmlRange(nvml) ?? Pstates20Range(pstates) ?? (-FallbackKHz, FallbackKHz, "fallback"), Message, scale);
        return new(driver, "");
    }

    public static int Scale(uint architecture) => architecture == Pascal ? 2 : 1;

    public static bool Located(uint bus, uint slot) => bus <= 255 && slot <= 31 && (bus != 0 || slot != 0);

    static (Nvml? Nvml, NvmlPciInfo? Pci, string Note) OpenNvml()
    {
        string nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
        IntPtr library = 0;
        bool loaded = File.Exists(nvsmi) && !File.GetAttributes(nvsmi).HasFlag(FileAttributes.ReparsePoint) && NativeLibrary.TryLoad(nvsmi, out library) ||
            NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory, "nvml.dll"), out library);
        if (!loaded) return (null, null, "nvml.dll could not be loaded");
        var init = Export<InitCall>(library, "nvmlInit_v2");
        var byIndex = Export<NvmlIndexCall>(library, "nvmlDeviceGetHandleByIndex_v2");
        var getPci = Export<NvmlPciCall>(library, "nvmlDeviceGetPciInfo_v3") ?? Export<NvmlPciCall>(library, "nvmlDeviceGetPciInfo_v2") ?? Export<NvmlPciCall>(library, "nvmlDeviceGetPciInfo");
        if (init == null || byIndex == null) return (null, null, "nvml.dll lacks nvmlInit_v2 or nvmlDeviceGetHandleByIndex_v2");
        int ret = init();
        if (ret != 0 && ret != 5) return (null, null, $"nvmlInit_v2 returned {ret}");
        if ((ret = byIndex(0, out IntPtr handle)) != 0) return (null, null, $"nvmlDeviceGetHandleByIndex_v2(0) returned {ret}");
        var pci = new NvmlPciInfo();
        ret = getPci?.Invoke(handle, ref pci) ?? Missing;
        var nvml = new Nvml(handle, Export<NvmlOffsetCall>(library, "nvmlDeviceGetClockOffsets"), Export<NvmlValueCall>(library, "nvmlDeviceGetGpcClkVfOffset"), Export<NvmlRangeCall>(library, "nvmlDeviceGetGpcClkMinMaxVfOffset"));
        return ret == 0 ? (nvml, pci, string.IsNullOrEmpty(pci.BusId) ? pci.BusIdLegacy ?? "" : pci.BusId) : (nvml, null, $"nvmlDeviceGetPciInfo returned {ret}");
    }

    public static (int Min, int Max, string Source)? NvmlRange(Nvml? n)
    {
        if (n == null) return null;
        var o = new NvmlClockOffset { Version = ClockOffsetV1 };
        bool valid = n.Offsets?.Invoke(n.Handle, ref o) == 0 && o.Version == ClockOffsetV1 && o.Type == 0 && o.Pstate == 0;
        int value = o.ClockOffsetMHz, min = o.MinClockOffsetMHz, max = o.MaxClockOffsetMHz;
        bool range = valid && min <= max;
        string source = "NVML P0 graphics offset range";
        if (!valid)
        {
            source = "NVML global graphics offset range";
            valid = n.Value?.Invoke(n.Handle, out value) == 0;
            range = n.MinMax?.Invoke(n.Handle, out min, out max) == 0 && min <= max;
        }
        return valid && range && (long)value * 1000 is >= int.MinValue and <= int.MaxValue && min >= int.MinValue / 1000 && max <= int.MaxValue / 1000 ? (min * 1000, max * 1000, source) : null;
    }

    public static (int Min, int Max, string Source)? Pstates20Range(Func<byte[], int> call)
    {
        var buffer = new byte[Pstates20Size];
        BitConverter.TryWriteBytes(buffer, (3u << 16) | (uint)Pstates20Size);
        if (call(buffer) != 0)
        {
            buffer = new byte[Pstates20Size];
            BitConverter.TryWriteBytes(buffer, (2u << 16) | (uint)Pstates20Size);
            if (call(buffer) != 0) return null;
        }
        (int Min, int Max)? p0 = null, any = null;
        uint pstates = Math.Min(BitConverter.ToUInt32(buffer, NumPstates), (uint)MaxPstates), clocks = Math.Min(BitConverter.ToUInt32(buffer, NumClocks), (uint)MaxClocks);
        for (int p = 0; p < pstates; p++)
            for (int c = 0; c < clocks; c++)
            {
                int entry = PstateList + p * PstateSize, clock = entry + PstateClocks + c * ClockSize;
                if (BitConverter.ToUInt32(buffer, clock) != 0 || (BitConverter.ToUInt32(buffer, clock + ClockFlags) & 1) == 0) continue;
                int min = BitConverter.ToInt32(buffer, clock + ClockDelta + 4), max = BitConverter.ToInt32(buffer, clock + ClockDelta + 8);
                if (BitConverter.ToUInt32(buffer, entry) == 0) p0 = p0 is { } r ? (Math.Min(r.Min, min), Math.Max(r.Max, max)) : (min, max);
                else any = any is { } r ? (Math.Min(r.Min, min), Math.Max(r.Max, max)) : (min, max);
            }
        return (p0 ?? any) is { } found && found.Min <= found.Max ? (found.Min, found.Max, p0 != null ? "Pstates20 P0 graphics range" : "Pstates20 graphics range") : null;
    }

    public static int Select(IReadOnlyList<Adapter> adapters, Identity? nvml, out string how)
    {
        if (nvml is not { } n || adapters.Count == 1 && !adapters[0].PciValid)
        {
            how = adapters.Count == 1 ? "used the only NvAPI GPU (no PCI identity to compare)" : "NVML PCI identity unavailable on a multi-GPU system";
            return adapters.Count == 1 ? 0 : -1;
        }
        var matches = Enumerable.Range(0, adapters.Count).Where(i => Matches(adapters[i], n)).ToList();
        how = matches.Count == 1 ? $"matched NvAPI GPU {matches[0]} by PCI identity" : matches.Count == 0 ? "no NvAPI GPU matches its PCI identity" : "several NvAPI GPUs match its PCI identity";
        if (matches.Count != 1) return -1;
        var m = adapters[matches[0]];
        if (m.Located || adapters.Where((_, i) => i != matches[0]).All(o => o.PciValid && !(DeviceIdsMatch(m.DeviceId, o.DeviceId) && (m.SubsystemId == 0 || o.SubsystemId == 0 || m.SubsystemId == o.SubsystemId)))) return matches[0];
        how = "it matches an NvAPI GPU without a PCI location whose model is not unique";
        return -1;
    }

    static bool Matches(Adapter a, Identity n) => a.PciValid && DeviceIdsMatch(a.DeviceId, n.DeviceId) &&
        !(a.SubsystemId != 0 && n.SubsystemId != 0 && a.SubsystemId != n.SubsystemId) &&
        !(a.Located && (n.Domain != 0 || n.Bus != a.Bus || n.Slot != a.Slot || n.HaveFunction && n.Function != 0));

    public static bool DeviceIdsMatch(uint left, uint right) => left != 0 && right != 0 && (left == right || NvidiaDevice(left) is { } l && NvidiaDevice(right) == l);

    static uint? NvidiaDevice(uint encoded)
    {
        uint low = encoded & 0xFFFF, high = encoded >> 16;
        if (encoded == 0 || encoded == 0x10DE) return null;
        if (encoded <= 0xFFFF) return encoded;
        if (low == 0x10DE && high != 0x10DE) return high;
        if (high == 0x10DE && low != 0 && low != 0x10DE) return low;
        return null;
    }

    public static bool ParseBdf(string text, out uint domain, out uint bus, out uint device, out uint function)
    {
        bus = device = function = 0;
        int p = 0;
        while (p < text.Length && text[p] is ' ' or '\t') p++;
        bool ok = Hex(text, ref p, 0xFFFF, out domain) && Next(text, ref p, ':') && Hex(text, ref p, 0xFF, out bus) && Next(text, ref p, ':') &&
            Hex(text, ref p, 0x1F, out device) && Next(text, ref p, '.') && Hex(text, ref p, 7, out function);
        while (p < text.Length && text[p] is ' ' or '\t' or '\r' or '\n') p++;
        return ok && p == text.Length;
    }

    static bool Next(string text, ref int p, char separator)
    {
        if (p >= text.Length || text[p] != separator) return false;
        p++;
        return true;
    }

    static bool Hex(string text, ref int p, uint max, out uint value)
    {
        value = 0;
        int start = p;
        ulong parsed = 0;
        for (; p < text.Length && char.IsAsciiHexDigit(text[p]); p++)
        {
            if (p - start == 8) return false;
            parsed = (parsed << 4) | (uint)(text[p] <= '9' ? text[p] - '0' : (text[p] | 0x20) - 'a' + 10);
        }
        if (p == start || parsed > max) return false;
        value = (uint)parsed;
        return true;
    }
}
