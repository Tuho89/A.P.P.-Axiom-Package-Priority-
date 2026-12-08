namespace AxiomPackagePriority;

sealed class GpuLive(double growSeconds = 5, double shrinkSeconds = 30)
{
    public const int Bound = 90;
    public const double Low = 0.85;

    readonly List<(double Seconds, bool Pushed, bool Easy, double PowerW)> samples = [];

    public double LimitW { get; private set; }
    public double FloorW { get; private set; }
    public double MaxW { get; private set; }
    public double StepW { get; private set; }
    public string Reason { get; private set; } = "";
    public double GrowSeconds => growSeconds;
    public double ShrinkSeconds => shrinkSeconds;

    public void Start(double limitW, double floorW, double maxW, double stepW)
    {
        (LimitW, FloorW, MaxW, StepW) = (limitW, Math.Min(floorW, limitW), Math.Max(maxW, limitW), stepW);
        samples.Clear();
    }

    public int Add(double seconds, GpuReading reading)
    {
        if (seconds <= 0 || StepW <= 0) return 0;
        bool bound = reading.LoadPercent >= Bound;
        samples.Add((seconds, bound && (reading.Reasons & GpuReasons.PowerCap) != 0, reading.LoadPercent is >= 0 and < Bound, reading.PowerW));
        double total = samples.Sum(s => s.Seconds);
        while (total - samples[0].Seconds >= shrinkSeconds)
        {
            total -= samples[0].Seconds;
            samples.RemoveAt(0);
        }
        double recent = 0;
        bool pushed = true;
        for (int i = samples.Count - 1; i >= 0 && recent < growSeconds; i--)
        {
            recent += samples[i].Seconds;
            pushed &= samples[i].Pushed;
        }
        double lower = Math.Max(FloorW, LimitW - StepW);
        int change = recent >= growSeconds && pushed && LimitW < MaxW ? 1
            : total >= shrinkSeconds && LimitW > FloorW && samples.All(s => s.Easy && s.PowerW >= 0 && s.PowerW <= Low * lower) ? -1 : 0;
        if (change == 0) return 0;
        Reason = change > 0 ? $"GPU-bound and power-capped for {growSeconds:0} s" : $"GPU under {Bound}% load for {shrinkSeconds:0} s, at most {samples.Max(s => s.PowerW):0} W drawn";
        LimitW = change > 0 ? Math.Min(MaxW, LimitW + StepW) : lower;
        samples.Clear();
        return change;
    }
}

sealed class GpuTuner(GpuStore store, string path, Learning learning, IGpuControl? gpu, ICurveControl? curve, string driver, double growSeconds = 5, double shrinkSeconds = 30)
{
    public const int CoreStep = 15, MemoryStep = 50, FallbackSteps = 2, NotifyAbove = 5, KeptClean = 100;
    public const double PowerStep = 0.05;
    public static readonly TimeSpan Evidence = TimeSpan.FromMinutes(30), Grace = TimeSpan.FromSeconds(60), Incident = TimeSpan.FromSeconds(60), Kept = TimeSpan.FromHours(1);
    public static readonly string[] Names = ["as found", "efficient", "performance"];

    sealed class Run(string game, string[] exes, DateTime start)
    {
        public readonly string Game = game;
        public readonly string[] Exes = exes;
        public readonly DateTime Start = start;
        public readonly List<(DateTime Time, GpuSettings Settings, int Candidate, int Core, int Memory)> Timeline = [];
        public DateTime? End;
        public string? Card;
        public double DefaultW;
        public int CoreMaxMHz, MemoryMaxMHz;
        public bool Applied, Pending, Crashed, Settled;
        public GpuPoint? Undervolt;
    }

    readonly GpuLive live = new(growSeconds, shrinkSeconds);
    readonly List<Run> runs = [];
    Run? run;
    GpuReading? first;
    GpuSettings? found, state;
    GpuMode mode;

