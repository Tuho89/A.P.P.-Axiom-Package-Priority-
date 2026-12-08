namespace AxiomPackagePriority;

sealed class LeaksPage : ScrollableControl
{
    const float Gap = 14;

    readonly List<(RectangleF Rect, string Label, Action Act)> targets = [];
    LeakMode mode;
    List<LeakProgram> found = [];
    List<string> exclusions = [];
    List<LeakEvent> events = [];

    public event Action<LeakMode>? ModeRequested;
    public event Action<LeakProgram>? ExcludeRequested;
    public event Action<LeakProgram>? CloseRequested;
    public event Action<string>? RemoveRequested;
    public event Action? AddRequested;

    public LeaksPage()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        BackColor = Ui.Back;
    }

    internal IReadOnlyList<(RectangleF Rect, string Label, Action Act)> Targets => targets;

    public void SetData(LeakMode mode, IReadOnlyList<LeakProgram> found, IReadOnlyList<string> exclusions, IReadOnlyList<LeakEvent> events)
    {
        (this.mode, this.found, this.exclusions, this.events) = (mode, [.. found], [.. exclusions.Order(StringComparer.OrdinalIgnoreCase)], [.. Enumerable.Reverse(events)]);
        Arrange();
        Invalidate();
    }

    public static string ModeName(LeakMode mode) => mode switch { LeakMode.List => "Show list of programs", LeakMode.Automatic => "Automatic management", _ => "not chosen yet" };

    public static string Notice(LeakMode mode) =>
        "Every program that is not in your exclusions is monitored. When you close a program and it does not move to the tray, AXIOM checks 120 seconds later whether it still holds memory, then " +
        mode switch { LeakMode.Automatic => "closes it and keeps a log.", LeakMode.List => "lists it here and in a pop-up, where you exclude or close it.", _ => "lists it here until you choose a mode." };

    float Factor => DeviceDpi / 96f;

    void Arrange()
    {
        using var image = new Bitmap(1, 1);
        using var g = Ui.Prepare(Graphics.FromImage(image), DeviceDpi);
        float bottom = Draw(g, ClientSize.Width / Factor - 2);
        var size = new Size(0, (int)Math.Ceiling((bottom + 2) * Factor));
        if (AutoScrollMinSize != size) AutoScrollMinSize = size;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        g.TranslateTransform(AutoScrollPosition.X / Factor + 1, AutoScrollPosition.Y / Factor + 1);
        Draw(g, ClientSize.Width / Factor - 2);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = new PointF((e.X - AutoScrollPosition.X) / Factor - 1, (e.Y - AutoScrollPosition.Y) / Factor - 1);
        foreach (var (rect, _, act) in targets.ToList())
            if (rect.Contains(p))
            {
                act();
                return;
            }
    }

    float Draw(Graphics g, float w)
    {
        targets.Clear();
        float noticeHeight = g.MeasureString(Notice(mode), Ui.Font(15), (int)(w - 36)).Height + 4;
        var top = new RectangleF(0, 0, w, 58 + 34 + 10 + noticeHeight + 14);
        var inner = MemoryPage.Panel(g, top, Ui.Leak, "Memory leaks", false);
        Ui.Write(g, "Mode", inner.X, inner.Y + 5, 15, Ui.Muted);
        float right = inner.Right;
        foreach (var choice in new[] { LeakMode.Automatic, LeakMode.List })
            right = Button(g, right, inner.Y, ModeName(choice), $"mode {choice}", () => ModeRequested?.Invoke(choice), mode == choice).X - 8;
        Ui.Fit(g, ModeName(mode), new RectangleF(inner.X + 52, inner.Y + 4, Math.Max(0, right - inner.X - 60), 24), 15, mode == LeakMode.Unset ? Ui.Gold : Ui.Text, true);
        using (var text = new SolidBrush(Ui.Text)) g.DrawString(Notice(mode), Ui.Font(15), text, new RectangleF(inner.X, inner.Y + 44, inner.Width, noticeHeight));
        float y = top.Bottom + Gap;

        var now = new RectangleF(0, y, w, 58 + Math.Max(1, found.Count) * 44 + 4);
        inner = MemoryPage.Panel(g, now, Ui.Chart, "Holding memory now", false);
        if (found.Count == 0) Ui.Write(g, "Nothing is holding memory right now.", inner.X, inner.Y + 8, 15, Ui.Muted);
        for (int i = 0; i < found.Count; i++)
        {
            var leak = found[i];
            float row = inner.Y + i * 44;
            if (i > 0) using (var line = new Pen(Ui.Line)) g.DrawLine(line, inner.X, row - 4, inner.Right, row - 4);
            float buttons = Button(g, inner.Right, row + 2, "Close", "close " + leak.Name, () => CloseRequested?.Invoke(leak)).X - 8;
            buttons = Button(g, buttons, row + 2, "Exclude", "exclude " + leak.Name, () => ExcludeRequested?.Invoke(leak)).X - 12;
            Ui.Fit(g, leak.Name, new RectangleF(inner.X, row, Math.Max(0, buttons - inner.X) * 0.45f, 34), 15, Ui.Text, true);
            Ui.Fit(g, $"{leak.PrivateMB:N0} MB RAM  •  {leak.Pids.Length} {(leak.Pids.Length == 1 ? "process" : "processes")}  •  window closed {leak.Closed:HH:mm:ss}", new RectangleF(inner.X + Math.Max(0, buttons - inner.X) * 0.45f, row, Math.Max(0, buttons - inner.X) * 0.55f, 34), 13, Ui.Muted);
        }
        y = now.Bottom + Gap;

        var excluded = new RectangleF(0, y, w, 58 + Math.Max(1, exclusions.Count) * 40 + 4);
        inner = MemoryPage.Panel(g, excluded, Ui.Info, "Exclusions", false);
        Button(g, excluded.Right - 16, excluded.Y + 9, "Add a running program", "add", () => AddRequested?.Invoke(), true);
        if (exclusions.Count == 0) Ui.Write(g, "No exclusions: every program is monitored.", inner.X, inner.Y + 8, 15, Ui.Muted);
        for (int i = 0; i < exclusions.Count; i++)
        {
            string name = exclusions[i];
            float row = inner.Y + i * 40;
            float buttons = Button(g, inner.Right, row, "Remove", "remove " + name, () => RemoveRequested?.Invoke(name)).X - 12;
            Ui.Fit(g, name, new RectangleF(inner.X, row, Math.Max(0, buttons - inner.X), 30), 15, Ui.Text);
        }
        y = excluded.Bottom + Gap;

        var log = new RectangleF(0, y, w, 58 + Math.Max(1, events.Count) * 26 + 4);
        inner = MemoryPage.Panel(g, log, Ui.List, "Log", false);
        if (events.Count == 0) Ui.Write(g, "Nothing logged yet.", inner.X, inner.Y + 4, 15, Ui.Muted);
        for (int i = 0; i < events.Count; i++)
        {
            var e = events[i];
            float row = inner.Y + i * 26;
            Ui.Write(g, $"{e.Time:dd MMM HH:mm:ss}", inner.X, row, 13, Ui.Muted);
            Ui.Fit(g, e.Name, new RectangleF(inner.X + 120, row, 190, 22), 13, Ui.Text, true);
            Ui.Write(g, e.PrivateMB >= 0 ? $"{e.PrivateMB:N0} MB" : "–", inner.X + 318, row, 13, Ui.Text);
            Ui.Fit(g, e.Outcome, new RectangleF(inner.X + 400, row, Math.Max(0, inner.Width - 400), 22), 13, Ui.Muted);
        }
        return log.Bottom;
    }

    RectangleF Button(Graphics g, float right, float y, string text, string label, Action act, bool primary = false)
    {
        float width = g.MeasureString(text, Ui.Font(13, true)).Width + 24;
        var r = new RectangleF(right - width, y, width, 30);
        Ui.Box(g, r, primary ? Ui.Gold : Ui.Back, Ui.Gold, 6);
        Ui.Center(g, text, r.X + r.Width / 2, r.Y + r.Height / 2, 13, primary ? Color.Black : Ui.Gold, true);
        targets.Add((r, label, act));
        return r;
    }
}

