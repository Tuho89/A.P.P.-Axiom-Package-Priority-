namespace AxiomPackagePriority;

sealed class AboutPage : ScrollableControl
{
    public const string Title = "Axiom Package Priority";
    public const string Builder = "Tuho";
    public const string Tagline = "Gives your games the best CPU threads and moves everything else out of their way, then tunes memory and the graphics card for every game.";
    public const string Credits = "Voltage curve access ported from Green Curve (MIT license), see THIRD-PARTY-NOTICES.md.";
    public static readonly (char Glyph, string Title, string Text)[] Features =
    [
        ('\0', "CPU threads", "The fastest cores go to your game, everything else moves aside, and the core count follows the game's load live."),
        (Ui.Refresh, "Learning", "Every game finds its best CPU start and GPU profile over 12 one-hour cycles."),
        (Ui.Bolt, "GPU tuning", "NVIDIA readings and per-game profiles; your card's own settings return when the game closes."),
        (Ui.Chart, "Memory", "Background programs give way, and programs you closed that still hold memory are handled."),
        (Ui.Bars, "Session reports", "FPS, GPU, CPU and RAM charts after every game, with dips, spikes and suggestions."),
        (Ui.Game, "Games", "Learning progress, profile and last session of every game on one tile."),
    ];
    const float Gap = 14;

    readonly string version;

    public AboutPage(string version)
    {
        this.version = version;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        BackColor = Ui.Back;
    }

    public string Version => "Version " + version;

    float Factor => DeviceDpi / 96f;

    internal float ContentHeight { get; private set; }

    void Arrange()
    {
        using var image = new Bitmap(1, 1);
        using var g = Ui.Prepare(Graphics.FromImage(image), DeviceDpi);
        ContentHeight = Draw(g, ClientSize.Width / Factor - 2, 0);
        var size = new Size(0, (int)Math.Ceiling((ContentHeight + 2) * Factor));
        if (AutoScrollMinSize != size) AutoScrollMinSize = size;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ContentHeight == 0) Arrange();
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        g.TranslateTransform(AutoScrollPosition.X / Factor + 1, AutoScrollPosition.Y / Factor + 1);
        float room = ClientSize.Height / Factor - 2;
        Draw(g, ClientSize.Width / Factor - 2, Math.Max(0, (room - ContentHeight) / 2));
    }

    float Draw(Graphics g, float w, float top)
    {
        float logo = 96, x = 24 + logo + 28, text = Math.Max(120, w - x - 28);
        float tagline = g.MeasureString(Tagline, Ui.Font(16), (int)text).Height + 2;
        var hero = new RectangleF(0, top, w, Math.Max(logo + 48, 112 + tagline + 24));
        Ui.Box(g, hero, Ui.Panel, Ui.Line, 10);
        Ui.Logo(g, 24, hero.Y + (hero.Height - logo * 0.88f) / 2, logo);
        Ui.Fit(g, Title, new RectangleF(x, hero.Y + 18, text, 40), 30, Ui.Text, true);
        float y = hero.Y + 62, at = x;
        foreach (var (part, color, bold) in new[] { (Version, Ui.Text, true), ("   •   Built by ", Ui.Muted, false), (Builder, Ui.Gold, true) })
        {
            Ui.Write(g, part, at, y, 16, color, bold);
            at += g.MeasureString(part, Ui.Font(16, bold)).Width - 4;
        }
        using (var brush = new SolidBrush(Color.FromArgb(225, 225, 230))) g.DrawString(Tagline, Ui.Font(16), brush, new RectangleF(x, hero.Y + 98, text, tagline));

        int columns = 3;
        float card = (w - (columns - 1) * Gap) / columns, words = card - 36;
        float body = Features.Max(f => g.MeasureString(f.Text, Ui.Font(14), (int)words).Height) + 2, height = 18 + 26 + 10 + body + 16;
        y = hero.Bottom + Gap;
        for (int i = 0; i < Features.Length; i++)
        {
            var (glyph, title, line) = Features[i];
            var r = new RectangleF(i % columns * (card + Gap), y + i / columns * (height + Gap), card, height);
            Ui.Box(g, r, Ui.Panel, Ui.Line, 10);
            if (glyph == '\0') Ui.Chip(g, r.X + 14, r.Y + 13, 30, Ui.Gold);
            else Ui.Glyph(g, glyph, r.X + 18, r.Y + 18, 20, Ui.Gold);
            Ui.Fit(g, title, new RectangleF(r.X + 52, r.Y + 14, r.Width - 66, 30), 17, Ui.Text, true);
            using var muted = new SolidBrush(Ui.Muted);
            g.DrawString(line, Ui.Font(14), muted, new RectangleF(r.X + 18, r.Y + 54, words, body));
        }
        y += (Features.Length + columns - 1) / columns * (height + Gap);
        Ui.Fit(g, Credits, new RectangleF(4, y + 2, w - 8, 22), 13, Ui.Muted);
        return y + 26 - top;
    }
}
