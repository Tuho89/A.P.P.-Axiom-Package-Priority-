using AxiomPackagePriority;

static class LiveTests
{
    public static void Run(Action<bool, string> check)
    {
        int[] smt = [.. Enumerable.Repeat(2, 12)];
        var live = new Live(smt);
        check(Live.High == 0.8 && Live.Low == 0.6,
            "live rule: one core more at 80% busy, one core fewer when one core fewer would be at most 60% busy");

        int Run(int seconds, double busy)
        {
            int changes = 0;
            for (int i = 0; i < seconds; i++) changes += Math.Abs(live.Add(1, busy));
            return changes;
        }

        live.Start(3);
        int early = Run(4, 6);
        int grown = live.Add(1, 6);
        check(early == 0 && grown == 1 && live.Cores == 4 && live.Threads == 8,
            $"3 cores fully busy: no change for 4 s, one core more in the 5th second: {live.Cores} cores, {live.Threads} threads");
        check(Run(4, 8) == 0 && live.Cores == 4, "after a change the 5 s start again: 4 s at full load on 4 cores change nothing");

        live.Start(4);
        check(Run(120, 6) == 0 && live.Cores == 4, "6 busy threads on 4 cores (75%; 100% of 3 cores) for 2 minutes: no change either way");

        live.Start(4);
        int before = Run(29, 3.6);
        int shrunk = live.Add(1, 3.6);
        check(before == 0 && shrunk == -1 && live.Cores == 3, $"3.6 busy threads on 4 cores (exactly 60% of 3 cores) for 30 s: one core fewer in the 30th second: {live.Cores} cores");

        live.Start(4);
        check(Run(120, 3.7) == 0 && live.Cores == 4, "3.7 busy threads on 4 cores (62% of 3 cores) for 2 minutes: kept");

        live.Start(4);
        int idle = Run(25, 0);
        int burst = Run(5, 8);
        check(idle == 0 && burst == 1 && live.Cores == 5, $"25 idle seconds then 5 s at full load: the last 5 s decide, one core more: {live.Cores} cores");

        live.Start(5);
        check(Run(300, 4.5) == 1 && live.Cores == 4, $"4.5 busy threads on 5 cores: one core fewer (56% of 4 cores), then kept for 5 minutes without growing back: {live.Cores} cores");

        live.Start(2);
        check(Run(300, 3.2) == 1 && live.Cores == 3, $"3.2 busy threads on 2 cores (80%): one core more, then 53% on 3 cores, kept for 5 minutes without shrinking back: {live.Cores} cores");

        live.Start(5);
        check(Run(300, 0) == 2 && live.Cores == 3, $"idle for 5 minutes on 5 cores: one core fewer every 30 s down to 3 cores, never below: {live.Cores} cores");

        live.Start(12);
        check(Run(60, 24) == 0 && live.Cores == 12, "all 12 cores fully busy: never above all cores");

        live.Start(3);
        int ticks = 0, change = 0;
        while (change == 0 && ticks < 100)
        {
            change = live.Add(0.25, 6 * 0.25);
            ticks++;
        }
        check(change == 1 && ticks == 20, $"passes of 0.25 s: one core more after 20 passes = 5 s of full load ({ticks} passes)");

        live.Start(3);
        Run(3, 3);
        check(live.Cores == 3 && Math.Abs(live.Busy - 3) < 1e-9, $"shown load before 5 s are full: the average so far, {live.Busy} busy threads");

        var hybrid = new Live([2, 2, 2, 1, 1]);
        hybrid.Start(4);
        int keep = 0;
        for (int i = 0; i < 60; i++) keep += Math.Abs(hybrid.Add(1, 3.7));
        hybrid.Start(4);
        int drop = 0;
        for (int i = 0; i < 30; i++) drop += hybrid.Add(1, 3.5);
        check(keep == 0 && drop == -1 && hybrid.Cores == 3, $"cores of one thread (2 + 2 + 2 + 1 threads): one core fewer only if the remaining 6 threads would be at most 60% busy: 3.7 kept, 3.5 dropped to {hybrid.Cores} cores");

        live.Start(0);
        check(live.Add(1, 5) == 0 && live.Cores == 0 && live.Threads == 0, "idle (0 cores): nothing changes");
    }
}