    public int? InEffect { get; private set; }
    public IReadOnlyList<string> Notices { get; private set; } = [];
    public int Candidate => run is { Applied: true } r ? r.Timeline[^1].Candidate : 0;
    public GpuMode Mode => mode;
    public GpuLive Live => live;

    public int Crashes(string game) => store.Games.GetValueOrDefault(game)?.Crashes.Count ?? 0;

    public static double Step(GpuReading reading) => Math.Max(1, Math.Round(PowerStep * reading.PowerDefaultW, MidpointRounding.AwayFromZero));

    public static GpuProfile[] Profiles(GpuReading found, double? needW, int core, int memory, bool curve)
    {
        double need = needW is double n ? Math.Clamp(Math.Ceiling(n), found.PowerMinW, found.PowerLimitW) : found.PowerLimitW;
        int? undervolt = curve && core > 0 ? core : null;
        return [new(found.PowerLimitW, found.PowerLimitW, null, null, null), new(need, need, undervolt == null ? null : 0, null, undervolt), new(found.PowerMaxW, found.PowerLimitW, core, memory, null)];
    }

    public static (int[] Offsets, GpuPoint Point)? Undervolt(IReadOnlyList<VfPoint> points, int budgetMHz)
    {
        var valid = points.Where(p => p.MicroVolts > 0 && p.FrequencyKHz > 0).ToList();
        if (valid.Count == 0 || budgetMHz <= 0) return null;
        int top = valid.Max(p => p.FrequencyKHz);
        var at = valid.Where(p => p.FrequencyKHz + budgetMHz * 1000 >= top).MinBy(p => p.MicroVolts)!;
        int[] offsets = [.. points.Select(p => p.MicroVolts <= 0 || p.FrequencyKHz <= 0 ? 0 : p.MicroVolts < at.MicroVolts ? top - at.FrequencyKHz : top - p.FrequencyKHz)];
        return offsets.All(o => o == 0) ? null : (offsets, new GpuPoint(at.MicroVolts, top / 1000));
    }

    public List<string> Recover()
    {
        var events = new List<string>();
        if (gpu == null) return events;
        if (store.Owner != GpuOwner.App)
        {
            if (store.Pending is not { } left) return events;
            store.Pending = null;
            events.Add($"GPU owner {store.Owner}: no GPU write, the settings of an unfinished session stay as they are; found before it: {Text(left)}");
            Save(events);
            return events;
        }
        if (store.Pending is { } pending)
        {
            var failures = Force(pending);
            if (failures.Count == 0) store.Pending = null;
            events.Add((failures.Count == 0 ? "GPU settings of an unfinished session restored: " : "GPU settings of an unfinished session not restored: " + string.Join("; ", failures) + "; wanted ") + Text(pending));
        }
        if (gpu.Read() is { } now && store.Cards.GetValueOrDefault(GpuStore.Key(now.Name, driver))?.Scan is { Testing: int testing, Found: { } scanned })
        {
            var failures = Force(scanned);
            events.Add((failures.Count == 0 ? $"GPU settings of a scan stopped at +{testing} MHz restored: " : "GPU settings of a stopped scan not restored: " + string.Join("; ", failures) + "; wanted ") + Text(scanned));
        }
        if (events.Count > 0) Save(events);
        return events;
    }

