using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using AxiomPackagePriority;

static class DialogsTests
{
    const string Cause = "the memory clock offset of +1,200 MHz is probably too high for this game.", Safe = "core clock +150 MHz, memory clock +600 MHz, power limit 100%.";
    static readonly string Close = Ui.Close.ToString();
    static readonly Point OffScreen = new(-30000, -30000);

    sealed record Seen(bool Hidden, FormStartPosition Start, FormBorderStyle Border, bool TopMost, bool TopMostStyle, bool InTaskbar, int Dpi, string Title, string Body, string[] Buttons, string? Focus, Color[] Pixels, int Width, Rectangle[] Choices);

    public static void Run(Action<bool, string> check)
    {
        try
        {
            check(Dialogs.AfterburnerRunning([new(10, 4, "explorer.exe"), new(20, 10, "MSIAfterburner.exe")]) && Dialogs.AfterburnerRunning([new(30, 4, "msiafterburner.EXE")]),
                "AfterburnerRunning: MSIAfterburner.exe in the list, also written in another case: true");
            check(!Dialogs.AfterburnerRunning([new(10, 4, "explorer.exe"), new(40, 4, "MSIAfterburner"), new(50, 4, "RTSS.exe"), default]) && !Dialogs.AfterburnerRunning([]),
                "AfterburnerRunning: other programs, MSIAfterburner without .exe, an entry without a name, an empty list: false");
        }
        catch (Exception e)
        {
            check(false, $"AfterburnerRunning: {e.GetType().Name}: {e.Message}");
        }
        string output = AppContext.BaseDirectory;
        OnUiThread(check, () =>
        {
            using var owner = new Form { StartPosition = FormStartPosition.Manual, Location = OffScreen, ShowInTaskbar = false, TopMost = true, FormBorderStyle = FormBorderStyle.None };
            owner.Show();
            foreach (var (name, ask, title, buttons, values, safe) in Cases())
            {
                string picture = Path.Combine(output, $"dialog_{name}_96dpi.png");
                for (int i = 0; i < buttons.Length; i++)
                {
                    string text = buttons[i];
                    var (result, seen) = Simulate(check, $"{name} \"{text}\"", owner, ask, d => Find(d, text).PerformClick(), i == 0 ? picture : null);
                    check(seen is { Hidden: true } && Equals(result, values[i]), $"{name}: \"{text}\" -> {Show(result)}" + Late(seen));
                    if (i > 0 || seen == null) continue;
                    check(seen.Start == FormStartPosition.CenterScreen && seen.Border == FormBorderStyle.None && seen.TopMost && seen.TopMostStyle && !seen.InTaskbar && seen.Dpi == 96 && seen.Title == title && seen.Buttons.SequenceEqual(buttons),
                        $"{name}: borderless ({seen.Border}), TopMost (WS_EX_TOPMOST {seen.TopMostStyle}), not in the taskbar ({!seen.InTaskbar}), created centered on the screen ({seen.Start}), {seen.Dpi} DPI, title \"{seen.Title}\", buttons left to right: {string.Join(" | ", seen.Buttons)}");
                    Color[] expected = [Ui.Back, Ui.Side, Ui.Gold, buttons.Length == 1 ? Ui.Gold : Ui.Back];
                    check(seen.Pixels.Select(c => c.ToArgb()).SequenceEqual(expected.Select(c => c.ToArgb())),
                        $"{name} picture at 96 DPI ({picture}): background, header, first button border and inside {string.Join(", ", seen.Pixels.Select(Hex))}");
                    int words = seen.Body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                    check(words <= 120 && buttons.All(seen.Body.Contains) && (buttons.Length == 1 || seen.Body.Contains("Esc")),
                        $"{name}: body of {words} words (at most 120) names every button" + (buttons.Length == 1 ? "" : " and Esc"));
                    if (buttons.Length == 1)
                        check(seen.Body.Contains("Sample Game has crashed 6 times.") && seen.Body.Contains(Cause) && seen.Body.Contains(Safe),
                            "ShowCrashes: the body names the program, the number of crashes, the possible cause and the safe settings it was given");
                }
                var (escaped, onEsc) = Simulate(check, name + " Esc", owner, ask, d => Press(d, 0x1B, false), null);
                check(onEsc is { Hidden: true } && Equals(escaped, safe), $"{name}: Esc -> {Show(escaped)}" + Late(onEsc));
                var others = new (string Way, Action<Dialog> Act)[] { ("the close button", d => Find(d, Close).PerformClick()), ("Enter", d => Press(d, 0x0D, false)), ("Space", d => Press(d, 0x20, true)) }
                    .Select(o => (o.Way, Answer: Simulate(check, $"{name} {o.Way}", owner, ask, o.Act, null))).ToList();
                check(others.All(o => o.Answer.Seen is { Hidden: true } look && look.Focus == Close && Equals(o.Answer.Result, safe)),
                    $"{name}: focus starts on the close button; it, Enter and Space each give {Show(safe)}: " + string.Join(", ", others.Select(o => $"{o.Way} -> {Show(o.Answer.Result)}, focus {(o.Answer.Seen?.Focus == Close ? "close button" : o.Answer.Seen?.Focus ?? "none")}" + Late(o.Answer.Seen))));
            }
            string[] three = ["Stability scan first", "Keep Afterburner (reports only)", "A.P.P. tunes the GPU"];
            Func<IWin32Window?, object?> askThree = o => Dialogs.Ask(o, "Three long buttons", "Three buttons whose labels are too long for the usual 520 pixels make the dialog wider, and this body text still wraps over more than one line at that width.", false, three);
            var picks = three.Select((text, i) => Simulate(check, $"Ask with three buttons \"{text}\"", owner, askThree, d => Find(d, text).PerformClick(), i == 0 ? Path.Combine(output, "dialog_three_buttons_96dpi.png") : null)).ToList();
            var (none, noneSeen) = Simulate(check, "Ask with three buttons Esc", owner, askThree, d => Press(d, 0x1B, false), null);
            var row = picks[0].Seen;
            check(picks.Select(p => p.Result).SequenceEqual(new object?[] { 0, 1, 2 }) && picks.All(p => p.Seen is { Hidden: true }) && Equals(none, -1) && noneSeen != null && row != null && row.Buttons.SequenceEqual(three) &&
                row.Width > 520 && row.Choices[0].Left == 24 && row.Choices[^1].Right == row.Width - 24 && row.Choices.Zip(row.Choices.Skip(1)).All(p => p.Second.Left - p.First.Right == 8),
                $"Ask with three long buttons: each gives its index ({string.Join(", ", picks.Select(p => Show(p.Result)))}), Esc {Show(none)}; the dialog widens to {row?.Width} px, 24 px margins and 8 px gaps: {string.Join(" ", row?.Choices.Select(b => $"{b.Left}-{b.Right}") ?? [])}" + Late(noneSeen));
        });
    }

