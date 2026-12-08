using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Reflection;
using AxiomPackagePriority;

static class GamesPageTests
{
    public static void Run(Action<bool, string> check)
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "games_learned_test.json");
            File.WriteAllText(path, """
                {"Games":{
                "Sample Shooter":{"Scores":[152.53],"Gpu":[0],"Minutes":[],"Counted":"00:00:00","Minute":"00:00:00","Frames":0},
                "Wild Saga":{"Scores":[],"Gpu":[0],"Minutes":[78.9,79.4],"Counted":"00:21:40","Minute":"00:00:35","Frames":2603},
                "Done Game":{"Scores":[100,110,120,130,101,111,121,131,102,112,122,132],"Gpu":[0,1,2,0,1,2,0,1,2,0,1,2],"Minutes":[],"Counted":"00:00:00","Minute":"00:00:00","Frames":0},
                "Missed Game":{"Scores":[100,110,120,130,101,111,121,131,102,112,122,132],"Gpu":[0,1,2,0,1,-1,0,1,2,0,1,2],"Minutes":[],"Counted":"00:00:00","Minute":"00:00:00","Frames":0}},
                "Returners":[]}
                """);
            var learning = Learning.Load(path);
            File.Delete(path);
            var gpu = new GpuGame { Mode = GpuMode.Live, Profiles = [new(400, 400, null, null, null), new(400, 400, null, null, null), new(400, 400, 0, 0, null)], NeedW = 402.4, Clean = [new(400, 350, 184, 0)] };
            var session = new Session("Sample Shooter", new DateTime(2026, 10, 17, 18, 12, 20), new DateTime(2026, 10, 17, 20, 15, 52), 1, 0, 0, GpuMode.Analysis, [], []);
            var stats = new SessionStats(6120, 144.27, 8.6, 139, 0.884, 0.01, 0.03, 0.67, 0, 241.7, 402.4, 78, 2610, 11201, 6150, 41, 22.4, 9120, 212, 98);
            GameTile[] tiles = [GamesPage.Tile("Sample Shooter", null, learning, gpu, 1, session, stats), GamesPage.Tile("Wild Saga", null, learning, null, 0, null, null), GamesPage.Tile("Done Game", null, learning, null, 0, null, null)];
            string[] expected =
            [
                "Sample Shooter | Live adjustment | Last played Sat 17 Oct 20:15  •  1 session kept | 0.0833 | 0.0833 | Learning cycle 2 of 12  •  0 of 60 min | False | True | " +
                "PROGRESS: CPU starts=fastest 25% 152.5   fastest 50% –   75% –   no change –; GPU profiles=as found 152.5   efficient –   performance – | " +
                "PROFILE: CPU start=fastest 50% (cycle 2); GPU profile=efficient: 400 W (cycle 2) | " +
                "FINE-TUNING: as found=400 W; ● efficient=400 W; performance=400 W, core 0 MHz, memory 0 MHz; Power need=402 W, the most drawn as found; Sessions=1 kept, 1 clean, 0 with a crash | " +
                "LAST SESSION: When=Sat 17 Oct 18:12–20:15  •  cycle 1  •  Analysis; FPS=144.3 average  •  139.0 median  •  88% GPU-bound",
                "Wild Saga | Analysis | No session recorded | 0.0301 | 0.0301 | Learning cycle 1 of 12  •  22 of 60 min | False | False | " +
                "PROGRESS: CPU starts=fastest 25% –   fastest 50% –   75% –   no change –; GPU profiles=as found –   efficient –   performance – | " +
                "PROFILE: CPU start=fastest 25% (cycle 1); GPU profile=as found: – (cycle 1) | " +
                "FINE-TUNING: ● as found=–; efficient=–; performance=–; Power need=–; Sessions=0 kept | LAST SESSION: =No session recorded",
                "Done Game | Analysis | No session recorded | 1.0000 | 1.0000 | Learned in 12 cycles | True | False | " +
                "PROGRESS: CPU starts=fastest 25% 101.0   fastest 50% 111.0   75% 121.0   no change 131.0; GPU profiles=as found 116.5   efficient 116.0   performance 115.5 | " +
                "PROFILE: CPU start=no change (learned); GPU profile=as found: – (learned) | " +
                "FINE-TUNING: ● as found=–; efficient=–; performance=–; Power need=–; Sessions=0 kept | LAST SESSION: =No session recorded",
            ];
            for (int i = 0; i < tiles.Length; i++)
                check(Text(tiles[i]) == expected[i], $"games page tile {i + 1}: {Text(tiles[i])}");
            var missed = GamesPage.Tile("Missed Game", null, learning, null, 0, null, null);
            check(Text(missed) == "Missed Game | Analysis | No session recorded | 1.0000 | 0.9167 | Learned in 12 cycles | True | False | " +
                "PROGRESS: CPU starts=fastest 25% 101.0   fastest 50% 111.0   75% 121.0   no change 131.0; GPU profiles=as found 116.5   efficient 116.0   performance 120.0 | " +
                "PROFILE: CPU start=no change (learned); GPU profile=not learned, 1 cycles ran without their profile | " +
                "FINE-TUNING: as found=–; efficient=–; performance=–; Power need=–; Sessions=0 kept | LAST SESSION: =No session recorded",
                $"games page tile of a game whose CPU start is learned and whose GPU missed one cycle: {Text(missed)}");
            var memory = new ProcessMemory(4321, "Shooter.x64.exe", 3000, 6000, 0, 0, 0);
            var recorded = session with { Rows = [.. new[] { "Launcher.exe", "Shooter.x64.exe", "launcher.exe", "Shooter.x64.exe", "SHOOTER.X64.EXE" }.Select((n, i) => new SessionRow(100 + i, 180 + i, null, 1, 4, 2, null, memory with { Name = n }))] };
            var last = GamesPage.Last(recorded);
            check(last.Session.Rows.Count == 0 && last.Session.End == session.End && last.Stats.Seconds == 5 && last.Stats.AverageFps == 182 && last.Exe == "Shooter.x64.exe",
                $"last session kept for a tile: rows dropped ({last.Session.Rows.Count}), its statistics from all {last.Stats.Seconds} rows (average {last.Stats.AverageFps} FPS), the game's program the one with the most rows in any case: {last.Exe}");
            var store = new GpuStore();
            store.Games["Sample Shooter"] = gpu;
            store.Games["Store Only"] = new GpuGame();
            var newest = new Dictionary<string, (Session, SessionStats, string?)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Sample Shooter"] = last,
                ["Session Only"] = (session with { Program = "Session Only", End = new DateTime(2026, 10, 17, 12, 0, 0) }, stats, "missing.exe"),
            };
            LauncherEntry[] launchers = [new() { Name = "Steam", Games = [new() { Name = "Sample Shooter", Exes = [@"E:\Steam Games\steamapps\common\Sample Shooter\Tools\Launcher.exe", @"E:\Steam Games\steamapps\common\Sample Shooter\Shooter.x64.exe"] }] }];
            var listed = GamesPage.Tiles(learning, store, launchers, newest, game => game.Length);
            check(string.Join(" | ", listed.Select(t => $"{t.Name} {t.Exe ?? "-"} {t.Reports}")) == @"Sample Shooter E:\Steam Games\steamapps\common\Sample Shooter\Shooter.x64.exe True | Session Only - True | Done Game - False | Missed Game - False | Store Only - False | Wild Saga - False" &&
                listed[0].Played.EndsWith("14 sessions kept"),
                $"games page tiles: every game with learning, GPU data or a session, last played first then by name, the icon from the program the game ran as: {string.Join(" | ", listed.Select(t => $"{t.Name} {t.Exe ?? "-"} {t.Reports}"))}; {listed[0].Played}");
            LauncherEntry[] withManual =
            [
                .. launchers,
                new() { Name = "Epic", Games = [new() { Name = "Unplayed Launcher Game", InstallDir = @"X:\lib\Unplayed", Exes = [@"X:\lib\Unplayed\u.exe"], Confirmed = true }] },
                new() { Name = Launchers.Manual, Games = [new() { Name = "Hand Game", InstallDir = @"Y:\hand", Exes = [@"Y:\hand\h.exe"], Confirmed = true }] },
            ];
            var manualTiles = GamesPage.Tiles(learning, store, withManual, newest, game => 0);
            var hand = manualTiles.FirstOrDefault(t => t.Name == "Hand Game");
            check(string.Join(" | ", manualTiles.Select(t => t.Name)) == "Sample Shooter | Session Only | Done Game | Hand Game | Missed Game | Store Only | Wild Saga" &&
                hand is { Exe: null, Reports: false, Solidified: false, Played: "No session recorded", Cycle: "Learning cycle 1 of 12  •  0 of 60 min" },
                $"games page tiles: a game added by hand gets its tile before its first session, sorted by name among the unplayed; a launcher's game never played gets none: {string.Join(" | ", manualTiles.Select(t => t.Name))}; {hand?.Played}, {hand?.Cycle}");
            Exception? error = null;
            var paint = typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var mouseUp = typeof(Control).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                    foreach (var (w, h) in new[] { (748, 386), (968, 780) })
                    {
                        using var page = new GamesPage(_ => null) { Size = new Size(w, h) };
                        page.SetData(tiles);
                        using var picture = new Bitmap(w, h);
                        using (var g = Graphics.FromImage(picture))
                        {
                            g.Clear(page.BackColor);
                            paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
                        }
                        string file = Path.Combine(AppContext.BaseDirectory, $"games_page_{w}x{h}.png");
                        picture.Save(file, ImageFormat.Png);
                        check(!page.IsHandleCreated && File.Exists(file), $"games page {w}x{h} painted into a bitmap without a window: {file}");
                    }
                    Clicks(check, [.. tiles, missed], paint, mouseUp);
                    Window(check, paint, mouseUp);
                    Picker(check);
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) check(false, "games page pictures stopped by " + error.GetBaseException());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    static void Clicks(Action<bool, string> check, GameTile[] tiles, MethodInfo paint, MethodInfo mouseUp)
    {
        using var page = new GamesPage(_ => null);
        float f = page.DeviceDpi / 96f;
        page.Size = new Size((int)(968 * f), (int)(780 * f));
        page.SetData(tiles);
        var seen = new List<string>();
        page.Opened += name => seen.Add("report " + name);
        page.SolidifiedOpened += name => seen.Add("solidified " + name);
        page.AddRequested += () => seen.Add("add");
        using var picture = new Bitmap(page.Width, page.Height);
        void Paint()
        {
            using var g = Graphics.FromImage(picture);
            g.Clear(page.BackColor);
            paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, page.Width, page.Height))]);
        }
        Color At(float x, float y) => picture.GetPixel((int)Math.Round((x + 1) * f), (int)Math.Round((y + 1) * f));
        Paint();
        picture.Save(Path.Combine(AppContext.BaseDirectory, "games_page_columns.png"), ImageFormat.Png);
        Color[] found = [At(22, 312), At(300, 303), At(300, 149), At(512, 312), At(790, 149), At(962, 16)];
        Color[] wanted = [Ui.Gold, Ui.Panel, Ui.Line, Ui.Gold, Ui.Line, Ui.Gold];
        check(found.Select(c => c.ToArgb()).SequenceEqual(wanted.Select(c => c.ToArgb())),
            "games page in 2 columns: the two learned games (second tile of each column) show the gold Performance solidified pill where the others show their CPU and GPU bars, and no bar beside it; the gold Add game button at the top right: " +
            string.Join(", ", found.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}")));
        var states = new List<string>();
        void State() => states.Add(string.Concat(tiles.Select(t => page.Expanded(t.Name) ? "+" : "-")));
        State();
        (float X, float Y)[] clicks = [(600, 400), (100, 100), (100, 300), (600, 250), (600, 100), (600, 300), (560, 668), (100, 650), (100, 712), (930, 16), (480, 100), (100, 100), (100, 312), (400, 250), (100, 600)];
        for (int i = 0; i < clicks.Length; i++)
        {
            Paint();
            if (i == 4) picture.Save(Path.Combine(AppContext.BaseDirectory, "games_page_expanded.png"), ImageFormat.Png);
            mouseUp.Invoke(page, [new MouseEventArgs(MouseButtons.Left, 1, (int)(clicks[i].X * f), (int)(clicks[i].Y * f), 0)]);
            State();
        }
        check(string.Join(" ", states) == "---- ---- +--- +--- +--+ ++-+ ++-+ ++-+ ++++ ++++ ++++ ++++ -+++ -+++ -+-+ -+-+" &&
            seen.SequenceEqual(["report Sample Shooter", "solidified Missed Game", "solidified Done Game", "add", "solidified Done Game"]),
            "games page clicks, 2 columns (Sample Shooter above Done Game, Wild Saga above Missed Game): a tile's top part expands and collapses that tile alone; with Sample Shooter expanded, Missed Game in column 2 has not moved and expands at its place; " +
            "the expanded part opens the last report only with a session; each pill opens its own game where its tile is now, also after Done Game moved down and back up; Add game raises its request; the gap and the space below a collapsed tile do nothing: " +
            $"states {string.Join(" ", states)}; raised {string.Join(", ", seen)}");
    }

    static RectangleF PillAt(int dpi, float x, float y, float height)
    {
        using var scratch = new Bitmap(1, 1);
        using var g = Ui.Prepare(Graphics.FromImage(scratch), dpi);
        return Ui.Pill(g, x, y, height);
    }

    static void Window(Action<bool, string> check, MethodInfo paint, MethodInfo mouseUp)
    {
        var solid = new UiState(true, true, "All Optimal", "Games get the best CPU threads!", "Synthetic Game", null, "Learned start: 75%  •  90 FPS", false, 12, 1, 1, "Synthetic Game", [100, 110, 120],
            0xF, 0xF0, 0, 0xFF, 20, 40, [10, 20, 30], [30, 40, 50], [("game.exe", 20, null, true), ("Everything else", 5, null, false)],
            "Test CPU", "4C / 8T", "32 MB (threads 0 – 7)", "Balanced", "Disabled (all cores active)", "4 cores live, 50% busy");
        var learning = solid with { Detail = "Learning the best start…  •  90 FPS", Learning = true, Cycle = 5, Progress = 0.4, GpuProgress = 0.3, Solidified = null };
        foreach (var (w, h, x, y, height, extra, bar) in new (int W, int H, float X, float Y, float Height, float Extra, PointF? Bar)[]
        {
            (560, 300, 84, 110, 26, 0, null),
            (560, 400, 84, 110, 26, 100 / 3f, null),
            (1240, 860, 392, 322, 30, 0, new PointF(645, 331)),
        })
        {
            using var window = new AppWindow(() => [], _ => { }, () => { }, "1.0");
            float f = window.DeviceDpi / 96f;
            window.Size = new Size((int)(w * f), (int)(h * f));
            var opened = new List<string>();
            window.SolidifiedOpened += opened.Add;
            using var picture = new Bitmap(window.Width, window.Height);
            void Paint(UiState state, string file)
            {
                window.SetState(state);
                using (var g = Graphics.FromImage(picture))
                {
                    g.Clear(window.BackColor);
                    paint.Invoke(window, [new PaintEventArgs(g, new Rectangle(0, 0, window.Width, window.Height))]);
                }
                picture.Save(Path.Combine(AppContext.BaseDirectory, file), ImageFormat.Png);
            }
            void Click(float cx, float cy) => mouseUp.Invoke(window, [new MouseEventArgs(MouseButtons.Left, 1, (int)Math.Round(cx * f), (int)Math.Round(cy * f), 0)]);
            Color At(float px, float py) => picture.GetPixel((int)Math.Round(px * f), (int)Math.Round(py * f));
            var pill = PillAt(window.DeviceDpi, x, y + extra, height);
            var center = new PointF(pill.X + pill.Width / 2, pill.Y + pill.Height / 2);
            var gold = new PointF(pill.X + 6, center.Y);
            Paint(solid, $"window_pill_{w}x{h}.png");
            bool pillGold = At(gold.X, gold.Y).ToArgb() == Ui.Gold.ToArgb();
            bool noBar = bar is not PointF b || pill.Right < b.X - 5 && At(b.X, b.Y).ToArgb() == Ui.Panel.ToArgb();
            Click(center.X, center.Y);
            int afterPill = opened.Count;
            if (extra > 0) Click(center.X, center.Y - extra);
            int afterShifted = opened.Count;
            Paint(learning, $"window_bars_{w}x{h}.png");
            bool barsBack = At(gold.X, gold.Y).ToArgb() != Ui.Gold.ToArgb() && (bar is not PointF c || At(c.X, c.Y).ToArgb() == Ui.Line.ToArgb());
            Click(center.X, center.Y);
            check(pillGold && noBar && afterPill == 1 && afterShifted == 1 && opened.SequenceEqual(["Synthetic Game"]) && barsBack,
                $"A.P.P. window {w}x{h} ({(w < 780 ? "compact view" : "dashboard, Prioritized Program panel")}): a learned game shows the gold pill at {pill.X:0},{pill.Y:0} ({pill.Width:0}x{pill.Height:0}) in place of its bars (gold {pillGold}, no bar beside it {noBar}); " +
                $"a click on it asks for that game's report ({afterPill} request){(extra > 0 ? $", a click where it would be without the compact view's {extra:0.#} px shift does not ({afterShifted})" : "")}; " +
                $"a game still learning shows its bars and no pill, and the same click does nothing ({barsBack}, {opened.Count} request in all)");
        }
    }

    static void Draw(Form form, string file)
    {
        using var picture = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(picture, new Rectangle(Point.Empty, form.Size));
        picture.Save(Path.Combine(AppContext.BaseDirectory, file), ImageFormat.Png);
    }

    static void Picker(Action<bool, string> check)
    {
        string absent = Path.Combine(AppContext.BaseDirectory, "picker_absent");
        string barGame = Path.Combine(absent, "Bar Game.exe"), runner = Path.Combine(absent, "runner.exe"), app = Path.Combine(absent, "apps", "app.exe");
        LauncherEntry[] launchers =
        [
            new() { Name = "Steam", Games =
            [
                new() { Name = "Known Game", Exes = [@"X:\lib\Known\k.exe"], Confirmed = true },
                new() { Name = "Tool", Exes = [@"X:\lib\Tool\t.exe"], Confirmed = false },
                new() { Name = "Unchecked", Exes = [@"X:\lib\Unchecked\u.exe", @"X:\lib\Unchecked\bin\u2.exe"], Confirmed = null },
            ] },
            new() { Name = Launchers.Manual, Games = [new() { Name = "Hand Game", Exes = [Path.Combine(absent, "Hand", "h.exe")], Confirmed = true }] },
        ];
        var candidates = GamePicker.Candidates(launchers,
            [("Installed App", app), ("Known Again", @"x:\LIB\known\K.EXE"), ("Tool Again", @"x:\lib\tool\T.exe")],
            [barGame, Path.Combine(absent, "HAND", "H.EXE")],
            [app.ToUpperInvariant(), runner]);
        string listed = string.Join(" | ", candidates.Select(c => $"{c.Name}, {c.Path}, {c.Source}"));
        check(listed == $"Bar Game, {barGame}, Game Bar game | Installed App, {app}, installed app | runner, {runner}, running now | " +
            @"Tool, X:\lib\Tool\t.exe, Steam folder | Unchecked, X:\lib\Unchecked\bin\u2.exe, Steam folder | Unchecked, X:\lib\Unchecked\u.exe, Steam folder",
            "Add game list: programs of launcher games not marked as games, installed apps, Game Bar games and running programs, named by their program file when nothing else names them; " +
            "a program already on the games list (a launcher's or one added by hand, in any case) is left out, a program found twice is listed once with its first source, sorted by name: " + listed);
        string exe = Environment.ProcessPath!;
        var version = FileVersionInfo.GetVersionInfo(exe);
        string title = new[] { version.ProductName, version.FileDescription }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))?.Trim() ?? Path.GetFileNameWithoutExtension(exe);
        check(GamePicker.Title(Path.Combine(absent, "Some Game.exe")) == "Some Game" && GamePicker.Title(exe) == title,
            $"Add game name of a program: its product name, else its description, else its file name ({GamePicker.Title(exe)}; a missing file: {GamePicker.Title(Path.Combine(absent, "Some Game.exe"))})");
        static string Choice(GamePicker p) => p.Choice is { } c ? $"{c.Name} | {c.Path}" : "none";
        static bool Add(GamePicker p) => p.Controls.OfType<Button>().Single(b => b.Text == "Add").Enabled;
        var steps = new List<string>();
        using (var picker = new GamePicker(candidates))
        {
            steps.Add($"{picker.List.Items.Count} listed, row {picker.List.SelectedIndex}, browsing {picker.Browsing}, add {Add(picker)}, first row {picker.List.Items[0]}");
            picker.List.SelectedIndex = 3;
            ReportTests.ShowQuietly(picker, new Point(-30000, -30000));
            Draw(picker, "game_picker_detected.png");
            picker.Pick();
            steps.Add($"row 3 picked: {Choice(picker)}, {picker.DialogResult}");
        }
        using (var picker = new GamePicker(candidates))
        {
            picker.Switch(true);
            steps.Add($"browse tab: browsing {picker.Browsing}, add {Add(picker)}");
            picker.Pick();
            steps.Add($"nothing browsed: {Choice(picker)}");
            picker.Use(exe);
            steps.Add($"browsed: add {Add(picker)}");
            ReportTests.ShowQuietly(picker, new Point(-30000, -30000));
            Draw(picker, "game_picker_browse.png");
            picker.Switch(false);
            picker.Switch(true);
            picker.Pick();
            steps.Add($"picked after switching tabs {Choice(picker)}");
        }
        using (var picker = new GamePicker(candidates))
        {
            picker.Switch(true);
            picker.List.SelectedIndex = 2;
            steps.Add($"a list row chosen on the browse tab: browsing {picker.Browsing}");
            picker.Pick();
            steps.Add($"picked {Choice(picker)}");
        }
        using (var picker = new GamePicker([]))
        {
            bool hint = picker.Controls.OfType<Label>().Any(l => l.Text.StartsWith("No program was found"));
            picker.Pick();
            steps.Add($"empty list: {picker.List.Items.Count} rows, add {Add(picker)}, {Choice(picker)}, hint {hint}");
            picker.Use(exe);
            picker.Pick();
            steps.Add($"empty list, browsed: {Choice(picker)}");
        }
        string[] expected =
        [
            "6 listed, row 0, browsing False, add True, first row Bar Game   ·   Game Bar game",
            @"row 3 picked: Tool | X:\lib\Tool\t.exe, OK",
            "browse tab: browsing True, add False",
            "nothing browsed: none",
            "browsed: add True",
            $"picked after switching tabs {title} | {exe}",
            "a list row chosen on the browse tab: browsing False",
            $"picked runner | {runner}",
            "empty list: 0 rows, add False, none, hint True",
            $"empty list, browsed: {title} | {exe}",
        ];
        check(steps.SequenceEqual(expected),
            "Add game pop-up: tab 1 adds the chosen row under its listed name, tab 2 adds a browsed .exe under its product name; Add needs a program; a browsed program stays picked across tab switches; choosing a row goes back to tab 1: " + string.Join(" / ", steps));
    }

    static string Text(GameTile t) => $"{t.Name} | {t.Mode} | {t.Played} | {t.Progress:0.0000} | {t.GpuProgress:0.0000} | {t.Cycle} | {t.Solidified} | {t.Reports} | " +
        string.Join(" | ", t.Sections.Select(s => s.Title + ": " + string.Join("; ", s.Rows.Select(r => $"{r.Label}={r.Value}"))));
}
