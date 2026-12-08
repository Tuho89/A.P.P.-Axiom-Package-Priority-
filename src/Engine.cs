using System.Diagnostics;
using System.Numerics;

namespace AxiomPackagePriority;

sealed class Engine
{
    sealed class Entry(long created, ulong before)
    {
        public readonly long Created = created;
        public readonly ulong Before = before;
        public ulong Set;
        public int Reverts;
    }

    static readonly string[] Modes = ["idle", "single", "multi", "game"];
    static readonly (bool Single, int Percent)[] Layouts = [(true, 25), (true, 50), (false, 25)];
    const uint Access = Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION;
    const int ReturnerLimit = 3;
    static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;

    readonly Topology topology;
    readonly Learning learning;
    readonly Live live;
    readonly Dictionary<int, Entry> entries = [];
    readonly HashSet<int> failed = [];
    readonly Dictionary<int, (long Created, long Cpu)> cpu = [];
    readonly Stopwatch sampleClock = new();
    readonly PriorityBook book = new();
    readonly Dictionary<(int, string), bool> windows = [];
    readonly Dictionary<int, long> trimmed = [];
    readonly double trimSeconds;
    Dictionary<int, (long Created, long Cpu)> idleCpu = [];
    long nextTrim;
    HashSet<string> single = [], multi = [], exclude = [];
    readonly Dictionary<string, string> games = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> gameExes = new(StringComparer.OrdinalIgnoreCase);
    int[] starts = [], layoutStarts = [];
    HashSet<ulong> marks = [];
    string liveKey = "";
    int mode;
    long sessionStart;

    public string ModeName { get; private set; } = Modes[0];
    public string Programs { get; private set; } = "";
    public ulong Assigned { get; private set; }
    public ulong Free { get; private set; }
    public string? Game { get; private set; }
    public string? ProgramPath { get; private set; }
    public HashSet<int> GamePids { get; } = [];
    public string Summary => ModeName + (Programs.Length == 0 ? "" : ": " + Programs);
    public int LiveCores => mode == 0 ? 0 : live.Cores;
    public int LiveThreads => mode == 0 ? 0 : live.Threads;
    public double Busy => mode == 0 ? 0 : live.Busy;
    public bool TrimAllowed { get; set; }
    public Func<MemoryReading> MemoryNow { get; set; } = Memory.Read;

    public Engine(Topology topology, Settings settings, Learning learning, double growSeconds = 5, double shrinkSeconds = 30, double trimSeconds = 10)
    {
        this.topology = topology;
        this.learning = learning;
        this.trimSeconds = trimSeconds;
        live = new Live(topology.Fast.Select(c => BitOperations.PopCount(c.Mask)).ToArray(), growSeconds, shrinkSeconds);
        Apply(settings);
    }

    public void Apply(Settings settings)
    {
        single = new(settings.Single ?? [], StringComparer.OrdinalIgnoreCase);
        multi = new(settings.Multi ?? [], StringComparer.OrdinalIgnoreCase);
        exclude = new(settings.Exclude ?? [], StringComparer.OrdinalIgnoreCase);
        int floor = Math.Min(Live.MinCores, topology.Cores.Length);
        int Start(bool single, int percent) => Math.Max(floor, topology.CoresIn(topology.Split(single, percent).Program));
        starts = [0, Start(true, settings.Percentage), Start(false, settings.Percentage)];
        layoutStarts = [.. Layouts.Select(l => Start(l.Single, l.Percent)), topology.Cores.Length];
        marks = [.. Enumerable.Range(1, topology.Cores.Length - 1).SelectMany(k => new[] { topology.Prefix(k), topology.All & ~topology.Prefix(k) })];
        liveKey = "";
        games.Clear();
        gameExes.Clear();
        foreach (var game in (settings.Launchers ?? []).SelectMany(l => l.Games).Where(g => g.Confirmed == true))
            foreach (string exe in game.Exes)
            {
                games[exe] = game.Name;
                gameExes.Add(Path.GetFileName(exe));
            }
    }

