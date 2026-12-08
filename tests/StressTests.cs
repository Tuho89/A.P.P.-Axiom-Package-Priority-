using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AxiomPackagePriority;

static class StressTests
{
    public static void Run(Action<bool, string> check)
    {
        int buffer = Marshal.SizeOf<GpuStress.D3D11_BUFFER_DESC>(), mapped = Marshal.SizeOf<GpuStress.D3D11_MAPPED_SUBRESOURCE>(), adapter = Marshal.SizeOf<GpuStress.DXGI_ADAPTER_DESC>();
        check(buffer == 24 && mapped == 16 && adapter == 304,
            $"interop structs have the x64 sizes of d3d11.h and dxgi.h: D3D11_BUFFER_DESC {buffer} (24), D3D11_MAPPED_SUBRESOURCE {mapped} (16), DXGI_ADAPTER_DESC {adapter} (304)");

        string before = Smi();
        int[]? first = null, second = null;
        long during = 0;
        var a = new GpuStress { Reference = r => { first = (int[])r.Clone(); during = GpuMemory(); } };
        var clock = Stopwatch.StartNew();
        var sampler = Task.Run(() => new[] { 1.5, 2.5, 3.5, 4.5 }.Select(at =>
        {
            Thread.Sleep(Math.Max(0, (int)((at - clock.Elapsed.TotalSeconds) * 1000)));
            return (At: clock.Elapsed.TotalSeconds, Load: Smi());
        }).ToList());
        var ra = a.Run(TimeSpan.FromSeconds(5), CancellationToken.None);
        double ta = clock.Elapsed.TotalSeconds;
        var samples = sampler.Result;
        check(ra.Completed && ra.Errors == 0 && ra.WorkPerSecond > 0 && a.Adapter.Contains("NVIDIA"),
            $"5 s run on {a.Adapter}: completed {ra.Completed}, {ra.Errors} errors, {ra.WorkPerSecond:F2} dispatches per second, returned after {ta:F2} s{(ra.Failure == null ? "" : ", " + ra.Failure)}");
        check(samples.All(s => int.TryParse(s.Load, out int load) && load >= 90),
            $"nvidia-smi utilization.gpu during that run: {string.Join(", ", samples.Select(s => $"{s.Load}% asked at {s.At:F2} s"))}; before it {before}%");

        var b = new GpuStress { Reference = r => second = (int[])r.Clone() };
        var rb = b.Run(TimeSpan.FromSeconds(5), CancellationToken.None);
        double low = Math.Min(ra.WorkPerSecond, rb.WorkPerSecond), high = Math.Max(ra.WorkPerSecond, rb.WorkPerSecond);
        check(rb.Completed && rb.Errors == 0 && low > 0 && high <= 1.15 * low,
            $"two 5 s runs in a row: {ra.WorkPerSecond:F2} and {rb.WorkPerSecond:F2} dispatches per second, {(low > 0 ? (high / low - 1) * 100 : 0):F1}% apart, second run {rb.Errors} errors{(rb.Failure == null ? "" : ", " + rb.Failure)}");
        bool same = first != null && second != null && first.SequenceEqual(second);
        int distinct = first?.Distinct().Count() ?? 0;
        check(same && distinct >= GpuStress.Threads * 0.999,
            $"reference results of the two runs: identical {same}, {distinct} distinct values of {GpuStress.Threads}");

        var flipFirst = new GpuStress { Reference = r => r[0] ^= 1 };
        var flipLast = new GpuStress { Reference = r => r[^1] ^= 1 };
        var rf = flipFirst.Run(TimeSpan.FromSeconds(0.5), CancellationToken.None);
        var rl = flipLast.Run(TimeSpan.FromSeconds(0.5), CancellationToken.None);
        check(rf.Errors > 0 && rl.Errors > 0,
            $"one bit of the reference flipped in 0.5 s runs: first element {rf.Errors} errors at {rf.WorkPerSecond:F2} per second, last element {rl.Errors} errors at {rl.WorkPerSecond:F2} per second");

        var c = new GpuStress();
        using var cancel = new CancellationTokenSource(1000);
        var watch = Stopwatch.StartNew();
        var rc = c.Run(TimeSpan.FromSeconds(20), cancel.Token);
        double stopped = watch.Elapsed.TotalSeconds;
        check(stopped <= 1.5 && !rc.Completed && rc.Failure == "cancelled" && rc.Errors == 0,
            $"20 s run cancelled after 1 s: returned after {stopped:F2} s, completed {rc.Completed}, {rc.Errors} errors, failure {rc.Failure}");

        var brief = TimeSpan.FromMilliseconds(50);
        new GpuStress().Run(brief, CancellationToken.None);
        long memory = GpuMemory();
        var shorts = Enumerable.Range(0, 10).Select(_ => new GpuStress()).ToList();
        var results = shorts.Select(s => s.Run(brief, CancellationToken.None)).ToList();
        long grown = GpuMemory() - memory;
        check(results.All(r => r.Completed && r.Errors == 0) && during >= 4 << 20 && grown < 4 << 20,
            $"dedicated GPU memory of this process: {during / 1024} KB while the first run held its device, {grown / 1024} KB more after 10 runs of 50 ms than before them ({results.Count(r => r.Completed && r.Errors == 0)} clean; one output buffer is 4096 KB)");
        var all = new[] { a, b, flipFirst, flipLast, c }.Concat(shorts).ToList();
        check(all.All(s => s.Held == 0),
            $"every Release of the {all.Count} runs above returned 0: {all.Sum(s => s.Held)} objects left with references");
    }

    static string Smi()
    {
        try
        {
            using var nvidia = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=utilization.gpu --format=csv,noheader,nounits") { RedirectStandardOutput = true, CreateNoWindow = true })!;
            string reading = nvidia.StandardOutput.ReadToEnd().Trim();
            nvidia.WaitForExit();
            return reading;
        }
        catch (Exception e)
        {
            return "not available: " + e.Message;
        }
    }

    static long GpuMemory()
    {
        Native.PdhOpenQuery(null, IntPtr.Zero, out IntPtr query);
        try
        {
            Native.PdhAddEnglishCounter(query, @"\GPU Process Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr counter);
            Native.PdhCollectQueryData(query);
            uint size = 0;
            if (Native.PdhGetFormattedCounterArray(counter, 0x400, ref size, out _, IntPtr.Zero) != 0x800007D2) return 0;
            IntPtr items = Marshal.AllocHGlobal((int)size);
            try
            {
                Native.PdhGetFormattedCounterArray(counter, 0x400, ref size, out uint count, items);
                string mine = $"pid_{Environment.ProcessId}_";
                return Enumerable.Range(0, (int)count).Where(i => (Marshal.PtrToStringUni(Marshal.ReadIntPtr(items + i * 24)) ?? "").StartsWith(mine)).Sum(i => Marshal.ReadInt64(items + i * 24 + 16));
            }
            finally
            {
                Marshal.FreeHGlobal(items);
            }
        }
        finally
        {
            Native.PdhCloseQuery(query);
        }
    }
}
