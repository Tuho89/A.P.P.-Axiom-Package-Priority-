namespace AxiomPackagePriority;

sealed class MemoryPage : Control
{
    static readonly float[] Shares = [0.26f, 0.14f, 0.12f, 0.12f, 0.12f, 0.12f, 0.12f];

    MemoryReading? memory;
    List<ProcessMemory> rows = [];

    public MemoryPage()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Ui.Back;
    }

    public static List<ProcessMemory> Largest(IReadOnlyList<ProcessMemory> processes) => processes.OrderByDescending(p => p.WorkingSetMB).Take(12).ToList();

    public void SetData(MemoryReading memory, IReadOnlyList<ProcessMemory> processes)
    {
        this.memory = memory;
        rows = Largest(processes);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (memory is not MemoryReading m) return;
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float w = ClientSize.Width * 96f / DeviceDpi, h = ClientSize.Height * 96f / DeviceDpi;
        bool compact = w < 780 || h < 470;
        float gap = compact ? 8 : 14, top = compact ? 84 : 160, side = compact ? Math.Max(190, w * 0.36f) : Math.Clamp(w * 0.3f, 270, 360);
        Overview(g, new RectangleF(1, 1, w - side - gap - 2, top), m, compact);
        Paging(g, new RectangleF(w - side - 1, 1, side, top), m, compact);
        Table(g, new RectangleF(1, top + gap + 1, w - 2, h - top - gap - 2), compact);
    }

    internal static RectangleF Panel(Graphics g, RectangleF r, char glyph, string title, bool compact)
    {
        Ui.Box(g, r, Ui.Panel, Ui.Line, compact ? 8 : 10);
        if (title.Length == 0) return new RectangleF(r.X + 10, r.Y + 6, r.Width - 20, r.Height - 12);
        if (compact)
        {
            Ui.Write(g, title, r.X + 9, r.Y + 5, 12, Ui.Gold, true);
            return new RectangleF(r.X + 10, r.Y + 26, r.Width - 20, r.Height - 32);
        }
        Ui.Glyph(g, glyph, r.X + 16, r.Y + 14, 20, Ui.Gold);
        Ui.Write(g, title, r.X + 50, r.Y + 13, 17, Ui.Gold, true);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, r.X, r.Y + 46, r.Right, r.Y + 46);
        return new RectangleF(r.X + 18, r.Y + 58, r.Width - 36, r.Height - 68);
    }

    static void Overview(Graphics g, RectangleF r, MemoryReading m, bool compact)
    {
        var inner = Panel(g, r, Ui.Chart, "Memory", compact);
        Aligned(g, $"{m.TotalMB:N0} MB total", inner.Right, compact ? r.Y + 5 : r.Y + 15, compact ? 12 : 15, Ui.Muted);
        (string Name, long Value, Color Color)[] parts = [("In use", Math.Max(0, m.TotalMB - m.AvailableMB - Math.Max(0, m.ModifiedMB)), Ui.Gold), ("Modified", m.ModifiedMB, Ui.Muted), ("Standby", m.StandbyMB, Ui.Blue), ("Free", m.FreeMB, Ui.Green)];
        var bar = new RectangleF(inner.X, inner.Y, inner.Width, compact ? 12 : 22);
        using (var track = Ui.Rounded(bar, bar.Height / 2))
        {
            using (var brush = new SolidBrush(Ui.Line)) g.FillPath(brush, track);
            var state = g.Save();
            g.SetClip(track);
            float x = bar.X;
            foreach (var (_, value, color) in parts)
            {
                if (value <= 0 || m.TotalMB <= 0) continue;
                float width = bar.Width * value / m.TotalMB;
                using var brush = new SolidBrush(color);
                g.FillRectangle(brush, x, bar.Y, width, bar.Height);
                x += width;
            }
            g.Restore(state);
        }
        float column = inner.Width / (compact ? 2 : 4);
        for (int i = 0; i < parts.Length; i++)
        {
            var (name, value, color) = parts[i];
            string text = value < 0 ? "–" : $"{value:N0} MB";
            float x = inner.X + column * (compact ? i % 2 : i), y = bar.Bottom + (compact ? 7 + i / 2 * 18 : 14);
            using (var dot = new SolidBrush(color)) g.FillEllipse(dot, x, y + (compact ? 4 : 3), compact ? 8 : 12, compact ? 8 : 12);
            if (compact) Ui.Fit(g, $"{name}  {text}", new RectangleF(x + 13, y, column - 16, 16), 12, Ui.Text);
            else
            {
                Ui.Write(g, name, x + 18, y - 3, 14, Ui.Muted);
                Ui.Fit(g, text, new RectangleF(x + 18, y + 17, column - 22, 26), 18, Ui.Text, true);
            }
        }
    }

    static void Paging(Graphics g, RectangleF r, MemoryReading m, bool compact)
    {
        var inner = Panel(g, r, Ui.Bars, "Commit and paging", compact);
        (string Label, string Value)[] lines = [("Commit", m.CommitLimitMB > 0 ? $"{m.CommitMB:N0} / {m.CommitLimitMB:N0} MB" : "–"), ("Page reads", Rate(m.PageReadsPerSec)), ("Page faults", Rate(m.PageFaultsPerSec))];
        float size = compact ? 12 : 15;
        for (int i = 0; i < lines.Length; i++)
        {
            float y = inner.Y + (compact ? i * 18 : i == 0 ? 0 : 18 + i * 24);
            Ui.Write(g, lines[i].Label, inner.X, y, size - 1, Ui.Muted);
            Aligned(g, lines[i].Value, inner.Right, y, size, Ui.Text, true);
        }
        if (!compact) Ui.Bar(g, new RectangleF(inner.X, inner.Y + 26, inner.Width, 8), m.CommitLimitMB > 0 ? (double)m.CommitMB / m.CommitLimitMB : 0, Ui.Gold);
    }

    void Table(Graphics g, RectangleF r, bool compact)
    {
        var inner = Panel(g, r, Ui.List, compact ? "" : "Top 12 processes by working set", compact);
        float head = compact ? 17 : 26, row = Math.Min(compact ? 22 : 44, (inner.Height - head) / 12), size = row >= 34 ? 17 : row >= 26 ? 15 : row >= 20 ? 14 : 12;
        float[] x = new float[Shares.Length + 1];
        x[0] = inner.X;
        for (int i = 0; i < Shares.Length; i++) x[i + 1] = x[i] + inner.Width * Shares[i];
        string[] titles = [compact ? "Top 12 processes" : "Process", "", "Working set MB", "Private MB", "Faults/s", "Read MB/s", "Write MB/s"];
        float header = compact ? 11 : 14;
        Ui.Write(g, titles[0], x[0], inner.Y, header, compact ? Ui.Gold : Ui.Muted, compact);
        for (int i = 2; i < titles.Length; i++) Aligned(g, titles[i], x[i + 1], inner.Y, header, Ui.Muted);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, inner.X, inner.Y + head - 3, inner.Right, inner.Y + head - 3);
        long largest = Math.Max(1, rows.Select(p => p.WorkingSetMB).DefaultIfEmpty(0).Max());
        for (int i = 0; i < rows.Count; i++)
        {
            var p = rows[i];
            float y = inner.Y + head + i * row, text = y + (row - size * 1.33f) / 2;
            Ui.Fit(g, p.Name, new RectangleF(x[0], y, x[1] - x[0] - 8, row), size, Ui.Text);
            Ui.Bar(g, new RectangleF(x[1], y + row / 2 - 3, x[2] - x[1] - 6, 6), (double)p.WorkingSetMB / largest, Ui.Gold);
            string[] cells = [$"{p.WorkingSetMB:N0}", $"{p.PrivateMB:N0}", Number(p.PageFaultsPerSec, "N0"), Number(p.ReadMBPerSec, "0.0"), Number(p.WriteMBPerSec, "0.0")];
            for (int c = 0; c < cells.Length; c++) Aligned(g, cells[c], x[c + 3], text, size, Ui.Text);
        }
    }

    static string Rate(double value) => double.IsNaN(value) || value < 0 ? "–" : $"{value:N0} /s";

    static string Number(double value, string format) => double.IsNaN(value) || value < 0 ? "–" : value.ToString(format);

    static void Aligned(Graphics g, string text, float right, float y, float size, Color color, bool bold = false) =>
        Ui.Write(g, text, right - g.MeasureString(text, Ui.Font(size, bold)).Width, y, size, color, bold);
}
