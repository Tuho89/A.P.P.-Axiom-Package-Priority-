using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Management;
using System.Runtime.InteropServices;
using AxiomPackagePriority;

if (args.Length == 2 && args[0] == "sleep")
{
    Thread.Sleep(int.Parse(args[1]) * 1000);
    return 0;
}
if (args.Length == 2 && args[0] == "d3d")
{
    int hr = D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, out _, out _, out _);
    Console.WriteLine($"D3D11CreateDevice 0x{hr:X8}");
    Thread.Sleep(int.Parse(args[1]) * 1000);
    return 0;
}
if (args.Length == 2 && args[0] == "gpu")
{
    Load.Gpu();
    Load.Cpu();
    for (int i = 0; i < int.Parse(args[1]); i++)
    {
        Thread.Sleep(1000);
        using var nvidia = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu --format=csv,noheader,nounits") { RedirectStandardOutput = true, CreateNoWindow = true })!;
        string reading = nvidia.StandardOutput.ReadToEnd().Trim();
        Console.WriteLine($"{DateTime.Now:HH:mm:ss} overlay GPU {Load.Gpu():F1}%  nvidia-smi {reading}%  overlay CPU {Load.Cpu():F1}%");
    }
    return 0;
}
if (args.Length == 2 && args[0] == "pickup")
{
    string here = AppContext.BaseDirectory;
    File.Copy(Environment.ProcessPath!, Path.Combine(here, "aptest_d3d.exe"), true);
    for (int trial = 1; trial <= int.Parse(args[1]); trial++)
    {
        Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr early);
        Native.PdhAddEnglishCounter(early, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr earlyCounter);
        Names(early, earlyCounter);
        Thread.Sleep(1000);
        Names(early, earlyCounter);
        using var probe = Process.Start(new ProcessStartInfo(Path.Combine(here, "aptest_d3d.exe"), "d3d 15") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        string marker = $"pid_{probe.Id}_";
        int earlyAt = -1, newAt = -1;
        for (int second = 1; second <= 8 && (earlyAt < 0 || newAt < 0); second++)
        {
            Thread.Sleep(1000);
            Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr recent);
            Native.PdhAddEnglishCounter(recent, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr recentCounter);
            Names(recent, recentCounter);
            Thread.Sleep(200);
            if (newAt < 0 && Names(recent, recentCounter).Any(n => n.StartsWith(marker))) newAt = second;
            Native.PdhCloseQuery(recent);
            if (earlyAt < 0 && Names(early, earlyCounter).Any(n => n.StartsWith(marker))) earlyAt = second;
        }
        Console.WriteLine($"trial {trial}: child pid {probe.Id}; first seen by a fresh query after {newAt} s, by the query opened before it started after {earlyAt} s (-1 = not within 8 s)");
        probe.Kill();
        Native.PdhCloseQuery(early);
    }
    return 0;

    static List<string> Names(IntPtr query, IntPtr counter)
    {
        Native.PdhCollectQueryData(query);
        uint size = 0;
        if (Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, IntPtr.Zero) != 0x800007D2) return [];
        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out uint count, buffer);
            return Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer + i * 24)) ?? "").ToList();
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
if (args.Length == 2 && args[0] == "render")
{
    Application.SetHighDpiMode(HighDpiMode.SystemAware);
    foreach (var (state, name) in new[] { (Sample(), "game"), (Sample() with { Cpu = 100, Gpu = 100 }, "load100"), (Sample() with { Program = "SampleGame.exe", Detail = "Single mode, from your list", Learning = false, Cycle = 0, Progress = 0, GpuProgress = 0, CycleScores = [] }, "single"), (Sample() with { Active = false, Status = "Standing By", StatusDetail = "Waiting for a game or listed program", Program = "None", ProgramPath = null, Detail = "Waiting for a game or listed program", Learning = false, Cycle = 0, Progress = 0, GpuProgress = 0, CycleScores = [], Assigned = 0, Free = 0xFFFFFF, Live = "" }, "idle"), (Sample() with { Detail = "Learned start: no change  •  81 FPS  •  GPU as found", Learning = false, Cycle = 12, Progress = 1, GpuProgress = 1, Solidified = "Sample Game" }, "learned") })
        foreach (var (w, h) in new[] { (560, 300), (720, 420), (779, 469), (780, 470), (900, 560), (1000, 720), (1100, 860), (1119, 779), (1120, 780), (1240, 860) })
        {
            using var form = new AppWindow(() => [], _ => { }, () => { }, "0.1.0") { Size = new Size(w, h) };
            form.SetState(state);
            using var bitmap = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
            bitmap.Save(Path.Combine(args[1], $"window_{name}_{w}x{h}.png"), ImageFormat.Png);
        }
    foreach (int size in new[] { 16, 20, 24, 32 })
    {
        using var trayIcon = Ui.LogoIcon(size);
        using var small = trayIcon.ToBitmap();
        using var zoomed = new Bitmap(size * 8, size * 8);
        using (var g = Graphics.FromImage(zoomed))
        {
            g.Clear(Color.FromArgb(32, 32, 32));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(small, 0, 0, size * 8, size * 8);
        }
        zoomed.Save(Path.Combine(args[1], $"tray_{size}_x8.png"), ImageFormat.Png);
    }
    return 0;
}
if (args.Length is 3 or 4 && args[0] == "show")
{
    Application.SetHighDpiMode(HighDpiMode.SystemAware);
    IntPtr foreground = GetForegroundWindow();
    var form = new AppWindow(() => [], _ => { }, () => { }, "0.1.0");
    var timer = new System.Windows.Forms.Timer { Interval = 1000 };
    int ticks = 0;
    timer.Tick += (_, _) =>
    {
        form.SetState(Sample() with { Cpu = Load.Cpu(), Gpu = Load.Gpu(), Parked = Power.Parked() });
        if (++ticks < int.Parse(args[1])) return;
        using var shot = new Bitmap(form.Width, form.Height);
        using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(form.Location, Point.Empty, form.Size);
        shot.Save(args[2], ImageFormat.Png);
        long style = GetWindowLongPtr(form.Handle, -20).ToInt64();
        Console.WriteLine($"location {form.Location}, size {form.Size}, ex-style 0x{style:X8}: noactivate {(style & 0x08000000) != 0}, toolwindow {(style & 0x80) != 0}, topmost {(style & 0x8) != 0}; foreground unchanged {GetForegroundWindow() == foreground}, overlay is foreground {GetForegroundWindow() == form.Handle}");
        Application.Exit();
    };
    form.SetState(Sample());
    form.Show();
    if (args.Length == 4) form.ShowPage(args[3]);
    timer.Start();
    Application.Run();
    return 0;
}
if (args.Length >= 1 && args[0] == "frames") return FramesTests.Manual(args);
if (args.Length == 2 && args[0] == "resetter")
{
    var self = Process.GetCurrentProcess();
    var until = DateTime.Now.AddSeconds(int.Parse(args[1]));
    while (DateTime.Now < until)
    {
        self.ProcessorAffinity = (nint)0xFFFFFF;
        Thread.Sleep(100);
    }
    return 0;
}
if (args.Length == 4 && args[0] == "spin")
{
    var spinUntil = DateTime.Now.AddSeconds(double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
    var spinEnd = DateTime.Now.AddSeconds(double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
    var spinners = Enumerable.Range(0, int.Parse(args[1])).Select(_ => new Thread(() => { while (DateTime.Now < spinUntil) { } })).ToList();
    spinners.ForEach(t => t.Start());
    spinners.ForEach(t => t.Join());
    Thread.Sleep(Math.Max(0, (int)(spinEnd - DateTime.Now).TotalMilliseconds));
    return 0;
}
if (args.Length == 2 && args[0] == "spawn")
{
    Console.ReadLine();
    using var spawned = Process.Start(Path.Combine(AppContext.BaseDirectory, args[1]), "sleep 120");
    Thread.Sleep(120000);
    return 0;
}
if (args.Length >= 1 && args[0] == "dummy") return MemoryTests.Dummy(args);
if (args.Length == 2 && args[0] == "window") return LeaksTests.Window(args);
if (args.Length == 1 && args[0] is "leaks" or "about" or "launchers")
{
    int good = 0, bad = 0;
    Action<bool, string> report = (ok, what) =>
    {
        if (ok) good++; else bad++;
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
    };
    if (args[0] == "leaks") LeaksTests.Run(report);
    else if (args[0] == "launchers") LauncherTests.Run(report);
    else AboutPageTests.Run(report);
    Console.WriteLine($"{good} passed, {bad} failed");
    return bad == 0 ? 0 : 1;
}
if (args.Length > 0)
{
    Console.WriteLine("unknown arguments: " + string.Join(" ", args));
    return 2;
}

Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
const long MB = 1 << 20;
int passed = 0, failed = 0;
string dir = AppContext.BaseDirectory;

void Check(bool ok, string what)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
}

static Topology Make(params (ulong Mask, int Efficiency, long L3)[] cores) => new(cores.Select(c => new Core(c.Mask, c.Efficiency, c.L3)).ToArray());
static IEnumerable<(ulong, int, long)> Smt(int first, int count, int efficiency, long l3) => Enumerable.Range(first, count).Select(i => (3UL << (2 * i), efficiency, l3));
static IEnumerable<(ulong, int, long)> Plain(int first, int count, int efficiency, long l3) => Enumerable.Range(first, count).Select(i => (1UL << i, efficiency, l3));

void Split(Topology t, bool single, int percent, ulong program, ulong others, string name)
{
    var (p, o) = t.Split(single, percent);
    Check(p == program && o == others, $"{name}, {(single ? "single" : "multi")} {percent}%: program {Topology.Lps(p)}, others {Topology.Lps(o)}");
}

void KillDummies()
{
    foreach (var p in Process.GetProcesses().Where(p => p.ProcessName.StartsWith("aptest_", StringComparison.OrdinalIgnoreCase)))
    {
        try
        {
            p.Kill();
            p.WaitForExit(5000);
        }
        catch (Exception e)
        {
            Console.WriteLine($"info could not end {p.ProcessName} pid {p.Id}: {e.Message}");
        }
    }
}

KillDummies();

var live = Topology.Read();
var x3d12 = Make([.. Smt(0, 6, 0, 96 * MB), .. Smt(6, 6, 0, 32 * MB)]);
Split(x3d12, true, 25, 0x0000FC, 0xFFFF03, "12-core X3D");
Split(x3d12, false, 25, 0x03FFFF, 0xFC0000, "12-core X3D");
Split(x3d12, true, 20, 0x00003C, 0xFFFFC3, "12-core X3D");
Split(x3d12, false, 20, 0x0FFFFF, 0xF00000, "12-core X3D");
Split(x3d12, true, 0, 0x00000C, 0xFFFFF3, "12-core X3D");
Split(x3d12, false, 0, 0x3FFFFF, 0xC00000, "12-core X3D");
Split(x3d12, true, 100, 0x3FFFFF, 0xC00000, "12-core X3D");
Split(x3d12, false, 100, 0x00000C, 0xFFFFF3, "12-core X3D");

var intel = Make([.. Smt(0, 8, 1, 36 * MB), .. Plain(16, 12, 0, 36 * MB)]);
Split(intel, true, 25, 0x000000FC, 0x0FFFFF03, "Intel 8 P-cores + 12 E-cores");
Split(intel, false, 25, 0x001FFFFF, 0x0FE00000, "Intel 8 P-cores + 12 E-cores");
var eight = Make([.. Smt(0, 8, 0, 32 * MB)]);
Split(eight, true, 25, 0x003C, 0xFFC3, "8 identical cores");
Split(eight, false, 25, 0x3FFC, 0xC003, "8 identical cores");
var x3d16 = Make([.. Smt(0, 8, 0, 96 * MB), .. Smt(8, 8, 0, 32 * MB)]);
Split(x3d16, true, 25, 0x000003FC, 0xFFFFFC03, "16-core X3D");
Split(x3d16, false, 25, 0x00FFFFFF, 0xFF000000, "16-core X3D");
var six = Make([.. Plain(0, 6, 0, 32 * MB)]);
Split(six, true, 25, 0x02, 0x3D, "6 cores without SMT");
Split(six, false, 25, 0x3E, 0x01, "6 cores without SMT");
var two = Make([.. Smt(0, 2, 0, 8 * MB)]);
Split(two, true, 25, 0xC, 0x3, "2 cores");
Split(two, false, 25, 0xC, 0x3, "2 cores");
var big = Make([.. Smt(0, 32, 0, 32 * MB)]);
Split(big, true, 25, 0x000000000003FFFC, 0xFFFFFFFFFFFC0003, "32 cores, 64 processors");
Split(big, false, 25, 0x0003FFFFFFFFFFFC, 0xFFFC000000000003, "32 cores, 64 processors");
Check(Topology.Lps(ulong.MaxValue) == "0-63" && Topology.Lps(1UL << 63) == "63" && Topology.Lps(0) == "none" && Topology.Lps(0xFFFF03) == "0-1, 8-23" && Topology.Lps(0x15) == "0, 2, 4",
    "processor list text");
var prefixed = new[] { live, intel, eight, x3d16, six, two, big }.SelectMany(t => new[] { true, false }.SelectMany(s => new[] { 0, 20, 25, 50, 75, 100 }.Select(pc => (Topology: t, t.Split(s, pc).Program)))).ToList();
Check(prefixed.All(split => split.Topology.Prefix(split.Topology.CoresIn(split.Program)) == split.Program),
    $"every single and multi split is the first N cores of one fastest-first order ({prefixed.Count} splits on 7 CPUs), so live adjustment adds and removes cores along it");

string settingsPath = Path.Combine(dir, "settings_test.json");
File.Delete(settingsPath);
var defaults = Settings.Load(settingsPath);
Check(File.Exists(settingsPath) && defaults.Percentage == 25 && defaults.Single.Length == 0 && defaults.Multi.Length == 0 && defaults.Exclude.Length == 0,
    "missing settings file: written with 25% and empty single, multi and exclude lists, and read back");
File.WriteAllText(settingsPath, "{ \"percentage\": 20, \"single\": [ \"a.exe\", ], }");
var edited = Settings.Load(settingsPath);
Check(edited.Percentage == 20 && edited.Single.SequenceEqual(["a.exe"]) && edited.Multi.Length == 0 && edited.Exclude.Length == 0,
    "settings keys in any case, trailing commas, missing lists empty");
File.WriteAllText(settingsPath, "{ broken");
bool threw = false;
try
{
    Settings.Load(settingsPath);
}
catch (Exception)
{
    threw = true;
}
Check(threw, "malformed settings file: error raised");
File.Delete(settingsPath);

ulong parkedNow = Power.Parked();
Check((parkedNow & ~live.All) == 0, "parked processors read: " + Topology.Lps(parkedNow));

foreach (var name in new[] { "single", "multi", "other", "custom", "excluded", "preset", "child", "orphan", "late" })
    File.Copy(Environment.ProcessPath!, Path.Combine(dir, $"aptest_{name}.exe"), true);

Process Run(string name, string arguments) => Process.Start(new ProcessStartInfo(Path.Combine(dir, $"aptest_{name}.exe"), arguments) { RedirectStandardInput = true, CreateNoWindow = true })!;
ulong MaskOf(int pid)
{
    IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
    try
    {
        return handle != IntPtr.Zero && Native.GetProcessAffinityMask(handle, out nuint mask, out _) ? mask : 0;
    }
    finally
    {
        Native.CloseHandle(handle);
    }
}
void SetMask(int pid, ulong mask)
{
    IntPtr handle = Native.OpenProcess(Native.PROCESS_SET_INFORMATION, false, pid);
    try
    {
        if (!Native.SetProcessAffinityMask(handle, (nuint)mask)) throw new Win32Exception();
    }
    finally
    {
        Native.CloseHandle(handle);
    }
}
int[] MemIo(int pid)
{
    IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
    try
    {
        return handle != IntPtr.Zero && Priority.GetMemory(handle, out int memory) == null && Priority.GetIo(handle, out int io) == null ? [memory, io] : [];
    }
    finally
    {
        Native.CloseHandle(handle);
    }
}
int[] Prio(int pid)
{
    IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION, false, pid);
    try
    {
        return handle != IntPtr.Zero && Priority.GetMemory(handle, out int memory) == null && Priority.GetIo(handle, out int io) == null && Priority.GetGpu(handle, out int gpu) == null ? [memory, io, gpu] : [];
    }
    finally
    {
        Native.CloseHandle(handle);
    }
}
List<Native.Proc> Snap() => Native.Snapshot().Where(p => p.Name.StartsWith("aptest_", StringComparison.OrdinalIgnoreCase) || p.Name.Equals("csrss.exe", StringComparison.OrdinalIgnoreCase)).ToList();
int PidOf(string name)
{
    for (int i = 0; i < 100; i++)
    {
        var found = Native.Snapshot().FirstOrDefault(p => p.Name == name);
        if (found.Name != null) return found.Pid;
        Thread.Sleep(50);
    }
    return 0;
}

