namespace AxiomPackagePriority;

sealed class GpuPage : Control
{
    static readonly (ulong Bit, string Name)[] Limits =
    [
        (GpuReasons.Idle, "idle"), (GpuReasons.ApplicationsClocks, "applications clocks"), (GpuReasons.PowerCap, "power limit"), (GpuReasons.HardwareSlowdown, "hardware slowdown"),
        (GpuReasons.SyncBoost, "sync boost"), (GpuReasons.SoftwareThermal, "software thermal"), (GpuReasons.HardwareThermal, "hardware thermal"), (GpuReasons.PowerBrake, "power brake"),
        (GpuReasons.DisplayClock, "display clock"), (Nvml.BoardLimit, "board limit"), (Nvml.Reliability, "reliability"),
    ];

    (string Label, string Value)[] card = [], windows = [];
    List<GpuProcess> rows = [];

    public GpuPage()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Ui.Back;
    }

    public void SetData(GpuReading? gpu, string missing, string driver, string curve, IReadOnlyList<GpuProcess> processes, string scheduling, string gameMode)
    {
        card = Card(gpu, missing, driver, curve);
        windows = [("GPU scheduling", scheduling), ("Game Mode", gameMode)];
        rows = [.. processes.Where(p => p.LoadPercent > 0)];
        Invalidate();
    }

    public static (string Label, string Value)[] Card(GpuReading? g, string missing, string driver, string curve) => g == null ? [("Card", missing)] :
    [
        ("Card", g.Name), ("Driver", driver),
        ("Graphics clock", $"{Mhz(g.GraphicsMHz)} (max {Mhz(g.MaxGraphicsMHz)})"), ("Memory clock", $"{Mhz(g.MemoryMHz)} (max {Mhz(g.MaxMemoryMHz)})"),
        ("Load", $"{Percent(g.LoadPercent)} (memory controller {Percent(g.MemoryLoadPercent)})"),
        ("Video memory", g.VramUsedMB < 0 || g.VramTotalMB < 0 ? "–" : $"{g.VramUsedMB:N0} / {g.VramTotalMB:N0} MB"),
        ("Power", $"{Watts(g.PowerW)} of {Watts(g.PowerLimitW)} limit"), ("Power limit range", $"{Watts(g.PowerMinW)} – {Watts(g.PowerMaxW)}, default {Watts(g.PowerDefaultW)}"),
        ("Temperature", g.TemperatureC < 0 ? "–" : $"{g.TemperatureC} °C"), ("Fan", Percent(g.FanPercent)), ("Performance state", g.PState < 0 ? "–" : $"P{g.PState}"),
        ("Clock limited by", Limited(g.Reasons)),
        ("Core clock offset", Offset(g.CoreOffsetMHz, g.CoreOffsetMinMHz, g.CoreOffsetMaxMHz)), ("Memory clock offset", Offset(g.MemoryOffsetMHz, g.MemoryOffsetMinMHz, g.MemoryOffsetMaxMHz)),
        ("Voltage curve", curve),
    ];

    public static string Limited(ulong reasons)
    {
        if (reasons == ulong.MaxValue) return "–";
        var names = Limits.Where(l => (reasons & l.Bit) != 0).Select(l => l.Name).ToList();
        if ((reasons & ~Limits.Aggregate(0UL, (all, l) => all | l.Bit)) != 0) names.Add($"0x{reasons:X}");
        return names.Count == 0 ? "nothing" : string.Join(", ", names);
    }

    public static string Curve(IReadOnlyList<VfPoint>? points, string error)
    {
        if (points == null) return error;
        var shifted = points.Where(p => p.OffsetKHz != 0).ToList();
        return $"{points.Count} points, " + (shifted.Count == 0 ? "no offsets" : $"{shifted.Count} with an offset ({shifted.Min(p => p.OffsetKHz) / 1000.0:+0;-0;0} to {shifted.Max(p => p.OffsetKHz) / 1000.0:+0;-0;0} MHz)");
    }

    static string Mhz(int value) => value < 0 ? "–" : $"{value:N0} MHz";

    static string Percent(int value) => value < 0 ? "–" : $"{value}%";

    static string Watts(double value) => value < 0 ? "–" : $"{value:0} W";

    static string Offset(int value, int min, int max) => min == -1 && max == -1 ? "–" : $"{value:+0;-0;0} MHz (range {min:+0;-0;0} to {max:+0;-0;0})";

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float w = ClientSize.Width * 96f / DeviceDpi, h = ClientSize.Height * 96f / DeviceDpi, gap = 14, side = Math.Clamp(w * 0.36f, 260, 400), top = 58 + windows.Length * 25 + 10;
        Lines(g, MemoryPage.Panel(g, new RectangleF(1, 1, w - side - gap - 2, h - 2), Ui.Bolt, "Graphics card", false), card, 170);
        Lines(g, MemoryPage.Panel(g, new RectangleF(w - side - 1, 1, side, top), Ui.Bars, "Windows", false), windows, 112);
        var list = MemoryPage.Panel(g, new RectangleF(w - side - 1, top + gap + 1, side, h - top - gap - 2), Ui.List, "GPU use per program", false);
        if (rows.Count == 0) Ui.Write(g, "No program is using the GPU", list.X, list.Y, 15, Ui.Muted);
        for (int i = 0; i < rows.Count && (i + 1) * 28 <= list.Height + 6; i++)
        {
            var (y, p) = (list.Y + i * 28, rows[i]);
            Ui.Fit(g, p.Name, new RectangleF(list.X, y, list.Width * 0.5f, 22), 15, Ui.Text);
            Ui.Write(g, $"{p.LoadPercent:0}%", list.X + list.Width * 0.52f, y + 1, 15, Ui.Text);
            Ui.Bar(g, new RectangleF(list.X + list.Width * 0.68f, y + 8, list.Width * 0.32f, 8), p.LoadPercent / 100, Ui.Blue);
        }
    }

    static void Lines(Graphics g, RectangleF inner, (string Label, string Value)[] lines, float label)
    {
        float row = Math.Min(25, inner.Height / Math.Max(1, lines.Length)), size = row >= 23 ? 15 : 13;
        for (int i = 0; i < lines.Length; i++)
        {
            float y = inner.Y + i * row;
            Ui.Write(g, lines[i].Label, inner.X, y, size, Ui.Muted);
            Ui.Fit(g, lines[i].Value, new RectangleF(inner.X + label, y, inner.Width - label, Math.Min(22, row)), size, Ui.Text);
        }
    }
}
