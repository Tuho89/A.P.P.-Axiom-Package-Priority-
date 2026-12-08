using System.Runtime.InteropServices;
using System.Text;

namespace AxiomPackagePriority;

static class Nvml
{
    public const ulong BoardLimit = 0x200, Reliability = 0x400;
    internal const int Graphics = 0, Memory = 2;
    const int GpuSensor = 0;
    static IntPtr device;

    public static bool Available { get; private set; }
    public static string Error { get; private set; } = "";
    public static string DriverVersion { get; private set; } = "";
    internal static IntPtr Device => device;

    static Nvml() => Open(nvmlInit_v2);

    internal static void Open(Func<int> init)
    {
        Error = Failure(init) ?? Failure(() => nvmlDeviceGetHandleByIndex_v2(0, out device)) ?? "";
        Available = Error == "";
        var version = new byte[80];
        DriverVersion = Available ? Get(() => (nvmlSystemGetDriverVersion(version, (uint)version.Length), Text(version)), "") : "";
    }

    public static GpuReading? Read()
    {
        if (!Available) return null;
        var name = new byte[96];
        var (minW, maxW) = Get(() => (nvmlDeviceGetPowerManagementLimitConstraints(device, out uint min, out uint max), (min / 1000.0, max / 1000.0)), (-1.0, -1.0));
        var (load, memoryLoad) = Get(() => (nvmlDeviceGetUtilizationRates(device, out var u), ((int)u.Gpu, (int)u.Memory)), (-1, -1));
        var (used, total) = Get(() => (nvmlDeviceGetMemoryInfo(device, out var m), ((long)(m.Used >> 20), (long)(m.Total >> 20))), (-1L, -1L));
        var core = Offsets(Graphics);
        var memory = Offsets(Memory);
        return new GpuReading(
            Get(() => (nvmlDeviceGetName(device, name, (uint)name.Length), Text(name)), ""),
            Clock(nvmlDeviceGetClockInfo, Graphics), Clock(nvmlDeviceGetClockInfo, Memory), Clock(nvmlDeviceGetMaxClockInfo, Graphics), Clock(nvmlDeviceGetMaxClockInfo, Memory),
            Watts(nvmlDeviceGetPowerUsage), Watts(nvmlDeviceGetEnforcedPowerLimit), minW, maxW, Watts(nvmlDeviceGetPowerManagementDefaultLimit),
            Get(() => (nvmlDeviceGetTemperature(device, GpuSensor, out uint t), (int)t), -1), load, memoryLoad,
            Get(() => (nvmlDeviceGetCurrentClocksEventReasons(device, out ulong r), r), ulong.MaxValue),
            used, total,
            Get(() => (nvmlDeviceGetFanSpeed(device, out uint f), (int)f), -1),
            Get(() => (nvmlDeviceGetPerformanceState(device, out int p), p is >= 0 and <= 15 ? p : -1), -1),
            core.Offset, memory.Offset, core.Min, core.Max, memory.Min, memory.Max);
    }

    internal static string? Failure(Func<int> call)
    {
        try
        {
            int code = call();
            return code == 0 ? null : $"{Marshal.PtrToStringAnsi(nvmlErrorString(code))} ({code})";
        }
        catch (DllNotFoundException e)
        {
            return "NVML not found: " + e.Message;
        }
        catch (EntryPointNotFoundException e)
        {
            return "NVML function missing: " + e.Message;
        }
    }

    internal static T Get<T>(Func<(int Code, T Value)> read, T failed)
    {
        try
        {
            var (code, value) = read();
            return code == 0 ? value : failed;
        }
        catch (EntryPointNotFoundException)
        {
            return failed;
        }
    }

    static int Clock(ClockQuery query, int type) => Get(() => (query(device, type, out uint v), (int)v), -1);

    static double Watts(Query query) => Get(() => (query(device, out uint v), v / 1000.0), -1.0);

    static (int Offset, int Min, int Max) Offsets(int type)
    {
        var info = new ClockOffset(type, 0);
        return Get(() => (nvmlDeviceGetClockOffsets(device, ref info), (info.OffsetMHz, info.MinMHz, info.MaxMHz)), (-1, -1, -1));
    }

    static string Text(byte[] buffer) => Encoding.ASCII.GetString(buffer).Split('\0')[0];

    delegate int Query(IntPtr device, out uint value);

    delegate int ClockQuery(IntPtr device, int type, out uint value);

