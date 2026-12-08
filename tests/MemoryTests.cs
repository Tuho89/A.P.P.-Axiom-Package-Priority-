using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Text;
using AxiomPackagePriority;

static class MemoryTests
{
    public static void Run(Action<bool, string> check)
    {
        string dir = AppContext.BaseDirectory;
        var started = new List<Process>();
        Process Start(string name, string arguments)
        {
            string exe = Path.Combine(dir, $"memtest_{name}.exe");
            File.Copy(Environment.ProcessPath!, exe, true);
            var process = Process.Start(new ProcessStartInfo(exe, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true })!;
            started.Add(process);
            string? ready = process.StandardOutput.ReadLine();
            if (ready != "ready") throw new InvalidOperationException($"memtest_{name}.exe {arguments} said {ready ?? "nothing"}");
            return process;
        }
        try
        {
            ReadTests(check);
            ProcessTests(check, Start);
            BookTests(check, Start);
            PageTests(check, dir);
        }
        catch (Exception e)
        {
            check(false, "memory tests stopped by " + e);
        }
        finally
        {
            foreach (var process in started)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.StandardInput.WriteLine("exit");
                        if (!process.WaitForExit(5000)) process.Kill();
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine($"info memtest dummy pid {process.Id} not ended cleanly: {e.Message}");
                }
                process.Dispose();
            }
        }
    }

    static void ReadTests(Action<bool, string> check)
    {
        var early = Memory.Read();
        Console.WriteLine($"info first Read() of this test: page reads {early.PageReadsPerSec}/s, page faults {early.PageFaultsPerSec}/s (NaN when no earlier Read() exists in the process)");
        Thread.Sleep(500);
        Memory.Read();
        var clock = Stopwatch.StartNew();
        var (windows, m) = Windows();
        double seconds = clock.Elapsed.TotalSeconds;
        double Mb(string key) => windows.TryGetValue(key, out double v) ? v / (1 << 20) : double.NaN;
        double Kb(string key) => windows.TryGetValue(key, out double v) ? v / 1024 : double.NaN;
        double standby = Mb("standby cache reserve bytes") + Mb("standby cache normal priority bytes") + Mb("standby cache core bytes");
        Console.WriteLine($"info memory: total {m.TotalMB} / Win32_OperatingSystem {Kb("TotalVisibleMemorySize"):F0}; available {m.AvailableMB} / Get-Counter {Mb("available bytes"):F0} / Win32_OperatingSystem {Kb("FreePhysicalMemory"):F0}; " +
            $"free {m.FreeMB} / {Mb("free & zero page list bytes"):F0}; standby {m.StandbyMB} / {standby:F0}; modified {m.ModifiedMB} / {Mb("modified page list bytes"):F0}; " +
            $"commit {m.CommitMB} / {Mb("committed bytes"):F0}; limit {m.CommitLimitMB} / {Mb("commit limit"):F0} / Win32_OperatingSystem {Kb("TotalVirtualMemorySize"):F0}; " +
            $"page reads {m.PageReadsPerSec:F1}/s over {seconds:F2} s / Get-Counter {windows.GetValueOrDefault("page reads/sec", double.NaN):F1}/s over 5 s; page faults {m.PageFaultsPerSec:F0}/s / {windows.GetValueOrDefault("page faults/sec", double.NaN):F0}/s");
        check(m.TotalMB > 0 && m.AvailableMB > 0 && m.AvailableMB <= m.TotalMB && m.FreeMB >= 0 && m.StandbyMB >= 0 && m.ModifiedMB >= 0 && m.FreeMB + m.StandbyMB + m.ModifiedMB <= m.TotalMB &&
            m.CommitMB > 0 && m.CommitMB <= m.CommitLimitMB && double.IsFinite(m.PageReadsPerSec) && m.PageReadsPerSec >= 0 && double.IsFinite(m.PageFaultsPerSec) && m.PageFaultsPerSec >= 0,
            $"memory reading plausible: {m}");
        check(Math.Abs(m.AvailableMB - m.StandbyMB - m.FreeMB) <= 64,
            $"available from GlobalMemoryStatusEx = standby + free from PDH within 64 MB: {m.AvailableMB} vs {m.StandbyMB + m.FreeMB}");
        check(Math.Abs(m.TotalMB - Kb("TotalVisibleMemorySize")) <= 1 && Math.Abs(m.CommitLimitMB - Mb("commit limit")) <= 1 && Math.Abs(m.CommitLimitMB - Kb("TotalVirtualMemorySize")) <= 1,
            "total and commit limit match Win32_OperatingSystem and Get-Counter within 1 MB");
        check(Math.Abs(m.AvailableMB - Mb("available bytes")) <= 256 && Math.Abs(m.AvailableMB - Kb("FreePhysicalMemory")) <= 256 && Math.Abs(m.FreeMB - Mb("free & zero page list bytes")) <= 256 &&
            Math.Abs(m.StandbyMB - standby) <= 256 && Math.Abs(m.ModifiedMB - Mb("modified page list bytes")) <= 256,
            "available, free, standby and modified match Get-Counter and Win32_OperatingSystem within 256 MB (read while that PowerShell still runs)");
        check(Math.Abs(m.CommitMB - Mb("committed bytes")) <= 256, "commit used matches Get-Counter within 256 MB (read while that PowerShell still runs)");
        double faults = windows.GetValueOrDefault("page faults/sec", double.NaN), reads = windows.GetValueOrDefault("page reads/sec", double.NaN);
        check(m.PageFaultsPerSec * seconds >= 0.95 * faults * 5 && m.PageReadsPerSec * seconds >= 0.95 * reads * 5 - 1,
            $"page faults and page reads counted over our {seconds:F2} s are at least what Get-Counter counted over the 5 s inside it: faults {m.PageFaultsPerSec * seconds:F0} >= {faults * 5:F0}, reads {m.PageReadsPerSec * seconds:F0} >= {reads * 5:F0}");
    }

    static (Dictionary<string, double> Values, MemoryReading Reading) Windows()
    {
        string script = """
            $ProgressPreference = 'SilentlyContinue'
            $c = Get-Counter -Counter '\Memory\Available Bytes','\Memory\Standby Cache Reserve Bytes','\Memory\Standby Cache Normal Priority Bytes','\Memory\Standby Cache Core Bytes','\Memory\Modified Page List Bytes','\Memory\Free & Zero Page List Bytes','\Memory\Committed Bytes','\Memory\Commit Limit','\Memory\Page Reads/sec','\Memory\Page Faults/sec' -SampleInterval 5 -MaxSamples 1
            $o = Get-CimInstance Win32_OperatingSystem
            foreach ($s in $c.CounterSamples) { ($s.Path -split '\\')[-1] + '=' + $s.CookedValue.ToString('R', [cultureinfo]::InvariantCulture) }
            'TotalVisibleMemorySize=' + $o.TotalVisibleMemorySize
            'FreePhysicalMemory=' + $o.FreePhysicalMemory
            'TotalVirtualMemorySize=' + $o.TotalVirtualMemorySize
            'end'
            Start-Sleep -Milliseconds 1500
            """;
        using var shell = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script))) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        var values = new Dictionary<string, double>();
        for (string? line; (line = shell.StandardOutput.ReadLine()) != null && line != "end";)
            if (line.Split('=') is [string key, string value]) values[key] = double.Parse(value, CultureInfo.InvariantCulture);
        var reading = Memory.Read();
        shell.StandardOutput.ReadToEnd();
        shell.WaitForExit();
        return (values, reading);
    }

    static void ProcessTests(Action<bool, string> check, Func<string, string, Process> start)
    {
        var mem = start("mem", "dummy alloc 300");
        var proc = new Native.Proc(mem.Id, Environment.ProcessId, "memtest_mem.exe");
        var first = Memory.Processes([proc]).SingleOrDefault();
        var touchClock = Stopwatch.StartNew();
        mem.StandardInput.WriteLine("touch");
        Thread.Sleep(1000);
        var during = Memory.Processes([proc]).SingleOrDefault();
        double touchSeconds = touchClock.Elapsed.TotalSeconds;
        string? touched = mem.StandardOutput.ReadLine();
        var full = Memory.Processes([proc]).SingleOrDefault();
        mem.Refresh();
        long ws = mem.WorkingSet64 >> 20, priv = mem.PrivateMemorySize64 >> 20;
        check(first is { Name: "memtest_mem.exe", PrivateMB: >= 300, WorkingSetMB: < 100 } && double.IsNaN(first.PageFaultsPerSec) && double.IsNaN(first.ReadMBPerSec) && double.IsNaN(first.WriteMBPerSec),
            $"dummy with 300 MB allocated, not touched: private {first?.PrivateMB} MB, working set {first?.WorkingSetMB} MB, first sample has no rates ({first?.PageFaultsPerSec})");
        double faults = (during?.PageFaultsPerSec ?? 0) * touchSeconds, pages = ((during?.WorkingSetMB ?? 0) - (first?.WorkingSetMB ?? 0)) * (1 << 20) / (double)Environment.SystemPageSize;
        check(during != null && during.PageFaultsPerSec > 0 && Math.Abs(faults - pages) <= 0.2 * pages,
            $"while it touches the 300 MB: {during?.PageFaultsPerSec:F0} page faults/s over {touchSeconds:F3} s = {faults:F0} faults for {pages:F0} pages added to the working set ({first?.WorkingSetMB} -> {during?.WorkingSetMB} MB)");
        check(touched == "touch" && full != null && full.WorkingSetMB >= 300 && Math.Abs(full.WorkingSetMB - ws) <= 2 && Math.Abs(full.PrivateMB - priv) <= 2,
            $"after touching: working set {full?.WorkingSetMB} MB (Process.WorkingSet64 {ws} MB), private {full?.PrivateMB} MB (Process.PrivateMemorySize64 {priv} MB)");
        Memory.Processes([proc]);
        var clock = Stopwatch.StartNew();
        mem.StandardInput.WriteLine("io");
        string? io = mem.StandardOutput.ReadLine();
        var after = Memory.Processes([proc]).SingleOrDefault();
        double seconds = clock.Elapsed.TotalSeconds, written = (after?.WriteMBPerSec ?? 0) * seconds, read = (after?.ReadMBPerSec ?? 0) * seconds;
        check(io == "io" && written is >= 63.9 and <= 64.5 && read is >= 127.9 and <= 128.5,
            $"dummy writes a 64 MB file and reads it twice: {after?.WriteMBPerSec:F1} MB/s written and {after?.ReadMBPerSec:F1} MB/s read over {seconds * 1000:F0} ms = {written:F2} MB and {read:F2} MB");
        var all = Native.Snapshot();
        var sw = Stopwatch.StartNew();
        var list = Memory.Processes(all);
        Console.WriteLine($"info Processes() on this PC unelevated: {list.Count} of {all.Count} processes read in {sw.Elapsed.TotalMilliseconds:F1} ms");
        long freed = Priority.Trim(mem.Id);
        var trimmed = Memory.Processes([proc]).SingleOrDefault();
        check(freed >= 250 && trimmed != null && full != null && trimmed.WorkingSetMB + 250 <= full.WorkingSetMB,
            $"Trim on the dummy: {freed} MB freed, working set {trimmed?.WorkingSetMB} MB after");
        var deny = start("trimdeny", "dummy deny");
        long refused = Priority.Trim(deny.Id);
        check(refused == 0, $"Trim on a dummy that refuses access: returns {refused}");
    }

    static void BookTests(Action<bool, string> check, Func<string, string, Process> start)
    {
        var p1 = start("p1", "dummy");
        var p2 = start("p2", "dummy");
        var p3 = start("p3", "dummy");
        var deny = start("deny", "dummy deny");
        Native.Proc Proc(Process p, string name) => new(p.Id, Environment.ProcessId, $"memtest_{name}.exe");
        int[] o1 = Values(p1.Id), o2 = Values(p2.Id);
        var book = new PriorityBook();
        string changed = book.Apply(Proc(p1, "p1"), false);
        int[] set1 = Values(p1.Id);
        check(o1.SequenceEqual([5, 2, 2]) && changed == "memory 5 -> 2, I/O 2 -> 1, GPU 2 -> 1" && set1.SequenceEqual([2, 1, 1]),
            $"others target on a dummy: before {string.Join("/", o1)}, returned \"{changed}\", read back memory/I/O/GPU {string.Join("/", set1)}");
        string again = book.Apply(Proc(p1, "p1"), false);
        check(again == "" && Values(p1.Id).SequenceEqual([2, 1, 1]), $"same target again: nothing changed (\"{again}\")");
        IntPtr handle = Native.OpenProcess(Native.PROCESS_SET_INFORMATION, false, p1.Id);
        string? own = Priority.SetMemory(handle, Priority.MemoryMedium);
        Native.CloseHandle(handle);
        string back = book.Apply(Proc(p1, "p1"), false);
        check(own == null && back == "memory 3 -> 2" && Values(p1.Id).SequenceEqual([2, 1, 1]), $"the dummy's memory priority changed to 3 from outside: set back, returned \"{back}\"");
        string mine = book.Apply(Proc(p2, "p2"), true);
        int[] set2 = Values(p2.Id);
        check(o2.SequenceEqual([5, 2, 2]) && mine == "GPU 2 -> 4" && set2.SequenceEqual([5, 2, 4]),
            $"program target on a dummy: returned \"{mine}\", read back {string.Join("/", set2)}");
        string gone = book.Apply(Proc(p3, "p3"), false);
        p3.StandardInput.WriteLine("exit");
        bool exited = p3.WaitForExit(5000);
        int p3Id = p3.Id;
        string[] denied = [book.Apply(Proc(deny, "deny"), false), book.Apply(Proc(deny, "deny"), false), book.Apply(Proc(deny, "deny"), false)];
        check(denied.All(d => d == ""), "dummy that refuses access, applied 3 times: nothing changed each time");
        string system = book.Apply(new Native.Proc(4, 0, "System"), false);
        check(system == "", "System process (pid 4): nothing changed");
        var restored = book.Restore();
        int[] r1 = Values(p1.Id), r2 = Values(p2.Id);
        check(gone.Length > 0 && exited && r1.SequenceEqual(o1) && r2.SequenceEqual(o2) && restored.Count == 2 &&
            restored.Contains($"memtest_p1.exe pid {p1.Id}: memory 2 -> 5, I/O 1 -> 2, GPU 1 -> 2") && restored.Contains($"memtest_p2.exe pid {p2.Id}: GPU 4 -> 2"),
            $"Restore: originals back ({string.Join("/", r1)}, {string.Join("/", r2)}), the original recorded before the first change, the dummy pid {p3Id} that exited (its handle still open here) skipped: {string.Join(" | ", restored)}");
        handle = Native.OpenProcess(Native.PROCESS_SET_INFORMATION, false, p1.Id);
        string? between = Priority.SetMemory(handle, Priority.MemoryBelowNormal);
        string second = book.Apply(Proc(p1, "p1"), false);
        var secondRestore = book.Restore();
        int[] r1b = Values(p1.Id);
        string? reset = Priority.SetMemory(handle, Priority.MemoryNormal);
        Native.CloseHandle(handle);
        check(between == null && reset == null && second == "memory 4 -> 2, I/O 2 -> 1, GPU 2 -> 1" && r1b.SequenceEqual([4, 2, 2]) && secondRestore.SequenceEqual([$"memtest_p1.exe pid {p1.Id}: memory 2 -> 4, I/O 1 -> 2, GPU 1 -> 2"]),
            $"the dummy set itself to memory 4 between sessions: the next session records 4 as its original and restores {string.Join("/", r1b)} ({string.Join(" | ", secondRestore)})");
        bool refusedFirst = true;
        foreach (string name in new[] { "dwm.exe", "csrss.exe", "DWM.EXE" })
        {
            string fake = book.Apply(new Native.Proc(p1.Id, Environment.ProcessId, name), false);
            bool untouched = fake == "" && Values(p1.Id).SequenceEqual(o1);
            refusedFirst &= untouched;
            check(untouched, $"{name} refused before any call: a dummy given that name keeps {string.Join("/", Values(p1.Id))}");
        }
        var dwm = Native.Snapshot().Where(p => p.Name.Equals("dwm.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        if (refusedFirst && dwm.Count > 0)
        {
            string real = book.Apply(dwm[0], false);
            check(real == "" && book.Restore().Count == 0, $"the real dwm.exe pid {dwm[0].Pid}: refused, nothing to restore");
        }
        else check(false, $"the real dwm.exe not tried: name refusal {(refusedFirst ? "held" : "failed")}, {dwm.Count} dwm.exe found");
    }

    static int[] Values(int pid)
    {
        IntPtr handle = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION | Native.PROCESS_SET_INFORMATION, false, pid);
        if (handle == IntPtr.Zero) return [];
        try
        {
            return Priority.GetMemory(handle, out int memory) == null && Priority.GetIo(handle, out int io) == null && Priority.GetGpu(handle, out int gpu) == null ? [memory, io, gpu] : [];
        }
        finally
        {
            Native.CloseHandle(handle);
        }
    }

    static void PageTests(Action<bool, string> check, string dir)
    {
        var memory = new MemoryReading(32_000, 16_000, 1_000, 15_000, 600, 14_000, 40_000, 12.4, 4_321.7);
        string[] names = ["game.exe", "browser.exe", "Memory Compression", "MsMpEng.exe", "chat.exe", "explorer.exe", "dwm.exe", "launcher_helper.exe", "a_very_long_process_name_for_testing.exe", "launcher.exe", "svchost.exe", "OneDrive.exe", "notepad.exe", "conhost.exe"];
        long[] sets = [9_850, 2_410, 1_830, 640, 520, 410, 380, 350, 300, 260, 240, 190, 90, 12];
        var processes = names.Select((n, i) => new ProcessMemory(1000 + i, n, sets[i], sets[i] * 4 / 5, i * 37.5, i == 0 ? 12.34 : i * 0.05, i == 1 ? double.NaN : i * 0.02)).Reverse().ToList();
        var top = MemoryPage.Largest(processes);
        check(top.Count == 12 && top.Select(p => p.WorkingSetMB).SequenceEqual(sets.Take(12)), "page table: the 12 largest working sets, largest first: " + string.Join(", ", top.Select(p => p.WorkingSetMB)));
        Exception? error = null;
        var paint = typeof(Control).GetMethod("OnPaint", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var thread = new Thread(() =>
        {
            try
            {
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                foreach (var (w, h) in new[] { (560, 300), (900, 560), (1240, 860) })
                {
                    using var page = new MemoryPage { Size = new Size(w, h) };
                    page.SetData(memory, processes);
                    using var picture = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(picture))
                    {
                        g.Clear(page.BackColor);
                        paint.Invoke(page, [new PaintEventArgs(g, new Rectangle(0, 0, w, h))]);
                    }
                    bool window = page.IsHandleCreated;
                    string file = Path.Combine(dir, $"memory_page_{w}x{h}.png");
                    picture.Save(file, ImageFormat.Png);
                    int[] counts = Bar(picture);
                    double total = counts.Sum();
                    double[] shares = counts.Select(c => c / total).ToArray(), expected = [15_400 / 32_000.0, 600 / 32_000.0, 15_000 / 32_000.0, 1_000 / 32_000.0];
                    check(!window && total > w * 0.3 && shares.Zip(expected).All(s => Math.Abs(s.First - s.Second) <= 0.01),
                        $"page {w}x{h} painted into a bitmap, no window created ({!window}): memory bar {total} px, in use / modified / standby / free {string.Join(" / ", shares.Select(s => s.ToString("P1")))} (expected {string.Join(" / ", expected.Select(s => s.ToString("P1")))}), picture {file}");
                }
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) check(false, "page pictures stopped by " + error.GetBaseException());
    }

    static int[] Bar(Bitmap picture)
    {
        int[] colors = [Ui.Gold.ToArgb(), Ui.Muted.ToArgb(), Ui.Blue.ToArgb(), Ui.Green.ToArgb()];
        int panel = Ui.Panel.ToArgb(), back = Ui.Back.ToArgb(), most = 0;
        int[] best = new int[4];
        for (int y = 0; y < picture.Height; y++)
            for (int x = 0; x < picture.Width;)
            {
                int argb = picture.GetPixel(x, y).ToArgb();
                if (argb == panel || argb == back)
                {
                    x++;
                    continue;
                }
                int[] counts = new int[4];
                for (; x < picture.Width && (argb = picture.GetPixel(x, y).ToArgb()) != panel && argb != back; x++)
                {
                    int found = Array.IndexOf(colors, argb);
                    if (found >= 0) counts[found]++;
                }
                if (counts.Sum() > most) (most, best) = (counts.Sum(), counts);
            }
        return best;
    }

    public static int Dummy(string[] args)
    {
        try
        {
            IntPtr block = IntPtr.Zero;
            long size = 0;
            if (args.Length == 3 && args[1] == "alloc")
            {
                size = long.Parse(args[2]) << 20;
                block = Marshal.AllocHGlobal((IntPtr)size);
            }
            if (args.Length == 2 && args[1] == "deny")
            {
                var descriptor = new RawSecurityDescriptor("D:(A;;0x101000;;;WD)");
                byte[] binary = new byte[descriptor.BinaryLength];
                descriptor.GetBinaryForm(binary, 0);
                if (!SetKernelObjectSecurity(GetCurrentProcess(), (uint)SecurityInfos.DiscretionaryAcl, binary))
                {
                    Console.WriteLine("deny failed " + Marshal.GetLastWin32Error());
                    return 1;
                }
            }
            Console.WriteLine("ready");
            for (string? line; (line = Console.ReadLine()) != null && line != "exit";)
            {
                if (line == "touch")
                    for (long offset = 0; offset < size; offset += Environment.SystemPageSize)
                    {
                        Marshal.WriteByte(block + (nint)offset, 1);
                        if (offset % (10 << 20) == 0) Thread.Sleep(100);
                    }
                if (line == "io")
                {
                    string file = Path.Combine(AppContext.BaseDirectory, $"memtest_io_{Environment.ProcessId}.tmp");
                    File.WriteAllBytes(file, new byte[64 << 20]);
                    File.ReadAllBytes(file);
                    File.ReadAllBytes(file);
                    File.Delete(file);
                }
                Console.WriteLine(line);
            }
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine("dummy failed: " + e.Message);
            return 1;
        }
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool SetKernelObjectSecurity(IntPtr handle, uint information, byte[] descriptor);
}