ulong full = live.All;
var (singleProgram, singleOthers) = live.Split(true, 25);
var (multiProgram, multiOthers) = live.Split(false, 25);
string learnedPath = Path.Combine(dir, "learned_test.json");
File.Delete(learnedPath);
var learning = Learning.Load(learnedPath);
var engine = new Engine(live, new Settings { Percentage = 25, Single = ["aptest_single.exe"], Multi = ["APTEST_MULTI.EXE"], Exclude = ["aptest_excluded.exe"] }, learning);
var other = Run("other", "sleep 120");
var custom = Run("custom", "spawn aptest_child.exe");
var excluded = Run("excluded", "sleep 120");
var preset = Run("preset", "sleep 120");
SetMask(custom.Id, 0x0F0F0F);
SetMask(excluded.Id, 0x00000F);
SetMask(preset.Id, singleOthers);
engine.Pass(Snap());
engine.Pass(Snap());
Check(MaskOf(other.Id) == full && MaskOf(custom.Id) == 0x0F0F0F && MaskOf(excluded.Id) == 0x0F && MaskOf(preset.Id) == singleOthers && engine.Summary == "idle",
    "no listed program running: nothing changed");

var multi = Run("multi", "sleep 120");
engine.Pass(Snap());
Check(MaskOf(multi.Id) == multiProgram, "multi program started: it gets " + Topology.Lps(multiProgram));
Check(engine.ModeName == "multi" && engine.Programs == "aptest_multi.exe" && engine.Assigned == multiProgram && engine.Free == multiOthers, "overlay data in multi mode: program, assigned and free threads");
Check(MaskOf(other.Id) == multiOthers && MaskOf(custom.Id) == multiOthers && MaskOf(preset.Id) == multiOthers, "multi mode: other processes moved to " + Topology.Lps(multiOthers));
Check(MaskOf(excluded.Id) == 0x0F, "multi mode: excluded process untouched");
for (int i = 0; i < 50 && Prio(multi.Id).Length == 0; i++) Thread.Sleep(20);
engine.Pass(Snap());
Check(Prio(multi.Id).SequenceEqual([5, 2, 4]) && Prio(other.Id).SequenceEqual([2, 1, 1]) && Prio(excluded.Id).SequenceEqual([5, 2, 2]),
    $"multi mode priorities (memory/I/O/GPU) after the next pass: program {string.Join("/", Prio(multi.Id))}, others {string.Join("/", Prio(other.Id))}, excluded untouched {string.Join("/", Prio(excluded.Id))}");