    public List<string> Start(string game, IEnumerable<string> exes, DateTime time)
    {
        var events = End(time, null);
        if (store.Pending != null) events.AddRange(Recover());
        var r = run = new Run(game, [.. exes.Select(Path.GetFileName).OfType<string>()], time);
        runs.RemoveAll(old => old.Settled && old.End + Kept < time);
        runs.Add(r);
        var record = store.Game(game);
        mode = record.Mode;
        first = gpu?.Read();
        if (first == null || !Usable(first))
        {
            events.Add("GPU not readable: this session is reported only");
            return events;
        }
        var points = curve?.ReadCurve();
        state = found = new GpuSettings(first.PowerLimitW, first.CoreOffsetMHz, first.MemoryOffsetMHz, points?.Select(p => p.OffsetKHz).ToArray());
        (r.Card, r.DefaultW, r.CoreMaxMHz, r.MemoryMaxMHz) = (GpuStore.Key(first.Name, driver), first.PowerDefaultW, first.CoreOffsetMaxMHz, first.MemoryOffsetMaxMHz);
        r.Timeline.Add((time, found, 0, 0, 0));
        var (core, memory) = Safe(record, store.Card(first.Name, driver), r.Card, first);
        record.Profiles = [.. Profiles(first, record.NeedW, core, memory, points != null)];
        if (store.Owner != GpuOwner.App || mode == GpuMode.Analysis || store.Pending != null)
        {
            InEffect = store.Owner == GpuOwner.Afterburner || store.Pending != null ? null : 0;
            events.Add(store.Pending != null ? "GPU not changed: the settings of an earlier session are not restored" : store.Owner != GpuOwner.App ? $"GPU owner {store.Owner}: no GPU change, this session is reported only" : "GPU analysis session: no GPU change");
            Save(events);
            return events;
        }
        store.Pending = found;
        if (!Save(events))
        {
            store.Pending = null;
            events.Add("GPU not changed: gpu.json could not be saved before the first write");
            return events;
        }
        r.Pending = true;
        events.Add(Use(r, learning.ChooseGpu(game), time));
        return events;
    }

    public List<string> Second(double seconds, GpuReading? reading, DateTime time)
    {
        if (run is not { Applied: true } r || mode != GpuMode.Live || reading == null || state == null) return [];
        double before = live.LimitW;
        if (live.Add(seconds, reading) == 0) return [];
        var failures = Write(state with { PowerW = live.LimitW });
        if (failures.Count > 0)
        {
            live.Start(state.PowerW, live.FloorW, live.MaxW, live.StepW);
            return ["GPU power limit not changed: " + string.Join("; ", failures)];
        }
        var last = r.Timeline[^1];
        r.Timeline.Add((time, state, last.Candidate, last.Core, last.Memory));
        return [$"GPU power limit {before:0} -> {live.LimitW:0} W: {live.Reason}"];
    }

    public List<string> Switch(int candidate, DateTime time) => run is { Applied: true } r && r.Timeline[^1].Candidate != candidate ? [Use(r, candidate, time)] : [];

    public List<string> End(DateTime time, SessionStats? stats)
    {
        var events = new List<string>();
        if (run is not { } ended) return events;
        (run, ended.End, InEffect) = (null, time, null);
        if (found == null) return events;
        var failures = Write(found);
        if (failures.Count > 0) events.Add("GPU settings not restored: " + string.Join("; ", failures));
        else if (ended.Pending)
        {
            store.Pending = null;
            events.Add("GPU settings restored: " + Text(found));
        }
        var game = store.Game(ended.Game);
        if (stats != null && ended.Timeline.All(t => t.Candidate == 0) && time - ended.Start >= Evidence && double.IsFinite(stats.MaxPowerW) && stats.MaxPowerW > 0)
            game.NeedW = Math.Max(game.NeedW ?? 0, stats.MaxPowerW);
        (first, found, state) = (null, null, null);
        Save(events);
        return events;
    }

