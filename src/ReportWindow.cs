using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

sealed class ReportWindow : Form
{
    static readonly Font ButtonFont = new("Segoe UI Semibold", 9.75f);
    static readonly Graphics Measure = Ui.Prepare(Graphics.FromImage(new Bitmap(1, 1)), 192);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(nint window, string app, string? id);

    readonly bool tuning;
    readonly Panel list;
    readonly TextBox advice;
    readonly Button perRun, live, reset, yes, no, export, close;
    readonly Button[] cycleButtons;
    readonly IReadOnlyList<string?> cycles;
    readonly List<(RectangleF Rect, Action Act)> targets = [];
    Report report;
    Chart combined;
    Chart[] singles;
    string? path;
    GpuMode mode;
    bool confirming;

    public event Action<GpuMode>? ModeChosen;
    public event Action? ResetRequested;

    public ReportWindow(Report report, bool tuningAllowed, string? path = null, IReadOnlyList<string?>? cycles = null)
    {
        (this.report, tuning, mode, this.path, this.cycles) = (report, tuningAllowed, report.Session.Mode, path, cycles ?? new string?[Learning.Cycles]);
        FormBorderStyle = FormBorderStyle.None;
        TabStop = false;
        DoubleBuffered = true;
        BackColor = Ui.Back;
        Text = "Session report";
        Icon = Ui.LogoIcon(32);
        StartPosition = FormStartPosition.CenterScreen;
        list = new Panel { AutoScroll = true, BackColor = Ui.Back };
        (combined, singles) = Charts(report);
        advice = new TextBox
        {
            Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, TabStop = false,
            BackColor = Ui.Panel, ForeColor = Color.FromArgb(225, 225, 230), Font = Ui.Font(14), Text = Advice(report),
        };
        perRun = MakeButton("Report per run", 136, () => Choose(GpuMode.ReportPerRun));
        live = MakeButton("Live adjustment", 136, () => Choose(GpuMode.Live));
        reset = MakeButton("Reset", 96, () => Confirm(true));
        yes = MakeButton("Yes, reset", 110, () =>
        {
            Confirm(false);
            ResetRequested?.Invoke();
        });
        no = MakeButton("Cancel", 96, () => Confirm(false));
        export = MakeButton("Export", 96, Export);
        close = MakeButton("Close", 96, Close);
        cycleButtons = [.. Enumerable.Range(0, Learning.Cycles).Select(k => MakeButton((k + 1).ToString(CultureInfo.InvariantCulture), 34, () => Open(k)))];
        perRun.Enabled = live.Enabled = tuning;
        yes.Visible = no.Visible = false;
        Restyle();
        foreach (Control dark in new Control[] { list, advice }) dark.HandleCreated += (_, _) => SetWindowTheme(dark.Handle, "DarkMode_Explorer", null);
        Controls.AddRange([combined, list, advice, perRun, live, reset, yes, no, export, close, .. cycleButtons]);
        var area = Screen.FromPoint(MousePosition).WorkingArea;
        MinimumSize = new Size(Math.Min(Px(900), area.Width), Math.Min(Px(600), area.Height));
        Size = new Size(Math.Min(Px(1280), area.Width), Math.Min(Px(900), area.Height));
        Place();
    }

    float Factor => DeviceDpi / 96f;

    int Px(int value) => (int)(value * Factor);

    Rectangle Device(RectangleF r) => Rectangle.Round(new RectangleF(r.X * Factor, r.Y * Factor, r.Width * Factor, r.Height * Factor));

    internal string? ShownFile => path;

    internal Report Current => report;

    (Chart Combined, Chart[] Singles) Charts(Report shown)
    {
        var range = new ChartRange(shown.Session.Rows);
        var each = shown.Series.Select(s => new Chart(shown, [s], range, "") { Dock = DockStyle.Top, Height = Px(202), Padding = new Padding(0, 0, 0, Px(12)) }).ToArray();
        for (int i = each.Length - 1; i >= 0; i--) list.Controls.Add(each[i]);
        return (new Chart(shown, shown.Series.Where(s => s.Combined).ToList(), range, "All lines"), each);
    }

    static string Advice(Report shown) => shown.Suggestions.Count == 0 ? "No suggestions for this session." : string.Join("\r\n\r\n", shown.Suggestions.Select(s => "•  " + s));

