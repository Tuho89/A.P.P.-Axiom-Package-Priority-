namespace AxiomPackagePriority;

sealed class Dialog : Form
{
    const char Warning = '';
    readonly string title;
    readonly bool warning;
    readonly RectangleF titleBox, bodyBox;

    public string Body { get; }
    public int Choice { get; private set; } = -1;

    public Dialog(string title, string body, bool warning, params string[] buttons)
    {
        (this.title, Body, this.warning) = (title, body, warning);
        float s = DeviceDpi / 96f;
        int Px(float value) => (int)(value * s);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Ui.Back;
        Text = title;
        var font = Ui.Font(13 * s, true);
        int[] widths = [.. buttons.Select(text => Math.Max(Px(96), TextRenderer.MeasureText(text, font).Width + Px(32)))];
        int row = widths.Sum() + Px(8) * Math.Max(0, widths.Length - 1), width = Math.Max(Px(520), row + Px(48));
        float w = width / s, left = warning ? 56 : 24;
        using (var image = new Bitmap(1, 1))
        using (var g = Ui.Prepare(Graphics.FromImage(image), DeviceDpi))
        {
            titleBox = new RectangleF(left, 62, w - left - 24, g.MeasureString(title, Ui.Font(19, true), (int)(w - left - 24)).Height + 2);
            bodyBox = new RectangleF(24, titleBox.Bottom + 10, w - 48, g.MeasureString(body, Ui.Font(15), (int)(w - 48)).Height + 4);
        }
        int top = Px(bodyBox.Bottom + 20), x = width - Px(24) - row;
        ClientSize = new Size(width, top + Px(34) + Px(20));
        for (int i = 0; i < buttons.Length; i++)
        {
            int index = i;
            bool filled = buttons.Length == 1;
            var button = new Button
            {
                Text = buttons[i], Font = font, Bounds = new Rectangle(x, top, widths[i], Px(34)), FlatStyle = FlatStyle.Flat, UseCompatibleTextRendering = false, DialogResult = DialogResult.OK,
                BackColor = filled ? Ui.Gold : Ui.Back, ForeColor = filled ? Color.Black : Ui.Gold, Cursor = Cursors.Hand,
                FlatAppearance = { BorderColor = Ui.Gold, BorderSize = 1, MouseOverBackColor = filled ? Ui.Gold : Ui.Line, MouseDownBackColor = filled ? Ui.Gold : Ui.Line },
            };
            button.Click += (_, _) => Choice = index;
            Controls.Add(button);
            x += widths[i] + Px(8);
        }
        var close = new Button
        {
            Text = Ui.Close.ToString(), Font = Ui.Font(12 * s, false, "Segoe MDL2 Assets"), Bounds = new Rectangle(width - Px(42), Px(6), Px(34), Px(32)), FlatStyle = FlatStyle.Flat, UseCompatibleTextRendering = false,
            BackColor = Ui.Side, ForeColor = Ui.Muted, Cursor = Cursors.Hand, FlatAppearance = { BorderSize = 0, MouseOverBackColor = Ui.Line, MouseDownBackColor = Ui.Line },
        };
        Controls.Add(close);
        CancelButton = close;
        ActiveControl = close;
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
        float s = DeviceDpi / 96f, w = ClientSize.Width / s, h = ClientSize.Height / s;
        using (var side = new SolidBrush(Ui.Side)) g.FillRectangle(side, 0, 0, w, 44);
        using (var line = new Pen(Ui.Line)) g.DrawLine(line, 0, 44, w, 44);
        Ui.Logo(g, 16, 10, 24);
        Ui.Write(g, "Axiom Package Priority (A.P.P.)", 48, 11, 16, Ui.Text, true);
        if (warning) Ui.Glyph(g, Warning, 22, titleBox.Y + 1, 22, Ui.Gold);
        using (var gold = new SolidBrush(Ui.Gold)) g.DrawString(title, Ui.Font(19, true), gold, titleBox);
        using (var text = new SolidBrush(Ui.Text)) g.DrawString(Body, Ui.Font(15), text, bodyBox);
        using var pen = new Pen(Color.FromArgb(150, Ui.Gold));
        using var border = Ui.Rounded(new RectangleF(0.5f, 0.5f, w - 1, h - 1), 8);
        g.DrawPath(pen, border);
    }
}

