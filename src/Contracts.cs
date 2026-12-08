namespace AxiomPackagePriority;

static class GpuReasons
{
    public const ulong Idle = 0x1, ApplicationsClocks = 0x2, PowerCap = 0x4, HardwareSlowdown = 0x8, SyncBoost = 0x10, SoftwareThermal = 0x20, HardwareThermal = 0x40, PowerBrake = 0x80, DisplayClock = 0x100;
}

sealed record GpuReading(
    string Name,
    int GraphicsMHz, int MemoryMHz, int MaxGraphicsMHz, int MaxMemoryMHz,
    double PowerW, double PowerLimitW, double PowerMinW, double PowerMaxW, double PowerDefaultW,
    int TemperatureC, int LoadPercent, int MemoryLoadPercent, ulong Reasons,
    long VramUsedMB, long VramTotalMB, int FanPercent, int PState,
    int CoreOffsetMHz, int MemoryOffsetMHz, int CoreOffsetMinMHz, int CoreOffsetMaxMHz, int MemoryOffsetMinMHz, int MemoryOffsetMaxMHz);

sealed record GpuProcess(int Pid, string Name, double LoadPercent, long DedicatedMB, long SharedMB);

sealed record MemoryReading(long TotalMB, long AvailableMB, long FreeMB, long StandbyMB, long ModifiedMB, long CommitMB, long CommitLimitMB, double PageReadsPerSec, double PageFaultsPerSec);

sealed record ProcessMemory(int Pid, string Name, long WorkingSetMB, long PrivateMB, double PageFaultsPerSec, double ReadMBPerSec, double WriteMBPerSec);

enum GpuMode { Analysis, ReportPerRun, Live }

enum TuneMethod { Unset, Scan, NoScan }

enum GpuOwner { Unset, App, Afterburner }

enum LeakMode { Unset, List, Automatic }

sealed record SessionRow(long Second, double Fps, GpuReading? Gpu, double CpuBusy, int CpuThreads, int LiveCores, MemoryReading? Memory, ProcessMemory? Program);

sealed record SessionEvent(long Second, string Text);

sealed record Session(string Program, DateTime Start, DateTime End, int Cycle, int CpuStart, int GpuCandidate, GpuMode Mode, IReadOnlyList<SessionRow> Rows, IReadOnlyList<SessionEvent> Events);

sealed record SessionStats(
    double Seconds, double AverageFps, double LowFps, double MedianFps,
    double GpuBoundShare, double CpuBoundShare, double EasedShare, double PowerCappedShare, double ThermalShare,
    double AveragePowerW, double MaxPowerW, double MaxTemperatureC, double AverageGraphicsMHz, double AverageMemoryMHz,
    long PeakVramMB, double PeakRamPressure, double AveragePageReads, double PeakPageReads, int Dips, int Spikes);

sealed record Series(string Name, string Unit, Color Color, double[] Values, bool Combined);

sealed record Marker(int Index, string Kind, string Text);

sealed record Report(Session Session, SessionStats Stats, IReadOnlyList<Series> Series, IReadOnlyList<Marker> Markers, IReadOnlyList<(string Label, string Value)> Summary, IReadOnlyList<string> Suggestions);

sealed record VfPoint(int MicroVolts, int FrequencyKHz, int OffsetKHz);

interface IGpuControl
{
    GpuReading? Read();
    string? SetPowerLimit(double watts);
    string? SetClockOffsets(int coreMHz, int memoryMHz);
    string? LockGraphicsClocks(int minMHz, int maxMHz);
    string? ResetGraphicsClocks();
}

interface ICurveControl
{
    IReadOnlyList<VfPoint>? ReadCurve();
    string? WriteOffsets(IReadOnlyList<int> offsetsKHz);
    string? ResetCurve();
}

sealed record StressResult(bool Completed, long Errors, double WorkPerSecond, string? Failure);

interface IStressTest
{
    StressResult Run(TimeSpan duration, CancellationToken token);
}

sealed record CrashEvent(DateTime Time, string Kind, string Program, string Detail);

interface ICrashSource
{
    IReadOnlyList<CrashEvent> Since(DateTime time);
}