var single = Run("single", "sleep 120");
engine.Pass(Snap());
Check(MaskOf(single.Id) == singleProgram && MaskOf(multi.Id) == singleOthers, "single and multi running together: single takes priority, the multi program goes to the others");
Check(MaskOf(other.Id) == singleOthers && MaskOf(custom.Id) == singleOthers && MaskOf(preset.Id) == singleOthers && MaskOf(excluded.Id) == 0x0F,
    "single mode: others on " + Topology.Lps(singleOthers) + ", excluded untouched");
Check(engine.Summary == "single: aptest_single.exe", "summary: " + engine.Summary);
Check(engine.ModeName == "single" && engine.Assigned == singleProgram && engine.Free == singleOthers, "overlay data in single mode: assigned and free threads");

custom.StandardInput.WriteLine();
int child = PidOf("aptest_child.exe");
SetMask(Environment.ProcessId, singleOthers);
IntPtr tester = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION, false, Environment.ProcessId);
Priority.SetMemory(tester, Priority.MemoryLow);
Priority.SetIo(tester, Priority.IoLow);
var orphan = Run("orphan", "sleep 120");
Priority.SetMemory(tester, Priority.MemoryNormal);
Priority.SetIo(tester, Priority.IoNormal);
Native.CloseHandle(tester);
SetMask(Environment.ProcessId, full);
var late = Run("late", "sleep 120");
SetMask(single.Id, full);
engine.Pass(Snap());
Check(MemIo(late.Id).SequenceEqual([2, 1]), $"a background process started during the session gets low memory and I/O priority on its first pass ({string.Join("/", MemIo(late.Id))})");
Check(child != 0 && MaskOf(child) == singleOthers, "child started by a moved process during the session: inherited mask kept");
Check(MaskOf(orphan.Id) == singleOthers && MaskOf(late.Id) == singleOthers, "processes started during the session: moved to the others");
Check(MaskOf(single.Id) == singleProgram, "single program that reset its own affinity: set again");
engine.Pass(Snap());
engine.Pass(Snap());

