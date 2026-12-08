using System.Diagnostics.Eventing.Reader;
using System.Globalization;

namespace AxiomPackagePriority;

sealed class EventLogCrashes : ICrashSource
{
    public const string DriverReset = "display driver reset", DriverError = "display driver error", AppError = "application error", AppHang = "application hang";

    public IReadOnlyList<CrashEvent> Since(DateTime time)
    {
        string after = time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        var found = new List<CrashEvent>();
        Read("System", $"*[System[((Provider[@Name='Display'] and EventID=4101) or (Provider[@Name='nvlddmkm'] and Level=2)) and TimeCreated[@SystemTime>='{after}']]]", found);
        Read("Application", $"*[System[((Provider[@Name='Application Error'] and EventID=1000) or (Provider[@Name='Application Hang'] and EventID=1002)) and TimeCreated[@SystemTime>='{after}']]]", found);
        return [.. found.OrderBy(c => c.Time)];
    }

    static void Read(string log, string query, List<CrashEvent> found)
    {
        using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, query));
        for (var record = reader.ReadEvent(); record != null; record = reader.ReadEvent())
            using (record)
            {
                if (record.TimeCreated is not DateTime time) continue;
                string[] data = [.. record.Properties.Select(p => Convert.ToString(p.Value, CultureInfo.InvariantCulture) ?? "")];
                string Field(int i) => i < data.Length ? data[i] : "";
                found.Add(record.ProviderName switch
                {
                    "Display" => new CrashEvent(time, DriverReset, "", $"Display {record.Id}: display driver {Field(0)} stopped responding and recovered"),
                    "nvlddmkm" => new CrashEvent(time, DriverError, "", $"nvlddmkm {record.Id}: {string.Join(" ", data.Take(2))}"),
                    "Application Error" => new CrashEvent(time, AppError, Field(0), $"Application Error {record.Id}: module {Field(3)}, exception 0x{Field(6)}"),
                    _ => new CrashEvent(time, AppHang, Field(0), $"Application Hang {record.Id}: version {Field(1)}"),
                });
            }
    }
}
