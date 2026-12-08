using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace AxiomPackagePriority;

sealed record UiState(
    bool Active, bool Ok, string Status, string StatusDetail,
    string Program, string? ProgramPath, string Detail, bool Learning, int Cycle, double Progress, double GpuProgress, string? Solidified, double[] CycleScores,
    ulong Assigned, ulong Free, ulong Parked, ulong All,
    double Cpu, double? Gpu, double[] CpuHistory, double[] GpuHistory,
    (string Name, double Percent, string? Path, bool Mine)[] Top,
    string CpuName, string Layout, string Cache, string Plan, string Parking, string Live);

static class Ui
{
    public static readonly Color Back = Color.FromArgb(15, 15, 18);
    public static readonly Color Side = Color.FromArgb(18, 18, 21);
    public static readonly Color Panel = Color.FromArgb(23, 23, 27);
    public static readonly Color Line = Color.FromArgb(42, 42, 49);
    public static readonly Color Gold = Color.FromArgb(245, 183, 10);
    public static readonly Color Blue = Color.FromArgb(46, 125, 255);
    public static readonly Color Green = Color.FromArgb(35, 209, 96);
    public static readonly Color Gray = Color.FromArgb(74, 74, 82);
    public static readonly Color Muted = Color.FromArgb(154, 154, 165);
    public static readonly Color Text = Color.White;
    public const char Game = '', Gear = '', Home = '', Info = '', Clock = '',
        Pause = '', Apps = '', Chart = '', Bolt = '', Refresh = '', Check = '',
        Minimize = '', Close = '', Bars = '', List = '';

    public const char Leak = '';

    static readonly Dictionary<(string, float), Font> Fonts = [];
    static readonly StringFormat Centered = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
    static readonly StringFormat Fitted = new() { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

    public static Font Font(float size, bool bold = false, string? family = null)
    {
        var key = (family ?? (bold ? "Segoe UI Semibold" : "Segoe UI"), size);
        if (!Fonts.TryGetValue(key, out var font)) Fonts[key] = font = new Font(key.Item1, size, GraphicsUnit.Pixel);
        return font;
    }

    public static Graphics Prepare(Graphics g, int dpi)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(dpi / 96f, dpi / 96f);
        return g;
    }

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void Box(Graphics g, RectangleF r, Color fill, Color border, float radius = 10)
    {
        using var path = Rounded(r, radius);
        using var brush = new SolidBrush(fill);
        using var pen = new Pen(border);
        g.FillPath(brush, path);
        g.DrawPath(pen, path);
    }

