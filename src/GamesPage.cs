namespace AxiomPackagePriority;

sealed record GameTile(string Name, string? Exe, string Mode, string Played, double Progress, double GpuProgress, string Cycle, bool Solidified, bool Reports, (string Title, (string Label, string Value)[] Rows)[] Sections);

sealed class GamesPage : ScrollableControl
{
    const float Gap = 14, MinWidth = 440, Label = 112, Row = 21, Header = 140, TilesTop = 46;

    readonly Func<string?, Bitmap?> icon;
    readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(RectangleF Rect, Action Act)> targets = [];
    List<GameTile> tiles = [];

    public event Action<string>? Opened;
    public event Action<string>? SolidifiedOpened;
    public event Action? AddRequested;

    public GamesPage(Func<string?, Bitmap?> icon)
    {
        this.icon = icon;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScroll = true;
        BackColor = Ui.Back;
    }

    public void SetData(IReadOnlyList<GameTile> games)
    {
        tiles = [.. games];
        Arrange();
        Invalidate();
    }

    public bool Expanded(string game) => expanded.Contains(game);

    public static (Session Session, SessionStats Stats, string? Exe) Last(Session session) =>
        (session with { Rows = [], Events = [] }, Analysis.Analyze(session).Stats,
            session.Rows.Select(r => r.Program?.Name).OfType<string>().GroupBy(n => n, StringComparer.OrdinalIgnoreCase).MaxBy(n => n.Count())?.Key);

