using System.Text.Json;

namespace AxiomPackagePriority;

sealed class Settings
{
    public int Percentage { get; set; } = 25;
    public string[] Single { get; set; } = [];
    public string[] Multi { get; set; } = [];
    public string[] Exclude { get; set; } = [];
    public string[] LeakExclude { get; set; } = [];
    public List<LauncherEntry> Launchers { get; set; } = [];

    static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, AllowTrailingCommas = true, WriteIndented = true };

    public static Settings Load(string path)
    {
        if (!File.Exists(path)) new Settings().Save(path);
        return JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Options) ?? throw new InvalidDataException(path + " holds no settings");
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));
}
