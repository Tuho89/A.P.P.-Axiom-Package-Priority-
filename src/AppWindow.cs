using System.Numerics;

namespace AxiomPackagePriority;

sealed class AppWindow : Form
{
    const float CompactW = 560, CompactH = 300, FullW = 1240, FullH = 860;
    static readonly string[] Pages = ["Dashboard", "GPU", "Memory", "Memory Leak Log", "Settings", "Games", "About"];
    static readonly char[] PageGlyphs = [Ui.Home, Ui.Bolt, Ui.Chart, Ui.Leak, Ui.Gear, Ui.Game, Ui.Info];

    readonly Func<List<LauncherEntry>> launchers;
    readonly Action<List<LauncherEntry>> save;
    readonly Action reload;
    readonly string version;
    readonly DateTime started;
    readonly List<(RectangleF Rect, Action Act)> targets = [];
    readonly Dictionary<string, Bitmap?> icons = new(StringComparer.OrdinalIgnoreCase);
    readonly AboutPage aboutPage;
    readonly GpuPage gpuPage = new() { Visible = false };
    readonly MemoryPage memoryPage = new() { Visible = false };
    readonly LeaksPage leaksPage = new() { Visible = false };
    readonly GamesPage gamesPage;
    SettingsWindow? settingsPage;
    string page = "Dashboard";
    UiState? state;
    float headerHeight = 44;

