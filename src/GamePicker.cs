using System.Diagnostics;

namespace AxiomPackagePriority;

sealed record Candidate(string Name, string Path, string Source);

sealed class GamePicker : Form
{
    static readonly Font ButtonFont = new("Segoe UI Semibold", 9.75f);
    const string DetectedHint = "Programs that are not on A.P.P.'s games list yet, from your launchers' game folders, Windows' installed apps, Windows Game Bar's games and the programs running now.";
    const string BrowseHint = "Pick the game's program file (.exe) yourself, for a game none of those lists has.";

    readonly List<Candidate> detected;
    readonly Button detectedTab, browseTab, browse, add;
    readonly ListBox list;
    readonly Label hint, where, picked;
    string? browsed;
    bool browsing;

    public (string Name, string Path)? Choice { get; private set; }

    public GamePicker(IReadOnlyList<Candidate> detected)
    {
        this.detected = [.. detected];
        float s = DeviceDpi / 96f;
        int Px(float value) => (int)(value * s);
        Text = "Add a game";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Ui.Back;
        ForeColor = Ui.Text;
        ClientSize = new Size(Px(640), Px(508));
        detectedTab = Flat("Detected programs", new Rectangle(Px(16), Px(12), Px(200), Px(34)));
        browseTab = Flat("Browse for a program", new Rectangle(Px(224), Px(12), Px(200), Px(34)));
        hint = new Label { Bounds = new Rectangle(Px(16), Px(56), Px(608), Px(42)), ForeColor = Ui.Muted, Font = Ui.Font(14 * s) };
        list = new ListBox { Bounds = new Rectangle(Px(16), Px(102), Px(608), Px(300)), BackColor = Ui.Panel, ForeColor = Ui.Text, BorderStyle = BorderStyle.FixedSingle, Font = Ui.Font(15 * s), IntegralHeight = false };
        list.Items.AddRange([.. this.detected.Select(c => $"{c.Name}   ·   {c.Source}")]);
        where = new Label { Bounds = new Rectangle(Px(16), Px(408), Px(608), Px(40)), ForeColor = Ui.Muted, Font = Ui.Font(13 * s) };
        browse = Flat("Browse…", new Rectangle(Px(16), Px(102), Px(120), Px(34)));
        picked = new Label { Bounds = new Rectangle(Px(16), Px(146), Px(608), Px(60)), ForeColor = Ui.Text, Font = Ui.Font(14 * s), Text = "No program picked yet." };
        add = new Button { Text = "Add", Bounds = new Rectangle(Px(424), Px(458), Px(96), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Gold, ForeColor = Color.Black, Font = ButtonFont, FlatAppearance = { BorderColor = Ui.Gold } };
        var cancel = new Button { Text = "Cancel", Bounds = new Rectangle(Px(528), Px(458), Px(96), Px(34)), FlatStyle = FlatStyle.Flat, BackColor = Ui.Back, ForeColor = Ui.Gold, Font = ButtonFont, FlatAppearance = { BorderColor = Ui.Gold }, DialogResult = DialogResult.Cancel };
        detectedTab.Click += (_, _) => Switch(false);
        browseTab.Click += (_, _) => Switch(true);
        list.SelectedIndexChanged += (_, _) => Switch(false);
        list.DoubleClick += (_, _) => Pick();
        browse.Click += (_, _) => Browse();
        add.Click += (_, _) => Pick();
        Controls.AddRange([detectedTab, browseTab, hint, list, where, browse, picked, add, cancel]);
        AcceptButton = add;
        CancelButton = cancel;
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        Switch(false);
    }

    internal ListBox List => list;

    internal bool Browsing => browsing;

    static Button Flat(string text, Rectangle bounds) => new()
    {
        Text = text, Bounds = bounds, FlatStyle = FlatStyle.Flat, BackColor = Ui.Back, ForeColor = Ui.Gold, Font = ButtonFont, Cursor = Cursors.Hand,
        FlatAppearance = { BorderColor = Ui.Gold, BorderSize = 1, MouseOverBackColor = Ui.Line, MouseDownBackColor = Ui.Line },
    };

    string? Current() => browsing ? browsed : list.SelectedIndex >= 0 ? detected[list.SelectedIndex].Path : null;

    internal void Switch(bool toBrowse)
    {
        browsing = toBrowse;
        foreach (var (tab, on) in new[] { (detectedTab, !toBrowse), (browseTab, toBrowse) })
        {
            tab.BackColor = on ? Ui.Gold : Ui.Back;
            tab.ForeColor = on ? Color.Black : Ui.Gold;
            tab.FlatAppearance.MouseOverBackColor = tab.FlatAppearance.MouseDownBackColor = on ? Ui.Gold : Ui.Line;
        }
        list.Visible = where.Visible = !toBrowse;
        browse.Visible = picked.Visible = toBrowse;
        hint.Text = toBrowse ? BrowseHint : detected.Count == 0 ? "No program was found that is not on A.P.P.'s games list yet. Use Browse for a program." : DetectedHint;
        where.Text = !toBrowse && list.SelectedIndex >= 0 ? detected[list.SelectedIndex].Path : "";
        add.Enabled = Current() != null;
    }

    void Browse()
    {
        using var dialog = new OpenFileDialog { Title = "Pick the game's program", Filter = "Programs (*.exe)|*.exe", CheckFileExists = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) Use(dialog.FileName);
    }

    internal void Use(string path)
    {
        browsed = Path.GetFullPath(path);
        picked.Text = browsed;
        Switch(true);
    }

    internal void Pick()
    {
        if (Current() is not string path) return;
        Choice = (browsing ? Title(path) : detected[list.SelectedIndex].Name, path);
        DialogResult = DialogResult.OK;
        Close();
    }

    public static string Title(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            foreach (string? text in new[] { info.ProductName, info.FileDescription })
                if (!string.IsNullOrWhiteSpace(text)) return text.Trim();
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
        }
        return Path.GetFileNameWithoutExtension(path);
    }

    public static List<Candidate> Candidates(IReadOnlyList<LauncherEntry> launchers, IEnumerable<(string Name, string Path)> installed, IEnumerable<string> gameBar, IEnumerable<string> running)
    {
        var games = launchers.SelectMany(l => l.Games).Where(g => g.Confirmed == true).SelectMany(g => g.Exes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. launchers.SelectMany(l => l.Games.Where(g => g.Confirmed != true).SelectMany(g => g.Exes.Select(exe => new Candidate(g.Name, exe, l.Name + " folder"))))
            .Concat(installed.Select(i => new Candidate(i.Name, i.Path, "installed app")))
            .Concat(gameBar.Select(path => new Candidate(Title(path), path, "Game Bar game")))
            .Concat(running.Select(path => new Candidate(Title(path), path, "running now")))
            .Where(c => !games.Contains(c.Path)).DistinctBy(c => c.Path, StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase)];
    }

    public static (string Name, string Path)? Choose(IWin32Window? owner, IReadOnlyList<Candidate> detected)
    {
        using var picker = new GamePicker(detected);
        return picker.ShowDialog(owner) == DialogResult.OK ? picker.Choice : null;
    }
}
