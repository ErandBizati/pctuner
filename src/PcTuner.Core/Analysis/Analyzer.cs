namespace PcTuner.Core.Analysis;

/// <summary>Turns the stream of snapshots into a workload and a list of findings, written back onto each snapshot.</summary>
public sealed class Analyzer(RuleSettings settings, IEnvironmentProbe probe)
{
    // Display mode and power plan change rarely and cost a few system calls, so they are re-read on this cadence.
    private const int FactsRefreshSamples = 30;

    private readonly WorkloadDetector _detector = new(settings);
    private readonly RuleEngine _engine = new(settings);
    private readonly TrendTracker _trends = new(settings);
    private readonly IdleWatch _idle = new(settings);
    private readonly List<Snapshot> _window = [];
    private readonly EnvironmentFacts _facts = new();
    private int _sample;
    private int _factsForPid;
    private int _primaryPid;

    public int ForegroundPid => probe.ForegroundPid;

    /// <summary>The faults in the health notebook that are more than a note. Kept here for the rule that points to them.</summary>
    public List<Health.HealthIssue> Problems { get; set; } = [];

    /// <summary>What the device watch flags right now; the rules put it into words.</summary>
    public IReadOnlyList<Devices.SoundProblem> Sound { get; set; } = [];

    /// <summary>The latest read of how the PC is set up, for the few setup facts worth a finding. Null until one exists.</summary>
    public Machine.MachineInfo? Machine { get; set; }

    /// <summary>
    /// Feeds the long-term checks. Called with every process, before the collector trims the list: a slow
    /// leak or a steady writer is rarely among the top consumers, so it would otherwise never be seen.
    /// </summary>
    public void ObserveAll(Snapshot untrimmed, double elapsedSeconds) => _trends.Observe(
        untrimmed.Processes, elapsedSeconds, probe.ForegroundPid, _primaryPid,
        untrimmed.Disks.Sum(d => d.WriteBytesPerSec));

    public void Analyze(Snapshot snapshot)
    {
        _window.Add(snapshot);
        if (_window.Count > settings.WindowSamples) _window.RemoveAt(0);

        snapshot.Workload = _detector.Detect(_window, probe.ForegroundPid);
        _primaryPid = snapshot.Workload.PrimaryPid;

        if (_sample++ % FactsRefreshSamples == 0)
        {
            _facts.Displays = probe.GetDisplayModes();
            _facts.PowerPlan = probe.GetPowerPlan();
        }
        if (_primaryPid != _factsForPid)
        {
            _factsForPid = _primaryPid;
            _facts.PrimaryOnHardDisk = _factsForPid == 0 ? null : probe.IsOnHardDisk(_factsForPid);
        }

        _facts.Problems = [.. Problems.Where(p => p.IsRecent)];
        _facts.Sound = Sound;
        snapshot.WatchedMinutes = _trends.WatchedMinutes;
        snapshot.WatchNeededMinutes = _trends.NeededMinutes;
        _idle.Observe(snapshot);
        var findings = _engine.Evaluate(new RuleContext(_window, settings, _facts, _trends.Report, _idle.Report));
        // Setup facts change every ten minutes at most, so they need none of the engine's steadying.
        if (Machine is { } machine) findings.AddRange(PcTuner.Core.Machine.MachineRules.FromMachine(machine, snapshot.Workload));
        snapshot.Findings = [.. findings.OrderByDescending(f => f.Severity)];
    }
}