    void Display(Report shown, string? file)
    {
        var old = singles.Prepend(combined).ToArray();
        Controls.Remove(combined);
        list.Controls.Clear();
        (report, path) = (shown, file);
        (combined, singles) = Charts(shown);
        Controls.Add(combined);
        foreach (var chart in old) chart.Dispose();
        advice.Text = Advice(shown);
        Restyle();
        Place();
        Invalidate();
    }

    void Open(int k)
    {
        if (cycles.ElementAtOrDefault(k) is not string file || string.Equals(file, path, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            Display(Analysis.Analyze(SessionStore.Load(file)), file);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, Text);
        }
    }

    Button MakeButton(string text, int width, Action act)
    {
        var button = new Button
        {
            Text = text, Size = new Size(Px(width), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Back, ForeColor = Ui.Gold, Font = ButtonFont, Cursor = Cursors.Hand,
            FlatAppearance = { BorderColor = Ui.Gold, BorderSize = 1, MouseOverBackColor = Ui.Line, MouseDownBackColor = Ui.Line },
        };
        button.Click += (_, _) => act();
        button.Paint += (_, e) =>
        {
            if (button.Enabled) return;
            e.Graphics.Clear(Ui.Back);
            using (var pen = new Pen(Ui.Gray)) e.Graphics.DrawRectangle(pen, 0, 0, button.Width - 1, button.Height - 1);
            var flags = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl;
            var size = TextRenderer.MeasureText(e.Graphics, button.Text, button.Font, button.ClientSize, flags);
            TextRenderer.DrawText(e.Graphics, button.Text, button.Font, new Rectangle(new Point((button.Width - size.Width) / 2, (button.Height - size.Height) / 2), size), Ui.Gray, flags);
        };
        return button;
    }

    static void Primary(Button button, bool on)
    {
        button.BackColor = on ? Ui.Gold : Ui.Back;
        button.ForeColor = on ? Color.Black : Ui.Gold;
        button.FlatAppearance.MouseOverBackColor = button.FlatAppearance.MouseDownBackColor = on ? Ui.Gold : Ui.Line;
    }

    void Restyle()
    {
        Primary(perRun, mode == GpuMode.ReportPerRun);
        Primary(live, mode == GpuMode.Live);
        for (int k = 0; k < cycleButtons.Length; k++)
        {
            string? file = cycles.ElementAtOrDefault(k);
            cycleButtons[k].Enabled = file != null;
            Primary(cycleButtons[k], file != null && string.Equals(file, path, StringComparison.OrdinalIgnoreCase));
        }
    }

    void Choose(GpuMode chosen)
    {
        if (!tuning) return;
        mode = chosen;
        Restyle();
        ModeChosen?.Invoke(chosen);
    }

    void Confirm(bool on)
    {
        confirming = on;
        perRun.Visible = live.Visible = reset.Visible = !on;
        yes.Visible = no.Visible = on;
        Invalidate();
    }

    (RectangleF[] Tiles, RectangleF Combined, RectangleF List, RectangleF Advice, float Bar) Arrange()
    {
        float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor, bar = h - 110;
        int n = report.Summary.Count, columns = Math.Clamp((int)((w - 38) / 106), 1, Math.Max(1, n));
        float tile = (w - 48 - (columns - 1) * 10) / columns;
        var tiles = Enumerable.Range(0, n).Select(i => new RectangleF(24 + i % columns * (tile + 10), 124 + i / columns * 66, tile, 56)).ToArray();
        float top = n == 0 ? 124 : tiles[^1].Bottom + 14, side = Math.Clamp(w * 0.26f, 250, 380), height = Math.Max(150, (bar - 26 - top) * 0.45f);
        var chart = new RectangleF(24, top, w - 62 - side, height);
        var below = new RectangleF(24, top + height + 12, chart.Width, Math.Max(0, bar - 26 - top - height));
        return (tiles, chart, below, new RectangleF(chart.Right + 14, top, side, below.Bottom - top), bar);
    }

    void Place()
    {
        var a = Arrange();
        list.Bounds = Device(a.List);
        var chart = Device(a.Combined);
        combined.Bounds = chart with { Width = chart.Width - (singles.Length * Px(202) > list.Height ? SystemInformation.VerticalScrollBarWidth : 0) };
        advice.Bounds = Device(new RectangleF(a.Advice.X + 16, a.Advice.Y + 56, a.Advice.Width - 24, a.Advice.Height - 66));
        int row = (int)((a.Bar + 14) * Factor), y = (int)((a.Bar + 62) * Factor);
        for (int k = 0; k < cycleButtons.Length; k++) cycleButtons[k].Location = new Point(Px(84 + 40 * k), row);
        export.Location = new Point(ClientSize.Width - Px(24) - export.Width, row);
        perRun.Location = yes.Location = new Point(Px(24), y);
        live.Location = new Point(perRun.Right + Px(8), y);
        reset.Location = new Point(live.Right + Px(8), y);
        no.Location = new Point(yes.Right + Px(8), y);
        close.Location = new Point(ClientSize.Width - Px(24) - close.Width, y);
    }

    public static string ExportName(Session s, DateTime today)
    {
        var fps = s.Rows.Select(r => r.Fps).Where(double.IsFinite).ToList();
        string min = fps.Count == 0 ? "NA" : fps.Min().ToString("0", CultureInfo.InvariantCulture), max = fps.Count == 0 ? "NA" : fps.Max().ToString("0", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{SessionStore.Safe(s.Program)}_{s.Start:yyyyMMdd-HHmmss}_{s.Start:yyyy-MM-dd}_{min}_{max}_-{today:yyyy-MM-dd}.pdf");
    }

    internal List<List<(Bitmap Image, RectangleF Place)>> Pages()
    {
        var a = Arrange();
        var margin = new RectangleF(24, 24, Pdf.Width - 48, Pdf.Height - 48);
        using var whole = new Bitmap(ClientSize.Width, ClientSize.Height);
        DrawToBitmap(whole, new Rectangle(Point.Empty, ClientSize));
        var top = whole.Clone(Rectangle.FromLTRB(0, Px(49), whole.Width, (int)(a.Bar * Factor)), PixelFormat.Format24bppRgb);
        var pages = new List<List<(Bitmap Image, RectangleF Place)>> { new() { (top, Pdf.Fit(top.Size, margin)) } };
        float y = pages[0][0].Place.Bottom + 12;
        void Add(Bitmap image, float gap, bool fresh)
        {
            float height = margin.Width * image.Height / image.Width;
            if (fresh || y + height > margin.Bottom)
            {
                pages.Add([]);
                y = margin.Y;
            }
            pages[^1].Add((image, new RectangleF(margin.X, y, margin.Width, height)));
            y += height + gap;
        }
        foreach (var line in Legend()) Add(Paragraph(line), 0, false);
        y += 12;
        foreach (var chart in singles)
        {
            if (chart.Width <= 0 || chart.Height - chart.Padding.Bottom <= 0) continue;
            var image = new Bitmap(chart.Width, chart.Height - chart.Padding.Bottom);
            chart.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
            Add(image, 12, false);
        }
        var observed = Observed(report);
        for (int i = 0; i < observed.Count; i++) Add(Paragraph(observed[i]), 0, i == 0);
        return pages;
    }

    internal static List<(string Text, float Size, Color Color, bool Bold)> Legend() =>
    [
        ("How to read this report", 13, Ui.Gold, true),
        ("FPS: the frames the game presented in each second.", 10, Ui.Text, false),
        ("GPU struggle: the GPU's load, in %.", 10, Ui.Text, false),
        ("CPU struggle: how busy the game kept the threads of its live cores (the cores A.P.P. gave it), in %.", 10, Ui.Text, false),
        ("Ease: 100% minus the higher of GPU struggle and CPU struggle, the room left on both.", 10, Ui.Text, false),
        ("RAM pressure: the share of the RAM in use, in %.", 10, Ui.Text, false),
        ("▼ Red marker, FPS dip: FPS at or below 80% of the median FPS of the 30 seconds before; seconds in a row count as one dip.", 10, Chart.Look("dip"), false),
        ("▲ Green marker, FPS spike: FPS at or above 120% of that median.", 10, Chart.Look("spike"), false),
        ("Gold diamond marker, event: a message from A.P.P.'s GPU tuning, such as the GPU profile it set or a power limit step.", 10, Chart.Look("event"), false),
        ("The end of this report lists every dip, spike and event with its time.", 10, Ui.Text, false),
        ("1% low FPS: the average FPS of the slowest 1% of the seconds.", 10, Ui.Text, false),
        ("GPU-bound: the share of the seconds in which the GPU was at 95% load or more, or the power limit, heat or a hardware slowdown held its clock back.", 10, Ui.Text, false),
        ("CPU-bound: the share of the seconds in which CPU struggle was 80% or more while the GPU load stayed under 85%.", 10, Ui.Text, false),
        ("Eased: the share of the seconds in which GPU struggle and CPU struggle both stayed under 60%.", 10, Ui.Text, false),
        ("Power-capped: the share of the seconds in which the power limit held the GPU's clock back.", 10, Ui.Text, false),
        ("Thermal-limited: the share of the seconds in which heat held the GPU's clock back.", 10, Ui.Text, false),
    ];

    internal static List<(string Text, float Size, Color Color, bool Bold)> Observed(Report shown)
    {
        var s = shown.Session;
        bool hours = s.Rows.Count > 0 && s.Rows[^1].Second - s.Rows[0].Second >= 3600;
        var lines = new List<(string Text, float Size, Color Color, bool Bold)>
        {
            ("What A.P.P. analyzed and observed", 15, Ui.Gold, true),
            ($"{s.Program}  •  {Details(s)}", 10, Ui.Muted, false),
            ("Measured", 12, Ui.Gold, true),
            (string.Join("\n", shown.Summary.Select(p => $"{p.Label}: {p.Value}").Chunk(3).Select(row => string.Join("\t", row))), 10, Ui.Text, false),
            ("Suggestions", 12, Ui.Gold, true),
        };
        if (shown.Suggestions.Count == 0) lines.Add(("No suggestions for this session.", 10, Ui.Text, false));
        foreach (string text in shown.Suggestions) lines.Add(("•  " + text, 10, Ui.Text, false));
        lines.Add(("Dips, spikes and events", 12, Ui.Gold, true));
        if (shown.Markers.Count == 0) lines.Add(("None were marked.", 10, Ui.Text, false));
        foreach (var m in shown.Markers.OrderBy(m => m.Index)) lines.Add(($"{Chart.Clock(s.Rows[m.Index].Second - s.Rows[0].Second, hours, true)}   {m.Text}", 10, Chart.Look(m.Kind), false));
        return lines;
    }

    static Bitmap Paragraph((string Text, float Size, Color Color, bool Bold) line)
    {
        const float width = Pdf.Width - 48;
        var font = Ui.Font(line.Size, line.Bold);
        using var format = new StringFormat(StringFormat.GenericTypographic);
        format.SetTabStops(0, [width / 3, width / 3]);
        float top = line.Bold ? line.Size * 0.8f : 0, height = top + Measure.MeasureString(line.Text, font, new SizeF(width, 10_000), format).Height + line.Size * 0.3f;
        var image = new Bitmap((int)(width * 2), (int)Math.Ceiling(height * 2), PixelFormat.Format24bppRgb);
        using var g = Ui.Prepare(Graphics.FromImage(image), 192);
        g.Clear(Ui.Back);
        using var brush = new SolidBrush(line.Color);
        g.DrawString(line.Text, font, brush, new RectangleF(0, top, width, height), format);
        return image;
    }

    void Export()
    {
        using var dialog = new SaveFileDialog { Title = "Export the session report as a PDF", Filter = "PDF document (*.pdf)|*.pdf", FileName = ExportName(report.Session, DateTime.Now), DefaultExt = "pdf", AddExtension = true, OverwritePrompt = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var pages = Pages();
        try
        {
            File.WriteAllBytes(dialog.FileName, Pdf.Build(pages, Ui.Back));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "The PDF was not saved: " + e.Message, Text);
        }
        finally
        {
            foreach (var (image, _) in pages.SelectMany(p => p)) image.Dispose();
        }
    }

    static string Details(Session s)
    {
        var d = s.End - s.Start;
        string length = d.TotalHours >= 1 ? $"{(int)d.TotalHours} h {d.Minutes:00} min" : $"{d.Minutes} min {d.Seconds:00} s";
        string mode = s.Mode switch { GpuMode.ReportPerRun => "Report per run", GpuMode.Live => "Live adjustment", _ => "Analysis" };
        return $"{s.Start:dddd d MMMM yyyy}  •  {s.Start:HH:mm} – {s.End:HH:mm}  •  {length}  •  Cycle {s.Cycle} / {Learning.Cycles}  •  CPU start {Learning.Starts.ElementAtOrDefault(s.CpuStart) ?? s.CpuStart.ToString()}  •  GPU candidate {GpuTuner.Names.ElementAtOrDefault(s.GpuCandidate) ?? s.GpuCandidate.ToString()}  •  Mode: {mode}";
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Place();
        Invalidate();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84)
        {
            long lp = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(lp & 0xFFFF), (short)((lp >> 16) & 0xFFFF)));
            int edge = (int)(8 * Factor);
            bool l = p.X < edge, r = p.X >= ClientSize.Width - edge, t = p.Y < edge, b = p.Y >= ClientSize.Height - edge;
            int hit = t && l ? 13 : t && r ? 14 : b && l ? 16 : b && r ? 17 : l ? 10 : r ? 11 : t ? 12 : b ? 15 : 1;
            var logical = new PointF(p.X / Factor, p.Y / Factor);
            if (hit == 1 && logical.Y < 48 && !targets.Any(target => target.Rect.Contains(logical))) hit = 2;
            m.Result = hit;
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = new PointF(e.X / Factor, e.Y / Factor);
        foreach (var (rect, act) in targets.ToList())
            if (rect.Contains(p))
            {
                act();
                return;
            }
    }