    public List<string> CheckCrashes(ICrashSource source, DateTime time)
    {
        var events = new List<string>();
        if (runs.Count == 0) return events;
        bool changed = false;
        foreach (var crash in source.Since(runs.Min(r => r.Start)).OrderBy(c => c.Time))
        {
            var at = crash.Time.ToUniversalTime();
            var owner = runs.LastOrDefault(r => r.Timeline.Count > 0 && r.Start.ToUniversalTime() <= at && (r.End is not DateTime end || at <= end.ToUniversalTime() + Grace)
                && (crash.Program.Length == 0 || r.Exes.Contains(crash.Program, StringComparer.OrdinalIgnoreCase)));
            if (owner == null) continue;
            var game = store.Game(owner.Game);
            int same = game.Crashes.FindIndex(c => c.Time.ToUniversalTime() <= at && at - c.Time.ToUniversalTime() <= Incident);
            if (same >= 0)
            {
                if (game.Crashes[same].Kind.Split(", ").Contains(crash.Kind)) continue;
                game.Crashes[same] = game.Crashes[same] with { Kind = game.Crashes[same].Kind + ", " + crash.Kind };
                changed = true;
                continue;
            }
            var entry = owner.Timeline.LastOrDefault(t => t.Time.ToUniversalTime() <= at, owner.Timeline[0]);
            var levels = Levels(entry.Settings, owner.DefaultW);
            bool raised = entry.Core > 0 || entry.Memory > 0;
            game.Crashes.Add(new GpuCrash(crash.Time, crash.Kind, crash.Detail, entry.Candidate, raised, levels));
            owner.Crashed = changed = true;
            events.Add($"{owner.Game}: crash at {crash.Time:yyyy-MM-dd HH:mm:ss} ({crash.Kind}: {crash.Detail}) with power limit {levels.PowerW:0} W, core +{levels.CoreMHz} MHz, memory +{levels.MemoryMHz} MHz");
            if (!raised || store.Method != TuneMethod.NoScan || owner.Card == null || game.CreepCard != owner.Card || !store.Cards.TryGetValue(owner.Card, out var card)) continue;
            if (entry.Core > 0) card.FailedCore.Add(entry.Core);
            if (entry.Memory > 0) card.FailedMemory.Add(entry.Memory);
            int core = Math.Max(0, game.CreepCore - FallbackSteps * CoreStep), memory = Math.Max(0, game.CreepMemory - FallbackSteps * MemoryStep);
            events.Add($"{owner.Game}: offsets fall back {FallbackSteps} steps, core +{game.CreepCore} -> +{core} MHz, memory +{game.CreepMemory} -> +{memory} MHz; failed: core +{entry.Core} MHz, memory +{entry.Memory} MHz");
            (game.CreepCore, game.CreepMemory) = (core, memory);
        }
        foreach (var ended in runs.Where(r => r.End is DateTime end && !r.Settled && end.ToUniversalTime() + Grace <= time.ToUniversalTime()).ToList()) changed |= Settle(ended, events);
        var notices = new List<string>();
        foreach (var (name, game) in store.Games.Where(g => g.Value.Crashes.Count > NotifyAbove && g.Value.Crashes.Count > g.Value.Notified))
        {
            notices.Add(Notice(name, game));
            game.Notified = game.Crashes.Count;
            changed = true;
        }
        Notices = notices;
        events.AddRange(notices);
        if (changed) Save(events);
        return events;
    }

    public void SetMode(string game, GpuMode chosen)
    {
        store.Game(game).Mode = chosen;
        store.Save(path);
    }

    public void Reset(string game)
    {
        learning.Reset(game);
        store.Reset(game);
        store.Save(path);
    }

    public static string Notice(string name, GpuGame game)
    {
        var (cause, safe) = Diagnose(game);
        return $"{name}: {game.Crashes.Count} crashes. Likely cause: {cause}. Safe parameters, the highest without crashes: {safe}.";
    }

