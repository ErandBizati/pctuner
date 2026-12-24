namespace PcTuner.Core.Analysis;

/// <summary>What a rule gets to look at: the recent samples, the thresholds, the slow-changing facts and the long-term trends.</summary>
public sealed class RuleContext(
    IReadOnlyList<Snapshot> window, RuleSettings settings, EnvironmentFacts facts, TrendReport? trends = null, IdleReport? idle = null)
{
    /// <summary>What has been busy for a while with nothing demanding running.</summary>
    public IdleReport Idle { get; } = idle ?? IdleReport.Nothing;

    /// <summary>Recent snapshots, oldest first. Never empty.</summary>
    public IReadOnlyList<Snapshot> Window { get; } = window;
    public RuleSettings Settings { get; } = settings;
    public EnvironmentFacts Facts { get; } = facts;
    public TrendReport Trends { get; } = trends ?? TrendReport.Empty;

    public Snapshot Latest => Window[^1];
    public int Seconds => Window.Count;
    public WorkloadInfo Workload => Latest.Workload;

    /// <summary>The primary app as it appears in the latest sample, or null when there is none.</summary>
    public ProcessInfo? Primary => Workload.PrimaryPid == 0
        ? null
        : Latest.Processes.Find(p => p.Pid == Workload.PrimaryPid);

    public double Avg(Func<Snapshot, double> value) => Window.Average(value);

    /// <summary>Average of a per-process value over the window; samples where the process is absent count as zero.</summary>
    public double AvgProcess(int pid, Func<ProcessInfo, double> value) =>
        Window.Average(s => s.Processes.Find(p => p.Pid == pid) is { } process ? value(process) : 0);

    /// <summary>
    /// Window-averaged totals per program name (several processes can share one, e.g. browsers), largest first.
    /// Adds up every process, not the trimmed list: a browser is dozens of processes too small to be listed.
    /// </summary>
    public List<(string Name, double Value)> ByProgram(Func<ProcessInfo, double> value, Func<ProcessInfo, bool> include)
    {
        var totals = new Dictionary<string, double>();
        foreach (var snapshot in Window)
            foreach (var process in snapshot.AllProcesses ?? snapshot.Processes)
                if (include(process))
                    totals[process.Name] = totals.GetValueOrDefault(process.Name) + value(process);

        return [.. totals.Select(t => (t.Key, t.Value / Window.Count)).OrderByDescending(t => t.Item2)];
    }

    /// <summary>The GPU doing the most work, since that is the one a game is on.</summary>
    public static GpuInfo? MainGpu(Snapshot snapshot) => snapshot.Gpus.MaxBy(g => g.UtilPercent);

    /// <summary>"Discord.exe" reads better as "Discord" in a sentence.</summary>
    public static string Short(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName[..^4] : processName;
}
