using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AxiomPackagePriority;

static class ReportTests
{
    const int MouseMove = 0x200, LeftDown = 0x201, LeftUp = 0x202, Wheel = 0x20A, Leave = 0x2A3, HitTest = 0x84;
    static readonly int[] DipRows = [905, 1630, 2210, 3120, 3655, 4210], SpikeRows = [480, 2750, 3990];

    [DllImport("user32.dll")]
    static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(nint window);

    static nint Send(Control c, int message, int x, int y, int keys = 0) => SendMessage(c.Handle, message, keys, (y << 16) | (x & 0xFFFF));

    static void Scroll(Control c, int x, int y, int delta)
    {
        var p = c.PointToScreen(new Point(x, y));
        SendMessage(c.Handle, Wheel, delta << 16, (p.Y << 16) | (p.X & 0xFFFF));
    }

    static bool Near(double a, double b, double tolerance = 1e-6) => Math.Abs(a - b) <= tolerance;

    static IEnumerable<Control> All(Control root) => root.Controls.Cast<Control>().SelectMany(c => All(c).Prepend(c));

    static Button Find(Form form, string text) => All(form).OfType<Button>().Single(b => b.Text == text);

    static string Expect(double value, string unit) => double.IsFinite(value) ? value.ToString(Math.Abs(value) >= 1000 ? "0" : "0.#") + " " + unit : "–";

    static SessionStats NoStats() => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    public static Report Sample()
    {
        var random = new Random(7);
        var start = new DateTime(2026, 11, 21, 20, 15, 0);
        var rows = new List<SessionRow>();
        for (int i = 0; i < 4500; i++)
        {
            double dip = DipRows.Sum(d => Math.Exp(-Math.Pow((i - d) / 8.0, 2))), spike = SpikeRows.Sum(s => Math.Exp(-Math.Pow((i - s) / 6.0, 2)));
            double fps = 92 + 12 * Math.Sin(i / 420.0) + 4 * Math.Sin(i / 37.0) + random.NextDouble() * 6 - 3;
            fps = fps * (1 - dip) + (52 + random.NextDouble() * 4) * dip;
            fps = fps * (1 - spike) + (136 + random.NextDouble() * 4) * spike;
            bool loading = i >= 2400 && i < 2430, blind = i >= 3000 && i < 3010;
            double power = Math.Min(330, 286 + 0.42 * fps + random.NextDouble() * 8);
            bool capped = power >= 329.5;
            int load = (int)Math.Round(loading ? 31 : Math.Clamp(97 - 28 * dip + random.NextDouble() * 2 - 1, 0, 100));
            var gpu = blind ? null : new GpuReading("NVIDIA GeForce RTX 4080", capped ? 2745 : 2805 + random.Next(-12, 13), 11201, 3105, 11201, Math.Round(power, 1), 330, 150, 380, 320,
                (int)(62 + 14 * (1 - Math.Exp(-i / 900.0)) + random.NextDouble()), load, 40 + random.Next(0, 8), capped ? GpuReasons.PowerCap : 0, 9200 + i * 2 / 5, 16376,
                45 + (int)(15 * (1 - Math.Exp(-i / 1200.0))), 0, 0, 0, -500, 1000, -1000, 1500);
            double busy = Math.Round(Math.Clamp(2.6 + 2.9 * dip + random.NextDouble() * 0.6, 0, 6), 2);
            var memory = new MemoryReading(32768, 15200 - i * 3 / 4 + random.Next(-60, 61), 2100, 11000, 300, 21000, 37000, i is >= 2430 and < 2445 ? 260 + random.Next(0, 120) : Math.Round(random.NextDouble() * 4, 1), 900 + random.Next(0, 300));
            rows.Add(new SessionRow(52_000 + i, loading ? double.NaN : Math.Round(fps, 1), gpu, busy, 6, 3, memory, new ProcessMemory(18640, "WildSaga.exe", 6400 + i / 3, 7100 + i / 3, 300, 2, 1)));
        }
        double[] Of(Func<SessionRow, double> f) => rows.Select(f).ToArray();
        var series = new List<Series>
        {
            new("FPS", "FPS", Ui.Gold, Of(r => r.Fps), true),
            new("GPU load", "%", Ui.Blue, Of(r => r.Gpu?.LoadPercent ?? double.NaN), true),
            new("CPU busy", "%", Ui.Green, Of(r => Math.Round(100 * r.CpuBusy / r.CpuThreads, 1)), true),
            new("GPU clock", "MHz", Color.FromArgb(178, 120, 255), Of(r => r.Gpu?.GraphicsMHz ?? double.NaN), false),
            new("Memory clock", "MHz", Color.FromArgb(64, 200, 200), Of(r => r.Gpu?.MemoryMHz ?? double.NaN), false),
            new("Power", "W", Color.FromArgb(255, 140, 60), Of(r => r.Gpu?.PowerW ?? double.NaN), false),
            new("Temperature", "°C", Color.FromArgb(255, 110, 160), Of(r => r.Gpu?.TemperatureC ?? double.NaN), false),
            new("VRAM", "MB", Color.FromArgb(90, 170, 255), Of(r => r.Gpu?.VramUsedMB ?? double.NaN), false),
            new("RAM in use", "%", Color.FromArgb(200, 200, 120), Of(r => Math.Round(100.0 * (r.Memory!.TotalMB - r.Memory.AvailableMB) / r.Memory.TotalMB, 1)), false),
            new("Page reads", "/s", Color.FromArgb(160, 160, 170), Of(r => r.Memory?.PageReadsPerSec ?? double.NaN), false),
        };
        var markers = DipRows.Select(d => new Marker(d, "dip", $"FPS dip to {rows[d].Fps:0}"))
            .Concat(SpikeRows.Select(s => new Marker(s, "spike", $"FPS spike to {rows[s].Fps:0}")))
            .Concat([new Marker(1800, "event", "Learning cycle 3 at half time"), new Marker(2399, "event", "Loading screen"), new Marker(3000, "event", "GPU readings missing for 10 s")]).ToList();
        var sorted = rows.Select(r => r.Fps).Where(double.IsFinite).Order().ToArray();
        int cappedRows = rows.Count(r => r.Gpu is { } g && (g.Reasons & GpuReasons.PowerCap) != 0);
        var summary = new List<(string Label, string Value)>
        {
            ("Average FPS", $"{sorted.Average():0.0}"),
            ("1% low FPS", $"{sorted.Take(sorted.Length / 100).Average():0.0}"),
            ("Median FPS", $"{sorted[sorted.Length / 2]:0.0}"),
            ("GPU bound", $"{100.0 * rows.Count(r => r.Gpu?.LoadPercent >= 95) / rows.Count:0}%"),
            ("Power capped", $"{100.0 * cappedRows / rows.Count:0}%"),
            ("Max temperature", $"{rows.Max(r => r.Gpu?.TemperatureC ?? 0)} °C"),
            ("Peak VRAM", $"{rows.Max(r => r.Gpu?.VramUsedMB ?? 0) / 1024.0:0.0} GB"),
            ("Dips / spikes", $"{DipRows.Length} / {SpikeRows.Length}"),
        };
        string[] suggestions =
        [
            $"The GPU ran at its 330 W power limit for {100.0 * cappedRows / rows.Count:0}% of the session and its clock fell from about 2805 to 2745 MHz each time.",
            "All 6 FPS dips came with the CPU busy on all 6 threads and the GPU load down to about 70%: the game waited on the CPU, not on the GPU.",
            $"The temperature peaked at {rows.Max(r => r.Gpu?.TemperatureC ?? 0)} °C: there is thermal headroom.",
            "Page reads rose to about 380 per second right after the loading screen at 40:00 while RAM was refilled from disk.",
        ];
        var events = new List<SessionEvent> { new(52_000 + 1800, "Learning cycle 3 at half time"), new(52_000 + 2399, "Loading screen"), new(52_000 + 3000, "GPU readings missing for 10 s") };
        var session = new Session("Wild Saga", start, start.AddSeconds(4500), 3, 1, 2, GpuMode.ReportPerRun, rows, events);
        var stats = new SessionStats(4500, sorted.Average(), sorted.Take(sorted.Length / 100).Average(), sorted[sorted.Length / 2], 0.7, 0.05, 0, (double)cappedRows / rows.Count, 0,
            rows.Where(r => r.Gpu != null).Average(r => r.Gpu!.PowerW), 330, rows.Max(r => r.Gpu?.TemperatureC ?? 0), rows.Where(r => r.Gpu != null).Average(r => r.Gpu!.GraphicsMHz), 11201,
            rows.Max(r => r.Gpu?.VramUsedMB ?? 0), 0.64, 9, 380, DipRows.Length, SpikeRows.Length);
        return new Report(session, stats, series, markers, summary, suggestions);
    }