    public static (string Cause, string Safe) Diagnose(GpuGame game)
    {
        var all = game.Crashes;
        int n = all.Count, stock = all.Count(c => c.Levels.CoreMHz <= 0 && c.Levels.MemoryMHz <= 0 && c.Levels.PowerW <= c.Levels.DefaultW);
        var core = all.Where(c => c.Levels.CoreMHz > 0).ToList();
        var memory = all.Where(c => c.Levels.MemoryMHz > 0).ToList();
        var power = all.Where(c => c.Levels.PowerW > c.Levels.DefaultW).ToList();
        int most = Math.Max(core.Count, Math.Max(memory.Count, power.Count));
        int? coreAt = core.Count > 0 ? core.Min(c => c.Levels.CoreMHz) : null, memoryAt = memory.Count > 0 ? memory.Min(c => c.Levels.MemoryMHz) : null;
        double? powerAt = power.Count > 0 ? power.Min(c => c.Levels.PowerW) : null;
        double defaultW = all[^1].Levels.DefaultW;
        string cause = 2 * stock >= n ? $"not the GPU settings: crashes also happen at stock ({stock} of {n} crashes had no offset and no raised power limit)"
            : string.Join(" or ", new[] { (core.Count, $"core offset +{coreAt} MHz or higher"), (memory.Count, $"memory offset +{memoryAt} MHz or higher"), (power.Count, $"the power limit above {defaultW:0} W") }.Where(p => p.Item1 == most).Select(p => p.Item2)) + $" ({most} of {n} crashes)";
        int safeCore = game.Clean.Where(l => l.CoreMHz < (coreAt ?? int.MaxValue)).Select(l => Math.Max(0, l.CoreMHz)).DefaultIfEmpty(0).Max();
        int safeMemory = game.Clean.Where(l => l.MemoryMHz < (memoryAt ?? int.MaxValue)).Select(l => Math.Max(0, l.MemoryMHz)).DefaultIfEmpty(0).Max();
        double safePower = game.Clean.Where(l => l.PowerW < (powerAt ?? double.MaxValue)).Select(l => l.PowerW).DefaultIfEmpty(defaultW).Max();
        return (cause, $"core offset +{safeCore} MHz, memory offset +{safeMemory} MHz, power limit {safePower:0} W");
    }

    string Use(Run r, int candidate, DateTime time)
    {
        var profile = store.Game(r.Game).Profiles[candidate];
        var failures = new List<string>();
        var target = profile.UndervoltMHz is int budget ? Undervolted(r, profile, budget, failures)
            : new GpuSettings(profile.PowerW, profile.CoreMHz ?? found!.CoreMHz, profile.MemoryMHz ?? found!.MemoryMHz, profile.CoreMHz == null ? found!.CurveKHz : found!.CurveKHz is { } c ? new int[c.Length] : null);
        if (target != null) failures.AddRange(Write(target));
        if (failures.Count > 0)
        {
            failures.AddRange(Write(found!));
            (r.Applied, r.Undervolt, InEffect) = (false, null, null);
            r.Timeline.Add((time, state!, 0, 0, 0));
            return $"GPU candidate {candidate} ({Names[candidate]}) not applied, settings as found written back: {string.Join("; ", failures)}";
        }
        (r.Applied, InEffect) = (true, candidate);
        var (core, memory) = candidate == 2 ? (profile.CoreMHz ?? 0, profile.MemoryMHz ?? 0) : candidate == 1 && r.Undervolt != null ? (state!.CurveKHz!.Max() / 1000, 0) : (0, 0);
        r.Timeline.Add((time, state!, candidate, core, memory));
        if (mode == GpuMode.Live) live.Start(state!.PowerW, profile.FloorW, first!.PowerMaxW, Step(first));
        return $"GPU candidate {candidate} ({Names[candidate]}): {Text(state!)}" + (candidate == 1 && r.Undervolt is { } u ? $", undervolt {u.MHz} MHz from {u.MicroVolts / 1000} mV" : "");
    }

    GpuSettings? Undervolted(Run r, GpuProfile profile, int budget, List<string> failures)
    {
        int length = found!.CurveKHz!.Length;
        failures.AddRange(Write(state! with { CoreMHz = 0 }));
        if (failures.Count == 0 && state!.CurveKHz!.Any(o => o != 0))
        {
            if (curve!.ResetCurve() is string error) failures.Add("curve reset: " + error);
            else state = state with { CurveKHz = new int[length] };
        }
        if (failures.Count > 0) return null;
        var points = curve!.ReadCurve();
        if (points == null || points.Count != length)
        {
            failures.Add("curve not readable after the reset");
            return null;
        }
        var shape = Undervolt(points, budget);
        r.Undervolt = shape?.Point;
        return new GpuSettings(profile.PowerW, 0, profile.MemoryMHz ?? found.MemoryMHz, shape?.Offsets ?? new int[length]);
    }