single.Kill();
single.WaitForExit();
single.Dispose();
engine.Pass(Snap());
Check(MaskOf(multi.Id) == multiProgram && MaskOf(other.Id) == multiOthers && MaskOf(child) == multiOthers && MaskOf(orphan.Id) == multiOthers && MaskOf(late.Id) == multiOthers,
    "single program exited while the multi program runs: switched to multi mode");

multi.Kill();
multi.WaitForExit();
multi.Dispose();
engine.Pass(Snap());
Check(MaskOf(other.Id) == full && MaskOf(custom.Id) == 0x0F0F0F && MaskOf(late.Id) == full, "listed programs exited: moved processes have their own masks back");
Check(MaskOf(child) == 0x0F0F0F, "child born during the session: gets its parent's mask from before the session");
Check(MaskOf(orphan.Id) == full, "process born during the session from an unknown parent: gets all processors");
Check(MaskOf(preset.Id) == singleOthers && MaskOf(excluded.Id) == 0x0F, "process whose own mask equals a split: back to it; excluded untouched");
Check(engine.Summary == "idle", "summary: " + engine.Summary);
Check(engine.ModeName == "idle" && engine.Programs == "" && engine.Assigned == 0 && engine.Free == full, "overlay data when idle: nothing assigned, all threads free");
for (int i = 0; i < 50 && Prio(orphan.Id).Length == 0; i++) Thread.Sleep(20);
Check(Prio(other.Id).SequenceEqual([5, 2, 2]) && Prio(custom.Id).SequenceEqual([5, 2, 2]) && Prio(child).SequenceEqual([5, 2, 2]) && Prio(orphan.Id).SequenceEqual([5, 2, 2]),
    $"listed programs exited: priorities back to {string.Join("/", Prio(other.Id))}, the child born during the session (it inherited its parent's lowered memory and I/O priority) back to {string.Join("/", Prio(child))}, the process born during the session from an unknown parent with low memory and I/O priority back to the Windows defaults {string.Join("/", Prio(orphan.Id))}");

