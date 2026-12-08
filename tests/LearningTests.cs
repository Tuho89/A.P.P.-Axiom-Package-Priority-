using System.Globalization;
using AxiomPackagePriority;

static class LearningTests
{
    public static void Run(Action<bool, string> check)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "learning_test.json");
        string missing = Path.Combine(AppContext.BaseDirectory, "learning_missing_test.json");
        File.Delete(path);
        File.Delete(path + ".tmp");
        File.Delete(missing);
        var second = TimeSpan.FromSeconds(1);

        check(Learning.Candidates == 4 && Learning.Cycles == 12 && Learning.CycleLength == TimeSpan.FromHours(1), "learning plan: 4 candidates, 12 cycles of 1 counted hour");

        var fresh = Learning.Load(missing);
        check(!File.Exists(missing) && !fresh.Dirty && !fresh.IsReturner("Tool.exe") && Text(fresh.State("Game.exe")) == "cycle 1, candidate 0, done False, scores [NaN, NaN, NaN, NaN]" &&
            fresh.Choose("Game.exe") == 0 && fresh.CycleScores("Game.exe").Length == 0 && fresh.Counted("Game.exe") == TimeSpan.Zero,
            "missing file: empty state, no file written; unknown game: " + Text(fresh.State("Game.exe")) + ", no cycle scores, counted " + fresh.Counted("Game.exe"));

        var full = Learning.Load(missing);
        int[] fps = [100, 160, 120, 110];
        var turns = new List<string>();
        for (int k = 0; k < Learning.Cycles; k++)
        {
            var s = full.State("Game.exe");
            int chosen = full.Choose("Game.exe");
            turns.Add($"{s.Cycle}:{s.Candidate}{(chosen == s.Candidate && !s.Done ? "" : "!")}");
            Play(full, "Game.exe", 3600, second, fps[chosen]);
        }
        check(string.Join(" ", turns) == "1:0 2:1 3:2 4:3 5:0 6:1 7:2 8:3 9:0 10:1 11:2 12:3",
            "12 cycles of one counted hour, cycle:candidate at each start, Choose agrees with State: " + string.Join(" ", turns));
        var won = full.State("Game.exe");
        check(Text(won) == "cycle 12, candidate 1, done True, scores [100, 160, 120, 110]" && full.Choose("Game.exe") == 1 && full.Counted("Game.exe") == Learning.CycleLength &&
            Join(full.CycleScores("Game.exe")) == "100, 160, 120, 110, 100, 160, 120, 110, 100, 160, 120, 110",
            $"full run, candidate 1 at 160 FPS and the others at 100-120: {Text(won)}, Choose {full.Choose("Game.exe")}, counted {full.Counted("Game.exe")}, cycle scores {Join(full.CycleScores("Game.exe"))}");
        full.Save(path);
        Play(full, "Game.exe", 7200, second, 1000);
        check(!full.Dirty && Text(full.State("Game.exe")) == Text(won) && full.CycleScores("Game.exe").Length == Learning.Cycles,
            "done game: 2 more hours at 1000 FPS change nothing and leave nothing to save");

        int[] plan = [0, 120, 170, 140, 400, 125, 90, 140, 160, 900, 165, 140];
        for (int k = 0; k < Learning.Cycles; k++)
        {
            for (int t = 0; t < 3600; t++)
            {
                int m = t / 60;
                full.Tick("Median.exe", second, k > 0 ? plan[k] : m == 29 ? 10000 : m <= 30 ? 100 : 200);
            }
            if (k == 0)
                check(Join(full.CycleScores("Median.exe")) == "150",
                    "cycle score is the median of its 60 minutes: 30 at 100 FPS, 1 at 10000, 29 at 200 give " + Join(full.CycleScores("Median.exe")) + " (their mean is 313.3)");
            if (k == 5)
                check(Text(full.State("Median.exe")) == "cycle 7, candidate 2, done False, scores [275, 122.5, 170, 140]",
                    "after 6 cycles candidates 0 and 1 have two cycle scores each, median of two = their mean: " + Text(full.State("Median.exe")));
        }
        check(Text(full.State("Median.exe")) == "cycle 12, candidate 2, done True, scores [160, 125, 165, 140]" && full.Choose("Median.exe") == 2 &&
            Join(full.CycleScores("Median.exe")) == "150, 120, 170, 140, 400, 125, 90, 140, 160, 900, 165, 140",
            "candidate score is the median of its 3 cycles (150/400/160, 120/125/900, 170/90/165, 140 x3), candidate 2 chosen, by mean it would be 1: " + Text(full.State("Median.exe")));

        int[] tie = [120, 150, 100, 150];
        for (int k = 0; k < Learning.Cycles; k++) Play(full, "Tie.exe", 3600, second, tie[full.Choose("Tie.exe")]);
        check(full.State("Tie.exe").Done && full.Choose("Tie.exe") == 1, "candidates 1 and 3 tie at 150 FPS: the lower index is chosen: " + Text(full.State("Tie.exe")));

        full.Save(path);
        long size = new FileInfo(path).Length;
        var reloaded = Learning.Load(path);
        string[] names = ["Game.exe", "Median.exe", "Tie.exe"];
        check(size < 4096 && names.All(n => Text(reloaded.State(n)) == Text(full.State(n)) && Join(reloaded.CycleScores(n)) == Join(full.CycleScores(n)) && reloaded.Counted(n) == Learning.CycleLength),
            $"file after a full run of 3 games: {size} bytes; loaded again, the 3 games are done with the same choices, cycle scores and counted time");

        var zero = Learning.Load(missing);
        Play(zero, "Zero.exe", 5000, second, 0);
        check(!zero.Dirty && zero.Counted("Zero.exe") == TimeSpan.Zero && Text(zero.State("Zero.exe")) == Text(fresh.State("Zero.exe")) && zero.CycleScores("Zero.exe").Length == 0,
            "5000 s with 0 frames: nothing counted, nothing to save");
        for (int i = 0; i < 3599; i++)
        {
            zero.Tick("Zero.exe", second, 100);
            zero.Tick("Zero.exe", second, 0);
        }
        check(zero.State("Zero.exe").Cycle == 1 && zero.Counted("Zero.exe") == TimeSpan.FromSeconds(3599),
            "3599 s at 100 FPS, each followed by 1 s with 0 frames: cycle 1 still open, counted " + zero.Counted("Zero.exe"));
        zero.Tick("Zero.exe", second, 100);
        check(zero.State("Zero.exe").Cycle == 2 && Join(zero.CycleScores("Zero.exe")) == "100" && zero.Counted("Zero.exe") == TimeSpan.Zero,
            $"the 3600th counted second closes cycle 1 at {Join(zero.CycleScores("Zero.exe"))} FPS, not lowered by the 0-frame seconds; cycle 2 starts at {zero.Counted("Zero.exe")}");

        var odd = Learning.Load(missing);
        var tick = TimeSpan.FromMilliseconds(700);
        Play(odd, "Odd.exe", 5142, tick, 70);
        check(odd.State("Odd.exe").Cycle == 1 && odd.Counted("Odd.exe") == TimeSpan.FromMilliseconds(5142 * 700),
            "5142 ticks of 0.7 s: counted " + odd.Counted("Odd.exe") + ", less than an hour, cycle 1 still open");
        odd.Tick("Odd.exe", tick, 70);
        check(odd.State("Odd.exe").Cycle == 2 && odd.CycleScores("Odd.exe") is [double score] && Math.Abs(score - 100) < 1e-9,
            "the tick that reaches the hour (3600.1 s) closes it; 70 frames per 0.7 s in minutes of 60.2 s score " + Join(odd.CycleScores("Odd.exe")) + " FPS");
        for (int j = 0; j < 5143; j++)
        {
            int q = j / 86;
            odd.Tick("Odd.exe", tick, q == 0 ? 140 : q % 2 == 1 ? 70 : 210);
        }
        check(odd.CycleScores("Odd.exe") is [_, double next] && Math.Abs(next - 200) < 1e-9,
            "cycle 2 starts with a fresh minute, the 48.3 s left open when cycle 1 closed are not carried over: its first minute (200 FPS, between 29 at 100 and 29 at 300) is the median: " + Join(odd.CycleScores("Odd.exe")));

        var mixed = Learning.Load(missing);
        for (int i = 0; i < 1800; i++)
        {
            mixed.Tick("Mixed.exe", TimeSpan.FromMilliseconds(500), 100);
            mixed.Tick("Mixed.exe", TimeSpan.FromMilliseconds(1500), 150);
        }
        check(Join(mixed.CycleScores("Mixed.exe")) == "125",
            "a minute's FPS is its frames over its counted time: 0.5 s at 200 FPS alternating with 1.5 s at 100 FPS scores " + Join(mixed.CycleScores("Mixed.exe")) + " (mean of the per-tick FPS: 150)");

        var saved = Learning.Load(missing);
        var reference = Learning.Load(missing);
        for (int t = 0; t < 1830; t++)
        {
            saved.Tick("Mid.exe", second, 100 + t / 60);
            reference.Tick("Mid.exe", second, 100 + t / 60);
        }
        saved.Save(path);
        var loaded = Learning.Load(path);
        check(!loaded.Dirty && Text(loaded.State("Mid.exe")) == Text(reference.State("Mid.exe")) && loaded.Counted("Mid.exe") == TimeSpan.FromSeconds(1830),
            "saved and loaded 30 min 30 s into cycle 1: " + Text(loaded.State("Mid.exe")) + ", counted " + loaded.Counted("Mid.exe"));
        for (int t = 1830; t < 3599; t++)
        {
            loaded.Tick("Mid.exe", second, 100 + t / 60);
            reference.Tick("Mid.exe", second, 100 + t / 60);
        }
        check(loaded.State("Mid.exe").Cycle == 1 && reference.State("Mid.exe").Cycle == 1 && loaded.Counted("Mid.exe") == reference.Counted("Mid.exe"),
            "one second before the hour: both still in cycle 1, counted " + loaded.Counted("Mid.exe") + " and " + reference.Counted("Mid.exe"));
        loaded.Tick("Mid.exe", second, 159);
        reference.Tick("Mid.exe", second, 159);
        check(Join(loaded.CycleScores("Mid.exe")) == "129.5" && Join(reference.CycleScores("Mid.exe")) == "129.5" && Text(loaded.State("Mid.exe")) == Text(reference.State("Mid.exe")),
            "the next second closes cycle 1 in both with the same score, " + Join(loaded.CycleScores("Mid.exe")) + " (minutes at 100-159 FPS, the minute cut by the save included)");

        var largest = Learning.Load(missing);
        for (int t = 0; t < 3599; t++) largest.Tick("Largest.exe", second, 140 + t % 7);
        largest.Save(path);
        long most = new FileInfo(path).Length;
        check(most < 4096 && largest.Counted("Largest.exe") == TimeSpan.FromSeconds(3599),
            $"largest state of one game, 59 closed minutes and 59 s into the 60th: {most} bytes, no per-second history");

        var keeper = Learning.Load(missing);
        keeper.AddReturner("Tool.exe");
        check(keeper.Dirty && keeper.IsReturner("tool.EXE") && !keeper.IsReturner("MSIAfterburner.exe"),
            "returner remembered and found in any case; another program is not one");
        keeper.Save(path);
        keeper.AddReturner("TOOL.EXE");
        check(!keeper.Dirty, "the same returner again in other case: not added twice, nothing to save");
        keeper.AddReturner("MSIAfterburner.exe");
        keeper.Save(path);
        var kept = Learning.Load(path);
        check(!kept.Dirty && kept.IsReturner("TOOL.exe") && kept.IsReturner("msiafterburner.EXE"),
            "returners persist across save and load, still found in any case");

        var closer = Learning.Load(missing);
        var counts = new List<string>();
        closer.AddUserClose("Viewer.exe");
        counts.Add($"{closer.UserCloses("viewer.EXE")} {closer.Dirty}");
        closer.Save(path);
        closer.AddUserClose("VIEWER.EXE");
        counts.Add($"{closer.UserCloses("Viewer.exe")} {closer.Dirty}");
        closer.Save(path);
        var closedBack = Learning.Load(path);
        counts.Add($"{closedBack.UserCloses("viewer.exe")} {closedBack.UserCloses("Other.exe")} {closedBack.Dirty}");
        bool forgot = closedBack.ForgetUserCloses("VIEWER.exe");
        counts.Add($"{forgot} {closedBack.UserCloses("Viewer.exe")} {closedBack.Dirty}");
        closedBack.Save(path);
        bool forgotAgain = closedBack.ForgetUserCloses("Viewer.exe");
        counts.Add($"{forgotAgain} {closedBack.Dirty} {Learning.Load(path).UserCloses("Viewer.exe")}");
        check(string.Join(" | ", counts) == "1 True | 2 True | 2 0 False | True 0 True | False False 0",
            "Close presses counted per program in any case, each one leaves the file to save, kept across save and load; forgetting removes the count, once: " + string.Join(" | ", counts));

        var cased = Learning.Load(missing);
        Play(cased, "Game.exe", 1800, second, 100);
        Play(cased, "GAME.EXE", 1800, second, 100);
        check(Text(cased.State("game.exe")) == "cycle 2, candidate 1, done False, scores [100, NaN, NaN, NaN]" && Join(cased.CycleScores("GaMe.ExE")) == "100",
            "game names in any case are one game: 30 min as Game.exe and 30 min as GAME.EXE close cycle 1");
        cased.Save(path);
        var recased = Learning.Load(path);
        Play(recased, "gAmE.eXe", 1800, second, 100);
        check(recased.Counted("GAME.exe") == TimeSpan.FromMinutes(30) && recased.State("Game.EXE").Cycle == 2,
            "after save and load, names still match in any case: counted " + recased.Counted("GAME.exe"));

        var dirty = Learning.Load(missing);
        var flags = new List<bool> { dirty.Dirty };
        dirty.Tick("Dirty.exe", second, 0);
        flags.Add(dirty.Dirty);
        dirty.Tick("Dirty.exe", second, 60);
        flags.Add(dirty.Dirty);
        dirty.Save(path);
        flags.Add(dirty.Dirty);
        flags.Add(Learning.Load(path).Dirty);
        dirty.AddReturner("Resetter.exe");
        flags.Add(dirty.Dirty);
        dirty.Save(path);
        dirty.AddReturner("RESETTER.EXE");
        flags.Add(dirty.Dirty);
        check(string.Join(" ", flags) == "False False True False False True False",
            "Dirty after load, 0-frame tick, counted tick, save, fresh load, new returner, known returner after a save: " + string.Join(" ", flags));

        check(!File.Exists(path + ".tmp"), "save leaves no temporary file");
        File.WriteAllText(path + ".tmp", "{\"Games\":{\"Dirty.exe\":{\"Sco");
        var survivor = Learning.Load(path);
        check(survivor.Counted("Dirty.exe") == second && survivor.IsReturner("resetter.exe"),
            "a half-written temporary file, as a crash during a save leaves it: the saved file is untouched and loads");
        survivor.AddReturner("Other.exe");
        survivor.Save(path);
        check(!File.Exists(path + ".tmp") && Learning.Load(path).IsReturner("other.exe") && Learning.Load(path).Counted("Dirty.exe") == second,
            "the next save replaces the temporary file and the saved file");

        full.Save(path);
        string good = File.ReadAllText(path);
        string[] corrupt = ["{ broken", "", "null", "[]", good[..(good.Length / 2)], "{\"Games\":null}", "{\"Returners\":null}", "{\"UserCloses\":null}", "{\"Games\":{\"Game.exe\":null}}", "{\"Games\":{\"Game.exe\":{\"Scores\":null}}}"];
        foreach (string text in corrupt)
        {
            File.WriteAllText(path, text);
            Exception? error = null;
            try
            {
                Learning.Load(path);
            }
            catch (Exception e)
            {
                error = e;
            }
            check(error is InvalidDataException && error.Message.StartsWith(path + " is corrupt: ") && File.ReadAllText(path) == text,
                $"corrupt file \"{(text.Length > 24 ? text[..24] + "..." : text)}\": {error?.GetType().Name} \"{error?.Message.Replace(path, "<file>")}\", file left as it was");
        }

        Ends(check, path, missing);
        Gpu(check, path, missing);

        File.Delete(path);
        File.Delete(path + ".tmp");
    }

    static void Ends(Action<bool, string> check, string path, string missing)
    {
        var second = TimeSpan.FromSeconds(1);
        var timed = Learning.Load(missing);
        Play(timed, "Ends Game", 3599, second, 100);
        var from = DateTime.Now;
        Play(timed, "Ends Game", 1, second, 100);
        var to = DateTime.Now;
        Play(timed, "Ends Game", 1800, second, 100);
        var first = timed.CycleEnds("Ends Game");
        check(first is [var end] && end >= from && end <= to && timed.CycleEnds("Other Game").Length == 0,
            $"the second that closes cycle 1 records its end time ({first.Length} end, {(first.Length == 1 && first[0] >= from && first[0] <= to ? "inside" : "outside")} the closing second's call); the open cycle has none, an unknown game none");
        Play(timed, "Ends Game", 1800, second, 100);
        for (int k = 2; k < Learning.Cycles; k++) Play(timed, "Ends Game", 3600, second, 100);
        var twelve = timed.CycleEnds("Ends Game");
        Play(timed, "Ends Game", 3600, second, 100);
        check(twelve.Length == Learning.Cycles && first.Length == 1 && twelve[0] == first[0] && twelve.All(e => e != default) && twelve.Zip(twelve.Skip(1)).All(p => p.First <= p.Second) && timed.CycleEnds("Ends Game").SequenceEqual(twelve),
            $"12 closed cycles: {twelve.Length} end times in order, the first unchanged; an hour more on the done game adds none ({timed.CycleEnds("Ends Game").Length})");
        timed.Save(path);
        var back = Learning.Load(path);
        check(back.CycleEnds("Ends Game").SequenceEqual(twelve), "the 12 end times survive save and load to the tick");

        File.WriteAllText(path, "{\"Games\":{\"Legacy Game\":{\"Scores\":[100,110,120]},\"Partial Game\":{\"Scores\":[100,110,120],\"Ends\":[\"2026-11-01T08:00:00\"]}}}");
        var legacy = Learning.Load(path);
        check(Stamps(legacy.CycleEnds("Legacy Game")) == "none, none, none" && Stamps(legacy.CycleEnds("Partial Game")) == "2026-11-01 08:00, none, none" && !legacy.Dirty,
            $"a learned.json from before the end times loads: 3 closed cycles without ends give {Stamps(legacy.CycleEnds("Legacy Game"))}; with one end {Stamps(legacy.CycleEnds("Partial Game"))}");
    }

    static string Stamps(DateTime[] ends) => string.Join(", ", ends.Select(e => e == default ? "none" : e.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));

    static void Gpu(Action<bool, string> check, string path, string missing)
    {
        var second = TimeSpan.FromSeconds(1);
        check(Learning.GpuCandidates == 3 && Learning.Candidates == 4 && Learning.Cycles == 12, "GPU plan: 3 GPU candidates in the same 12 cycles as the 4 CPU starts");

        var grid = Learning.Load(missing);
        int[] cpu = [100, 160, 120, 110], gpu = [0, 10, 20];
        var pairs = new List<string>();
        for (int k = 0; k < Learning.Cycles; k++)
        {
            pairs.Add($"{grid.State("Grid.exe").Candidate}/{grid.GpuState("Grid.exe").Candidate}");
            for (int t = 0; t < 3600; t++) grid.Tick("Grid.exe", second, cpu[grid.Choose("Grid.exe")] + gpu[grid.ChooseGpu("Grid.exe")], grid.ChooseGpu("Grid.exe"));
        }
        check(string.Join(" ", pairs) == "0/0 1/1 2/2 3/0 0/1 1/2 2/0 3/1 0/2 1/0 2/1 3/2" && pairs.Distinct().Count() == 12,
            "cycle k runs CPU start k % 4 and GPU candidate k % 3: the 12 cycles test 12 distinct start/candidate pairs once: " + string.Join(" ", pairs));
        check(Text(grid.State("Grid.exe")) == "cycle 12, candidate 1, done True, scores [110, 170, 130, 120]" && GpuText(grid.GpuState("Grid.exe")) == "cycle 12, candidate 2, done True, scores [115, 125, 135], missed 0" &&
            grid.Choose("Grid.exe") == 1 && grid.ChooseGpu("Grid.exe") == 2,
            $"FPS = CPU part (100, 160, 120, 110) + GPU part (0, 10, 20): each CPU start meets each GPU candidate once, CPU {Text(grid.State("Grid.exe"))}, GPU {GpuText(grid.GpuState("Grid.exe"))}");

        var ranked = Learning.Load(missing);
        int[] plan = [150, 120, 170, 140, 400, 125, 90, 140, 160, 900, 165, 140];
        for (int k = 0; k < Learning.Cycles; k++) Play(ranked, "Rank.exe", 3600, second, plan[k], ranked.ChooseGpu("Rank.exe"));
        check(Text(ranked.State("Rank.exe")) == "cycle 12, candidate 2, done True, scores [160, 125, 165, 140]" && GpuText(ranked.GpuState("Rank.exe")) == "cycle 12, candidate 1, done True, scores [145, 152.5, 150], missed 0",
            "GPU score is the median of its 4 cycles (150/140/90/900, 120/400/140/165, 170/125/160/140), candidate 1 kept; by mean it would be 0: " + GpuText(ranked.GpuState("Rank.exe")));

        var tie = Learning.Load(missing);
        int[] even = [10, 20, 20];
        for (int k = 0; k < Learning.Cycles; k++) Play(tie, "Tie.exe", 3600, second, 100 + even[tie.ChooseGpu("Tie.exe")], tie.ChooseGpu("Tie.exe"));
        check(GpuText(tie.GpuState("Tie.exe")) == "cycle 12, candidate 1, done True, scores [110, 120, 120], missed 0", "GPU candidates 1 and 2 tie: the lower index is kept: " + GpuText(tie.GpuState("Tie.exe")));

        var gate = Learning.Load(missing);
        gate.Tick("Gate.exe", second, 100, 1);
        check(!gate.Dirty && gate.Counted("Gate.exe") == TimeSpan.Zero && gate.CycleScores("Gate.exe").Length == 0 && GpuText(gate.GpuState("Gate.exe")) == "cycle 1, candidate 0, done False, scores [NaN, NaN, NaN], missed 0",
            "cycle 1 tests GPU candidate 0: a second with candidate 1 in effect is not counted and leaves nothing to save");
        Play(gate, "Gate.exe", 3600, second, 100, 0);
        Play(gate, "Gate.exe", 600, second, 100, 0);
        check(gate.State("Gate.exe").Cycle == 2 && gate.Counted("Gate.exe") == TimeSpan.Zero && gate.ChooseGpu("Gate.exe") == 1,
            "cycle 2 tests GPU candidate 1: 10 more minutes with candidate 0 in effect (an analysis session) are not counted, the CPU learning waits for the GPU: counted " + gate.Counted("Gate.exe"));
        Play(gate, "Gate.exe", 600, second, 100, 1);
        check(gate.Counted("Gate.exe") == TimeSpan.FromMinutes(10) && gate.GpuState("Gate.exe").Missed == 0, "the same 10 minutes with candidate 1 in effect count: " + gate.Counted("Gate.exe"));

        var off = Learning.Load(missing);
        for (int k = 0; k < Learning.Cycles; k++) Play(off, "Off.exe", 3600, second, 100 + 10 * off.Choose("Off.exe"));
        check(Text(off.State("Off.exe")) == "cycle 12, candidate 3, done True, scores [100, 110, 120, 130]" && GpuText(off.GpuState("Off.exe")) == "cycle 12, candidate 0, done False, scores [NaN, NaN, NaN], missed 12" && off.ChooseGpu("Off.exe") == 0,
            $"GPU learning off (no candidate given, as for the Afterburner owner): the CPU learns as before ({Text(off.State("Off.exe"))}); GPU not learned, {off.GpuState("Off.exe").Missed} cycles missed, candidate 0 (as found)");

        var mixed = Learning.Load(missing);
        Play(mixed, "Mixed.exe", 1800, second, 100, 0);
        Play(mixed, "Mixed.exe", 1, second, 100);
        int openMissed = mixed.GpuState("Mixed.exe").Missed;
        string openProgress = Progress(mixed, "Mixed.exe");
        Play(mixed, "Mixed.exe", 1799, second, 100, 0);
        check(openMissed == 1 && mixed.State("Mixed.exe").Cycle == 2 && GpuText(mixed.GpuState("Mixed.exe")) == "cycle 2, candidate 1, done False, scores [NaN, NaN, NaN], missed 1",
            "one second without the GPU candidate inside cycle 1 marks it missed, at once and after it closes: " + GpuText(mixed.GpuState("Mixed.exe")));
        mixed.Save(path);
        string mixedBack = GpuText(Learning.Load(path).GpuState("Mixed.exe"));
        gate.Save(path);
        string gateBack = GpuText(Learning.Load(path).GpuState("Gate.exe"));
        check(mixedBack == GpuText(mixed.GpuState("Mixed.exe")) && gateBack == GpuText(gate.GpuState("Gate.exe")) && gateBack == "cycle 2, candidate 1, done False, scores [100, NaN, NaN], missed 0",
            $"GPU marks survive save and load: a missed cycle stays missed ({mixedBack}), a tested cycle and the open one stay tested ({gateBack})");
        grid.Save(path);
        var reloaded = Learning.Load(path);
        check(GpuText(reloaded.GpuState("Grid.exe")) == GpuText(grid.GpuState("Grid.exe")) && reloaded.ChooseGpu("Grid.exe") == 2 && new FileInfo(path).Length < 4096,
            $"a full GPU run saved and loaded: {GpuText(reloaded.GpuState("Grid.exe"))}, {new FileInfo(path).Length} bytes");
        check(Progress(grid, "Grid.exe") == "1.0000/1.0000" && Progress(off, "Off.exe") == "1.0000/0.0000" && Progress(gate, "Gate.exe") == "0.0972/0.0972" && openProgress == "0.0417/0.0000" &&
            Progress(mixed, "Mixed.exe") == "0.0833/0.0000" && Progress(grid, "Unknown.exe") == "0.0000/0.0000",
            $"progress CPU/GPU of the 12 cycles: full GPU run {Progress(grid, "Grid.exe")}; GPU learning off {Progress(off, "Off.exe")}; cycle 1 and 10 minutes of cycle 2, all with their GPU candidate {Progress(gate, "Gate.exe")}; " +
            $"30 min 1 s into cycle 1, one second without its GPU candidate {openProgress}, after the cycle closes {Progress(mixed, "Mixed.exe")}; unknown game {Progress(grid, "Unknown.exe")}");

        File.WriteAllText(path, "{\"Games\":{\"Old.exe\":{\"Scores\":[100,110,120,130,140],\"Minutes\":[150,151],\"Counted\":\"00:02:00\",\"Minute\":\"00:00:00\",\"Frames\":0}},\"Returners\":[\"Keep.exe\"]}");
        var old = Learning.Load(path);
        check(Text(old.State("Old.exe")) == "cycle 6, candidate 1, done False, scores [120, 110, 120, 130]" && old.Counted("Old.exe") == TimeSpan.FromMinutes(2) && old.IsReturner("keep.exe") &&
            GpuText(old.GpuState("Old.exe")) == "cycle 6, candidate 2, done False, scores [NaN, NaN, NaN], missed 6",
            $"a learned.json from before the GPU grid loads: CPU {Text(old.State("Old.exe"))}, counted {old.Counted("Old.exe")}; its 5 cycles and the open one ran without GPU candidates: {GpuText(old.GpuState("Old.exe"))}");
        Play(old, "Old.exe", 3480, second, 150, 2);
        check(Join(old.CycleScores("Old.exe")) == "100, 110, 120, 130, 140, 150" && old.State("Old.exe").Candidate == 2 && old.GpuState("Old.exe").Missed == 6,
            "the old game keeps learning its CPU start: 58 more minutes close cycle 6 at " + old.CycleScores("Old.exe")[^1] + " FPS, still 6 GPU cycles missed");

        var reset = Learning.Load(missing);
        Play(reset, "A.exe", 3700, second, 100, 0);
        Play(reset, "B.exe", 100, second, 100);
        reset.AddReturner("R.exe");
        reset.Save(path);
        reset.Reset("a.EXE");
        bool dirtyAfter = reset.Dirty;
        reset.Save(path);
        var afterReset = Learning.Load(path);
        check(dirtyAfter && Text(afterReset.State("A.exe")) == "cycle 1, candidate 0, done False, scores [NaN, NaN, NaN, NaN]" && GpuText(afterReset.GpuState("A.exe")) == "cycle 1, candidate 0, done False, scores [NaN, NaN, NaN], missed 0" &&
            afterReset.Counted("A.exe") == TimeSpan.Zero && afterReset.CycleScores("A.exe").Length == 0 && afterReset.Counted("B.exe") == TimeSpan.FromSeconds(100) && afterReset.IsReturner("r.exe"),
            "Reset forgets one game's shared cycles (CPU and GPU), named in any case, and is saved; the other game and the returners stay");
        reset.Reset("Unknown.exe");
        check(!reset.Dirty, "Reset of an unknown game: nothing to save");

        File.WriteAllText(path, "{\"Games\":{\"Game.exe\":{\"Scores\":[100],\"Gpu\":[0,1]}}}");
        check(Learning.Load(path).GpuState("Game.exe").Missed == 0, "one closed cycle with two GPU marks (the second for the open cycle) loads");
        foreach (string text in new[] { "{\"Games\":{\"Game.exe\":{\"Gpu\":null}}}", "{\"Games\":{\"Game.exe\":{\"Scores\":[100],\"Gpu\":[0,1,2]}}}" })
        {
            File.WriteAllText(path, text);
            Exception? error = null;
            try
            {
                Learning.Load(path);
            }
            catch (Exception e)
            {
                error = e;
            }
            check(error is InvalidDataException && error.Message.StartsWith(path + " is corrupt: ") && File.ReadAllText(path) == text,
                $"corrupt GPU marks \"{text}\": {error?.GetType().Name} \"{error?.Message.Replace(path, "<file>")}\", file left as it was");
        }
    }

    static void Play(Learning learning, string game, int ticks, TimeSpan each, int frames, int? gpu)
    {
        for (int i = 0; i < ticks; i++) learning.Tick(game, each, frames, gpu);
    }

    static string Progress(Learning learning, string game)
    {
        var (cpu, gpu) = learning.Progress(game);
        return $"{cpu.ToString("0.0000", CultureInfo.InvariantCulture)}/{gpu.ToString("0.0000", CultureInfo.InvariantCulture)}";
    }

    static string GpuText((int Cycle, int Candidate, bool Done, double[] Scores, int Missed) s) => $"cycle {s.Cycle}, candidate {s.Candidate}, done {s.Done}, scores [{Join(s.Scores)}], missed {s.Missed}";

    static void Play(Learning learning, string game, int ticks, TimeSpan each, int frames)
    {
        for (int i = 0; i < ticks; i++) learning.Tick(game, each, frames);
    }

    static string Join(double[] values) => string.Join(", ", values.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    static string Text((int Cycle, int Candidate, bool Done, double[] Scores) s) => $"cycle {s.Cycle}, candidate {s.Candidate}, done {s.Done}, scores [{Join(s.Scores)}]";
}