    List<string> Write(GpuSettings target)
    {
        var failures = new List<string>();
        if (gpu == null || state == null) return failures;
        if (target.PowerW != state.PowerW)
        {
            if (gpu.SetPowerLimit(target.PowerW) is string powerError) failures.Add($"power limit {target.PowerW:0} W: {powerError}");
            else state = state with { PowerW = target.PowerW };
        }
        if (target.CoreMHz != state.CoreMHz || target.MemoryMHz != state.MemoryMHz)
        {
            if (gpu.SetClockOffsets(target.CoreMHz, target.MemoryMHz) is string offsetError) failures.Add($"offsets core {target.CoreMHz} MHz, memory {target.MemoryMHz} MHz: {offsetError}");
            else state = state with { CoreMHz = target.CoreMHz, MemoryMHz = target.MemoryMHz };
        }
        if (curve != null && target.CurveKHz != null && state.CurveKHz != null && !target.CurveKHz.SequenceEqual(state.CurveKHz))
        {
            if (curve.WriteOffsets(target.CurveKHz) is string curveError) failures.Add("curve offsets: " + curveError);
            else state = state with { CurveKHz = target.CurveKHz };
        }
        return failures;
    }

    List<string> Force(GpuSettings settings)
    {
        var failures = new List<string>();
        if (gpu!.SetPowerLimit(settings.PowerW) is string powerError) failures.Add($"power limit {settings.PowerW:0} W: {powerError}");
        if (gpu.SetClockOffsets(settings.CoreMHz, settings.MemoryMHz) is string offsetError) failures.Add($"offsets core {settings.CoreMHz} MHz, memory {settings.MemoryMHz} MHz: {offsetError}");
        if (settings.CurveKHz != null && curve?.WriteOffsets(settings.CurveKHz) is string curveError) failures.Add("curve offsets: " + curveError);
        return failures;
    }

    (int Core, int Memory) Safe(GpuGame game, GpuCard card, string key, GpuReading reading)
    {
        if (store.Method == TuneMethod.NoScan && game.CreepCard != key) (game.CreepCard, game.CreepCore, game.CreepMemory) = (key, 0, 0);
        var (core, memory) = store.Method switch { TuneMethod.Scan => (card.Core ?? 0, card.Memory ?? 0), TuneMethod.NoScan => (game.CreepCore, game.CreepMemory), _ => (0, 0) };
        return (Math.Max(0, Math.Min(core, reading.CoreOffsetMaxMHz)), Math.Max(0, Math.Min(memory, reading.MemoryOffsetMaxMHz)));
    }

    bool Settle(Run ended, List<string> events)
    {
        ended.Settled = true;
        if (ended.Crashed || ended.Timeline.Count == 0 || ended.End - ended.Start < Evidence) return false;
        var game = store.Game(ended.Game);
        var levels = ended.Timeline.Select(t => Levels(t.Settings, ended.DefaultW)).ToList();
        game.Clean.Add(new GpuLevels(levels.Max(l => l.PowerW), ended.DefaultW, levels.Max(l => l.CoreMHz), levels.Max(l => l.MemoryMHz)));
        if (game.Clean.Count > KeptClean) game.Clean.RemoveAt(0);
        if (!ended.Applied || ended.Card == null || !store.Cards.TryGetValue(ended.Card, out var card)) return true;
        if (ended.Undervolt != null && Ran(ended, 1) >= Evidence) card.Undervolt = ended.Undervolt;
        if (store.Method != TuneMethod.NoScan || game.CreepCard != ended.Card) return true;
        if (Ran(ended, 2) >= Evidence)
        {
            var performance = ended.Timeline.Where(t => t.Candidate == 2).ToList();
            (card.Core, card.Memory) = (Math.Max(card.Core ?? 0, performance.Max(t => t.Core)), Math.Max(card.Memory ?? 0, performance.Max(t => t.Memory)));
        }
        int core = Next(game.CreepCore, CoreStep, ended.CoreMaxMHz, card.FailedCore), memory = Next(game.CreepMemory, MemoryStep, ended.MemoryMaxMHz, card.FailedMemory);
        string clean = $"{ended.Game}: clean session of {(ended.End!.Value - ended.Start).TotalMinutes:0} min, offsets ";
        events.Add(clean + (core == game.CreepCore && memory == game.CreepMemory ? $"stay at core +{core} MHz, memory +{memory} MHz: the next step failed before or is beyond the card's range"
            : $"creep core +{game.CreepCore} -> +{core} MHz, memory +{game.CreepMemory} -> +{memory} MHz"));
        (game.CreepCore, game.CreepMemory) = (core, memory);
        return true;
    }