single = Run("single", "sleep 120");
engine.Pass(Snap());
Check(MaskOf(single.Id) == singleProgram && MaskOf(other.Id) == singleOthers && MaskOf(child) == singleOthers, "second session started");
for (int i = 0; i < 50 && Prio(single.Id).Length == 0; i++) Thread.Sleep(20);
engine.Pass(Snap());
Check(Prio(single.Id).SequenceEqual([5, 2, 4]), $"second session: the program's priorities after the next pass {string.Join("/", Prio(single.Id))}");
engine.Restore();
Check(MaskOf(single.Id) == full && MaskOf(other.Id) == full && MaskOf(custom.Id) == 0x0F0F0F && MaskOf(child) == 0x0F0F0F && MaskOf(orphan.Id) == full &&
    MaskOf(late.Id) == full && MaskOf(preset.Id) == singleOthers && MaskOf(excluded.Id) == 0x0F, "exit while a listed program runs: every process restored");
engine.RestorePriorities();
Check(Prio(single.Id).SequenceEqual([5, 2, 2]) && Prio(other.Id).SequenceEqual([5, 2, 2]), $"exit while a listed program runs: priorities restored too ({string.Join("/", Prio(single.Id))}, {string.Join("/", Prio(other.Id))})");

File.Copy(Environment.ProcessPath!, Path.Combine(dir, "aptest_resetter.exe"), true);
var resetter = Run("resetter", "resetter 60");
engine.Pass(Snap());
for (int i = 0; i < 5; i++)
{
    Thread.Sleep(300);
    engine.Pass(Snap());
}
Check(learning.IsReturner("aptest_resetter.exe"), "program that keeps setting its own affinity back: remembered");
learning.Save(learnedPath);
Check(Learning.Load(learnedPath).IsReturner("APTEST_RESETTER.EXE"), "remembered program kept in learned.json");
engine.Restore();
KillDummies();

