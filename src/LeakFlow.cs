namespace AxiomPackagePriority;

sealed class LeakFlow
{
    public const int LearnAfter = 2;

    readonly string logPath;
    readonly Func<LeakMode> mode;
    readonly Func<string[]> exclusions;
    readonly Action<string[]> saveExclusions;
    readonly Learning learning;
    readonly Action saveLearning;
    readonly HashSet<string> hostage = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(DateTime Due, long Ram, long? Vram, string Name, long PrivateMB)> checks = [];
    bool playing;

    public Leaks Leaks { get; }
    public LeakWindow? Popup { get; private set; }
    public Func<DateTime> Now { get; init; } = () => DateTime.Now;
    public Func<long> RamInUse { get; init; } = () => Memory.Read() is var m ? m.TotalMB - m.AvailableMB : 0;
    public Func<long?> VramInUse { get; init; } = () => Nvml.Read()?.VramUsedMB;
    public Func<string, IEnumerable<int>, List<string>> Terminate { get; init; } = Native.Terminate;
    public Action<LeakWindow> Show { get; init; } = window => window.Show();
    public int PopupSeconds { get; init; } = 120;

    public LeakFlow(Leaks leaks, string logPath, Func<LeakMode> mode, Func<string[]> exclusions, Action<string[]> saveExclusions, Learning learning, Action saveLearning)
    {
        (Leaks, this.logPath, this.mode, this.exclusions, this.saveExclusions, this.learning, this.saveLearning) = (leaks, logPath, mode, exclusions, saveExclusions, learning, saveLearning);
        Leaks.Events.AddRange(LeakLog.Load(logPath).TakeLast(Leaks.Kept));
    }

    public void Pass(IReadOnlyList<Native.Proc> procs, IReadOnlySet<int> windows, IReadOnlySet<string> games, bool game)
    {
        playing = game;
        var now = Now();
        var current = mode();
        var newly = Leaks.Pass(now, procs, windows, new HashSet<string>(exclusions(), StringComparer.OrdinalIgnoreCase), games);
        foreach (var leak in newly)
        {
            int closes = learning.UserCloses(leak.Name);
            if (current == LeakMode.Automatic) Close(leak, "closed automatically: its window closed at " + $"{leak.Closed:HH:mm:ss}, it is not in the tray and still held memory 120 s later");
            else if (closes >= LearnAfter) Close(leak, $"closed automatically, you closed it {closes} times: its window closed at {leak.Closed:HH:mm:ss}, it is not in the tray and still held memory 120 s later");
            else Leaks.Note(now, leak.Name, leak.PrivateMB, $"its window closed at {leak.Closed:HH:mm:ss}, it is not in the tray and still holds memory 120 s later: listed");
        }
        if (current == LeakMode.List && newly.Any(n => Leaks.Found.Any(f => f.Path == n.Path))) Open(Leaks.Found, false);
        else Refresh();
        foreach (var check in checks.Where(c => c.Due <= now).ToList())
        {
            checks.Remove(check);
            long ram = RamInUse();
            long? vram = VramInUse();
            Leaks.Note(now, check.Name, check.PrivateMB, $"after closing it: RAM in use {check.Ram:N0} -> {ram:N0} MB" + (check.Vram is long before && vram is long after ? $", VRAM in use {before:N0} -> {after:N0} MB" : ""));
        }
        if (Leaks.Dirty) Save();
    }

    public void GameEnded()
    {
        var held = hostage.ToHashSet(StringComparer.OrdinalIgnoreCase);
        hostage.Clear();
        var rows = Leaks.Found.Where(f => held.Contains(f.Path)).ToList();
        if (rows.Count == 0 || mode() != LeakMode.List) return;
        if (Popup is { IsDisposed: false } open && !open.Hostage) open.SetRows(Leaks.Found, true);
        else Open(rows, true, held);
    }

    public void Close(LeakProgram leak, string how)
    {
        long ram = RamInUse();
        long? vram = VramInUse();
        var failures = Terminate(leak.Path, leak.Pids);
        var now = Now();
        if (failures.Count == 0) Leaks.Forget(leak.Path);
        Leaks.Note(now, leak.Name, leak.PrivateMB, failures.Count == 0 ? how : $"could not be closed: {string.Join("; ", failures)}");
        if (failures.Count < leak.Pids.Length) checks.Add((now.AddSeconds(2), ram, vram, leak.Name, leak.PrivateMB));
        Refresh();
        Save();
    }

    public void CloseByYou(LeakProgram leak)
    {
        learning.AddUserClose(leak.Name);
        saveLearning();
        int closes = learning.UserCloses(leak.Name);
        Close(leak, closes >= LearnAfter ? $"closed by you ({closes} times): from now on it is closed automatically" : "closed by you");
    }

    public void Exclude(string name)
    {
        if (learning.ForgetUserCloses(name)) saveLearning();
        var list = exclusions();
        if (!list.Contains(name, StringComparer.OrdinalIgnoreCase)) saveExclusions([.. list, name]);
        var listed = Leaks.Found.Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var leak in listed)
        {
            Leaks.Forget(leak.Path);
            Leaks.Note(Now(), leak.Name, leak.PrivateMB, "excluded by you: never listed or closed again");
        }
        if (listed.Count == 0) Leaks.Note(Now(), name, -1, "added to the exclusions by you: never listed or closed");
        Refresh();
        Save();
    }

    public void Include(string name)
    {
        saveExclusions([.. exclusions().Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase))]);
        Leaks.Note(Now(), name, -1, "removed from the exclusions by you: monitored again");
        Save();
    }

    void Open(IReadOnlyList<LeakProgram> rows, bool after, IReadOnlySet<string>? only = null)
    {
        if (rows.Count == 0) return;
        if (Popup is { IsDisposed: false } open)
        {
            if (!open.Hostage || after)
            {
                open.SetRows(rows, true);
                return;
            }
            open.Close();
        }
        var popup = Popup = new LeakWindow(rows, after, PopupSeconds, only);
        popup.ExcludeRequested += leak => Exclude(leak.Name);
        popup.CloseRequested += CloseByYou;
        popup.Expired += () => Expire(popup);
        popup.FormClosed += (_, _) =>
        {
            if (Popup == popup) Popup = null;
        };
        Show(popup);
    }

    void Refresh()
    {
        if (Popup is not { IsDisposed: false } open) return;
        var rows = Leaks.Found.Where(f => open.Only == null || open.Only.Contains(f.Path)).ToList();
        if (rows.Count == 0) open.Close();
        else open.SetRows(rows, false);
    }

    void Expire(LeakWindow popup)
    {
        foreach (var leak in popup.Rows)
            Leaks.Note(Now(), leak.Name, leak.PrivateMB, "the pop-up closed by itself after 120 s, nothing done" + (playing && !popup.Hostage ? "; it shows again after the game" : ""));
        if (playing && !popup.Hostage) hostage.UnionWith(popup.Rows.Select(r => r.Path));
        Save();
    }

    void Save()
    {
        try
        {
            LeakLog.Save(logPath, Leaks.Events);
            Leaks.Dirty = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