static class Dialogs
{
    const string Later = "Press Esc or close this window to decide later; A.P.P. asks again the next time it starts.";

    public static int Ask(IWin32Window? owner, string title, string body, bool warning, params string[] buttons)
    {
        using var dialog = new Dialog(title, body, warning, buttons);
        dialog.ShowDialog(owner);
        return dialog.Choice;
    }

    public static TuneMethod AskTuneMethod(IWin32Window? owner) => Ask(owner, "How should A.P.P. find your GPU's limits?",
        "A.P.P. can tune your graphics card (GPU) for each game. First it must find the highest settings your card can run safely.\n\n" +
        "Stability scan first: a one-time test of about 30 minutes with your games closed, repeated after each graphics driver update. The screen can go black for a few seconds when the driver resets during the test.\n\n" +
        "Learn while I play: no test; the GPU settings rise a little after each play session without a crash and step back after a crash. A game can occasionally crash while A.P.P. learns.\n\n" + Later,
        false, "Stability scan first", "Learn while I play") switch { 0 => TuneMethod.Scan, 1 => TuneMethod.NoScan, _ => TuneMethod.Unset };

    public static bool? AskTrim(IWin32Window? owner) => Ask(owner, "Free up memory when it runs low?",
        "When less than 10% of your memory (RAM) is free, A.P.P. can trim the memory of the biggest idle background programs, to keep room for your game.\n\n" +
        "Allow: A.P.P. does this automatically. A trimmed program can be slower for a moment when you switch back to it.\n\n" +
        "Don't allow: A.P.P. never trims other programs' memory.\n\n" + Later,
        false, "Allow", "Don't allow") switch { 0 => true, 1 => false, _ => null };

    public static LeakMode AskLeaks(IWin32Window? owner) => Ask(owner, "Programs that keep memory after you close them",
        "Some programs keep their memory (RAM and VRAM) reserved after you close them. These are commonly known as memory leaks. AXIOM can handle that: when you close a program that does not move to the tray, AXIOM checks 120 seconds later whether it still holds memory.\n\n" +
        "Show list of programs: AXIOM lists such programs and you choose to exclude or close each one.\n\n" +
        "Automatic management: AXIOM closes them on its own and keeps a log. Excluded programs are never closed.\n\n" + Later,
        false, "Show list of programs", "Automatic management") switch { 0 => LeakMode.List, 1 => LeakMode.Automatic, _ => LeakMode.Unset };

    public static GpuOwner AskAfterburner(IWin32Window? owner) => Ask(owner, "MSI Afterburner is running",
        "Two programs cannot control the graphics card at the same time, so choose which one does.\n\n" +
        "A.P.P. tunes the GPU: A.P.P. sets your graphics card for each game. You must then stop MSI Afterburner from applying its own profile at startup.\n\n" +
        "Keep Afterburner (reports only): MSI Afterburner stays in control. A.P.P. only makes reports of your game sessions and does not change the graphics card.\n\n" +
        "Press Esc or close this window to decide later.",
        true, "A.P.P. tunes the GPU", "Keep Afterburner (reports only)") switch { 0 => GpuOwner.App, 1 => GpuOwner.Afterburner, _ => GpuOwner.Unset };

    public static void ShowCrashes(IWin32Window? owner, string program, int crashes, string cause, string safe) =>
        Ask(owner, program + " keeps crashing", $"{program} has crashed {crashes} times.\n\nThe cause could be: {cause}\n\nSuggested safe settings: {safe}\n\nOK closes this message.", true, "OK");

    public static bool AfterburnerRunning(IEnumerable<Native.Proc> procs) => procs.Any(p => string.Equals(p.Name, "MSIAfterburner.exe", StringComparison.OrdinalIgnoreCase));
}