string gameDir = Path.GetFullPath(Path.Combine(dir, "..", "aptest_games"));
foreach (string target in new[] { gameDir, Path.Combine(gameDir, "elsewhere") })
{
    foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
    {
        string relative = Path.GetRelativePath(dir, file);
        if (relative.StartsWith("aptest_", StringComparison.OrdinalIgnoreCase) || relative.Contains("_test")) continue;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, relative))!);
        File.Copy(file, Path.Combine(target, relative), true);
    }
    File.Copy(Environment.ProcessPath!, Path.Combine(target, "aptest_game.exe"), true);
}
var gameSettings = new Settings
{
    Percentage = 25,
    Launchers = [new LauncherEntry { Name = "Test", Location = gameDir, Games = [new GameEntry { Name = "Test Game", InstallDir = gameDir, Exes = [Path.Combine(gameDir, "aptest_game.exe")], Confirmed = true }] }],
};
gameSettings.Save(settingsPath);
var reread = Settings.Load(settingsPath);
Check(reread.Launchers.Count == 1 && reread.Launchers[0].Games.Count == 1 && reread.Launchers[0].Games[0].Confirmed == true && reread.Launchers[0].Games[0].Exes.Count == 1, "settings with a launcher and a confirmed game saved and read back");
File.Delete(settingsPath);
var gameEngine = new Engine(live, gameSettings, learning);
var bystander = Run("other", "sleep 120");
var impostor = Process.Start(new ProcessStartInfo(Path.Combine(gameDir, "elsewhere", "aptest_game.exe"), "sleep 120") { CreateNoWindow = true })!;
gameEngine.Pass(Snap());
Check(gameEngine.Game == null && MaskOf(impostor.Id) == full && MaskOf(bystander.Id) == full, "same exe name in another folder: not the game, nothing moved");
var gameProcess = Process.Start(new ProcessStartInfo(Path.Combine(gameDir, "aptest_game.exe"), "sleep 120") { CreateNoWindow = true })!;
var layoutChecks = new (ulong Game, ulong Others, string Name)[]
{
    (live.Split(true, 25).Program, live.Split(true, 25).Others, "fastest 25%"),
    (live.Split(true, 50).Program, live.Split(true, 50).Others, "V-Cache half"),
    (live.Split(false, 25).Program, live.Split(false, 25).Others, "75%"),
    (full, full, "no change"),
};
for (int cycle = 0; cycle < 4; cycle++)
{
    gameEngine.Pass(Snap());
    var (g, o, n) = layoutChecks[cycle];
    Check(gameEngine.Game == "Test Game" && gameEngine.GamePids.SetEquals([gameProcess.Id]) && gameEngine.ModeName == "game" && gameEngine.Programs == "Test Game" &&
        learning.State("Test Game").Cycle == cycle + 1 && MaskOf(gameProcess.Id) == g && MaskOf(bystander.Id) == o && MaskOf(impostor.Id) == o,
        $"learning cycle {cycle + 1} uses layout {cycle} ({n}): game {Topology.Lps(MaskOf(gameProcess.Id))}, others {Topology.Lps(MaskOf(bystander.Id))}");
    for (int second = 0; second < 3700; second++) learning.Tick("Test Game", TimeSpan.FromSeconds(1), 60);
}
gameProcess.Kill();
gameProcess.WaitForExit();
gameProcess.Dispose();
gameEngine.Pass(Snap());
Check(gameEngine.Game == null && gameEngine.ModeName == "idle" && MaskOf(bystander.Id) == full && MaskOf(impostor.Id) == full, "game exited: idle, everything back on all threads");
KillDummies();

File.Copy(Environment.ProcessPath!, Path.Combine(dir, "aptest_spin.exe"), true);
var spinEngine = new Engine(live, new Settings { Percentage = 25, Single = ["aptest_spin.exe"] }, learning, 1, 3);
var spinBystander = Run("other", "sleep 120");
var spinner = Run("spin", "spin 6 5 40");
var spinClock = Stopwatch.StartNew();
int spinPeak = 0;
while (spinClock.Elapsed.TotalSeconds < 4.5)
{
    spinEngine.Pass(Snap());
    spinPeak = Math.Max(spinPeak, spinEngine.LiveCores);
    Thread.Sleep(250);
}
int spinCores = spinEngine.LiveCores;
ulong spinMask = MaskOf(spinner.Id), spinOthers = MaskOf(spinBystander.Id);
Check(spinPeak >= 4 && spinCores == spinPeak && spinMask == live.Prefix(spinCores) && spinOthers == (full & ~live.Prefix(spinCores)),
    $"live: a single-list program keeping 6 threads busy gets more cores: started on 3, now {spinCores} ({Topology.Lps(spinMask)}), others on {Topology.Lps(spinOthers)}, {spinEngine.Busy:F1} of {spinEngine.LiveThreads} threads busy");
while (spinClock.Elapsed.TotalSeconds < 17)
{
    spinEngine.Pass(Snap());
    Thread.Sleep(250);
}
Check(spinEngine.LiveCores == 3 && MaskOf(spinner.Id) == live.Prefix(3) && MaskOf(spinBystander.Id) == (full & ~live.Prefix(3)),
    $"live: once the program idles it gives cores back one at a time, down to {spinEngine.LiveCores} ({Topology.Lps(MaskOf(spinner.Id))}) and not below until {spinClock.Elapsed.TotalSeconds:F1} s");
spinEngine.Restore();
KillDummies();
var floorEngine = new Engine(eight, new Settings { Percentage = 25, Single = ["aptest_single.exe"] }, learning);
var floorProgram = Run("single", "sleep 120");
floorEngine.Pass(Snap());
Check(floorEngine.LiveCores == 3 && MaskOf(floorProgram.Id) == eight.Prefix(3),
    $"live minimum: on 8 cores the 25% single split is {eight.CoresIn(eight.Split(true, 25).Program)} cores ({Topology.Lps(eight.Split(true, 25).Program)}), the program starts on {floorEngine.LiveCores} cores ({Topology.Lps(MaskOf(floorProgram.Id))})");