    static TimeSpan Ran(Run r, int candidate) =>
        r.Timeline.Select((t, i) => t.Candidate != candidate ? TimeSpan.Zero : (i + 1 < r.Timeline.Count ? r.Timeline[i + 1].Time : r.End!.Value) - t.Time).Aggregate(TimeSpan.Zero, (sum, part) => sum + part);

    static int Next(int value, int step, int max, List<int> failed) => value + step <= max && failed.All(f => value + step < f) ? value + step : value;

    static GpuLevels Levels(GpuSettings settings, double defaultW) => new(settings.PowerW, defaultW, settings.CoreMHz + Math.Max(0, settings.CurveKHz is { Length: > 0 } c ? c.Max() / 1000 : 0), settings.MemoryMHz);

    static bool Usable(GpuReading r) => new[] { r.PowerLimitW, r.PowerMinW, r.PowerMaxW, r.PowerDefaultW }.All(double.IsFinite) && r.PowerMinW > 0 && r.PowerMinW <= r.PowerLimitW && r.PowerLimitW <= r.PowerMaxW;

    static string Text(GpuSettings s) => $"power limit {s.PowerW:0} W, core {s.CoreMHz:+0;-0;0} MHz, memory {s.MemoryMHz:+0;-0;0} MHz" + (s.CurveKHz is { Length: > 0 } c ? $", curve offsets {c.Min() / 1000:+0;-0;0} to {c.Max() / 1000:+0;-0;0} MHz" : "");

    bool Save(List<string> events)
    {
        try
        {
            store.Save(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            events.Add("gpu.json not saved: " + e.Message);
            return false;
        }
    }
}

sealed class Scanner(GpuStore store, string path, IGpuControl gpu, IStressTest stress, string driver, ICurveControl? curve = null, ICrashSource? crashes = null)
{
    public const int CoreStep = 15, CoreMargin = 30, MemoryStep = 100, MemoryMargin = 100;
    public static readonly TimeSpan StepLength = TimeSpan.FromSeconds(60);

