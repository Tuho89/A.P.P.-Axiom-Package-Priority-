using System.Globalization;
using AxiomPackagePriority;

static class GpuTunerTests
{
    const string Driver = "591.44";
    static readonly string Key = GpuStore.Key("Fake RTX", Driver);
    static readonly DateTime T0 = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Local);
    static readonly string[] Exes = [@"C:\Games\Game\Game.exe"];
    const string Reset = "Display 4101: display driver nvlddmkm stopped responding and recovered";

    sealed class FakeGpu : IGpuControl
    {
        public string Name = "Fake RTX";
        public double Power = 300, Limit = 450, Min = 150, Max = 600, Default = 450;
        public int Core, Memory, CoreMax = 1000, MemoryMax = 3000, Load = 99;
        public bool Readable = true;
        public string? PowerError, OffsetError, StorePath, FirstWriteStore;
        public readonly List<string> Writes = [];

        public GpuReading? Read() => Readable ? new(Name, 2700, 10501, 2805, 10501, Power, Limit, Min, Max, Default, 60, Load, 40, 0, 8000, 24564, 50, 0, Core, Memory, -1000, CoreMax, -1000, MemoryMax) : null;

        public string? SetPowerLimit(double watts)
        {
            Mark();
            Writes.Add("power " + N(watts));
            if (PowerError != null) return PowerError;
            Limit = watts;
            return null;
        }

        public string? SetClockOffsets(int coreMHz, int memoryMHz)
        {
            Mark();
            Writes.Add($"offsets {coreMHz} {memoryMHz}");
            if (OffsetError != null) return OffsetError;
            (Core, Memory) = (coreMHz, memoryMHz);
            return null;
        }

        public string? LockGraphicsClocks(int minMHz, int maxMHz)
        {
            Writes.Add("lock");
            return null;
        }

        public string? ResetGraphicsClocks()
        {
            Writes.Add("unlock");
            return null;
        }

        void Mark()
        {
            if (StorePath != null) FirstWriteStore ??= File.ReadAllText(StorePath);
        }
    }

    sealed class FakeCurve(FakeGpu gpu, bool shifted) : ICurveControl
    {
        public static readonly int[] Volts = [.. Enumerable.Range(0, 17).Select(i => 700000 + 25000 * i), 0];
        public static readonly int[] Base = [.. new[] { 1800, 1875, 1950, 2025, 2100, 2175, 2250, 2325, 2400, 2475, 2550, 2610, 2670, 2730, 2805, 2805, 2805, 0 }.Select(m => m * 1000)];
        public int[] Offsets = new int[Volts.Length];
        public readonly List<string> Writes = [];

        public IReadOnlyList<VfPoint>? ReadCurve() => [.. Volts.Select((v, i) => new VfPoint(v, Base[i] + (shifted && v > 0 ? Offsets[i] + gpu.Core * 1000 : 0), Offsets[i]))];

        public string? WriteOffsets(IReadOnlyList<int> offsetsKHz)
        {
            Writes.Add("curve " + string.Join(",", offsetsKHz.Select(o => o / 1000)));
            Offsets = [.. offsetsKHz];
            return null;
        }

        public string? ResetCurve()
        {
            Writes.Add("curve reset");
            Offsets = new int[Volts.Length];
            return null;
        }
    }

    sealed class FakeStress(FakeGpu gpu, Func<int, int, StressResult> outcome) : IStressTest
    {
        public readonly List<string> Runs = [];
        public Action<int, int>? During;

        public StressResult Run(TimeSpan duration, CancellationToken token)
        {
            Runs.Add($"{gpu.Core}/{gpu.Memory}@{N(gpu.Limit)}");
            During?.Invoke(gpu.Core, gpu.Memory);
            return token.IsCancellationRequested ? new(false, 0, 0, "cancelled") : outcome(gpu.Core, gpu.Memory);
        }
    }

    sealed class FakeCrashes : ICrashSource
    {
        public readonly List<CrashEvent> Events = [];

        public IReadOnlyList<CrashEvent> Since(DateTime time) => [.. Events.Where(e => e.Time.ToUniversalTime() >= time.ToUniversalTime())];
    }

    static readonly int[] Pattern = [.. FakeCurve.Volts.Select((v, i) => v > 0 && i % 3 == 0 ? 15000 : 0)];

    public static void Run(Action<bool, string> check)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "gpu_test.json");
        string learned = Path.Combine(AppContext.BaseDirectory, "gpu_learned_test.json");
        Clean(path, learned);
        Store(check, path);
        Candidates(check, path, learned);
        Sessions(check, path, learned);
        LiveRule(check);
        Creep(check, path, learned);
        Scan(check, path, learned);
        Crashes(check, path, learned);
        EventLog(check);
        Clean(path, learned);
    }

    static void Store(Action<bool, string> check, string path)
    {
        var empty = GpuStore.Load(path);
        check(!File.Exists(path) && empty.Method == TuneMethod.Unset && empty.Owner == GpuOwner.Unset && empty.Trim == null && empty.Pending == null && empty.Cards.Count == 0 && empty.Games.Count == 0,
            "missing gpu.json: tuning method and GPU owner not chosen, trim not asked (null), no cards, no games, no file written");

        var full = new GpuStore { Method = TuneMethod.NoScan, Owner = GpuOwner.App, AfterburnerAnswered = true, Trim = false, Pending = new(430, 45, 300, [15000, 0, -30000]) };
        var card = full.Card("Fake RTX", Driver);
        (card.Core, card.Memory, card.Undervolt) = (90, 800, new GpuPoint(1025000, 2805));
        card.FailedCore.Add(135);
        card.FailedMemory.Add(1000);
        card.Scan = new GpuScan { Memory = true, Core = 90, Passed = 400, Testing = 500, Found = new(430, 45, 300, null) };
        var game = full.Game("Wild Saga");
        (game.Mode, game.NeedW, game.CreepCard, game.CreepCore, game.CreepMemory, game.Notified) = (GpuMode.Live, 287.3, Key, 30, 100, 6);
        game.Profiles = [.. GpuTuner.Profiles(new FakeGpu { Limit = 430 }.Read()!, 287.3, 90, 800, true)];
        game.Clean.Add(new GpuLevels(600, 450, 45, 150));
        game.Crashes.Add(new GpuCrash(new DateTime(2026, 11, 20, 21, 30, 5, DateTimeKind.Local), EventLogCrashes.DriverReset, Reset, 2, true, new GpuLevels(600, 450, 60, 200)));
        full.Save(path);
        string saved = File.ReadAllText(path);
        var back = GpuStore.Load(path);
        back.Save(path);
        var saga = back.Games["WILD SAGA"];
        var scan = back.Cards[GpuStore.Key("FAKE RTX", Driver)].Scan!;
        check(File.ReadAllText(path) == saved && back.Method == TuneMethod.NoScan && back.Owner == GpuOwner.App && back.Trim == false && back.Pending!.CurveKHz!.SequenceEqual([15000, 0, -30000]) &&
            back.Cards[Key].Undervolt == new GpuPoint(1025000, 2805) && back.Cards[Key].FailedCore.SequenceEqual([135]) && scan is { Memory: true, Core: 90, Passed: 400, Testing: 500, Found.CurveKHz: null } &&
            saga.Mode == GpuMode.Live && saga.NeedW == 287.3 && saga.Profiles.SequenceEqual(game.Profiles) && saga.Crashes.SequenceEqual(game.Crashes) && saga.Clean.SequenceEqual(game.Clean) && saga.Notified == 6 && saga.CreepCard == Key &&
            saved.Contains("\"Method\":\"NoScan\"") && saved.Contains("\"Owner\":\"App\"") && saved.Contains("\"Mode\":\"Live\""),
            $"gpu.json keeps every field across save and load ({saved.Length} bytes, saved again byte for byte); game and card names in any case; enums written as names");
        check(back.AfterburnerAnswered && !empty.AfterburnerAnswered && saved.Contains("\"AfterburnerAnswered\":true") && !GpuStore.Load(path + ".missing").AfterburnerAnswered,
            "the Afterburner question: not answered in a new or older gpu.json, answered kept across save and load");
        check(GpuStore.Key("Fake RTX", "591.44") != GpuStore.Key("Fake RTX", "596.02") && full.Card("Fake RTX", "596.02").Core == null && full.Cards.Count == 2,
            "cards are keyed by name and driver version: a new driver starts without limits, so the scan is due again");

        check(!File.Exists(path + ".tmp"), "save leaves no temporary file");
        File.WriteAllText(path + ".tmp", saved[..(saved.Length / 2)]);
        check(GpuStore.Load(path).Games.ContainsKey("Wild Saga"), "a half-written temporary file, as a crash during a save leaves it: the saved file is untouched and loads");
        back.Save(path);
        check(!File.Exists(path + ".tmp") && File.ReadAllText(path) == saved, "the next save replaces the temporary file and the saved file");

        string crash = "{\"Time\":\"2026-11-20T21:30:05\",\"Kind\":\"k\",\"Detail\":\"d\",\"Candidate\":0,\"Raised\":false,\"Levels\":{\"PowerW\":1,\"DefaultW\":1,\"CoreMHz\":0,\"MemoryMHz\":0}}";
        File.WriteAllText(path, "{\"Games\":{\"x\":{\"Crashes\":[" + crash + "]}}}");
        check(GpuStore.Load(path).Games["x"].Crashes.Count == 1, "a hand-written crash record loads; each corrupt case below differs from it or from a saved file in one place");
        string[] corrupt = ["{ broken", "", "null", "[]", saved[..(saved.Length / 2)], "{\"Cards\":null}", "{\"Games\":null}", "{\"Games\":{\"x\":null}}", "{\"Cards\":{\"x\":null}}", "{\"Method\":\"Bogus\"}", "{\"Method\":1}",
            "{\"Games\":{\"x\":{\"Crashes\":[null]}}}", "{\"Games\":{\"x\":{\"Crashes\":[" + crash.Replace("\"k\"", "null") + "]}}}", "{\"Games\":{\"x\":{\"Crashes\":[" + crash.Replace(",\"Raised\":false", "") + "]}}}",
            "{\"Games\":{\"x\":{\"Crashes\":[" + crash.Replace("{\"PowerW\":1,\"DefaultW\":1,\"CoreMHz\":0,\"MemoryMHz\":0}", "null") + "]}}}", "{\"Games\":{\"x\":{\"Profiles\":[{\"PowerW\":1,\"FloorW\":1}]}}}",
            "{\"Pending\":{\"PowerW\":1,\"CoreMHz\":0,\"MemoryMHz\":0}}", "{\"Games\":{\"x\":{\"Clean\":null}}}"];
        foreach (string text in corrupt)
        {
            File.WriteAllText(path, text);
            Exception? error = null;
            try
            {
                GpuStore.Load(path);
            }
            catch (Exception e)
            {
                error = e;
            }
            check(error is InvalidDataException && error.Message.StartsWith(path + " is corrupt: ") && File.ReadAllText(path) == text,
                $"corrupt gpu.json \"{(text.Length > 40 ? text[..40] + "..." : text)}\": {error?.GetType().Name} \"{error?.Message.Replace(path, "<file>")}\", file left as it was");
        }
        File.Delete(path);
    }

    static void Candidates(Action<bool, string> check, string path, string learned)
    {
        var found = new FakeGpu { Limit = 430 }.Read()!;
        string text = Text(GpuTuner.Profiles(found, 287.3, 105, 800, true));
        check(text == "0: 430 W, floor 430 W, core -, memory -, undervolt - | 1: 288 W, floor 288 W, core 0, memory -, undervolt 105 | 2: 600 W, floor 430 W, core 105, memory 800, undervolt -",
            "candidates at a found limit of 430 W (card 150-600 W), a need of 287.3 W and safe offsets +105/+800 MHz: " + text);
        check(GpuTuner.Profiles(found, 1000, 0, 0, true)[1].PowerW == 430 && GpuTuner.Profiles(found, 90, 0, 0, true)[1].PowerW == 150 && GpuTuner.Profiles(found, null, 0, 0, true)[1].PowerW == 430 &&
            Text(GpuTuner.Profiles(found, 287.3, 105, 800, false)).Contains("1: 288 W, floor 288 W, core -, memory -, undervolt -") && GpuTuner.Profiles(found, 287.3, 0, 0, true)[1].UndervoltMHz == null,
            "efficient limit: the need rounded up, never above the limit found (1000 W -> 430 W) nor below the card's minimum (90 W -> 150 W), the limit found while the need is unknown; no undervolt without curve control or without a safe core offset");
        check(GpuTuner.Step(found) == 23 && GpuTuner.Step(new FakeGpu { Default = 200 }.Read()!) == 10 && GpuTuner.Step(new FakeGpu { Default = 8 }.Read()!) == 1 && GpuTuner.PowerStep == 0.05,
            "live power step: 5% of the default limit, rounded half away from zero, at least 1 W: 450 W -> 23 W, 200 W -> 10 W, 8 W -> 1 W");

        var baseCurve = new FakeCurve(new FakeGpu(), false).ReadCurve()!;
        var wide = GpuTuner.Undervolt(baseCurve, 150);
        var narrow = GpuTuner.Undervolt(baseCurve, 105);
        check(wide is { } w && Mhz(w.Offsets) == "135,135,135,135,135,135,135,135,135,135,135,135,135,75,0,0,0,0" && w.Point == new GpuPoint(1000000, 2805) && w.Offsets.Max() <= 150000 &&
            narrow is { } n && Mhz(n.Offsets) == "75,75,75,75,75,75,75,75,75,75,75,75,75,75,0,0,0,0" && n.Point == new GpuPoint(1025000, 2805),
            $"undervolt on a curve rising to 2805 MHz at 1050 mV: a budget of +150 MHz reaches 2805 MHz from 1000 mV (+135 below, flat above), +105 MHz from 1025 mV (+75); offsets {(wide is { } ww ? Mhz(ww.Offsets) : "none")}; the unused last point stays 0");
        check(GpuTuner.Undervolt(baseCurve, 60) == null && GpuTuner.Undervolt(baseCurve, 0) == null && GpuTuner.Undervolt([], 150) == null && GpuTuner.Undervolt(baseCurve, 75) is { Point.MicroVolts: 1025000 },
            "no undervolt when the budget cannot reach the top frequency from a lower point (+60 MHz < the 75 MHz gap below 1050 mV), with no budget, or with no curve; +75 MHz just reaches it from 1025 mV");

        File.Delete(path);
        var store = new GpuStore { Method = TuneMethod.Scan, Owner = GpuOwner.App };
        var gpu = new FakeGpu { Limit = 430 };
        var needs = new List<string>();
        void Session(int closed, GpuMode mode, TimeSpan length, double maxPowerW)
        {
            store.Game("Need").Mode = mode;
            var tuner = new GpuTuner(store, path, Plan(learned, "Need", closed), gpu, null, Driver);
            tuner.Start("Need", ["Need.exe"], T0);
            tuner.End(T0 + length, Stats(maxPowerW));
            needs.Add(N(store.Game("Need").NeedW));
        }
        Session(0, GpuMode.Analysis, TimeSpan.FromMinutes(30), 287.3);
        Session(0, GpuMode.Analysis, TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1), 400);
        Session(0, GpuMode.Analysis, TimeSpan.FromMinutes(40), double.NaN);
        Session(0, GpuMode.Analysis, TimeSpan.FromMinutes(40), double.PositiveInfinity);
        Session(2, GpuMode.ReportPerRun, TimeSpan.FromMinutes(40), 590);
        Session(0, GpuMode.ReportPerRun, TimeSpan.FromMinutes(60), 300);
        Session(0, GpuMode.Analysis, TimeSpan.FromMinutes(60), 250);
        check(string.Join(", ", needs) == "287.3, 287.3, 287.3, 287.3, 287.3, 300, 300",
            "the game's need is the highest power drawn in as-found sessions of at least 30 minutes (analysis 30 min 287.3 W; 29:59 at 400 W, NaN, infinity and a performance session at 590 W ignored; as found 300 W raises it, 250 W does not lower it): " + string.Join(", ", needs));

        var offsets = new List<string>();
        foreach (var method in new[] { TuneMethod.Scan, TuneMethod.NoScan, TuneMethod.Unset })
        {
            var methodStore = new GpuStore { Method = method, Owner = GpuOwner.App };
            var methodCard = methodStore.Card("Fake RTX", Driver);
            (methodCard.Core, methodCard.Memory) = (105, 800);
            var methodGame = methodStore.Game("Safe");
            (methodGame.CreepCard, methodGame.CreepCore, methodGame.CreepMemory) = (Key, 30, 100);
            var methodTuner = new GpuTuner(methodStore, path, Plan(learned, "Safe", 0), new FakeGpu { Limit = 430 }, null, Driver);
            methodTuner.Start("Safe", ["Safe.exe"], T0);
            offsets.Add($"{method} {methodGame.Profiles[2].CoreMHz}/{methodGame.Profiles[2].MemoryMHz}");
            methodTuner.End(T0.AddMinutes(1), null);
        }
        var cappedStore = new GpuStore { Method = TuneMethod.Scan, Owner = GpuOwner.App };
        (cappedStore.Card("Fake RTX", Driver).Core, cappedStore.Card("Fake RTX", Driver).Memory) = (105, 800);
        new GpuTuner(cappedStore, path, Plan(learned, "Safe", 0), new FakeGpu { Limit = 430, CoreMax = 60, MemoryMax = 500 }, null, Driver).Start("Safe", ["Safe.exe"], T0);
        offsets.Add($"capped {cappedStore.Game("Safe").Profiles[2].CoreMHz}/{cappedStore.Game("Safe").Profiles[2].MemoryMHz}");
        var newDriver = new GpuStore { Method = TuneMethod.NoScan, Owner = GpuOwner.App };
        (newDriver.Game("Safe").CreepCard, newDriver.Game("Safe").CreepCore, newDriver.Game("Safe").CreepMemory) = (Key, 30, 100);
        new GpuTuner(newDriver, path, Plan(learned, "Safe", 0), new FakeGpu { Limit = 430 }, null, "596.02").Start("Safe", ["Safe.exe"], T0);
        offsets.Add($"new driver {newDriver.Game("Safe").Profiles[2].CoreMHz}/{newDriver.Game("Safe").Profiles[2].MemoryMHz} {newDriver.Game("Safe").CreepCard}");
        check(string.Join(", ", offsets) == "Scan 105/800, NoScan 30/100, Unset 0/0, capped 60/500, new driver 0/0 Fake RTX | driver 596.02",
            "performance offsets: the card's scan limits (Scan), the game's creep (no scan), none before the method is chosen; cut to the card's range; the creep restarts at 0 on a new driver: " + string.Join(", ", offsets));
        File.Delete(path);
    }

    static void Sessions(Action<bool, string> check, string path, string learned)
    {
        foreach (var (owner, mode, effect) in new (GpuOwner, GpuMode, int?)[] { (GpuOwner.Afterburner, GpuMode.Analysis, null), (GpuOwner.Afterburner, GpuMode.ReportPerRun, null), (GpuOwner.Afterburner, GpuMode.Live, null), (GpuOwner.App, GpuMode.Analysis, 0), (GpuOwner.Unset, GpuMode.ReportPerRun, 0), (GpuOwner.Unset, GpuMode.Live, 0) })
        {
            var (tuner, _, gpu, curve, _) = Setup(path, learned, TuneMethod.Scan, owner, mode, 2);
            string before = Card(gpu, curve);
            var events = tuner.Start("Game", Exes, T0);
            int? during = tuner.InEffect;
            for (int i = 1; i <= 120; i++) events.AddRange(tuner.Second(1, Reading(99, true, 430, 430), T0.AddSeconds(i)));
            events.AddRange(tuner.End(T0.AddMinutes(40), Stats(287)));
            events.AddRange(tuner.CheckCrashes(new FakeCrashes(), T0.AddMinutes(42)));
            events.AddRange(tuner.Recover());
            check(gpu.Writes.Count + curve.Writes.Count == 0 && Card(gpu, curve) == before && during == effect && GpuStore.Load(path).Pending == null,
                $"owner {owner}, mode {mode}: 40 minutes with 2 minutes GPU-bound and power-capped write nothing ({gpu.Writes.Count + curve.Writes.Count} writes); candidate in effect for the learning: {(during?.ToString() ?? "none")}; events: {string.Join(" | ", events)}");
        }

        string[] expected = ["430 W, core 45, memory 300, curve 15,0,0,15,0,0,15,0,0,15,0,0,15,0,0,15,0,0", "288 W, core 0, memory 300, curve 75,75,75,75,75,75,75,75,75,75,75,75,75,75,0,0,0,0", "600 W, core 105, memory 800, curve 0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0"];
        for (int candidate = 0; candidate < 3; candidate++)
            foreach (bool shifted in new[] { false, true })
            {
                var (tuner, _, gpu, curve, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, candidate, shifted);
                gpu.StorePath = path;
                string before = Card(gpu, curve);
                var started = tuner.Start("Game", Exes, T0);
                string during = Card(gpu, curve);
                int? effect = tuner.InEffect;
                string writes = string.Join(", ", gpu.Writes.Concat(curve.Writes));
                bool pending = GpuStore.Load(path).Pending is { PowerW: 430, CoreMHz: 45, MemoryMHz: 300 } p && p.CurveKHz!.SequenceEqual(Pattern);
                bool first = candidate == 0 ? writes.Length == 0 : gpu.FirstWriteStore!.Contains("\"Pending\":{\"PowerW\":430,\"CoreMHz\":45,\"MemoryMHz\":300,\"CurveKHz\":[15000,");
                var ended = tuner.End(T0.AddMinutes(40), null);
                check(during == expected[candidate] && effect == candidate && pending && first && Card(gpu, curve) == before && GpuStore.Load(path).Pending == null &&
                    ended.SequenceEqual(["GPU settings restored: power limit 430 W, core +45 MHz, memory +300 MHz, curve offsets 0 to +15 MHz"]),
                    $"report per run, cycle candidate {candidate} ({GpuTuner.Names[candidate]}), curve read {(shifted ? "with" : "without")} its offsets: during {during}; writes [{writes}]; found settings saved before the first write: {pending && first}; after the end {Card(gpu, curve)}, exactly as found; events: {string.Join(" | ", started.Concat(ended))}");
                if (candidate == 1)
                    check(started.SequenceEqual(["GPU candidate 1 (efficient): power limit 288 W, core 0 MHz, memory +300 MHz, curve offsets 0 to +75 MHz, undervolt 2805 MHz from 1025 mV"]), "session event of the efficient candidate: " + string.Join(" | ", started));
            }

        var (crashTuner, _, cg, cc, cl) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        string asFound = Card(cg, cc);
        crashTuner.Start("Game", Exes, T0);
        string applied = Card(cg, cc);
        var recovered = new GpuTuner(GpuStore.Load(path), path, cl, cg, cc, Driver).Recover();
        check(applied != asFound && Card(cg, cc) == asFound && GpuStore.Load(path).Pending == null &&
            recovered.SequenceEqual(["GPU settings of an unfinished session restored: power limit 430 W, core +45 MHz, memory +300 MHz, curve offsets 0 to +15 MHz"]),
            $"A.P.P. ended during a session without End: Recover at the next start writes the found settings back from gpu.json: {Card(cg, cc)}; {string.Join(" | ", recovered)}");

        var (failTuner, _, fg, fc, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        string failFound = Card(fg, fc);
        fg.PowerError = "Insufficient Permissions";
        var failStart = failTuner.Start("Game", Exes, T0);
        int? failEffect = failTuner.InEffect;
        string failDuring = Card(fg, fc);
        failTuner.End(T0.AddMinutes(40), null);
        check(failEffect == null && failDuring == failFound && GpuStore.Load(path).Pending == null &&
            failStart.SequenceEqual(["GPU candidate 2 (performance) not applied, settings as found written back: power limit 600 W: Insufficient Permissions"]),
            $"a refused write at the start: the other settings go back to as found at once ({failDuring}), the learning gets no candidate; {string.Join(" | ", failStart)}");

        var (stuckTuner, _, sg, sc, sl) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        string stuckFound = Card(sg, sc);
        stuckTuner.Start("Game", Exes, T0);
        sg.OffsetError = "NVML_ERROR_UNKNOWN";
        var stuck = stuckTuner.End(T0.AddMinutes(40), null);
        bool kept = GpuStore.Load(path).Pending != null;
        string stuckAfter = Card(sg, sc);
        sg.OffsetError = null;
        var retried = new GpuTuner(GpuStore.Load(path), path, sl, sg, sc, Driver).Recover();
        check(stuck.SequenceEqual(["GPU settings not restored: offsets core 45 MHz, memory 300 MHz: NVML_ERROR_UNKNOWN"]) && kept && stuckAfter == "430 W, core 105, memory 800, curve 15,0,0,15,0,0,15,0,0,15,0,0,15,0,0,15,0,0" && Card(sg, sc) == stuckFound && GpuStore.Load(path).Pending == null,
            $"a refused write at the end is reported ({string.Join(" | ", stuck)}), the found settings stay in gpu.json and the next Recover writes them: {Card(sg, sc)}");

        var (blockedTuner, blockedStore, bg, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        blockedStore.Pending = new GpuSettings(430, 45, 300, [.. Pattern]);
        (bg.Limit, bg.Core, bg.Memory, bg.PowerError) = (600, 105, 800, "denied");
        var blocked = blockedTuner.Start("Game", Exes, T0);
        check(blockedTuner.InEffect == null && bg.Limit == 600 && blocked.Count == 2 && blocked[0].StartsWith("GPU settings of an unfinished session not restored: power limit 430 W: denied") && blocked[1] == "GPU not changed: the settings of an earlier session are not restored",
            "an earlier session's settings that cannot be written back block every change in the next session: " + string.Join(" | ", blocked));

        var (abTuner, abStore, abg, abc, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.Afterburner, GpuMode.ReportPerRun, 2);
        abStore.Pending = new GpuSettings(400, 0, 0, null);
        (abg.Limit, abg.Core, abg.Memory) = (600, 105, 800);
        var abStart = abTuner.Start("Game", Exes, T0);
        abTuner.End(T0.AddMinutes(40), null);
        check(abg.Writes.Count + abc.Writes.Count == 0 && abg.Limit == 600 && GpuStore.Load(path).Pending == null && abStart.Count == 2 &&
            abStart[0] == "GPU owner Afterburner: no GPU write, the settings of an unfinished session stay as they are; found before it: power limit 400 W, core 0 MHz, memory 0 MHz",
            "owner Afterburner with settings left by an unfinished A.P.P. session: not even those are written back; the record is dropped and reported: " + string.Join(" | ", abStart));

        var (fixedTuner, _, xg, xc, xl) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 0);
        string fixedFound = Card(xg, xc);
        fixedTuner.Start("Game", Exes, T0);
        for (int t = 0; t < 3600; t++) xl.Tick("Game", TimeSpan.FromSeconds(1), 60, fixedTuner.InEffect);
        var moved = fixedTuner.Switch(xl.ChooseGpu("Game"), T0.AddHours(1));
        string movedTo = Card(xg, xc);
        for (int t = 0; t < 600; t++) xl.Tick("Game", TimeSpan.FromSeconds(1), 60, fixedTuner.InEffect);
        var unmoved = fixedTuner.Switch(xl.ChooseGpu("Game"), T0.AddMinutes(70));
        var (movedEffect, movedCandidate) = (fixedTuner.InEffect, fixedTuner.Candidate);
        var movedEnd = fixedTuner.End(T0.AddMinutes(70), null);
        check(xl.CycleScores("Game").Length == 1 && moved.SequenceEqual(["GPU candidate 1 (efficient): power limit 288 W, core 0 MHz, memory +300 MHz, curve offsets 0 to +75 MHz, undervolt 2805 MHz from 1025 mV"]) && movedTo == expected[1] &&
            movedEffect == 1 && movedCandidate == 1 && xl.Counted("Game") == TimeSpan.FromMinutes(10) && unmoved.Count == 0 && Card(xg, xc) == fixedFound &&
            movedEnd.SequenceEqual(["GPU settings restored: power limit 430 W, core +45 MHz, memory +300 MHz, curve offsets 0 to +15 MHz"]),
            $"a session whose learning cycle closes moves to the next cycle's candidate at once: {string.Join(" | ", moved)}; during {movedTo}; the next 10 minutes count for cycle 2 ({xl.Counted("Game")}); the same candidate again changes nothing; as found after the end");

        foreach (var (owner, mode) in new[] { (GpuOwner.App, GpuMode.Analysis), (GpuOwner.Afterburner, GpuMode.ReportPerRun) })
        {
            var (quietTuner, _, qg, qc, _) = Setup(path, learned, TuneMethod.Scan, owner, mode, 0);
            quietTuner.Start("Game", Exes, T0);
            var none = quietTuner.Switch(1, T0.AddHours(1));
            check(none.Count == 0 && qg.Writes.Count + qc.Writes.Count == 0 && quietTuner.InEffect == (owner == GpuOwner.App ? (int?)0 : null),
                $"owner {owner}, mode {mode}: a closing cycle changes nothing on the GPU ({qg.Writes.Count + qc.Writes.Count} writes), candidate in effect {quietTuner.InEffect?.ToString() ?? "none"}");
            quietTuner.End(T0.AddHours(1), null);
        }

        var (refusedTuner, _, rg, rc, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 0);
        string refusedFound = Card(rg, rc);
        refusedTuner.Start("Game", Exes, T0);
        rg.PowerError = "denied";
        var refusedSwitch = refusedTuner.Switch(2, T0.AddHours(1));
        string refusedAfter = Card(rg, rc);
        var (refusedEffect, refusedCandidate) = (refusedTuner.InEffect, refusedTuner.Candidate);
        var refusedAgain = refusedTuner.Switch(1, T0.AddHours(2));
        rg.PowerError = null;
        refusedTuner.End(T0.AddHours(2), null);
        check(refusedSwitch.SequenceEqual(["GPU candidate 2 (performance) not applied, settings as found written back: power limit 600 W: denied"]) && refusedAfter == refusedFound && refusedEffect == null && refusedCandidate == 0 && refusedAgain.Count == 0 && GpuStore.Load(path).Pending == null,
            $"a refused write when a cycle closes: the other settings go back to as found at once ({refusedAfter}), the learning gets no candidate, no later move in that session: {string.Join(" | ", refusedSwitch)}");

        var (crossTuner, crossStore, crossGpu, crossCurve, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        string crossFound = Card(crossGpu, crossCurve);
        var crossSource = new FakeCrashes();
        crossTuner.Start("Game", Exes, T0);
        var crossSwitch = crossTuner.Switch(0, T0.AddHours(1));
        string crossAfter = Card(crossGpu, crossCurve);
        crossSource.Events.AddRange([new(T0.AddMinutes(30), EventLogCrashes.DriverReset, "", Reset), new(T0.AddMinutes(70), EventLogCrashes.DriverReset, "", Reset)]);
        crossTuner.End(T0.AddMinutes(80), Stats(320));
        crossTuner.CheckCrashes(crossSource, T0.AddMinutes(85));
        var crossRecords = crossStore.Game("Game").Crashes;
        check(crossSwitch.SequenceEqual(["GPU candidate 0 (as found): power limit 430 W, core +45 MHz, memory +300 MHz, curve offsets 0 to +15 MHz"]) && crossAfter == crossFound && crossRecords.Count == 2 &&
            crossRecords[0] is { Candidate: 2, Raised: true } && crossRecords[0].Levels == new GpuLevels(600, 450, 105, 800) && crossRecords[1] is { Candidate: 0, Raised: false } && crossRecords[1].Levels == new GpuLevels(430, 450, 60, 300) &&
            crossStore.Game("Game").NeedW == 287.3,
            $"a session that moved from candidate 2 to 0 when its cycle closed: a crash before the move counts for candidate 2 at its raised levels, one after it for candidate 0 at the settings found; its power draw (320 W) does not count as the as-found need ({N(crossStore.Game("Game").NeedW)} W)");

        var (liveTuner, _, lg, lc, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.Live, 0);
        string liveFound = Card(lg, lc);
        liveTuner.Start("Game", Exes, T0);
        var raised = new List<string>();
        for (int i = 1; i <= 5; i++) raised.AddRange(liveTuner.Second(1, Reading(99, true, 430, 430), T0.AddSeconds(i)));
        double up = lg.Limit;
        var lowered = new List<string>();
        for (int i = 6; i <= 35; i++) lowered.AddRange(liveTuner.Second(1, Reading(70, false, 300, 453), T0.AddSeconds(i)));
        double down = lg.Limit;
        lg.PowerError = "denied";
        var refused = new List<string>();
        for (int i = 36; i <= 40; i++) refused.AddRange(liveTuner.Second(1, Reading(99, true, 430, 430), T0.AddSeconds(i)));
        lg.PowerError = null;
        double ruleAfter = liveTuner.Live.LimitW;
        liveTuner.End(T0.AddMinutes(40), null);
        check(raised.SequenceEqual(["GPU power limit 430 -> 453 W: GPU-bound and power-capped for 5 s"]) && up == 453 && lowered.SequenceEqual(["GPU power limit 453 -> 430 W: GPU under 90% load for 30 s, at most 300 W drawn"]) && down == 430 &&
            refused.SequenceEqual(["GPU power limit not changed: power limit 453 W: denied"]) && ruleAfter == 430 && Card(lg, lc) == liveFound,
            $"live mode through the tuner: {string.Join(" | ", raised.Concat(lowered).Concat(refused))}; the rule follows the card when a write is refused ({N(ruleAfter)} W); as found after the end");

        var (switchTuner, _, swg, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.Live, 0);
        switchTuner.Start("Game", Exes, T0);
        for (int i = 1; i <= 3; i++) switchTuner.Second(1, Reading(99, true, 430, 430), T0.AddSeconds(i));
        switchTuner.End(T0.AddMinutes(30), null);
        switchTuner.SetMode("Game", GpuMode.ReportPerRun);
        switchTuner.Start("Game", Exes, T0.AddHours(1));
        int writesBefore = swg.Writes.Count;
        var quiet = new List<string>();
        for (int i = 1; i <= 120; i++) quiet.AddRange(switchTuner.Second(1, Reading(99, true, 430, 430), T0.AddHours(1).AddSeconds(i)));
        switchTuner.End(T0.AddHours(1).AddMinutes(30), null);
        check(quiet.Count == 0 && swg.Writes.Count == writesBefore && swg.Limit == 430,
            $"report per run after a live session of the same game: 2 minutes GPU-bound and power-capped change nothing ({swg.Writes.Count - writesBefore} writes), the live rule runs only in live mode");

        var starts = new List<string>();
        for (int candidate = 0; candidate < 3; candidate++)
        {
            var (startTuner, _, _, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.Live, candidate);
            startTuner.Start("Game", Exes, T0);
            starts.Add($"{candidate}: {N(startTuner.Live.LimitW)} W, floor {N(startTuner.Live.FloorW)} W, max {N(startTuner.Live.MaxW)} W, step {N(startTuner.Live.StepW)} W");
            startTuner.End(T0.AddMinutes(1), null);
        }
        check(string.Join(" | ", starts) == "0: 430 W, floor 430 W, max 600 W, step 23 W | 1: 288 W, floor 288 W, max 600 W, step 23 W | 2: 600 W, floor 430 W, max 600 W, step 23 W",
            "live mode starts at the cycle's candidate: its power limit, its floor (as found for 0 and 2, the need for 1) and the card's maximum: " + string.Join(" | ", starts));

        var (modeTuner, _, _, _, modeLearning) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.Analysis, 2);
        modeTuner.SetMode("Game", GpuMode.Live);
        bool modeSaved = GpuStore.Load(path).Games["Game"].Mode == GpuMode.Live;
        modeTuner.Reset("GAME");
        var afterReset = GpuStore.Load(path);
        check(modeSaved && !afterReset.Games.ContainsKey("Game") && afterReset.Cards[Key].Core == 105 && modeLearning.State("Game").Cycle == 1 && modeLearning.CycleScores("Game").Length == 0 && modeLearning.Dirty,
            "SetMode saves the report window's choice; Reset forgets the game's GPU record (mode, profiles, creep, crashes) and its learning cycles, keeps the card's limits");
        File.Delete(path);
    }

    static void LiveRule(Action<bool, string> check)
    {
        var rule = new GpuLive();
        check(rule.GrowSeconds == 5 && rule.ShrinkSeconds == 30 && GpuLive.Bound == 90 && GpuLive.Low == 0.85,
            "GPU live rule: one power step up after 5 s GPU-bound (load 90% or more) and power-capped; one step down after 30 s under 90% load with every second at most 85% of the lower limit");

        int Run(int seconds, int load, bool capped, double power)
        {
            int changes = 0;
            for (int i = 0; i < seconds; i++) changes += Math.Abs(rule.Add(1, Reading(load, capped, power)));
            return changes;
        }

        rule.Start(450, 450, 600, 23);
        int early = Run(4, 99, true, 450);
        int grown = rule.Add(1, Reading(99, true, 450));
        check(early == 0 && grown == 1 && rule.LimitW == 473 && rule.Reason == "GPU-bound and power-capped for 5 s", $"GPU-bound and power-capped: nothing for 4 s, one step up in the 5th second: {N(rule.LimitW)} W");
        check(Run(4, 99, true, 473) == 0 && rule.LimitW == 473, "after a change the 5 s start again: 4 more capped seconds change nothing");

        rule.Start(450, 450, 600, 23);
        check(Run(120, 89, true, 450) == 0 && Run(120, 99, false, 450) == 0 && rule.LimitW == 450, "power-capped at 89% load, or 99% load without the power cap, 2 minutes each: no change");

        rule.Start(590, 450, 600, 23);
        check(Run(5, 99, true, 590) == 1 && rule.LimitW == 600 && Run(60, 99, true, 600) == 0 && rule.LimitW == 600, "ceiling: 590 W + 23 W stops at the card's maximum of 600 W and never goes above it");

        rule.Start(496, 450, 600, 23);
        int before = Run(29, 70, false, 402);
        int shrunk = rule.Add(1, Reading(70, false, 402));
        check(before == 0 && shrunk == -1 && rule.LimitW == 473 && rule.Reason == "GPU under 90% load for 30 s, at most 402 W drawn",
            $"70% load drawing 402 W at 496 W (85% of the lower 473 W is 402.05 W): one step down in the 30th second: {N(rule.LimitW)} W");
        rule.Start(496, 450, 600, 23);
        check(Run(120, 70, false, 403) == 0 && rule.LimitW == 496, "the same load drawing 403 W, above 85% of the lower limit: kept for 2 minutes");

        rule.Start(460, 450, 600, 23);
        check(Run(30, 50, false, 300) == 1 && rule.LimitW == 450 && Run(120, 50, false, 300) == 0 && rule.LimitW == 450, "floor: 460 W goes down to the candidate's floor of 450 W, not to 437 W, and stays there");

        rule.Start(496, 450, 600, 23);
        var lowered = new List<int>();
        for (int i = 1; i <= 60 && rule.LimitW == 496; i++)
            if (rule.Add(1, Reading(i == 16 ? 95 : 70, false, 300)) != 0) lowered.Add(i);
        check(lowered.SequenceEqual([46]), "one GPU-bound second (95%) at second 16 blocks the step down until it is more than 30 s old: lowered at second " + string.Join(", ", lowered));

        rule.Start(450, 450, 600, 23);
        int flips = 0;
        for (int i = 0; i < 600; i++) flips += Math.Abs(rule.Add(1, rule.LimitW < 473 ? Reading(99, true, 450) : Reading(85, false, 455)));
        check(flips == 1 && rule.LimitW == 473, $"no flip-flop: capped at 450 W, the same scene at 473 W runs at 85% load drawing 455 W: {flips} change in 10 minutes, ends at {N(rule.LimitW)} W");
        rule.Start(473, 450, 600, 23);
        flips = 0;
        for (int i = 0; i < 600; i++) flips += Math.Abs(rule.Add(1, Reading(60, false, 300)));
        check(flips == 1 && rule.LimitW == 450, $"a light scene (60% load, 300 W) at 473 W: one step down to the floor, then kept: {flips} change in 10 minutes");

        rule.Start(450, 450, 600, 23);
        int passes = 0, change = 0;
        while (change == 0 && passes < 100)
        {
            change = rule.Add(0.25, Reading(99, true, 450));
            passes++;
        }
        check(change == 1 && passes == 20, $"passes of 0.25 s: one step up after 20 passes = 5 s ({passes} passes)");

        rule.Start(496, 450, 600, 23);
        check(Run(120, -1, false, 300) == 0 && rule.LimitW == 496, "GPU load unknown (-1): neither GPU-bound nor under load, nothing changes for 2 minutes");
        rule.Start(496, 450, 600, 23);
        check(Run(120, 50, false, double.NaN) == 0 && rule.LimitW == 496, "power draw unknown (NaN): never lowered");
        rule.Start(496, 450, 600, 23);
        check(Run(120, 50, false, -1) == 0 && rule.LimitW == 496, "power draw unreadable (-1, as NVML reports it): never lowered");
        rule.Start(450, 450, 600, 0);
        check(Run(60, 99, true, 450) == 0 && rule.LimitW == 450, "a step of 0 W: nothing changes");
    }

    static void Creep(Action<bool, string> check, string path, string learned)
    {
        File.Delete(path);
        var store = new GpuStore { Method = TuneMethod.NoScan, Owner = GpuOwner.App };
        store.Game("Game").Mode = GpuMode.ReportPerRun;
        var gpu = new FakeGpu { Limit = 430 };
        var crashes = new FakeCrashes();
        var tuner = new GpuTuner(store, path, Plan(learned, "Game", 2), gpu, null, Driver);
        var game = store.Game("Game");
        var start = T0;
        var applied = new List<string>();
        List<string> Play(GpuTuner played, FakeGpu card, TimeSpan length, bool crash = false)
        {
            var events = played.Start("Game", Exes, start);
            applied.Add($"{card.Core}/{card.Memory}");
            if (crash) crashes.Events.Add(new CrashEvent(start.AddMinutes(10), EventLogCrashes.DriverReset, "", Reset));
            events.AddRange(played.End(start + length, null));
            events.AddRange(played.CheckCrashes(crashes, start + length + TimeSpan.FromMinutes(2)));
            start += TimeSpan.FromHours(2);
            return events;
        }
        string Creeping(GpuGame g) => $"{g.CreepCore}/{g.CreepMemory}";

        check(GpuTuner.CoreStep == 15 && GpuTuner.MemoryStep == 50 && GpuTuner.FallbackSteps == 2 && GpuTuner.Evidence == TimeSpan.FromMinutes(30) && GpuTuner.Grace == TimeSpan.FromSeconds(60),
            "no-scan creep: +15 MHz core and +50 MHz memory after each clean session of 30 minutes or more, judged 60 s after its end; two steps back after a crash");
        var first = Play(tuner, gpu, TimeSpan.FromMinutes(30));
        var card = store.Cards[Key];
        check(Creeping(game) == "15/50" && first.Contains("Game: clean session of 30 min, offsets creep core +0 -> +15 MHz, memory +0 -> +50 MHz") && card.Core == 0 && card.Memory == 0 && game.Clean.SequenceEqual([new GpuLevels(600, 450, 0, 0)]),
            "a clean 30-minute session of the performance candidate at +0/+0: creep to +15/+50 MHz; +0/+0 recorded as stable on the card; the session's highest levels (600 W, +0, +0) kept as clean: " + string.Join(" | ", first));
        Play(tuner, gpu, TimeSpan.FromMinutes(30) - TimeSpan.FromSeconds(1));
        check(Creeping(game) == "15/50", "a clean session of 29 min 59 s: no creep, " + Creeping(game));
        Play(tuner, gpu, TimeSpan.FromMinutes(45));
        Play(tuner, gpu, TimeSpan.FromMinutes(60));
        check(Creeping(game) == "45/150" && string.Join(" ", applied) == "0/0 15/50 15/50 30/100" && card.Core == 30 && card.Memory == 100,
            $"each clean session runs the creep reached so far ({string.Join(" ", applied)}) and the card keeps the highest stable values (+{card.Core}/+{card.Memory} MHz); creep now {Creeping(game)}");
        var crashed = Play(tuner, gpu, TimeSpan.FromMinutes(60), true);
        check(Creeping(game) == "15/50" && card.FailedCore.SequenceEqual([45]) && card.FailedMemory.SequenceEqual([150]) && tuner.Crashes("Game") == 1 &&
            crashed.Contains("Game: offsets fall back 2 steps, core +45 -> +15 MHz, memory +150 -> +50 MHz; failed: core +45 MHz, memory +150 MHz"),
            "a display driver reset at +45/+150 MHz: two steps back to +15/+50, +45 and +150 recorded as failed: " + string.Join(" | ", crashed));
        applied.Clear();
        var later = new List<string>();
        for (int i = 0; i < 4; i++) later.AddRange(Play(tuner, gpu, TimeSpan.FromMinutes(30)));
        check(Creeping(game) == "30/100" && string.Join(" ", applied) == "15/50 30/100 30/100 30/100" && later.Count(e => e.Contains("offsets stay at core +30 MHz, memory +100 MHz")) == 3,
            $"failed values are never tried again: four clean sessions run {string.Join(" ", applied)}, the creep stops one step below the failures at {Creeping(game)}");

        var smallStore = new GpuStore { Method = TuneMethod.NoScan, Owner = GpuOwner.App };
        smallStore.Game("Game").Mode = GpuMode.ReportPerRun;
        var small = new FakeGpu { Limit = 430, CoreMax = 20, MemoryMax = 60 };
        var smallTuner = new GpuTuner(smallStore, path, Plan(learned, "Game", 2), small, null, Driver);
        for (int i = 0; i < 3; i++) Play(smallTuner, small, TimeSpan.FromMinutes(30));
        check(Creeping(smallStore.Game("Game")) == "15/50", "the creep stays within the card's range (core up to +20, memory up to +60 MHz): " + Creeping(smallStore.Game("Game")));

        var (scanTuner, scanStore, scanGpu, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        (scanStore.Game("Game").CreepCard, scanStore.Game("Game").CreepCore, scanStore.Game("Game").CreepMemory) = (Key, 30, 100);
        var scanCrash = Play(scanTuner, scanGpu, TimeSpan.FromMinutes(40), true);
        Play(scanTuner, scanGpu, TimeSpan.FromMinutes(40));
        var scanned = scanStore.Cards[Key];
        check(scanned.Core == 105 && scanned.Memory == 800 && scanned.FailedCore.Count == 0 && Creeping(scanStore.Game("Game")) == "30/100" && scanTuner.Crashes("Game") == 1 && !scanCrash.Any(e => e.Contains("fall back")),
            "scan method: a crash is recorded but changes no limit, a clean session creeps nothing, a creep state left from the no-scan method stays as it was: card +105/+800 MHz, no failed values, creep " + Creeping(scanStore.Game("Game")));

        var ran = new List<string>();
        foreach (int minutes in new[] { 20, 30 })
        {
            var (ranTuner, ranStore, _, _, _) = Setup(path, learned, TuneMethod.NoScan, GpuOwner.App, GpuMode.ReportPerRun, 1);
            var ranCard = ranStore.Cards[Key];
            (ranCard.Core, ranCard.Memory) = (null, null);
            var ranGame = ranStore.Game("Game");
            (ranGame.CreepCard, ranGame.CreepCore, ranGame.CreepMemory) = (Key, 30, 100);
            ranTuner.Start("Game", Exes, T0);
            ranTuner.Switch(2, T0.AddMinutes(40));
            ranTuner.End(T0.AddMinutes(40 + minutes), null);
            ranTuner.CheckCrashes(new FakeCrashes(), T0.AddMinutes(42 + minutes));
            ran.Add($"performance {minutes} min: card {ranCard.Core?.ToString() ?? "-"}/{ranCard.Memory?.ToString() ?? "-"}, creep {Creeping(ranGame)}");
            var (uvTuner, uvStore, _, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 1);
            uvTuner.Start("Game", Exes, T0);
            uvTuner.Switch(2, T0.AddMinutes(minutes));
            uvTuner.End(T0.AddMinutes(60), null);
            uvTuner.CheckCrashes(new FakeCrashes(), T0.AddMinutes(62));
            ran.Add($"efficient {minutes} min: undervolt {(uvStore.Cards[Key].Undervolt is { } u ? $"{u.MHz} MHz from {u.MicroVolts / 1000} mV" : "-")}");
        }
        check(string.Join(" | ", ran) == "performance 20 min: card -/-, creep 45/150 | efficient 20 min: undervolt - | performance 30 min: card 30/100, creep 45/150 | efficient 30 min: undervolt 2805 MHz from 1025 mV",
            "a clean session that moved to another profile when its cycle closed: a profile's offsets and undervolt are kept as stable only after 30 minutes on that profile; the creep counts the whole session: " + string.Join(" | ", ran));
        File.Delete(path);
    }

    static void Scan(Action<bool, string> check, string path, string learned)
    {
        check(Scanner.CoreStep == 15 && Scanner.CoreMargin == 30 && Scanner.MemoryStep == 100 && Scanner.MemoryMargin == 100 && Scanner.StepLength == TimeSpan.FromSeconds(60),
            "scan plan: core in 15 MHz steps, kept 30 MHz below the last pass; memory in 100 MHz steps, kept 100 MHz below; 60 s of stress per step at the maximum power limit");

        File.Delete(path);
        var gpu = new FakeGpu { Limit = 430, Core = 45, Memory = 300 };
        var store = new GpuStore { Method = TuneMethod.Scan, Owner = GpuOwner.App };
        var stress = new FakeStress(gpu, (core, memory) => new StressResult(true, core > 120 || memory > 900 ? 3 : 0, 1000, null));
        var onDisk = new List<int?>();
        stress.During = (_, _) => onDisk.Add(GpuStore.Load(path).Cards[Key].Scan?.Testing);
        var lines = new List<string>();
        bool done = new Scanner(store, path, gpu, stress, Driver).Run(CancellationToken.None, lines.Add);
        var card = store.Card("Fake RTX", Driver);
        var disk = GpuStore.Load(path).Cards[Key];
        string runs = string.Join(" ", stress.Runs);
        check(done && runs == string.Join(" ", Enumerable.Range(1, 9).Select(i => $"{15 * i}/0@600").Concat(Enumerable.Range(1, 10).Select(i => $"90/{100 * i}@600"))) &&
            card.Core == 90 && card.Memory == 800 && card.FailedCore.SequenceEqual([135]) && card.FailedMemory.SequenceEqual([1000]) && card.Scan == null && disk.Core == 90 && disk.Memory == 800 && disk.Scan == null,
            $"a card failing above core +120 and memory +900 MHz: {stress.Runs.Count} runs ({runs}); kept core +{card.Core}, memory +{card.Memory} MHz, failed +{string.Join(",", card.FailedCore)} / +{string.Join(",", card.FailedMemory)}, saved");
        check(onDisk.SequenceEqual(Enumerable.Range(1, 9).Select(i => (int?)(15 * i)).Concat(Enumerable.Range(1, 10).Select(i => (int?)(100 * i)))),
            "progress is saved before every step: during each stress run gpu.json holds the value under test: " + string.Join(",", onDisk));
        check(Card(gpu, null) == "430 W, core 45, memory 300" && lines.Count == 22 && lines[^1] == "settings as found restored: power limit 430 W, core 45 MHz, memory 300 MHz" &&
            lines.Contains("core offset kept at +90 MHz (last passing +120 MHz minus 30)") && lines.Contains("memory +1000 MHz failed: 3 errors") &&
            lines.Contains("memory offset kept at +800 MHz (last passing +900 MHz minus 100); scan done: core +90 MHz, memory +800 MHz"),
            $"the settings found are written back at the end; {lines.Count} progress lines: \"{lines[0]}\" ... \"{lines[^1]}\"");

        File.Delete(path);
        var crashed = new GpuStore { Method = TuneMethod.Scan, Owner = GpuOwner.App };
        crashed.Card("Fake RTX", Driver).Scan = new GpuScan { Passed = 60, Testing = 75, Found = new(430, 45, 300, null) };
        crashed.Save(path);
        var rebooted = new FakeGpu();
        var resumedStress = new FakeStress(rebooted, (core, memory) => new StressResult(true, core > 120 || memory > 900 ? 1 : 0, 1000, null));
        var resumeLines = new List<string>();
        var resumedStore = GpuStore.Load(path);
        bool resumed = new Scanner(resumedStore, path, rebooted, resumedStress, Driver).Run(CancellationToken.None, resumeLines.Add);
        var rc = resumedStore.Card("Fake RTX", Driver);
        check(resumed && resumeLines[0] == "core +75 MHz failed: the scan stopped during its test (driver crash or restart)" && rc.Core == 30 && rc.FailedCore.SequenceEqual([75]) && rc.Memory == 800 &&
            resumedStress.Runs[0] == "30/100@600" && Card(rebooted, null) == "430 W, core 45, memory 300",
            $"resumed after a driver crash or restart during core +75 MHz (passed up to +60): +75 marked failed, core kept +{rc.Core} MHz, memory from +100 at core +30; the settings found before the scan are written back, not the restart's defaults: {Card(rebooted, null)}");

        File.Delete(path);
        var tg = new FakeGpu { Limit = 430, Core = 45, Memory = 300 };
        Exception? thrown = null;
        try
        {
            new Scanner(Owned(), path, tg, new FakeStress(tg, (core, _) => core == 60 ? throw new InvalidOperationException("device removed") : new StressResult(true, 0, 1000, null)), Driver).Run(CancellationToken.None, _ => { });
        }
        catch (InvalidOperationException e)
        {
            thrown = e;
        }
        var left = GpuStore.Load(path).Cards[Key].Scan;
        string afterThrow = Card(tg, null);
        bool again = new Scanner(GpuStore.Load(path), path, tg, new FakeStress(tg, (_, memory) => new StressResult(true, memory > 900 ? 1 : 0, 1000, null)), Driver).Run(CancellationToken.None, _ => { });
        var tc = GpuStore.Load(path).Cards[Key];
        check(thrown?.Message == "device removed" && afterThrow == "430 W, core 45, memory 300" && left is { Memory: false, Passed: 45, Testing: 60, Found: not null } && again && tc.Core == 15 && tc.FailedCore.SequenceEqual([60]),
            $"the stress test throws during core +60 MHz: settings written back at once ({afterThrow}), +60 stays on disk in flight; the next scan marks it failed and keeps core +{tc.Core} MHz");

        File.Delete(path);
        var cg = new FakeGpu { Limit = 430, Core = 45, Memory = 300 };
        using var cancel = new CancellationTokenSource();
        var cancelling = new FakeStress(cg, (_, _) => new StressResult(true, 0, 1000, null)) { During = (core, _) => { if (core == 45) cancel.Cancel(); } };
        bool cancelled = new Scanner(Owned(), path, cg, cancelling, Driver).Run(cancel.Token, _ => { });
        var paused = GpuStore.Load(path).Cards[Key].Scan;
        string afterCancel = Card(cg, null);
        cg.Limit = 440;
        var later = new FakeStress(cg, (core, memory) => new StressResult(true, core > 120 || memory > 900 ? 2 : 0, 1000, null));
        bool finished = new Scanner(GpuStore.Load(path), path, cg, later, Driver).Run(CancellationToken.None, _ => { });
        var fc = GpuStore.Load(path).Cards[Key];
        check(!cancelled && afterCancel == "430 W, core 45, memory 300" && paused is { Memory: false, Passed: 30, Testing: null, Found: null } && finished && later.Runs[0] == "45/0@600" && fc.Core == 90 && fc.FailedCore.SequenceEqual([135]) && Card(cg, null) == "440 W, core 45, memory 300",
            $"cancelled during core +45 MHz: settings written back ({afterCancel}), +45 not failed, the passes kept; the next scan starts at +45 and writes back the settings found then ({Card(cg, null)})");

        File.Delete(path);
        var kg = new FakeGpu { Limit = 430, MemoryMax = 300 };
        var kcrashes = new FakeCrashes();
        var kstress = new FakeStress(kg, (_, _) => new StressResult(true, 0, 1000, null)) { During = (core, memory) => { if (core == 105 && memory == 0) kcrashes.Events.Add(new CrashEvent(DateTime.Now, EventLogCrashes.DriverReset, "", Reset)); } };
        var klines = new List<string>();
        new Scanner(Owned(), path, kg, kstress, Driver, null, kcrashes).Run(CancellationToken.None, klines.Add);
        var kc = GpuStore.Load(path).Cards[Key];
        check(kc.Core == 60 && kc.FailedCore.SequenceEqual([105]) && klines.Contains("core +105 MHz failed: display driver reset: " + Reset) && kc.Memory == 200 && klines.Contains("memory +400 MHz is beyond the card's range"),
            $"a display driver reset during core +105 MHz with a clean stress result fails the step: core kept +{kc.Core} MHz; memory passes to the card's +300 MHz and keeps +{kc.Memory} MHz");

        File.Delete(path);
        var rg = new FakeGpu { Limit = 430, CoreMax = 60, MemoryMax = 250 };
        var rlines = new List<string>();
        new Scanner(Owned(), path, rg, new FakeStress(rg, (_, _) => new StressResult(true, 0, 1000, null)), Driver).Run(CancellationToken.None, rlines.Add);
        var rcard = GpuStore.Load(path).Cards[Key];
        check(rcard.Core == 30 && rcard.Memory == 100 && rcard.FailedCore.Count == 0 && rcard.FailedMemory.Count == 0 && rlines.Contains("core +75 MHz is beyond the card's range") && rlines.Contains("memory +300 MHz is beyond the card's range"),
            "a card passing its whole range (core +60, memory +250 MHz): kept core +30 and memory +100 MHz below the last passes, nothing failed");

        File.Delete(path);
        var wg = new FakeGpu { Limit = 430 };
        var wlines = new List<string>();
        new Scanner(Owned(), path, wg, new FakeStress(wg, (core, memory) => core == 30 ? new StressResult(false, 0, 0, null) : memory == 100 ? new StressResult(true, 0, 1000, "Xid 79: GPU has fallen off the bus") : new StressResult(true, 0, 1000, null)), Driver).Run(CancellationToken.None, wlines.Add);
        var wcard = GpuStore.Load(path).Cards[Key];
        check(wcard.Core == 0 && wcard.Memory == 0 && wcard.FailedCore.SequenceEqual([30]) && wcard.FailedMemory.SequenceEqual([100]) && wlines.Contains("core +30 MHz failed: the stress test did not complete") && wlines.Contains("memory +100 MHz failed: Xid 79: GPU has fallen off the bus"),
            "a stress run that does not complete, or reports a failure, fails the step; a card failing at +30 core or +100 memory keeps 0 (stock, never below)");

        File.Delete(path);
        var vg = new FakeGpu { Limit = 430 };
        var vc = new FakeCurve(vg, false) { Offsets = [.. Pattern] };
        new Scanner(Owned(), path, vg, new FakeStress(vg, (core, memory) => new StressResult(true, core > 30 || memory > 100 ? 1 : 0, 1000, null)), Driver, vc).Run(CancellationToken.None, _ => { });
        check(vc.Writes.Count == 2 && vc.Writes[0] == "curve reset" && vc.Offsets.SequenceEqual(Pattern),
            "curve offsets found are cleared for the scan, so the core offset is tested on the plain curve, and written back at the end: " + string.Join(" | ", vc.Writes));

        foreach (var owner in new[] { GpuOwner.Afterburner, GpuOwner.Unset })
        {
            var og = new FakeGpu { Limit = 430 };
            var ostore = new GpuStore { Method = TuneMethod.Scan, Owner = owner };
            var olines = new List<string>();
            bool orun = new Scanner(ostore, path, og, new FakeStress(og, (_, _) => new StressResult(true, 0, 1000, null)), Driver).Run(CancellationToken.None, olines.Add);
            check(!orun && og.Writes.Count == 0 && ostore.Cards.Count == 0 && olines.SequenceEqual([$"scan not started: GPU owner {owner}, A.P.P. writes nothing to the GPU"]),
                $"GPU owner {owner}: the scan does not start and writes nothing ({og.Writes.Count} writes)");
        }

        var ng = new FakeGpu { Readable = false };
        var nlines = new List<string>();
        bool unread = new Scanner(Owned(), path, ng, new FakeStress(ng, (_, _) => new StressResult(true, 0, 1000, null)), Driver).Run(CancellationToken.None, nlines.Add);
        check(!unread && ng.Writes.Count == 0 && nlines.SequenceEqual(["scan not started: the GPU is not readable"]), "GPU not readable: the scan does not start and writes nothing");

        File.Delete(path);
        var stopped = Owned();
        stopped.Card("Fake RTX", Driver).Scan = new GpuScan { Passed = 60, Testing = 75, Found = new(430, 45, 300, null) };
        stopped.Save(path);
        var ig = new FakeGpu { Limit = 600, Core = 75 };
        var irec = new GpuTuner(GpuStore.Load(path), path, Plan(learned, "Game", 0), ig, null, Driver).Recover();
        check(Card(ig, null) == "430 W, core 45, memory 300" && irec.SequenceEqual(["GPU settings of a scan stopped at +75 MHz restored: power limit 430 W, core +45 MHz, memory +300 MHz"]) && GpuStore.Load(path).Cards[Key].Scan!.Testing == 75,
            "a scan stopped mid-step and not resumed: Recover at the next start writes back the settings found before the scan and leaves +75 MHz in flight for the resume to mark failed");
        File.Delete(path);
    }

    static void Crashes(Action<bool, string> check, string path, string learned)
    {
        var (tuner, store, _, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        var source = new FakeCrashes();
        tuner.Start("Game", Exes, T0);
        tuner.End(T0.AddMinutes(40), null);
        source.Events.AddRange([
            new(T0.AddMinutes(-5), EventLogCrashes.DriverReset, "", Reset),
            new(T0.AddMinutes(10), EventLogCrashes.DriverReset, "", Reset),
            new(T0.AddMinutes(10).AddSeconds(20), EventLogCrashes.AppError, "GAME.EXE", "Application Error 1000: module nvwgf2umx.dll, exception 0xc0000005"),
            new(T0.AddMinutes(15), EventLogCrashes.AppError, "Other.exe", "Application Error 1000: module Other.exe, exception 0xc0000005"),
            new(T0.AddMinutes(40).AddSeconds(30), EventLogCrashes.AppHang, "game.exe", "Application Hang 1002: version 1.0"),
            new(T0.AddMinutes(41).AddSeconds(30), EventLogCrashes.AppError, "Game.exe", "Application Error 1000: module Game.exe, exception 0xc0000005")]);
        var first = tuner.CheckCrashes(source, T0.AddMinutes(45));
        var records = store.Game("Game").Crashes;
        var again = tuner.CheckCrashes(source, T0.AddMinutes(46));
        check(tuner.Crashes("Game") == 2 && records[0].Kind == "display driver reset, application error" && records[0].Time == T0.AddMinutes(10) && records[1].Kind == "application hang" &&
            records.All(r => r.Candidate == 2 && r.Raised && r.Levels == new GpuLevels(600, 450, 105, 800)) && again.Count == 0,
            $"crash attribution: a driver reset during the session and the game's own error 20 s later are one crash; a hang of the game 30 s after the end counts; another program, a crash before the session and one 90 s after the end do not; checked twice, nothing doubles: {string.Join(" | ", first)}");

        var (asFound, asFoundStore, _, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.Analysis, 2);
        var asFoundSource = new FakeCrashes();
        asFound.Start("Game", Exes, T0);
        asFoundSource.Events.Add(new(T0.AddMinutes(5), EventLogCrashes.DriverError, "", "nvlddmkm 153: \\Device\\Video3 Error occurred on GPUID: 100"));
        asFound.CheckCrashes(asFoundSource, T0.AddMinutes(6));
        var record = asFoundStore.Game("Game").Crashes.Single();
        check(record.Candidate == 0 && !record.Raised && record.Levels == new GpuLevels(430, 450, 60, 300) && asFoundStore.Game("Game").CreepCore == 0,
            "a crash during a running analysis session is attributed with the settings found: 430 W, core +45 plus the curve's +15 = +60 MHz, memory +300 MHz, not A.P.P.'s raise");
        asFound.End(T0.AddMinutes(20), null);

        var (notifier, notifierStore, _, _, _) = Setup(path, learned, TuneMethod.Scan, GpuOwner.App, GpuMode.ReportPerRun, 2);
        var notices = new List<(int Session, string Text)>();
        var notifySource = new FakeCrashes();
        for (int s = 0; s < 8; s++)
        {
            var start = T0.AddHours(2 * s);
            notifier.Start("Game", Exes, start);
            if (s != 6) notifySource.Events.Add(new(start.AddMinutes(5), EventLogCrashes.DriverReset, "", Reset));
            notifier.End(start.AddMinutes(20), null);
            var checkedEvents = notifier.CheckCrashes(notifySource, start.AddMinutes(25));
            notices.AddRange(notifier.Notices.Where(checkedEvents.Contains).Select(e => (s, e)));
            if (s != 5) continue;
            notifier.CheckCrashes(notifySource, start.AddMinutes(26));
            notices.AddRange(notifier.Notices.Select(e => (s, e)));
        }
        check(notices.Select(n => n.Session).SequenceEqual([5, 7]) && notifierStore.Game("Game").Notified == 7 &&
            notices[0].Text == "Game: 6 crashes. Likely cause: core offset +105 MHz or higher or memory offset +800 MHz or higher or the power limit above 450 W (6 of 6 crashes). Safe parameters, the highest without crashes: core offset +0 MHz, memory offset +0 MHz, power limit 450 W." &&
            notices[1].Text.StartsWith("Game: 7 crashes. "),
            $"notification once the count exceeds 5, not again until a new crash arrives: sessions {string.Join(", ", notices.Select(n => n.Session + 1))}; \"{notices[0].Text}\"");

        static GpuGame Crafted(GpuLevels[] clean, params (int Core, int Memory, double Power)[] crashes)
        {
            var g = new GpuGame { Clean = [.. clean] };
            foreach (var (core, memory, power) in crashes) g.Crashes.Add(new GpuCrash(T0, EventLogCrashes.DriverReset, Reset, 2, true, new GpuLevels(power, 450, core, memory)));
            return g;
        }
        var notes = new[]
        {
            GpuTuner.Notice("Core.exe", Crafted([new(450, 450, 90, 0), new(450, 450, 60, 0), new(450, 450, 120, 0)], (105, 0, 450), (120, 0, 450), (105, 0, 450), (135, 0, 450), (105, 0, 450), (0, 0, 450))),
            GpuTuner.Notice("Memory.exe", Crafted([new(450, 450, 0, 800), new(450, 450, 0, 1050)], (0, 1000, 450), (0, 1000, 450), (0, 1100, 450), (0, 1000, 450), (0, 1000, 450), (0, 0, 450))),
            GpuTuner.Notice("Power.exe", Crafted([new(520, 450, 0, 0), new(600, 450, 0, 0)], (0, 0, 600), (0, 0, 600), (0, 0, 600), (0, 0, 600), (0, 0, 600), (0, 0, 450))),
            GpuTuner.Notice("Stock.exe", Crafted([], (0, 0, 450), (0, 0, 450), (0, 0, 450), (105, 0, 450), (105, 0, 450), (105, 0, 450))),
            GpuTuner.Notice("Both.exe", Crafted([new(450, 450, 90, 700)], (105, 800, 450), (105, 800, 450), (105, 800, 450), (105, 800, 450), (105, 800, 450), (105, 800, 450))),
        };
        string[] wanted =
        [
            "Core.exe: 6 crashes. Likely cause: core offset +105 MHz or higher (5 of 6 crashes). Safe parameters, the highest without crashes: core offset +90 MHz, memory offset +0 MHz, power limit 450 W.",
            "Memory.exe: 6 crashes. Likely cause: memory offset +1000 MHz or higher (5 of 6 crashes). Safe parameters, the highest without crashes: core offset +0 MHz, memory offset +800 MHz, power limit 450 W.",
            "Power.exe: 6 crashes. Likely cause: the power limit above 450 W (5 of 6 crashes). Safe parameters, the highest without crashes: core offset +0 MHz, memory offset +0 MHz, power limit 520 W.",
            "Stock.exe: 6 crashes. Likely cause: not the GPU settings: crashes also happen at stock (3 of 6 crashes had no offset and no raised power limit). Safe parameters, the highest without crashes: core offset +0 MHz, memory offset +0 MHz, power limit 450 W.",
            "Both.exe: 6 crashes. Likely cause: core offset +105 MHz or higher or memory offset +800 MHz or higher (6 of 6 crashes). Safe parameters, the highest without crashes: core offset +90 MHz, memory offset +700 MHz, power limit 450 W.",
        ];
        for (int i = 0; i < wanted.Length; i++) check(notes[i] == wanted[i], "notification: " + notes[i]);
        var parts = GpuTuner.Diagnose(Crafted([new(450, 450, 90, 0), new(450, 450, 60, 0), new(450, 450, 120, 0)], (105, 0, 450), (120, 0, 450), (105, 0, 450), (135, 0, 450), (105, 0, 450), (0, 0, 450)));
        check(parts == ("core offset +105 MHz or higher (5 of 6 crashes)", "core offset +90 MHz, memory offset +0 MHz, power limit 450 W"), $"the notification's cause and safe parameters on their own, for the crash dialog: {parts.Cause} | {parts.Safe}");
        File.Delete(path);
    }

    static void EventLog(Action<bool, string> check)
    {
        var source = new EventLogCrashes();
        var since = DateTime.Now.AddDays(-30);
        var month = source.Since(since);
        var year = source.Since(DateTime.Now.AddDays(-400));
        string[] kinds = [EventLogCrashes.DriverReset, EventLogCrashes.DriverError, EventLogCrashes.AppError, EventLogCrashes.AppHang];
        string Count(IReadOnlyList<CrashEvent> events) => string.Join(", ", kinds.Select(k => $"{events.Count(e => e.Kind == k)} {k}"));
        foreach (var e in month) Console.WriteLine($"info   {e.Time:yyyy-MM-dd HH:mm:ss} {e.Kind}: {(e.Program.Length == 0 ? "" : e.Program + ", ")}{e.Detail}");
        check(month.All(e => e.Time >= since.AddMilliseconds(-1) && kinds.Contains(e.Kind)) && month.Zip(month.Skip(1)).All(p => p.First.Time <= p.Second.Time) && year.Zip(year.Skip(1)).All(p => p.First.Time <= p.Second.Time) && year.Count >= month.Count &&
            year.Where(e => e.Kind is EventLogCrashes.DriverReset or EventLogCrashes.DriverError).All(e => e.Program.Length == 0) && year.Where(e => e.Kind is EventLogCrashes.AppError or EventLogCrashes.AppHang).All(e => e.Program.Length > 0),
            $"EventLogCrashes reads the real System and Application logs read-only: {month.Count} events in the last 30 days ({Count(month)}); {year.Count} in the last 400 days ({Count(year)}); known kinds, time order, driver events without a program, application events with the faulting program");
        var classic = new List<(DateTime Time, string Kind, string Program)>();
        foreach (string log in new[] { "System", "Application" })
        {
            using var reader = new System.Diagnostics.EventLog(log);
            foreach (System.Diagnostics.EventLogEntry entry in reader.Entries)
            {
                long id = entry.InstanceId & 0xFFFF;
                string? kind = (entry.Source, id) switch
                {
                    ("Display", 4101) => EventLogCrashes.DriverReset,
                    ("nvlddmkm", _) when entry.EntryType == System.Diagnostics.EventLogEntryType.Error => EventLogCrashes.DriverError,
                    ("Application Error", 1000) => EventLogCrashes.AppError,
                    ("Application Hang", 1002) => EventLogCrashes.AppHang,
                    _ => null,
                };
                if (kind != null) classic.Add((entry.TimeGenerated, kind, kind is EventLogCrashes.AppError or EventLogCrashes.AppHang ? entry.ReplacementStrings.FirstOrDefault() ?? "" : ""));
            }
        }
        var oldest = DateTime.Now.AddDays(-400);
        string Mine(IReadOnlyList<CrashEvent> events) => string.Join(";", events.Select(e => $"{e.Time:yyyyMMddHHmmss} {e.Kind} {e.Program}").Order());
        string Theirs(DateTime from) => string.Join(";", classic.Where(c => c.Time >= from).Select(c => $"{c.Time:yyyyMMddHHmmss} {c.Kind} {c.Program}").Order());
        check(Mine(month) == Theirs(since) && Mine(year) == Theirs(oldest) && year.Count == classic.Count(c => c.Time >= oldest),
            $"the same events read through the classic EventLog API (an independent reader): {classic.Count(c => c.Time >= since)} in 30 days, {classic.Count(c => c.Time >= oldest)} in 400 days, equal one by one in time, kind and program");
    }

    static (GpuTuner Tuner, GpuStore Store, FakeGpu Gpu, FakeCurve Curve, Learning Learning) Setup(string path, string learned, TuneMethod method, GpuOwner owner, GpuMode mode, int closed, bool shifted = false)
    {
        File.Delete(path);
        var store = new GpuStore { Method = method, Owner = owner };
        var card = store.Card("Fake RTX", Driver);
        (card.Core, card.Memory) = (105, 800);
        (store.Game("Game").Mode, store.Game("Game").NeedW) = (mode, 287.3);
        var gpu = new FakeGpu { Limit = 430, Core = 45, Memory = 300 };
        var curve = new FakeCurve(gpu, shifted) { Offsets = [.. Pattern] };
        var learning = Plan(learned, "Game", closed);
        return (new GpuTuner(store, path, learning, gpu, curve, Driver), store, gpu, curve, learning);
    }

    static Learning Plan(string learned, string game, int closed)
    {
        File.WriteAllText(learned, $"{{\"Games\":{{\"{game}\":{{\"Scores\":[{string.Join(",", Enumerable.Repeat(100, closed))}],\"Gpu\":[{string.Join(",", Enumerable.Range(0, closed).Select(k => k % 3))}]}}}}}}");
        return Learning.Load(learned);
    }

    static GpuReading Reading(int load, bool capped, double power, double limit = 450) =>
        new("Fake RTX", 2700, 10501, 2805, 10501, power, limit, 150, 600, 450, 60, load, 40, capped ? GpuReasons.PowerCap : 0, 8000, 24564, 50, 0, 0, 0, -1000, 1000, -1000, 3000);

    static GpuStore Owned() => new() { Owner = GpuOwner.App };

    static SessionStats Stats(double maxPowerW) => new(1800, 100, 60, 100, 0.5, 0.3, 0.2, 0.1, 0, 250, maxPowerW, 70, 2700, 10501, 8000, 0.5, 0, 0, 0, 0);

    static string Card(FakeGpu gpu, FakeCurve? curve) => $"{N(gpu.Limit)} W, core {gpu.Core}, memory {gpu.Memory}" + (curve == null ? "" : ", curve " + Mhz(curve.Offsets));

    static string Mhz(IEnumerable<int> offsetsKHz) => string.Join(",", offsetsKHz.Select(o => o / 1000));

    static string Text(GpuProfile[] profiles) => string.Join(" | ", profiles.Select((p, i) => $"{i}: {N(p.PowerW)} W, floor {N(p.FloorW)} W, core {p.CoreMHz?.ToString() ?? "-"}, memory {p.MemoryMHz?.ToString() ?? "-"}, undervolt {p.UndervoltMHz?.ToString() ?? "-"}"));

    static string N(double? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "-";

    static void Clean(string path, string learned)
    {
        foreach (string file in new[] { path, path + ".tmp", learned, learned + ".tmp" }) File.Delete(file);
    }
}
