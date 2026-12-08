using System.Text.Json;
using System.Text.Json.Serialization;

namespace AxiomPackagePriority;

sealed class Learning
{
    public const int Candidates = 4;
    public const int GpuCandidates = 3;
    public const int Cycles = 12;
    public static readonly TimeSpan CycleLength = TimeSpan.FromHours(1);
    public static readonly string[] Starts = ["fastest 25%", "fastest 50%", "75%", "no change"];

    sealed class Game
    {
        public List<double> Scores { get; set; } = [];
        public List<int> Gpu { get; set; } = [];
        public List<DateTime> Ends { get; set; } = [];
        public List<double> Minutes { get; set; } = [];
        public TimeSpan Counted { get; set; }
        public TimeSpan Minute { get; set; }
        public long Frames { get; set; }
    }

    sealed class Data
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public Dictionary<string, Game> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public HashSet<string> Returners { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public Dictionary<string, int> UserCloses { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly JsonSerializerOptions Options = new() { RespectNullableAnnotations = true };

    Data data = new();

    Learning()
    {
    }

    public bool Dirty { get; private set; }

    public IEnumerable<string> Games => data.Games.Keys;

    public static Learning Load(string path)
    {
        var learning = new Learning();
        if (!File.Exists(path)) return learning;
        try
        {
            learning.data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path), Options) ?? throw new JsonException("the file holds null");
            if (learning.data.Games.ContainsValue(null!)) throw new JsonException("a game holds null");
            if (learning.data.Games.Values.Any(g => g.Gpu.Count > g.Scores.Count + 1)) throw new JsonException("a game holds more GPU marks than cycles");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is corrupt: {e.Message}", e);
        }
        return learning;
    }

    public void Save(string path)
    {
        string temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, data, Options);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
        Dirty = false;
    }

    public int Choose(string game) => State(game).Candidate;

    public int ChooseGpu(string game) => GpuState(game).Candidate;

    public void Tick(string game, TimeSpan elapsed, int frames, int? gpu = null)
    {
        if (frames <= 0) return;
        var g = data.Games.GetValueOrDefault(game);
        int closed = g?.Scores.Count ?? 0;
        if (closed >= Cycles || gpu is int tested && tested != closed % GpuCandidates) return;
        if (g == null) data.Games[game] = g = new Game();
        while (g.Gpu.Count < closed) g.Gpu.Add(-1);
        if (g.Gpu.Count == closed) g.Gpu.Add(g.Counted > TimeSpan.Zero ? -1 : gpu ?? -1);
        else if (g.Gpu[closed] != (gpu ?? -1)) g.Gpu[closed] = -1;
        g.Counted += elapsed;
        g.Minute += elapsed;
        g.Frames += frames;
        if (g.Minute >= TimeSpan.FromMinutes(1))
        {
            g.Minutes.Add(g.Frames / g.Minute.TotalSeconds);
            (g.Minute, g.Frames) = (TimeSpan.Zero, 0);
        }
        if (g.Counted >= CycleLength)
        {
            g.Scores.Add(Median(g.Minutes));
            while (g.Ends.Count < g.Scores.Count) g.Ends.Add(default);
            g.Ends[g.Scores.Count - 1] = DateTime.Now;
            g.Minutes.Clear();
            (g.Counted, g.Minute, g.Frames) = (TimeSpan.Zero, TimeSpan.Zero, 0);
        }
        Dirty = true;
    }

    public (int Cycle, int Candidate, bool Done, double[] Scores) State(string game)
    {
        double[] cycles = CycleScores(game);
        double[] scores = Enumerable.Range(0, Candidates).Select(c => Median(cycles.Where((_, i) => i % Candidates == c))).ToArray();
        bool done = cycles.Length >= Cycles;
        return (Math.Min(cycles.Length + 1, Cycles), done ? Array.IndexOf(scores, scores.Max()) : cycles.Length % Candidates, done, scores);
    }

    public (int Cycle, int Candidate, bool Done, double[] Scores, int Missed) GpuState(string game)
    {
        var g = data.Games.GetValueOrDefault(game);
        double[] cycles = CycleScores(game);
        int open = cycles.Length;
        int Mark(int k) => g != null && k < g.Gpu.Count ? g.Gpu[k] : -1;
        double[] scores = Enumerable.Range(0, GpuCandidates).Select(c => Median(cycles.Where((_, k) => k % GpuCandidates == c && Mark(k) == c))).ToArray();
        int missed = Enumerable.Range(0, open).Count(k => Mark(k) != k % GpuCandidates)
            + (open < Cycles && g != null && (g.Gpu.Count > open ? Mark(open) != open % GpuCandidates : g.Counted > TimeSpan.Zero) ? 1 : 0);
        bool done = open >= Cycles && missed == 0;
        return (Math.Min(open + 1, Cycles), done ? Array.IndexOf(scores, scores.Max()) : open % GpuCandidates, done, scores, missed);
    }

    public (double Cpu, double Gpu) Progress(string game)
    {
        if (data.Games.GetValueOrDefault(game) is not { } g) return (0, 0);
        int closed = Math.Min(g.Scores.Count, Cycles);
        double open = closed < Cycles ? g.Counted / CycleLength : 0;
        bool Tested(int k) => k < g.Gpu.Count && g.Gpu[k] == k % GpuCandidates;
        return ((closed + open) / Cycles, (Enumerable.Range(0, closed).Count(Tested) + (Tested(closed) ? open : 0)) / Cycles);
    }

    public void Reset(string game) => Dirty |= data.Games.Remove(game);

    public double[] CycleScores(string game) => data.Games.GetValueOrDefault(game)?.Scores.ToArray() ?? [];

    public DateTime[] CycleEnds(string game) =>
        data.Games.GetValueOrDefault(game) is not { } g ? [] : [.. g.Scores.Select((_, k) => k < g.Ends.Count ? g.Ends[k] : default)];

    public TimeSpan Counted(string game) =>
        data.Games.GetValueOrDefault(game) is not { } g ? TimeSpan.Zero : g.Scores.Count >= Cycles ? CycleLength : g.Counted;

    public bool IsReturner(string exe) => data.Returners.Contains(exe);

    public void AddReturner(string exe) => Dirty |= data.Returners.Add(exe);

    public int UserCloses(string exe) => data.UserCloses.GetValueOrDefault(exe);

    public void AddUserClose(string exe)
    {
        data.UserCloses[exe] = UserCloses(exe) + 1;
        Dirty = true;
    }

    public bool ForgetUserCloses(string exe)
    {
        bool known = data.UserCloses.Remove(exe);
        Dirty |= known;
        return known;
    }

    static double Median(IEnumerable<double> values)
    {
        double[] sorted = values.Order().ToArray();
        return sorted.Length == 0 ? double.NaN : (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }
}