    public static void Live()
    {
        string output = AppContext.BaseDirectory;
        Action<bool, string> report = (ok, what) => Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        OnUiThread(report, () =>
        {
            using var owner = new Form { StartPosition = FormStartPosition.Manual, Location = Screen.PrimaryScreen!.WorkingArea.Location, ShowInTaskbar = false };
            foreach (var (name, ask, _, _, _, _) in Cases())
            {
                string file = Path.Combine(output, $"dialog_{name}_live.png");
                var (result, seen) = Simulate(report, name + " live", owner, ask, d =>
                {
                    var timer = new System.Windows.Forms.Timer { Interval = 3000 };
                    timer.Tick += (_, _) =>
                    {
                        try
                        {
                            timer.Dispose();
                            using (var shot = new Bitmap(d.Width, d.Height))
                            {
                                using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(d.Location, Point.Empty, d.Size);
                                shot.Save(file, ImageFormat.Png);
                            }
                            var area = Screen.FromControl(d).WorkingArea;
                            var middle = new Point(Math.Max(area.X, area.X + (area.Width - d.Width) / 2), Math.Max(area.Y, area.Y + (area.Height - d.Height) / 2));
                            Console.WriteLine($"info {name} on screen at {d.Bounds}, {d.DeviceDpi} DPI, working area {area}, centered {d.Location == middle}, TopMost {d.TopMost}, focus on the close button {d.ActiveControl == Find(d, Close)}, picture {file}");
                        }
                        catch (Exception e)
                        {
                            report(false, $"{name} live: {e.GetType().Name} in the capture: {e.Message}");
                        }
                        d.Close();
                    };
                    timer.Start();
                }, null, false, 10000);
                Console.WriteLine($"info {name} closed by the test after 3 s: {Show(result)}" + Late(seen));
            }
        });
    }

    static (string Name, Func<IWin32Window?, object?> Ask, string Title, string[] Buttons, object?[] Values, object? Safe)[] Cases() =>
    [
        ("AskTuneMethod", o => Dialogs.AskTuneMethod(o), "How should A.P.P. find your GPU's limits?", ["Stability scan first", "Learn while I play"], [TuneMethod.Scan, TuneMethod.NoScan], TuneMethod.Unset),
        ("AskTrim", o => Dialogs.AskTrim(o), "Free up memory when it runs low?", ["Allow", "Don't allow"], [true, false], null),
        ("AskLeaks", o => Dialogs.AskLeaks(o), "Programs that keep memory after you close them", ["Show list of programs", "Automatic management"], [LeakMode.List, LeakMode.Automatic], LeakMode.Unset),
        ("AskAfterburner", o => Dialogs.AskAfterburner(o), "MSI Afterburner is running", ["A.P.P. tunes the GPU", "Keep Afterburner (reports only)"], [GpuOwner.App, GpuOwner.Afterburner], GpuOwner.Unset),
        ("ShowCrashes", o =>
        {
            Dialogs.ShowCrashes(o, "Sample Game", 6, Cause, Safe);
            return "returned";
        }, "Sample Game keeps crashing", ["OK"], ["returned"], "returned"),
    ];