    public void Pass(List<Native.Proc> procs)
    {
        var found = procs.Where(p => gameExes.Contains(p.Name) && !single.Contains(p.Name) && !multi.Contains(p.Name))
            .Select(p => (Proc: p, Path: Native.ImagePath(p.Pid) ?? ""))
            .Where(f => games.ContainsKey(f.Path))
            .Select(f => (f.Proc, f.Path, Game: games[f.Path])).ToList();
        int now = procs.Any(p => single.Contains(p.Name)) ? 1 : found.Count > 0 ? 3 : procs.Any(p => multi.Contains(p.Name)) ? 2 : 0;
        Game = now == 3 ? found[0].Game : null;
        GamePids.Clear();
        GamePids.UnionWith(found.Where(g => g.Game == Game).Select(g => g.Proc.Pid));
        var listed = now == 1 ? single : multi;
        ModeName = Modes[now];
        Programs = now == 3 ? Game! : string.Join(", ", procs.Where(p => now != 0 && listed.Contains(p.Name)).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase));
        ProgramPath = now == 3 ? found[0].Path : now == 0 ? null : procs.Where(p => listed.Contains(p.Name)).Select(p => Native.ImagePath(p.Pid)).FirstOrDefault(path => path != null);
        var pids = now == 3 ? GamePids.ToList() : procs.Where(p => now != 0 && listed.Contains(p.Name)).Select(p => p.Pid).ToList();
        int start = now == 3 ? layoutStarts[Math.Min(learning.Choose(Game!), layoutStarts.Length - 1)] : starts.ElementAtOrDefault(now);
        string key = now == 0 ? "" : $"{now}|{Programs}|{start}";
        double used = Used(pids);
        if (key != liveKey)
        {
            liveKey = key;
            live.Start(start);
            sampleClock.Restart();
        }
        else if (now != 0)
        {
            double seconds = sampleClock.Elapsed.TotalSeconds;
            sampleClock.Restart();
            live.Add(seconds, used);
        }
        ulong program = now == 0 || live.Cores >= topology.Cores.Length ? 0 : topology.Prefix(live.Cores);
        ulong others = topology.All & ~program;
        Assigned = program;
        Free = program == 0 ? topology.All : others;
        if (now != mode)
        {
            if (mode == 0) sessionStart = DateTime.UtcNow.ToFileTimeUtc();
            mode = now;
        }
        if (now == 0)
        {
            RestorePriorities();
            windows.Clear();
            trimmed.Clear();
            idleCpu.Clear();
        }
        else
        {
            foreach (var p in procs)
                if (!exclude.Contains(p.Name) && !Windows(p)) book.Apply(p, now == 3 ? GamePids.Contains(p.Pid) : listed.Contains(p.Name));
            if (TrimAllowed) Trim(procs, pids);
        }
        if (program == 0)
        {
            Restore();
            return;
        }
        var alive = procs.Select(p => p.Pid).ToHashSet();
        foreach (int pid in entries.Keys.Where(pid => !alive.Contains(pid)).ToList()) entries.Remove(pid);
        failed.IntersectWith(alive);
        foreach (var p in procs)
        {
            bool mine = now == 3 ? GamePids.Contains(p.Pid) : listed.Contains(p.Name);
            if (p.Pid == 0 || exclude.Contains(p.Name) || failed.Contains(p.Pid) || (!mine && learning.IsReturner(p.Name))) continue;
            ulong target = mine ? program : others;
            IntPtr handle = Native.OpenProcess(Access, false, p.Pid);
            if (handle == IntPtr.Zero)
            {
                failed.Add(p.Pid);
                continue;
            }
            try
            {
                if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _) || !Native.GetProcessAffinityMask(handle, out nuint mask, out _))
                {
                    failed.Add(p.Pid);
                    continue;
                }
                ulong current = mask;
                if (!entries.TryGetValue(p.Pid, out var entry) || entry.Created != created)
                {
                    ulong before = current;
                    if (created > sessionStart && marks.Contains(current))
                        before = entries.TryGetValue(p.ParentPid, out var parent) && parent.Created <= created ? parent.Before : topology.All;
                    if (current == target && before == current) continue;
                    entries[p.Pid] = entry = new Entry(created, before);
                }
                if (current == target) continue;
                if (!mine && entry.Set != 0 && current != entry.Set && ++entry.Reverts >= ReturnerLimit)
                {
                    learning.AddReturner(p.Name);
                    continue;
                }
                if (Native.SetProcessAffinityMask(handle, (nuint)target))
                    entry.Set = target;
                else
                    failed.Add(p.Pid);
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }
    }

    bool Windows(Native.Proc p)
    {
        if (!windows.TryGetValue((p.Pid, p.Name), out bool inside))
            windows[(p.Pid, p.Name)] = inside = Native.ImagePath(p.Pid) is not string path || path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase);
        return inside;
    }

    public void RestorePriorities() => book.Restore();

    void Trim(List<Native.Proc> procs, List<int> pids)
    {
        long tick = Environment.TickCount64;
        if (tick < nextTrim) return;
        nextTrim = tick + (long)(trimSeconds * 1000);
        var seen = new Dictionary<int, (long Created, long Cpu)>();
        var idle = new HashSet<int>();
        foreach (var p in procs)
        {
            if (pids.Contains(p.Pid) || exclude.Contains(p.Name) || Windows(p) || CpuTime(p.Pid) is not { } now) continue;
            seen[p.Pid] = now;
            if (idleCpu.TryGetValue(p.Pid, out var last) && last.Created == now.Created && now.Cpu - last.Cpu < trimSeconds * 1e5) idle.Add(p.Pid);
        }
        idleCpu = seen;
        var memory = MemoryNow();
        if (idle.Count == 0 || memory.TotalMB <= 0 || memory.AvailableMB * 10 >= memory.TotalMB) return;
        foreach (var m in Memory.Processes(procs).Where(m => idle.Contains(m.Pid) && !(trimmed.TryGetValue(m.Pid, out long at) && tick - at < 300_000)).OrderByDescending(m => m.WorkingSetMB).Take(1))
        {
            trimmed[m.Pid] = tick;
            Priority.Trim(m.Pid);
        }
    }

    static (long Created, long Cpu)? CpuTime(int pid)
    {
        IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            return Native.GetProcessTimes(handle, out long created, out _, out long kernel, out long user) ? (created, kernel + user) : null;
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    double Used(List<int> pids)
    {
        double used = 0;
        foreach (int pid in cpu.Keys.Except(pids).ToList()) cpu.Remove(pid);
        foreach (int pid in pids)
        {
            IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero) continue;
            try
            {
                if (!Native.GetProcessTimes(handle, out long created, out _, out long kernel, out long user)) continue;
                if (cpu.TryGetValue(pid, out var last) && last.Created == created) used += (kernel + user - last.Cpu) / 1e7;
                cpu[pid] = (created, kernel + user);
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }
        return used;
    }

    public void Restore()
    {
        foreach (var (pid, entry) in entries)
        {
            IntPtr handle = Native.OpenProcess(Access, false, pid);
            if (handle == IntPtr.Zero) continue;
            try
            {
                if (!Native.GetProcessTimes(handle, out long created, out _, out _, out _) || created != entry.Created ||
                    !Native.GetProcessAffinityMask(handle, out nuint mask, out _) || mask == entry.Before) continue;
                Native.SetProcessAffinityMask(handle, (nuint)entry.Before);
            }
            finally
            {
                Native.CloseHandle(handle);
            }
        }
        entries.Clear();
        failed.Clear();
    }
}
