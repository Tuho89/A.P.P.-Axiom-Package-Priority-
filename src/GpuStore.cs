using System.Text.Json;
using System.Text.Json.Serialization;

namespace AxiomPackagePriority;

sealed record GpuSettings(double PowerW, int CoreMHz, int MemoryMHz, int[]? CurveKHz);

sealed record GpuProfile(double PowerW, double FloorW, int? CoreMHz, int? MemoryMHz, int? UndervoltMHz);

sealed record GpuPoint(int MicroVolts, int MHz);

sealed record GpuLevels(double PowerW, double DefaultW, int CoreMHz, int MemoryMHz);

sealed record GpuCrash(DateTime Time, string Kind, string Detail, int Candidate, bool Raised, GpuLevels Levels);

sealed class GpuScan
{
    public bool Memory { get; set; }
    public int Core { get; set; }
    public int Passed { get; set; }
    public int? Testing { get; set; }
    public GpuSettings? Found { get; set; }
}

sealed class GpuCard
{
    public int? Core { get; set; }
    public int? Memory { get; set; }
    public GpuPoint? Undervolt { get; set; }
    public List<int> FailedCore { get; set; } = [];
    public List<int> FailedMemory { get; set; } = [];
    public GpuScan? Scan { get; set; }
}

sealed class GpuGame
{
    public GpuMode Mode { get; set; }
    public List<GpuProfile> Profiles { get; set; } = [];
    public double? NeedW { get; set; }
    public string? CreepCard { get; set; }
    public int CreepCore { get; set; }
    public int CreepMemory { get; set; }
    public List<GpuLevels> Clean { get; set; } = [];
    public List<GpuCrash> Crashes { get; set; } = [];
    public int Notified { get; set; }
}

sealed class GpuStore
{
    static readonly JsonSerializerOptions Options = new() { RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, Converters = { new JsonStringEnumConverter(null, false) } };

    public TuneMethod Method { get; set; }
    public GpuOwner Owner { get; set; }
    public bool AfterburnerAnswered { get; set; }
    public bool? Trim { get; set; }
    public LeakMode Leaks { get; set; }
    public GpuSettings? Pending { get; set; }

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, GpuCard> Cards { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public Dictionary<string, GpuGame> Games { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static GpuStore Load(string path)
    {
        if (!File.Exists(path)) return new GpuStore();
        try
        {
            var store = JsonSerializer.Deserialize<GpuStore>(File.ReadAllText(path), Options) ?? throw new JsonException("the file holds null");
            if (store.Cards.ContainsValue(null!) || store.Games.ContainsValue(null!) || store.Games.Values.Any(g => g.Profiles.Contains(null!) || g.Clean.Contains(null!) || g.Crashes.Contains(null!)))
                throw new JsonException("an entry holds null");
            return store;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is corrupt: {e.Message}", e);
        }
    }

    public void Save(string path)
    {
        string temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, this, Options);
            stream.Flush(true);
        }
        File.Move(temp, path, true);
    }

    public static string Key(string name, string driver) => $"{name} | driver {driver}";

    public GpuCard Card(string name, string driver) => Cards.TryGetValue(Key(name, driver), out var card) ? card : Cards[Key(name, driver)] = new GpuCard();

    public GpuGame Game(string game) => Games.TryGetValue(game, out var known) ? known : Games[game] = new GpuGame();

    public bool Reset(string game) => Games.Remove(game);
}
