using System.Diagnostics;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using AxiomPackagePriority;

static class LauncherTests
{
    static readonly Color Back = Color.FromArgb(15, 15, 18);
    static readonly Color PanelColor = Color.FromArgb(23, 23, 27);
    static readonly Color Line = Color.FromArgb(42, 42, 49);
    static readonly Color Gold = Color.FromArgb(245, 183, 10);
    static readonly Color Green = Color.FromArgb(35, 209, 96);
    static readonly Color Gray = Color.FromArgb(107, 107, 117);

    public static void Run(Action<bool, string> check)
    {
        string output = AppContext.BaseDirectory;
        string samples = Path.Combine(output, "launcher_samples", DateTime.Now.ToString("yyyyMMdd_HHmmss_fff"));
        string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([samples, .. parts])).FullName;
        string Touch(params string[] parts)
        {
            string path = Path.Combine([samples, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
            return path;
        }

        Dir("steam", "steamapps");
        Dir("lib2", "steamapps", "common", "Hi Game");
        string steam = Path.Combine(samples, "steam"), lib2 = Path.Combine(samples, "lib2");
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"{{Escape(steam)}}"
            	}
            	"1"
            	{
            		"path"		"{{Escape(lib2)}}"
            	}
            	"2"
            	{
            		"path"		"{{Escape(Path.Combine(samples, "missing"))}}"
            	}
            }
            """);
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_10.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"10\"\n\t\"name\"\t\t\"Game One\"\n\t\"installdir\"\t\t\"Game One\"\n}\n");
        File.WriteAllText(Path.Combine(steam, "steamapps", "appmanifest_20.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"20\"\n\t\"name\"\t\t\"Gone\"\n\t\"installdir\"\t\t\"Gone\"\n}\n");
        File.WriteAllText(Path.Combine(lib2, "steamapps", "appmanifest_30.acf"), "\"AppState\"\n{\n\t\"appID\"\t\t\"30\"\n\t\"name\"\t\t\"Say \\\"Hi\\\"\"\n\t\"installdir\"\t\t\"Hi Game\"\n}\n");
        string[] oneExes = [Touch("steam", "steamapps", "common", "Game One", "a.exe"), Touch("steam", "steamapps", "common", "Game One", "bin", "b.EXE")];
        Touch("steam", "steamapps", "common", "Game One", "readme.txt");
        Touch("steam", "steamapps", "common", "Game One", "locked", "hidden.exe");
        var locked = new DirectoryInfo(Path.Combine(steam, "steamapps", "common", "Game One", "locked"));
        var deny = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var acl = locked.GetAccessControl();
        acl.AddAccessRule(deny);
        locked.SetAccessControl(acl);
        LauncherEntry? s;
        bool unreadable;
        try
        {
            try
            {
                Directory.GetFiles(locked.FullName);
                unreadable = false;
            }
            catch (UnauthorizedAccessException)
            {
                unreadable = true;
            }
            s = Launchers.Steam(steam);
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            locked.SetAccessControl(acl);
        }
        check(s is { Name: "Steam" } && s.Location == steam + "; " + lib2, "Steam sample: libraries from libraryfolders.vdf, a library that does not exist left out: " + s?.Location);
        var one = s?.Games.FirstOrDefault(g => g.StoreId == "steam:10");
        check(unreadable && one is { Name: "Game One", Confirmed: null } && one.InstallDir == Path.Combine(steam, "steamapps", "common", "Game One") && Same(one.Exes, oneExes),
            "Steam sample: name, folder and id from the manifest, every .exe in subfolders (any case), a folder it cannot read skipped: " + string.Join(", ", one?.Exes ?? []));
        var hi = s?.Games.FirstOrDefault(g => g.StoreId == "steam:30");
        check(hi is { Name: "Say \"Hi\"" } && hi.Exes.Count == 0 && s!.Games.Count == 2, "Steam sample: escaped quote in a name, appID key in another case, no .exe, a manifest whose folder is missing left out");
        check(Launchers.Steam(Path.Combine(samples, "no steam")) == null, "Steam sample: Steam folder missing, not installed");

        string epicGame = Dir("epic", "Games", "EpicGame");
        Touch("epic", "Games", "EpicGame", "Binaries", "Win64", "EpicGame.exe");
        Dir("epic", "Manifests", "Pending");
        File.WriteAllText(Path.Combine(samples, "epic", "Manifests", "A.item"), JsonSerializer.Serialize(new { DisplayName = "Epic Game", InstallLocation = epicGame, AppName = "Fossil", bIsIncompleteInstall = false }));
        File.WriteAllText(Path.Combine(samples, "epic", "Manifests", "B.item"), JsonSerializer.Serialize(new { DisplayName = "Gone", InstallLocation = Path.Combine(samples, "epic", "Games", "Gone"), AppName = "Gone" }));
        File.WriteAllText(Path.Combine(samples, "epic", "Manifests", "Pending", "C.item"), JsonSerializer.Serialize(new { DisplayName = "Pending", InstallLocation = epicGame, AppName = "Pending" }));
        var epic = Launchers.Epic(Path.Combine(samples, "epic", "Manifests"));
        check(epic is { Name: "Epic", Games.Count: 1 } && epic.Games[0] is { Name: "Epic Game", StoreId: "epic:Fossil" } && epic.Games[0].Exes.Count == 1 && epic.Location == Path.Combine(samples, "epic", "Games"),
            "Epic sample: DisplayName, InstallLocation and AppName from the .item JSON, a missing folder and the Pending folder left out");
        check(Launchers.Epic(Path.Combine(samples, "no epic")) == null, "Epic sample: no Manifests folder, not installed");

        string quest = Dir("gog", "Sample Quest");
        Touch("gog", "Sample Quest", "SampleQuest_gog.EXE");
        var gog = Launchers.Gog([("1001", Values(("gameName", "Sample Quest - Part One"), ("path", quest))), ("1", Values(("gameName", "Gone"), ("path", Path.Combine(samples, "gog", "Gone"))))]);
        check(gog is { Name: "GOG", Games.Count: 1 } && gog.Games[0] is { Name: "Sample Quest - Part One", StoreId: "gog:1001" } && gog.Games[0].Exes.Count == 1 && gog.Location == Path.Combine(samples, "gog"),
            "GOG sample: gameName, path and the key's id, a missing folder left out");

        string farCry = Dir("ubi", "games", "Far Cry 5"), anno = Dir("ubi", "games", "Anno");
        Touch("ubi", "games", "Far Cry 5", "bin", "FarCry5.exe");
        var ubisoft = Launchers.Ubisoft(
            [("4", Values(("InstallDir", farCry.Replace('\\', '/') + "/"))), ("5", Values(("InstallDir", anno))), ("6", Values(("InstallDir", Path.Combine(samples, "ubi", "games", "Gone"))))],
            [("Uplay Install 4", Values(("DisplayName", "Far Cry® 5"))), ("Uplay Install 6", Values(("DisplayName", "Gone")))]);
        check(ubisoft is { Name: "Ubisoft", Games.Count: 2 } && ubisoft.Games[0] is { Name: "Far Cry® 5", StoreId: "ubisoft:4" } && ubisoft.Games[0].InstallDir == farCry && ubisoft.Games[0].Exes.Count == 1 &&
            ubisoft.Games[1] is { Name: "Anno", StoreId: "ubisoft:5" } && ubisoft.Location == Path.Combine(samples, "ubi", "games"),
            "Ubisoft sample: name from the Uplay Install uninstall entry, folder name when there is none, forward slashes and trailing slash normalised, a missing folder left out");

        string saga = Dir("bnet", "Sample Saga"), agent = Dir("bnet", "Battle.net"), other = Dir("bnet", "Other");
        string sagaExe = Touch("bnet", "Sample Saga", "_main_", "Saga.exe");
        Touch("bnet", "Battle.net", "Battle.net.exe");
        Touch("bnet", "Other", "x.exe");
        var battle = Launchers.BattleNet([
            ("Battle.net", Values(("DisplayName", "Battle.net"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", agent))),
            ("Sample Saga", Values(("DisplayName", "Sample Saga"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", saga),
                ("UninstallString", "\"C:\\ProgramData\\Battle.net\\Agent\\Blizzard Uninstaller.exe\" --uid=saga --displayname=\"Sample Saga\""))),
            ("Other", Values(("DisplayName", "Other"), ("Publisher", "Someone"), ("InstallLocation", other)))]);
        check(battle is { Name: "Battle.net", Games.Count: 1 } && battle.Games[0] is { Name: "Sample Saga", StoreId: "battlenet:saga" } && Same(battle.Games[0].Exes, [sagaExe]),
            "Battle.net sample: Blizzard Entertainment entries only, the Battle.net app itself left out, id from --uid");
        check(Launchers.BattleNet([("Other", Values(("Publisher", "Someone")))]) == null, "Battle.net sample: no Blizzard Entertainment entry, not installed");

        string shared = Dir("bnet2", "Sample Saga"), lone = Dir("bnet2", "Overwatch");
        File.Copy(Environment.ProcessPath!, Path.Combine(Dir("bnet2", "Sample Saga", "_main_"), "Saga.exe"));
        File.Copy(Environment.ProcessPath!, Path.Combine(Dir("bnet2", "Sample Saga", "_preview_"), "SagaP.exe"));
        string previewHelper = Touch("bnet2", "Sample Saga", "_preview_", "Utils", "Helper.exe");
        Touch("bnet2", "Sample Saga", "Sample Saga Launcher.exe");
        string loneExe = Touch("bnet2", "Overwatch", "Overwatch.exe");
        string? product = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!).ProductName;
        var flavors = Launchers.BattleNet([
            ("Sample Saga", Values(("DisplayName", "Sample Saga"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", shared), ("DisplayIcon", Path.Combine(shared, "_main_", "Saga.exe")))),
            ("Sample Saga Preview", Values(("DisplayName", "Sample Saga Preview"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", shared), ("DisplayIcon", "\"" + Path.Combine(shared, "_preview_", "SagaP.exe") + "\""))),
            ("Overwatch", Values(("DisplayName", "Overwatch"), ("Publisher", "Blizzard Entertainment"), ("InstallLocation", lone), ("DisplayIcon", Path.Combine(lone, "gone.exe"))))]);
        var main = flavors?.Games.SingleOrDefault(g => g.Name == "Sample Saga");
        var preview = flavors?.Games.SingleOrDefault(g => g.Name == "Sample Saga Preview");
        var overwatch = flavors?.Games.SingleOrDefault(g => g.Name == "Overwatch");
        check(!string.IsNullOrWhiteSpace(product) && main != null && preview != null && overwatch != null &&
            main.InstallDir == Path.Combine(shared, "_main_") && Same(main.Exes, [Path.Combine(shared, "_main_", "Saga.exe")]) && main.Product == product &&
            preview.InstallDir == Path.Combine(shared, "_preview_") && Same(preview.Exes, [Path.Combine(shared, "_preview_", "SagaP.exe"), previewHelper]) && preview.Product == product &&
            overwatch.InstallDir == lone && Same(overwatch.Exes, [loneExe]) && overwatch.Product == null && flavors!.Location == shared + "; " + Path.GetDirectoryName(lone),
            $"Battle.net sample: versions sharing one install folder each get the folder of their own program (DisplayIcon, quoted or not) and its product name ({product}); the launcher in the shared folder belongs to none; a missing icon keeps the install folder: " +
            string.Join(" | ", flavors?.Games.Select(g => $"{g.Name}: {g.InstallDir}, {g.Exes.Count} exes, product {g.Product ?? "none"}") ?? []));

        string sims = Dir("ea", "Sims"), desktop = Dir("ea", "EA Desktop"), mass = Dir("ea", "Mass Effect");
        Touch("ea", "Sims", "TS4.exe");
        Touch("ea", "EA Desktop", "EADesktop.exe");
        Touch("ea", "Mass Effect", "MassEffect.exe");
        var ea = Launchers.Ea(
            [("EA Desktop", Values(("InstallLocation", desktop))), ("The Sims 4", Values(("Install Dir", sims + "\\")))],
            [("{1}", Values(("DisplayName", "The Sims™ 4"), ("Publisher", "Electronic Arts"), ("InstallLocation", "\"" + sims + "\\\""))),
             ("{2}", Values(("DisplayName", "EA app"), ("Publisher", "Electronic Arts"), ("InstallLocation", ""))),
             ("{3}", Values(("DisplayName", "Mass Effect"), ("Publisher", "Electronic Arts"), ("InstallLocation", mass)))]);
        check(ea is { Name: "EA" } && ea.Games.Select(g => g.Name).SequenceEqual(["The Sims 4", "Mass Effect"]) && ea.Games.All(g => g.StoreId == null && g.Exes.Count == 1),
            "EA sample: Install Dir keys and Electronic Arts uninstall entries, the same folder once, quoted path read, the app's own entries left out: " + string.Join(", ", ea?.Games.Select(g => g.Name) ?? []));
        check(Launchers.Ea(null, []) == null && Launchers.Ea([], []) is { Games.Count: 0 }, "EA sample: neither key nor entry, not installed; key without games, installed with no games");

        string gta = Dir("rs", "Grand Theft Auto V"), rockstarLauncher = Dir("rs", "Launcher"), club = Dir("rs", "Social Club");
        Touch("rs", "Grand Theft Auto V", "GTA5.exe");
        Touch("rs", "Launcher", "Launcher.exe");
        Touch("rs", "Social Club", "SocialClubHelper.exe");
        var rockstar = Launchers.Rockstar([("Launcher", Values(("InstallFolder", rockstarLauncher))), ("Rockstar Games Social Club", Values(("InstallFolder", club))), ("Grand Theft Auto V", Values(("InstallFolder", gta)))]);
        check(rockstar is { Name: "Rockstar", Games.Count: 1 } && rockstar.Games[0] is { Name: "Grand Theft Auto V", StoreId: null } && rockstar.Games[0].Exes.Count == 1 && Launchers.Rockstar(null) == null,
            "Rockstar sample: InstallFolder of each game key, the Launcher and Social Club keys left out; no key, not installed");

        string xboxRoot = Dir("x1", "XboxGames"), noXbox = Path.Combine(samples, "x2", "XboxGames");
        Touch("x1", "XboxGames", "Halo Infinite", "Content", "HaloInfinite.exe");
        Dir("x1", "XboxGames", "Forza");
        var xbox = Launchers.Xbox([xboxRoot, noXbox]);
        check(xbox is { Name: "Xbox" } && xbox.Location == xboxRoot && xbox.Games.Select(g => g.Name).Order().SequenceEqual(["Forza", "Halo Infinite"]) &&
            xbox.Games.Single(g => g.Name == "Halo Infinite").Exes.Count == 1 && Launchers.Xbox([noXbox]) == null,
            "Xbox sample: one game per folder in XboxGames, exes under Content found, a drive without XboxGames left out; none at all, not installed");
        check(Launchers.Detect("Origin") == null && Launchers.Supported.SequenceEqual(["Steam", "Epic", "GOG", "Ubisoft", "Battle.net", "EA", "Xbox", "Rockstar"]), "unknown launcher name: null; supported launchers Steam, Epic, GOG, Ubisoft, Battle.net, EA, Xbox, Rockstar in that order");

        string appExe = Touch("installed", "App", "App.exe"), keep = Dir("installed", "Keep"), uninstaller = Touch("installed", "Keep", "unins000.exe");
        string keepExe = Touch("installed", "Keep", "Keep.exe"), keepHelper = Touch("installed", "Keep", "Helper.EXE");
        Touch("installed", "Keep", "bin", "Inner.exe");
        Touch("installed", "Keep", "notes.txt");
        string iconDir = Dir("installed", "Icon Only"), iconExe = Touch("installed", "Icon Only", "Icon.exe");
        string plainDir = Dir("installed", "Plain"), plainRemover = Touch("installed", "Plain", "uninst.exe"), plainExe = Touch("installed", "Plain", "Main.exe");
        var installed = Launchers.Installed([
            ("A", Values(("DisplayName", " App "), ("DisplayIcon", "\"" + appExe + "\",0"))),
            ("B", Values(("DisplayName", "Keep Tool"), ("DisplayIcon", uninstaller), ("UninstallString", "\"" + uninstaller + "\" /SILENT"), ("InstallLocation", "\"" + keep + "\\\""))),
            ("C", Values(("DisplayName", "Icon Only"), ("DisplayIcon", Path.Combine(iconDir, "app.ico")), ("InstallLocation", iconDir))),
            ("D", Values(("DisplayName", "   "), ("DisplayIcon", appExe))),
            ("E", Values(("DisplayName", "System Part"), ("DisplayIcon", appExe), ("SystemComponent", "1"))),
            ("F", Values(("DisplayName", "App Update"), ("DisplayIcon", appExe), ("ParentKeyName", "A"))),
            ("G", Values(("DisplayName", "Gone"), ("DisplayIcon", Path.Combine(samples, "installed", "Gone", "gone.exe")))),
            ("H", Values(("DisplayName", "Broken"), ("DisplayIcon", "C:\\bad\0name.exe"))),
            ("I", Values(("DisplayName", "Plain"), ("DisplayIcon", plainRemover), ("UninstallString", plainRemover + " /S"), ("InstallLocation", plainDir))),
        ]);
        string[] wantedInstalled = ["App|" + appExe, "Keep Tool|" + keepExe, "Keep Tool|" + keepHelper, "Icon Only|" + iconExe, "Plain|" + plainExe];
        check(installed.Select(i => i.Name + "|" + i.Path).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(wantedInstalled.Order(StringComparer.OrdinalIgnoreCase), StringComparer.Ordinal),
            "Windows' installed apps sample: the program of DisplayIcon (\",0\" and quotes removed, name trimmed); when that is the uninstaller (quoted or unquoted UninstallString) or no .exe, the .exe files at the top of InstallLocation except the uninstaller; " +
            "entries without a name, system components, updates of another entry, a missing program and an unreadable path give none: " + string.Join(", ", installed.Select(i => $"{i.Name} -> {Path.GetRelativePath(samples, i.Path)}")));

        string barExe = Touch("gamebar", "Bar Game", "BarGame.exe");
        var gameBar = Launchers.GameBar([
            ("1", Values(("MatchedExeFullPath", barExe))),
            ("2", Values(("MatchedExeFullPath", Path.Combine(samples, "gamebar", "Gone", "gone.exe")))),
            ("3", Values(("MatchedExeFullPath", "  "))),
            ("4", Values(("TitleId", "123"))),
            ("5", Values(("MatchedExeFullPath", "C:\\bad\0name.exe"))),
            ("6", Values(("MatchedExeFullPath", " " + barExe + " "))),
        ]);
        check(gameBar.SequenceEqual([barExe, barExe], StringComparer.Ordinal),
            "Windows Game Bar sample: MatchedExeFullPath of each entry whose file exists, spaces trimmed; a missing file, a blank or absent value and an unreadable path give none: " + string.Join(", ", gameBar.Select(p => Path.GetRelativePath(samples, p))));

        var knownGog = new LauncherEntry { Name = "GOG", Location = @"W:\GOG", Games = [new GameEntry { Name = "Gog Game", InstallDir = @"W:\GOG\Gog Game", Exes = [@"W:\GOG\Gog Game\g.exe"], Confirmed = true }] };
        List<LauncherEntry> stored =
        [
            new() { Name = "Steam", Location = @"X:\lib", Games =
            [
                new() { Name = "Old Game", InstallDir = @"X:\lib\steamapps\common\Old Game", Exes = [@"X:\lib\steamapps\common\Old Game\old.exe"], Confirmed = true },
                new() { Name = "Tool", InstallDir = @"X:\lib\steamapps\common\Tool", Exes = [@"X:\lib\steamapps\common\Tool\tool.exe"], Confirmed = false },
                new() { Name = "Unsure", InstallDir = @"X:\lib\steamapps\common\Unsure", Exes = [], Confirmed = null },
                new() { Name = "Removed", InstallDir = @"X:\lib\steamapps\common\Removed", Exes = [], Confirmed = true },
            ] },
            knownGog,
            new() { Name = "EA", Location = "", Games = [] },
        ];
        string storedJson = JsonSerializer.Serialize(stored);
        var lookedUp = new List<string>();
        int unsureAsked = 0;
        bool? Answer(GameEntry game)
        {
            lookedUp.Add(game.Name);
            return game.Name switch { "Unsure" => ++unsureAsked == 1 ? null : true, "New Game" => true, _ => false };
        }
        LauncherEntry? Found(string name) => name switch
        {
            "Steam" => new LauncherEntry { Name = "Steam", Location = @"X:\lib; Y:\lib2", Games =
            [
                new() { Name = "old game", InstallDir = @"x:\LIB\steamapps\common\old game", Exes = [@"X:\lib\steamapps\common\Old Game\old.exe", @"X:\lib\steamapps\common\Old Game\patch\updater.exe"] },
                new() { Name = "Tool", InstallDir = @"X:\lib\steamapps\common\Tool", Exes = [@"X:\lib\steamapps\common\Tool\tool.exe"] },
                new() { Name = "Unsure", InstallDir = @"X:\lib\steamapps\common\Unsure", Exes = [] },
                new() { Name = "New Game", InstallDir = @"Y:\lib2\steamapps\common\New Game", Exes = [@"Y:\lib2\steamapps\common\New Game\new.exe"] },
            ] },
            "GOG" => throw new IOException("drive not ready"),
            "Epic" => new LauncherEntry { Name = "Epic", Location = @"C:\Epic", Games = [new GameEntry { Name = "Epic Tool", InstallDir = @"C:\Epic\Epic Tool", Exes = [] }] },
            _ => null,
        };
        var rescanned = Launchers.Rescan(stored, ["Steam", "GOG", "EA", "Epic"], Found, Answer);
        var steamNow = rescanned.FirstOrDefault(r => r.Name == "Steam").Found;
        static string Statuses(LauncherEntry? launcher) => string.Join(", ", launcher?.Games.Select(g => $"{g.Name} {State(g.Confirmed)}") ?? []);
        check(rescanned.Select(r => r.Name).SequenceEqual(["Steam", "EA", "Epic"]) && rescanned[1].Found == null &&
            Statuses(steamNow) == "old game game, Tool not a game, Unsure game, New Game game" && lookedUp.SequenceEqual(["Unsure", "New Game", "Unsure", "Epic Tool"]) && JsonSerializer.Serialize(stored) == storedJson,
            $"automatic check: known games keep their state (name and folder in any case), only new and unanswered games are looked up, an unanswered one twice; a launcher that cannot be read is left out, one no longer installed comes back empty; the stored list is not changed: {Statuses(steamNow)}; looked up {string.Join(", ", lookedUp)}");
        var replaced = Launchers.Replace(stored, rescanned);
        check(replaced.Select(l => l.Name).SequenceEqual(["Steam", "GOG", "Epic"]) && ReferenceEquals(replaced[0], steamNow) && ReferenceEquals(replaced[1], knownGog) && JsonSerializer.Serialize(stored) == storedJson,
            "automatic check: a checked launcher takes its old place, one no longer installed is removed, a new one goes at the end, one that could not be read keeps its stored entry: " + string.Join(", ", replaced.Select(l => l.Name)));
        check(Launchers.Same(stored, Launchers.Replace(stored, [])) && !Launchers.Same(stored, replaced),
            "automatic check: an unchanged list counts as the same, a changed one does not");
        (string Path, string? Expected, string What)[] owners =
        [
            (@"Y:\lib2\steamapps\common\Brand New\bn.exe", "Steam", "a new folder next to a known game's folder"),
            (@"X:\lib\steamapps\common\Old Game\patch\updater.exe", null, "a program on the list"),
            (@"x:\LIB\steamapps\common\Old Game\old.exe", null, "a program on the list, in another case"),
            (@"X:\lib\steamapps\common\Old Game\Binaries\launcher.exe", "Steam", "a new program inside a known game's folder"),
            (@"X:\lib\steam.exe", null, "the launcher's own folder above the game folders"),
            (@"X:\lib\steamapps\commonplace\a.exe", null, "a folder whose name only starts like the game folders' folder"),
            (@"W:\GOG\Other Game\o.exe", "GOG", "another launcher's game folders"),
            (@"C:\Windows\explorer.exe", null, "anywhere else"),
        ];
        foreach (var (path, expected, what) in owners)
            check(Launchers.Owner(replaced, path) == expected, $"automatic check trigger, {what}: {Launchers.Owner(replaced, path) ?? "none"}");
        check(Launchers.Owner([new LauncherEntry { Name = "Rooted", Games = [new GameEntry { Name = "R", InstallDir = @"E:\Rooted", Exes = [] }] }], @"E:\Anything\a.exe") == null,
            "automatic check trigger: a game folder right under a drive root does not make the whole drive a game folder");
        check(Launchers.Owner([new LauncherEntry { Name = "Shared", Games = [new GameEntry { Name = "S", InstallDir = @"\\nas\games\Shared", Exes = [] }] }], @"\\nas\games\Anything\a.exe") == null,
            "automatic check trigger: a game folder right under a network share's root does not make the whole share a game folder");
        List<LauncherEntry> withManual = [.. replaced, new LauncherEntry { Name = Launchers.Manual, Location = @"Z:\Tools\Hand Game", Games = [new GameEntry { Name = "Hand Game", InstallDir = @"Z:\Tools\Hand Game", Exes = [@"Z:\Tools\Hand Game\hand.exe"], Confirmed = true }] }];
        string?[] manualOwners = [Launchers.Owner(withManual, @"Z:\Tools\Hand Game\hand.exe"), Launchers.Owner(withManual, @"Z:\Tools\Hand Game\bin\helper.exe"), Launchers.Owner(withManual, @"Z:\Tools\Other\other.exe"), Launchers.Owner(withManual, @"Y:\lib2\steamapps\common\Brand New\bn.exe")];
        check(manualOwners.SequenceEqual([null, null, null, "Steam"]),
            "automatic check trigger: games added by hand are no launcher, so their program, a new program inside or next to their folder start no launcher check (it would find no Manual launcher and drop the list); Steam's folders still do: " +
            string.Join(", ", manualOwners.Select(o => o ?? "none")));
        var watch = new GameWatch();
        var images = new Dictionary<int, string>
        {
            [1] = @"X:\lib\steamapps\common\Old Game\old.exe",
            [2] = @"C:\Windows\explorer.exe",
            [3] = @"Y:\lib2\steamapps\common\Brand New\bn.exe",
            [4] = @"Y:\lib2\steamapps\common\Brand New\bn.exe",
            [5] = @"W:\GOG\Other Game\o.exe",
        };
        static Native.Proc Running(int pid) => new(pid, 0, "x.exe");
        var atStart = watch.Started([Running(1), Running(2), Running(3)], replaced, pid => images.GetValueOrDefault(pid));
        var later = watch.Started([Running(1), Running(2), Running(3), Running(4), Running(5), Running(6)], replaced, pid => images.GetValueOrDefault(pid));
        images[7] = @"Y:\lib2\steamapps\common\Brand New\bn.exe";
        var again = watch.Started([Running(1), Running(7)], replaced, pid => images.GetValueOrDefault(pid));
        images[4] = @"W:\GOG\Third\t.exe";
        var reused = watch.Started([Running(1), Running(7), Running(4)], replaced, pid => images.GetValueOrDefault(pid));
        check(atStart.Count == 0 && later.SequenceEqual([(@"Y:\lib2\steamapps\common\Brand New\bn.exe", "Steam"), (@"W:\GOG\Other Game\o.exe", "GOG")]) && again.Count == 0 && reused.SequenceEqual([(@"W:\GOG\Third\t.exe", "GOG")]),
            "automatic check trigger: programs already running at the first look are not reported; a new one in a game folder is reported once per program file with its launcher (a second copy later is not); an ID used again after its process ended counts as new: " +
            string.Join(" | ", later.Concat(again).Concat(reused).Select(f => $"{f.Path} -> {f.Launcher}")));

        var real = new List<LauncherEntry>();
        foreach (string name in Launchers.Supported)
        {
            var clock = Stopwatch.StartNew();
            LauncherEntry? found = null;
            string? error = null;
            try
            {
                found = Launchers.Detect(name);
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
            }
            Console.WriteLine($"info this PC {name}: {error ?? (found == null ? "not installed" : $"{found.Games.Count} games, location {found.Location}")} ({clock.ElapsedMilliseconds} ms)");
            foreach (var game in found?.Games ?? [])
                Console.WriteLine($"info     {game.Name} | {game.StoreId ?? "no id"} | {game.InstallDir} | {game.Exes.Count} exes");
            check(error == null && (found == null || found.Name == name && found.Games.All(g => g.Name.Trim() != "" && Directory.Exists(g.InstallDir) && g.Confirmed == null &&
                g.Exes.All(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && x.StartsWith(g.InstallDir + "\\", StringComparison.OrdinalIgnoreCase) && File.Exists(x)))),
                $"this PC, {name}: read without error, every game has a name, an existing folder, no check yet, and only existing .exe files inside its folder");
            if (found != null) real.Add(found);
        }
        var bnet = real.FirstOrDefault(l => l.Name == "Battle.net");
        check(bnet == null || bnet.Games.Select(g => g.InstallDir).Distinct(StringComparer.OrdinalIgnoreCase).Count() == bnet.Games.Count,
            "this PC: no two Battle.net games share a folder: " + string.Join(" | ", bnet?.Games.Select(g => $"{g.Name}: {g.InstallDir}, {g.Exes.Count} exes, product {g.Product ?? "none"}") ?? []));
        var registryClock = Stopwatch.StartNew();
        var apps = Launchers.Installed();
        long appsTime = registryClock.ElapsedMilliseconds;
        registryClock.Restart();
        var recognised = Launchers.GameBar();
        check(apps.All(a => a.Name.Trim() != "" && a.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(a.Path)) && recognised.All(File.Exists),
            $"this PC's registry read without error: Windows' installed apps give {apps.Count} programs ({appsTime} ms), Game Bar {recognised.Count} ({registryClock.ElapsedMilliseconds} ms), every one an existing file");

        (string Name, string? Id, bool Expected)[] lookups =
        [
            ("Diablo IV", "battlenet:sample", true),
            ("Portal 2", "steam:620", true),
            ("Half-Life 2", "steam:220", true),
            ("Terraria", "steam:105600", true),
            ("Stardew Valley", "steam:413150", true),
            ("The Witcher 3 - Wild Hunt", "gog:1001", true),
            ("Baldur's Gate 3", "gog:1002", true),
            ("Cyberpunk 2077", "gog:1003", true),
            ("Fallout 2", "gog:1004", true),
            ("Disco Elysium", "gog:1005", true),
            ("SteamVR", "steam:250820", false),
            ("Blender", "steam:365670", false),
            ("SteamVR", null, false),
            ("Source SDK", null, false),
            ("Blender", null, false),
        ];
        foreach (var (name, id, expected) in lookups)
        {
            var clock = Stopwatch.StartNew();
            bool? result = GameDb.IsGame(new GameEntry { Name = name, StoreId = id });
            check(result == expected, $"[network] GameDb {name} ({id ?? "no id, by name"}): {State(result)}, expected {State(expected)} ({clock.ElapsedMilliseconds} ms)");
        }
        foreach (var (name, productName, expected) in new (string Name, string Product, bool Expected)[]
        {
            ("Diablo IV Public Test", "Diablo IV", true),
            ("Overwatch Public Test", "Overwatch", true),
            ("StarCraft Remastered Beta", "StarCraft", true),
            ("Inkscape", "Inkscape", false),
        })
        {
            var clock = Stopwatch.StartNew();
            bool? result = GameDb.IsGame(new GameEntry { Name = name, Product = productName });
            check(result == expected, $"[network] GameDb {name} with the product name {productName}: {State(result)}, expected {State(expected)} ({clock.ElapsedMilliseconds} ms)");
        }
        foreach (var game in real.SelectMany(l => l.Games))
            game.Confirmed = GameDb.IsGame(game);
        foreach (var game in real.SelectMany(l => l.Games).Where(g => g.Confirmed == null))
            game.Confirmed = GameDb.IsGame(game);
        foreach (var game in real.SelectMany(l => l.Games))
            Console.WriteLine($"info [network] GameDb this PC: {game.Name} ({game.StoreId ?? "no id"}, product {game.Product ?? "none"}): {State(game.Confirmed)}");
        check(bnet == null || bnet.Games.All(g => g.Confirmed == true), "[network] this PC: every Battle.net entry is a game: " + string.Join(", ", bnet?.Games.Select(g => $"{g.Name} {State(g.Confirmed)}") ?? []));

        string endpoint = GameDb.Endpoint;
        var silent = new List<TcpClient>();
        try
        {
            var closed = new TcpListener(IPAddress.Loopback, 0);
            closed.Start();
            int port = ((IPEndPoint)closed.LocalEndpoint).Port;
            closed.Stop();
            GameDb.Endpoint = $"http://127.0.0.1:{port}/sparql";
            check(GameDb.IsGame(new GameEntry { Name = "Sample Saga" }) == null, "GameDb: nothing answers at the address (offline): null");
            var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            GameDb.Endpoint = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/sparql";
            string busy = "HTTP/1.1 429 Too Many Requests\r\nRetry-After: 1\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            var reply = Serve(server, ["HTTP/1.1 500 Internal Server Error\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"], silent);
            check(GameDb.IsGame(new GameEntry { Name = "Sample Saga" }) == null && reply.Wait(5000), "GameDb: HTTP 500: null");
            reply = Serve(server, [Json("{\"error\":{\"code\":\"internal_api_error\",\"info\":\"test\"}}")], silent);
            check(GameDb.IsGame(new GameEntry { Name = "Game One", StoreId = "steam:10" }) == null && reply.Wait(5000), "GameDb: an API error in an HTTP 200 answer: null");
            reply = Serve(server, [busy, busy, Json("{\"head\":{},\"boolean\":true}")], silent);
            var clock = Stopwatch.StartNew();
            bool? retried = GameDb.IsGame(new GameEntry { Name = "Game One", StoreId = "steam:10" });
            check(retried == true && reply.Wait(5000) && clock.Elapsed.TotalSeconds is >= 1.9 and < 5, $"GameDb: HTTP 429 with Retry-After 1 twice, then an answer: waits and answers {State(retried)} after {clock.Elapsed.TotalSeconds:F1} s");
            reply = Serve(server, [.. Enumerable.Repeat(busy, 30)], silent);
            clock.Restart();
            retried = GameDb.IsGame(new GameEntry { Name = "Game One", StoreId = "steam:10" });
            check(retried == null && clock.Elapsed.TotalSeconds is >= 9.5 and < 12, $"GameDb: HTTP 429 on every try: null after {clock.Elapsed.TotalSeconds:F1} s (timeout 10 s)");
            server.Stop();
            server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            GameDb.Endpoint = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/sparql";
            reply = Serve(server, [null], silent);
            clock.Restart();
            bool? late = GameDb.IsGame(new GameEntry { Name = "Sample Saga" });
            check(late == null && clock.Elapsed.TotalSeconds is >= 9.5 and < 12, $"GameDb: a server that never answers: null after {clock.Elapsed.TotalSeconds:F1} s (timeout 10 s)");
            server.Stop();
            server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            GameDb.Endpoint = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/sparql";
            string no = Json("{\"head\":{},\"boolean\":false}"), yes = Json("{\"head\":{},\"boolean\":true}"), failure = "HTTP/1.1 500 Internal Server Error\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
            foreach (var (replies, expected, what) in new (string[] Replies, bool? Expected, string What)[]
            {
                ([no, yes], true, "name not found, product name found: game"),
                ([no, no], false, "neither found: not a game"),
                ([no, failure], null, "name not found, product lookup failed: no answer"),
                ([failure, no], null, "name lookup failed, product name not found: no answer"),
                ([failure, yes], true, "name lookup failed, product name found: game"),
            })
            {
                reply = Serve(server, replies, silent);
                bool? answer = GameDb.IsGame(new GameEntry { Name = "Sample Saga Preview", Product = "Sample Saga" });
                check(answer == expected && reply.Wait(5000), $"GameDb with a product name, {what}: {State(answer)}");
            }
            foreach (var (entry, replies, expected, what) in new (GameEntry Entry, string[] Replies, bool Expected, string What)[]
            {
                (new GameEntry { Name = "Sample Saga Preview", Product = "Sample Saga" }, [yes], true, "name found: the product name is not asked"),
                (new GameEntry { Name = "Sample Saga", Product = "SAMPLE SAGA" }, [no], false, "product name equal to the name in another case: asked once"),
            })
            {
                reply = Serve(server, replies, silent);
                clock.Restart();
                bool? answer = GameDb.IsGame(entry);
                check(answer == expected && reply.Wait(5000) && clock.Elapsed.TotalSeconds < 5, $"GameDb with a product name, {what}: {State(answer)} after {clock.Elapsed.TotalSeconds:F1} s");
            }
            server.Stop();
        }
        finally
        {
            GameDb.Endpoint = endpoint;
            foreach (var client in silent) client.Dispose();
        }

        List<LauncherEntry> sample =
        [
            new() { Name = "Steam", Location = @"C:\Program Files (x86)\Steam; E:\Steam Games", Games =
            [
                new() { Name = "Sample Racer", InstallDir = @"C:\Program Files (x86)\Steam\steamapps\common\Sample Racer", StoreId = "steam:10", Exes = [@"C:\r\a.exe", @"C:\r\b.exe"], Confirmed = true },
                new() { Name = "Sample Tool Kit", InstallDir = @"C:\Program Files (x86)\Steam\steamapps\common\Sample Tool Kit", StoreId = "steam:20", Exes = [@"C:\s\a.exe"], Confirmed = false },
                new() { Name = "Sample Shooter", InstallDir = @"E:\Steam Games\steamapps\common\Sample Shooter", StoreId = "steam:30", Exes = [], Confirmed = null },
            ] },
            new() { Name = "GOG", Location = @"W:\GOG", Games = [new() { Name = "Sample Quest", InstallDir = @"W:\GOG\Sample Quest", StoreId = "gog:1001", Exes = [@"W:\GOG\Sample Quest\SampleQuest.exe"], Confirmed = true }] },
            new() { Name = "EA", Location = "", Games = [] },
        ];
        OnUiThread(check, () =>
        {
            string before = JsonSerializer.Serialize(sample);
            using (var window = new SettingsWindow(sample))
            {
                window.Launchers[0].Games[0].Name = "changed";
                window.Launchers[0].Games.RemoveAt(1);
                window.Launchers.RemoveAt(1);
                check(JsonSerializer.Serialize(sample) == before && window.Text == "Axiom Package Priority - Settings" && window.FormBorderStyle == FormBorderStyle.Sizable && window.ShowInTaskbar && !window.TopMost,
                    "SettingsWindow: a normal window titled \"Axiom Package Priority - Settings\"; it edits a deep copy, the list it was given is unchanged");
            }
            foreach (var (text, expected) in new[] { ("Save", DialogResult.OK), ("Cancel", DialogResult.Cancel), ("Close", DialogResult.Cancel) })
            {
                using var window = new SettingsWindow(sample) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false };
                bool closed = false, focusable = false;
                window.FormClosed += (_, _) => closed = true;
                window.Shown += (_, _) =>
                {
                    focusable = window.CanFocus;
                    window.BeginInvoke(() => ButtonOf(window, text).PerformClick());
                };
                var result = window.ShowDialog();
                check(result == expected && window.DialogResult == expected && closed && focusable && JsonSerializer.Serialize(window.Launchers) == before,
                    $"SettingsWindow shown modal (can take focus: {focusable}): {text} closes it with {expected}");
            }
            foreach (var (text, expected) in new[] { ("Save", DialogResult.OK), ("Cancel", DialogResult.Cancel), ("Close", DialogResult.Cancel) })
            {
                using var host = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, ClientSize = new Size(1200, 900) };
                var page = new SettingsWindow(sample) { TopLevel = false, FormBorderStyle = FormBorderStyle.None, Dock = DockStyle.Fill };
                bool closed = false;
                page.FormClosed += (_, _) => closed = true;
                host.Controls.Add(page);
                page.Show();
                host.Show();
                var size = page.Size;
                ButtonOf(page, text).PerformClick();
                check(closed && page.DialogResult == expected && size == host.ClientSize,
                    $"SettingsWindow hosted (TopLevel false, no border, docked): fills its {host.ClientSize.Width}x{host.ClientSize.Height} host; {text} closes it with {expected} (disposed afterwards: {page.IsDisposed})");
            }
            var (picture, save, card) = Render(sample, 1200, 900, Path.Combine(output, "settings_sample_1200x900.png"));
            int steamTop = card.Y;
            Color[] seen = [picture.GetPixel(2, 2), picture.GetPixel(card.X + 4, card.Y + 30), picture.GetPixel(card.X, card.Y + 30), picture.GetPixel(save.X + 4, save.Y + save.Height / 2)];
            check(seen.Select(c => c.ToArgb()).SequenceEqual([Back.ToArgb(), PanelColor.ToArgb(), Line.ToArgb(), Gold.ToArgb()]),
                "SettingsWindow 1200x900 picture: window, panel, panel border and Save button colours " + string.Join(", ", seen.Select(c => $"#{c.R:X2}{c.G:X2}{c.B:X2}")));
            int x = (int)Math.Max(300, (card.Width) * 0.55f) + card.X;
            check(Count(picture, new Rectangle(x, steamTop + 56, 120, 26), Green) > 0 && Count(picture, new Rectangle(x, steamTop + 82, 120, 26), Gray) > 0,
                "SettingsWindow 1200x900 picture: game state in green, not a game in gray");
            picture.Dispose();
            Render(sample, 760, 560, Path.Combine(output, "settings_sample_760x560.png")).Picture.Dispose();
            Console.WriteLine("info pictures: " + Path.Combine(output, "settings_sample_1200x900.png") + ", " + Path.Combine(output, "settings_sample_760x560.png"));
            Render(real, 1200, 900, Path.Combine(output, "settings_this_pc_1200x900.png")).Picture.Dispose();
            Console.WriteLine("info [network] picture of this PC's launchers: " + Path.Combine(output, "settings_this_pc_1200x900.png"));
        });

        var picked = real.FirstOrDefault(l => l.Name == "GOG" && l.Games.Count > 0) ?? real.FirstOrDefault(l => l.Games.Count > 0);
        if (picked == null)
        {
            Console.WriteLine("info SettingsWindow Detect check not run: no launcher with games on this PC");
            Directory.Delete(samples, true);
            return;
        }
        var answers = new TcpListener(IPAddress.Loopback, 0);
        answers.Start();
        GameDb.Endpoint = $"http://127.0.0.1:{((IPEndPoint)answers.LocalEndpoint).Port}/sparql";
        Serve(answers, ["HTTP/1.1 500 Internal Server Error\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", .. Enumerable.Repeat(Json("{\"head\":{},\"boolean\":true}"), picked.Games.Count)], silent, 500);
        OnUiThread(check, () =>
        {
            using var window = new SettingsWindow([]) { StartPosition = FormStartPosition.Manual, Location = new Point(-30000, -30000), ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Size = new Size(1200, 900) };
            using var timer = new System.Windows.Forms.Timer { Interval = 50 };
            var clock = new Stopwatch();
            Button? detect = null;
            int busyTicks = 0;
            bool saveLocked = true;
            window.Shown += (_, _) =>
            {
                detect = Descendants(window).OfType<Button>().Where(b => b.Text == "Detect").OrderBy(b => b.Parent!.Top).ElementAt(Array.IndexOf(Launchers.Supported, picked.Name));
                detect.PerformClick();
                clock.Start();
                timer.Start();
            };
            timer.Tick += (_, _) =>
            {
                if (clock.Elapsed.TotalSeconds > 90)
                {
                    timer.Stop();
                    ButtonOf(window, "Cancel").PerformClick();
                    return;
                }
                if (!detect!.Enabled)
                {
                    busyTicks++;
                    saveLocked &= !ButtonOf(window, "Save").Enabled;
                    if (busyTicks == 10) Shot(window, Path.Combine(output, "settings_detecting_1200x900.png"));
                    return;
                }
                timer.Stop();
                Shot(window, Path.Combine(output, "settings_detected_1200x900.png"));
                ButtonOf(window, "Save").PerformClick();
            };
            var result = window.ShowDialog();
            var found = window.Launchers.SingleOrDefault(l => l.Name == picked.Name);
            check(result == DialogResult.OK && window.Launchers.Count == 1 && found != null && found.Games.Select(g => g.InstallDir).SequenceEqual(picked.Games.Select(g => g.InstallDir)) && found.Games.All(g => g.Confirmed == true),
                $"SettingsWindow Detect on {picked.Name} (answers from a local server, 0.5 s each, the first one an HTTP 500): {found?.Games.Count} games found and marked game, the unanswered one asked again, Save returns them");
            check(busyTicks >= 5 && saveLocked, $"SettingsWindow Detect runs off the UI thread: the window handled {busyTicks} timer ticks of 50 ms during {clock.Elapsed.TotalSeconds:F1} s, Save disabled meanwhile");
            Console.WriteLine("info pictures: " + Path.Combine(output, "settings_detecting_1200x900.png") + ", " + Path.Combine(output, "settings_detected_1200x900.png"));
        });
        GameDb.Endpoint = endpoint;
        answers.Stop();
        foreach (var client in silent) client.Dispose();
        Directory.Delete(samples, true);
    }

    static (Bitmap Picture, Rectangle Save, Rectangle Card) Render(IReadOnlyList<LauncherEntry> launchers, int width, int height, string file)
    {
        using var window = new SettingsWindow(launchers) { FormBorderStyle = FormBorderStyle.None, Size = new Size(width, height) };
        foreach (var control in Descendants(window).Prepend(window)) _ = control.Handle;
        var picture = new Bitmap(width, height);
        window.DrawToBitmap(picture, new Rectangle(0, 0, width, height));
        picture.Save(file, ImageFormat.Png);
        var save = ButtonOf(window, "Save");
        var card = Descendants(window).OfType<Button>().Where(b => b.Text == "Detect").OrderBy(b => b.Parent!.Top).First().Parent!;
        return (picture, window.RectangleToClient(save.RectangleToScreen(save.ClientRectangle)), window.RectangleToClient(card.RectangleToScreen(card.ClientRectangle)));
    }

    static void Shot(Form window, string file)
    {
        using var picture = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(picture, new Rectangle(0, 0, window.Width, window.Height));
        picture.Save(file, ImageFormat.Png);
    }

    static int Count(Bitmap picture, Rectangle area, Color color)
    {
        int count = 0;
        for (int y = area.Top; y < area.Bottom; y++)
            for (int x = area.Left; x < area.Right; x++)
                if (picture.GetPixel(x, y).ToArgb() == color.ToArgb()) count++;
        return count;
    }

    static Button ButtonOf(Control root, string text) => Descendants(root).OfType<Button>().Single(b => b.Text == text);

    static IEnumerable<Control> Descendants(Control root) => root.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));

    static void OnUiThread(Action<bool, string> check, Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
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
        if (error != null) check(false, "SettingsWindow checks stopped by " + error);
    }

    static Task Serve(TcpListener server, string?[] replies, List<TcpClient> silent, int delay = 0) => Task.Run(() =>
    {
        foreach (string? reply in replies)
        {
            TcpClient client;
            try
            {
                client = server.AcceptTcpClient();
            }
            catch (SocketException)
            {
                return;
            }
            var stream = client.GetStream();
            var request = new StringBuilder();
            var buffer = new byte[4096];
            while (!request.ToString().Contains("\r\n\r\n"))
            {
                int read = stream.Read(buffer);
                if (read == 0) break;
                request.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
            if (reply == null)
            {
                lock (silent) silent.Add(client);
                return;
            }
            Thread.Sleep(delay);
            stream.Write(Encoding.ASCII.GetBytes(reply));
            client.Dispose();
        }
    });

    static string Json(string body) => $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";

    static Dictionary<string, string> Values(params (string Name, string Value)[] values) => values.ToDictionary(v => v.Name, v => v.Value, StringComparer.OrdinalIgnoreCase);

    static bool Same(IEnumerable<string> a, IEnumerable<string> b) => a.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(b.Order(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

    static string Escape(string path) => path.Replace("\\", "\\\\");

    static string State(bool? confirmed) => confirmed switch { true => "game", false => "not a game", null => "no answer (null)" };
}
