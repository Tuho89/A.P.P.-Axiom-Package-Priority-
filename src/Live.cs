namespace AxiomPackagePriority;

sealed class Live(int[] threads, double growSeconds = 5, double shrinkSeconds = 30)
{
    public const double High = 0.8, Low = 0.6;
    public const int MinCores = 3;

    readonly List<(double Seconds, double Used)> samples = [];

    public int Cores { get; private set; }
    public double Busy { get; private set; }
    public int Threads => threads.Take(Cores).Sum();

    public void Start(int cores)
    {
        Cores = Math.Clamp(cores, 0, threads.Length);
        samples.Clear();
        Busy = 0;
    }

    public int Add(double seconds, double used)
    {
        if (seconds <= 0 || Cores == 0) return 0;
        samples.Add((seconds, used));
        double total = samples.Sum(s => s.Seconds);
        while (total - samples[0].Seconds >= shrinkSeconds)
        {
            total -= samples[0].Seconds;
            samples.RemoveAt(0);
        }
        double recent = 0, recentUsed = 0;
        for (int i = samples.Count - 1; i >= 0 && recent < growSeconds; i--)
        {
            recent += samples[i].Seconds;
            recentUsed += samples[i].Used;
        }
        Busy = recentUsed / recent;
        double average = samples.Sum(s => s.Used) / total;
        int change = recent >= growSeconds && Busy >= High * Threads && Cores < threads.Length ? 1
            : total >= shrinkSeconds && Cores > MinCores && average <= Low * (Threads - threads[Cores - 1]) ? -1 : 0;
        if (change == 0) return 0;
        Cores += change;
        samples.Clear();
        return change;
    }
}
