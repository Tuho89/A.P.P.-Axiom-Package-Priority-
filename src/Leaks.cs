using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace AxiomPackagePriority;

sealed record LeakProgram(string Path, string Name, int[] Pids, long PrivateMB, DateTime Closed, DateTime Found);

sealed record LeakEvent(DateTime Time, string Name, long PrivateMB, string Outcome);

sealed class Leaks
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(120);
    public const int Kept = 200;
    static readonly string WindowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + Path.DirectorySeparatorChar;

    readonly Func<int, string?> image;
    readonly Func<IReadOnlyList<string>> icons;
    readonly Func<int, long> memory;
    readonly Dictionary<(int, string), string?> paths = [];
    readonly Dictionary<string, DateTime?> watched = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, LeakProgram> found = new(StringComparer.OrdinalIgnoreCase);

    public Leaks(Func<int, string?>? image = null, Func<IReadOnlyList<string>>? icons = null, Func<int, long>? memory = null)
    {
        this.image = image ?? Native.ImagePath;
        this.icons = icons ?? TrayIcons.Read;
        this.memory = memory ?? Memory.PrivateMB;
    }

    public List<LeakEvent> Events { get; } = [];

    public bool Dirty { get; set; }

    public IReadOnlyList<LeakProgram> Found => [.. found.Values.OrderBy(f => f.Found).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)];

    public List<LeakProgram> Pass(DateTime now, IReadOnlyList<Native.Proc> procs, IReadOnlySet<int> windows, IReadOnlySet<string> exclude, IReadOnlySet<string> games)
    {
        var alive = procs.Select(p => (p.Pid, p.Name)).ToHashSet();
        foreach (var key in paths.Keys.Where(k => !alive.Contains(k)).ToList()) paths.Remove(key);
        var byPid = new Dictionary<int, Native.Proc>();
        var running = new Dictionary<string, List<Native.Proc>>(StringComparer.OrdinalIgnoreCase);
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procs)
        {
            byPid[p.Pid] = p;
            if (PathOf(p) is not string path) continue;
            if (!running.TryGetValue(path, out var group)) running[path] = group = [];
            group.Add(p);
            if (windows.Contains(p.Pid)) shown.Add(path);
        }
        foreach (string path in shown)
        {
            watched[path] = null;
            if (found.Remove(path, out var back)) Note(now, back.Name, back.PrivateMB, "its window is open again, no longer listed");
        }
        var newly = new List<LeakProgram>();
        foreach (var (path, closed) in watched.ToList())
        {
            if (closed is not DateTime at)
            {
                if (!shown.Contains(path)) watched[path] = now;
                continue;
            }
            if (now - at < Wait) continue;
            watched.Remove(path);
            if (!running.TryGetValue(path, out var group)) continue;
            string name = Path.GetFileName(path);
            if (exclude.Contains(name) || path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase) || group.Any(p => p.Pid == Environment.ProcessId)) continue;
            if (Tray(path, group, byPid, games) != null) continue;
            var leak = new LeakProgram(path, name, [.. group.Select(p => p.Pid)], group.Sum(p => memory(p.Pid)), at, now);
            found[path] = leak;
            newly.Add(leak);
        }
        foreach (var (path, leak) in found.ToList())
        {
            if (running.TryGetValue(path, out var group)) found[path] = leak with { Pids = [.. group.Select(p => p.Pid)], PrivateMB = group.Sum(p => memory(p.Pid)) };
            else
            {
                found.Remove(path);
                Note(now, leak.Name, leak.PrivateMB, "released its memory on its own");
            }
        }
        return newly;
    }

    public LeakEvent Note(DateTime time, string name, long privateMB, string outcome)
    {
        var e = new LeakEvent(time, name, privateMB, outcome);
        Events.Add(e);
        if (Events.Count > Kept) Events.RemoveRange(0, Events.Count - Kept);
        Dirty = true;
        return e;
    }

    public void Forget(string path) => found.Remove(path);

    string? PathOf(Native.Proc p)
    {
        if (!paths.TryGetValue((p.Pid, p.Name), out var path)) paths[(p.Pid, p.Name)] = path = image(p.Pid);
        return path;
    }

    string? Tray(string path, List<Native.Proc> group, Dictionary<int, Native.Proc> byPid, IReadOnlySet<string> games)
    {
        var listed = icons();
        bool Listed(string exe) => listed.Any(icon => icon.Equals(exe, StringComparison.OrdinalIgnoreCase) || Sibling(icon, exe));
        if (Listed(path)) return Path.GetFileName(path);
        if (games.Contains(path)) return null;
        var pids = group.Select(p => p.Pid).ToHashSet();
        foreach (var root in group.Where(p => !pids.Contains(p.ParentPid)))
        {
            int parent = root.ParentPid;
            for (int depth = 0; depth < 8; depth++)
            {
                if (!byPid.TryGetValue(parent, out var up) || PathOf(up) is not string above || !path.StartsWith(Path.GetDirectoryName(above) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) break;
                if (Listed(above)) return Path.GetFileName(above);
                parent = up.ParentPid;
            }
        }
        return null;
    }

    internal static bool Sibling(string a, string b)
    {
        string? pa = Path.GetDirectoryName(a), pb = Path.GetDirectoryName(b);
        return pa != null && pb != null && Path.GetFileName(a).Equals(Path.GetFileName(b), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetDirectoryName(pa), Path.GetDirectoryName(pb), StringComparison.OrdinalIgnoreCase) && Path.GetFileName(pa).Any(char.IsDigit) && Path.GetFileName(pb).Any(char.IsDigit);
    }
}

static class TrayIcons
{
    public static IReadOnlyList<string> Read()
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
        if (root == null) return [];
        var list = new List<string>();
        foreach (string name in root.GetSubKeyNames())
        {
            using var item = root.OpenSubKey(name);
            if (item?.GetValue("ExecutablePath") is string path && Resolve(path) is string full) list.Add(full);
        }
        return list;
    }

    public static string? Resolve(string path)
    {
        if (!path.StartsWith('{')) return path;
        int end = path.IndexOf('}');
        if (end < 0 || !Guid.TryParse(path[..(end + 1)], out var folder)) return null;
        IntPtr text = IntPtr.Zero;
        try
        {
            return SHGetKnownFolderPath(ref folder, 0, IntPtr.Zero, out text) == 0 ? Marshal.PtrToStringUni(text) + path[(end + 1)..] : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(ref Guid folder, uint flags, IntPtr token, out IntPtr path);
}

static class LeakLog
{
    public static List<LeakEvent> Load(string path)
    {
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<LeakEvent>>(File.ReadAllText(path)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static void Save(string path, IReadOnlyList<LeakEvent> events)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(events));
        File.Move(temp, path, true);
    }
}
