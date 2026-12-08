namespace AxiomPackagePriority;

static class Analysis
{
    const int Window = 30, Needed = 10;
    const double Dip = 0.8, Spike = 1.2, HeavyPageReads = 100;
    const ulong Limited = GpuReasons.PowerCap | GpuReasons.HardwareSlowdown | GpuReasons.SoftwareThermal | GpuReasons.HardwareThermal | GpuReasons.PowerBrake;
    const ulong Heat = GpuReasons.SoftwareThermal | GpuReasons.HardwareThermal;

    public static Report Analyze(Session session)
    {
        var rows = session.Rows;
        int n = rows.Count;
        double[] fps = Of(rows, r => r.Fps);
        double[] gpu = Of(rows, r => r.Gpu?.LoadPercent);
        double[] cpu = Of(rows, r => r.CpuThreads > 0 ? r.CpuBusy / r.CpuThreads : null);
        double[] ram = Of(rows, r => r.Memory is { TotalMB: > 0 } m ? 100 * (1 - (double)m.AvailableMB / m.TotalMB) : null);
        bool[] gpuBound = [.. rows.Select(r => r.Gpu is { } g && (g.LoadPercent >= 95 || (Reasons(g) & Limited) != 0))];
        bool[] cpuBound = [.. cpu.Select((c, i) => c >= 0.8 && (double.IsNaN(gpu[i]) || gpu[i] < 85))];
        bool[] eased = [.. cpu.Select((c, i) => gpu[i] < 60 && c < 0.6)];
        bool[] capped = [.. rows.Select(r => r.Gpu is { } g && (Reasons(g) & GpuReasons.PowerCap) != 0)];
        bool[] hot = [.. rows.Select(r => r.Gpu is { } g && (Reasons(g) & Heat) != 0)];
        int[] kind = new int[n];
        double[] medians = new double[n];
        for (int i = 0, first = 0; i < n; i++)
        {
            while (rows[first].Second < rows[i].Second - Window) first++;
            double[] previous = [.. fps[first..i].Where(v => !double.IsNaN(v))];
            medians[i] = Median(previous);
            if (previous.Length < Needed || !(medians[i] > 0)) continue;
            kind[i] = fps[i] <= Dip * medians[i] ? -1 : fps[i] >= Spike * medians[i] ? 1 : 0;
        }
        var markers = new List<Marker>();
        int dips = 0, spikes = 0, paging = 0;
        for (int i = 0; i < n; i++)
        {
            if (kind[i] == 0) continue;
            int end = i + 1;
            while (end < n && kind[end] == kind[i] && rows[end].Second == rows[end - 1].Second + 1) end++;
            bool dip = kind[i] < 0;
            double extreme = dip ? fps[i..end].Min() : fps[i..end].Max();
            markers.Add(new Marker(i, dip ? "dip" : "spike", $"{(dip ? "Dip" : "Spike")} to {extreme:0} FPS for {end - i} s (previous {Window} s median {medians[i]:0} FPS)"));
            if (!dip) spikes++;
            else
            {
                dips++;
                if (rows.Skip(i).Take(end - i).Any(r => r.Memory?.PageReadsPerSec >= HeavyPageReads)) paging++;
            }
            i = end - 1;
        }
        if (n > 0)
            foreach (var e in session.Events)
                markers.Add(new Marker(Enumerable.Range(0, n).FirstOrDefault(i => rows[i].Second >= e.Second, n - 1), "event", e.Text));
        var gpus = rows.Select(r => r.Gpu).OfType<GpuReading>().ToArray();
        long[] vram = [.. gpus.Select(g => g.VramUsedMB).Where(v => v >= 0)];
        var memory = rows.Select(r => r.Memory).OfType<MemoryReading>().ToArray();
        double[] sorted = [.. fps.Where(v => !double.IsNaN(v)).Order()];
        double Share(bool[] flags) => flags.Count(f => f) / (double)n;
        var stats = new SessionStats(n, Mean(sorted), Mean(sorted.Take(Math.Max(1, sorted.Length / 100))), Median(sorted),
            Share(gpuBound), Share(cpuBound), Share(eased), Share(capped), Share(hot),
            Mean(gpus.Select(g => g.PowerW)), Max(gpus.Select(g => g.PowerW)), Max(gpus.Select(g => (double)g.TemperatureC)),
            Mean(gpus.Select(g => (double)g.GraphicsMHz)), Mean(gpus.Select(g => (double)g.MemoryMHz)),
            vram.DefaultIfEmpty().Max(), Max(ram), Mean(memory.Select(m => m.PageReadsPerSec)), Max(memory.Select(m => m.PageReadsPerSec)), dips, spikes);
        Series[] series =
        [
            new("FPS", "FPS", Ui.Gold, fps, true),
            new("GPU struggle", "%", Ui.Blue, gpu, true),
            new("CPU struggle", "%", Color.FromArgb(255, 70, 100), [.. cpu.Select(c => c * 100)], true),
            new("Ease", "%", Ui.Green, [.. gpu.Select((g, i) => 100 - Math.Max(g, cpu[i] * 100))], true),
            new("RAM pressure", "%", Color.FromArgb(180, 110, 255), ram, true),
            new("Graphics clock", "MHz", Color.FromArgb(0, 205, 230), Of(rows, r => r.Gpu?.GraphicsMHz), false),
            new("Memory clock", "MHz", Color.FromArgb(140, 190, 255), Of(rows, r => r.Gpu?.MemoryMHz), false),
            new("Power", "W", Color.FromArgb(255, 120, 40), Of(rows, r => r.Gpu?.PowerW), false),
            new("Power limit", "W", Color.FromArgb(240, 235, 120), Of(rows, r => r.Gpu?.PowerLimitW), false),
            new("Temperature", "°C", Color.FromArgb(255, 150, 150), Of(rows, r => r.Gpu?.TemperatureC), false),
            new("VRAM", "MB", Color.FromArgb(205, 170, 255), Of(rows, r => r.Gpu?.VramUsedMB), false),
            new("Fan", "%", Color.FromArgb(175, 180, 195), Of(rows, r => r.Gpu?.FanPercent), false),
            new("Live cores", "cores", Color.FromArgb(160, 230, 60), Of(rows, r => r.LiveCores), false),
            new("Page reads", "/s", Color.FromArgb(240, 90, 220), Of(rows, r => r.Memory?.PageReadsPerSec), false),
            new("Game working set", "MB", Color.FromArgb(90, 230, 190), Of(rows, r => r.Program?.WorkingSetMB), false),
        ];
        var played = session.End - session.Start;
        (string, string)[] summary =
        [
            ("Played", played < TimeSpan.Zero ? "–" : $"{(long)played.TotalHours}:{played:mm\\:ss}"),
            ("Recorded", $"{n:N0} s"),
            ("Average FPS", Text(stats.AverageFps, "F1", " FPS")),
            ("1% low FPS", Text(stats.LowFps, "F1", " FPS")),
            ("Median FPS", Text(stats.MedianFps, "F1", " FPS")),
            ("FPS dips", $"{dips}"),
            ("FPS spikes", $"{spikes}"),
            ("GPU-bound", Text(100 * stats.GpuBoundShare, "F0", "%")),
            ("CPU-bound", Text(100 * stats.CpuBoundShare, "F0", "%")),
            ("Eased", Text(100 * stats.EasedShare, "F0", "%")),
            ("Power-capped", Text(100 * stats.PowerCappedShare, "F0", "%")),
            ("Thermal-limited", Text(100 * stats.ThermalShare, "F0", "%")),
            ("Average power", Text(stats.AveragePowerW, "F1", " W")),
            ("Peak power", Text(stats.MaxPowerW, "F1", " W")),
            ("Peak temperature", Text(stats.MaxTemperatureC, "F0", " °C")),
            ("Average graphics clock", Text(stats.AverageGraphicsMHz, "N0", " MHz")),
            ("Average memory clock", Text(stats.AverageMemoryMHz, "N0", " MHz")),
            ("Peak VRAM", vram.Length == 0 ? "–" : $"{stats.PeakVramMB:N0} MB"),
            ("Peak RAM pressure", Text(stats.PeakRamPressure, "F0", "%")),
            ("Average page reads", Text(stats.AveragePageReads, "F1", " /s")),
            ("Peak page reads", Text(stats.PeakPageReads, "F0", " /s")),
        ];
        int bound = gpuBound.Count(f => f), cappedSeconds = capped.Count(f => f);
        var suggestions = new List<string>();
        if (cappedSeconds / (double)bound >= 0.2)
            suggestions.Add($"The GPU was held at its power limit in {100.0 * cappedSeconds / bound:0}% of its GPU-bound seconds: a higher power limit or an undervolt can raise FPS.");
        if (stats.CpuBoundShare >= 0.4)
            suggestions.Add($"The GPU waited on the CPU in {100 * stats.CpuBoundShare:0}% of the seconds: a lower GPU power limit can keep the FPS while saving power and heat.");
        if (stats.ThermalShare >= 0.05)
            suggestions.Add($"Heat slowed the GPU in {100 * stats.ThermalShare:0}% of the seconds: cooling limits its clocks.");
        if (paging / (double)dips >= 0.3)
            suggestions.Add($"{paging} of {dips} FPS dips came with heavy paging (at least {HeavyPageReads:0} page reads per second): memory pressure, often from programs in the background, can cause these dips.");
        if (stats.EasedShare >= 0.6)
            suggestions.Add($"GPU and CPU both stayed under 60% in {100 * stats.EasedShare:0}% of the seconds: there is plenty of headroom.");
        return new Report(session, stats, series, [.. markers.OrderBy(m => m.Index)], summary, suggestions);
    }

    static double[] Of(IReadOnlyList<SessionRow> rows, Func<SessionRow, double?> value) => [.. rows.Select(r => value(r) is double v && v >= 0 ? v : double.NaN)];

    static ulong Reasons(GpuReading g) => g.Reasons == ulong.MaxValue ? 0 : g.Reasons;

    static double Mean(IEnumerable<double> values) => values.Where(v => v >= 0).DefaultIfEmpty(double.NaN).Average();

    static double Max(IEnumerable<double> values) => values.Where(v => v >= 0).DefaultIfEmpty(double.NaN).Max();

    static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return sorted.Length == 0 ? double.NaN : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    static string Text(double value, string format, string unit) => double.IsNaN(value) ? "–" : value.ToString(format) + unit;
}
