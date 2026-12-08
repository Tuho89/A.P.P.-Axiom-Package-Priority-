using System.Diagnostics;
using System.Management;
using System.Numerics;
using Microsoft.Win32;

namespace AxiomPackagePriority;

static class Program
{
    const string Title = "Axiom Package Priority";

    [STAThread]
    static void Main()
    {
        using var mutex = new Mutex(true, @"Global\AxiomPackagePriority", out bool first);
        ApplicationConfiguration.Initialize();
        if (!first)
        {
            MessageBox.Show(Title + " is already running.", Title);
            return;
        }
        string folder = AppContext.BaseDirectory;
        string settingsPath = Path.Combine(folder, "settings.json");
        string learnedPath = Path.Combine(folder, "learned.json");
        string gpuPath = Path.Combine(folder, "gpu.json");
        string sessionsPath = Path.Combine(folder, "Sessions");
        string leaksPath = Path.Combine(folder, "leaks.json");
        try
        {
            Process.EnterDebugMode();
        }
        catch (Exception) { }
        int groups = Native.GetActiveProcessorGroupCount();
        var topology = Topology.Read();
        if (groups != 1 || topology.Cores.Length < 2)
        {
            Fail("This computer is not supported: it needs one processor group (at most 64 logical processors) and at least two physical cores.");
            return;
        }
        Learning learning;
        try
        {
            try
            {
                learning = Learning.Load(learnedPath);
            }
            catch (InvalidDataException)
            {
                File.Move(learnedPath, learnedPath + ".bad", true);
                learning = Learning.Load(learnedPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail("learned.json could not be read: " + e.Message);
            return;
        }
        GpuStore store;
        try
        {
            try
            {
                store = GpuStore.Load(gpuPath);
            }
            catch (InvalidDataException)
            {
                File.Move(gpuPath, gpuPath + ".bad", true);
                store = GpuStore.Load(gpuPath);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Fail("gpu.json could not be read: " + e.Message);
            return;
        }
        Settings settings;
        Engine engine;
        try
        {
            settings = Settings.Load(settingsPath);
            engine = new Engine(topology, settings, learning);
        }
        catch (Exception e)
        {
            Fail("The settings could not be read: " + e.Message);
            return;
        }
        using var frames = Frames.Start(out string framesError);
        var curve = new CurveControl();
        var tuner = new GpuTuner(store, gpuPath, learning, Nvml.Available ? new NvmlControl() : null, CurveControl.Available ? curve : null, Nvml.DriverVersion);
        bool hybrid = topology.Cores.Any(c => c.Efficiency > 0);
        string cpuName = (Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") as string ?? "").Trim();
        string layout = $"{topology.Cores.Length}C / {BitOperations.PopCount(topology.All)}T" + (topology.Cores.Select(c => c.L3).Distinct().Count() > 1 && cpuName.Contains("X3D") ? ", 3D V-Cache" : "");
        string cache = string.Join(", ", topology.Cores.GroupBy(c => c.L3).OrderByDescending(c => c.Key).Select(c => $"{c.Key >> 20} MB (threads {Ui.Range(c.Aggregate(0UL, (m, core) => m | core.Mask))})"));
        string version = Application.ProductVersion.Split('+')[0];
        int launched = 0;
        long next = 0, saved = Environment.TickCount64, crashCheck = 0;
        double fps = 0;
        var tick = Stopwatch.StartNew();
        var cpuHistory = new Queue<double>();
        var gpuHistory = new Queue<double>();
        var paths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var sessionCache = new Dictionary<string, (DateTime Written, Session Session, SessionStats Stats, string? Exe)>(StringComparer.OrdinalIgnoreCase);
        List<Native.Proc> snapshot = [];
        string events = "starting", scanning = "";
        ManagementEventWatcher? watcher = null;
        Recorder? recorder = null;
        string? recorded = null;
        bool askedAfterburner = false;
        Task? scan = null;
        CancellationTokenSource? scanCancel = null;
        var watch = new GameWatch();
        var waiting = new List<string>();
        Task<List<(string Name, LauncherEntry? Found)>>? rescan = null;
        var menu = new ContextMenuStrip();
        Ui.KeepAboveTaskbar(menu);
        using var icon = new NotifyIcon { Icon = Ui.LogoIcon(SystemInformation.SmallIconSize.Width), Text = Title, ContextMenuStrip = menu, Visible = true };

        var leakFlow = new LeakFlow(new Leaks(), leaksPath, () => store.Leaks, () => settings.LeakExclude, SaveExclusions, learning, SaveLearning);
        var window = new AppWindow(() => settings.Launchers, SaveLaunchers, Reload, version);
        window.GameOpened += GameReport;
        window.SolidifiedOpened += OpenSolidified;
        window.GameAddRequested += AddGame;
        window.LeaksPage.ModeRequested += SetLeakMode;
        window.LeaksPage.ExcludeRequested += leak =>
        {
            leakFlow.Exclude(leak.Name);
            ShowLeaks();
        };
        window.LeaksPage.CloseRequested += leak =>
        {
            leakFlow.CloseByYou(leak);
            ShowLeaks();
        };
        window.LeaksPage.RemoveRequested += name =>
        {
            leakFlow.Include(name);
            ShowLeaks();
        };
        window.LeaksPage.AddRequested += () =>
        {
            if (LeakPicker.Choose(window, Running()) is not string name) return;
            leakFlow.Exclude(name);
            ShowLeaks();
        };

        void Pass()
        {
            next = Environment.TickCount64 + 1000;
            try
            {
                snapshot = Native.Snapshot();
                WatchGames();
                engine.Pass(snapshot);
                var counts = frames?.Take();
                var elapsed = tick.Elapsed;
                tick.Restart();
                long second = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
                if (recorded != null && engine.Game != recorded) Finish(true);
                if (engine.Game is string started && recorded == null) Begin(started);
                try
                {
                    leakFlow.Pass(snapshot, Native.WindowPids(), GamePaths(), engine.Game != null);
                }
                catch (Exception) { }
                if (counts != null && engine.Game is string game)
                {
                    int count = engine.GamePids.Sum(pid => counts.GetValueOrDefault(pid));
                    fps = frames!.InSecond(engine.GamePids, second - 3);
                    int closed = learning.CycleScores(game).Length;
                    learning.Tick(game, elapsed, count, tuner.InEffect);
                    if (learning.CycleScores(game).Length != closed)
                        foreach (string switched in tuner.Switch(learning.GpuState(game).Candidate, DateTime.Now)) recorder?.Event(second, switched);
                }
                if (recorder != null) Record(second, elapsed);
                if (engine.Game == null) Idle();
                if (learning.Dirty && Environment.TickCount64 - saved > 300_000)
                {
                    learning.Save(learnedPath);
                    saved = Environment.TickCount64;
                }
                Power.Unpark(hybrid);
                string text = Title + ": " + engine.Summary;
                icon.Text = text.Length > 127 ? text[..127] : text;
            }
            catch (Exception) { }
        }

        void Begin(string game)
        {
            StopScan();
            var exes = settings.Launchers.SelectMany(l => l.Games).Where(g => g.Confirmed == true && g.Name == game).SelectMany(g => g.Exes).ToList();
            List<string> started = scan == null ? tuner.Start(game, exes, DateTime.Now) : ["GPU not changed: the GPU stability scan did not stop"];
            var state = learning.State(game);
            recorder = new Recorder(game, DateTime.Now, state.Cycle, state.Candidate, tuner.Candidate, tuner.Mode);
            recorded = game;
            long second = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            foreach (string text in started) recorder.Event(second, text);
        }

        void Record(long second, TimeSpan elapsed)
        {
            var reading = Nvml.Read();
            var processes = Memory.Processes(snapshot);
            recorder!.Add(second, reading, engine.Busy, engine.LiveThreads, engine.LiveCores, Memory.Read(), processes.Where(p => engine.GamePids.Contains(p.Pid)).MaxBy(p => p.WorkingSetMB));
            if (frames != null) recorder.Fps(second - 3, frames.InSecond(engine.GamePids, second - 3));
            foreach (string text in tuner.Second(elapsed.TotalSeconds, reading, DateTime.Now)) recorder.Event(second, text);
        }

        void Finish(bool show)
        {
            string game = recorded!;
            var session = recorder!.Finish(DateTime.Now);
            var report = Analysis.Analyze(session);
            tuner.End(DateTime.Now, report.Stats);
            (recorder, recorded) = (null, null);
            crashCheck = Environment.TickCount64 + 65_000;
            string? sessionFile = null;
            try
            {
                sessionFile = SessionStore.Save(session, sessionsPath, learning.CycleEnds(game));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (show && session.Mode != GpuMode.Live) Report(report, sessionFile);
            if (show) leakFlow.GameEnded();
        }

        HashSet<string> GamePaths() => settings.Launchers.SelectMany(l => l.Games).Where(g => g.Confirmed == true).SelectMany(g => g.Exes).ToHashSet(StringComparer.OrdinalIgnoreCase);

        void ShowLeaks() => window.SetLeaks(store.Leaks, leakFlow.Leaks.Found, settings.LeakExclude, leakFlow.Leaks.Events);

        void SetLeakMode(LeakMode chosen)
        {
            store.Leaks = chosen;
            SaveStore();
            ShowLeaks();
        }

        void SaveExclusions(string[] list)
        {
            settings.LeakExclude = list;
            try
            {
                settings.Save(settingsPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        void SaveLearning()
        {
            try
            {
                learning.Save(learnedPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        List<(string Name, long MB)> Running()
        {
            var excluded = new HashSet<string>(settings.LeakExclude, StringComparer.OrdinalIgnoreCase);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;
            return [.. Native.Snapshot().Where(p => p.Pid != Environment.ProcessId && !excluded.Contains(p.Name))
                .Select(p => (p.Name, p.Pid, Path: Native.ImagePath(p.Pid)))
                .Where(p => p.Path != null && !p.Path.StartsWith(windows, StringComparison.OrdinalIgnoreCase))
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.Sum(p => Memory.PrivateMB(p.Pid))))
                .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)];
        }

        List<string> RunningPaths()
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;
            return [.. Native.Snapshot().Where(p => p.Pid != Environment.ProcessId).Select(p => Native.ImagePath(p.Pid)).OfType<string>()
                .Where(image => !image.StartsWith(windows, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];
        }

        void AddGame()
        {
            List<Candidate> found;
            try
            {
                found = GamePicker.Candidates(settings.Launchers, Launchers.Installed(), Launchers.GameBar(), RunningPaths());
            }
            catch (Exception)
            {
                found = [];
            }
            if (GamePicker.Choose(window, found) is not { } picked) return;
            string full = Path.GetFullPath(picked.Path);
            if (settings.Launchers.SelectMany(l => l.Games).FirstOrDefault(g => g.Confirmed == true && g.Exes.Contains(full, StringComparer.OrdinalIgnoreCase)) is { } known)
            {
                Dialogs.Ask(window, "Already on the games list", $"{full} is already on A.P.P.'s games list as {known.Name}.", false, "OK");
                return;
            }
            var manual = settings.Launchers.FirstOrDefault(l => l.Name == Launchers.Manual);
            if (manual == null) settings.Launchers.Add(manual = new LauncherEntry { Name = Launchers.Manual });
            var entry = manual.Games.FirstOrDefault(g => g.Name.Equals(picked.Name, StringComparison.OrdinalIgnoreCase));
            if (entry == null) manual.Games.Add(entry = new GameEntry { Name = picked.Name, InstallDir = Path.GetDirectoryName(full) ?? "", Confirmed = true });
            entry.Exes.Add(full);
            manual.Location = string.Join("; ", manual.Games.Select(g => g.InstallDir).Distinct(StringComparer.OrdinalIgnoreCase));
            try
            {
                Store(settings.Launchers);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                engine.Apply(settings);
            }
            Pass();
        }

        void OpenReport(string file)
        {
            try
            {
                Report(Analysis.Analyze(SessionStore.Load(file)), file);
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                MessageBox.Show(e.Message, Title);
            }
        }

        void OpenSolidified(string game)
        {
            string? file = SessionStore.Cycles(sessionsPath, game, learning.CycleEnds(game))[Learning.Cycles - 1] ?? SessionStore.List(sessionsPath, game).FirstOrDefault();
            if (file != null) OpenReport(file);
        }

        void Report(Report report, string? file)
        {
            string game = report.Session.Program;
            var shown = new ReportWindow(report, store.Owner == GpuOwner.App, file, SessionStore.Cycles(sessionsPath, game, learning.CycleEnds(game)));
            shown.ModeChosen += mode =>
            {
                StopScan();
                try
                {
                    tuner.SetMode(game, mode);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            };
            shown.ResetRequested += () =>
            {
                StopScan();
                try
                {
                    tuner.Reset(game);
                    learning.Save(learnedPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            };
            shown.Show();
        }

        void LastReport()
        {
            string? newest = Directory.Exists(sessionsPath) ? Directory.EnumerateDirectories(sessionsPath).SelectMany(d => SessionStore.List(sessionsPath, Path.GetFileName(d))).MaxBy(File.GetLastWriteTimeUtc) : null;
            if (newest == null)
            {
                MessageBox.Show("No game session has been recorded yet.", Title);
                return;
            }
            OpenReport(newest);
        }

        void GameReport(string game)
        {
            string? newest = SessionStore.List(sessionsPath, game).FirstOrDefault();
            if (newest != null) OpenReport(newest);
        }

        (DateTime Written, Session Session, SessionStats Stats, string? Exe)? Newest(string folder)
        {
            string? file = SessionStore.List(sessionsPath, folder).FirstOrDefault();
            if (file == null) return null;
            var written = File.GetLastWriteTimeUtc(file);
            if (sessionCache.TryGetValue(file, out var cached) && cached.Written == written) return cached;
            try
            {
                var (session, stats, exe) = GamesPage.Last(SessionStore.Load(file));
                return sessionCache[file] = (written, session, stats, exe);
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                return null;
            }
        }

        List<GameTile> Tiles()
        {
            var newest = (Directory.Exists(sessionsPath) ? Directory.EnumerateDirectories(sessionsPath) : []).Select(d => Newest(Path.GetFileName(d)))
                .OfType<(DateTime Written, Session Session, SessionStats Stats, string? Exe)>().DistinctBy(n => n.Session.Program, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(n => n.Session.Program, n => (n.Session, n.Stats, n.Exe), StringComparer.OrdinalIgnoreCase);
            return GamesPage.Tiles(learning, store, settings.Launchers, newest, game => SessionStore.List(sessionsPath, game).Count);
        }

        void Idle()
        {
            if (scan != null)
            {
                if (scan.IsCompleted) (scan, scanCancel) = (null, null);
                return;
            }
            DecideOwner();
            if (Environment.TickCount64 < crashCheck) return;
            crashCheck = Environment.TickCount64 + 30_000;
            var notified = store.Games.ToDictionary(g => g.Key, g => g.Value.Notified, StringComparer.OrdinalIgnoreCase);
            tuner.CheckCrashes(new EventLogCrashes(), DateTime.Now);
            foreach (var (name, game) in store.Games.Where(g => g.Value.Notified > notified.GetValueOrDefault(g.Key)).ToList())
            {
                var (cause, safe) = GpuTuner.Diagnose(game);
                Dialogs.ShowCrashes(null, name, game.Crashes.Count, cause, safe);
            }
        }

        void DecideOwner()
        {
            bool running = Dialogs.AfterburnerRunning(snapshot), changed = false;
            if (running && !store.AfterburnerAnswered && !askedAfterburner)
            {
                askedAfterburner = true;
                var answer = Dialogs.AskAfterburner(null);
                if (answer != GpuOwner.Unset) (store.Owner, store.AfterburnerAnswered, changed) = (answer, true, true);
            }
            var owner = running ? GpuOwner.Afterburner : GpuOwner.App;
            if (!store.AfterburnerAnswered && store.Owner != owner)
            {
                store.Owner = owner;
                changed = true;
            }
            if (changed) SaveStore();
        }

        void SaveStore()
        {
            try
            {
                store.Save(gpuPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        void StartScan()
        {
            if (scan != null || store.Method != TuneMethod.Scan || store.Owner != GpuOwner.App || engine.Game != null || Nvml.Read() is not { } reading) return;
            var card = store.Card(reading.Name, Nvml.DriverVersion);
            if (card.Core != null && card.Scan == null) return;
            var cancel = scanCancel = new CancellationTokenSource();
            var scanner = new Scanner(store, gpuPath, new NvmlControl(), new GpuStress(), Nvml.DriverVersion, CurveControl.Available ? curve : null, new EventLogCrashes());
            scan = Task.Run(() =>
            {
                try
                {
                    scanner.Run(cancel.Token, text => scanning = text);
                }
                catch (Exception) { }
                finally
                {
                    scanning = "";
                }
            });
        }

        void StopScan()
        {
            if (scan == null) return;
            scanCancel!.Cancel();
            if (scan.Wait(TimeSpan.FromSeconds(15))) (scan, scanCancel) = (null, null);
        }

        string? PathOf(string exe)
        {
            if (paths.TryGetValue(exe, out var path)) return path;
            var proc = snapshot.FirstOrDefault(p => p.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));
            return paths[exe] = proc.Name == null ? null : Native.ImagePath(proc.Pid);
        }

        UiState State()
        {
            double cpu = Load.Cpu();
            double? gpu = Load.Gpu();
            foreach (var (queue, value) in new[] { (cpuHistory, cpu), (gpuHistory, gpu ?? 0) })
            {
                queue.Enqueue(value);
                if (queue.Count > 60) queue.Dequeue();
            }
            bool ok = frames != null && events == "on", idle = engine.ModeName == "idle";
            string? game = engine.Game;
            var learned = game == null ? default : learning.State(game);
            double[] scores = game == null ? [] : learning.CycleScores(game);
            var (progress, gpuProgress) = game == null ? (0.0, 0.0) : learning.Progress(game);
            string detail = game != null ? (learned.Done ? "Learned start: " + Learning.Starts[learning.Choose(game)] : "Learning the best start…") + $"  •  {fps:0} FPS" + (tuner.InEffect is int candidate ? $"  •  GPU {GpuTuner.Names[candidate]}" : "")
                : idle ? "Waiting for a game or listed program" : engine.ModeName == "single" ? "Single mode, from your list" : "Multi mode, from your list";
            string mine = engine.ProgramPath == null ? "" : Path.GetFileName(engine.ProgramPath);
            var processes = Load.Processes().Select(p => (Name: p.Name + ".exe", p.Percent)).ToList();
            var top = processes.OrderByDescending(p => p.Name.Equals(mine, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            var rows = top.Select(p => (p.Name, p.Percent, PathOf(p.Name), p.Name.Equals(mine, StringComparison.OrdinalIgnoreCase)))
                .Append(("Everything else", processes.Except(top).Sum(p => p.Percent), (string?)null, false)).ToArray();
            ulong parkedNow = Power.Parked();
            int cores = engine.LiveCores;
            string live = idle ? "" : (cores >= topology.Cores.Length ? $"all {cores} cores" : $"{cores} cores") + $" live, {(engine.LiveThreads > 0 ? 100 * engine.Busy / engine.LiveThreads : 0):0}% busy";
            return new UiState(
                !idle, ok,
                !ok ? "Limited" : scan != null ? "GPU Scan" : idle ? "Standing By" : "All Optimal",
                !ok ? (frames == null ? "Frame counter off: " + framesError : "Launch events off") : scan != null ? (scanning.Length > 0 ? scanning : "GPU stability scan starting…") : idle ? "Waiting for a game or listed program" : "Games get the best CPU threads!",
                idle ? "None" : engine.Programs, engine.ProgramPath, detail, game != null && !learned.Done, Math.Min(learned.Cycle, Learning.Cycles), progress, gpuProgress, game != null && learned.Done ? game : null, scores,
                engine.Assigned, engine.Free, parkedNow, topology.All, cpu, gpu, cpuHistory.ToArray(), gpuHistory.ToArray(), rows,
                cpuName, layout, cache, Power.PlanName(), Power.Unparked(hybrid) && parkedNow == 0 ? "Disabled (all cores active)" : $"Enabled ({BitOperations.PopCount(parkedNow)} parked)", live);
        }

        void Reload()
        {
            try
            {
                settings = Settings.Load(settingsPath);
                engine.Apply(settings);
                Pass();
            }
            catch (Exception e)
            {
                MessageBox.Show("The settings could not be read: " + e.Message, Title);
            }
        }

        void Store(List<LauncherEntry> launchers)
        {
            settings.Launchers = launchers;
            settings.Save(settingsPath);
            engine.Apply(settings);
        }

        void SaveLaunchers(List<LauncherEntry> launchers)
        {
            Store([.. launchers.Where(l => l.Name != Launchers.Manual), .. settings.Launchers.Where(l => l.Name == Launchers.Manual)]);
            Pass();
        }

        void WatchGames()
        {
            foreach (var (_, name) in watch.Started(snapshot, settings.Launchers, Native.ImagePath))
                if (!waiting.Contains(name)) waiting.Add(name);
            if (rescan is { IsCompleted: true } done)
            {
                rescan = null;
                ApplyCheck(done);
            }
            if (rescan == null && waiting.Count > 0)
            {
                CheckLaunchers([.. waiting]);
                waiting.Clear();
            }
        }

        void CheckLaunchers(string[] names)
        {
            var known = settings.Launchers.ToList();
            rescan = Task.Run(() => Launchers.Rescan(known, names, Launchers.Detect, GameDb.IsGame));
        }

        void ApplyCheck(Task<List<(string Name, LauncherEntry? Found)>> done)
        {
            if (done.Exception != null) return;
            var next = Launchers.Replace(settings.Launchers, done.Result);
            if (Launchers.Same(next, settings.Launchers)) return;
            try
            {
                Store(next);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                engine.Apply(settings);
            }
        }

        Task.Run(() =>
        {
            try
            {
                var w = new ManagementEventWatcher("SELECT * FROM Win32_ProcessStartTrace");
                w.EventArrived += (_, _) => Interlocked.Exchange(ref launched, 1);
                w.Start();
                watcher = w;
                events = "on";
            }
            catch (Exception e)
            {
                events = "off, " + e.Message.Trim();
            }
        });

        using var windowTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        windowTimer.Tick += (_, _) =>
        {
            window.SetState(State());
            if (window.CurrentPage == "GPU")
            {
                IReadOnlyList<VfPoint>? points = null;
                string curveText = "not read during the GPU stability scan";
                if (scan == null)
                {
                    points = curve.Read(out string? error);
                    curveText = error ?? "";
                }
                window.SetGpu(Nvml.Read(), Nvml.Error, Nvml.DriverVersion, GpuPage.Curve(points, curveText), GpuInfo.Processes(snapshot), GpuInfo.HardwareScheduling(), GpuInfo.GameMode());
            }
            else if (window.CurrentPage == "Memory") window.SetMemory(Memory.Read(), Memory.Processes(snapshot));
            else if (window.CurrentPage == "Games") window.SetGames(Tiles());
            else if (window.CurrentPage == "Memory Leak Log") ShowLeaks();
        };
        var windowItem = new ToolStripMenuItem("Window");
        windowItem.Click += (_, _) => window.Visible = !window.Visible;
        window.VisibleChanged += (_, _) => windowItem.Checked = windowTimer.Enabled = window.Visible;
        icon.DoubleClick += (_, _) => window.Show();
        menu.Items.Add("Status", null, (_, _) =>
        {
            window.Show();
            window.ShowPage("Dashboard");
        });
        menu.Items.Add(windowItem);
        menu.Items.Add("Session report", null, (_, _) => LastReport());
        menu.Items.Add("Memory leaks", null, (_, _) =>
        {
            window.Show();
            window.ShowPage("Memory Leak Log");
            ShowLeaks();
        });
        menu.Items.Add("Settings", null, (_, _) =>
        {
            window.Show();
            window.ShowPage("Settings");
        });
        menu.Items.Add("Reload settings", null, (_, _) => Reload());
        var logon = new ToolStripMenuItem("Start at logon") { Checked = StartupTask.Exists() };
        logon.Click += (_, _) => logon.Checked = StartupTask.Set(!logon.Checked);
        menu.Items.Add(logon);
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());

        snapshot = Native.Snapshot();
        DecideOwner();
        if (store.Method == TuneMethod.Unset && !(store.AfterburnerAnswered && store.Owner == GpuOwner.Afterburner)) store.Method = Dialogs.AskTuneMethod(null);
        if (store.Trim == null) store.Trim = Dialogs.AskTrim(null);
        if (store.Leaks == LeakMode.Unset) store.Leaks = Dialogs.AskLeaks(null);
        SaveStore();
        engine.TrimAllowed = store.Trim == true;
        tuner.Recover();

        using var timer = new System.Windows.Forms.Timer { Interval = 50 };
        timer.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref launched, 0) == 1 || Environment.TickCount64 >= next) Pass();
        };
        CheckLaunchers(Launchers.Supported);
        Pass();
        StartScan();
        timer.Start();
        window.SetState(State());
        window.Show();
        Application.Run();
        timer.Stop();
        icon.Visible = false;
        try
        {
            StopScan();
            if (recorded != null) Finish(false);
            engine.Restore();
            engine.RestorePriorities();
            Power.Restore();
            if (learning.Dirty) learning.Save(learnedPath);
        }
        catch (Exception) { }
        GC.KeepAlive(watcher);
    }

    static void Fail(string message) => MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
}