    public AppWindow(Func<List<LauncherEntry>> launchers, Action<List<LauncherEntry>> save, Action reload, string version)
    {
        (this.launchers, this.save, this.reload, this.version, started) = (launchers, save, reload, version, DateTime.Now);
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Ui.Back;
        Text = "Axiom Package Priority";
        StartPosition = FormStartPosition.Manual;
        float s = DeviceDpi / 96f;
        MinimumSize = new Size((int)(CompactW * s), (int)(CompactH * s));
        MaximumSize = new Size((int)(FullW * s), (int)(FullH * s));
        Size = MinimumSize;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Top + 16);
        aboutPage = new AboutPage(version) { Visible = false };
        gamesPage = new GamesPage(ExeIcon) { Visible = false };
        gamesPage.SolidifiedOpened += game => SolidifiedOpened?.Invoke(game);
        Controls.AddRange([gpuPage, memoryPage, leaksPage, gamesPage, aboutPage]);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08000000 | 0x00000080;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2;
        Native.DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
    }

    public void SetState(UiState next)
    {
        state = next;
        Invalidate();
    }

    public string CurrentPage => page;

    public void SetGpu(GpuReading? gpu, string missing, string driver, string curve, IReadOnlyList<GpuProcess> processes, string scheduling, string gameMode) =>
        gpuPage.SetData(gpu, missing, driver, curve, processes, scheduling, gameMode);

    public void SetMemory(MemoryReading memory, IReadOnlyList<ProcessMemory> processes) => memoryPage.SetData(memory, processes);

    public void SetGames(IReadOnlyList<GameTile> games) => gamesPage.SetData(games);

    public LeaksPage LeaksPage => leaksPage;

    public void SetLeaks(LeakMode mode, IReadOnlyList<LeakProgram> found, IReadOnlyList<string> exclusions, IReadOnlyList<LeakEvent> events) => leaksPage.SetData(mode, found, exclusions, events);

    public event Action<string>? GameOpened
    {
        add => gamesPage.Opened += value;
        remove => gamesPage.Opened -= value;
    }

    public event Action? GameAddRequested
    {
        add => gamesPage.AddRequested += value;
        remove => gamesPage.AddRequested -= value;
    }

    public event Action<string>? SolidifiedOpened;

    public void ShowPage(string name)
    {
        if (name != "Dashboard" && IsCompact)
        {
            Size = MaximumSize;
            KeepOnScreen();
        }
        page = name;
        if (name == "Settings" && settingsPage == null)
        {
            var form = new SettingsWindow(launchers()) { TopLevel = false, FormBorderStyle = FormBorderStyle.None };
            form.FormClosed += (_, _) =>
            {
                if (form.DialogResult == DialogResult.OK) save(form.Launchers);
                settingsPage = null;
                page = "Dashboard";
                Place();
                Invalidate();
            };
            settingsPage = form;
            Controls.Add(form);
            form.Show();
        }
        Place();
        Invalidate();
    }

    float Factor => DeviceDpi / 96f;
    bool IsCompact => ClientSize.Width / Factor < 780 || ClientSize.Height / Factor < 470;
    bool IsFull => ClientSize.Width / Factor >= 1120 && ClientSize.Height / Factor >= 780;

    RectangleF Content()
    {
        float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor;
        return IsFull ? new RectangleF(256, 64, w - 272, h - 80) : new RectangleF(16, 68, w - 32, h - 84);
    }

    void Place()
    {
        if (IsCompact && page != "Dashboard")
        {
            settingsPage?.Close();
            page = "Dashboard";
        }
        var r = Content();
        var bounds = Rectangle.Round(new RectangleF(r.X * Factor, r.Y * Factor, r.Width * Factor, r.Height * Factor));
        foreach (var (control, name) in new (Control? Control, string Name)[] { (gpuPage, "GPU"), (memoryPage, "Memory"), (leaksPage, "Memory Leak Log"), (settingsPage, "Settings"), (gamesPage, "Games"), (aboutPage, "About") })
        {
            if (control == null) continue;
            control.Bounds = bounds;
            control.Visible = page == name;
        }
    }

    void KeepOnScreen()
    {
        var area = Screen.FromControl(this).WorkingArea;
        Location = new Point(Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    void Toggle()
    {
        Size = Width < MaximumSize.Width || Height < MaximumSize.Height ? MaximumSize : MinimumSize;
        KeepOnScreen();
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
            if (hit == 1 && logical.Y < headerHeight && !targets.Any(target => target.Rect.Contains(logical))) hit = 2;
            m.Result = hit;
            return;
        }
        if (m.Msg == 0xA3)
        {
            Toggle();
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var p = new PointF(e.X / Factor, e.Y / Factor);
        foreach (var (rect, act) in targets.ToList())
            if (rect.Contains(p))
            {
                act();
                return;
            }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float w = ClientSize.Width / Factor, h = ClientSize.Height / Factor;
        targets.Clear();
        if (IsCompact) Compact(g, w, h);
        else
        {
            Header(g, w, IsFull);
            if (IsFull) Sidebar(g, new RectangleF(0, 48, 240, h - 48));
            if (page == "Dashboard") Rows(g, Content());
        }
        using var pen = new Pen(Color.FromArgb(150, Ui.Gold));
        using var border = Ui.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 8);
        g.DrawPath(pen, border);
    }

    void Button(Graphics g, RectangleF r, char glyph, float size, Color color, Action act)
    {
        Ui.Glyph(g, glyph, r.X + (r.Width - size * 1.2f) / 2, r.Y + (r.Height - size * 1.3f) / 2, size, color);
        targets.Add((r, act));
    }

    void Compact(Graphics g, float w, float h)
    {
        headerHeight = 44;
        var s = state;
        Ui.Logo(g, 16, 10, 24);
        Ui.Write(g, "Axiom Package Priority (A.P.P.)", 48, 11, 16, Ui.Text, true);
        Button(g, new RectangleF(w - 118, 6, 34, 32), Ui.Gear, 16, Ui.Muted, () => ShowPage("Settings"));
        Button(g, new RectangleF(w - 80, 6, 34, 32), Ui.Minimize, 13, Ui.Muted, Hide);
        Button(g, new RectangleF(w - 42, 6, 34, 32), Ui.Close, 13, Ui.Muted, Hide);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, 0, 44, w, 44);
        if (s == null) return;
        float extra = (h - CompactH) / 3;
        var saved = g.Save();
        g.TranslateTransform(0, extra);
        float left = w - 250;
        Ui.Glyph(g, Ui.Game, 18, 78, 40, Ui.Gold);
        Ui.Fit(g, s.Program, new RectangleF(84, 54, left - 96, 30), 20, Ui.Text, true);
        Ui.Fit(g, s.Active ? "Prioritized • " + s.Detail : s.Detail, new RectangleF(84, 84, left - 96, 22), 13, Ui.Gold);
        if (s.Learning)
            foreach (var (i, label, fraction) in new[] { (0, "CPU", s.Progress), (1, "GPU", s.GpuProgress) })
            {
                float top = 108 + 18 * i;
                Ui.Write(g, label, 84, top, 12, Ui.Muted);
                Ui.Bar(g, new RectangleF(116, top + 5, left - 182, 7), fraction, Ui.Gold);
                Ui.Write(g, $"{fraction * 100:0}%", left - 58, top - 1, 13, Ui.Text, true);
            }
        if (s.Solidified is string solid)
        {
            var pill = Ui.Pill(g, 84, 110, 26);
            targets.Add((pill with { Y = pill.Y + extra }, () => SolidifiedOpened?.Invoke(solid)));
        }
        float row = s.Learning || s.Solidified != null ? 147 : 111;
        Ui.Glyph(g, Ui.Clock, 84, row + 3, 12, Ui.Muted);
        Ui.Fit(g, s.Learning ? $"Cycle {s.Cycle} / {Learning.Cycles} • {s.Live}" : s.Active ? s.Live : "Waiting for a game or listed program", new RectangleF(102, row - 3, left - 114, 22), 13, Ui.Muted);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, left, 58, left, 160);
        Ui.Center(g, "CPU Load", left + 64, 66, 13, Ui.Muted);
        Ui.Center(g, "GPU Load", left + 182, 66, 13, Ui.Muted);
        Ui.Ring(g, left + 64, 122, 34, 6, s.Cpu, Ui.Gold, 18);
        Ui.Ring(g, left + 182, 122, 34, 6, s.Gpu, Ui.Gold, 18);
        g.TranslateTransform(0, extra);
        var strip = new RectangleF(16, 176, w - 32, 56);
        Ui.Box(g, strip, Color.FromArgb(20, 20, 24), Ui.Line, 10);
        float third = strip.Width / 3;
        Ui.Chip(g, strip.X + 14, strip.Y + 12, 32, Ui.Gold);
        Strip(g, strip.X + 56, strip.Y, third - 60, "Assigned", Ui.Range(s.Assigned), Ui.Gold);
        Ui.Glyph(g, Ui.Apps, strip.X + third + 14, strip.Y + 16, 22, Ui.Blue);
        Strip(g, strip.X + third + 50, strip.Y, third - 56, "Free", Ui.Range(s.Free), Ui.Blue);
        Ui.Glyph(g, Ui.Pause, strip.X + 2 * third + 14, strip.Y + 16, 22, Ui.Muted);
        Strip(g, strip.X + 2 * third + 50, strip.Y, third - 56, "Parked", Ui.Range(s.Parked), Ui.Muted);
        using (var line = new Pen(Ui.Line))
        {
            g.DrawLine(line, strip.X + third, strip.Y + 10, strip.X + third, strip.Bottom - 10);
            g.DrawLine(line, strip.X + 2 * third, strip.Y + 10, strip.X + 2 * third, strip.Bottom - 10);
            g.TranslateTransform(0, extra);
            g.DrawLine(line, 0, 244, w, 244);
        }
        using (var dot = new SolidBrush(s.Ok ? Ui.Green : Ui.Gold)) g.FillEllipse(dot, 20, 266, 12, 12);
        Ui.Write(g, s.Status, 40, 260, 15, s.Ok ? Ui.Green : Ui.Gold, true);
        Ui.Glyph(g, Ui.Bars, 180, 264, 14, Ui.Muted);
        Ui.Write(g, "v" + version, 202, 261, 14, Ui.Muted);
        var settings = new RectangleF(w - 140, 252, 124, 36);
        Ui.Box(g, settings, Ui.Back, Ui.Gold, 10);
        Ui.Glyph(g, Ui.Gear, settings.X + 14, settings.Y + 10, 15, Ui.Text);
        Ui.Write(g, "Settings", settings.X + 40, settings.Y + 8, 15, Ui.Text);
        g.Restore(saved);
        targets.Add((new RectangleF(settings.X, settings.Y + 3 * extra, settings.Width, settings.Height), () => ShowPage("Settings")));
    }

    static void Strip(Graphics g, float x, float y, float width, string label, string range, Color color)
    {
        Ui.Write(g, label, x, y + 6, 13, Ui.Muted);
        Ui.Fit(g, range, new RectangleF(x, y + 24, width, 26), 19, color, true);
    }

    void Header(Graphics g, float w, bool full)
    {
        headerHeight = full ? 48 : 52;
        using (var side = new SolidBrush(Ui.Side)) g.FillRectangle(side, 0, 0, w, headerHeight);
        Ui.Logo(g, 16, 12, 26);
        Ui.Write(g, "Axiom Package Priority (A.P.P.)", 52, 13, 17, Ui.Text, true);
        float x = w - 138;
        Button(g, new RectangleF(x, 0, 46, headerHeight), Ui.Minimize, 12, Ui.Muted, Hide);
        Button(g, new RectangleF(x + 46, 0, 46, headerHeight), '', 12, Ui.Muted, Toggle);
        Button(g, new RectangleF(x + 92, 0, 46, headerHeight), Ui.Close, 12, Ui.Muted, Hide);
        if (!full)
            for (int i = Pages.Length - 1; i >= 0; i--)
            {
                string name = Pages[i];
                x -= 44;
                Button(g, new RectangleF(x, 6, 40, 40), PageGlyphs[i], 17, page == name ? Ui.Gold : Ui.Muted, () => ShowPage(name));
            }
        using var line = new Pen(Ui.Line);
        g.DrawLine(line, 0, headerHeight, w, headerHeight);
    }

    void Sidebar(Graphics g, RectangleF r)
    {
        using (var side = new SolidBrush(Ui.Side)) g.FillRectangle(side, r);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, r.Right, r.Y, r.Right, r.Bottom);
        Ui.Logo(g, r.X + 72, r.Y + 26, 96);
        Ui.Center(g, "A X I O M", r.X + 120, r.Y + 146, 30, Ui.Gold, true);
        Ui.Center(g, "PACKAGE PRIORITY", r.X + 120, r.Y + 176, 14, Ui.Gold);
        Ui.Center(g, "(A.P.P.)", r.X + 120, r.Y + 198, 14, Ui.Gold);
        for (int i = 0; i < Pages.Length; i++)
        {
            string name = Pages[i];
            var item = new RectangleF(r.X, r.Y + 228 + i * 58, r.Width, 52);
            bool on = page == name;
            if (on)
            {
                using var fill = new System.Drawing.Drawing2D.LinearGradientBrush(item, Color.FromArgb(110, Ui.Gold), Color.FromArgb(0, Ui.Gold), 0f);
                g.FillRectangle(fill, item);
                using var accent = new SolidBrush(Ui.Gold);
                g.FillRectangle(accent, item.X, item.Y, 4, item.Height);
            }
            Ui.Glyph(g, PageGlyphs[i], item.X + 30, item.Y + 15, 20, on ? Ui.Gold : Ui.Muted);
            Ui.Fit(g, name, new RectangleF(item.X + 70, item.Y + 2, item.Width - 78, item.Height - 4), 19, on ? Ui.Gold : Ui.Text, on);
            targets.Add((item, () => ShowPage(name)));
        }
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, r.X + 24, r.Bottom - 84, r.Right - 24, r.Bottom - 84);
        using (var dot = new SolidBrush(Ui.Green)) g.FillEllipse(dot, r.X + 30, r.Bottom - 62, 12, 12);
        Ui.Write(g, "Running", r.X + 50, r.Bottom - 67, 16, Ui.Green);
        Ui.Write(g, $"Started at {started:HH:mm}", r.X + 50, r.Bottom - 42, 13, Ui.Muted);
    }

    void Rows(Graphics g, RectangleF r)
    {
        if (state == null) return;
        const float gap = 14;
        float[] heights = [112, 236, 196, 172];
        int count = 1;
        float used = heights[0];
        while (count < heights.Length && used + gap + heights[count] <= r.Height + 1) used += gap + heights[count++];
        float stretch = count > 1 ? (r.Height - used) / heights[1..count].Sum() : 0;
        float y = r.Y;
        for (int row = 0; row < count; row++)
        {
            var band = new RectangleF(r.X, y, r.Width, row == 0 ? heights[0] : heights[row] * (1 + stretch));
            float half = (band.Width - gap) / 2;
            if (row == 0)
            {
                float card = Math.Min(290, band.Width / 3.3f);
                Status(g, new RectangleF(band.X, band.Y, band.Width - 2 * card - 2 * gap, band.Height));
                LoadCard(g, new RectangleF(band.Right - 2 * card - gap, band.Y, card, band.Height), "CPU Load", state.Cpu, state.CpuHistory, Ui.Green, true);
                LoadCard(g, new RectangleF(band.Right - card, band.Y, card, band.Height), "GPU Load", state.Gpu, state.GpuHistory, Ui.Blue, false);
            }
            else if (row == 1)
            {
                ProgramPanel(g, new RectangleF(band.X, band.Y, half, band.Height));
                LayoutPanel(g, new RectangleF(band.X + half + gap, band.Y, half, band.Height));
            }
            else if (row == 2)
            {
                SystemPanel(g, new RectangleF(band.X, band.Y, half, band.Height));
                ProcessPanel(g, new RectangleF(band.X + half + gap, band.Y, half, band.Height));
            }
            else
            {
                float chart = band.Width * 0.6f;
                LearningPanel(g, new RectangleF(band.X, band.Y, chart, band.Height));
                ActionsPanel(g, new RectangleF(band.X + chart + gap, band.Y, band.Width - chart - gap, band.Height));
            }
            y += band.Height + gap;
        }
    }

    static RectangleF Titled(Graphics g, RectangleF r, Action<float, float> icon, string title)
    {
        Ui.Box(g, r, Ui.Panel, Ui.Line, 10);
        icon(r.X + 16, r.Y + 12);
        Ui.Write(g, title, r.X + 50, r.Y + 13, 17, Ui.Gold, true);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, r.X, r.Y + 46, r.Right, r.Y + 46);
        return new RectangleF(r.X + 18, r.Y + 58, r.Width - 36, r.Height - 68);
    }

    void Status(Graphics g, RectangleF r)
    {
        var s = state!;
        var color = s.Ok ? Ui.Green : Ui.Gold;
        using (var pen = new Pen(color, 4)) g.DrawEllipse(pen, r.X + 12, r.Y + 18, 74, 74);
        Ui.Glyph(g, Ui.Check, r.X + 31, r.Y + 39, 30, color);
        Ui.Fit(g, s.Status, new RectangleF(r.X + 110, r.Y + 20, r.Width - 120, 42), 32, Ui.Text, true);
        Ui.Fit(g, s.StatusDetail, new RectangleF(r.X + 112, r.Y + 62, r.Width - 120, 28), 17, Ui.Muted);
    }

    static void LoadCard(Graphics g, RectangleF r, string label, double? value, double[] history, Color line, bool cpu)
    {
        Ui.Box(g, r, Ui.Panel, Ui.Line, 10);
        if (cpu) Ui.Chip(g, r.X + 16, r.Y + 30, 48, Ui.Gold);
        else Gpu(g, r.X + 16, r.Y + 34, 48, Ui.Gold);
        Ui.Write(g, label, r.X + 78, r.Y + 20, 16, Ui.Muted);
        Ui.Write(g, value is double v ? $"{v:0}%" : "–", r.X + 76, r.Y + 44, 32, Ui.Text, true);
        float start = r.X + 84 + g.MeasureString("100%", Ui.Font(32, true)).Width;
        Ui.Spark(g, new RectangleF(start, r.Y + r.Height * 0.48f, r.Right - 14 - start, r.Height * 0.36f), history, line);
    }

    static void Gpu(Graphics g, float x, float y, float size, Color color)
    {
        using var pen = new Pen(color, 2.5f);
        using (var body = Ui.Rounded(new RectangleF(x + 2, y + 6, size - 4, size * 0.55f), 5)) g.DrawPath(pen, body);
        g.DrawEllipse(pen, x + size * 0.18f, y + size * 0.16f, size * 0.24f, size * 0.24f);
        g.DrawEllipse(pen, x + size * 0.56f, y + size * 0.16f, size * 0.24f, size * 0.24f);
        g.DrawLine(pen, x + size * 0.2f, y + 6 + size * 0.55f, x + size * 0.2f, y + 10 + size * 0.62f);
    }

    Bitmap? ExeIcon(string? path)
    {
        if (path == null) return null;
        if (icons.TryGetValue(path, out var cached)) return cached;
        Bitmap? bitmap = null;
        try
        {
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, 128) ?? System.Drawing.Icon.ExtractAssociatedIcon(path);
            bitmap = icon?.ToBitmap();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            bitmap = null;
        }
        return icons[path] = bitmap;
    }

    void ProgramPanel(Graphics g, RectangleF r)
    {
        var s = state!;
        var inner = Titled(g, r, (x, y) => Ui.Glyph(g, Ui.Game, x, y + 2, 22, Ui.Gold), "Prioritized Program");
        var iconBox = new RectangleF(inner.X, inner.Y + 8, 96, 96);
        if (ExeIcon(s.ProgramPath) is Bitmap bitmap) g.DrawImage(bitmap, iconBox);
        else
        {
            using (var pen = new Pen(Ui.Gold, 3)) g.DrawEllipse(pen, iconBox);
            Ui.Glyph(g, Ui.Game, iconBox.X + 24, iconBox.Y + 28, 38, Ui.Gold);
        }
        float x = inner.X + 118, width = inner.Right - x;
        Ui.Fit(g, s.Program, new RectangleF(x, inner.Y + 4, width, 34), 24, Ui.Text, true);
        Ui.Fit(g, s.Detail, new RectangleF(x, inner.Y + 40, width, 26), 17, Ui.Muted);
        if (s.Learning)
            foreach (var (i, label, fraction) in new[] { (0, "CPU", s.Progress), (1, "GPU", s.GpuProgress) })
            {
                float top = inner.Y + 72 + 26 * i;
                Ui.Write(g, label, x, top, 15, Ui.Muted);
                Ui.Bar(g, new RectangleF(x + 46, top + 6, width - 106, 10), fraction, Ui.Gold);
                Ui.Write(g, $"{fraction * 100:0}%", inner.Right - 50, top - 1, 16, Ui.Text, true);
            }
        if (s.Solidified is string solid)
        {
            var pill = Ui.Pill(g, x, inner.Y + 74, 30);
            targets.Add((pill, () => SolidifiedOpened?.Invoke(solid)));
        }
        float line = s.Learning || s.Solidified != null ? inner.Y + 126 : inner.Y + 74;
        Ui.Glyph(g, Ui.Clock, x, line + 8, 15, Ui.Muted);
        Ui.Fit(g, s.Learning ? $"Cycle {s.Cycle} / {Learning.Cycles}  •  ≥ 1h per cycle  •  {s.Live}" : s.Active ? s.Live : "Waiting for a game or listed program", new RectangleF(x + 24, line, width - 24, 30), 15, Ui.Muted);
    }

    void LayoutPanel(Graphics g, RectangleF r)
    {
        var s = state!;
        var inner = Titled(g, r, (x, y) => Ui.Chip(g, x - 2, y - 2, 28, Ui.Gold), "CPU Threads Layout");
        int count = BitOperations.PopCount(s.All), columns = Math.Min(12, count), rows = (count + columns - 1) / columns;
        float legend = Math.Min(200, inner.Width * 0.42f), grid = inner.Width - legend - 16;
        float size = Math.Min(28, Math.Min((grid - (columns - 1) * 6) / columns, (inner.Height - (rows - 1) * 6) / rows));
        for (int i = 0; i < count; i++)
        {
            ulong bit = 1UL << i;
            var color = (s.Parked & bit) != 0 ? Ui.Gray : (s.Assigned & bit) != 0 ? Ui.Gold : (s.Free & bit) != 0 ? Ui.Blue : Ui.Line;
            using var brush = new SolidBrush(color);
            using var path = Ui.Rounded(new RectangleF(inner.X + i % columns * (size + 6), inner.Y + 8 + i / columns * (size + 6), size, size), 4);
            g.FillPath(brush, path);
        }
        float lx = inner.Right - legend;
        Legend(g, lx, inner.Y + 2, legend, Ui.Gold, s.Active ? "Prioritized" : "Prioritized (none)", "Threads " + Ui.Range(s.Assigned));
        Legend(g, lx, inner.Y + 52, legend, Ui.Blue, "Other processes", "Threads " + Ui.Range(s.Free));
        Legend(g, lx, inner.Y + 102, legend, Ui.Gray, "Parked", s.Parked == 0 ? "none" : "Threads " + Ui.Range(s.Parked));
    }

    static void Legend(Graphics g, float x, float y, float width, Color color, string label, string detail)
    {
        using (var dot = new SolidBrush(color)) g.FillEllipse(dot, x, y + 6, 14, 14);
        Ui.Fit(g, label, new RectangleF(x + 24, y, width - 24, 26), 16, Ui.Text);
        Ui.Fit(g, detail, new RectangleF(x + 24, y + 22, width - 24, 22), 14, Ui.Muted);
    }

    void SystemPanel(Graphics g, RectangleF r)
    {
        var s = state!;
        var inner = Titled(g, r, (x, y) => Ui.Glyph(g, Ui.Bars, x, y + 2, 20, Ui.Gold), "System Info");
        (string, string)[] rows = [("CPU", s.CpuName), ("", s.Layout), ("L3 Cache", s.Cache), ("Power Plan", s.Plan), ("Core Parking", s.Parking)];
        for (int i = 0; i < rows.Length; i++)
        {
            Ui.Write(g, rows[i].Item1, inner.X, inner.Y + i * 25, 15, Ui.Text);
            Ui.Fit(g, rows[i].Item2, new RectangleF(inner.X + 150, inner.Y + i * 25, inner.Width - 150, 22), 15, rows[i].Item1 == "" ? Ui.Muted : Ui.Text);
        }
    }

    void ProcessPanel(Graphics g, RectangleF r)
    {
        var s = state!;
        var inner = Titled(g, r, (x, y) => Ui.Glyph(g, Ui.List, x, y + 2, 20, Ui.Gold), "Process Overview");
        for (int i = 0; i < s.Top.Length && i < 4; i++)
        {
            var (name, percent, path, mine) = s.Top[i];
            float y = inner.Y + i * 31;
            if (ExeIcon(path) is Bitmap bitmap) g.DrawImage(bitmap, inner.X, y + 2, 20, 20);
            else Ui.Glyph(g, Ui.Apps, inner.X + 2, y + 4, 15, Ui.Muted);
            Ui.Fit(g, name, new RectangleF(inner.X + 32, y, inner.Width * 0.5f - 32, 24), 15, mine ? Ui.Gold : Ui.Text);
            Ui.Write(g, $"{percent:0}%", inner.X + inner.Width * 0.52f, y + 1, 15, mine ? Ui.Gold : Ui.Text);
            Ui.Bar(g, new RectangleF(inner.X + inner.Width * 0.66f, y + 8, inner.Width * 0.34f, 8), percent / 100, mine ? Ui.Gold : Ui.Muted);
        }
    }

    void LearningPanel(Graphics g, RectangleF r)
    {
        var s = state!;
        var inner = Titled(g, r, (x, y) => Ui.Glyph(g, Ui.Chart, x, y + 2, 20, Ui.Gold), "Learning Progress");
        var plot = new RectangleF(inner.X + 44, inner.Y + 4, inner.Width - 54, inner.Height - 30);
        using (var grid = new Pen(Ui.Line))
            foreach (var (label, f) in new[] { ("100%", 0f), ("50%", 0.5f), ("0%", 1f) })
            {
                float y = plot.Y + plot.Height * f;
                g.DrawLine(grid, plot.X, y, plot.Right, y);
                Ui.Write(g, label, inner.X, y - 9, 13, Ui.Muted);
            }
        for (int i = 0; i < Learning.Cycles; i++)
            Ui.Center(g, (i + 1).ToString(), plot.X + plot.Width * i / (Learning.Cycles - 1), plot.Bottom + 14, 13, Ui.Muted);
        if (s.CycleScores.Length == 0)
        {
            Ui.Center(g, s.Learning ? "No finished cycle yet" : "No game is learning", plot.X + plot.Width / 2, plot.Y + plot.Height / 2, 15, Ui.Muted);
            return;
        }
        double best = s.CycleScores.Max();
        var points = s.CycleScores.Select((v, i) => new PointF(plot.X + plot.Width * i / (Learning.Cycles - 1), plot.Bottom - plot.Height * (float)(best > 0 ? v / best : 0))).ToArray();
        using (var pen = new Pen(Ui.Gold, 2.5f)) if (points.Length > 1) g.DrawLines(pen, points);
        using var dot = new SolidBrush(Ui.Gold);
        foreach (var p in points) g.FillEllipse(dot, p.X - 5, p.Y - 5, 10, 10);
    }

    void ActionsPanel(Graphics g, RectangleF r)
    {
        var inner = Titled(g, r, (x, y) => Ui.Glyph(g, Ui.Bolt, x, y + 2, 20, Ui.Gold), "Quick Actions");
        (char Glyph, string Text, Action Act)[] actions = [(Ui.Gear, "Open\nSettings", () => ShowPage("Settings")), (Ui.Game, "Open\nGames", () => ShowPage("Games")), (Ui.Refresh, "Reload\nSettings", reload)];
        float width = (inner.Width - 2 * 12) / 3;
        for (int i = 0; i < actions.Length; i++)
        {
            var box = new RectangleF(inner.X + i * (width + 12), inner.Y, width, inner.Height);
            Ui.Box(g, box, Color.FromArgb(28, 28, 33), Ui.Line, 8);
            Ui.Glyph(g, actions[i].Glyph, box.X + box.Width / 2 - 12, box.Y + 10, 20, Ui.Text);
            Ui.Center(g, actions[i].Text, box.X + box.Width / 2, box.Y + box.Height * 0.66f, 15, Ui.Text);
            targets.Add((box, actions[i].Act));
        }
    }
}