floorEngine.Restore();
floorEngine.RestorePriorities();
KillDummies();
File.Copy(Environment.ProcessPath!, Path.Combine(dir, "aptest_big.exe"), true);
var plenty = new MemoryReading(65536, 40000, 20000, 20000, 0, 20000, 80000, 0, 0);
var scarce = plenty with { AvailableMB = 4096, FreeMB = 1024, StandbyMB = 3072 };
var memoryState = plenty;
var trimEngine = new Engine(live, new Settings { Percentage = 25, Single = ["aptest_single.exe"] }, learning, 5, 30, 0.5) { MemoryNow = () => memoryState };
var hog = Process.Start(new ProcessStartInfo(Path.Combine(dir, "aptest_big.exe"), "dummy alloc 300") { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
string? hogReady = hog.StandardOutput.ReadLine();
hog.StandardInput.WriteLine("touch");
string? hogTouched = hog.StandardOutput.ReadLine();
var busyDummy = Run("spin", "spin 2 20 20");
var trimGame = Run("single", "sleep 120");
long HogSet()
{
    hog.Refresh();
    return hog.WorkingSet64 >> 20;
}
void Passes(double seconds)
{
    var passClock = Stopwatch.StartNew();
    while (passClock.Elapsed.TotalSeconds < seconds)
    {
        trimEngine.Pass(Snap());
        Thread.Sleep(100);
    }
}
long hogBefore = HogSet();
Passes(1.2);
long notAllowed = HogSet();
trimEngine.TrimAllowed = true;
Passes(1.2);
long roomy = HogSet();
memoryState = scarce;
Passes(1.2);
long hogAfter = HogSet();
Check(hogReady == "ready" && hogTouched == "touch" && hogBefore >= 300 && notAllowed >= 300 && roomy >= 300 && hogAfter < 100,
    $"trimming: the largest idle background program keeps its working set while trimming is not allowed ({hogBefore} -> {notAllowed} MB) and when allowed with {plenty.AvailableMB:N0} of {plenty.TotalMB:N0} MB available ({roomy} MB); with {scarce.AvailableMB:N0} MB available it is trimmed to {hogAfter} MB");
trimEngine.Restore();
trimEngine.RestorePriorities();
hog.StandardInput.WriteLine("exit");
hog.WaitForExit(5000);
hog.Dispose();
KillDummies();

var sw = Stopwatch.StartNew();
for (int i = 0; i < 20; i++) Native.Snapshot();
Console.WriteLine($"info process list of {Native.Snapshot().Count} processes: {sw.Elapsed.TotalMilliseconds / 20:F2} ms per read");

try
{
    using var watcher = new ManagementEventWatcher("SELECT * FROM Win32_ProcessStartTrace");
    var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
    var clock = Stopwatch.StartNew();
    watcher.EventArrived += (_, e) => seen.Enqueue($"{e.NewEvent["ProcessName"]} pid {e.NewEvent["ProcessID"]} after {clock.Elapsed.TotalMilliseconds:F0} ms");
    watcher.Start();
    clock.Restart();
    using var probe = Run("late", "sleep 1");
    Thread.Sleep(1500);
    watcher.Stop();
    Console.WriteLine($"info launch events without elevation: on, {seen.Count} events, probe pid {probe.Id}: {string.Join("; ", seen.Where(s => s.Contains($"pid {probe.Id} ")))}");
}
catch (Exception e)
{
    Console.WriteLine($"info launch events without elevation: off, {e.GetType().Name}: {e.Message.Trim()}");
}

Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr cpuQuery);
Native.PdhAddEnglishCounter(cpuQuery, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out IntPtr cpuCounter);
var cpuPairs = new List<(double Own, double Windows)>();
Native.PdhCollectQueryData(cpuQuery);
Load.Cpu();
for (int i = 0; i < 5; i++)
{
    Thread.Sleep(1000);
    double own = Load.Cpu();
    Native.PdhCollectQueryData(cpuQuery);
    uint size = 0;
    Native.PdhGetFormattedCounterArray(cpuCounter, 0x200, ref size, out _, IntPtr.Zero);
    IntPtr buffer = Marshal.AllocHGlobal((int)size);
    Native.PdhGetFormattedCounterArray(cpuCounter, 0x200, ref size, out _, buffer);
    cpuPairs.Add((own, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(buffer, 16))));
    Marshal.FreeHGlobal(buffer);
}
Native.PdhCloseQuery(cpuQuery);
Check(cpuPairs.All(p => Math.Abs(p.Own - p.Windows) <= 5), "CPU load against Windows' % Processor Time over the same seconds: " + string.Join(", ", cpuPairs.Select(p => $"{p.Own:F1}/{p.Windows:F1}")));
double? gpuFirst = Load.Gpu();
Thread.Sleep(1000);
double? gpuNext = Load.Gpu();
string smi = "";
try
{
    using var nvidia = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu --format=csv,noheader,nounits") { RedirectStandardOutput = true, CreateNoWindow = true })!;
    smi = nvidia.StandardOutput.ReadToEnd().Trim();
    nvidia.WaitForExit();
}
catch (Exception e)
{
    smi = "not available: " + e.Message;
}
Check(gpuFirst == null && gpuNext is >= 0 and <= 100, $"GPU load: first read empty ({gpuFirst?.ToString() ?? "none"}), second {gpuNext:F1}% (nvidia-smi says {smi}%)");