    static (object? Result, Seen? Seen) Simulate(Action<bool, string> check, string what, Form owner, Func<IWin32Window?, object?> ask, Action<Dialog> act, string? picture, bool offScreen = true, int patience = 5000)
    {
        Seen? seen = null;
        bool failed = false;
        void Guard(string where, Form? dialog, Action step)
        {
            try
            {
                step();
            }
            catch (Exception e)
            {
                failed = true;
                check(false, $"{what}: {e.GetType().Name} in the {where}: {e.Message}");
                dialog?.Close();
            }
        }
        using var watchdog = new System.Windows.Forms.Timer { Interval = patience };
        watchdog.Tick += (_, _) => Guard("time limit", null, () =>
        {
            watchdog.Stop();
            failed = true;
            foreach (var open in Application.OpenForms.OfType<Dialog>().ToList()) open.Close();
        });
        void Rescue(object? sender, EventArgs e) => Guard("idle rescue", null, () =>
        {
            Application.Idle -= Rescue;
            foreach (var open in Application.OpenForms.OfType<Dialog>().ToList())
            {
                failed = true;
                check(false, $"{what}: the dialog was shown at {open.Location} without being moved off-screen; closed at once");
                open.Close();
            }
        });
        void Modal(object? sender, EventArgs e) => Guard("modal hook", null, () =>
        {
            if (owner.OwnedForms.OfType<Dialog>().LastOrDefault(d => !d.IsDisposed) is not { } dialog) return;
            bool hidden = !dialog.Visible;
            var start = dialog.StartPosition;
            if (offScreen)
            {
                dialog.StartPosition = FormStartPosition.Manual;
                dialog.Location = OffScreen;
                Application.Idle -= Rescue;
            }
            dialog.Shown += (_, _) => Guard("Shown handler", dialog, () =>
            {
                seen = Look(dialog, hidden, start, picture);
                dialog.BeginInvoke(() => Guard("simulated input", dialog, () => act(dialog)));
            });
        });
        Application.EnterThreadModal += Modal;
        if (offScreen) Application.Idle += Rescue;
        watchdog.Start();
        try
        {
            object? result = ask(owner);
            return (result, failed ? null : seen);
        }
        finally
        {
            Application.EnterThreadModal -= Modal;
            Application.Idle -= Rescue;
        }
    }

    static Seen Look(Dialog d, bool hidden, FormStartPosition start, string? picture)
    {
        var choices = d.Controls.OfType<Button>().Where(b => b.Text != Close).OrderBy(b => b.Left).ToList();
        Color[] pixels = [];
        if (picture != null)
        {
            using var bitmap = new Bitmap(d.Width, d.Height);
            d.DrawToBitmap(bitmap, new Rectangle(0, 0, d.Width, d.Height));
            bitmap.Save(picture, ImageFormat.Png);
            var first = choices[0];
            pixels = [Pixel(bitmap, 10, bitmap.Height - 10), Pixel(bitmap, bitmap.Width - 60, 30), Pixel(bitmap, first.Left, first.Top + first.Height / 2), Pixel(bitmap, first.Left + 4, first.Top + 4)];
        }
        return new Seen(hidden, start, d.FormBorderStyle, d.TopMost, (GetWindowLongPtr(d.Handle, -20).ToInt64() & 0x8) != 0, d.ShowInTaskbar, d.DeviceDpi, d.Text, d.Body,
            [.. choices.Select(b => b.Text)], (d.ActiveControl as Button)?.Text, pixels, d.ClientSize.Width, [.. choices.Select(b => b.Bounds)]);
    }

    static Color Pixel(Bitmap picture, int x, int y) => x >= 0 && y >= 0 && x < picture.Width && y < picture.Height ? picture.GetPixel(x, y) : Color.Empty;

    static void Press(Dialog d, int key, bool release)
    {
        IntPtr target = d.ActiveControl?.Handle ?? d.Handle;
        PostMessage(target, 0x100, key, 1);
        if (release) PostMessage(target, 0x101, key, unchecked((nint)0xC0000001));
    }

    static Button Find(Dialog d, string text) => d.Controls.OfType<Button>().Single(b => b.Text == text);

    static string Show(object? value) => value?.ToString() ?? "null";

    static string Late(Seen? seen) => seen == null ? " (FAIL: not seen, not closed within the time limit, or an exception in the test)" : "";

    static string Hex(Color c) => c.IsEmpty ? "outside the picture" : $"#{c.R:X2}{c.G:X2}{c.B:X2}";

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
        if (error != null) check(false, "dialog checks stopped by " + error);
    }

    [DllImport("user32.dll")]
    static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
}
