using System.Drawing.Drawing2D;

namespace AxiomPackagePriority;

sealed class ChartRange
{
    public const double Least = 30;

    public ChartRange(IReadOnlyList<SessionRow> rows)
    {
        Seconds = rows.Select(r => (double)(r.Second - rows[0].Second)).ToArray();
        Total = Math.Max(1, Seconds.Length == 0 ? 0 : Seconds[^1]);
        End = Total;
    }

    public double[] Seconds { get; }
    public double Total { get; }
    public double Start { get; private set; }
    public double End { get; private set; }
    public event Action? Changed;

    public void Set(double start, double end)
    {
        double width = Math.Clamp(end - start, Math.Min(Least, Total), Total);
        start = Math.Clamp(start, 0, Total - width);
        if (start == Start && start + width == End) return;
        (Start, End) = (start, start + width);
        Changed?.Invoke();
    }

    public void Zoom(double at, double factor)
    {
        double width = Math.Clamp((End - Start) * factor, Math.Min(Least, Total), Total), share = (at - Start) / (End - Start);
        Set(at - share * width, at - share * width + width);
    }

    public void Pan(double seconds) => Set(Start + seconds, End + seconds);

    public void Reset() => Set(0, Total);

    public int Nearest(double second)
    {
        if (Seconds.Length == 0) return -1;
        int i = Array.BinarySearch(Seconds, second);
        if (i >= 0) return i;
        i = ~i;
        return i == 0 ? 0 : i == Seconds.Length || second - Seconds[i - 1] <= Seconds[i] - second ? i - 1 : i;
    }
}

sealed class Chart : Control
{
    const float LeftSpace = 60, RightSpace = 60, TopSpace = 58, BottomSpace = 30, Snap = 6;
    static readonly Color DipColor = Color.FromArgb(240, 84, 84);
    static readonly double[] Steps = [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200];
    static readonly StringFormat Far = new() { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
    static readonly StringFormat Near = new() { LineAlignment = StringAlignment.Center };

    sealed record Scene(RectangleF Box, double Start, double End, RectangleF Plot, (double Min, double Max) Left, (double Min, double Max) Right,
        (float Y, string Text)[] LeftTicks, (float Y, string Text)[] RightTicks, (float X, string Text)[] Ticks, PointF[][][] Parts, (Marker Marker, float X)[] Marks);

    readonly Report report;
    readonly string title, leftUnit, rightUnit;
    readonly Series[] lines;
    readonly bool[] right;
    readonly (double Lo, double Hi) leftData, rightData;
    Scene? scene;
    Tip? tip;
    PointF mouse = new(-1, -1);
    float drag = float.NaN;

    public Chart(Report report, IReadOnlyList<Series> lines, ChartRange range, string title)
    {
        (this.report, this.title, Range) = (report, title, range);
        this.lines = [.. lines];
        leftUnit = this.lines.Length > 0 ? this.lines[0].Unit : "";
        right = this.lines.Select(s => s.Unit != leftUnit).ToArray();
        rightUnit = string.Join(" / ", this.lines.Where(s => s.Unit != leftUnit).Select(s => s.Unit).Distinct());
        leftData = Extent(this.lines.Where(s => s.Unit == leftUnit));
        rightData = Extent(this.lines.Where(s => s.Unit != leftUnit));
        DoubleBuffered = true;
        ResizeRedraw = true;
        TabStop = false;
        BackColor = Ui.Back;
        range.Changed += Moved;
    }

    public ChartRange Range { get; }
    public IReadOnlyList<Series> Lines => lines;
    public int Hovered { get; private set; } = -1;

    float Factor => DeviceDpi / 96f;

    RectangleF Box => new(Padding.Left / Factor, Padding.Top / Factor, (ClientSize.Width - Padding.Horizontal) / Factor, (ClientSize.Height - Padding.Vertical) / Factor);

    public RectangleF Plot
    {
        get
        {
            var box = Box;
            return new RectangleF(box.X + LeftSpace, box.Y + TopSpace, Math.Max(1, box.Width - LeftSpace - RightSpace), Math.Max(1, box.Height - TopSpace - BottomSpace));
        }
    }

    public float X(double second)
    {
        var plot = Plot;
        return plot.X + (float)((second - Range.Start) / (Range.End - Range.Start) * plot.Width);
    }

    public int RowAt(float x)
    {
        var plot = Plot;
        int row = Range.Nearest(Range.Start + Math.Clamp((x - plot.X) / plot.Width, 0, 1) * (Range.End - Range.Start));
        var near = Current.Marks.Where(m => Math.Abs(m.X - x) <= Snap).OrderBy(m => Math.Abs(m.X - x)).FirstOrDefault();
        return near.Marker?.Index ?? row;
    }

    public IReadOnlyList<PointF[]> Segments(int line) => Current.Parts[line];

    public IReadOnlyList<(Marker Marker, float X)> Marks => Current.Marks;

    public IReadOnlyList<(string Name, string Value, Color Color)> TipLines(int row)
    {
        var list = new List<(string Name, string Value, Color Color)> { (Clock(Range.Seconds[row], Range.Total >= 3600, true), "", Ui.Gold) };
        list.AddRange(report.Series.Select(s => (s.Name, Format(Value(s, row), s.Unit), s.Color)));
        list.AddRange(report.Markers.Where(m => m.Index == row).Select(m => ($"{Symbol(m.Kind)} {m.Text}", "", Look(m.Kind))));
        return list;
    }

    static double Value(Series s, int row) => row < s.Values.Length ? s.Values[row] : double.NaN;

    static string Format(double value, string unit) => !double.IsFinite(value) ? "–" : value.ToString(Math.Abs(value) >= 1000 ? "0" : "0.#") + (unit.Length > 0 ? " " + unit : "");

    internal static string Clock(double seconds, bool hours, bool exact)
    {
        long s = (long)Math.Round(seconds);
        return hours ? exact ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 3600}:{s / 60 % 60:00}" : $"{s / 60:00}:{s % 60:00}";
    }