    public bool Run(CancellationToken token, Action<string> progress)
    {
        if (store.Owner != GpuOwner.App)
        {
            progress($"scan not started: GPU owner {store.Owner}, A.P.P. writes nothing to the GPU");
            return false;
        }
        var reading = gpu.Read();
        if (reading == null)
        {
            progress("scan not started: the GPU is not readable");
            return false;
        }
        var card = store.Card(reading.Name, driver);
        var scan = card.Scan ??= new GpuScan();
        if (scan.Testing is int interrupted)
        {
            progress($"{Phase(scan)} +{interrupted} MHz failed: the scan stopped during its test (driver crash or restart)");
            Fail(card, scan, interrupted, progress);
        }
        var found = scan.Found ??= new GpuSettings(reading.PowerLimitW, reading.CoreOffsetMHz, reading.MemoryOffsetMHz, curve?.ReadCurve()?.Select(p => p.OffsetKHz).ToArray());
        store.Save(path);
        bool reset = false;
        try
        {
            if (card.Scan != scan) return true;
            if (gpu.SetPowerLimit(reading.PowerMaxW) is string powerError)
            {
                progress($"scan stopped: power limit {reading.PowerMaxW:0} W not set: {powerError}");
                return false;
            }
            if (curve != null && found.CurveKHz != null && found.CurveKHz.Any(o => o != 0))
            {
                if (curve.ResetCurve() is string curveError)
                {
                    progress("scan stopped: curve not reset: " + curveError);
                    return false;
                }
                reset = true;
            }
            while (card.Scan == scan && !token.IsCancellationRequested)
            {
                int value = scan.Passed + (scan.Memory ? MemoryStep : CoreStep);
                if (value > (scan.Memory ? reading.MemoryOffsetMaxMHz : reading.CoreOffsetMaxMHz))
                {
                    progress($"{Phase(scan)} +{value} MHz is beyond the card's range");
                    Finish(card, scan, progress);
                    store.Save(path);
                    continue;
                }
                scan.Testing = value;
                store.Save(path);
                var start = DateTime.Now;
                string? failure = (scan.Memory ? gpu.SetClockOffsets(scan.Core, value) : gpu.SetClockOffsets(value, 0)) is string offsetError ? "offsets not set: " + offsetError : null;
                if (failure == null)
                {
                    var result = stress.Run(StepLength, token);
                    if (token.IsCancellationRequested)
                    {
                        scan.Testing = null;
                        break;
                    }
                    failure = result.Failure ?? (!result.Completed ? "the stress test did not complete" : result.Errors > 0 ? $"{result.Errors} errors" : crashes?.Since(start).FirstOrDefault(c => c.Program.Length == 0) is { } crash ? $"{crash.Kind}: {crash.Detail}" : null);
                }
                if (failure == null)
                {
                    (scan.Passed, scan.Testing) = (value, null);
                    progress($"{Phase(scan)} +{value} MHz passed {StepLength.TotalSeconds:0} s of stress");
                }
                else
                {
                    progress($"{Phase(scan)} +{value} MHz failed: {failure}");
                    Fail(card, scan, value, progress);
                }
                store.Save(path);
            }
            return card.Scan != scan;
        }
        finally
        {
            var failures = new List<string>();
            if (reset && curve!.WriteOffsets(found.CurveKHz!) is string curveError) failures.Add("curve offsets: " + curveError);
            if (gpu.SetClockOffsets(found.CoreMHz, found.MemoryMHz) is string offsetError) failures.Add($"offsets core {found.CoreMHz} MHz, memory {found.MemoryMHz} MHz: {offsetError}");
            if (gpu.SetPowerLimit(found.PowerW) is string powerError) failures.Add($"power limit {found.PowerW:0} W: {powerError}");
            if (card.Scan == scan && scan.Testing == null) scan.Found = null;
            store.Save(path);
            progress(failures.Count == 0 ? $"settings as found restored: power limit {found.PowerW:0} W, core {found.CoreMHz} MHz, memory {found.MemoryMHz} MHz" : "settings as found not restored: " + string.Join("; ", failures));
        }
    }

    static string Phase(GpuScan scan) => scan.Memory ? "memory" : "core";

    static void Fail(GpuCard card, GpuScan scan, int value, Action<string> progress)
    {
        (scan.Memory ? card.FailedMemory : card.FailedCore).Add(value);
        Finish(card, scan, progress);
    }

    static void Finish(GpuCard card, GpuScan scan, Action<string> progress)
    {
        scan.Testing = null;
        if (scan.Memory)
        {
            card.Memory = Math.Max(0, scan.Passed - MemoryMargin);
            card.Scan = null;
            progress($"memory offset kept at +{card.Memory} MHz (last passing +{scan.Passed} MHz minus {MemoryMargin}); scan done: core +{card.Core} MHz, memory +{card.Memory} MHz");
            return;
        }
        card.Core = Math.Max(0, scan.Passed - CoreMargin);
        progress($"core offset kept at +{card.Core} MHz (last passing +{scan.Passed} MHz minus {CoreMargin})");
        (scan.Memory, scan.Core, scan.Passed) = (true, card.Core.Value, 0);
    }
}
