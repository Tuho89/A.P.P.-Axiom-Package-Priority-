namespace AxiomPackagePriority;

sealed class Recorder(string program, DateTime start, int cycle, int cpuStart, int gpuCandidate, GpuMode mode)
{
    static readonly IComparer<SessionRow> BySecond = Comparer<SessionRow>.Create((a, b) => a.Second.CompareTo(b.Second));

    readonly List<SessionRow> rows = [];
    readonly List<SessionEvent> events = [];

    public void Add(long second, GpuReading? gpu, double cpuBusy, int cpuThreads, int liveCores, MemoryReading? memory, ProcessMemory? program)
    {
        int i = Find(second);
        if (i < 0) rows.Insert(~i, new SessionRow(second, double.NaN, gpu, cpuBusy, cpuThreads, liveCores, memory, program));
    }

    public void Fps(long second, int frames)
    {
        int i = Find(second);
        if (i >= 0 && double.IsNaN(rows[i].Fps)) rows[i] = rows[i] with { Fps = frames };
    }

    public void Event(long second, string text)
    {
        var added = new SessionEvent(second, text);
        if (!events.Contains(added)) events.Add(added);
    }

    public Session Finish(DateTime end) => new(program, start, end, cycle, cpuStart, gpuCandidate, mode, rows.ToArray(), events.OrderBy(e => e.Second).ToArray());

    int Find(long second) => rows.BinarySearch(new SessionRow(second, double.NaN, null, 0, 0, 0, null, null), BySecond);
}
