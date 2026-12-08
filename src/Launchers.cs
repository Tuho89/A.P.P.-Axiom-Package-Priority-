using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Key = (string Name, System.Collections.Generic.Dictionary<string, string> Values);

namespace AxiomPackagePriority;

sealed class LauncherEntry { public string Name { get; set; } = ""; public string Location { get; set; } = ""; public List<GameEntry> Games { get; set; } = []; }

sealed class GameEntry { public string Name { get; set; } = ""; public string InstallDir { get; set; } = ""; public string? StoreId { get; set; } public string? Product { get; set; } public List<string> Exes { get; set; } = []; public bool? Confirmed { get; set; } }

static class Launchers
{
    public static readonly string[] Supported = ["Steam", "Epic", "GOG", "Ubisoft", "Battle.net", "EA", "Xbox", "Rockstar"];
    public const string Manual = "Manual";

    static readonly EnumerationOptions Recursive = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };

    public static LauncherEntry? Detect(string launcher) => launcher switch
    {
        "Steam" => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is string path ? Steam(path) : null,
        "Epic" => Epic(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests"),
        "GOG" => Exists(@"SOFTWARE\WOW6432Node\GOG.com") ? Gog(Keys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games") ?? []) : null,
        "Ubisoft" => Exists(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher") ? Ubisoft(Keys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs") ?? [], Uninstall()) : null,
        "Battle.net" => BattleNet(Uninstall()),
        "EA" => Ea(Keys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Electronic Arts"), Uninstall()),
        "Xbox" => Xbox(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => Path.Combine(d.RootDirectory.FullName, "XboxGames"))),
        "Rockstar" => Rockstar(Keys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Rockstar Games")),
        _ => null,
    };

    public static List<(string Name, LauncherEntry? Found)> Rescan(IReadOnlyList<LauncherEntry> known, IEnumerable<string> names, Func<string, LauncherEntry?> detect, Func<GameEntry, bool?> isGame)
    {
        var results = new List<(string Name, LauncherEntry? Found)>();
        foreach (string name in names)
        {
            LauncherEntry? found;
            try
            {
                found = detect(name);
            }
            catch (Exception)
            {
                continue;
            }
            if (found != null)
            {
                var status = known.Where(l => l.Name == name).SelectMany(l => l.Games).GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Confirmed, StringComparer.OrdinalIgnoreCase);
                foreach (var game in found.Games) game.Confirmed = status.GetValueOrDefault(Key(game));
                for (int round = 0; round < 2; round++)
                    foreach (var game in found.Games.Where(g => g.Confirmed == null)) game.Confirmed = isGame(game);
            }
            results.Add((name, found));
        }
        return results;
    }

    public static List<LauncherEntry> Replace(IReadOnlyList<LauncherEntry> current, IEnumerable<(string Name, LauncherEntry? Found)> rescanned)
    {
        var list = current.ToList();
        foreach (var (name, found) in rescanned)
        {
            int at = list.FindIndex(l => l.Name == name);
            if (at >= 0) list.RemoveAt(at);
            if (found != null) list.Insert(at >= 0 ? at : list.Count, found);
        }
        return list;
    }

    public static bool Same(IReadOnlyList<LauncherEntry> a, IReadOnlyList<LauncherEntry> b) => JsonSerializer.Serialize(a) == JsonSerializer.Serialize(b);

    public static string? Owner(IReadOnlyList<LauncherEntry> launchers, string path)
    {
        if (launchers.Any(l => l.Games.Any(g => g.Exes.Contains(path, StringComparer.OrdinalIgnoreCase)))) return null;
        return launchers.FirstOrDefault(l => Supported.Contains(l.Name) && l.Games.Any(g => Path.GetDirectoryName(g.InstallDir) is string parent && Path.GetPathRoot(parent) != parent && path.StartsWith(parent + "\\", StringComparison.OrdinalIgnoreCase)))?.Name;
    }

    public static List<(string Name, string Path)> Installed() => Installed(Uninstall());

    internal static List<(string Name, string Path)> Installed(List<Key> uninstall)
    {
        var found = new List<(string Name, string Path)>();
        foreach (var k in uninstall.Where(k => Value(k, "DisplayName").Trim() != "" && Value(k, "SystemComponent") != "1" && Value(k, "ParentKeyName") == ""))
            try
            {
                string name = Value(k, "DisplayName").Trim(), icon = Regex.Replace(Value(k, "DisplayIcon").Trim(), @",\s*-?\d+$", "").Trim().Trim('"');
                string? remover = Command(Value(k, "UninstallString")) is string command ? Full(command) : null;
                bool Usable(string exe) => exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe) && !string.Equals(exe, remover, StringComparison.OrdinalIgnoreCase);
                if (icon != "" && Usable(Full(icon))) found.Add((name, Full(icon)));
                else if (Value(k, "InstallLocation").Trim() is { Length: > 0 } dir && Directory.Exists(Full(dir)))
                    found.AddRange(Directory.EnumerateFiles(Full(dir), "*.exe").Select(Full).Where(Usable).Select(exe => (name, exe)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
            }
        return found;
    }

    public static List<string> GameBar() => GameBar(Keys(Registry.CurrentUser, @"System\GameConfigStore\Children") ?? []);

    internal static List<string> GameBar(List<Key> children) => [.. children.Select(k => Value(k, "MatchedExeFullPath").Trim()).Where(File.Exists).Select(Full)];

    static string? Command(string line)
    {
        line = line.Trim();
        if (line.StartsWith('"')) return line.IndexOf('"', 1) is int end and > 1 ? line[1..end] : null;
        int exe = line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? line[..(exe + 4)] : null;
    }

    static string Key(GameEntry game) => game.Name + "|" + game.InstallDir;

    internal static LauncherEntry? Steam(string steamPath)
    {
        if (!Directory.Exists(steamPath)) return null;
        string vdf = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
        var roots = (File.Exists(vdf) ? Vdf(File.ReadAllText(vdf), "path") : []).Append(steamPath).Select(Full)
            .Where(root => Directory.Exists(Path.Combine(root, "steamapps"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var games = new List<GameEntry?>();
        foreach (string root in roots)
            foreach (string manifest in Directory.EnumerateFiles(Path.Combine(root, "steamapps"), "appmanifest_*.acf"))
            {
                string text = File.ReadAllText(manifest);
                string dir = Vdf(text, "installdir").FirstOrDefault() ?? "";
                games.Add(Game(Vdf(text, "name").FirstOrDefault() ?? "", dir == "" ? "" : Path.Combine(root, "steamapps", "common", dir), "steam:" + Vdf(text, "appid").FirstOrDefault()));
            }
        return new LauncherEntry { Name = "Steam", Location = string.Join("; ", roots), Games = games.OfType<GameEntry>().ToList() };
    }

    internal static LauncherEntry? Epic(string manifests)
    {
        if (!Directory.Exists(manifests)) return null;
        var games = new List<GameEntry?>();
        foreach (string item in Directory.EnumerateFiles(manifests, "*.item"))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(item));
            games.Add(Game(Text(json.RootElement, "DisplayName"), Text(json.RootElement, "InstallLocation"), "epic:" + Text(json.RootElement, "AppName")));
        }
        return Entry("Epic", games);
    }

    internal static LauncherEntry Gog(List<Key> games) => Entry("GOG", games.Select(k => Game(Value(k, "gameName"), Value(k, "path"), "gog:" + k.Name)));

    internal static LauncherEntry Ubisoft(List<Key> installs, List<Key> uninstall) => Entry("Ubisoft", installs.Select(k =>
    {
        string dir = Value(k, "InstallDir");
        string name = uninstall.Where(u => u.Name.Equals("Uplay Install " + k.Name, StringComparison.OrdinalIgnoreCase)).Select(u => Value(u, "DisplayName")).FirstOrDefault(n => n != "")
            ?? (dir == "" ? "" : Path.GetFileName(Full(dir)));
        return Game(name, dir, "ubisoft:" + k.Name);
    }));

    internal static LauncherEntry? BattleNet(List<Key> uninstall)
    {
        var blizzard = uninstall.Where(k => Value(k, "Publisher") == "Blizzard Entertainment").ToList();
        return blizzard.Count == 0 ? null : Entry("Battle.net", blizzard.Where(k => Value(k, "DisplayName") != "Battle.net").Select(k =>
        {
            string icon = Value(k, "DisplayIcon").Trim().Trim('"'), root = Value(k, "InstallLocation");
            bool own = icon != "" && root.Trim() != "" && File.Exists(icon) && Full(icon).StartsWith(Full(root) + "\\", StringComparison.OrdinalIgnoreCase);
            var game = Game(Value(k, "DisplayName"), own ? Path.GetDirectoryName(Full(icon))! : root, Regex.Match(Value(k, "UninstallString"), @"--uid=(\S+)") is { Success: true } uid ? "battlenet:" + uid.Groups[1].Value : null);
            if (game != null && own) game.Product = FileVersionInfo.GetVersionInfo(icon).ProductName;
            return game;
        }));
    }

    internal static LauncherEntry? Ea(List<Key>? keys, List<Key> uninstall)
    {
        var ea = uninstall.Where(k => Value(k, "Publisher") == "Electronic Arts").ToList();
        if (keys == null && ea.Count == 0) return null;
        var games = (keys ?? []).Select(k => Game(k.Name, Value(k, "Install Dir"), null)).Concat(ea.Select(k => Game(Value(k, "DisplayName"), Value(k, "InstallLocation"), null)));
        return Entry("EA", games.OfType<GameEntry>().DistinctBy(g => g.InstallDir, StringComparer.OrdinalIgnoreCase));
    }

    internal static LauncherEntry? Xbox(IEnumerable<string> roots)
    {
        var found = roots.Where(Directory.Exists).Select(Full).ToList();
        return found.Count == 0 ? null : new LauncherEntry
        {
            Name = "Xbox",
            Location = string.Join("; ", found),
            Games = found.SelectMany(Directory.EnumerateDirectories).Select(dir => Game(Path.GetFileName(dir), dir, null)).OfType<GameEntry>().ToList(),
        };
    }

    internal static LauncherEntry? Rockstar(List<Key>? keys) =>
        keys == null ? null : Entry("Rockstar", keys.Where(k => k.Name is not ("Launcher" or "Rockstar Games Social Club")).Select(k => Game(k.Name, Value(k, "InstallFolder"), null)));

    static LauncherEntry Entry(string name, IEnumerable<GameEntry?> games)
    {
        var list = games.OfType<GameEntry>().ToList();
        return new LauncherEntry { Name = name, Location = string.Join("; ", list.Select(g => Path.GetDirectoryName(g.InstallDir) ?? g.InstallDir).Distinct(StringComparer.OrdinalIgnoreCase)), Games = list };
    }

    static GameEntry? Game(string name, string dir, string? storeId)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir)) return null;
        dir = Full(dir);
        return Directory.Exists(dir) ? new GameEntry { Name = name, InstallDir = dir, StoreId = storeId, Exes = Directory.EnumerateFiles(dir, "*.exe", Recursive).ToList() } : null;
    }

    static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));

    static IEnumerable<string> Vdf(string text, string key) =>
        Regex.Matches(text, $$"""
            "{{key}}"\s+"((?:\\.|[^"\\])*)"
            """, RegexOptions.IgnoreCase).Select(m => Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1"));

    static string Text(JsonElement json, string name) => json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";

    static string Value(Key key, string name) => key.Values.GetValueOrDefault(name, "");

    static bool Exists(string path)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path);
        return key != null;
    }

    static List<Key> Uninstall() =>
    [
        .. Keys(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall") ?? [],
        .. Keys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall") ?? [],
        .. Keys(Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall") ?? [],
    ];

    static List<Key>? Keys(RegistryKey root, string path)
    {
        using var key = root.OpenSubKey(path);
        if (key == null) return null;
        var list = new List<Key>();
        foreach (string name in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(name);
            if (sub != null) list.Add((name, sub.GetValueNames().ToDictionary(v => v, v => sub.GetValue(v)?.ToString() ?? "", StringComparer.OrdinalIgnoreCase)));
        }
        return list;
    }
}

sealed class GameWatch
{
    readonly HashSet<int> seen = [];
    readonly HashSet<string> asked = new(StringComparer.OrdinalIgnoreCase);
    bool started;

    public List<(string Path, string Launcher)> Started(IReadOnlyList<Native.Proc> procs, IReadOnlyList<LauncherEntry> launchers, Func<int, string?> image)
    {
        var found = new List<(string Path, string Launcher)>();
        foreach (var p in procs)
            if (seen.Add(p.Pid) && started && image(p.Pid) is string path && Launchers.Owner(launchers, path) is string name && asked.Add(path))
                found.Add((path, name));
        seen.IntersectWith(procs.Select(p => p.Pid));
        started = true;
        return found;
    }
}
