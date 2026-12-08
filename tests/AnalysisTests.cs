using System.Diagnostics;
using System.Globalization;

namespace AxiomPackagePriority;

static class AnalysisTests
{
    static readonly DateTime Start = new(2026, 11, 21, 9, 0, 0, DateTimeKind.Local);
    const ulong Others = GpuReasons.Idle | GpuReasons.ApplicationsClocks | GpuReasons.SyncBoost | GpuReasons.DisplayClock;

    static GpuReading Gpu(int load, ulong reasons = 0, double power = 200, int temperature = 60, int graphics = 2500, int memory = 10501, long vram = 8000, int fan = 50) =>
        new("RTX 4090", graphics, memory, 2800, 10501, power, 300, 100, 450, 350, temperature, load, 30, reasons, vram, 24564, fan, 0, 0, 0, -1000, 1000, -2000, 6000);

    static MemoryReading Memory(long available, double pageReads, long total = 32768) => new(total, available, 1000, 2000, 300, 20000, 40000, pageReads, 500);

    static SessionRow Row(long second, double fps, GpuReading? gpu = null, double busy = 2, int threads = 8, MemoryReading? memory = null) => new(second, fps, gpu, busy, threads, 4, memory, null);

    static Session Make(IEnumerable<SessionRow> rows, params SessionEvent[] events) => new("Test.exe", Start, Start.AddHours(1), 1, 3, 0, GpuMode.Analysis, rows.ToArray(), events);

    static Session Many(int count, Func<int, SessionRow> row) => Make(Enumerable.Range(0, count).Select(row));

    static bool Same(double[] a, double[] b) => a.Length == b.Length && a.Zip(b).All(p => p.First.Equals(p.Second));