    [StructLayout(LayoutKind.Sequential)]
    struct Utilization
    {
        public uint Gpu, Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MemoryInfo
    {
        public ulong Total, Free, Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ClockOffset(int type, int offsetMHz)
    {
        public uint Version = (uint)Marshal.SizeOf<ClockOffset>() | 1u << 24;
        public int Type = type, PState = 0, OffsetMHz = offsetMHz, MinMHz, MaxMHz;
    }

    [DllImport("nvml.dll")]
    internal static extern int nvmlInit_v2();

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

    [DllImport("nvml.dll")]
    static extern IntPtr nvmlErrorString(int result);

    [DllImport("nvml.dll")]
    static extern int nvmlSystemGetDriverVersion(byte[] version, uint length);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint clock);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint clock);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint power);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint limit);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetPowerManagementLimitConstraints(IntPtr device, out uint minLimit, out uint maxLimit);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetPowerManagementDefaultLimit(IntPtr device, out uint defaultLimit);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetCurrentClocksEventReasons(IntPtr device, out ulong clocksEventReasons);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo memory);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speed);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetPerformanceState(IntPtr device, out int pState);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceGetClockOffsets(IntPtr device, ref ClockOffset info);
}

sealed class NvmlControl : IGpuControl
{
    public GpuReading? Read() => Nvml.Read();

    public string? SetPowerLimit(double watts) =>
        Write(Nvml.Read(), r => CheckPowerLimit(r, watts), ("power limit", () => nvmlDeviceSetPowerManagementLimit(Nvml.Device, (uint)Math.Round(watts * 1000))));

    public string? SetClockOffsets(int coreMHz, int memoryMHz) =>
        Write(Nvml.Read(), r => CheckClockOffsets(r, coreMHz, memoryMHz), ("graphics clock offset", () => SetOffset(Nvml.Graphics, coreMHz)), ("memory clock offset", () => SetOffset(Nvml.Memory, memoryMHz)));

    public string? LockGraphicsClocks(int minMHz, int maxMHz) =>
        Write(Nvml.Read(), r => CheckLockedClocks(r, minMHz, maxMHz), ("graphics clock lock", () => nvmlDeviceSetGpuLockedClocks(Nvml.Device, (uint)minMHz, (uint)maxMHz)));

    public string? ResetGraphicsClocks() => Write(Nvml.Read(), _ => null, ("graphics clock reset", () => nvmlDeviceResetGpuLockedClocks(Nvml.Device)));

    public static string? CheckPowerLimit(GpuReading r, double watts) =>
        r.PowerMinW < 0 || r.PowerMaxW < 0 ? "power limit range unknown"
        : watts >= r.PowerMinW && watts <= r.PowerMaxW ? null
        : $"power limit {watts} W is outside {r.PowerMinW} to {r.PowerMaxW} W";

    public static string? CheckClockOffsets(GpuReading r, int coreMHz, int memoryMHz) =>
        Range("graphics clock offset", coreMHz, r.CoreOffsetMinMHz, r.CoreOffsetMaxMHz) ?? Range("memory clock offset", memoryMHz, r.MemoryOffsetMinMHz, r.MemoryOffsetMaxMHz);

    public static string? CheckLockedClocks(GpuReading r, int minMHz, int maxMHz) =>
        r.MaxGraphicsMHz <= 0 ? "maximum graphics clock unknown"
        : minMHz > 0 && minMHz <= maxMHz && maxMHz <= r.MaxGraphicsMHz ? null
        : $"locked graphics clocks {minMHz} to {maxMHz} MHz are outside 1 to {r.MaxGraphicsMHz} MHz";

    internal static string? Write(GpuReading? reading, Func<GpuReading, string?> check, params (string What, Func<int> Call)[] steps)
    {
        if (reading == null) return Nvml.Error;
        if (check(reading) is string rejected) return rejected;
        foreach (var (what, call) in steps)
            if (Nvml.Failure(call) is string failed) return $"{what}: {failed}";
        return null;
    }

    static string? Range(string what, int value, int min, int max) =>
        min == -1 && max == -1 ? what + " range unknown"
        : value >= min && value <= max ? null
        : $"{what} {value} MHz is outside {min} to {max} MHz";

    static int SetOffset(int type, int mhz)
    {
        var info = new Nvml.ClockOffset(type, mhz);
        return nvmlDeviceSetClockOffsets(Nvml.Device, ref info);
    }

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceSetPowerManagementLimit(IntPtr device, uint limit);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceSetClockOffsets(IntPtr device, ref Nvml.ClockOffset info);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceSetGpuLockedClocks(IntPtr device, uint minGpuClockMHz, uint maxGpuClockMHz);

    [DllImport("nvml.dll")]
    static extern int nvmlDeviceResetGpuLockedClocks(IntPtr device);
}