    static char Symbol(string kind) => kind.ToLowerInvariant() switch { "dip" => '▼', "spike" => '▲', _ => '◆' };

    internal static Color Look(string kind) => kind.ToLowerInvariant() switch { "dip" => DipColor, "spike" => Ui.Green, _ => Ui.Gold };

    (double Lo, double Hi) Extent(IEnumerable<Series> series)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var s in series)
            foreach (double v in s.Values.Take(Range.Seconds.Length))
                if (double.IsFinite(v)) (lo, hi) = (Math.Min(lo, v), Math.Max(hi, v));
        return (lo, hi);
    }

    static ((double Min, double Max) Scale, (float Y, string Text)[] Ticks) Axis((double Lo, double Hi) data, string unit, int count, RectangleF plot)
    {
        var (lo, hi) = data.Lo <= data.Hi ? data : (0, 1);
        if (unit == "%" && lo >= 0 && hi <= 100) (lo, hi) = (0, 100);
        bool positive = lo >= 0;
        if (hi - lo < 1e-9) (lo, hi) = (lo - Math.Max(1, Math.Abs(lo) * 0.1), hi + Math.Max(1, Math.Abs(hi) * 0.1));
        double raw = (hi - lo) / count, magnitude = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / magnitude;
        double step = magnitude * (f <= 1 ? 1 : f <= 2 ? 2 : f <= 2.5 ? 2.5 : f <= 5 ? 5 : 10);
        double min = Math.Floor(lo / step) * step, max = Math.Ceiling(hi / step) * step;
        if (positive) min = Math.Max(0, min);
        var ticks = new List<(float Y, string Text)>();
        for (int k = 0; min + k * step <= max + step * 1e-6; k++)
            ticks.Add((Y(min + k * step, (min, max), plot), (min + k * step).ToString(step % 1 == 0 ? "0" : "0.##")));
        return ((min, max), [.. ticks]);
    }

    static float Y(double value, (double Min, double Max) scale, RectangleF plot) => plot.Bottom - (float)((value - scale.Min) / (scale.Max - scale.Min) * plot.Height);

    int First(double second)
    {
        int i = Array.BinarySearch(Range.Seconds, second);
        return i >= 0 ? i : ~i;
    }

    Scene Current
    {
        get
        {
            var box = Box;
            if (scene is { } cached && cached.Box == box && cached.Start == Range.Start && cached.End == Range.End) return cached;
            var plot = Plot;
            int count = Math.Max(2, (int)(plot.Height / 25));
            var (left, leftTicks) = Axis(leftData, leftUnit, count, plot);
            var (rightScale, rightTicks) = Axis(rightData, rightUnit, count, plot);
            double[] t = Range.Seconds;
            int from = Math.Max(0, First(Range.Start) - 1), to = Math.Min(t.Length - 1, First(Range.End) + 1);
            var parts = new PointF[lines.Length][][];
            for (int i = 0; i < lines.Length; i++)
            {
                var scale = right[i] ? rightScale : left;
                var all = new List<PointF[]>();
                var part = new List<PointF>();
                for (int k = from; k <= to; k++)
                {
                    double v = Value(lines[i], k);
                    if (double.IsFinite(v)) part.Add(new PointF(X(t[k]), Y(v, scale, plot)));
                    else if (part.Count > 0)
                    {
                        all.Add([.. part]);
                        part.Clear();
                    }
                }
                if (part.Count > 0) all.Add([.. part]);
                parts[i] = [.. all];
            }
            var marks = report.Markers.Where(m => m.Index >= 0 && m.Index < t.Length && t[m.Index] >= Range.Start && t[m.Index] <= Range.End).Select(m => (m, X(t[m.Index]))).ToArray();
            double width = Range.End - Range.Start, step = Steps.FirstOrDefault(s => width / s <= plot.Width / 90, Steps[^1]);
            var ticks = new List<(float X, string Text)>();
            for (double v = Math.Ceiling(Range.Start / step) * step; v <= Range.End; v += step) ticks.Add((X(v), Clock(v, Range.Total >= 3600, step % 60 != 0)));
            return scene = new Scene(box, Range.Start, Range.End, plot, left, rightScale, leftTicks, rightTicks, [.. ticks], parts, marks);
        }
    }

    void Moved()
    {
        if (Hovered >= 0) Hover();
        Invalidate();
    }

    void Hover()
    {
        int row = Plot.Contains(mouse) ? RowAt(mouse.X) : -1;
        if (row != Hovered)
        {
            Hovered = row;
            Invalidate();
        }
        var host = FindForm();
        if (row < 0 || host == null)
        {
            if (tip != null) tip.Visible = false;
            return;
        }
        if (tip == null || tip.IsDisposed) tip = new Tip();
        if (tip.Parent != host) host.Controls.Add(tip);
        tip.Place(TipLines(row), host.PointToClient(PointToScreen(new Point((int)(mouse.X * Factor), (int)(mouse.Y * Factor)))), host.ClientSize);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        mouse = new PointF(e.X / Factor, e.Y / Factor);
        if (!float.IsNaN(drag))
        {
            float moved = e.X - drag;
            drag = e.X;
            Range.Pan(-moved / Factor / Plot.Width * (Range.End - Range.Start));
        }
        Hover();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        mouse = new PointF(-1, -1);
        Hover();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left && Plot.Contains(new PointF(e.X / Factor, e.Y / Factor))) drag = e.X;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        drag = float.NaN;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        drag = float.NaN;
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && Plot.Contains(new PointF(e.X / Factor, e.Y / Factor))) Range.Reset();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        var plot = Plot;
        var p = new PointF(e.X / Factor, e.Y / Factor);
        if (!plot.Contains(p)) return;
        Range.Zoom(Range.Start + (p.X - plot.X) / plot.Width * (Range.End - Range.Start), Math.Pow(0.8, e.Delta / 120.0));
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        var s = Current;
        var box = s.Box;
        var plot = s.Plot;
        Ui.Box(g, new RectangleF(box.X + 0.5f, box.Y + 0.5f, box.Width - 1, box.Height - 1), Ui.Panel, Ui.Line, 10);
        float x = box.X + 16;
        if (title.Length > 0)
        {
            Ui.Write(g, title, x, box.Y + 9, 15, Ui.Gold, true);
            x += g.MeasureString(title, Ui.Font(15, true)).Width + 14;
        }
        foreach (var line in lines)
        {
            using (var swatch = new SolidBrush(line.Color)) g.FillRectangle(swatch, x, box.Y + 18, 14, 3);
            Ui.Write(g, line.Name, x + 18, box.Y + 10, 13, Ui.Text);
            x += 32 + g.MeasureString(line.Name, Ui.Font(13)).Width;
        }
        using var muted = new SolidBrush(Ui.Muted);
        using (var grid = new Pen(Ui.Line))
            foreach (var (y, text) in s.LeftTicks)
            {
                g.DrawLine(grid, plot.X, y, plot.Right, y);
                g.DrawString(text, Ui.Font(12), muted, plot.X - 8, y, Far);
            }
        g.DrawString(leftUnit, Ui.Font(12, true), muted, plot.X - 8, plot.Y - 12, Far);
        if (right.Contains(true))
        {
            using var mark = new Pen(Ui.Line);
            foreach (var (y, text) in s.RightTicks)
            {
                g.DrawLine(mark, plot.Right, y, plot.Right + 4, y);
                g.DrawString(text, Ui.Font(12), muted, plot.Right + 8, y, Near);
            }
            g.DrawString(rightUnit, Ui.Font(12, true), muted, plot.Right + 8, plot.Y - 12, Near);
        }
        using (var grid = new Pen(Color.FromArgb(120, Ui.Line)))
            foreach (var (tx, text) in s.Ticks)
            {
                g.DrawLine(grid, tx, plot.Y, tx, plot.Bottom);
                Ui.Center(g, text, tx, plot.Bottom + 14, 12, Ui.Muted);
            }
        var saved = g.Save();
        g.SetClip(new RectangleF(plot.X, plot.Y - 2, plot.Width, plot.Height + 4));
        for (int i = 0; i < lines.Length; i++)
        {
            using var pen = new Pen(lines[i].Color, 1.5f) { LineJoin = LineJoin.Round };
            using var dot = new SolidBrush(lines[i].Color);
            foreach (var part in s.Parts[i])
                if (part.Length > 1) g.DrawLines(pen, part);
                else g.FillEllipse(dot, part[0].X - 1.5f, part[0].Y - 1.5f, 3, 3);
        }
        g.Restore(saved);
        foreach (var (marker, mx) in s.Marks)
        {
            var color = Look(marker.Kind);
            using var dash = new Pen(Color.FromArgb(90, color)) { DashStyle = DashStyle.Dot };
            g.DrawLine(dash, mx, plot.Y, mx, plot.Bottom);
            using var fill = new SolidBrush(color);
            float my = plot.Y - 9;
            PointF[] shape = Symbol(marker.Kind) switch
            {
                '▼' => [new(mx - 5, my - 4), new(mx + 5, my - 4), new(mx, my + 4)],
                '▲' => [new(mx - 5, my + 4), new(mx + 5, my + 4), new(mx, my - 4)],
                _ => [new(mx, my - 5), new(mx + 5, my), new(mx, my + 5), new(mx - 5, my)],
            };
            g.FillPolygon(fill, shape);
        }
        if (Hovered < 0) return;
        float hx = X(Range.Seconds[Hovered]);
        using (var cross = new Pen(Color.FromArgb(200, Ui.Muted))) g.DrawLine(cross, hx, plot.Y, hx, plot.Bottom);
        using var ring = new Pen(Ui.Panel, 1.5f);
        for (int i = 0; i < lines.Length; i++)
        {
            double v = Value(lines[i], Hovered);
            if (!double.IsFinite(v)) continue;
            float hy = Y(v, right[i] ? s.Right : s.Left, plot);
            using var fill = new SolidBrush(lines[i].Color);
            g.FillEllipse(fill, hx - 4, hy - 4, 8, 8);
            g.DrawEllipse(ring, hx - 4, hy - 4, 8, 8);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Range.Changed -= Moved;
            tip?.Dispose();
        }
        base.Dispose(disposing);
    }

    public sealed class Tip : Control
    {
        static readonly Graphics Measure = Ui.Prepare(Graphics.FromImage(new Bitmap(1, 1)), 96);
        static readonly StringFormat Flush = new() { Alignment = StringAlignment.Far };

        public Tip()
        {
            DoubleBuffered = true;
            TabStop = false;
            Visible = false;
            BackColor = Color.FromArgb(28, 28, 33);
        }

        public IReadOnlyList<(string Name, string Value, Color Color)> Lines { get; private set; } = [];

        float Factor => DeviceDpi / 96f;

        public void Place(IReadOnlyList<(string Name, string Value, Color Color)> lines, Point at, Size host)
        {
            if (!lines.SequenceEqual(Lines))
            {
                Lines = lines;
                Invalidate();
            }
            float names = 0, values = 0, notes = Measure.MeasureString(lines[0].Name, Ui.Font(14, true)).Width;
            foreach (var (name, value, _) in lines.Skip(1))
                if (value.Length == 0) notes = Math.Max(notes, Measure.MeasureString(name, Ui.Font(13, true)).Width);
                else (names, values) = (Math.Max(names, Measure.MeasureString(name, Ui.Font(13)).Width), Math.Max(values, Measure.MeasureString(value, Ui.Font(13, true)).Width));
            var size = new Size((int)Math.Ceiling(Math.Max(notes + 20, names + values + 50) * Factor), (int)Math.Ceiling((36 + (lines.Count - 1) * 18) * Factor));
            int gap = (int)(18 * Factor), edge = (int)(8 * Factor);
            int x = at.X + gap + size.Width <= host.Width - edge ? at.X + gap : Math.Max(edge, at.X - gap - size.Width);
            int y = Math.Max(edge, Math.Min(at.Y + gap, host.Height - edge - size.Height));
            Bounds = new Rectangle(x, y, size.Width, size.Height);
            Visible = true;
            BringToFront();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84)
            {
                m.Result = -1;
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Ui.Prepare(e.Graphics, DeviceDpi);
            float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor;
            using (var pen = new Pen(Ui.Line)) g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
            Ui.Write(g, Lines[0].Name, 10, 6, 14, Ui.Gold, true);
            using var text = new SolidBrush(Ui.Text);
            for (int i = 1; i < Lines.Count; i++)
            {
                var (name, value, color) = Lines[i];
                float y = 30 + (i - 1) * 18;
                if (value.Length == 0)
                {
                    Ui.Write(g, name, 10, y, 13, color, true);
                    continue;
                }
                using (var swatch = new SolidBrush(color)) g.FillRectangle(swatch, 10, y + 5, 8, 8);
                Ui.Write(g, name, 24, y, 13, Ui.Muted);
                g.DrawString(value, Ui.Font(13, true), text, w - 10, y, Flush);
            }
        }
    }
}