List<string> Instances(IntPtr query, IntPtr counter)
{
    Native.PdhCollectQueryData(query);
    uint size = 0;
    if (Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out _, IntPtr.Zero) != 0x800007D2) return [];
    IntPtr buffer = Marshal.AllocHGlobal((int)size);
    try
    {
        Native.PdhGetFormattedCounterArray(counter, 0x200, ref size, out uint count, buffer);
        return Enumerable.Range(0, (int)count).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer + i * 24)) ?? "").ToList();
    }
    finally
    {
        Marshal.FreeHGlobal(buffer);
    }
}
File.Copy(Environment.ProcessPath!, Path.Combine(dir, "aptest_d3d.exe"), true);
Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr openQuery);
Native.PdhAddEnglishCounter(openQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr openCounter);
Instances(openQuery, openCounter);
Thread.Sleep(1000);
int instancesBefore = Instances(openQuery, openCounter).Count;
var d3d = Run("d3d", "d3d 20");
Thread.Sleep(3000);
Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr freshQuery);
Native.PdhAddEnglishCounter(freshQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out IntPtr freshCounter);
Instances(freshQuery, freshCounter);
Thread.Sleep(1000);
var fresh = Instances(freshQuery, freshCounter);
var later = Instances(openQuery, openCounter);
string tag = $"pid_{d3d.Id}_";
bool inOpen = later.Any(n => n.StartsWith(tag)), inFresh = fresh.Any(n => n.StartsWith(tag));
Console.WriteLine($"info GPU counter instances: open query {instancesBefore} before the child, {later.Count} after; child pid {d3d.Id} in open query {later.Count(n => n.StartsWith(tag))}, in fresh query {fresh.Count(n => n.StartsWith(tag))}");
if (inFresh) Check(inOpen, "GPU counter query opened before a process started includes that process");
else Console.WriteLine("info GPU counter pickup check not decided: the child did not appear in a fresh query either");
Native.PdhCloseQuery(openQuery);
Native.PdhCloseQuery(freshQuery);

LauncherTests.Run(Check);
FramesTests.Run(Check);
LearningTests.Run(Check);
LiveTests.Run(Check);
StressTests.Run(Check);
DialogsTests.Run(Check);
NvmlTests.Run(Check);
AnalysisTests.Run(Check);
NvapiCurveTests.Run(Check);
MemoryTests.Run(Check);
ReportTests.Run(Check);
GpuPageTests.Run(Check);
GamesPageTests.Run(Check);
LeaksTests.Run(Check);
AboutPageTests.Run(Check);
GpuTunerTests.Run(Check);

Exception? menuError = null;
Rectangle menuShown = default, menuArea = default;
var menuThread = new Thread(() =>
{
    try
    {
        using var testMenu = new ContextMenuStrip();
        foreach (string item in new[] { "Status", "Window", "Settings", "Reload settings", "Start at logon", "Exit" }) testMenu.Items.Add(item);
        Ui.KeepAboveTaskbar(testMenu);
        menuArea = Screen.PrimaryScreen!.WorkingArea;
        typeof(ContextMenuStrip).GetMethod("ShowInTaskbar", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(testMenu, [menuArea.Right - 20, menuArea.Bottom + 20]);
        Application.DoEvents();
        menuShown = testMenu.Bounds;
        testMenu.Close();
    }
    catch (Exception e)
    {
        menuError = e;
    }
});
menuThread.SetApartmentState(ApartmentState.STA);
menuThread.Start();
menuThread.Join();
Check(menuError == null && menuShown.Height > 0 && menuShown.Bottom <= menuArea.Bottom && menuShown.Top >= menuArea.Top,
    $"tray menu opened the way Windows Forms opens it for a click 20 px inside the taskbar: moved above it, rows {menuShown.Top}-{menuShown.Bottom}, taskbar starts at {menuArea.Bottom}" + (menuError == null ? "" : ": " + menuError.GetBaseException().Message));

using (var trayIcon = Ui.LogoIcon(16))
using (var trayBitmap = trayIcon.ToBitmap())
{
    int gold = 0, left = 16, right = -1, top = 16, bottom = -1;
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            var pixel = trayBitmap.GetPixel(x, y);
            if (pixel is { A: > 200, R: > 180, G: > 110, B: < 100 }) gold++;
            if (pixel.A <= 16) continue;
            (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
        }
    Check(trayBitmap.Size == new Size(16, 16) && trayBitmap.GetPixel(0, 0).A == 0 && trayBitmap.GetPixel(15, 0).A == 0 && gold >= 30 && (left, right, top, bottom) == (0, 15, 0, 15),
        $"tray icon: the gold logo fills the 16x16 icon edge to edge (drawn columns {left}-{right}, rows {top}-{bottom}), {gold} gold pixels, top corners transparent");
}

KillDummies();
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static UiState Sample() => new(
    true, true, "All Optimal", "Games get the best CPU threads!",
    "Sample Game", @"E:\Games\Sample Game\SampleGame.exe", "Learning the best start…  •  81 FPS", true, 8, 0.67, 0.58, null, [62, 70, 75, 78, 80, 81, 81.5],
    0xFC, 0xFFFF03, 0, 0xFFFFFF,
    18, 42, Enumerable.Range(0, 60).Select(i => 15 + 8 * Math.Sin(i / 4.0)).ToArray(), Enumerable.Range(0, 60).Select(i => 40 + 12 * Math.Sin(i / 3.0)).ToArray(),
    [("SampleGame.exe", 21, @"E:\Games\Sample Game\SampleGame.exe", true), ("chat.exe", 3, null, false), ("browser.exe", 2, null, false), ("Everything else", 6, null, false)],
    "Sample 12-Core Processor", "12C / 24T", "64 MB (threads 0 – 23)", "High performance", "Disabled (all cores active)", "3 cores live, 58% busy");

[DllImport("d3d11.dll")]
static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk, out IntPtr device, out int level, out IntPtr context);

[DllImport("user32.dll")]
static extern IntPtr GetForegroundWindow();

[DllImport("user32.dll")]
static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
