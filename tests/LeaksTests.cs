using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using AxiomPackagePriority;

static class LeaksTests
{
    static readonly DateTime T0 = new(2026, 11, 21, 18, 0, 0);
    static readonly HashSet<string> Nothing = new(StringComparer.OrdinalIgnoreCase);

    sealed class Quiet : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    public static void Run(Action<bool, string> check)
    {
        try
        {
            Rules(check);
            Tray(check);
            Processes(check);
        }
        catch (Exception e)
        {
            check(false, "leak tests stopped by " + e);
        }
        OnUiThread(check, () =>
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
            Flow(check);
            Popup(check);
            Page(check);
        });
    }

    static readonly MethodInfo OnClick = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!;

    static void Click(Button? button)
    {
        if (button != null) OnClick.Invoke(button, [EventArgs.Empty]);
    }

    public static int Window(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        using var form = new Quiet { Text = args[1], StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), Size = new Size(240, 120) };
        form.Shown += (_, _) => Console.WriteLine("ready");
        var reader = new Thread(() =>
        {
            for (string? line; (line = Console.ReadLine()) != null;)
            {
                string command = line;
                form.Invoke(() =>
                {
                    if (command == "hide") form.Hide();
                    if (command == "show") form.Show();
                    if (command == "tool")
                    {
                        form.FormBorderStyle = FormBorderStyle.SizableToolWindow;
                        form.Show();
                    }
                    Console.WriteLine(command);
                    if (command == "exit") form.Close();
                });
                if (command == "exit") return;
            }
        }) { IsBackground = true };
        reader.Start();
        Application.Run(form);
        return 0;
    }

    static Native.Proc P(int pid, int parent, Dictionary<int, string> paths) => new(pid, parent, Path.GetFileName(paths[pid]));

    static string Names(IEnumerable<LeakProgram> leaks) => string.Join(", ", leaks.Select(l => $"{l.Name} [{string.Join(" ", l.Pids)}] {l.PrivateMB} MB").Order());

    static void Rules(Action<bool, string> check)
    {
        string windowsNotepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
        var paths = new Dictionary<int, string>
        {
            [10] = @"C:\Apps\Plain\plain.exe", [11] = @"C:\Apps\Plain\plain.exe", [20] = @"C:\Apps\Tray\tray.exe", [30] = @"C:\Apps\Steam\steam.exe",
            [31] = @"C:\Apps\Steam\bin\cef\helper.exe", [32] = @"C:\Apps\Steam\bin\cef\helper.exe", [40] = @"C:\Apps\Steam\steamapps\common\Game\game.exe",
            [41] = @"C:\Apps\Steam\steamapps\common\Other\other.exe", [50] = @"C:\Users\U\AppData\Local\Chat\app-1.0.2\Chat.exe", [60] = @"C:\Games\Two\Launcher.exe",
            [70] = @"C:\Apps\Gone\gone.exe", [80] = @"C:\Apps\Again\again.exe", [90] = @"C:\Apps\Skip\skip.exe", [95] = windowsNotepad,
        };
        string[] icons = [@"C:\Apps\Tray\tray.exe", @"C:\APPS\STEAM\steam.exe", @"C:\Users\U\AppData\Local\Chat\app-1.0.1\Chat.exe", @"C:\Games\One\Launcher.exe"];
        var leaks = new Leaks(pid => paths.GetValueOrDefault(pid), () => icons, pid => pid * 10);
        var games = new HashSet<string>([@"C:\Apps\Steam\steamapps\common\Game\game.exe"], StringComparer.OrdinalIgnoreCase);
        var exclude = new HashSet<string>(["SKIP.EXE"], StringComparer.OrdinalIgnoreCase);
        int[] parents = [1, 10, 1, 1, 30, 31, 30, 30, 1, 1, 1, 1, 1, 1];
        var all = paths.Keys.Select((pid, i) => P(pid, parents[i], paths)).ToList();
        var later = all.Where(p => p.Pid != 70).ToList();
        var none = new HashSet<int>();
        var opened = leaks.Pass(T0, all, new HashSet<int> { 10, 20, 31, 40, 41, 50, 60, 70, 80, 90, 95 }, exclude, games);
        var closing = leaks.Pass(T0.AddSeconds(10), all, none, exclude, games);
        leaks.Pass(T0.AddSeconds(60), later, new HashSet<int> { 80 }, exclude, games);
        leaks.Pass(T0.AddSeconds(70), later, none, exclude, games);
        var early = leaks.Pass(T0.AddSeconds(129), later, none, exclude, games);
        var due = leaks.Pass(T0.AddSeconds(130), later, none, exclude, games);
        check(opened.Count == 0 && closing.Count == 0 && early.Count == 0 && Names(due) == "game.exe [40] 400 MB, Launcher.exe [60] 600 MB, plain.exe [10 11] 210 MB",
            $"leak rule at 120 s after the windows closed (119 s: {early.Count} found): still running and not in the tray -> found: {Names(due)}; the program that exited, the one opened again at +60 s, the excluded one, the one in the Windows folder and the tray programs (listed in another case, a helper of one, an unknown program in its folder, a newer version folder of one) not found; a confirmed game inside a tray program's folder and a same-named program in a folder without a version found");
        var again = leaks.Pass(T0.AddSeconds(190), later, none, exclude, games);
        check(Names(again) == "again.exe [80] 800 MB" && leaks.Found.Count == 4, $"a program whose window opened again: its 120 s start when it closes again ({Names(again)} at +190 s), {leaks.Found.Count} programs listed");
        int events = leaks.Events.Count;
        var fewer = later.Where(p => p.Pid != 11).ToList();
        leaks.Pass(T0.AddSeconds(191), fewer, none, exclude, games);
        var plain = leaks.Found.Single(f => f.Name == "plain.exe");
        var gone = fewer.Where(p => p.Pid != 10).ToList();
        leaks.Pass(T0.AddSeconds(192), gone, none, exclude, games);
        leaks.Pass(T0.AddSeconds(193), gone, new HashSet<int> { 40 }, exclude, games);
        var notes = leaks.Events.Skip(events).Select(e => $"{e.Name}: {e.Outcome}").ToList();
        check(plain.Pids.SequenceEqual([10]) && plain.PrivateMB == 100 && Names(leaks.Found) == "again.exe [80] 800 MB, Launcher.exe [60] 600 MB" &&
            notes.SequenceEqual(["plain.exe: released its memory on its own", "game.exe: its window is open again, no longer listed"]),
            $"listed programs follow their processes: one of two exited -> {plain.Pids.Length} process, {plain.PrivateMB} MB; all exited -> dropped; window open again -> dropped; notes: {string.Join(" | ", notes)}");
        check(Leaks.Sibling(@"C:\A\app-1.0.1\x.exe", @"C:\A\app-1.0.2\X.EXE") && Leaks.Sibling(@"C:\WA\Pkg_2.1_x64\w.exe", @"C:\WA\Pkg_2.2_x64\w.exe") &&
            !Leaks.Sibling(@"C:\Games\One\Launcher.exe", @"C:\Games\Two\Launcher.exe") && !Leaks.Sibling(@"C:\A\app-1\x.exe", @"C:\B\app-2\x.exe") && !Leaks.Sibling(@"C:\A\app-1\x.exe", @"C:\A\app-2\y.exe"),
            "version folders: same program name and same folder above two version folders count as one program; plain folders, different folders above and different names do not");
    }

    static void Tray(Action<bool, string> check)
    {
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows), system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string?[] resolved = [TrayIcons.Resolve(@"{6D809377-6AF0-444B-8957-A3773F02200E}\Epic Games\x.exe"), TrayIcons.Resolve(@"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Steam\steam.exe"),
            TrayIcons.Resolve(@"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\explorer.exe"), TrayIcons.Resolve(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\Taskmgr.exe"), TrayIcons.Resolve(@"C:\Plain\a.exe"),
            TrayIcons.Resolve(@"{not a guid}\a.exe"), TrayIcons.Resolve(@"{00000000-0000-0000-0000-000000000000}\a.exe")];
        string?[] expected = [pf + @"\Epic Games\x.exe", x86 + @"\Steam\steam.exe", windows + @"\explorer.exe", system + @"\Taskmgr.exe", @"C:\Plain\a.exe", null, null];
        check(resolved.SequenceEqual(expected), "tray registry paths: known folder ids for Program Files, Program Files (x86), Windows and System resolved, plain paths kept, a bad or unknown id gives nothing: " + string.Join(" | ", resolved.Select(r => r ?? "null")));
        var read = TrayIcons.Read();
        check(read.All(Path.IsPathRooted), $"tray programs read from HKCU\\Control Panel\\NotifyIconSettings: {read.Count}, all full paths");
    }

    static void Processes(Action<bool, string> check)
    {
        string dir = AppContext.BaseDirectory;
        string exe = Path.Combine(dir, "aptest_leakwin.exe"), deny = Path.Combine(dir, "aptest_leakdeny.exe");
        File.Copy(Environment.ProcessPath!, exe, true);
        File.Copy(Environment.ProcessPath!, deny, true);
        var window = Process.Start(new ProcessStartInfo(exe, "window aptest-leak") { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        var refuser = Process.Start(new ProcessStartInfo(deny, "dummy deny") { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
        try
        {
            string? ready = window.StandardOutput.ReadLine(), refuserReady = refuser.StandardOutput.ReadLine();
            List<Native.Proc> Mine() => [.. Native.Snapshot().Where(p => p.Name.Equals("aptest_leakwin.exe", StringComparison.OrdinalIgnoreCase))];
            var leaks = new Leaks(icons: () => []);
            var shownPids = Native.WindowPids();
            var first = leaks.Pass(T0, Mine(), shownPids, Nothing, Nothing);
            window.StandardInput.WriteLine("hide");
            string? hidden = window.StandardOutput.ReadLine();
            var hiddenPids = Native.WindowPids();
            leaks.Pass(T0.AddSeconds(1), Mine(), hiddenPids, Nothing, Nothing);
            var before = leaks.Pass(T0.AddSeconds(120), Mine(), Native.WindowPids(), Nothing, Nothing);
            var found = leaks.Pass(T0.AddSeconds(121), Mine(), Native.WindowPids(), Nothing, Nothing);
            window.StandardInput.WriteLine("tool");
            string? tool = window.StandardOutput.ReadLine();
            bool toolCounted = Native.WindowPids().Contains(window.Id);
            check(ready == "ready" && shownPids.Contains(window.Id) && hidden == "hide" && !hiddenPids.Contains(window.Id) && tool == "tool" && !toolCounted,
                $"windows counted: a visible window of a dummy {(shownPids.Contains(window.Id) ? "is" : "is NOT")} counted, hidden {(hiddenPids.Contains(window.Id) ? "IS" : "is not")}, shown again as a tool window {(toolCounted ? "IS" : "is not")}");
            check(first.Count == 0 && before.Count == 0 && found.Count == 1 && found[0].Path.Equals(exe, StringComparison.OrdinalIgnoreCase) && found[0].Pids.SequenceEqual([window.Id]) && found[0].PrivateMB > 0,
                $"a real program whose window closed and that keeps running: not found at 119 s, found at 120 s: {Names(found)} ({found.FirstOrDefault()?.Path})");
            var wrong = Native.Terminate(@"C:\nowhere\aptest_leakwin.exe", [window.Id]);
            bool survived = !window.WaitForExit(500);
            var killed = Native.Terminate(exe, found.Count == 1 ? found[0].Pids : []);
            bool exited = window.WaitForExit(5000);
            int code = exited ? window.ExitCode : -1, id = window.Id;
            window.Dispose();
            var vanished = Native.Terminate(exe, [id]);
            var refused = Native.Terminate(deny, [refuser.Id]);
            check(wrong.Count == 0 && survived && killed.Count == 0 && exited && code == 1 && vanished.Count == 0 && refuserReady == "ready" && refused.Count == 1 && refused[0].Contains("open failed, error 5 ") && !refuser.HasExited,
                $"closing: a process whose program path differs is left running ({survived}), the right path ends it with exit code {code}, an ended process gives no failure ({vanished.Count}), a process that refuses access gives: {string.Join(" | ", refused)}");
        }
        finally
        {
            try
            {
                if (!window.HasExited) window.Kill();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            if (!refuser.HasExited)
            {
                refuser.StandardInput.WriteLine("exit");
                if (!refuser.WaitForExit(5000)) Console.WriteLine($"info aptest_leakdeny.exe pid {refuser.Id} did not end on \"exit\"");
            }
        }
    }

    static void Flow(Action<bool, string> check)
    {
        string dir = AppContext.BaseDirectory;
        var paths = new Dictionary<int, string> { [101] = @"C:\Apps\A\a.exe", [102] = @"C:\Apps\B\b.exe", [103] = @"C:\Apps\C\c.exe", [104] = @"C:\Apps\D\d.exe" };
        var leaks = new Leaks(pid => paths.GetValueOrDefault(pid), () => [], _ => 300);
        var mode = LeakMode.List;
        string[] excluded = [];
        var clock = T0;
        long ram = 20_000;
        long? vram = 4_000;
        var killed = new List<string>();
        var shown = new List<LeakWindow>();
        string logFile = Path.Combine(dir, "leaks_test.json");
        File.Delete(logFile);
        string learnedFile = Path.Combine(dir, "leaks_learned_test.json");
        File.Delete(learnedFile);
        var learning = Learning.Load(learnedFile);
        int learnedSaves = 0;
        var flow = new LeakFlow(leaks, logFile, () => mode, () => excluded, list => excluded = list, learning, () =>
        {
            learnedSaves++;
            learning.Save(learnedFile);
        })
        {
            Now = () => clock, RamInUse = () => ram, VramInUse = () => vram, PopupSeconds = 3,
            Show = window =>
            {
                _ = window.Handle;
                shown.Add(window);
            },
            Terminate = (path, pids) =>
            {
                killed.Add(path);
                return [];
            },
        };
        var procs = paths.Select(kv => new Native.Proc(kv.Key, 1, Path.GetFileName(kv.Value))).ToList();
        void Step(double seconds, int[] windows, bool game = false)
        {
            clock = T0.AddSeconds(seconds);
            flow.Pass(procs, windows.ToHashSet(), Nothing, game);
        }
        string Last() => leaks.Events.Count == 0 ? "" : leaks.Events[^1].Outcome;

        Step(0, [101]);
        Step(1, []);
        Step(120, []);
        bool none119 = shown.Count == 0;
        Step(121, []);
        var popup = shown.SingleOrDefault();
        var rowButtons = popup?.Controls.OfType<Button>().Where(b => b.Text is "Exclude" or "Close").Select(b => b.Text).ToList() ?? [];
        long style = popup == null ? 0 : GetWindowLongPtr(popup.Handle, -20).ToInt64();
        check(none119 && popup != null && popup.Body == LeakWindow.Message && popup.Body == "Applications below were closed by user, but still keep memory reserved. These are commonly known as Memory-leak. Wish to exclude or close them?" &&
            popup.Rows.Select(r => r.Name).SequenceEqual(["a.exe"]) && rowButtons.SequenceEqual(["Exclude", "Close"]) && popup.Remaining == 3 && (style & 0x08000088) == 0x08000088 && popup.TopMost && !popup.ShowInTaskbar,
            $"list mode: the pop-up opens when the 120 s rule finds a.exe (none at 119 s), with the leak message, one row with Exclude and Close, its own timer ({popup?.Remaining} s here), never taking focus (ex-style 0x{style:X8}: no-activate, tool window, topmost)");
        Click(popup?.Controls.OfType<Button>().FirstOrDefault(b => b.Text == "Close"));
        string closedNote = Last();
        ram = 19_700;
        vram = 3_800;
        Step(124, []);
        check(killed.SequenceEqual([@"C:\Apps\A\a.exe"]) && leaks.Found.Count == 0 && popup?.IsDisposed == true && flow.Popup == null && closedNote == "closed by you" &&
            Last() == "after closing it: RAM in use 20,000 -> 19,700 MB, VRAM in use 4,000 -> 3,800 MB",
            $"Close in the pop-up: a.exe ended ({string.Join(", ", killed)}), no longer listed, the pop-up closed, logged \"{closedNote}\", 2 s later \"{Last()}\"");

        Step(130, [102], true);
        Step(131, [], true);
        Step(251, [], true);
        var second = shown.Count == 2 ? shown[1] : null;
        for (int i = 0; i < 2; i++) second?.Tick();
        bool openAfterTwo = second is { IsDisposed: false };
        second?.Tick();
        string expiredNote = Last();
        check(second != null && openAfterTwo && second.IsDisposed && killed.Count == 1 && leaks.Found.Select(f => f.Name).SequenceEqual(["b.exe"]) &&
            expiredNote == "the pop-up closed by itself after 120 s, nothing done; it shows again after the game",
            $"pop-up during a game not answered: open after 2 of its 3 s, closed by itself after the 3rd, nothing closed, b.exe still listed; logged \"{expiredNote}\"");
        flow.GameEnded();
        var third = shown.Count == 3 ? shown[2] : null;
        check(third != null && third.Hostage && third.Body == LeakWindow.HostageMessage && third.Body.Contains("held memory hostage during your game") && third.Rows.Select(r => r.Name).SequenceEqual(["b.exe"]),
            $"after the game the unanswered list shows again with the other message: \"{third?.Body}\" ({string.Join(", ", third?.Rows.Select(r => r.Name) ?? [])})");
        Click(third?.Controls.OfType<Button>().FirstOrDefault(b => b.Text == "Exclude"));
        check(excluded.SequenceEqual(["b.exe"]) && leaks.Found.Count == 0 && third?.IsDisposed == true && Last() == "excluded by you: never listed or closed again" && killed.Count == 1,
            $"Exclude in the pop-up: b.exe saved to the exclusions ({string.Join(", ", excluded)}), no longer listed, not closed, the pop-up closed");

        mode = LeakMode.Automatic;
        Step(300, [103]);
        Step(301, []);
        Step(421, []);
        check(killed.LastOrDefault() == @"C:\Apps\C\c.exe" && shown.Count == 3 && leaks.Found.Count == 0 && leaks.Events.Any(e => e.Name == "c.exe" && e.Outcome.StartsWith("closed automatically: its window closed at 18:05:01")),
            $"automatic mode: c.exe closed on its own 120 s after its window closed, no pop-up, logged: {leaks.Events.LastOrDefault(e => e.Name == "c.exe")?.Outcome}");

        flow.Exclude("d.exe");
        string addedNote = Last();
        Step(500, [104]);
        Step(501, []);
        Step(621, []);
        bool untouched = !killed.Contains(@"C:\Apps\D\d.exe") && leaks.Found.Count == 0;
        flow.Include("d.exe");
        string removedNote = Last();
        mode = LeakMode.Unset;
        Step(700, [104]);
        Step(701, []);
        Step(821, []);
        check(addedNote == "added to the exclusions by you: never listed or closed" && untouched && removedNote == "removed from the exclusions by you: monitored again" && excluded.SequenceEqual(["b.exe"]) &&
            leaks.Found.Select(f => f.Name).SequenceEqual(["d.exe"]) && shown.Count == 3 && !killed.Contains(@"C:\Apps\D\d.exe"),
            $"an exclusion added by hand is neither listed nor closed; removed again, d.exe is monitored again; with no mode chosen yet it is listed on the page only (no pop-up, not closed)");

        if (leaks.Found.FirstOrDefault(f => f.Name == "d.exe") is { } listedD) flow.CloseByYou(listedD);
        string pageNote = Last();
        mode = LeakMode.List;
        Step(900, [101]);
        Step(901, []);
        Step(1021, []);
        var fourth = shown.Count == 4 ? shown[3] : null;
        Click(fourth?.Controls.OfType<Button>().FirstOrDefault(b => b.Text == "Close"));
        string learnedNote = Last();
        Step(1100, [101]);
        Step(1101, []);
        Step(1221, []);
        string autoNote = Last();
        var learnedBack = Learning.Load(learnedFile);
        check(pageNote == "closed by you" && fourth != null && fourth.Rows.Select(r => r.Name).SequenceEqual(["a.exe"]) && learnedNote == "closed by you (2 times): from now on it is closed automatically" &&
            autoNote == "closed automatically, you closed it 2 times: its window closed at 18:18:21, it is not in the tray and still held memory 120 s later" && shown.Count == 4 && leaks.Found.Count == 0 &&
            killed.Count(k => k == @"C:\Apps\A\a.exe") == 3 && learnedSaves == 3 && learnedBack.UserCloses("A.EXE") == 2 && learnedBack.UserCloses("d.exe") == 1,
            $"a.exe closed by you a 2nd time (\"{learnedNote}\"): its next leak is closed without a pop-up, \"{autoNote}\"; d.exe closed once on the page (\"{pageNote}\"); learned.json saved at once ({learnedSaves} saves): a.exe {learnedBack.UserCloses("a.exe")}, d.exe {learnedBack.UserCloses("d.exe")}");
        flow.Exclude("A.EXE");
        flow.Include("a.exe");
        int resetSaves = learnedSaves;
        Step(1300, [101]);
        Step(1301, []);
        Step(1421, []);
        var fifth = shown.Count == 5 ? shown[4] : null;
        var resetBack = Learning.Load(learnedFile);
        check(resetSaves == 4 && resetBack.UserCloses("a.exe") == 0 && resetBack.UserCloses("d.exe") == 1 && excluded.SequenceEqual(["b.exe"]) && fifth != null && fifth.Rows.Select(r => r.Name).SequenceEqual(["a.exe"]) &&
            killed.Count(k => k == @"C:\Apps\A\a.exe") == 3 && Last().EndsWith(": listed"),
            $"excluding a.exe forgets its count and saves learned.json ({resetSaves} saves, a.exe {resetBack.UserCloses("a.exe")}, d.exe {resetBack.UserCloses("d.exe")}); removed from the exclusions, its next leak is listed in the pop-up again, not closed");
        fifth?.Close();
        var saved = LeakLog.Load(logFile);
        check(saved.Count == leaks.Events.Count && saved.Count >= 10 && saved[^1] == leaks.Events[^1] && saved[0] == leaks.Events[0],
            $"memory leak log saved to {Path.GetFileName(logFile)} and read back: {saved.Count} entries, first \"{saved.FirstOrDefault()?.Outcome}\", last \"{saved.LastOrDefault()?.Outcome}\"");
        var many = new Leaks(_ => null, () => [], _ => 0);
        for (int i = 0; i < Leaks.Kept + 25; i++) many.Note(T0.AddSeconds(i), "x.exe", i, "note " + i);
        check(many.Events.Count == Leaks.Kept && many.Events[0].Outcome == "note 25", $"the log keeps the newest {Leaks.Kept} entries: {many.Events.Count}, oldest kept \"{many.Events[0].Outcome}\"");
        File.Delete(logFile);
        File.Delete(learnedFile);
    }

    static void Popup(Action<bool, string> check)
    {
        var rows = Enumerable.Range(1, 8).Select(i => new LeakProgram($@"C:\Apps\P{i}\program{i}.exe", $"program{i}.exe", [1000 + i], i * 512, T0.AddMinutes(i), T0.AddMinutes(i + 2))).ToList();
        using var popup = new LeakWindow(rows, false, 120);
        int expired = 0;
        popup.Expired += () => expired++;
        int rowButtons = popup.Controls.OfType<Button>().Count(b => b.Text is "Exclude" or "Close");
        var area = Screen.PrimaryScreen!.WorkingArea;
        bool corner = popup.Right == area.Right - (int)(16 * popup.DeviceDpi / 96f) && popup.Bottom == area.Bottom - (int)(16 * popup.DeviceDpi / 96f);
        popup.Tick();
        popup.Tick();
        int afterTwo = popup.Remaining;
        popup.SetRows(rows.Take(3).ToList(), false);
        int kept = popup.Remaining;
        popup.SetRows(rows, true);
        int restarted = popup.Remaining;
        popup.Location = new Point(-30000, -30000);
        popup.Show();
        using var picture = new Bitmap(popup.Width, popup.Height);
        popup.DrawToBitmap(picture, new Rectangle(0, 0, popup.Width, popup.Height));
        string file = Path.Combine(AppContext.BaseDirectory, "leak_popup.png");
        picture.Save(file, ImageFormat.Png);
        check(rowButtons == 2 * LeakWindow.MaxRows && corner && afterTwo == 118 && kept == 118 && restarted == 120 && expired == 0,
            $"pop-up with 8 programs: {LeakWindow.MaxRows} rows with Exclude and Close ({rowButtons} buttons), the rest named in its last line, at the bottom right of the screen ({corner}), countdown 120 -> {afterTwo} after 2 s, {kept} when a row goes away, {restarted} when a program is added; picture {file}");
        using var closing = new LeakWindow(rows.Take(1).ToList(), false, 120);
        int closingExpired = 0;
        closing.Expired += () => closingExpired++;
        Click(closing.Controls.OfType<Button>().Single(b => b.Text == Ui.Close.ToString()));
        using var short1 = new LeakWindow(rows.Take(1).ToList(), false, 1);
        int shortExpired = 0;
        short1.Expired += () => shortExpired++;
        short1.Tick();
        check(closingExpired == 0 && closing.IsDisposed && shortExpired == 1 && short1.IsDisposed, "the X closes the pop-up without counting as expired; the timer running out raises it once and closes the pop-up");
    }

    static void Page(Action<bool, string> check)
    {
        var paint = typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var mouseUp = typeof(Control).GetMethod("OnMouseUp", BindingFlags.Instance | BindingFlags.NonPublic)!;
        LeakProgram[] found = [new(@"C:\Apps\A\a.exe", "a.exe", [11, 12], 1_234, T0, T0.AddSeconds(120)), new(@"C:\Apps\B\b.exe", "b.exe", [13], 456, T0.AddMinutes(1), T0.AddMinutes(3))];
        LeakEvent[] events = [new(T0, "a.exe", 1_234, "listed"), new(T0.AddMinutes(1), "c.exe", 77, "closed automatically"), new(T0.AddMinutes(2), "x.exe", -1, "added to the exclusions by you")];
        var pictures = new List<string>();
        foreach (var (w, h, mode, filled) in new[] { (968, 780, LeakMode.List, true), (748, 520, LeakMode.Automatic, true), (968, 780, LeakMode.Unset, false) })
        {
            using var page = new LeaksPage { Size = new Size(w, h) };
            page.SetData(mode, filled ? found : [], filled ? ["x.exe", "chat.exe"] : [], filled ? events : []);
            using var picture = new Bitmap(w, h);
            using (var g = Graphics.FromImage(picture))
            {
                g.Clear(page.BackColor);
                paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
            }
            string file = Path.Combine(AppContext.BaseDirectory, $"leaks_page_{mode}_{w}x{h}.png");
            picture.Save(file, ImageFormat.Png);
            pictures.Add(file);
        }
        using var clicked = new LeaksPage();
        float f = clicked.DeviceDpi / 96f;
        clicked.Size = new Size((int)(968 * f), (int)(2000 * f));
        clicked.SetData(LeakMode.List, found, ["x.exe"], events);
        var seen = new List<string>();
        clicked.ModeRequested += m => seen.Add("mode " + m);
        clicked.ExcludeRequested += l => seen.Add("exclude " + l.Name);
        clicked.CloseRequested += l => seen.Add("close " + l.Name);
        clicked.RemoveRequested += n => seen.Add("remove " + n);
        clicked.AddRequested += () => seen.Add("add");
        using (var picture = new Bitmap(clicked.Width, clicked.Height))
        using (var g = Graphics.FromImage(picture))
            paint.Invoke(clicked, [new PaintEventArgs(g, new Rectangle(0, 0, clicked.Width, clicked.Height))]);
        var labels = clicked.Targets.Select(t => (t.Label, Center: new PointF(t.Rect.X + t.Rect.Width / 2, t.Rect.Y + t.Rect.Height / 2))).ToList();
        foreach (var (_, center) in labels) mouseUp.Invoke(clicked, [new MouseEventArgs(MouseButtons.Left, 1, (int)((center.X + 1) * f), (int)((center.Y + 1) * f), 0)]);
        string[] expected = ["mode Automatic", "mode List", "close a.exe", "exclude a.exe", "close b.exe", "exclude b.exe", "add", "remove x.exe"];
        check(labels.Select(l => l.Label).SequenceEqual(expected) && seen.SequenceEqual(expected),
            $"memory leak page: every button raises its own action when clicked: {string.Join(", ", seen)}; pictures {string.Join(", ", pictures.Select(Path.GetFileName))}");
        check(LeaksPage.Notice(LeakMode.List).StartsWith("Every program that is not in your exclusions is monitored.") && LeaksPage.Notice(LeakMode.Automatic).EndsWith("closes it and keeps a log.") && LeaksPage.ModeName(LeakMode.Unset) == "not chosen yet",
            "memory leak page: it says that every program not excluded is monitored, and what happens in each mode");
        using var picker = new LeakPicker([("a.exe", 10), ("browser.exe", 2_048)]);
        int items = picker.List.Items.Count;
        picker.List.SelectedIndex = 1;
        picker.Pick();
        using var empty = new LeakPicker([]);
        empty.Pick();
        check(items == 2 && picker.Choice == "browser.exe" && empty.Choice == null, $"exclusion picker: {items} running programs listed with their memory, the selected one is returned ({picker.Choice}), nothing with an empty list");
    }

    static void OnUiThread(Action<bool, string> check, Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                action();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) check(false, "leak window checks stopped by " + error);
    }

    [DllImport("user32.dll")]
    static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
}
