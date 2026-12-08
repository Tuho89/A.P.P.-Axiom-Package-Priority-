namespace AxiomPackagePriority;

sealed class LeakWindow : Form
{
    public const string Message = "Applications below were closed by user, but still keep memory reserved. These are commonly known as Memory-leak. Wish to exclude or close them?";
    public const string HostageMessage = "Applications below were closed by user and held memory hostage during your game: they still keep memory reserved. These are commonly known as Memory-leak. Wish to exclude or close them?";
    public const int MaxRows = 6;
    const float Wide = 620, Row = 46;
    static readonly Font ButtonFont = new("Segoe UI Semibold", 9.75f);

    readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    readonly int seconds;
    readonly Button close;
    readonly List<Button> buttons = [];
    RectangleF bodyBox;
    float rowsTop;

    public string Body { get; }
    public bool Hostage { get; }
    public IReadOnlySet<string>? Only { get; }
    public List<LeakProgram> Rows { get; private set; } = [];
    public int Remaining { get; private set; }

    public event Action<LeakProgram>? ExcludeRequested;
    public event Action<LeakProgram>? CloseRequested;
    public event Action? Expired;

    public LeakWindow(IReadOnlyList<LeakProgram> rows, bool hostage, int seconds = 120, IReadOnlySet<string>? only = null)
    {
        (Hostage, this.seconds, Only, Body) = (hostage, seconds, only, hostage ? HostageMessage : Message);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Ui.Back;
        Text = "Memory leaks";
        close = new Button
        {
            Text = Ui.Close.ToString(), Font = Ui.Font(12 * Factor, false, "Segoe MDL2 Assets"), FlatStyle = FlatStyle.Flat, UseCompatibleTextRendering = false,
            BackColor = Ui.Side, ForeColor = Ui.Muted, Cursor = Cursors.Hand, FlatAppearance = { BorderSize = 0, MouseOverBackColor = Ui.Line, MouseDownBackColor = Ui.Line },
        };
        close.Click += (_, _) => Close();
        Controls.Add(close);
        timer.Tick += (_, _) => Tick();
        SetRows(rows, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008;
            return p;
        }
    }

    float Factor => DeviceDpi / 96f;

    int Px(float value) => (int)(value * Factor);

    public void SetRows(IReadOnlyList<LeakProgram> rows, bool restart)
    {
        Rows = [.. rows];
        foreach (var button in buttons)
        {
            Controls.Remove(button);
            button.Dispose();
        }
        buttons.Clear();
        using (var image = new Bitmap(1, 1))
        using (var g = Ui.Prepare(Graphics.FromImage(image), DeviceDpi))
            bodyBox = new RectangleF(24, 60, Wide - 48, g.MeasureString(Body, Ui.Font(15), (int)(Wide - 48)).Height + 4);
        rowsTop = bodyBox.Bottom + 12;
        int count = Math.Min(MaxRows, Rows.Count);
        for (int i = 0; i < count; i++)
        {
            var leak = Rows[i];
            float y = rowsTop + i * Row + 6;
            buttons.Add(Make("Exclude", Wide - 24 - 96 - 8 - 96, y, () => ExcludeRequested?.Invoke(leak)));
            buttons.Add(Make("Close", Wide - 24 - 96, y, () => CloseRequested?.Invoke(leak)));
        }
        Controls.AddRange([.. buttons]);
        ClientSize = new Size(Px(Wide), Px(rowsTop + count * Row + 46));
        close.Bounds = new Rectangle(ClientSize.Width - Px(42), Px(6), Px(34), Px(32));
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - Px(16), area.Bottom - Height - Px(16));
        if (restart)
        {
            Remaining = seconds;
            timer.Stop();
            timer.Start();
        }
        Invalidate();
    }

    Button Make(string text, float x, float y, Action act)
    {
        var button = new Button
        {
            Text = text, Bounds = new Rectangle(Px(x), Px(y), Px(96), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Back, ForeColor = Ui.Gold, Font = ButtonFont, Cursor = Cursors.Hand,
            FlatAppearance = { BorderColor = Ui.Gold, BorderSize = 1, MouseOverBackColor = Ui.Line, MouseDownBackColor = Ui.Line },
        };
        button.Click += (_, _) => act();
        return button;
    }

    internal void Tick()
    {
        if (--Remaining > 0)
        {
            Invalidate();
            return;
        }
        timer.Stop();
        Expired?.Invoke();
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) timer.Dispose();
        base.Dispose(disposing);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor;
        using (var side = new SolidBrush(Ui.Side)) g.FillRectangle(side, 0, 0, w, 44);
        using var line = new Pen(Ui.Line);
        g.DrawLine(line, 0, 44, w, 44);
        Ui.Logo(g, 16, 10, 24);
        Ui.Write(g, "Axiom Package Priority (A.P.P.)", 48, 11, 16, Ui.Text, true);
        using (var text = new SolidBrush(Ui.Text)) g.DrawString(Body, Ui.Font(15), text, bodyBox);
        for (int i = 0; i < Math.Min(MaxRows, Rows.Count); i++)
        {
            var leak = Rows[i];
            float y = rowsTop + i * Row;
            g.DrawLine(line, 24, y, w - 24, y);
            Ui.Fit(g, leak.Name, new RectangleF(24, y + 4, Wide - 280, 22), 15, Ui.Text, true);
            Ui.Fit(g, $"{leak.PrivateMB:N0} MB RAM  •  closed {leak.Closed:HH:mm}", new RectangleF(24, y + 24, Wide - 280, 18), 13, Ui.Muted);
        }
        string more = Rows.Count > MaxRows ? $"  •  {Rows.Count - MaxRows} more on the Memory Leak Log page" : "";
        Ui.Fit(g, $"This window closes by itself in {Remaining} s{more}", new RectangleF(24, h - 34, w - 48, 22), 13, Ui.Muted);
        using var pen = new Pen(Color.FromArgb(150, Ui.Gold));
        using var border = Ui.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 8);
        g.DrawPath(pen, border);
    }
}