    public static List<GameTile> Tiles(Learning learning, GpuStore store, IEnumerable<LauncherEntry> launchers, IReadOnlyDictionary<string, (Session Session, SessionStats Stats, string? Exe)> newest, Func<string, int> kept)
    {
        var entries = launchers.SelectMany(l => l.Games).ToList();
        var manual = launchers.Where(l => l.Name == Launchers.Manual).SelectMany(l => l.Games).Select(g => g.Name);
        return [.. learning.Games.Concat(store.Games.Keys).Concat(newest.Keys).Concat(manual).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(name => newest.TryGetValue(name, out var n) ? n.Session.End : DateTime.MinValue).ThenBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name =>
            {
                bool played = newest.TryGetValue(name, out var last);
                string? exe = played && last.Exe != null ? entries.Where(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).SelectMany(g => g.Exes).FirstOrDefault(e => Path.GetFileName(e).Equals(last.Exe, StringComparison.OrdinalIgnoreCase)) : null;
                return Tile(name, exe, learning, store.Games.GetValueOrDefault(name), kept(name), played ? last.Session : null, played ? last.Stats : null);
            })];
    }

    public static GameTile Tile(string name, string? exe, Learning learning, GpuGame? gpu, int sessions, Session? last, SessionStats? stats)
    {
        var cpu = learning.State(name);
        var card = learning.GpuState(name);
        var counted = learning.Counted(name);
        var (progress, gpuProgress) = learning.Progress(name);
        string cycle = cpu.Done ? $"Learned in {Learning.Cycles} cycles" : $"Learning cycle {cpu.Cycle} of {Learning.Cycles}  •  {counted.TotalMinutes:0} of {Learning.CycleLength.TotalMinutes:0} min";
        var profiles = gpu?.Profiles ?? [];
        string Settings(int i) => i >= profiles.Count ? "–" : $"{profiles[i].PowerW:0} W" + (profiles[i].CoreMHz is int core ? $", core {core:+0;-0;0} MHz" : "") +
            (profiles[i].MemoryMHz is int memory ? $", memory {memory:+0;-0;0} MHz" : "") + (profiles[i].UndervoltMHz is int undervolt ? $", undervolt within {undervolt} MHz" : "");
        string Scores(string[] names, double[] scores) => string.Join("   ", names.Select((n, i) => $"{n} {Number(scores[i], "0.0")}"));
        string learned = cpu.Done ? " (learned)" : $" (cycle {cpu.Cycle})";
        string gpuProfile = cpu.Done && !card.Done ? $"not learned, {card.Missed} cycles ran without their profile" : $"{GpuTuner.Names[card.Candidate]}: {Settings(card.Candidate)}{learned}";
        (string, string)[] lastRows = last == null || stats == null ? [("", "No session recorded")] :
        [
            ("When", $"{last.Start:ddd d MMM HH:mm}–{last.End:HH:mm}  •  cycle {last.Cycle}  •  {Mode(last.Mode)}"),
            ("FPS", $"{Number(stats.AverageFps, "0.0")} average  •  {Number(stats.MedianFps, "0.0")} median  •  {Number(100 * stats.GpuBoundShare, "0")}% GPU-bound"),
        ];
        return new GameTile(name, exe, Mode(gpu?.Mode ?? GpuMode.Analysis),
            last == null ? "No session recorded" : $"Last played {last.End:ddd d MMM HH:mm}  •  {sessions} session{(sessions == 1 ? "" : "s")} kept", progress, gpuProgress, cycle, cpu.Done, last != null,
            [
                ("PROGRESS", [("CPU starts", Scores(Learning.Starts, cpu.Scores)), ("GPU profiles", Scores(GpuTuner.Names, card.Scores))]),
                ("PROFILE", [("CPU start", Learning.Starts[cpu.Candidate] + learned), ("GPU profile", gpuProfile)]),
                ("FINE-TUNING", [
                    .. Enumerable.Range(0, GpuTuner.Names.Length).Select(i => ((i == card.Candidate && (!cpu.Done || card.Done) ? "● " : "") + GpuTuner.Names[i], Settings(i))),
                    ("Power need", gpu?.NeedW is double need ? $"{need:0} W, the most drawn as found" : "–"),
                    ("Sessions", gpu == null ? $"{sessions} kept" : $"{sessions} kept, {gpu.Clean.Count} clean, {gpu.Crashes.Count} with a crash"),
                ]),
                ("LAST SESSION", lastRows),
            ]);
    }

    static string Mode(GpuMode mode) => mode switch { GpuMode.ReportPerRun => "Report per run", GpuMode.Live => "Live adjustment", _ => "Analysis" };

    static string Number(double value, string format) => double.IsNaN(value) ? "–" : value.ToString(format);

    float TileHeight(GameTile t) => expanded.Contains(t.Name) ? Header + t.Sections.Sum(s => 34 + Row * s.Rows.Length) + (t.Reports ? 34 : 10) : Header;

    List<(RectangleF Rect, GameTile Tile)> Places(float width)
    {
        int columns = Math.Max(1, (int)((width + Gap) / (MinWidth + Gap)));
        float tile = (width - (columns - 1) * Gap) / columns;
        var bottoms = Enumerable.Repeat(TilesTop, columns).ToArray();
        var places = new List<(RectangleF, GameTile)>();
        for (int i = 0; i < tiles.Count; i++)
        {
            int c = i % columns;
            float height = TileHeight(tiles[i]);
            places.Add((new RectangleF(c * (tile + Gap), bottoms[c], tile, height), tiles[i]));
            bottoms[c] += height + Gap;
        }
        return places;
    }

    float Factor => DeviceDpi / 96f;

    void Arrange()
    {
        var places = Places(ClientSize.Width / Factor - 2);
        var size = new Size(0, (int)Math.Ceiling(((places.Count == 0 ? TilesTop : places.Max(p => p.Rect.Bottom)) + 2) * Factor));
        if (AutoScrollMinSize != size) AutoScrollMinSize = size;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Arrange();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        var p = new PointF((e.X - AutoScrollPosition.X) / Factor - 1, (e.Y - AutoScrollPosition.Y) / Factor - 1);
        foreach (var (rect, act) in targets.ToList())
            if (rect.Contains(p))
            {
                act();
                return;
            }
        foreach (var (rect, tile) in Places(ClientSize.Width / Factor - 2))
        {
            if (!rect.Contains(p)) continue;
            if (p.Y < rect.Y + Header)
            {
                if (!expanded.Remove(tile.Name)) expanded.Add(tile.Name);
                Arrange();
                Invalidate();
            }
            else if (tile.Reports) Opened?.Invoke(tile.Name);
            return;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = Ui.Prepare(e.Graphics, DeviceDpi);
        float width = ClientSize.Width / Factor - 2;
        g.TranslateTransform(AutoScrollPosition.X / Factor + 1, AutoScrollPosition.Y / Factor + 1);
        targets.Clear();
        const string add = "Add game";
        float button = g.MeasureString(add, Ui.Font(13, true)).Width + 28;
        var r = new RectangleF(width - button, 0, button, 32);
        Ui.Box(g, r, Ui.Gold, Ui.Gold, 6);
        Ui.Center(g, add, r.X + r.Width / 2, r.Y + r.Height / 2, 13, Color.Black, true);
        targets.Add((r, () => AddRequested?.Invoke()));
        var places = Places(width);
        if (places.Count == 0) Ui.Center(g, "No game has been played yet", width / 2, TilesTop + 60, 16, Ui.Muted);
        foreach (var (rect, tile) in places) Draw(g, rect, tile);
    }

    void Draw(Graphics g, RectangleF r, GameTile t)
    {
        Ui.Box(g, r, Ui.Panel, Ui.Line, 10);
        if (icon(t.Exe) is Bitmap bitmap) g.DrawImage(bitmap, r.X + 16, r.Y + 16, 44, 44);
        else Ui.Glyph(g, Ui.Game, r.X + 18, r.Y + 22, 30, Ui.Gold);
        float chip = g.MeasureString(t.Mode, Ui.Font(13, true)).Width + 20;
        var mode = new RectangleF(r.Right - chip - 16, r.Y + 18, chip, 26);
        Ui.Box(g, mode, Ui.Back, Ui.Gold, 13);
        Ui.Center(g, t.Mode, mode.X + mode.Width / 2, mode.Y + mode.Height / 2, 13, Ui.Gold, true);
        Ui.Fit(g, t.Name, new RectangleF(r.X + 72, r.Y + 12, mode.X - r.X - 84, 30), 21, Ui.Text, true);
        Ui.Fit(g, t.Played, new RectangleF(r.X + 72, r.Y + 42, r.Width - 88, 22), 13, Ui.Muted);
        Ui.Fit(g, t.Cycle, new RectangleF(r.X + 16, r.Y + 70, r.Width - 92, 22), 14, Ui.Text, true);
        if (t.Solidified)
        {
            var pill = Ui.Pill(g, r.X + 16, r.Y + 98, 28);
            targets.Add((pill, () => SolidifiedOpened?.Invoke(t.Name)));
        }
        else
            foreach (var (i, label, fraction) in new[] { (0, "CPU", t.Progress), (1, "GPU", t.GpuProgress) })
            {
                float top = r.Y + 94 + 22 * i;
                Ui.Write(g, label, r.X + 16, top, 13, Ui.Muted);
                Ui.Bar(g, new RectangleF(r.X + 56, top + 5, r.Width - 132, 8), fraction, Ui.Gold);
                Ui.Write(g, $"{fraction * 100:0}%", r.Right - 64, top - 1, 14, Ui.Text, true);
            }
        if (!expanded.Contains(t.Name)) return;
        float y = r.Y + Header;
        using var line = new Pen(Ui.Line);
        foreach (var (title, rows) in t.Sections)
        {
            g.DrawLine(line, r.X + 16, y, r.Right - 16, y);
            Ui.Write(g, title, r.X + 16, y + 8, 12, Ui.Gold, true);
            y += 30;
            foreach (var (label, value) in rows)
            {
                Ui.Fit(g, label, new RectangleF(r.X + 16, y, Label - 8, Row), 13, label.StartsWith('●') ? Ui.Gold : Ui.Muted);
                Ui.Fit(g, value, new RectangleF(r.X + 16 + Label, y, r.Width - 32 - Label, Row), 13, Ui.Text);
                y += Row;
            }
            y += 4;
        }
        if (t.Reports)
        {
            const string open = "Open last session report  ›";
            Ui.Write(g, open, r.Right - 16 - g.MeasureString(open, Ui.Font(13, true)).Width, r.Bottom - 30, 13, Ui.Gold, true);
        }
    }
}