    static Report Tiny()
    {
        long[] seconds = [100, 101, 102, 110, 111, 113];
        var rows = seconds.Select(s => new SessionRow(s, 60, null, 1, 4, 2, null, null)).ToList();
        var session = new Session("Tiny", new DateTime(2026, 11, 21, 12, 0, 0), new DateTime(2026, 11, 21, 12, 0, 13), 1, 0, 0, GpuMode.Analysis, rows, []);
        return new Report(session, NoStats(), [new Series("Gaps", "x", Color.Red, [1, double.NaN, 3, 4, double.NaN, 6], true)], [], [], []);
    }

    public static void ShowQuietly(Form form, Point at)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = at;
        ShowWindow(form.Handle, 4);
    }

    static int Count(Bitmap bitmap, Rectangle area, Color color, int tolerance = 60)
    {
        int found = 0;
        for (int y = Math.Max(0, area.Top); y < Math.Min(bitmap.Height, area.Bottom); y++)
            for (int x = Math.Max(0, area.Left); x < Math.Min(bitmap.Width, area.Right); x++)
            {
                var p = bitmap.GetPixel(x, y);
                if (Math.Abs(p.R - color.R) + Math.Abs(p.G - color.G) + Math.Abs(p.B - color.B) < tolerance) found++;
            }
        return found;
    }

    static Bitmap Draw(Control c)
    {
        var bitmap = new Bitmap(c.Width, c.Height);
        c.DrawToBitmap(bitmap, new Rectangle(Point.Empty, c.Size));
        return bitmap;
    }

    static void Save(Form form, string path, bool tip = true)
    {
        using var bitmap = Draw(form);
        if (tip)
            foreach (var shown in form.Controls.OfType<Chart.Tip>().Where(t => t.Visible))
            {
                using var part = Draw(shown);
                using var g = Graphics.FromImage(bitmap);
                g.DrawImage(part, shown.Location);
            }
        bitmap.Save(path, ImageFormat.Png);
    }

    public static void Run(Action<bool, string> check)
    {
        try
        {
            Checks(check);
        }
        catch (Exception e)
        {
            check(false, $"exception during the report checks: {e.GetType().Name}: {e.Message} at {e.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}");
        }
    }

    static void Checks(Action<bool, string> check)
    {
        nint foreground = GetForegroundWindow();
        string folder = Path.Combine(AppContext.BaseDirectory, "report");
        Directory.CreateDirectory(folder);
        var report = Sample();
        var fpsValues = report.Series[0].Values;
        Console.WriteLine($"info sample: {report.Session.Rows.Count} rows, FPS {fpsValues.Where(double.IsFinite).Min():0.0}-{fpsValues.Where(double.IsFinite).Max():0.0}, power {report.Series[5].Values.Where(double.IsFinite).Min():0}-{report.Series[5].Values.Where(double.IsFinite).Max():0} W, {report.Series.Count} series, {report.Markers.Count} markers, {fpsValues.Count(double.IsNaN)} FPS gaps, {report.Series[1].Values.Count(double.IsNaN)} GPU gaps");

        var range = new ChartRange(report.Session.Rows);
        int changes = 0;
        range.Changed += () => changes++;
        check(range.Seconds.Length == 4500 && range.Seconds[0] == 0 && range.Seconds[^1] == 4499 && range.Total == 4499 && range.Start == 0 && range.End == 4499,
            $"range: time from the first row (second {report.Session.Rows[0].Second}), 4500 rows span 0-{range.Total} s, the whole session shown at start");
        range.Zoom(1124.75, 0.8);
        check(Near(range.Start, 224.95) && Near(range.End, 3824.15) && changes == 1, $"zoom in one step (x0.8) at 1124.75 s: {range.Start:0.###}-{range.End:0.###} s, the second under the cursor stays at 25% of the width");
        for (int i = 0; i < 40; i++) range.Zoom(1124.75, 0.8);
        check(Near(range.End - range.Start, 30) && Near(range.Start, 1124.75 - 7.5), $"40 more steps in: clamped at the 30 s minimum, {range.Start:0.###}-{range.End:0.###} s, 1124.75 s still at 25%");
        for (int i = 0; i < 40; i++) range.Zoom(1124.75, 1.25);
        check(range.Start == 0 && range.End == 4499, $"40 steps out: clamped at the whole session, {range.Start}-{range.End} s");
        range.Set(100, 130);
        range.Pan(-500);
        check(range.Start == 0 && range.End == 30, $"pan 500 s left from 100-130 s: stopped at the start, {range.Start}-{range.End} s");
        int before = changes;
        range.Pan(-10);
        check(changes == before && range.Start == 0, "pan left again at the start: nothing changes, no change event");
        range.Set(4400, 4430);
        range.Pan(500);
        check(range.Start == 4469 && range.End == 4499, $"pan 500 s right from 4400-4430 s: stopped at the end, {range.Start}-{range.End} s");
        range.Set(-50, -40);
        check(range.Start == 0 && range.End == 30, $"a 10 s range set before the start: widened to 30 s and moved to {range.Start}-{range.End} s");

        var tiny = Tiny();
        var tinyRange = new ChartRange(tiny.Session.Rows);
        tinyRange.Zoom(5, 0.5);
        check(tinyRange.Total == 13 && tinyRange.Start == 0 && tinyRange.End == 13, $"session of 13 s (shorter than 30 s): zoom keeps the whole session, {tinyRange.Start}-{tinyRange.End} s");
        check(tinyRange.Nearest(5.9) == 2 && tinyRange.Nearest(6) == 2 && tinyRange.Nearest(6.1) == 3 && tinyRange.Nearest(-5) == 0 && tinyRange.Nearest(50) == 5 && tinyRange.Nearest(12.4) == 5,
            "rows at 0, 1, 2, 10, 11, 13 s: 5.9 s and 6 s map to the row at 2 s, 6.1 s to the row at 10 s, before the start to the first row, after the end to the last");
        using (var tinyForm = new Form())
        {
            var tinyChart = new Chart(tiny, tiny.Series, tinyRange, "") { Bounds = new Rectangle(0, 0, 800, 300) };
            tinyForm.Controls.Add(tinyChart);
            var parts = tinyChart.Segments(0);
            var p = tinyChart.Plot;
            check(parts.Count == 3 && parts[0].Length == 1 && parts[1].Length == 2 && parts[2].Length == 1 && Near(parts[1][0].X, tinyChart.X(2), 1e-3) && Near(parts[1][1].X, tinyChart.X(10), 1e-3) && Near(parts[2][0].X, p.Right, 1e-3)
                && parts[0][0].Y > parts[1][0].Y && parts[1][0].Y > parts[1][1].Y && parts[1][1].Y > parts[2][0].Y,
                $"values 1, NaN, 3, 4, NaN, 6: 3 separate segments of {string.Join(", ", parts.Select(s => s.Length))} points, x by time, higher values drawn higher");
        }

        var area = Screen.FromPoint(Control.MousePosition).WorkingArea;
        using var window = new ReportWindow(report, true);
        float f = window.DeviceDpi / 96f;
        check(window.Size == new Size(Math.Min((int)(1280 * f), area.Width), Math.Min((int)(900 * f), area.Height)) && window.MinimumSize == new Size(Math.Min((int)(900 * f), area.Width), Math.Min((int)(600 * f), area.Height))
            && window.FormBorderStyle == FormBorderStyle.None,
            $"window: borderless, default {window.Width}x{window.Height} (1280x900 at {window.DeviceDpi} DPI, at most the {area.Width}x{area.Height} working area of the screen under the mouse), minimum {window.MinimumSize.Width}x{window.MinimumSize.Height}");
        window.Size = new Size((int)(1280 * f), (int)(900 * f));
        window.ShowInTaskbar = false;
        ShowQuietly(window, new Point(-30000, -30000));
        long style = GetWindowLongPtr(window.Handle, -16);
        check(window.Visible && window.Location == new Point(-30000, -30000) && (style & 0x10000) == 0,
            $"window shown off screen at {window.Location} without activation or taskbar button for the mouse and button checks; style 0x{style:X8} has no maximize box, so a title bar double-click cannot maximize it over the taskbar");
        check(Enumerable.Range(1, Learning.Cycles).All(k => !Find(window, k.ToString(CultureInfo.InvariantCulture)).Enabled && Find(window, k.ToString(CultureInfo.InvariantCulture)).BackColor != Ui.Gold) && Find(window, "Export").Enabled && window.ShownFile == null,
            "report opened without its session file and cycle list: the 12 cycle buttons are disabled and none is gold; Export is enabled");
        var charts = All(window).OfType<Chart>().ToList();
        var combined = charts.Single(c => c.Parent == window);
        var singles = charts.Where(c => c.Parent != window).OrderBy(c => c.Top).ToList();
        var list = (Panel)singles[0].Parent!;
        check(combined.Lines.SequenceEqual(report.Series.Where(s => s.Combined)) && singles.Count == report.Series.Count && singles.Select(c => c.Lines.Single()).SequenceEqual(report.Series)
            && charts.All(c => c.Range == combined.Range) && list.AutoScroll,
            $"combined chart draws the {combined.Lines.Count} Combined series ({string.Join(", ", combined.Lines.Select(s => s.Name))}); {singles.Count} individual charts in order, one per series; all {charts.Count} charts share one range; the individual charts scroll");
        var r = combined.Range;
        var plot = combined.Plot;
        int wy = (int)((plot.Y + plot.Height / 2) * f), wx = (int)Math.Round((plot.X + plot.Width * 0.25f) * f);
        double at = (wx / f - plot.X) / plot.Width * 4499;
        Scroll(combined, wx, wy, 120);
        check(Near(r.Start, at * 0.2) && Near(r.End, at * 0.2 + 4499 * 0.8) && singles.All(c => c.Range.Start == r.Start),
            $"wheel notch up at x {wx} px ({at:0.##} s): every chart shows {r.Start:0.##}-{r.End:0.##} s");
        for (int i = 0; i < 30; i++) Scroll(combined, wx, wy, 120);
        check(Near(r.End - r.Start, 30) && Near(r.Start + (wx / f - plot.X) / plot.Width * 30, at, 1e-6), $"30 more notches: 30 s minimum, {r.Start:0.##}-{r.End:0.##} s, {at:0.##} s still under the cursor");
        for (int i = 0; i < 40; i++) Scroll(combined, wx, wy, -120);
        check(r.Start == 0 && r.End == 4499, $"40 notches down: whole session, {r.Start}-{r.End} s");
        int top = list.VerticalScroll.Value;
        Scroll(singles[0], (int)(20 * f), (int)(12 * f), -120);
        check(r.Start == 0 && r.End == 4499 && list.VerticalScroll.Value > top, $"wheel over an individual chart's title: the list scrolls ({top} -> {list.VerticalScroll.Value} px), the time range stays");
        list.AutoScrollPosition = Point.Empty;
        r.Set(1000, 2000);
        var single = singles[0].Plot;
        Scroll(singles[0], (int)((single.X + single.Width / 2) * f), (int)((single.Y + single.Height / 2) * f), -120);
        check(r.End - r.Start > 1000 && list.VerticalScroll.Value == 0, $"wheel down over an individual chart's plot: it zooms out from 1000-2000 s to {r.Start:0.##}-{r.End:0.##} s and the list does not scroll ({list.VerticalScroll.Value} px)");

        r.Set(100, 130);
        int px = (int)((plot.X + plot.Width / 2) * f);
        Send(combined, LeftDown, px, wy, 1);
        Send(combined, MouseMove, px + 100, wy, 1);
        Send(combined, LeftUp, px + 100, wy);
        double panned = 100 - 100 / f / plot.Width * 30;
        check(Near(r.Start, panned, 1e-4) && Near(r.End, panned + 30, 1e-4), $"left-drag 100 px to the right at 100-130 s: {r.Start:0.###}-{r.End:0.###} s (expected {panned:0.###})");
        Send(combined, LeftDown, px, wy, 1);
        Send(combined, MouseMove, px + 3000, wy, 1);
        Send(combined, LeftUp, px + 3000, wy);
        check(r.Start == 0 && Near(r.End, 30), $"drag far to the right: stops at the start, {r.Start}-{r.End:0.###} s");
        r.Set(4400, 4430);
        Send(combined, LeftDown, px, wy, 1);
        Send(combined, MouseMove, px - 3000, wy, 1);
        Send(combined, LeftUp, px - 3000, wy);
        check(Near(r.Start, 4469) && r.End == 4499, $"drag far to the left: stops at the end, {r.Start:0.###}-{r.End} s");
        Send(combined, MouseMove, px, wy);
        Send(combined, MouseMove, px + 50, wy);
        check(Near(r.Start, 4469), "moving the mouse after the button is up does not pan");
        var doubleClick = typeof(Control).GetMethod("OnMouseDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        doubleClick.Invoke(combined, [new MouseEventArgs(MouseButtons.Left, 2, px, (int)((plot.Y - 30) * f), 0)]);
        doubleClick.Invoke(combined, [new MouseEventArgs(MouseButtons.Right, 2, px, wy, 0)]);
        bool untouched = Near(r.Start, 4469);
        doubleClick.Invoke(combined, [new MouseEventArgs(MouseButtons.Left, 2, px, wy, 0)]);
        check(untouched && r.Start == 0 && r.End == 4499, $"double-click (the chart's own OnMouseDoubleClick): above the plot and with the right button nothing changes, a left double-click in the plot shows the whole session again, {r.Start}-{r.End} s");
        Send(combined, Leave, 0, 0);

        r.Set(600, 630);
        int[] mapped = [combined.RowAt(plot.X), combined.RowAt(plot.Right), combined.RowAt(plot.X + plot.Width / 2), combined.RowAt(plot.X + plot.Width * 10.4f / 30), combined.RowAt(plot.X + plot.Width * 10.6f / 30), combined.RowAt(plot.X - 40), combined.RowAt(plot.Right + 40)];
        check(mapped.SequenceEqual([600, 630, 615, 610, 611, 600, 630]), $"hover mapping at 600-630 s: left edge, right edge, middle, 10.4 s, 10.6 s, left of the plot, right of the plot -> rows {string.Join(", ", mapped)}");
        r.Reset();
        float dipX = combined.X(905);
        int snapped = combined.RowAt(dipX + 4), free = combined.RowAt(dipX + 8);
        check(snapped == 905 && free == r.Nearest((dipX + 8 - plot.X) / plot.Width * 4499) && free != 905, $"whole session: 4 px from the dip marker the hover snaps to its row 905, 8 px away it takes the nearest row {free}");
        var rows = Enumerable.Range(0, 200).Select(i => plot.X + plot.Width * i / 199f).Select(x => (x, row: combined.RowAt(x))).ToList();
        var unsnapped = rows.Where(p => combined.Marks.All(m => Math.Abs(m.X - p.x) > 6)).ToList();
        check(unsnapped.All(p => p.row == r.Nearest((p.x - plot.X) / plot.Width * 4499)) && rows.Zip(rows.Skip(1)).All(p => p.First.row <= p.Second.row) && rows[0].row == 0 && rows[^1].row == 4499,
            $"whole session: 200 x positions map to the nearest row ({unsnapped.Count} away from markers checked), never backwards, first 0 and last 4499");

        var tip = (Func<Chart.Tip?>)(() => window.Controls.OfType<Chart.Tip>().SingleOrDefault());
        Send(combined, MouseMove, (int)Math.Round(dipX * f) + 3, wy);
        var shown = tip();
        check(combined.Hovered == 905 && shown != null && shown.Visible && shown.Parent == window && window.Controls.GetChildIndex(shown) == 0 && shown.Lines.SequenceEqual(combined.TipLines(905))
            && !new Rectangle(shown.Location, shown.Size).Contains(window.PointToClient(combined.PointToScreen(new Point((int)Math.Round(dipX * f) + 3, wy)))),
            $"mouse 3 px right of the dip marker: hover on row 905, tooltip on top of the window at {shown?.Bounds}, not under the cursor, showing the lines of that row");
        var lines = combined.TipLines(905);
        var dipMarker = report.Markers.Single(m => m.Index == 905);
        bool every = lines.Count == 1 + report.Series.Count + 1 && lines[0].Name == "0:15:05" && lines[^1].Name == "▼ " + dipMarker.Text
            && report.Series.Select((s, i) => lines[i + 1].Name == s.Name && lines[i + 1].Value == Expect(s.Values[905], s.Unit) && lines[i + 1].Color == s.Color).All(ok => ok);
        check(every, "tooltip at 15:05 lists the time, every series of the report with its unit and the dip there: " + string.Join(" | ", lines.Select(l => (l.Name + " " + l.Value).Trim())));
        var powerChart = singles.Single(c => c.Lines[0].Name == "Power");
        check(powerChart.TipLines(905).SequenceEqual(lines), "the Power chart, which draws only power, lists the same lines: FPS, loads, clocks, temperature, VRAM, RAM and page reads");
        var blind = combined.TipLines(3005);
        check(blind.Skip(1).Take(report.Series.Count).Where(l => l.Name is "GPU load" or "GPU clock" or "Memory clock" or "Power" or "Temperature" or "VRAM").All(l => l.Value == "–")
            && blind.Single(l => l.Name == "FPS").Value == Expect(report.Series[0].Values[3005], "FPS") && blind.Count == 1 + report.Series.Count,
            "row 3005 without a GPU reading: the GPU lines show –, FPS and the rest show their values, no marker line");
        Send(combined, MouseMove, (int)Math.Round(dipX * f) + 3, (int)((plot.Y - 30) * f));
        check(combined.Hovered == -1 && tip()?.Visible == false, "mouse above the plot: no hover, tooltip hidden");
        Send(combined, MouseMove, (int)Math.Round(dipX * f) + 3, wy);
        Send(combined, Leave, 0, 0);
        check(combined.Hovered == -1 && tip()?.Visible == false, "mouse leaves the chart: no hover, tooltip hidden");

        var fpsParts = combined.Segments(0);
        var gpuParts = combined.Segments(1);
        var cpuParts = combined.Segments(2);
        check(fpsParts.Count == 2 && fpsParts[0].Length == 2400 && fpsParts[1].Length == 2070 && gpuParts.Count == 2 && gpuParts[0].Length == 3000 && gpuParts[1].Length == 1490 && cpuParts.Count == 1 && cpuParts[0].Length == 4500,
            $"NaN gaps at the whole session: FPS {string.Join(" + ", fpsParts.Select(s => s.Length))} points (loading screen 2400-2429), GPU load {string.Join(" + ", gpuParts.Select(s => s.Length))} (no reading 3000-3009), CPU busy {string.Join(" + ", cpuParts.Select(s => s.Length))}");
        r.Set(2380, 2450);
        fpsParts = combined.Segments(0);
        check(fpsParts.Count == 2 && fpsParts[0].Length == 21 && fpsParts[1].Length == 22 && Near(fpsParts[0][^1].X, combined.X(2399), 1e-3) && Near(fpsParts[1][0].X, combined.X(2430), 1e-3),
            $"zoomed to 2380-2450 s: FPS in {fpsParts.Count} segments of {string.Join(" and ", fpsParts.Select(s => s.Length))} points, ending at 2399 s and starting again at 2430 s");
        using (var picture = Draw(combined))
        {
            int gapFrom = (int)Math.Ceiling(combined.X(2399) * f) + 3, gapTo = (int)Math.Floor(combined.X(2430) * f) - 3, plotTop = (int)Math.Ceiling(plot.Y * f) + 2, plotBottom = (int)Math.Floor(plot.Bottom * f) - 2;
            int inside = Count(picture, Rectangle.FromLTRB(gapFrom, plotTop, gapTo, plotBottom), Ui.Gold), outside = Count(picture, Rectangle.FromLTRB((int)(combined.X(2381) * f), plotTop, (int)(combined.X(2398) * f), plotBottom), Ui.Gold);
            check(inside == 0 && outside > 20 && gapTo - gapFrom > 300, $"drawn: no FPS pixel in the {gapTo - gapFrom} px of the loading-screen gap, {outside} FPS pixels just before it");
        }

        r.Reset();
        var marks = combined.Marks;
        check(marks.Count == report.Markers.Count && marks.All(m => Near(m.X, plot.X + r.Seconds[m.Marker.Index] / 4499 * plot.Width, 1e-3)),
            $"whole session: all {marks.Count} markers placed at their row's time: " + string.Join(", ", marks.Select(m => $"{m.Marker.Kind} {m.Marker.Index} at {m.X:0.0}")));
        r.Set(800, 1000);
        marks = combined.Marks;
        check(marks.Count == 1 && marks[0].Marker.Index == 905 && Near(marks[0].X, plot.X + 105 / 200.0 * plot.Width, 1e-3), $"800-1000 s: only the dip at 905 is placed, at x {marks.FirstOrDefault().X:0.0}");
        using (var picture = Draw(combined))
        {
            int mx = (int)Math.Round(marks[0].X * f), lane = (int)Math.Round((plot.Y - 9) * f);
            int dips = Count(picture, new Rectangle(mx - 4, lane - 5, 9, 10), Color.FromArgb(240, 84, 84)), elsewhere = Count(picture, new Rectangle((int)(plot.X * f), lane - 5, (int)(plot.Width * f), 10), Color.FromArgb(240, 84, 84));
            check(dips > 10 && dips == elsewhere, $"drawn: {dips} red dip pixels at x {mx}, none elsewhere in the marker lane");
        }
        r.Reset();
        using (var picture = Draw(combined))
        {
            int lane = (int)Math.Round((plot.Y - 9) * f);
            int Kind(int row, Color color) => Count(picture, new Rectangle((int)Math.Round(combined.X(row) * f) - 4, lane - 5, 9, 11), color);
            int spike = Kind(480, Ui.Green), gold = Kind(1800, Ui.Gold), dip = Kind(905, Color.FromArgb(240, 84, 84));
            check(spike > 10 && gold > 10 && dip > 10, $"drawn at the whole session: spike at 480 green ({spike} px), event at 1800 gold ({gold} px), dip at 905 red ({dip} px)");
        }

        var first = combined.Segments(0)[0];
        for (int i = 0; i < 5; i++) Send(combined, MouseMove, (int)((plot.X + 50 + i * 37) * f), wy);
        bool kept = ReferenceEquals(combined.Segments(0)[0], first);
        r.Set(10, 50);
        check(kept && !ReferenceEquals(combined.Segments(0)[0], first), "hover reuses the cached point arrays (same arrays after 5 mouse moves); a new range builds new ones");
        Send(combined, Leave, 0, 0);
        var clock = Stopwatch.StartNew();
        var paint = new List<double>();
        var move = new List<double>();
        var cold = new List<double>();
        r.Reset();
        using (var frame = new Bitmap(combined.Width, combined.Height))
        {
            combined.DrawToBitmap(frame, new Rectangle(Point.Empty, combined.Size));
            for (int i = 0; i < 30; i++)
            {
                clock.Restart();
                Send(combined, MouseMove, (int)((plot.X + 20 + i * 27) * f), wy);
                move.Add(clock.Elapsed.TotalMilliseconds);
                clock.Restart();
                combined.DrawToBitmap(frame, new Rectangle(Point.Empty, combined.Size));
                paint.Add(clock.Elapsed.TotalMilliseconds);
            }
            Send(combined, Leave, 0, 0);
            for (int i = 0; i < 30; i++)
            {
                r.Set(i, 4499 - i);
                clock.Restart();
                combined.DrawToBitmap(frame, new Rectangle(Point.Empty, combined.Size));
                cold.Add(clock.Elapsed.TotalMilliseconds);
            }
        }
        string Spread(List<double> v) => $"median {v.Order().ElementAt(v.Count / 2):0.00} ms, min {v.Min():0.00}, max {v.Max():0.00} (n={v.Count})";
        Console.WriteLine($"info combined chart, 4500 rows x 3 lines, {combined.Width}x{combined.Height} px: mouse move {Spread(move)}; hover paint from the cache {Spread(paint)}; paint after a range change {Spread(cold)}");
        r.Reset();

        Save(window, Path.Combine(folder, "report_1280x900.png"));
        using (var stack = new Bitmap(singles[0].Width, singles.Sum(c => c.Height)))
        {
            using (var g = Graphics.FromImage(stack))
                for (int i = 0, y = 0; i < singles.Count; y += singles[i++].Height)
                    using (var part = Draw(singles[i])) g.DrawImage(part, 0, y);
            stack.Save(Path.Combine(folder, "report_charts.png"), ImageFormat.Png);
        }
        window.Size = new Size((int)(900 * f), (int)(600 * f));
        check(window.Size == new Size((int)(900 * f), (int)(600 * f)) && combined.Width > 0 && list.Height > 0 && Find(window, "Close").Right <= window.ClientSize.Width,
            $"900x600: combined chart {combined.Bounds}, list {list.Bounds}, buttons inside the window");
        var cycleRow = Enumerable.Range(1, Learning.Cycles).Select(k => Find(window, k.ToString(CultureInfo.InvariantCulture))).ToList();
        var exportButton = Find(window, "Export");
        var closeButton = Find(window, "Close");
        check(cycleRow.All(b => b.Top == exportButton.Top) && cycleRow.Zip(cycleRow.Skip(1)).All(p => p.First.Right < p.Second.Left) && cycleRow[^1].Right < exportButton.Left && exportButton.Right <= window.ClientSize.Width &&
            exportButton.Bottom < closeButton.Top && closeButton.Bottom <= window.ClientSize.Height && cycleRow[0].Top > list.Bottom,
            $"900x600: cycle buttons 1-12 in one row below the chart list (list bottom {list.Bottom}, row {cycleRow[0].Top}-{cycleRow[0].Bottom}, x {cycleRow[0].Left}-{cycleRow[^1].Right}), Export at the row's right end (x {exportButton.Left}-{exportButton.Right} of {window.ClientSize.Width}), Close below it (y {closeButton.Top}-{closeButton.Bottom} of {window.ClientSize.Height})");
        Save(window, Path.Combine(folder, "report_900x600.png"));
        var screenSize = Screen.PrimaryScreen!.WorkingArea.Size;
        window.Size = screenSize;
        check(window.Size == screenSize && window.Location == new Point(-30000, -30000) && combined.Width > 0 && list.Height > 0 && Find(window, "Close").Right <= window.ClientSize.Width,
            $"{screenSize.Width}x{screenSize.Height} (the primary screen's working area), still off screen: combined chart {combined.Bounds}, list {list.Bounds}, buttons inside the window");
        Save(window, Path.Combine(folder, "report_screen.png"));
        window.Size = new Size((int)(1280 * f), (int)(900 * f));
        for (int i = 0; i < 12; i++) Scroll(combined, (int)Math.Round(combined.X(905) * f), wy, 120);
        Save(window, Path.Combine(folder, "report_zoomed.png"));
        Send(combined, MouseMove, (int)Math.Round(combined.X(905) * f) + 2, wy);
        Save(window, Path.Combine(folder, "report_hover.png"));
        Save(window, Path.Combine(folder, "report_hover_raw.png"), false);
        Console.WriteLine($"info zoomed and hover renders at {r.Start:0.##}-{r.End:0.##} s, hovered row {combined.Hovered}; numbers in culture {System.Globalization.CultureInfo.CurrentCulture.Name}, decimal separator '{System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator}'");
        Send(combined, Leave, 0, 0);
        r.Reset();

        var screen = window.PointToScreen(Point.Empty);
        int Hit(int x, int y) => (int)SendMessage(window.Handle, HitTest, 0, ((screen.Y + y) << 16) | ((screen.X + x) & 0xFFFF));
        int[] hits = [Hit(400, 20), Hit(window.ClientSize.Width - 23, 24), Hit(2, 400), Hit(window.ClientSize.Width - 2, 400), Hit(600, 2), Hit(600, window.ClientSize.Height - 2), Hit(2, 2), Hit(window.ClientSize.Width - 2, window.ClientSize.Height - 2), Hit(600, 100)];
        check(hits.SequenceEqual([2, 1, 10, 11, 12, 15, 13, 17, 1]), $"hit test: title bar drags (2), close button clicks (1), edges and corners resize (10, 11, 12, 15, 13, 17), content is client (1): {string.Join(", ", hits)}");

        var modes = new List<GpuMode>();
        int resets = 0;
        window.ModeChosen += modes.Add;
        window.ResetRequested += () => resets++;
        Find(window, "Report per run").PerformClick();
        Find(window, "Live adjustment").PerformClick();
        check(modes.SequenceEqual([GpuMode.ReportPerRun, GpuMode.Live]) && Find(window, "Live adjustment").BackColor == Ui.Gold && Find(window, "Report per run").BackColor == Ui.Back,
            $"Report per run and Live adjustment raise ModeChosen with {string.Join(" then ", modes)}; the chosen one is drawn gold");
        Find(window, "Reset").PerformClick();
        check(resets == 0 && Find(window, "Yes, reset").Visible && Find(window, "Cancel").Visible && !Find(window, "Reset").Visible && !Find(window, "Report per run").Visible,
            "Reset: nothing raised yet, the window asks with Yes, reset and Cancel");
        Save(window, Path.Combine(folder, "report_confirm.png"));
        Find(window, "Cancel").PerformClick();
        check(resets == 0 && Find(window, "Reset").Visible && !Find(window, "Yes, reset").Visible, "Cancel: nothing raised, the normal buttons are back");
        Find(window, "Reset").PerformClick();
        Find(window, "Yes, reset").PerformClick();
        check(resets == 1 && modes.Count == 2 && Find(window, "Reset").Visible, "Reset then Yes, reset: ResetRequested raised once");

        using (var locked = new ReportWindow(report with { Session = report.Session with { Mode = GpuMode.Analysis } }, false) { ShowInTaskbar = false })
        {
            ShowQuietly(locked, new Point(-30000, -30000));
            var lockedModes = new List<GpuMode>();
            int lockedResets = 0;
            locked.ModeChosen += lockedModes.Add;
            locked.ResetRequested += () => lockedResets++;
            var perRun = Find(locked, "Report per run");
            var liveButton = Find(locked, "Live adjustment");
            perRun.PerformClick();
            liveButton.PerformClick();
            var click = typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
            click.Invoke(perRun, [EventArgs.Empty]);
            click.Invoke(liveButton, [EventArgs.Empty]);
            check(!perRun.Enabled && !liveButton.Enabled && lockedModes.Count == 0, "tuning not allowed: both mode buttons disabled; clicks and forced click events raise no ModeChosen");
            Find(locked, "Reset").PerformClick();
            Find(locked, "Yes, reset").PerformClick();
            check(lockedResets == 1, "tuning not allowed: Reset still asks and then raises ResetRequested");
            Save(locked, Path.Combine(folder, "report_readonly.png"));
        }

        using (var hidden = new ReportWindow(report, true) { ShowInTaskbar = false, Opacity = 0, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) })
        {
            bool closed = false;
            hidden.FormClosed += (_, _) => closed = true;
            using (Draw(hidden)) { }
            Send(hidden, LeftUp, hidden.ClientSize.Width - 69, 24);
            bool minimized = hidden.WindowState == FormWindowState.Minimized, seen = IsWindowVisible(hidden.Handle);
            Send(hidden, LeftUp, hidden.ClientSize.Width - 23, 24);
            check(minimized && !seen && closed, $"title bar glyphs on a window that is never shown: minimize sets it minimized ({minimized}, window visible {seen}), close closes it ({closed})");
        }
        Find(window, "Close").PerformClick();
        check(window.IsDisposed, "Close button: window closed");
        var empty = new Report(report.Session with { Rows = [], Events = [] }, NoStats(), [], [], [], []);
        using (var blank = new ReportWindow(empty, true) { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000) })
        {
            var blankCharts = All(blank).OfType<Chart>().ToList();
            using (Draw(blank)) { }
            var blankChart = blankCharts.Single();
            check(blankChart.Lines.Count == 0 && blankChart.RowAt(blankChart.Plot.X + 10) == -1 && blankChart.Marks.Count == 0 && blankChart.Range.Total == 1,
                "empty report (no rows, series, markers, summary or suggestions): the window builds and draws, one empty chart, no hover row");
            var blankPages = blank.Pages();
            int blankImages = blankPages.Sum(p => p.Count);
            foreach (var (image, _) in blankPages.SelectMany(p => p)) image.Dispose();
            var blankObserved = ReportWindow.Observed(empty);
            check(blankImages == 1 + ReportWindow.Legend().Count + blankObserved.Count && blankObserved.Count == 8 && blankObserved[5].Text == "No suggestions for this session." && blankObserved[^1].Text == "None were marked.",
                $"empty report exported: {blankImages} images (the overview, the explanations and {blankObserved.Count} lines ending in \"{blankObserved[5].Text}\" and \"{blankObserved[^1].Text}\")");
        }
        Cycles(check, folder);
        Export(check);
        Explained(check, report);
        Console.WriteLine($"info renders in {folder}; foreground window unchanged during the checks: {GetForegroundWindow() == foreground}");
    }

    static IEnumerable<Point> Sampled(int width, int height) =>
        from y in Enumerable.Range(0, height).Where(y => y % 17 == 0 || y == height - 1)
        from x in Enumerable.Range(0, width).Where(x => x % 17 == 0 || x == width - 1)
        select new Point(x, y);

    static void Cycles(Action<bool, string> check, string pictures)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "report_cycles_test");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Session Make(DateTime start, double level) => new("Cycle Report Game", start, start.AddMinutes(2), 1, 0, 0, GpuMode.Analysis,
            [.. Enumerable.Range(0, 120).Select(i => new SessionRow(1000 + i, i == 50 ? double.NaN : level + i % 7 - 3, null, 2, 8, 4, null, null))], []);
        string a = SessionStore.Save(Make(new DateTime(2026, 11, 20, 18, 0, 0), 60), folder);
        string b = SessionStore.Save(Make(new DateTime(2026, 11, 21, 18, 0, 0), 90), folder);
        string c = SessionStore.Save(Make(new DateTime(2026, 11, 22, 18, 0, 0), 120), folder);
        string?[] cycles = [a, null, b, c, null, null, null, null, null, null, null, null];
        using (var window = new ReportWindow(Analysis.Analyze(SessionStore.Load(c)), true, c, cycles) { ShowInTaskbar = false })
        {
            ShowQuietly(window, new Point(-30000, -30000));
            Button Number(int k) => Find(window, k.ToString(CultureInfo.InvariantCulture));
            string State()
            {
                var fps = All(window).OfType<Chart>().Single(x => x.Parent == window).Lines[0].Values.Where(double.IsFinite).ToArray();
                return $"{Path.GetFileNameWithoutExtension(window.ShownFile)} FPS {fps.Min().ToString(CultureInfo.InvariantCulture)}-{fps.Max().ToString(CultureInfo.InvariantCulture)}, " +
                    $"enabled {string.Join(" ", Enumerable.Range(1, Learning.Cycles).Where(k => Number(k).Enabled))}, gold {string.Join(" ", Enumerable.Range(1, Learning.Cycles).Where(k => Number(k).BackColor == Ui.Gold))}";
            }
            var steps = new List<string> { State() };
            var old = All(window).OfType<Chart>().ToList();
            Number(1).PerformClick();
            steps.Add(State());
            var fresh = All(window).OfType<Chart>().ToList();
            bool rebuilt = old.All(x => x.IsDisposed) && fresh.Count == old.Count && !fresh.Any(old.Contains);
            var selected = window.Current;
            typeof(Button).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(Number(2), [EventArgs.Empty]);
            Number(1).PerformClick();
            bool kept = ReferenceEquals(window.Current, selected);
            steps.Add(State());
            Save(window, Path.Combine(pictures, "report_cycles.png"));
            string name = ReportWindow.ExportName(window.Current.Session, new DateTime(2026, 12, 5, 23, 59, 59));
            check(name == "Cycle Report Game_20261120-180000_2026-11-20_57_63_-2026-12-05.pdf" && name.Split('_')[1] == Path.GetFileNameWithoutExtension(a),
                $"Export names the session in view after cycle 1 was opened: {name} (its ID is the session file's name {Path.GetFileNameWithoutExtension(a)})");
            Pages(check, window, pictures);
            Number(3).PerformClick();
            steps.Add(State());
            Number(4).PerformClick();
            steps.Add(State());
            check(string.Join(" | ", steps) == "20261122-180000 FPS 117-123, enabled 1 3 4, gold 4 | 20261120-180000 FPS 57-63, enabled 1 3 4, gold 1 | 20261120-180000 FPS 57-63, enabled 1 3 4, gold 1 | " +
                "20261121-180000 FPS 87-93, enabled 1 3 4, gold 3 | 20261122-180000 FPS 117-123, enabled 1 3 4, gold 4" && rebuilt && kept,
                $"cycle buttons with sessions for cycles 1 and 3 and the running cycle 4, opened on cycle 4, then 1, a forced click on the empty 2, 1 again, 3, 4: {string.Join(" | ", steps)}; " +
                $"opening another cycle rebuilds the {fresh.Count} charts from its session and disposes the old ones ({rebuilt}); the empty cycle and the cycle in view load nothing ({kept})");
        }
        Directory.Delete(folder, true);
    }

    static void Pages(Action<bool, string> check, ReportWindow window, string pictures)
    {
        float f = window.DeviceDpi / 96f;
        var margin = new RectangleF(24, 24, Pdf.Width - 48, Pdf.Height - 48);
        var singles = All(window).OfType<Chart>().Where(x => x.Parent != window).OrderBy(x => x.Top).ToList();
        var list = singles[0].Parent!;
        var culture = CultureInfo.CurrentCulture;
        var pages = window.Pages();
        byte[] pdf;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            pdf = Pdf.Build(pages, Ui.Back);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        try
        {
            File.WriteAllBytes(Path.Combine(pictures, "report_export.pdf"), pdf);
            using var whole = Draw(window);
            var top = pages[0][0].Image;
            int from = (int)(49 * f), cycleTop = Find(window, "1").Top;
            bool cropped = top.Width == window.ClientSize.Width && from + top.Height >= list.Bottom && from + top.Height <= cycleTop && pages[0][0].Place == Pdf.Fit(top.Size, margin) &&
                Enumerable.Range(4, top.Width - 8).All(x => top.GetPixel(x, 0).ToArgb() == Ui.Back.ToArgb() && top.GetPixel(x, top.Height - 1).ToArgb() == Ui.Back.ToArgb()) &&
                Sampled(top.Width, top.Height).All(p => top.GetPixel(p.X, p.Y).ToArgb() == whole.GetPixel(p.X, p.Y + from).ToArgb());
            check(cropped, $"PDF page 1: the window from below the title bar (row {from}) to above the cycle row ({from + top.Height} <= {cycleTop}, the chart list ends at {list.Bottom}), {top.Width}x{top.Height} px, " +
                $"its first and last rows plain background, its pixels the window's; fitted into the page margins at {pages[0][0].Place}");
            var legend = ReportWindow.Legend();
            var observed = ReportWindow.Observed(window.Current);
            int chartsAt = 1 + legend.Count, observedAt = chartsAt + singles.Count;
            var flat = pages.SelectMany((p, k) => p.Select((x, j) => (Page: k, Opens: j == 0, x.Image, x.Place))).ToList();
            bool counted = flat.Count == observedAt + observed.Count;
            var placed = flat.Skip(chartsAt).Take(singles.Count).ToList();
            bool charts = counted && placed.Zip(singles).All(p =>
            {
                using var full = Draw(p.Second);
                var image = p.First.Image;
                return image.Width == p.Second.Width && image.Height == p.Second.Height - p.Second.Padding.Bottom && p.First.Place.X == margin.X && p.First.Place.Width == margin.Width &&
                    Math.Abs(p.First.Place.Height - margin.Width * image.Height / image.Width) < 0.01 && Sampled(image.Width, image.Height).All(q => image.GetPixel(q.X, q.Y).ToArgb() == full.GetPixel(q.X, q.Y).ToArgb()) &&
                    Sampled(image.Width, image.Height).Select(q => image.GetPixel(q.X, q.Y).ToArgb()).Distinct().Count() > 3;
            });
            var texts = flat.Skip(1).Take(legend.Count).Concat(flat.Skip(observedAt)).Zip(legend.Concat(observed)).ToList();
            bool written = counted && texts.All(p => p.First.Image.Width == (int)(margin.Width * 2) && p.First.Place.X == margin.X && p.First.Place.Width == margin.Width &&
                Math.Abs(p.First.Place.Height - p.First.Image.Height / 2f) < 0.01 && Count(p.First.Image, new Rectangle(Point.Empty, p.First.Image.Size), p.Second.Color) > 20);
            float Gap(int i) => i == 0 || i >= chartsAt - 1 && i < observedAt ? 12 : 0;
            bool flowed = counted && flat.All(x => x.Place.Y >= margin.Y - 0.01 && x.Place.Bottom <= margin.Bottom + 0.01) && Enumerable.Range(1, flat.Count - 1).All(i =>
            {
                var (prev, next) = (flat[i - 1], flat[i]);
                bool fresh = i == observedAt;
                return next.Opens
                    ? next.Page == prev.Page + 1 && Math.Abs(next.Place.Y - margin.Y) < 0.01 && (fresh || prev.Place.Bottom + Gap(i - 1) + next.Place.Height > margin.Bottom)
                    : next.Page == prev.Page && !fresh && Math.Abs(next.Place.Y - (prev.Place.Bottom + Gap(i - 1))) < 0.01;
            });
            check(charts && written && flowed, $"PDF: page 1 holds the window's overview and, from y {flat[1].Place.Y:0.#} on page {flat[1].Page + 1}, the {legend.Count} lines explaining the lines, markers and shares; " +
                $"the {placed.Count} charts in full (also those scrolled out of the list) from page {flat[chartsAt].Page + 1}, 12 pt below the explanations and 12 pt apart, each the chart's own pixels at the margins' width; " +
                $"the {observed.Count} lines of what A.P.P. analyzed and observed from page {flat[observedAt].Page + 1} of {pages.Count}; every text line {(int)(margin.Width * 2)} px wide (2 px per pt) and drawn in its colour; " +
                "a new page only when the next part does not fit, and always before what A.P.P. analyzed and observed");
            string error = Parse(pdf, out var parsed);
            bool structure = error == "" && parsed.Count == pages.Count && parsed.Zip(pages).All(p => p.First.Images.Count == p.Second.Count);
            bool content = structure && parsed.Zip(pages).All(p => Content(p.First.Content, [.. p.Second.Select(x => x.Place)], Ui.Back));
            bool pixels = structure && parsed.Zip(pages).All(p => p.First.Images.Zip(p.Second).All(i => i.First.Width == i.Second.Image.Width && i.First.Height == i.Second.Image.Height && i.First.Rgb.Length == i.First.Width * i.First.Height * 3 &&
                Sampled(i.First.Width, i.First.Height).All(q =>
                {
                    var color = i.Second.Image.GetPixel(q.X, q.Y);
                    int at = (q.Y * i.First.Width + q.X) * 3;
                    return i.First.Rgb[at] == color.R && i.First.Rgb[at + 1] == color.G && i.First.Rgb[at + 2] == color.B;
                })));
            check(structure && content && pixels,
                $"the PDF built in de-DE reads back ({(error == "" ? "valid header, cross-reference table and trailer" : error)}): {parsed.Count} A4 landscape pages, page background and image places in '.' decimals ({content}), " +
                $"every image's size and sampled RGB pixels equal to the window's ({pixels}); {pdf.Length:N0} bytes, saved as report_export.pdf");
        }
        finally
        {
            foreach (var (image, _) in pages.SelectMany(p => p)) image.Dispose();
        }
    }

    static bool Content(string text, IReadOnlyList<RectangleF> places, Color background)
    {
        string[] lines = text.Split('\n');
        if (lines.Length != places.Count + 2 || lines[^1] != "") return false;
        double D(Group g) => double.Parse(g.Value, CultureInfo.InvariantCulture);
        bool Near(Group g, double value) => Math.Abs(D(g) - value) <= 0.001;
        var fill = Regex.Match(lines[0], @"^q (\d+(?:\.\d+)?) (\d+(?:\.\d+)?) (\d+(?:\.\d+)?) rg 0 0 842 595 re f Q$");
        if (!fill.Success || !Near(fill.Groups[1], background.R / 255.0) || !Near(fill.Groups[2], background.G / 255.0) || !Near(fill.Groups[3], background.B / 255.0)) return false;
        for (int j = 0; j < places.Count; j++)
        {
            var m = Regex.Match(lines[j + 1], @"^q (-?\d+(?:\.\d+)?) 0 0 (-?\d+(?:\.\d+)?) (-?\d+(?:\.\d+)?) (-?\d+(?:\.\d+)?) cm /Im(\d+) Do Q$");
            var r = places[j];
            if (!m.Success || m.Groups[5].Value != j.ToString(CultureInfo.InvariantCulture) || !Near(m.Groups[1], r.Width) || !Near(m.Groups[2], r.Height) || !Near(m.Groups[3], r.X) || !Near(m.Groups[4], Pdf.Height - r.Bottom)) return false;
        }
        return true;
    }

    static string Parse(byte[] pdf, out List<(string Content, List<(int Width, int Height, byte[] Rgb)> Images)> pages)
    {
        pages = [];
        string text = Encoding.Latin1.GetString(pdf);
        int I(string value) => int.Parse(value, CultureInfo.InvariantCulture);
        bool At(int index, string expected) => index >= 0 && index + expected.Length <= text.Length && string.CompareOrdinal(text, index, expected, 0, expected.Length) == 0;
        if (!At(0, "%PDF-1.4\n%\u00E2\u00E3\u00CF\u00D3\n")) return "no PDF 1.4 header with a binary comment line";
        int tail = text.LastIndexOf("startxref\n", StringComparison.Ordinal);
        if (tail < 0 || !text.EndsWith("\n%%EOF\n", StringComparison.Ordinal)) return "no startxref and %%EOF at the end";
        int xref = I(text[(tail + 10)..text.IndexOf('\n', tail + 10)]);
        if (!At(xref, "xref\n0 ")) return "startxref does not point at the cross-reference table";
        int line = text.IndexOf('\n', xref + 5), size = I(text[(xref + 7)..line]), entries = line + 1;
        if (!At(entries, "0000000000 65535 f \n")) return "cross-reference entry 0";
        var offsets = new int[size];
        for (int n = 1; n < size; n++)
        {
            string entry = text.Substring(entries + 20 * n, 20);
            if (!entry.EndsWith(" 00000 n \n", StringComparison.Ordinal) || !int.TryParse(entry[..10], NumberStyles.None, CultureInfo.InvariantCulture, out offsets[n]) || !At(offsets[n], $"{n} 0 obj\n"))
                return $"cross-reference entry {n} does not point at object {n}";
        }
        string trailer = $"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n";
        if (!At(entries + 20 * size, trailer) || entries + 20 * size + trailer.Length != text.Length) return "trailer";
        string Dictionary(int n)
        {
            int start = offsets[n] + $"{n} 0 obj\n".Length;
            int end = text.IndexOf(">>\n", start, StringComparison.Ordinal);
            return end < 0 ? "" : text[start..(end + 2)];
        }
        byte[]? Data(int n, string dictionary)
        {
            var length = Regex.Match(dictionary, @" /Length (\d+) >>$");
            int start = offsets[n] + $"{n} 0 obj\n".Length + dictionary.Length + "\nstream\n".Length;
            if (!length.Success || !At(start - "\nstream\n".Length, "\nstream\n")) return null;
            int count = I(length.Groups[1].Value);
            return At(start + count, "\nendstream\nendobj\n") ? pdf[start..(start + count)] : null;
        }
        var used = new HashSet<int> { 1, 2 };
        if (Dictionary(1) != "<< /Type /Catalog /Pages 2 0 R >>" || !At(offsets[1] + 8 + Dictionary(1).Length, "\nendobj\n")) return "catalog";
        var tree = Regex.Match(Dictionary(2), @"^<< /Type /Pages /Kids \[((?:\d+ 0 R ?)*)\] /Count (\d+) >>$");
        if (!tree.Success) return "page tree";
        var kids = Regex.Matches(tree.Groups[1].Value, @"(\d+) 0 R").Select(m => I(m.Groups[1].Value)).ToList();
        if (I(tree.Groups[2].Value) != kids.Count) return "page count";
        foreach (int p in kids)
        {
            if (p < 3 || p >= size || !used.Add(p)) return $"page object {p}";
            var page = Regex.Match(Dictionary(p), @"^<< /Type /Page /Parent 2 0 R /MediaBox \[0 0 842 595\] /Resources << /XObject << ((?:/Im\d+ \d+ 0 R ?)*) >> >> /Contents (\d+) 0 R >>$");
            if (!page.Success) return $"page {p}";
            int contents = I(page.Groups[2].Value);
            if (contents < 3 || contents >= size || !used.Add(contents) || Data(contents, Dictionary(contents)) is not byte[] content) return $"contents of page {p}";
            var images = new List<(int Width, int Height, byte[] Rgb)>();
            foreach (Match im in Regex.Matches(page.Groups[1].Value, @"/Im(\d+) (\d+) 0 R"))
            {
                int j = I(im.Groups[1].Value), n = I(im.Groups[2].Value);
                if (j != images.Count || n < 3 || n >= size || !used.Add(n)) return $"image {j} of page {p}";
                string dictionary = Dictionary(n);
                var head = Regex.Match(dictionary, @"^<< /Type /XObject /Subtype /Image /Width (\d+) /Height (\d+) /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length \d+ >>$");
                if (!head.Success || Data(n, dictionary) is not byte[] packed) return $"image object {n}";
                using var inflate = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
                using var raw = new MemoryStream();
                inflate.CopyTo(raw);
                images.Add((I(head.Groups[1].Value), I(head.Groups[2].Value), raw.ToArray()));
            }
            pages.Add((Encoding.ASCII.GetString(content), images));
        }
        return used.Count == size - 1 ? "" : $"{size - 1 - used.Count} objects not reached from the page tree";
    }

    static void Explained(Action<bool, string> check, Report report)
    {
        var legend = ReportWindow.Legend();
        var analyzed = Analysis.Analyze(report.Session);
        string[] terms = [.. analyzed.Series.Where(s => s.Combined).Select(s => s.Name), "1% low FPS", "GPU-bound", "CPU-bound", "Eased", "Power-capped", "Thermal-limited"];
        bool named = terms.All(t => legend.Any(l => l.Text.StartsWith(t + ":", StringComparison.Ordinal))) && terms.Skip(5).All(t => analyzed.Summary.Any(p => p.Label == t)) &&
            legend.Single(l => l.Text.StartsWith('▼')).Color.ToArgb() == Color.FromArgb(240, 84, 84).ToArgb() && legend.Single(l => l.Text.StartsWith('▲')).Color.ToArgb() == Ui.Green.ToArgb() &&
            legend.Single(l => l.Text.Contains("diamond", StringComparison.Ordinal)).Color.ToArgb() == Ui.Gold.ToArgb();
        check(named, $"PDF explanations: every line of the combined chart and every share tile of a real analysis is explained ({string.Join(", ", terms)}); the dip, spike and event lines carry the chart's marker colours (red, green, gold)");
        var observed = ReportWindow.Observed(report);
        var rows = report.Session.Rows;
        string Time(int index)
        {
            long s = rows[index].Second - rows[0].Second;
            return $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}";
        }
        int Kind(string kind) => (kind switch { "dip" => Color.FromArgb(240, 84, 84), "spike" => Ui.Green, _ => Ui.Gold }).ToArgb();
        int n = report.Suggestions.Count;
        var expected = report.Markers.OrderBy(m => m.Index).Select(m => ($"{Time(m.Index)}   {m.Text}", Kind(m.Kind))).ToList();
        var cells = observed[3].Text.Split('\n').Select(row => row.Split('\t')).ToList();
        bool listed = observed.Count == 6 + n + report.Markers.Count && observed[0].Text == "What A.P.P. analyzed and observed" && observed[1].Text.StartsWith(report.Session.Program + "  •  ", StringComparison.Ordinal) &&
            observed[2].Text == "Measured" && cells.SelectMany(c => c).SequenceEqual(report.Summary.Select(p => $"{p.Label}: {p.Value}")) && cells.All(c => c.Length <= 3) && cells.SkipLast(1).All(c => c.Length == 3) &&
            observed[4].Text == "Suggestions" && observed.Skip(5).Take(n).Select(l => l.Text).SequenceEqual(report.Suggestions.Select(t => "•  " + t)) && observed[5 + n].Text == "Dips, spikes and events" &&
            observed.Skip(6 + n).Select(l => (l.Text, l.Color.ToArgb())).SequenceEqual(expected);
        check(listed, $"PDF last section for the sample: the session, the {report.Summary.Count} measured values in {cells.Count} rows of up to 3 columns, the {n} suggestions and the {expected.Count} dips, spikes and events in time order with their times and marker colours, first \"{expected.FirstOrDefault().Item1}\", last \"{expected.LastOrDefault().Item1}\"");
    }

    static void Export(Action<bool, string> check)
    {
        Bitmap Paint(int width, int height, Func<int, int, Color> color)
        {
            var bitmap = new Bitmap(width, height);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) bitmap.SetPixel(x, y, color(x, y));
            return bitmap;
        }
        byte[] Expected(int width, int height, Func<int, int, Color> color) => [.. Enumerable.Range(0, width * height).SelectMany(i =>
        {
            var c = color(i % width, i / width);
            return new[] { c.R, c.G, c.B };
        })];
        Color Five(int x, int y) => Color.FromArgb(x * 60, y * 120, 250 - x * 50);
        Color Two(int x, int y) => Color.FromArgb(255 * x, 255 * y, 7);
        using var five = Paint(5, 3, Five);
        using var two = Paint(2, 2, Two);
        using var one = Paint(1, 1, (_, _) => Color.FromArgb(1, 2, 3));
        List<List<(Bitmap Image, RectangleF Place)>> synthetic = [[(five, new RectangleF(10.5f, 20.25f, 100, 60)), (two, new RectangleF(0, 0, 842, 595))], [(one, new RectangleF(421, 297.5f, 0.125f, 1000))]];
        var culture = CultureInfo.CurrentCulture;
        byte[] pdf;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            pdf = Pdf.Build(synthetic, Color.FromArgb(10, 20, 30));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        string error = Parse(pdf, out var parsed);
        string fill = "q 0.039 0.078 0.118 rg 0 0 842 595 re f Q\n";
        check(error == "" && Encoding.Latin1.GetString(pdf).Contains("/Kids [3 0 R 7 0 R] /Count 2") && parsed.Count == 2 &&
            parsed[0].Content == fill + "q 100 0 0 60 10.5 514.75 cm /Im0 Do Q\nq 842 0 0 595 0 0 cm /Im1 Do Q\n" && parsed[1].Content == fill + "q 0.125 0 0 1000 421 -702.5 cm /Im0 Do Q\n" &&
            parsed[0].Images.Count == 2 && parsed[1].Images.Count == 1 && parsed[0].Images[0] is (5, 3, var fiveRgb) && fiveRgb.SequenceEqual(Expected(5, 3, Five)) &&
            parsed[0].Images[1] is (2, 2, var twoRgb) && twoRgb.SequenceEqual(Expected(2, 2, Two)) && parsed[1].Images[0] is (1, 1, var oneRgb) && oneRgb.SequenceEqual(new byte[] { 1, 2, 3 }),
            $"synthetic PDF built in de-DE, pages of 5x3 + 2x2 and 1x1 pixels: {(error == "" ? "reads back" : error)}; page contents \"{string.Join("\" and \"", parsed.Select(p => p.Content.Replace("\n", "\\n")))}\"; " +
            "the images' RGB bytes row by row from the top, as painted");

        var box = new RectangleF(24, 24, 794, 547);
        RectangleF[] fits = [Pdf.Fit(new Size(1000, 500), box), Pdf.Fit(new Size(500, 1000), box), Pdf.Fit(new Size(794, 547), box)];
        RectangleF[] wanted = [new(24, 24, 794, 397), new(284.25f, 24, 273.5f, 547), new(24, 24, 794, 547)];
        check(fits.Zip(wanted).All(p => Math.Abs(p.First.X - p.Second.X) < 0.01 && Math.Abs(p.First.Y - p.Second.Y) < 0.01 && Math.Abs(p.First.Width - p.Second.Width) < 0.01 && Math.Abs(p.First.Height - p.Second.Height) < 0.01),
            $"fitting an image into the 794x547 pt margins keeps its shape, centred across, at the top: 1000x500 -> {fits[0]}, 500x1000 -> {fits[1]}, 794x547 -> {fits[2]}");

        var today = new DateTime(2026, 12, 5, 23, 59, 59);
        var tiny = Tiny().Session;
        SessionRow Fps(double fps) => new(0, fps, null, 1, 4, 2, null, null);
        string plain = ReportWindow.ExportName(tiny, today);
        string mixed = ReportWindow.ExportName(tiny with { Program = "Bad:Name*?", Rows = [Fps(double.NaN), Fps(59.4), Fps(144.6), Fps(double.PositiveInfinity), Fps(double.NegativeInfinity), Fps(0.4)] }, today);
        string none = ReportWindow.ExportName(tiny with { Rows = [] }, today);
        string blind = ReportWindow.ExportName(tiny with { Rows = [Fps(double.NaN)] }, today);
        string persian;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fa-IR");
            persian = ReportWindow.ExportName(tiny, today);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        check(plain == "Tiny_20261121-120000_2026-11-21_60_60_-2026-12-05.pdf" && mixed == "Bad_Name___20261121-120000_2026-11-21_0_145_-2026-12-05.pdf" &&
            none == "Tiny_20261121-120000_2026-11-21_NA_NA_-2026-12-05.pdf" && blind == none && persian == plain,
            $"export names GAME_ID_DATE_MINFPS_MAXFPS_-TODAY: {plain}; a name with :*? and FPS NaN, 59.4, 144.6, ±infinity, 0.4 -> {mixed}; no rows or only NaN FPS -> {none}; in fa-IR (Persian calendar) the same Gregorian name: {persian}");
    }
}
