using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using AxiomPackagePriority;

static class NvmlTests
{
    [DllImport("aptest_missing_nvml.dll", EntryPoint = "nvmlInit_v2")]
    static extern int MissingLibrary();

    [DllImport("nvml.dll", EntryPoint = "aptest_missing_export")]
    static extern int MissingExport();

    public static void Run(Action<bool, string> check)
    {
        const double MB = 1 << 20;
        GpuReading none = new("", -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, ulong.MaxValue, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
        GpuReading Fresh() => Nvml.Read() ?? none;

        static string Smi(string arguments)
        {
            using var smi = Process.Start(new ProcessStartInfo("nvidia-smi", arguments) { RedirectStandardOutput = true, CreateNoWindow = true })!;
            string output = smi.StandardOutput.ReadToEnd();
            smi.WaitForExit();
            return output.Trim();
        }
        static double Number(string[] fields, int i) => fields.Length > i && double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;
        static bool Within(double value, double a, double b, double tolerance) => value >= Math.Min(a, b) - tolerance && value <= Math.Max(a, b) + tolerance;
        static string State(string report, string reason) => report.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith(reason + " ", StringComparison.Ordinal) && l.Contains(':'))?.Split(':')[1].Trim() ?? "missing";
        static int Size(Type owner, string name) => Marshal.SizeOf(owner.GetNestedType(name, BindingFlags.NonPublic)!);
        static int At(Type owner, string name, string field) => (int)Marshal.OffsetOf(owner.GetNestedType(name, BindingFlags.NonPublic)!, field);
        static double Counter(string path, string prefix)
        {
            if (Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr query) != 0) return double.NaN;
            try
            {
                uint size = 0;
                if (Native.PdhAddEnglishCounter(query, path, IntPtr.Zero, out IntPtr counter) != 0 || Native.PdhCollectQueryData(query) != 0
                    || Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, IntPtr.Zero) != 0x800007D2) return double.NaN;
                IntPtr buffer = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out uint count, buffer) != 0) return double.NaN;
                    return Enumerable.Range(0, (int)count).Select(i => buffer + i * 24)
                        .Where(item => (Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "").StartsWith(prefix, StringComparison.Ordinal))
                        .Sum(item => BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16)));
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            finally
            {
                Native.PdhCloseQuery(query);
            }
        }

        check(Nvml.Available && Nvml.Error == "", $"NVML loaded and GPU 0 opened: Available {Nvml.Available}, Error '{Nvml.Error}'");
        string driver = Smi("--query-gpu=driver_version --format=csv,noheader");
        check(Nvml.DriverVersion.Length > 0 && Nvml.DriverVersion == driver, $"driver version: NVML '{Nvml.DriverVersion}', nvidia-smi '{driver}'");

        var before = Fresh();
        string[] smi = Smi("--query-gpu=name,clocks.gr,clocks.mem,power.draw,power.limit,temperature.gpu,utilization.gpu --format=csv,noheader,nounits").Split(", ");
        var after = Fresh();
        Console.WriteLine($"info NVML before nvidia-smi: {before}");
        Console.WriteLine($"info nvidia-smi: {string.Join(" | ", smi)}");
        Console.WriteLine($"info NVML after nvidia-smi: {after}");
        check(before.Name == smi[0] && after.Name == smi[0], $"name: NVML '{before.Name}', nvidia-smi '{smi[0]}'");
        check(Within(Number(smi, 1), before.GraphicsMHz, after.GraphicsMHz, 30), $"graphics clock: NVML {before.GraphicsMHz} / {after.GraphicsMHz} MHz before / after, nvidia-smi {smi[1]} MHz (tolerance 30 MHz outside that pair)");
        check(Within(Number(smi, 2), before.MemoryMHz, after.MemoryMHz, 30), $"memory clock: NVML {before.MemoryMHz} / {after.MemoryMHz} MHz, nvidia-smi {smi[2]} MHz (tolerance 30 MHz)");
        check(Within(Number(smi, 3), before.PowerW, after.PowerW, 3), $"power draw: NVML {before.PowerW:F2} / {after.PowerW:F2} W, nvidia-smi {smi[3]} W (tolerance 3 W)");
        check(Math.Abs(Number(smi, 4) - before.PowerLimitW) < 0.006 && before.PowerLimitW == after.PowerLimitW, $"power limit: NVML enforced {before.PowerLimitW:F2} W, nvidia-smi power.limit {smi[4]} W (tolerance 0.005 W)");
        check(Within(Number(smi, 5), before.TemperatureC, after.TemperatureC, 2), $"temperature: NVML {before.TemperatureC} / {after.TemperatureC} C, nvidia-smi {smi[5]} C (tolerance 2 C)");
        check(Within(Number(smi, 6), before.LoadPercent, after.LoadPercent, 10) && before.LoadPercent is >= 0 and <= 100, $"GPU load: NVML {before.LoadPercent} / {after.LoadPercent}%, nvidia-smi {smi[6]}% (tolerance 10 points)");

        before = Fresh();
        string[] more = Smi("--query-gpu=clocks.max.gr,clocks.max.mem,power.min_limit,power.max_limit,power.default_limit,enforced.power.limit,memory.total,memory.used,memory.reserved,fan.speed,pstate,utilization.memory --format=csv,noheader,nounits").Split(", ");
        after = Fresh();
        Console.WriteLine($"info nvidia-smi: {string.Join(" | ", more)}");
        check(before.MaxGraphicsMHz == Number(more, 0) && before.MaxMemoryMHz == Number(more, 1),
            $"max clocks: NVML graphics {before.MaxGraphicsMHz} MHz, memory {before.MaxMemoryMHz} MHz; nvidia-smi {more[0]} / {more[1]} MHz");
        check(Math.Abs(before.PowerMinW - Number(more, 2)) < 0.006 && Math.Abs(before.PowerMaxW - Number(more, 3)) < 0.006 && Math.Abs(before.PowerDefaultW - Number(more, 4)) < 0.006 && Math.Abs(before.PowerLimitW - Number(more, 5)) < 0.006,
            $"power limits: NVML range {before.PowerMinW}-{before.PowerMaxW} W, default {before.PowerDefaultW} W, enforced {before.PowerLimitW} W; nvidia-smi {more[2]}-{more[3]} W, default {more[4]} W, enforced {more[5]} W (tolerance 0.005 W)");
        double smiUsed = Number(more, 7) + Number(more, 8);
        check(before.VramTotalMB == Number(more, 6) && Within(smiUsed, before.VramUsedMB, after.VramUsedMB, 64),
            $"VRAM: NVML used {before.VramUsedMB} / {after.VramUsedMB} MB of {before.VramTotalMB} MB; nvidia-smi used {more[7]} + reserved {more[8]} = {smiUsed} MiB of {more[6]} MiB (nvmlMemory_t v1 used includes reserved; tolerance 64 MiB)");
        check(Within(Number(more, 9), before.FanPercent, after.FanPercent, 2) && before.FanPercent >= 0 && more[10] == $"P{before.PState}" && before.PState == after.PState,
            $"fan {before.FanPercent} / {after.FanPercent}% (nvidia-smi {more[9]}%), P-state P{before.PState} (nvidia-smi {more[10]})");
        check(Within(Number(more, 11), before.MemoryLoadPercent, after.MemoryLoadPercent, 10) && before.MemoryLoadPercent is >= 0 and <= 100,
            $"memory controller load: NVML {before.MemoryLoadPercent} / {after.MemoryLoadPercent}%, nvidia-smi {more[11]}% (tolerance 10 points)");
        check(before.CoreOffsetMinMHz <= before.CoreOffsetMHz && before.CoreOffsetMHz <= before.CoreOffsetMaxMHz && before.MemoryOffsetMinMHz <= before.MemoryOffsetMHz && before.MemoryOffsetMHz <= before.MemoryOffsetMaxMHz,
            $"clock offsets at P0: graphics {before.CoreOffsetMHz} MHz in {before.CoreOffsetMinMHz} to {before.CoreOffsetMaxMHz}, memory {before.MemoryOffsetMHz} MHz in {before.MemoryOffsetMinMHz} to {before.MemoryOffsetMaxMHz}");

        bool decided = false;
        for (int attempt = 1; attempt <= 5 && !decided; attempt++)
        {
            before = Fresh();
            string report = Smi("-q -d PERFORMANCE");
            string active = Smi("--query-gpu=clocks_event_reasons.active --format=csv,noheader");
            after = Fresh();
            if (before.Reasons != after.Reasons) continue;
            decided = true;
            ulong smiMask = active.StartsWith("0x") && ulong.TryParse(active[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong m) ? m : ulong.MaxValue;
            string reliability = State(report, "Reliability"), board = State(report, "Board Limit");
            check(before.Reasons == smiMask && (reliability == "Active") == ((before.Reasons & Nvml.Reliability) != 0) && (board == "Active") == ((before.Reasons & Nvml.BoardLimit) != 0) && reliability != "missing" && board != "missing",
                $"clock event reasons (attempt {attempt}): NVML 0x{before.Reasons:X16}, nvidia-smi active {active}; nvidia-smi Reliability '{reliability}' vs bit 0x{Nvml.Reliability:X} {((before.Reasons & Nvml.Reliability) != 0 ? "set" : "clear")}, Board Limit '{board}' vs bit 0x{Nvml.BoardLimit:X} {((before.Reasons & Nvml.BoardLimit) != 0 ? "set" : "clear")}");
        }
        if (!decided) check(false, "clock event reasons changed during all 5 attempts: no stable comparison");
        ulong contractBits = GpuReasons.Idle | GpuReasons.ApplicationsClocks | GpuReasons.PowerCap | GpuReasons.HardwareSlowdown | GpuReasons.SyncBoost | GpuReasons.SoftwareThermal | GpuReasons.HardwareThermal | GpuReasons.PowerBrake | GpuReasons.DisplayClock;
        check(Nvml.BoardLimit == 0x200 && Nvml.Reliability == 0x400 && ((Nvml.BoardLimit | Nvml.Reliability) & contractBits) == 0,
            $"reason bits newer than Contracts.cs, as nvml.h (NVML API 13) defines them: BoardLimit 0x{Nvml.BoardLimit:X}, Reliability 0x{Nvml.Reliability:X}, overlap with the Contracts.cs bits 0x{(Nvml.BoardLimit | Nvml.Reliability) & contractBits:X}");

        check(Size(typeof(Nvml), "Utilization") == 8 && At(typeof(Nvml), "Utilization", "Memory") == 4 && Size(typeof(Nvml), "MemoryInfo") == 24 && At(typeof(Nvml), "MemoryInfo", "Used") == 16
            && Size(typeof(Nvml), "ClockOffset") == 24 && At(typeof(Nvml), "ClockOffset", "OffsetMHz") == 12 && At(typeof(Nvml), "ClockOffset", "MaxMHz") == 20 && new Nvml.ClockOffset(0, 0).Version == 0x01000018,
            $"NVML struct layouts as nvml.h: nvmlUtilization_t {Size(typeof(Nvml), "Utilization")} bytes, nvmlMemory_t {Size(typeof(Nvml), "MemoryInfo")} bytes (used at {At(typeof(Nvml), "MemoryInfo", "Used")}), nvmlClockOffset_v1_t {Size(typeof(Nvml), "ClockOffset")} bytes, version 0x{new Nvml.ClockOffset(0, 0).Version:X8}");
        check(Size(typeof(GpuInfo), "EnumAdapters") == 16 && At(typeof(GpuInfo), "EnumAdapters", "Adapters") == 8 && Size(typeof(GpuInfo), "AdapterInfo") == 20 && At(typeof(GpuInfo), "AdapterInfo", "LuidLow") == 4
            && At(typeof(GpuInfo), "AdapterInfo", "Sources") == 12 && At(typeof(GpuInfo), "AdapterInfo", "PrecisePresentRegionsPreferred") == 16 && Size(typeof(GpuInfo), "QueryInfo") == 24 && At(typeof(GpuInfo), "QueryInfo", "Type") == 4
            && At(typeof(GpuInfo), "QueryInfo", "Data") == 8 && At(typeof(GpuInfo), "QueryInfo", "Size") == 16,
            $"D3DKMT struct layouts as MSVC measured them from the SDK 10.0.26100.0 d3dkmthk.h: ENUMADAPTERS2 {Size(typeof(GpuInfo), "EnumAdapters")}, ADAPTERINFO {Size(typeof(GpuInfo), "AdapterInfo")}, QUERYADAPTERINFO {Size(typeof(GpuInfo), "QueryInfo")} bytes");

        check(Nvml.Get(() => (0, 42), -1) == 42 && Nvml.Get(() => (3, 42), -1) == -1 && Nvml.Get(() => (MissingExport(), 42), -1) == -1 && Nvml.Get(() => (MissingExport(), 1.5), -1.0) == -1.0,
            $"value that cannot be read: NVML success gives 42, NOT_SUPPORTED (3) gives {Nvml.Get(() => (3, 42), -1)}, a missing export gives {Nvml.Get(() => (MissingExport(), 42), -1)} (watts {Nvml.Get(() => (MissingExport(), 1.5), -1.0)})");
        string? missingExport = Nvml.Failure(MissingExport);
        check(missingExport != null && missingExport.StartsWith("NVML function missing: ") && missingExport.Contains("aptest_missing_export"), $"missing NVML export reported, not thrown: '{missingExport}'");
        string? notSupported = Nvml.Failure(() => 3);
        check(notSupported != null && notSupported.EndsWith(" (3)") && notSupported.Length > 4, $"NVML error code 3 described with nvmlErrorString: '{notSupported}'");

        int calls = 0;
        Nvml.Open(MissingLibrary);
        bool missingAvailable = Nvml.Available;
        string missingError = Nvml.Error, missingDriver = Nvml.DriverVersion;
        var missingRead = Nvml.Read();
        string? missingWrite = NvmlControl.Write(Nvml.Read(), _ => null, ("never", () => { calls++; return 0; }));
        Nvml.Open(Nvml.nvmlInit_v2);
        check(!missingAvailable && missingError.StartsWith("NVML not found: ") && missingError.Contains("aptest_missing_nvml.dll") && missingRead == null && missingDriver == "" && missingWrite == missingError && calls == 0,
            $"NVML library missing: Available {missingAvailable}, Error '{missingError}', Read {(missingRead == null ? "null" : "not null")}, driver '{missingDriver}', a setter gate returns the error and makes {calls} NVML calls");
        check(Nvml.Available && Nvml.Error == "" && Nvml.Read() is { Name.Length: > 0 } && Nvml.DriverVersion == driver, $"NVML opened again after the missing-library test: Available {Nvml.Available}, driver '{Nvml.DriverVersion}'");

        var card = new GpuReading("test card", 2400, 10501, 2800, 10501, 50, 400, 200, 400, 350, 40, 3, 1, Nvml.Reliability, 3000, 12282, 30, 0, 0, 0, -500, 800, -1000, 3000);
        double[] powerIn = [200, 350, 400], powerOut = [199.99, 400.01, 0, -1, double.NaN, double.PositiveInfinity];
        check(powerIn.All(w => NvmlControl.CheckPowerLimit(card, w) == null) && powerOut.All(w => NvmlControl.CheckPowerLimit(card, w) != null) && NvmlControl.CheckPowerLimit(card with { PowerMinW = -1, PowerMaxW = -1 }, 300) == "power limit range unknown",
            $"power limit check against 200-400 W: accepts {string.Join(", ", powerIn)}; rejects {string.Join(", ", powerOut)} (e.g. '{NvmlControl.CheckPowerLimit(card, 400.01)}'); unknown range rejects 300: '{NvmlControl.CheckPowerLimit(card with { PowerMinW = -1, PowerMaxW = -1 }, 300)}'");
        (int, int)[] offsetIn = [(0, 0), (-500, -1000), (800, 3000), (-500, 3000)], offsetOut = [(801, 0), (-501, 0), (0, 3001), (0, -1001)];
        check(offsetIn.All(o => NvmlControl.CheckClockOffsets(card, o.Item1, o.Item2) == null) && offsetOut.All(o => NvmlControl.CheckClockOffsets(card, o.Item1, o.Item2) != null)
            && NvmlControl.CheckClockOffsets(card with { CoreOffsetMinMHz = -1, CoreOffsetMaxMHz = -1 }, 0, 0) == "graphics clock offset range unknown" && NvmlControl.CheckClockOffsets(card with { MemoryOffsetMinMHz = -1, MemoryOffsetMaxMHz = -1 }, 0, 0) == "memory clock offset range unknown",
            $"clock offset check against graphics -500 to 800, memory -1000 to 3000: accepts {string.Join(" ", offsetIn)}; rejects {string.Join(" ", offsetOut)} (e.g. '{NvmlControl.CheckClockOffsets(card, 0, 3001)}'); unreadable ranges rejected");
        (int, int)[] lockIn = [(1, 2800), (1500, 2500), (2800, 2800)], lockOut = [(0, 1000), (-5, 100), (2000, 1000), (1000, 2801)];
        check(lockIn.All(l => NvmlControl.CheckLockedClocks(card, l.Item1, l.Item2) == null) && lockOut.All(l => NvmlControl.CheckLockedClocks(card, l.Item1, l.Item2) != null) && NvmlControl.CheckLockedClocks(card with { MaxGraphicsMHz = -1 }, 1000, 2000) == "maximum graphics clock unknown",
            $"locked clock check against 1-2800 MHz: accepts {string.Join(" ", lockIn)}; rejects {string.Join(" ", lockOut)} (e.g. '{NvmlControl.CheckLockedClocks(card, 1000, 2801)}'); unknown maximum rejected");

        Func<int> Counting(int code) => () => { calls++; return code; };
        calls = 0;
        string? tooHigh = NvmlControl.Write(card, r => NvmlControl.CheckPowerLimit(r, 450), ("power limit", Counting(0)));
        int tooHighCalls = calls;
        string? inRange = NvmlControl.Write(card, r => NvmlControl.CheckPowerLimit(r, 300), ("power limit", Counting(0)));
        check(tooHigh != null && tooHighCalls == 0 && inRange == null && calls == 1, $"setter gate: 450 W rejected before the NVML call ('{tooHigh}', {tooHighCalls} calls), 300 W passed to it ({calls - tooHighCalls} call, result {inRange ?? "null"})");
        calls = 0;
        string? offsetsOk = NvmlControl.Write(card, r => NvmlControl.CheckClockOffsets(r, 100, 500), ("graphics clock offset", Counting(0)), ("memory clock offset", Counting(0)));
        int bothCalls = calls;
        string? refused = NvmlControl.Write(card, r => NvmlControl.CheckClockOffsets(r, 100, 500), ("graphics clock offset", Counting(4)), ("memory clock offset", Counting(0)));
        check(offsetsOk == null && bothCalls == 2 && refused != null && refused.StartsWith("graphics clock offset: ") && refused.EndsWith(" (4)") && calls == 3,
            $"setter gate: in-range offsets make both NVML calls ({bothCalls}); an NVML refusal of the first stops before the second ({calls - bothCalls} call) and returns '{refused}'");

        var procs = new List<Native.Proc> { new(10, 1, "game.exe"), new(20, 1, "browser.exe"), new(30, 1, "idle.exe"), new(40, 1, "copy.exe"), new(50, 1, "small.exe"), new(60, 1, "shared.exe"), new(70, 1, "nogpu.exe"), new(10, 1, "game.exe") };
        string nv = "luid_0x00000000_0x00016FFC_phys_0", soft = "luid_0x00000000_0x0001878C_phys_0";
        var engines = new List<(string Name, double Value)>
        {
            ($"pid_10_{nv}_eng_0_engtype_3D", 30), ($"pid_10_{nv}_eng_1_engtype_3D", 25), ($"pid_10_{nv}_eng_10_engtype_Copy", 40),
            ($"pid_20_{nv}_eng_0_engtype_3D", 70), ($"pid_20_{soft}_eng_0_engtype_3D", 50),
            ($"pid_40_{nv}_eng_10_engtype_Copy", 20), ($"pid_40_{nv}_eng_11_engtype_Copy", 20), ($"pid_40_{nv}_eng_12_engtype_Copy", 20), ($"pid_40_{nv}_eng_0_engtype_3D", 35),
            ($"pid_99_{nv}_eng_0_engtype_3D", 90), ("garbage", 80), ("pid_x_luid", 80), ("pid_", 80),
        };
        var dedicated = new List<(string Name, double Value)> { ($"pid_10_{nv}", 3.5 * MB), ($"pid_30_{nv}", 100 * MB), ($"pid_30_{soft}", 28 * MB), ($"pid_50_{nv}", 10 * MB), ($"pid_60_{nv}", 5 * MB), ($"pid_99_{nv}", 1000 * MB) };
        var shared = new List<(string Name, double Value)> { ($"pid_20_{nv}", 12 * MB), ($"pid_30_{nv}", 2 * MB), ($"pid_60_{nv}", 20 * MB) };
        var rows = GpuInfo.Combine(procs, engines, dedicated, shared);
        GpuProcess[] expected = [new(20, "browser.exe", 100, 0, 12), new(40, "copy.exe", 60, 0, 0), new(10, "game.exe", 55, 3, 0), new(30, "idle.exe", 0, 128, 2), new(60, "shared.exe", 0, 5, 20), new(50, "small.exe", 0, 10, 0)];
        check(rows.SequenceEqual(expected), $"per-process GPU from counter instances (sum per engine type, maximum over types, capped at 100; memory summed per pid in MB; unknown pids and malformed names left out; sorted by load then memory): {string.Join("; ", rows.Select(r => $"{r.Pid} {r.Name} {r.LoadPercent}% {r.DedicatedMB}+{r.SharedMB} MB"))}");

        var snapshot = Native.Snapshot();
        GpuInfo.Processes(snapshot);
        Thread.Sleep(1000);
        snapshot = Native.Snapshot();
        var live = GpuInfo.Processes(snapshot);
        var names = snapshot.ToDictionary(p => p.Pid, p => p.Name);
        var dwm = live.FirstOrDefault(p => p.Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"info GPU processes ({live.Count}), first 12: {string.Join("; ", live.Take(12).Select(p => $"{p.Name} pid {p.Pid} {p.LoadPercent:F1}% {p.DedicatedMB}+{p.SharedMB} MB"))}");
        check(dwm != null && dwm.DedicatedMB > 0, $"dwm.exe in the per-process GPU list with dedicated memory: {(dwm == null ? "missing" : $"pid {dwm.Pid}, {dwm.LoadPercent:F1}%, dedicated {dwm.DedicatedMB} MB, shared {dwm.SharedMB} MB")}");
        double dwmDedicated = Counter(@"\GPU Process Memory(*)\Dedicated Usage", $"pid_{dwm?.Pid}_") / MB, dwmShared = Counter(@"\GPU Process Memory(*)\Shared Usage", $"pid_{dwm?.Pid}_") / MB;
        check(dwm != null && Math.Abs(dwm.DedicatedMB - dwmDedicated) <= 32 && Math.Abs(dwm.SharedMB - dwmShared) <= 32,
            $"dwm.exe memory against a separate PDH query of the same counters: dedicated {dwm?.DedicatedMB} vs {dwmDedicated:F1} MB, shared {dwm?.SharedMB} vs {dwmShared:F1} MB (tolerance 32 MB)");
        var card0 = Fresh();
        Console.WriteLine($"info Dedicated Usage summed over {live.Count} processes: {live.Sum(p => p.DedicatedMB)} MB, Shared Usage {live.Sum(p => p.SharedMB)} MB; NVML used {card0.VramUsedMB} of {card0.VramTotalMB} MB; processes above the card's total: {string.Join(", ", live.Where(p => p.DedicatedMB > card0.VramTotalMB).Select(p => $"{p.Name} pid {p.Pid} {p.DedicatedMB} MB"))}");
        bool ordered = live.Zip(live.Skip(1)).All(p => p.First.LoadPercent > p.Second.LoadPercent || (p.First.LoadPercent == p.Second.LoadPercent && p.First.DedicatedMB + p.First.SharedMB >= p.Second.DedicatedMB + p.Second.SharedMB));
        check(live.Count > 1 && ordered && live.All(p => p.LoadPercent is >= 0 and <= 100 && p.DedicatedMB >= 0 && p.SharedMB >= 0 && names.GetValueOrDefault(p.Pid) == p.Name) && live.Select(p => p.Pid).Distinct().Count() == live.Count,
            $"live list: {live.Count} processes, one row each, names from the process snapshot, loads 0-100%, sorted by load then memory: {ordered}");

        string hags = GpuInfo.HardwareScheduling();
        check(hags is "On" or "Off" or "Not supported", $"hardware-accelerated GPU scheduling on the NVIDIA adapter (D3DKMT WDDM 2.7 caps): {hags}");
        check(GpuInfo.Scheduling(0) == "Not supported" && GpuInfo.Scheduling(2) == "Not supported" && GpuInfo.Scheduling(1) == "Off" && GpuInfo.Scheduling(9) == "Off" && GpuInfo.Scheduling(3) == "On" && GpuInfo.Scheduling(0xB) == "On",
            $"scheduling caps: 0x0 {GpuInfo.Scheduling(0)}, 0x2 {GpuInfo.Scheduling(2)}, 0x1 {GpuInfo.Scheduling(1)}, 0x9 {GpuInfo.Scheduling(9)}, 0x3 {GpuInfo.Scheduling(3)}, 0xB {GpuInfo.Scheduling(0xB)}");

        string gameMode = GpuInfo.GameMode();
        object? gameValue = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AutoGameModeEnabled", null);
        check(gameMode == gameValue switch { null => "On (Windows default)", 0 => "Off", 1 => "On", _ => "Unknown" }, $"Game Mode: {gameMode} (AutoGameModeEnabled {gameValue ?? "absent"})");
        const string testKey = @"HKEY_CURRENT_USER\Software\AxiomPackagePriorityTest\GameMode";
        Registry.SetValue(testKey, "AutoGameModeEnabled", 0, RegistryValueKind.DWord);
        string off = GpuInfo.GameMode(testKey);
        Registry.SetValue(testKey, "AutoGameModeEnabled", 1, RegistryValueKind.DWord);
        string on = GpuInfo.GameMode(testKey);
        Registry.SetValue(testKey, "AutoGameModeEnabled", "1", RegistryValueKind.String);
        string text = GpuInfo.GameMode(testKey);
        using (var key = Registry.CurrentUser.OpenSubKey(@"Software\AxiomPackagePriorityTest\GameMode", true)) key!.DeleteValue("AutoGameModeEnabled");
        string absent = GpuInfo.GameMode(testKey);
        Registry.CurrentUser.DeleteSubKey(@"Software\AxiomPackagePriorityTest\GameMode");
        string missingKey = GpuInfo.GameMode(testKey);
        check(off == "Off" && on == "On" && text == "Unknown" && absent == "On (Windows default)" && missingKey == "On (Windows default)",
            $"Game Mode from a test key: DWORD 0 {off}, DWORD 1 {on}, string \"1\" {text}, value absent {absent}, key absent {missingKey}");
    }
}
