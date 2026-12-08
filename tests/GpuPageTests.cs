using System.Drawing.Imaging;
using System.Globalization;
using System.Reflection;
using AxiomPackagePriority;

static class GpuPageTests
{
    public static void Run(Action<bool, string> check)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            string[] limits = [GpuPage.Limited(0), GpuPage.Limited(ulong.MaxValue), GpuPage.Limited(GpuReasons.PowerCap | GpuReasons.SoftwareThermal | Nvml.Reliability), GpuPage.Limited(GpuReasons.Idle | 0x800)];
            check(limits.SequenceEqual(["nothing", "–", "power limit, software thermal, reliability", "idle, 0x801"]), "clock limit reasons in words (none, unreadable, three known bits, an unknown bit): " + string.Join(" | ", limits));
            VfPoint[] points = [new(450000, 180000, 0), new(845000, 2302000, 159000), new(900000, 2400000, 19000), new(1240000, 3180000, 0)];
            string[] curves = [GpuPage.Curve(points, ""), GpuPage.Curve([.. points.Select(p => p with { OffsetKHz = 0 })], ""), GpuPage.Curve([points[0] with { OffsetKHz = -45000 }], ""), GpuPage.Curve(null, "NvAPI could not be loaded")];
            check(curves.SequenceEqual(["4 points, 2 with an offset (+19 to +159 MHz)", "4 points, no offsets", "1 points, 1 with an offset (-45 to -45 MHz)", "NvAPI could not be loaded"]), "voltage curve line: " + string.Join(" | ", curves));
            var card = new GpuReading("Sample GPU", 2610, 11201, 3105, 11201, 287.2, 320, 150, 355, 320, 64, 97, 40, GpuReasons.PowerCap, 11264, 16376, 45, 0, 0, 0, -500, 1000, -1000, 1500);
            string lines = string.Join(" | ", GpuPage.Card(card, "", "500.00", curves[0]).Select(l => $"{l.Label}: {l.Value}"));
            check(lines == "Card: Sample GPU | Driver: 500.00 | Graphics clock: 2,610 MHz (max 3,105 MHz) | Memory clock: 11,201 MHz (max 11,201 MHz) | Load: 97% (memory controller 40%) | Video memory: 11,264 / 16,376 MB | " +
                "Power: 287 W of 320 W limit | Power limit range: 150 W – 355 W, default 320 W | Temperature: 64 °C | Fan: 45% | Performance state: P0 | Clock limited by: power limit | " +
                "Core clock offset: 0 MHz (range -500 to +1000) | Memory clock offset: 0 MHz (range -1000 to +1500) | Voltage curve: 4 points, 2 with an offset (+19 to +159 MHz)", "GPU page lines for a reading: " + lines);
            var blind = new GpuReading("Card", -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, ulong.MaxValue, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1);
            var unread = GpuPage.Card(blind, "", "", "").Where(l => l.Label is not ("Card" or "Driver" or "Voltage curve")).ToList();
            check(unread.Count == 12 && unread.All(l => l.Value.Contains('–') && !l.Value.Any(char.IsDigit)), "values NVML could not read show –, never -1: " + string.Join(" | ", unread.Select(l => $"{l.Label}: {l.Value}")));
            check(GpuPage.Card(null, "NVML not found", "", "").SequenceEqual([("Card", "NVML not found")]), "no reading at all: one line with the reason");
            var processes = new List<GpuProcess> { new(10, "game.exe", 96.4, 0, 0), new(11, "dwm.exe", 3.2, 0, 0), new(12, "chat.exe", 0, 0, 0) };
            Exception? error = null;
            var paint = typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    foreach (var (w, h) in new[] { (748, 386), (968, 780) })
                    {
                        using var page = new GpuPage { Size = new Size(w, h) };
                        page.SetData(card, "", "500.00", curves[0], processes, "On", "On (Windows default)");
                        using var picture = new Bitmap(w, h);
                        using (var g = Graphics.FromImage(picture))
                        {
                            g.Clear(page.BackColor);
                            paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
                        }
                        string file = Path.Combine(AppContext.BaseDirectory, $"gpu_page_{w}x{h}.png");
                        picture.Save(file, ImageFormat.Png);
                        check(!page.IsHandleCreated && File.Exists(file), $"GPU page {w}x{h} painted into a bitmap without a window: {file}");
                    }
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) check(false, "GPU page pictures stopped by " + error.GetBaseException());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }
}