    void Caption(Graphics g, RectangleF r, char glyph, Action act)
    {
        Ui.Glyph(g, glyph, r.X + (r.Width - 12 * 1.2f) / 2, r.Y + (r.Height - 12 * 1.3f) / 2, 12, Ui.Muted);
        targets.Add((r, act));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor;
        var a = Arrange();
        var s = report.Session;
        targets.Clear();
        using (var side = new SolidBrush(Ui.Side)) g.FillRectangle(side, 0, 0, w, 48);
        Ui.Logo(g, 16, 11, 26);
        Ui.Write(g, "Session report", 52, 13, 17, Ui.Text, true);
        Caption(g, new RectangleF(w - 92, 0, 46, 48), Ui.Minimize, () => WindowState = FormWindowState.Minimized);
        Caption(g, new RectangleF(w - 46, 0, 46, 48), Ui.Close, Close);
        using var line = new Pen(Ui.Line);
        g.DrawLine(line, 0, 48, w, 48);
        Ui.Glyph(g, Ui.Game, 22, 64, 26, Ui.Gold);
        Ui.Fit(g, s.Program, new RectangleF(62, 56, w - 86, 34), 24, Ui.Text, true);
        Ui.Fit(g, Details(s), new RectangleF(62, 88, w - 86, 24), 14, Ui.Muted);
        for (int i = 0; i < a.Tiles.Length; i++)
        {
            var r = a.Tiles[i];
            Ui.Box(g, r, Ui.Panel, Ui.Line, 10);
            Ui.Fit(g, report.Summary[i].Label, new RectangleF(r.X + 12, r.Y + 5, r.Width - 24, 20), 13, Ui.Muted);
            Ui.Fit(g, report.Summary[i].Value, new RectangleF(r.X + 12, r.Y + 24, r.Width - 24, 28), 20, Ui.Text, true);
        }
        Ui.Box(g, a.Advice, Ui.Panel, Ui.Line, 10);
        Ui.Glyph(g, Ui.Bolt, a.Advice.X + 16, a.Advice.Y + 14, 18, Ui.Gold);
        Ui.Write(g, "Suggestions", a.Advice.X + 44, a.Advice.Y + 12, 16, Ui.Gold, true);
        g.DrawLine(line, a.Advice.X, a.Advice.Y + 44, a.Advice.Right, a.Advice.Y + 44);
        g.DrawLine(line, 0, a.Bar, w, a.Bar);
        Ui.Write(g, "Cycle", 24, a.Bar + 21, 14, Ui.Muted);
        string note = confirming ? $"Reset for {s.Program}: are you sure?" : tuning ? "" : "MSI Afterburner keeps control of the GPU: A.P.P. only makes reports.";
        float from = (confirming ? no.Right : reset.Right) / Factor + 16, room = close.Left / Factor - 16 - from;
        if (note.Length > 0) Ui.Fit(g, note, new RectangleF(from, a.Bar + 62, room, 34), 14, confirming ? Ui.Gold : Ui.Muted);
        using var pen = new Pen(Color.FromArgb(150, Ui.Gold));
        using var border = Ui.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 8);
        g.DrawPath(pen, border);
    }
}