    public static void Write(Graphics g, string text, float x, float y, float size, Color color, bool bold = false)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, Font(size, bold), brush, x, y);
    }

    public static void Fit(Graphics g, string text, RectangleF r, float size, Color color, bool bold = false)
    {
        float fitted = Math.Max(9, size * Math.Min(1, r.Width / g.MeasureString(text, Font(size, bold)).Width));
        using var brush = new SolidBrush(color);
        g.DrawString(text, Font(fitted, bold), brush, r, Fitted);
    }

    public static void Center(Graphics g, string text, float x, float y, float size, Color color, bool bold = false)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(text, Font(size, bold), brush, x, y, Centered);
    }

    public static void Glyph(Graphics g, char glyph, float x, float y, float size, Color color)
    {
        using var brush = new SolidBrush(color);
        g.DrawString(glyph.ToString(), Font(size, false, "Segoe MDL2 Assets"), brush, x, y);
    }

    public static void Ring(Graphics g, float x, float y, float radius, float width, double? value, Color color, float textSize)
    {
        var box = new RectangleF(x - radius, y - radius, radius * 2, radius * 2);
        using var track = new Pen(Line, width);
        using var arc = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(track, box);
        if (value > 0) g.DrawArc(arc, box, -90, (float)(3.6 * Math.Min(100, value.Value)));
        Center(g, value is double v ? $"{v:0}%" : "–", x, y, textSize, Text, true);
    }

    public static void Bar(Graphics g, RectangleF r, double fraction, Color color)
    {
        using (var track = Rounded(r, r.Height / 2))
        using (var brush = new SolidBrush(Line))
            g.FillPath(brush, track);
        if (fraction <= 0) return;
        using var fill = Rounded(new RectangleF(r.X, r.Y, Math.Max(r.Height, (float)(r.Width * Math.Min(1, fraction))), r.Height), r.Height / 2);
        using var gold = new SolidBrush(color);
        g.FillPath(gold, fill);
    }

    public static RectangleF Pill(Graphics g, float x, float y, float height)
    {
        const string text = "Performance solidified";
        float size = height * 0.52f, glyph = height * 0.5f, start = height * 0.4f + glyph * 1.2f + 6, width = g.MeasureString(text, Font(size, true)).Width;
        var r = new RectangleF(x, y, start + width + height * 0.45f, height);
        Box(g, r, Gold, Gold, height / 2);
        Glyph(g, Check, r.X + height * 0.4f, r.Y + (height - glyph * 1.3f) / 2, glyph, Color.Black);
        Fit(g, text, new RectangleF(r.X + start, r.Y, width + 4, height), size, Color.Black, true);
        return r;
    }

    public static void Logo(Graphics g, float x, float y, float size)
    {
        using var outer = new GraphicsPath();
        outer.AddPolygon(new PointF[] { new(x + size / 2, y), new(x + size, y + size * 0.88f), new(x, y + size * 0.88f) });
        outer.AddPolygon(new PointF[] { new(x + size / 2, y + size * 0.3f), new(x + size * 0.76f, y + size * 0.74f), new(x + size * 0.24f, y + size * 0.74f) });
        using var brush = new LinearGradientBrush(new RectangleF(x, y, size, size), Color.FromArgb(255, 214, 92), Color.FromArgb(196, 132, 6), 90f);
        g.FillPath(brush, outer);
        using var bar = new SolidBrush(Color.FromArgb(255, 205, 64));
        g.FillPolygon(bar, new PointF[] { new(x + size * 0.36f, y + size * 0.62f), new(x + size * 0.64f, y + size * 0.62f), new(x + size * 0.68f, y + size * 0.7f), new(x + size * 0.32f, y + size * 0.7f) });
    }

    public static void KeepAboveTaskbar(ToolStripDropDown menu) => menu.Opened += (_, _) =>
    {
        var area = Screen.FromPoint(menu.Bounds.Location).WorkingArea;
        if (menu.Bounds.Bottom > area.Bottom) menu.Top = Math.Max(area.Top, area.Bottom - menu.Height);
    };

    public static Icon LogoIcon(int size)
    {
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.ScaleTransform(1, 1 / 0.88f);
            Logo(g, 0, 0, size);
        }
        return Icon.FromHandle(bitmap.GetHicon());
    }

    public static void Chip(Graphics g, float x, float y, float size, Color color)
    {
        using var pen = new Pen(color, Math.Max(1.5f, size / 14));
        float inset = size * 0.22f, step = (size - 2 * inset) / 4;
        g.DrawRectangle(pen, x + inset, y + inset, size - 2 * inset, size - 2 * inset);
        g.DrawRectangle(pen, x + size * 0.38f, y + size * 0.38f, size * 0.24f, size * 0.24f);
        for (int i = 1; i < 4; i++)
        {
            float p = inset + step * i;
            g.DrawLine(pen, x + p, y + inset * 0.3f, x + p, y + inset);
            g.DrawLine(pen, x + p, y + size - inset, x + p, y + size - inset * 0.3f);
            g.DrawLine(pen, x + inset * 0.3f, y + p, x + inset, y + p);
            g.DrawLine(pen, x + size - inset, y + p, x + size - inset * 0.3f, y + p);
        }
    }

    public static void Spark(Graphics g, RectangleF r, double[] values, Color color)
    {
        if (values.Length < 2) return;
        var points = values.Select((v, i) => new PointF(r.X + r.Width * i / (values.Length - 1), r.Bottom - r.Height * (float)Math.Clamp(v / 100, 0, 1))).ToArray();
        using var pen = new Pen(color, 2) { LineJoin = LineJoin.Round };
        g.DrawLines(pen, points);
    }

    public static string Range(ulong mask) => mask == 0 ? "none" : Topology.Lps(mask).Replace("-", " – ");
}
