using System.Drawing.Text;
using System.Text.Json;

namespace AxiomPackagePriority;

sealed class SettingsWindow : Form
{
    static readonly Color Back = Color.FromArgb(15, 15, 18);
    static readonly Color PanelColor = Color.FromArgb(23, 23, 27);
    static readonly Color Line = Color.FromArgb(42, 42, 49);
    static readonly Color Muted = Color.FromArgb(154, 154, 165);
    static readonly Color Gold = Color.FromArgb(245, 183, 10);
    static readonly Color Green = Color.FromArgb(35, 209, 96);
    static readonly Color Gray = Color.FromArgb(107, 107, 117);
    static readonly string[] Names = AxiomPackagePriority.Launchers.Supported;
    static readonly StringFormat Trimmed = new() { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
    static readonly Font ButtonFont = new("Segoe UI Semibold", 9.75f);

    readonly string?[] status = new string?[Names.Length];
    readonly bool[] busy = new bool[Names.Length];
    readonly float scale;
    readonly Button save;

    public List<LauncherEntry> Launchers { get; }

    public SettingsWindow(IReadOnlyList<LauncherEntry> launchers)
    {
        Launchers = JsonSerializer.Deserialize<List<LauncherEntry>>(JsonSerializer.Serialize(launchers))!;
        scale = DeviceDpi / 96f;
        Text = "Axiom Package Priority - Settings";
        BackColor = Back;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Px(960), Px(720));
        var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(Px(16), Px(16), Px(16), 0) };
        for (int i = Names.Length - 1; i >= 0; i--) list.Controls.Add(Card(i));
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = Px(64), Padding = new Padding(Px(16), Px(14), Px(16), Px(14)) };
        var close = MakeButton("Close", false);
        var cancel = MakeButton("Cancel", false);
        save = MakeButton("Save", true);
        save.TabIndex = 0;
        cancel.TabIndex = 1;
        close.TabIndex = 2;
        save.Click += (_, _) => Finish(DialogResult.OK);
        cancel.Click += (_, _) => Finish(DialogResult.Cancel);
        close.Click += (_, _) => Finish(DialogResult.Cancel);
        bar.Controls.AddRange([close, cancel, save]);
        Controls.Add(list);
        Controls.Add(bar);
        CancelButton = cancel;
    }

    void Finish(DialogResult result)
    {
        DialogResult = result;
        Close();
    }

    Panel Card(int i)
    {
        var card = new Panel { Dock = DockStyle.Top, BackColor = Back, TabIndex = i };
        var detect = MakeButton("Detect", false);
        detect.BackColor = PanelColor;
        detect.Location = new Point(Px(170), Px(11));
        detect.Click += async (_, _) => await Detect(i, card, detect);
        card.Controls.Add(detect);
        card.Paint += (_, e) => Draw(e.Graphics, card, i);
        card.Resize += (_, _) => card.Invalidate();
        Fit(card, i);
        return card;
    }

    async Task Detect(int i, Panel card, Button detect)
    {
        string name = Names[i];
        busy[i] = true;
        detect.Enabled = save.Enabled = false;
        status[i] = "detecting…";
        card.Invalidate();
        var progress = new Progress<string>(text =>
        {
            status[i] = text;
            card.Invalidate();
        });
        try
        {
            var found = await Task.Run(() =>
            {
                var entry = AxiomPackagePriority.Launchers.Detect(name);
                for (int k = 0; entry != null && k < entry.Games.Count; k++)
                {
                    ((IProgress<string>)progress).Report($"checking {k + 1} of {entry.Games.Count} games…");
                    entry.Games[k].Confirmed = GameDb.IsGame(entry.Games[k]);
                }
                foreach (var game in entry?.Games.Where(g => g.Confirmed == null) ?? [])
                    game.Confirmed = GameDb.IsGame(game);
                return entry;
            });
            int at = Launchers.FindIndex(l => l.Name == name);
            if (at >= 0) Launchers.RemoveAt(at);
            if (found != null) Launchers.Insert(at >= 0 ? at : Launchers.Count, found);
            status[i] = found == null ? "not installed" : null;
        }
        catch (Exception e)
        {
            status[i] = "detection failed: " + e.Message;
        }
        if (IsDisposed) return;
        busy[i] = false;
        detect.Enabled = true;
        save.Enabled = !busy.Contains(true);
        Fit(card, i);
        card.Invalidate();
    }

    LauncherEntry? Find(int i) => Launchers.FirstOrDefault(l => l.Name == Names[i]);

    void Fit(Panel card, int i)
    {
        var entry = Find(i);
        int rows = entry == null ? 0 : Math.Max(1, entry.Games.Count);
        card.Height = Px(56 + rows * 26 + (rows > 0 ? 10 : 0) + 12);
    }

    void Draw(Graphics g, Panel card, int i)
    {
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(scale, scale);
        float w = card.ClientSize.Width / scale, h = card.ClientSize.Height / scale - 12;
        using (var fill = new SolidBrush(PanelColor))
            g.FillRectangle(fill, 0, 0, w, h);
        using (var pen = new Pen(Line))
            g.DrawRectangle(pen, 0, 0, w - 1, h - 1);
        var entry = Find(i);
        Write(g, Names[i], 16, 11, 148, 34, Color.White, 15, true);
        Write(g, status[i] ?? entry?.Location ?? "not detected", 282, 11, w - 298, 34, busy[i] ? Gold : Muted, 13, false);
        if (entry == null) return;
        if (entry.Games.Count == 0) Write(g, "no games found", 32, 56, w - 48, 26, Muted, 13, false);
        float x = Math.Max(300, w * 0.55f);
        for (int k = 0; k < entry.Games.Count; k++)
        {
            var game = entry.Games[k];
            float y = 56 + k * 26;
            Write(g, game.Name, 32, y, x - 48, 26, Color.White, 13, false);
            Write(g, game.Confirmed switch { true => "game", false => "not a game", null => "not checked" }, x, y, 120, 26, game.Confirmed switch { true => Green, false => Gray, null => Muted }, 13, true);
            Write(g, game.Exes.Count == 1 ? "1 exe" : game.Exes.Count + " exes", x + 130, y, w - x - 146, 26, Muted, 13, false);
        }
    }

    static void Write(Graphics g, string text, float x, float y, float width, float height, Color color, float size, bool semibold)
    {
        using var font = new Font(semibold ? "Segoe UI Semibold" : "Segoe UI", size, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, new RectangleF(x, y, Math.Max(0, width), height), Trimmed);
    }

    Button MakeButton(string text, bool primary) => new()
    {
        Text = text,
        Size = new Size(Px(96), Px(34)),
        Margin = new Padding(Px(8), 0, 0, 0),
        FlatStyle = FlatStyle.Flat,
        BackColor = primary ? Gold : Back,
        ForeColor = primary ? Color.Black : Gold,
        Font = ButtonFont,
        Cursor = Cursors.Hand,
        FlatAppearance = { BorderColor = Gold, BorderSize = 1, MouseOverBackColor = primary ? Gold : Line, MouseDownBackColor = primary ? Gold : Line },
    };

    int Px(int value) => (int)(value * scale);
}