sealed class LeakPicker : Form
{
    static readonly Font ButtonFont = new("Segoe UI Semibold", 9.75f);

    readonly ListBox list;
    readonly List<(string Name, long MB)> programs;

    public string? Choice { get; private set; }

    public LeakPicker(IReadOnlyList<(string Name, long MB)> programs)
    {
        this.programs = [.. programs];
        float s = DeviceDpi / 96f;
        int Px(float value) => (int)(value * s);
        Text = "Exclude a running program";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Back;
        ForeColor = Ui.Text;
        ClientSize = new Size(Px(560), Px(520));
        var label = new Label { Text = "Running programs (like in Task Manager). The program you add is never listed or closed by AXIOM.", Bounds = new Rectangle(Px(16), Px(12), Px(528), Px(40)), ForeColor = Ui.Muted, Font = Ui.Font(14 * s) };
        list = new ListBox { Bounds = new Rectangle(Px(16), Px(56), Px(528), Px(398)), BackColor = Ui.Panel, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Font = Ui.Font(15 * s), IntegralHeight = false };
        list.Items.AddRange([.. this.programs.Select(p => $"{p.Name}  —  {p.MB:N0} MB")]);
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        list.DoubleClick += (_, _) => Pick();
        var add = new Button { Text = "Add", Bounds = new Rectangle(Px(344), Px(470), Px(96), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Gold, ForeColor = Color.Black, Font = ButtonFont, FlatAppearance = { BorderColor = Ui.Gold } };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(Px(448), Px(470), Px(96), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Back, ForeColor = Ui.Gold, Font = ButtonFont, FlatAppearance = { BorderColor = Ui.Gold }, DialogResult = DialogResult.Cancel };
        add.Click += (_, _) => Pick();
        Controls.AddRange([label, list, add, cancel]);
        AcceptButton = add;
        CancelButton = cancel;
    }

    internal ListBox List => list;

    internal void Pick()
    {
        if (list.SelectedIndex < 0) return;
        Choice = programs[list.SelectedIndex].Name;
        DialogResult = DialogResult.OK;
        Close();
    }

    public static string? Choose(IWin32Window? owner, IReadOnlyList<(string Name, long MB)> programs)
    {
        using var picker = new LeakPicker(programs);
        return picker.ShowDialog(owner) == DialogResult.OK ? picker.Choice : null;
    }
}