    static string Join<T>(IEnumerable<T> values) => string.Join(", ", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture)));

    public static void Run(Action<bool, string> check)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Classification(check);
            Limits(check);
            Statistics(check);
            Unreadable(check);
            Suggestions(check);
            Recording(check);
            Storage(check);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    static void Classification(Action<bool, string> check)
    {
        var fps = new SortedDictionary<long, double>();
        foreach (long s in Enumerable.Range(0, 60).Concat(Enumerable.Range(100, 11)).Concat(Enumerable.Range(200, 46)).Concat(Enumerable.Range(300, 11))) fps[s] = 100;
        (fps[5], fps[9], fps[10], fps[11], fps[12], fps[14], fps[15], fps[16], fps[17], fps[18], fps[30]) = (10, 10, 79, 80, 81, 120, 119, 150, 160, 70, double.NaN);
        (fps[40], fps[41], fps[42], fps[100], fps[110], fps[241], fps[243], fps[309], fps[310]) = (50, 45, 55, 10, 10, 50, 50, double.NaN, 10);
        fps.Remove(242);
        var rows = fps.Select(p => Row(p.Key, p.Value)).ToArray();
        var report = Analysis.Analyze(Make(rows, new SessionEvent(12, "test event")));
        string Text(Report r, SessionRow[] on) => string.Join(", ", r.Markers.Select(m => $"{on[m.Index].Second} {m.Kind}"));
        check(Text(report, rows) == "10 dip, 12 event, 14 spike, 16 spike, 18 dip, 40 dip, 110 dip, 241 dip, 243 dip",
            "FPS 100 with 10 at s 5 and s 9 (5 and 9 earlier seconds: not judged), 79 and 80 at s 10-11 (one dip), 81 (not a dip), 120 (spike), 119 (not), 150 and 160 at s 16-17 (one spike), 70 (dip), NaN at s 30, 50, 45, 55 at s 40-42 (one dip), " +
            "10 right after a 40 s gap (no earlier second in 30 s: not judged), 10 at s 110 (10 earlier seconds: dip), 50 at s 241 and 243 around the missing s 242 (two dips), 10 at s 310 after 9 seconds of 100 and a NaN second (not judged); an event at s 12 sorted in by row: " + Text(report, rows));
        check(report.Stats.Dips == 6 && report.Stats.Spikes == 2, $"dip and spike counts are the merged markers: {report.Stats.Dips} dips, {report.Stats.Spikes} spikes");
        var texts = report.Markers.Where(m => m.Kind != "event" && rows[m.Index].Second is 10 or 14 or 16 or 40).Select(m => m.Text).ToArray();
        check(texts.SequenceEqual(["Dip to 79 FPS for 2 s (previous 30 s median 100 FPS)", "Spike to 120 FPS for 1 s (previous 30 s median 100 FPS)", "Spike to 160 FPS for 2 s (previous 30 s median 100 FPS)", "Dip to 45 FPS for 3 s (previous 30 s median 100 FPS)"]),
            "marker text names the run's extreme and length (80 at s 11 is a dip, 81 at s 12 and 119 at s 15 are not): " + string.Join(" | ", texts));
        var window = Many(41, i => Row(i, i < 25 ? 100 : i < 40 ? 50 : 61));
        var edge = Analysis.Analyze(window);
        string? first = edge.Markers.FirstOrDefault()?.Text;
        check(Text(edge, [.. window.Rows]) == "25 dip" && first == "Dip to 50 FPS for 15 s (previous 30 s median 100 FPS)",
            "the window is the previous 30 s exactly: 61 FPS at s 40 after 15 s of 100 and 15 s of 50 (median 75) is neither a dip nor a spike; with s 9 (100) it would be a dip, without s 10 a spike: " + Text(edge, [.. window.Rows]) + ", " + first);
        var zero = Analysis.Analyze(Many(45, i => Row(i, i < 40 ? 0 : 5 * (i - 40))));
        check(zero.Markers.Count == 0 && zero.Stats.Dips == 0 && zero.Stats.Spikes == 0, $"40 s at 0 FPS (median 0) then 0, 5, 10, 15, 20 FPS: no dip and no spike against a median of 0 ({zero.Markers.Count} markers)");
    }

    static void Limits(Action<bool, string> check)
    {
        (string What, SessionRow Row, string Expected)[] cases =
        [
            ("GPU load 95%", Row(0, 100, Gpu(95)), "gpu"),
            ("GPU load 94%", Row(0, 100, Gpu(94)), ""),
            ("power cap reason at 70% load", Row(0, 100, Gpu(70, GpuReasons.PowerCap)), "gpu capped"),
            ("hardware slowdown reason at 70% load (not counted as thermal)", Row(0, 100, Gpu(70, GpuReasons.HardwareSlowdown)), "gpu"),
            ("software thermal reason at 70% load", Row(0, 100, Gpu(70, GpuReasons.SoftwareThermal)), "gpu thermal"),
            ("hardware thermal reason at 70% load", Row(0, 100, Gpu(70, GpuReasons.HardwareThermal)), "gpu thermal"),
            ("power brake reason at 70% load (not counted as power cap)", Row(0, 100, Gpu(70, GpuReasons.PowerBrake)), "gpu"),
            ("idle, applications clocks, sync boost and display clock reasons at 70% load", Row(0, 100, Gpu(70, Others)), ""),
            ("no GPU reading, CPU 2 of 8 threads", Row(0, 100), ""),
            ("CPU 8 of 10 threads busy, GPU 84%", Row(0, 100, Gpu(84), 8, 10), "cpu"),
            ("CPU 8 of 10, GPU 85%", Row(0, 100, Gpu(85), 8, 10), ""),
            ("CPU 8 of 10, no GPU reading", Row(0, 100, null, 8, 10), "cpu"),
            ("CPU 7.9 of 10, GPU 50%", Row(0, 100, Gpu(50), 7.9, 10), ""),
            ("CPU busy 8 with 0 threads (CPU unknown), GPU 50%", Row(0, 100, Gpu(50), 8, 0), ""),
            ("GPU 59%, CPU 5.9 of 10", Row(0, 100, Gpu(59), 5.9, 10), "eased"),
            ("GPU 60%, CPU 5.9 of 10", Row(0, 100, Gpu(60), 5.9, 10), ""),
            ("GPU 59%, CPU 6 of 10", Row(0, 100, Gpu(59), 6, 10), ""),
            ("no GPU reading, CPU 1 of 10", Row(0, 100, null, 1, 10), ""),
            ("power cap at 70% load with CPU 8 of 10: both bound", Row(0, 100, Gpu(70, GpuReasons.PowerCap), 8, 10), "gpu cpu capped"),
        ];
        foreach (var (what, row, expected) in cases)
        {
            var s = Analysis.Analyze(Make([row])).Stats;
            var shares = new[] { (s.GpuBoundShare, "gpu"), (s.CpuBoundShare, "cpu"), (s.EasedShare, "eased"), (s.PowerCappedShare, "capped"), (s.ThermalShare, "thermal") };
            string got = string.Join(" ", shares.Where(x => x.Item1 == 1).Select(x => x.Item2));
            check(got == expected && shares.All(x => x.Item1 is 0 or 1), $"one second, {what}: {(got.Length == 0 ? "none" : got)}");
        }
        var all = Analysis.Analyze(Make(cases.Select((c, i) => c.Row with { Second = i }))).Stats;
        check(all.Seconds == 19 && all.GpuBoundShare == 7 / 19.0 && all.CpuBoundShare == 3 / 19.0 && all.EasedShare == 1 / 19.0 && all.PowerCappedShare == 2 / 19.0 && all.ThermalShare == 2 / 19.0,
            $"the 19 seconds in one session: shares of all seconds GPU-bound {all.GpuBoundShare * 19:F0}/19, CPU-bound {all.CpuBoundShare * 19:F0}/19, eased {all.EasedShare * 19:F0}/19, power-capped {all.PowerCappedShare * 19:F0}/19, thermal {all.ThermalShare * 19:F0}/19");
    }

    static Session StatsSession()
    {
        int[] loads = [98, 98, 70, 70, 50, 50, 50, 70, 70];
        ulong[] reasons = [0, 0, GpuReasons.PowerCap, GpuReasons.SoftwareThermal, 0, 0, 0, 0, 0];
        long[] available = [16384, 8192, 24576, 32768, 4096];
        double[] reads = [0, 10, 20, 30, 140];
        var rows = Enumerable.Range(0, 9).Select(i => new SessionRow(i, i == 8 ? 180 : 10 * (i + 1), Gpu(loads[i], reasons[i], 100 + 10 * i, 60 + i, 2000 + 10 * i, 10000 + i, 5000 + 100 * i, 40 + i),
            i == 5 ? 8 : 1, i == 5 ? 10 : 8, 2 + i % 3, i < 5 ? Memory(available[i], reads[i]) : null, i < 3 ? new ProcessMemory(4242, "Test.exe", 7000 + 100 * i, 8000, 100, 1, 0.5) : null)).ToList();
        rows.Add(new SessionRow(9, double.NaN, null, 9, 10, 2, null, null));
        return Make(rows, new SessionEvent(4, "power limit 300 W"));
    }

    static void Statistics(Action<bool, string> check)
    {
        var report = Analysis.Analyze(StatsSession());
        var s = report.Stats;
        (string Name, double Got, double Expected)[] stats =
        [
            ("seconds (rows)", s.Seconds, 10), ("average FPS of 10..80 and 180 (NaN skipped)", s.AverageFps, 60), ("1% low FPS: lowest 1 of 9 values", s.LowFps, 10), ("median FPS", s.MedianFps, 50),
            ("GPU-bound share: loads 98, 98, a power cap, a thermal reason", s.GpuBoundShare, 0.4), ("CPU-bound share: 8 of 10 at GPU 50%, 9 of 10 without GPU", s.CpuBoundShare, 0.2),
            ("eased share: GPU 50% with CPU 1 of 8, twice", s.EasedShare, 0.2), ("power-capped share", s.PowerCappedShare, 0.1), ("thermal share", s.ThermalShare, 0.1),
            ("average power of 100..180 W", s.AveragePowerW, 140), ("max power", s.MaxPowerW, 180), ("max temperature", s.MaxTemperatureC, 68),
            ("average graphics clock of 2000..2080 MHz", s.AverageGraphicsMHz, 2040), ("average memory clock of 10000..10008 MHz", s.AverageMemoryMHz, 10004),
            ("peak VRAM", s.PeakVramMB, 5800), ("peak RAM pressure: 4096 of 32768 MB available", s.PeakRamPressure, 87.5),
            ("average page reads of 0, 10, 20, 30, 140", s.AveragePageReads, 40), ("peak page reads", s.PeakPageReads, 140),
        ];
        foreach (var (name, got, expected) in stats) check(got.Equals(expected), $"stat {name}: {got.ToString(CultureInfo.InvariantCulture)} (by hand {expected.ToString(CultureInfo.InvariantCulture)})");

        var scrambled = Analysis.Analyze(Many(200, i => Row(i, (i * 7) % 200 + 1))).Stats;
        check(scrambled.LowFps == 1.5 && scrambled.AverageFps == 100.5 && scrambled.MedianFps == 100.5,
            $"200 seconds holding 1..200 FPS in scrambled order: 1% low = mean of the lowest 2 = {scrambled.LowFps}, average {scrambled.AverageFps}, median of an even count {scrambled.MedianFps}");

        double N = double.NaN;
        (string Name, string Unit, Color? Color, bool Combined, double[] Values)[] series =
        [
            ("FPS", "FPS", Ui.Gold, true, [10, 20, 30, 40, 50, 60, 70, 80, 180, N]),
            ("GPU struggle", "%", Ui.Blue, true, [98, 98, 70, 70, 50, 50, 50, 70, 70, N]),
            ("CPU struggle", "%", null, true, [12.5, 12.5, 12.5, 12.5, 12.5, 80, 12.5, 12.5, 12.5, 90]),
            ("Ease", "%", Ui.Green, true, [2, 2, 30, 30, 50, 20, 50, 30, 30, N]),
            ("RAM pressure", "%", null, true, [50, 75, 25, 0, 87.5, N, N, N, N, N]),
            ("Graphics clock", "MHz", null, false, [2000, 2010, 2020, 2030, 2040, 2050, 2060, 2070, 2080, N]),
            ("Memory clock", "MHz", null, false, [10000, 10001, 10002, 10003, 10004, 10005, 10006, 10007, 10008, N]),
            ("Power", "W", null, false, [100, 110, 120, 130, 140, 150, 160, 170, 180, N]),
            ("Power limit", "W", null, false, [300, 300, 300, 300, 300, 300, 300, 300, 300, N]),
            ("Temperature", "°C", null, false, [60, 61, 62, 63, 64, 65, 66, 67, 68, N]),
            ("VRAM", "MB", null, false, [5000, 5100, 5200, 5300, 5400, 5500, 5600, 5700, 5800, N]),
            ("Fan", "%", null, false, [40, 41, 42, 43, 44, 45, 46, 47, 48, N]),
            ("Live cores", "cores", null, false, [2, 3, 4, 2, 3, 4, 2, 3, 4, 2]),
            ("Page reads", "/s", null, false, [0, 10, 20, 30, 140, N, N, N, N, N]),
            ("Game working set", "MB", null, false, [7000, 7100, 7200, N, N, N, N, N, N, N]),
        ];
        check(report.Series.Count == series.Length, $"{report.Series.Count} series: " + string.Join(", ", report.Series.Select(x => $"{x.Name} ({x.Unit}{(x.Combined ? ", combined" : "")})")));
        for (int i = 0; i < series.Length && i < report.Series.Count; i++)
        {
            var (name, unit, color, combined, values) = series[i];
            var got = report.Series[i];
            check(got.Name == name && got.Unit == unit && (color == null || got.Color == color) && got.Combined == combined && Same(got.Values, values),
                $"series {name} ({unit}, {(combined ? "combined" : "on its own")}), aligned to the 10 rows, NaN where unknown: {Join(got.Values)}");
        }
        var colors = report.Series.Select(x => x.Color).ToArray();
        double Luminance(Color c) => new[] { (c.R, 0.2126), (c.G, 0.7152), (c.B, 0.0722) }.Sum(p => p.Item2 * (p.Item1 / 255.0 <= 0.04045 ? p.Item1 / 255.0 / 12.92 : Math.Pow((p.Item1 / 255.0 + 0.055) / 1.055, 2.4)));
        double contrast = colors.Min(c => (Luminance(c) + 0.05) / (Luminance(Ui.Back) + 0.05));
        double distance = colors.SelectMany((a, i) => colors.Skip(i + 1).Select(b => Math.Sqrt(Math.Pow(a.R - b.R, 2) + Math.Pow(a.G - b.G, 2) + Math.Pow(a.B - b.B, 2)))).Min();
        check(colors.Distinct().Count() == 15 && distance >= 55 && contrast >= 4.5,
            $"15 distinct series colors, closest pair {distance:F1} apart in RGB, lowest contrast against the window background {contrast:F2}:1 (4.5:1 is the text readability level)");

        string[] summary =
        [
            "Played: 1:00:00", "Recorded: 10 s", "Average FPS: 60.0 FPS", "1% low FPS: 10.0 FPS", "Median FPS: 50.0 FPS", "FPS dips: 0", "FPS spikes: 0",
            "GPU-bound: 40%", "CPU-bound: 20%", "Eased: 20%", "Power-capped: 10%", "Thermal-limited: 10%", "Average power: 140.0 W", "Peak power: 180.0 W", "Peak temperature: 68 °C",
            "Average graphics clock: 2,040 MHz", "Average memory clock: 10,004 MHz", "Peak VRAM: 5,800 MB", "Peak RAM pressure: 88%", "Average page reads: 40.0 /s", "Peak page reads: 140 /s",
        ];
        var lines = report.Summary.Select(p => $"{p.Label}: {p.Value}").ToArray();
        check(lines.SequenceEqual(summary), "summary with units: " + string.Join(" | ", lines));
        check(report.Suggestions.SequenceEqual(["The GPU was held at its power limit in 25% of its GPU-bound seconds: a higher power limit or an undervolt can raise FPS.", "Heat slowed the GPU in 10% of the seconds: cooling limits its clocks."]),
            "suggestions of this session (1 of 4 GPU-bound seconds power-capped, 10% thermal): " + string.Join(" | ", report.Suggestions));
        check(report.Markers.Select(m => (m.Index, m.Kind, m.Text)).SequenceEqual([(4, "event", "power limit 300 W")]), "its only marker: the event at second 4 on row 4");

        var events = Analysis.Analyze(Make(new long[] { 10, 11, 12, 15, 16 }.Select(t => Row(t, 100)),
            new(5, "before the first row"), new(11, "at a row"), new(13, "in the gap"), new(16, "at the last row"), new(20, "after the last row")));
        string placed = string.Join(", ", events.Markers.Select(m => $"{m.Index} {m.Kind} {m.Text}"));
        check(placed == "0 event before the first row, 1 event at a row, 3 event in the gap, 4 event at the last row, 4 event after the last row",
            "events on rows of seconds 10, 11, 12, 15, 16 go to the row of their second or the next one, an event after the last row to the last row: " + placed);

        var empty = Analysis.Analyze(Make([], new SessionEvent(1, "lonely")));
        var e = empty.Stats;
        check(e.Seconds == 0 && double.IsNaN(e.AverageFps) && double.IsNaN(e.LowFps) && double.IsNaN(e.MedianFps) && double.IsNaN(e.GpuBoundShare) && double.IsNaN(e.AveragePowerW) && double.IsNaN(e.MaxTemperatureC) &&
            e.PeakVramMB == 0 && double.IsNaN(e.PeakRamPressure) && double.IsNaN(e.PeakPageReads) && e.Dips == 0 && empty.Markers.Count == 0 && empty.Suggestions.Count == 0 && empty.Series.All(x => x.Values.Length == 0) &&
            string.Join(" | ", empty.Summary.Skip(2).Where(p => !p.Label.StartsWith("FPS ")).Select(p => p.Value).Distinct()) == "–",
            "session without rows: NaN stats, peak VRAM 0, no markers, no suggestions, empty series, summary \"–\": " + string.Join(" | ", empty.Summary.Select(p => $"{p.Label}: {p.Value}")));

        var broken = Analysis.Analyze(Make([Row(0, 100, null, 2, 8, Memory(100, 0, 0))]));
        double pressure = broken.Series.FirstOrDefault(x => x.Name == "RAM pressure")?.Values.FirstOrDefault() ?? 0;
        check(double.IsNaN(pressure) && double.IsNaN(broken.Stats.PeakRamPressure), $"a memory reading of 0 MB total: RAM pressure unknown ({pressure}), not infinite");
        string Played(TimeSpan length) => Analysis.Analyze(Make([]) with { End = Start + length }).Summary[0].Value;
        check(Played(TimeSpan.Zero) == "0:00:00" && Played(new TimeSpan(27, 5, 9)) == "27:05:09" && Played(TimeSpan.FromSeconds(-1)) == "–",
            $"time played: 0 -> {Played(TimeSpan.Zero)}, 27 h 5 min 9 s -> {Played(new TimeSpan(27, 5, 9))}, an end before the start -> {Played(TimeSpan.FromSeconds(-1))}");
    }

    static void Unreadable(Action<bool, string> check)
    {
        var blind = Gpu(-1, ulong.MaxValue, -1, -1, -1, -1, -1, -1) with { PowerLimitW = -1 };
        var report = Analysis.Analyze(Make([Row(0, 100, blind), Row(1, 100, Gpu(50)), Row(2, 100, blind)]));
        var s = report.Stats;
        string Values(string name) => Join(report.Series.First(x => x.Name == name).Values);
        string[] names = ["GPU struggle", "Graphics clock", "Memory clock", "Power", "Power limit", "Temperature", "VRAM", "Fan"];
        check(names.All(n => Values(n).StartsWith("NaN, ") && Values(n).EndsWith(", NaN")) && s.GpuBoundShare == 0 && s.PowerCappedShare == 0 && s.ThermalShare == 0 &&
            s.AveragePowerW == 200 && s.MaxPowerW == 200 && s.MaxTemperatureC == 60 && s.AverageGraphicsMHz == 2500 && s.AverageMemoryMHz == 10501 && s.PeakVramMB == 8000,
            $"GPU values NVML could not read (-1, reasons with every bit set) count as unknown, not as measured: {string.Join(" | ", names.Select(n => $"{n} {Values(n)}"))}; GPU-bound {s.GpuBoundShare}, power-capped {s.PowerCappedShare}, thermal {s.ThermalShare}, " +
            $"power {s.AveragePowerW}/{s.MaxPowerW} W, temperature {s.MaxTemperatureC} °C, clocks {s.AverageGraphicsMHz}/{s.AverageMemoryMHz} MHz, peak VRAM {s.PeakVramMB} MB");
        var none = Analysis.Analyze(Make([Row(0, 100, blind), Row(1, 100, blind)]));
        string lines = string.Join(" | ", none.Summary.Where(p => p.Label is "GPU-bound" or "Power-capped" or "Thermal-limited" or "Average power" or "Peak power" or "Peak temperature" or "Average graphics clock" or "Average memory clock" or "Peak VRAM").Select(p => $"{p.Label}: {p.Value}"));
        check(lines == "GPU-bound: 0% | Power-capped: 0% | Thermal-limited: 0% | Average power: – | Peak power: – | Peak temperature: – | Average graphics clock: – | Average memory clock: – | Peak VRAM: –",
            "a session in which NVML could read none of these values: " + lines);
    }

    static void Suggestions(Action<bool, string> check)
    {
        SessionRow Plain(int i) => Row(i, 100, Gpu(70), 2, 8, Memory(16384, 0));
        string power = "The GPU was held at its power limit in 20% of its GPU-bound seconds: a higher power limit or an undervolt can raise FPS.";
        string cpu = "The GPU waited on the CPU in 40% of the seconds: a lower GPU power limit can keep the FPS while saving power and heat.";
        string heat = "Heat slowed the GPU in 5% of the seconds: cooling limits its clocks.";
        string paging = "3 of 10 FPS dips came with heavy paging (at least 100 page reads per second): memory pressure, often from programs in the background, can cause these dips.";
        string ease = "GPU and CPU both stayed under 60% in 60% of the seconds: there is plenty of headroom.";
        Session Dips(int heavy) => Many(120, i =>
        {
            var row = Plain(i);
            bool dip = i % 10 == 0 && i >= 20 || i == 41;
            double reads = i == 25 ? 500 : !dip ? 0 : i == 20 || i == 41 || i == 30 && heavy == 3 ? 100 : 99.9;
            return row with { Fps = dip ? 50 : 100, Memory = Memory(16384, reads) };
        });
        (string What, Session Session, string[] Expected)[] cases =
        [
            ("100 plain seconds (GPU 70%, CPU 25%, steady 100 FPS)", Many(100, Plain), []),
            ("power-capped 10 of 50 GPU-bound seconds (20%)", Many(100, i => i < 40 ? Plain(i) with { Gpu = Gpu(98) } : i < 50 ? Plain(i) with { Gpu = Gpu(70, GpuReasons.PowerCap) } : Plain(i)), [power]),
            ("power-capped 9 of 50 GPU-bound seconds (18%)", Many(100, i => i < 41 ? Plain(i) with { Gpu = Gpu(98) } : i < 50 ? Plain(i) with { Gpu = Gpu(70, GpuReasons.PowerCap) } : Plain(i)), []),
            ("CPU-bound 40 of 100 seconds", Many(100, i => i < 40 ? Plain(i) with { CpuBusy = 8, CpuThreads = 10 } : Plain(i)), [cpu]),
            ("CPU-bound 39 of 100 seconds", Many(100, i => i < 39 ? Plain(i) with { CpuBusy = 8, CpuThreads = 10 } : Plain(i)), []),
            ("thermal 5 of 100 seconds (3 software, 2 hardware)", Many(100, i => i < 5 ? Plain(i) with { Gpu = Gpu(70, i < 3 ? GpuReasons.SoftwareThermal : GpuReasons.HardwareThermal) } : Plain(i)), [heat]),
            ("thermal 4 of 100 seconds", Many(100, i => i < 4 ? Plain(i) with { Gpu = Gpu(70, i < 3 ? GpuReasons.SoftwareThermal : GpuReasons.HardwareThermal) } : Plain(i)), []),
            ("3 of 10 dips with 100 page reads/s (one on the 2nd second of a 2 s dip), 99.9 at the others, 500 at a second without a dip", Dips(3), [paging]),
            ("2 of 10 dips with 100 page reads/s", Dips(2), []),
            ("eased 60 of 100 seconds (GPU 50%, CPU 25%)", Many(100, i => i < 60 ? Plain(i) with { Gpu = Gpu(50) } : Plain(i)), [ease]),
            ("eased 59 of 100 seconds", Many(100, i => i < 59 ? Plain(i) with { Gpu = Gpu(50) } : Plain(i)), []),
        ];
        foreach (var (what, session, expected) in cases)
        {
            var report = Analysis.Analyze(session);
            check(report.Suggestions.SequenceEqual(expected), $"suggestion rules, {what}: {(report.Suggestions.Count == 0 ? "none" : string.Join(" | ", report.Suggestions))}" + (what.Contains("dips") ? $" ({report.Stats.Dips} dips)" : ""));
        }
    }

    static void Recording(Action<bool, string> check)
    {
        var end = Start.AddMinutes(5);
        var recorder = new Recorder("Game.exe", Start, 7, 3, 2, GpuMode.ReportPerRun);
        for (long s = 100; s <= 111; s++)
        {
            if (s != 105) recorder.Add(s, Gpu(60 + (int)(s - 100)), s / 10.0, 8, 4, Memory(20000, s), new ProcessMemory(77, "Game.exe", 5000 + s, 6000, 1, 2, 3));
            if (s >= 103) recorder.Fps(s - 3, (int)(1000 + s - 3));
        }
        recorder.Add(102, null, 99, 1, 1, null, null);
        recorder.Fps(103, 5);
        recorder.Fps(105, 77);
        recorder.Fps(300, 9);
        recorder.Event(104, "second event");
        recorder.Event(101, "first event");
        recorder.Event(104, "second event");
        recorder.Event(104, "third event");
        var session = recorder.Finish(end);
        var rows = session.Rows;
        check(Join(rows.Select(r => r.Second)) == "100, 101, 102, 103, 104, 106, 107, 108, 109, 110, 111",
            "rows ordered by second, second 105 never added stays a gap, an FPS value for it (and for second 300) adds no row: " + Join(rows.Select(r => r.Second)));
        check(Join(rows.Select(r => r.Fps)) == "1100, 1101, 1102, 1103, 1104, 1106, 1107, 1108, NaN, NaN, NaN",
            "FPS arriving 3 s late is joined to its own second, seconds whose frames never arrived are NaN: " + Join(rows.Select(r => r.Fps)));
        var second102 = rows.FirstOrDefault(r => r.Second == 102);
        check(second102 != null && second102.CpuBusy == 10.2 && second102.Gpu?.LoadPercent == 62 && second102.Memory != null && second102.Program?.WorkingSetMB == 5102 && second102.CpuThreads == 8,
            $"a second Add for second 102 keeps the first: busy {second102?.CpuBusy}, GPU {second102?.Gpu?.LoadPercent}%, {second102?.CpuThreads} threads");
        double? fps103 = rows.FirstOrDefault(r => r.Second == 103)?.Fps;
        check(fps103 == 1103, "a second FPS value for second 103 keeps the first: " + fps103);
        check(Join(session.Events.Select(e => $"{e.Second} {e.Text}")) == "101 first event, 104 second event, 104 third event",
            "events ordered by second, a repeated identical event dropped, two different events of one second kept: " + Join(session.Events.Select(e => $"{e.Second} {e.Text}")));
        check(session.Program == "Game.exe" && session.Start == Start && session.End == end && session.Cycle == 7 && session.CpuStart == 3 && session.GpuCandidate == 2 && session.Mode == GpuMode.ReportPerRun,
            $"session header from the constructor and Finish: {session.Program}, {session.Start:HH:mm:ss}-{session.End:HH:mm:ss}, cycle {session.Cycle}, CPU start {session.CpuStart}, GPU candidate {session.GpuCandidate}, {session.Mode}");

        var shuffled = new Recorder("Game.exe", Start, 1, 1, 1, GpuMode.Live);
        foreach (long s in new long[] { 12, 10, 11, 10 }) shuffled.Add(s, null, s, 1, 1, null, null);
        shuffled.Fps(11, 0);
        var first = shuffled.Finish(end);
        shuffled.Add(13, null, 13, 1, 1, null, null);
        check(Join(first.Rows.Select(r => r.Second)) == "10, 11, 12" && Join(first.Rows.Select(r => r.Fps)) == "NaN, 0, NaN" && shuffled.Finish(end).Rows.Count == 4,
            $"Adds out of order come out ordered ({Join(first.Rows.Select(r => r.Second))}), a 0-frame second is 0 FPS, not NaN ({Join(first.Rows.Select(r => r.Fps))}), and a Session from Finish does not change with later Adds");

        var big = new Recorder("Big.exe", Start, 1, 1, 1, GpuMode.Analysis);
        var source = Long(1);
        foreach (var r in source.Rows) big.Add(r.Second, r.Gpu, r.CpuBusy, r.CpuThreads, r.LiveCores, r.Memory, r.Program);
        long before = GC.GetTotalMemory(true);
        for (int i = 0; i < 1_000_000; i++)
        {
            big.Fps(9_000_000_000L + i, 60);
            big.Add(source.Rows[i % source.Rows.Count].Second, null, 0, 0, 0, null, null);
            big.Event(source.Rows[0].Second, "same");
        }
        long after = GC.GetTotalMemory(true);
        GC.KeepAlive(source);
        var bigSession = big.Finish(end);
        check(bigSession.Rows.Count == 14400 && bigSession.Events.Count == 1 && after - before < 64 * 1024,
            $"14,400 rows, then 1,000,000 FPS values for seconds without a row, 1,000,000 repeated Adds and 1,000,000 repeated events: still {bigSession.Rows.Count} rows and {bigSession.Events.Count} event, retained memory changed by {after - before:N0} bytes");
    }

    static Session Long(int seed)
    {
        var random = new Random(seed);
        float F(double v) => (float)v;
        ulong[] reasons = [0, 0, 0, GpuReasons.PowerCap, GpuReasons.PowerCap | GpuReasons.SoftwareThermal, GpuReasons.Idle, GpuReasons.HardwareSlowdown];
        var start = new DateTime(2026, 11, 20, 18, 30, 15, DateTimeKind.Local);
        var rows = new SessionRow[14400];
        long second = 7_000_000;
        for (int i = 0; i < rows.Length; i++)
        {
            second += random.Next(200) == 0 ? 1 + random.Next(3) : 1;
            bool tuned = i >= 3600;
            var gpu = random.Next(100) == 0 ? null : new GpuReading(random.Next(200) == 0 ? "NVIDIA GeForce RTX 4090 (after reset)" : "NVIDIA GeForce RTX 4090",
                random.Next(2200, 2850), random.Next(1000) == 0 ? 810 : 10501, 3105, 10501, F(150 + random.NextDouble() * 300), tuned ? 400 : 450, 150, 600, 450,
                random.Next(55, 81), random.Next(60, 101), random.Next(20, 71), reasons[random.Next(reasons.Length)], random.Next(8000, 14001), 24564, random.Next(30, 76), random.Next(20) == 0 ? 2 : 0,
                tuned ? 150 : 0, tuned ? 500 : 0, -1000, 1000, -2000, 6000);
            var memory = random.Next(50) == 0 ? null : new MemoryReading(65456, random.Next(30000, 40001), random.Next(5000, 15001), random.Next(15000, 25001), random.Next(200, 1001), random.Next(35000, 45001), 75000,
                F(random.Next(100) == 0 ? 500 + random.NextDouble() * 1000 : random.NextDouble() * 50), F(1000 + random.NextDouble() * 19000));
            var program = random.Next(33) == 0 ? null : new ProcessMemory(23456, "Run.exe", random.Next(6000, 9001), random.Next(7000, 10001), F(100 + random.NextDouble() * 4900), F(random.NextDouble() * 50), F(random.NextDouble() * 10));
            rows[i] = new SessionRow(second, random.Next(100) == 0 ? double.NaN : random.Next(60, 200), gpu, F(1 + random.NextDouble() * 7), 8 + 2 * random.Next(3), random.Next(3, 7), memory, program);
        }
        var events = Enumerable.Range(0, 25).Select(k => new SessionEvent(7_000_000 + k * 577, k % 5 == 0 ? $"Leistungsgrenze {400 + k} W – geändert ✓" : $"event {k}")).ToArray();
        return new Session("Four Hour Session", start, start.AddHours(4), 4, 3, 2, GpuMode.ReportPerRun, rows, events);
    }

    static bool Equal(Session a, Session b) =>
        a.Program == b.Program && a.Start.Ticks == b.Start.Ticks && a.Start.Kind == b.Start.Kind && a.End.Ticks == b.End.Ticks && a.End.Kind == b.End.Kind &&
        a.Cycle == b.Cycle && a.CpuStart == b.CpuStart && a.GpuCandidate == b.GpuCandidate && a.Mode == b.Mode && a.Rows.SequenceEqual(b.Rows) && a.Events.SequenceEqual(b.Events);

    static Exception? Error(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }

    static void Storage(Action<bool, string> check)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "analysis_sessions_test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);

        var original = Long(1);
        var clock = Stopwatch.StartNew();
        string path = SessionStore.Save(original, folder);
        double saving = clock.Elapsed.TotalMilliseconds;
        clock.Restart();
        var loaded = SessionStore.Load(path);
        double loading = clock.Elapsed.TotalMilliseconds;
        long bytes = new FileInfo(path).Length;
        int nan = original.Rows.Count(r => double.IsNaN(r.Fps));
        check(path == Path.Combine(folder, "Four Hour Session", "20261120-183015.apsession"), "saved as <folder>\\<program>\\<yyyyMMdd-HHmmss>.apsession: " + Path.GetRelativePath(folder, path));
        check(Equal(original, loaded) && nan > 0 && loaded.Rows.Count(r => double.IsNaN(r.Fps)) == nan && loaded.Rows.Zip(original.Rows).All(p => double.IsNaN(p.First.Fps) == double.IsNaN(p.Second.Fps)),
            $"4-hour session of {original.Rows.Count:N0} rows ({original.Rows.Count(r => r.Gpu == null)} without GPU, {original.Rows.Count(r => r.Memory == null)} without memory, {original.Rows.Count(r => r.Program == null)} without game memory, {nan} NaN FPS, " +
            $"{original.Rows.Select(r => r.Gpu?.Name).OfType<string>().Distinct().Count()} GPU names, {original.Events.Count} events, {original.Rows.Skip(1).Zip(original.Rows).Count(p => p.First.Second != p.Second.Second + 1)} gaps): " +
            $"loaded back equal in every field of every row, NaN where NaN; save {saving:F0} ms, load {loading:F0} ms");
        var sizes = new[] { 1, 2, 3 }.Select(seed => new FileInfo(SessionStore.Save(Long(seed) with { Program = "Seed " + seed }, folder)).Length).ToArray();
        long half = new FileInfo(SessionStore.Save(original with { Program = "Half", Rows = original.Rows.Take(7200).ToArray() }, folder)).Length;
        check(bytes / 14400.0 <= 100 && sizes.All(b => b / 14400.0 <= 100),
            $"file size {bytes:N0} bytes = {bytes / 14400.0:F2} bytes per row with header, names, events and checksum; the same session cut to 7,200 rows: {half:N0} bytes, so {(bytes - half) / 7200.0:F2} bytes per row; " +
            $"seeds 1, 2, 3 as \"Seed n\": {string.Join(", ", sizes.Select(b => $"{b:N0}"))} bytes (target at most 100 per row)");

        var fine = Make([Row(1, 59.94, Gpu(70, 0, 0.1))]);
        var rounded = SessionStore.Load(SessionStore.Save(fine with { Program = "Precision" }, folder)).Rows[0];
        double watts = rounded.Gpu?.PowerW ?? double.NaN;
        check(rounded.Fps == (float)59.94 && rounded.Fps != 59.94 && watts == (float)0.1 && watts != 0.1, $"doubles are stored as float32: 59.94 FPS comes back as {rounded.Fps:R}, 0.1 W as {watts:R}");

        var extreme = new Session("Extremes", new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Utc), DateTime.MaxValue, int.MinValue, int.MaxValue, -1, (GpuMode)7,
        [
            new SessionRow(long.MinValue, double.PositiveInfinity, new GpuReading("", int.MinValue, int.MaxValue, 0, -1, double.MaxValue, double.Epsilon, -0.0, float.MinValue, double.NaN, int.MinValue, int.MaxValue, -1, ulong.MaxValue, long.MinValue, long.MaxValue, int.MaxValue, int.MinValue, 1, -1, 2, -2, 3, -3),
                -1, int.MinValue, int.MaxValue, new MemoryReading(long.MaxValue, long.MinValue, 0, -1, 1, long.MaxValue, long.MinValue, double.NegativeInfinity, double.NaN), new ProcessMemory(int.MinValue, "a\0b", long.MinValue, long.MaxValue, 1e30, -1e-30, 0)),
            new SessionRow(long.MaxValue, double.NaN, null, double.NaN, 0, 0, null, new ProcessMemory(int.MaxValue, "ünï ✓", 0, 0, 0, 0, 0)),
            new SessionRow(0, -1, new GpuReading("second name", 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22), 1.5, 3, 4, null, null),
        ], [new SessionEvent(long.MinValue, ""), new SessionEvent(long.MaxValue, "x")]);
        var back = SessionStore.Load(SessionStore.Save(extreme, folder));
        var expected = extreme with { Rows = extreme.Rows.Select(r => r with { Fps = (float)r.Fps, CpuBusy = (float)r.CpuBusy, Gpu = r.Gpu == null ? null : r.Gpu with { PowerW = (float)r.Gpu.PowerW, PowerLimitW = (float)r.Gpu.PowerLimitW, PowerMinW = (float)r.Gpu.PowerMinW, PowerMaxW = (float)r.Gpu.PowerMaxW, PowerDefaultW = (float)r.Gpu.PowerDefaultW },
            Memory = r.Memory == null ? null : r.Memory with { PageReadsPerSec = (float)r.Memory.PageReadsPerSec, PageFaultsPerSec = (float)r.Memory.PageFaultsPerSec },
            Program = r.Program == null ? null : r.Program with { PageFaultsPerSec = (float)r.Program.PageFaultsPerSec, ReadMBPerSec = (float)r.Program.ReadMBPerSec, WriteMBPerSec = (float)r.Program.WriteMBPerSec } }).ToArray() };
        check(Equal(expected, back) && double.IsPositiveInfinity(back.Rows[0].Gpu!.PowerW) && back.Rows[0].Gpu!.PowerMinW.Equals(-0.0) && 1 / back.Rows[0].Gpu!.PowerMinW < 0,
            "extremes round-trip: long and int minimum and maximum in every integer field, ulong.MaxValue reasons, DateTime.MinValue (UTC) and MaxValue, undefined mode 7, empty and NUL names; doubles as their float32 (double.MaxValue -> infinity, -0 kept)");
        var none = new Session("Empty", Start, Start, 0, 0, 0, GpuMode.Analysis, [], []);
        string emptyPath = SessionStore.Save(none, folder);
        check(Equal(none, SessionStore.Load(emptyPath)), $"session without rows and events round-trips ({new FileInfo(emptyPath).Length} bytes)");

        byte[] good = File.ReadAllBytes(path);
        string bad = Path.Combine(folder, "corrupt.apsession");
        byte[] Flip(int at)
        {
            byte[] copy = [.. good];
            copy[at] ^= 0x10;
            return copy;
        }
        byte[] Versioned(int version)
        {
            byte[] copy = [.. good];
            BitConverter.GetBytes(version).CopyTo(copy, 4);
            return copy;
        }
        var noise = new byte[4096];
        new Random(5).NextBytes(noise);
        (string What, byte[] Bytes, string Message)[] corrupt =
        [
            ("empty file", [], "is corrupt: "), ("half the file", good[..(good.Length / 2)], "is corrupt: checksum mismatch"), ("one byte changed in the rows", Flip(good.Length / 2), "is corrupt: checksum mismatch"),
            ("one byte changed in the program name", Flip(9), "is corrupt: checksum mismatch"), ("one byte changed in the checksum", Flip(good.Length - 1), "is corrupt: checksum mismatch"),
            ("last byte missing", good[..^1], "is corrupt: checksum mismatch"), ("one byte added", [.. good, 0], "is corrupt: checksum mismatch"), ("magic number and version only", good[..8], "is corrupt: checksum mismatch"),
            ("wrong magic number", Flip(0), "is not a session file"), ("4096 random bytes", noise, "is not a session file"),
            ("version 2", Versioned(2), "has unknown version 2"), ("version 0", Versioned(0), "has unknown version 0"),
        ];
        foreach (var (what, content, message) in corrupt)
        {
            File.WriteAllBytes(bad, content);
            var error = Error(() => SessionStore.Load(bad));
            check(error is InvalidDataException && error.Message.StartsWith(bad + " " + message) && File.ReadAllBytes(bad).SequenceEqual(content),
                $"{what}: {error?.GetType().Name} \"{error?.Message.Replace(bad, "<file>")}\", file left as it was");
        }
        var missing = Error(() => SessionStore.Load(Path.Combine(folder, "missing.apsession")));
        check(missing is FileNotFoundException, "missing file: " + missing?.GetType().Name + " (not reported as corrupt)");

        var retention = new DateTime(2026, 11, 21, 12, 0, 0);
        Session Small(string program, int minute) => new(program, retention.AddMinutes(minute), retention.AddMinutes(minute + 1), 1, 1, 1, GpuMode.Analysis, [Row(minute, 60 + minute)], []);
        for (int k = 0; k < 5; k++) SessionStore.Save(Small("Retention Test", k), folder);
        string dir = Path.Combine(folder, "Retention Test");
        File.WriteAllText(Path.Combine(dir, "notes.apsession"), "not a session");
        File.WriteAllText(Path.Combine(dir, "readme.txt"), "keep");
        File.WriteAllText(Path.Combine(dir, "20261121-120500.apsession.tmp"), "half written");
        for (int k = 0; k < 2; k++) SessionStore.Save(Small("Other Game", k), folder);
        var fiveBefore = SessionStore.List(folder, "Retention Test");
        SessionStore.Save(Small("Retention Test", 5), folder);
        var kept = SessionStore.List(folder, "Retention Test");
        string Names(IEnumerable<string> paths) => string.Join(", ", paths.Select(Path.GetFileName));
        check(fiveBefore.Count == 5 && Names(kept) == "20261121-120500.apsession, 20261121-120400.apsession, 20261121-120300.apsession, 20261121-120200.apsession, 20261121-120100.apsession" &&
            !File.Exists(Path.Combine(dir, "20261121-120000.apsession")) && SessionStore.Load(kept[0]).Rows[0].Fps == 65,
            "6th save of one program: the newest 5 kept, newest first, the oldest deleted: " + Names(kept));
        check(File.Exists(Path.Combine(dir, "notes.apsession")) && File.Exists(Path.Combine(dir, "readme.txt")) && SessionStore.List(folder, "Other Game").Count == 2 &&
            Directory.GetFiles(dir, "*.tmp").Length == 0 && Directory.GetFiles(dir).Length == 7,
            $"a file without a time stamp name, a text file and another program's 2 sessions are left alone; the save replaced a half-written temporary file and left none: {Names(Directory.GetFiles(dir))}");
        SessionStore.Save(Small("Retention Test", -1), folder);
        check(Names(SessionStore.List(folder, "Retention Test")) == Names(kept) && !File.Exists(Path.Combine(dir, "20261121-115900.apsession")),
            "a 7th save of an older session than the 5 kept: it is the one deleted, the newest 5 stay");

        string odd = SessionStore.Save(Small("Bad:Name*?<>|\"/\\.", 0), folder);
        string blank = SessionStore.Save(Small("", 0), folder);
        check(Path.GetFileName(Path.GetDirectoryName(odd)) == "Bad_Name________" && SessionStore.List(folder, "Bad:Name*?<>|\"/\\.").SequenceEqual([odd]) &&
            Path.GetFileName(Path.GetDirectoryName(blank)) == "_" && SessionStore.List(folder, "Missing Game").Count == 0,
            $"program names made safe: \"Bad:Name*?<>|\\\"/\\\\.\" -> {Path.GetFileName(Path.GetDirectoryName(odd))}, \"\" -> {Path.GetFileName(Path.GetDirectoryName(blank))}; a program never saved lists nothing");

        DateTime At(int minute) => retention.AddMinutes(minute).AddSeconds(30);
        for (int k = 0; k < 9; k++) SessionStore.Save(Small("Cycle Test", k), folder, [At(0), At(2)]);
        var cycleKept = SessionStore.List(folder, "Cycle Test");
        check(Names(cycleKept) == "20261121-120800.apsession, 20261121-120700.apsession, 20261121-120600.apsession, 20261121-120500.apsession, 20261121-120400.apsession, 20261121-120200.apsession, 20261121-120000.apsession",
            "9 saves while cycles ended at 12:00:30 and 12:02:30: the newest 5 kept and the 2 older sessions in which a cycle ended, the 2 others deleted: " + Names(cycleKept));

        var times = SessionStore.Times(cycleKept[^1]);
        var header = SessionStore.Times(path);
        (string What, byte[] Bytes)[] unreadable = [("empty file", []), ("magic number and version only", good[..8]), ("wrong magic number", Flip(0)), ("version 2", Versioned(2)), ("start time kind byte changed", Flip(34))];
        var unread = unreadable.Select(u =>
        {
            File.WriteAllBytes(bad, u.Bytes);
            return SessionStore.Times(bad);
        }).ToArray();
        File.WriteAllBytes(bad, Flip(good.Length / 2));
        var rowChanged = SessionStore.Times(bad);
        check(times == (retention, retention.AddMinutes(1)) && header == (original.Start, original.End) && unread.All(t => t == null) && SessionStore.Times(Path.Combine(folder, "missing.apsession")) == null && rowChanged == header,
            $"session times read from the file header: {times?.Start:HH:mm:ss}-{times?.End:HH:mm:ss}, the 4-hour session {header?.Start:yyyy-MM-dd HH:mm:ss}-{header?.End:HH:mm:ss}; none for {string.Join(", ", unreadable.Select(u => u.What))} or a missing file " +
            $"({unread.Count(t => t == null)} of {unread.Length} none); only the header is read, so a changed row byte still gives the times ({(rowChanged == header ? "same" : "different")})");

        string Mapped(string?[] files) => string.Join(", ", files.Select(f => f == null ? "-" : Path.GetFileNameWithoutExtension(f)[9..]));
        string running = Mapped(SessionStore.Cycles(folder, "Cycle Test", [At(0), At(2), At(10), At(5)]));
        string closed = Mapped(SessionStore.Cycles(folder, "Cycle Test", [At(0), At(2), At(4), At(5), At(6), At(7), At(8), At(10), At(11), At(12), At(13), At(14)]));
        string first = Mapped(SessionStore.Cycles(folder, "Cycle Test", []));
        string never = Mapped(SessionStore.Cycles(folder, "Missing Game", [])) + " / " + Mapped(SessionStore.Cycles(folder, "Missing Game", [At(0)]));
        check(running == "120000, 120200, -, 120500, 120800, -, -, -, -, -, -, -" && closed == "120000, 120200, 120400, 120500, 120600, 120700, 120800, -, -, -, -, -" && first == "120800, -, -, -, -, -, -, -, -, -, -, -" &&
            never == "-, -, -, -, -, -, -, -, -, -, -, - / -, -, -, -, -, -, -, -, -, -, -, -",
            $"cycle k opens the session in which cycle k ended, none when no kept session holds its end, the running cycle the newest session: 4 ends {running}; 12 ends {closed}; no end yet {first}; a game without sessions {never}");

        SessionStore.Save(Small("Cycle Test", 9), folder, []);
        check(Names(SessionStore.List(folder, "Cycle Test")) == "20261121-120900.apsession, 20261121-120800.apsession, 20261121-120700.apsession, 20261121-120600.apsession, 20261121-120500.apsession",
            "a save after the game's cycles were reset (no ends): the sessions kept for their cycles go, the newest 5 stay: " + Names(SessionStore.List(folder, "Cycle Test")));

        Directory.Delete(folder, true);
    }
}
