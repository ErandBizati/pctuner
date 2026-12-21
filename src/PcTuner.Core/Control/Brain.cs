using PcTuner.Core.Hold;
using PcTuner.Core.Metrics;
using PcTuner.Core.Store;
using PcTuner.Core.Watch;

namespace PcTuner.Core.Control;

/// <summary>
/// The part of the collector that can be asked for things: it records every metric, runs the timed watches
/// and the user's alerts, holds and releases programs, and answers a dashboard's commands about all four.
///
/// One lock covers everything in here. The sampling thread calls <see cref="Observe"/> once a second and a
/// pipe thread calls <see cref="Handle"/> when a dashboard asks; neither takes long, and one lock is far
/// easier to be sure of than four.
///
/// Every command is untrusted input. The pipe server has already checked its size and shape; here each
/// kind validates what it uses, and the parts underneath validate again. Nothing in a command is used as a
/// path, a registry key or a command line: a program is only ever a file name looked up in the process list.
/// </summary>
public sealed class Brain : ICommandHandler
{
    private const int CatalogEverySamples = 4, StateEverySamples = 10;
    // Programs someone has just asked to see are recorded for a while, so a chart opened on one fills in.
    private const int MaxAsked = 6;

    private readonly Lock _gate = new();
    private readonly MetricStore _metrics;
    private readonly WatchRunner _watches;
    private readonly AlertBook _alerts;
    private readonly HoldEngine _holds;
    private readonly PretendProcessControl? _pretend;
    private Snapshot? _latest;
    private int _sinceCatalog = CatalogEverySamples, _sinceState = StateEverySamples;
    private int _watchVersion = -1, _alertVersion = -1, _holdVersion = -1;
    private HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _asked = [];

    public Brain(MetricStore metrics, WatchRunner watches, AlertBook alerts, HoldEngine holds, PretendProcessControl? pretend = null)
    {
        _metrics = metrics;
        _watches = watches;
        _alerts = alerts;
        _holds = holds;
        _pretend = pretend;
    }

    /// <summary>The real thing: recordings and journals in the data folder, holds on real processes.</summary>
    public static Brain CreateDefault() => new(
        new MetricStore(DataFolder.PathOf("metrics")),
        new WatchRunner(DataFolder.PathOf("watches.json")),
        new AlertBook(DataFolder.PathOf("alerts.json")),
        new HoldEngine(new WindowsProcessControl(), DataFolder.PathOf("holds.json"))
        {
            // The pipe is open to every ordinary program of this user. An elevated collector would let them
            // stop elevated programs through it, which they cannot do themselves.
            Unavailable = Environment.IsPrivilegedProcess ? "PcTuner is running as administrator, and does not hold programs when it is. Start it normally to use hold." : null,
        });

    /// <summary>For the demo and capture runs: nothing is written and no real process can be touched.</summary>
    public static Brain CreatePretend()
    {
        var pretend = new PretendProcessControl();
        return new Brain(new MetricStore(), new WatchRunner(), new AlertBook(), new HoldEngine(pretend, null), pretend);
    }

    /// <summary>Call once before the first sample: lets go of anything a collector that died left on hold.</summary>
    public void Start(DateTimeOffset now)
    {
        int released;
        lock (_gate) released = _holds.Recover(now);
        if (released > 0) Log.Info($"released {released} program(s) that were on hold when the collector last stopped");
    }

    /// <summary>True while something must outlive the dashboard: a watch still running, or a program on hold.</summary>
    public bool Lingering
    {
        get { lock (_gate) return _watches.AnyRunning || _holds.AnyHeld; }
    }

    /// <summary>A dashboard has just connected: everything goes out with the next sample.</summary>
    public void Resend()
    {
        lock (_gate)
        {
            _sinceCatalog = CatalogEverySamples;
            _sinceState = StateEverySamples;
            _watchVersion = _alertVersion = _holdVersion = -1;
        }
    }

    /// <summary>
    /// Once a second, after the sample has been analysed. Records it, moves the watches, alerts and holds on,
    /// adds the user's firing alerts to the findings, and attaches the slow parts when they are due.
    /// </summary>
    public void Observe(Snapshot s, double elapsedSeconds, int foregroundPid, DateTimeOffset now)
    {
        lock (_gate)
        {
            _latest = s;
            _pretend?.See(s);
            // First and on its own: nothing that goes wrong further down may keep a held program held.
            Guarded(() => _holds.Tick(now, foregroundPid));

            // Programs someone is waiting on are recorded however small they are.
            // Places are few: watches first, then alerts, and what was merely looked at last.
            var wanted = new List<string>();
            foreach (var watch in _watches.Report(now).Running) wanted.Add(watch.Program);
            wanted.AddRange(_alerts.ProgramsNeeded);
            for (int i = _asked.Count - 1; i >= 0; i--) wanted.Add(_asked[i]);
            var needed = new HashSet<string>(wanted.Distinct(StringComparer.OrdinalIgnoreCase).Take(MetricStore.MaxPinned), StringComparer.OrdinalIgnoreCase);
            foreach (string program in _pinned.Where(p => !needed.Contains(p)).ToList()) _metrics.Unpin(program);
            // Only what really got a place counts as pinned, so the rest is tried again next second.
            var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string program in needed)
                if (_pinned.Contains(program) || _metrics.Pin(program)) pinned.Add(program);
            _pinned = pinned;

            _metrics.Observe(s, elapsedSeconds);
            _alerts.Evaluate(_metrics.Latest, elapsedSeconds, now);
            var firing = _alerts.Findings(Describe);
            if (firing.Count > 0) s.Findings.AddRange(firing);
            _watches.Observe(s, elapsedSeconds, foregroundPid);

            if (++_sinceCatalog >= CatalogEverySamples)
            {
                s.Catalog = _metrics.Catalog(s);
                _sinceCatalog = 0;
            }
            _sinceState++;
            bool due = _sinceState >= StateEverySamples;
            if (due || _watches.Version != _watchVersion || _alerts.Version != _alertVersion)
            {
                var info = _watches.Report(now);
                info.Alerts = [.. _alerts.Rules];
                foreach (var rule in info.Alerts) rule.Latest = _metrics.Latest(rule.Metric);
                s.Watches = info;
                _watchVersion = _watches.Version;
                _alertVersion = _alerts.Version;
            }
            if (due || _holds.Version != _holdVersion)
            {
                s.Holds = _holds.Report();
                _holdVersion = _holds.Version;
            }
            if (due) _sinceState = 0;
        }
    }

    /// <summary>What time a command is taken to arrive at. The demo sets it to its own scripted time.</summary>
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.Now;

    public Reply Handle(Command command)
    {
        var now = Clock();
        lock (_gate)
        {
            switch (command.Kind)
            {
                case CommandKind.Query:
                    foreach (string id in (command.Metrics ?? []).Take(Command.MaxMetrics))
                    {
                        if (!MetricCatalog.TryParseProgram(id, out string? program, out _)) continue;
                        // Most recently asked last; the oldest gives up its place.
                        _asked.RemoveAll(p => string.Equals(p, program, StringComparison.OrdinalIgnoreCase));
                        _asked.Add(program);
                        if (_asked.Count > MaxAsked) _asked.RemoveAt(0);
                    }
                    return new Reply { Ok = true, Series = _metrics.Query(command.Metrics, command.From, command.To, command.MaxPointsWanted) };

                case CommandKind.WatchStart:
                {
                    if (!HoldRules.IsProgramName(command.Program)) return No("That is not a program name.");
                    var record = _watches.Start(command.Program, command.Minutes, command.Label, now, out string? refusal);
                    if (record is null) return No(refusal ?? "The watch could not be started.");
                    _metrics.Pin(command.Program);
                    return new Reply { Ok = true, Watch = record, Message = $"Watching {command.Program} for {command.Minutes:0} minutes." };
                }
                case CommandKind.WatchStop:
                    return _watches.Stop(command.Target, now) ? Yes("Stopped. Its report is ready.") : No("That watch is not running.");
                case CommandKind.WatchForget:
                    return _watches.Forget(command.Target, now) ? Yes("Forgotten.") : No("There is no such report.");

                case CommandKind.AlertSet:
                {
                    if (command.Alert is not { } wanted) return No("No alert was given.");
                    if (!MetricCatalog.TryParse(wanted.Metric, out _)) return No("That is not a figure PcTuner records.");
                    var rule = _alerts.Set(wanted, out string? refusal);
                    return rule is null ? No(refusal ?? "The alert could not be set.") : new Reply { Ok = true, Alert = rule, Message = "Alert set." };
                }
                case CommandKind.AlertRemove:
                    return _alerts.Remove(command.Target) ? Yes("Alert removed.") : No("There is no such alert.");

                case CommandKind.HoldCheck:
                {
                    var check = _holds.Check(command.Program, _latest);
                    return new Reply { Ok = check.Allowed, HoldCheck = check, Message = check.Reason };
                }
                case CommandKind.HoldStart:
                {
                    var record = _holds.Start(command.Program, command.Minutes, _latest, now, out string refusal);
                    if (record is null) return No(refusal);
                    Log.Info($"hold: {record.Program}, {record.Processes} processes");
                    long back = Math.Max(0, record.WorkingSetBeforeBytes - record.WorkingSetNowBytes);
                    return new Reply { Ok = true, Hold = record, Message = $"{record.Program} is on hold: {record.Processes} processes stopped, {back / (double)(1 << 20):0} MB taken out of its working set for Windows to compress. Release it to carry on where it stopped." };
                }
                case CommandKind.HoldRelease:
                {
                    int released = _holds.Release(command.Target, now, "Released by you.");
                    if (released > 0) Log.Info($"hold: released {released}");
                    return released > 0 ? Yes(released == 1 ? "Released. It carries on from where it stopped." : $"Released {released} programs.") : No(_holds.IsReleasing(command.Target ?? "") ? "It is being released, but part of it has not come back yet. PcTuner keeps trying." : "Nothing by that id is on hold.");
                }

                case CommandKind.Linger:
                    return new Reply { Ok = true, Message = _watches.AnyRunning || _holds.AnyHeld ? "The collector will keep running after this window closes: a watch is running or a program is on hold." : "Nothing would keep the collector running after this window closes." };

                default:
                    return No("That is not something the collector does.");
            }
        }
    }

    /// <summary>
    /// On the way out, however the collector is leaving: everything on hold is released, because nobody would
    /// be left to release it, and the recordings and watches are written.
    /// </summary>
    public void Shutdown(DateTimeOffset now)
    {
        lock (_gate)
        {
            Guarded(() => _holds.Release("", now, "Released: PcTuner was closing."));
            Guarded(() => _metrics.Flush(now));
            Guarded(() => _watches.Flush(now));
            Guarded(() => _alerts.Flush(now));
        }
    }

    /// <summary>Only the holds, for an exit that has no time for anything else.</summary>
    public void ReleaseHolds(DateTimeOffset now)
    {
        // Not under the lock: this runs while the process is going, and a sampler stuck inside it must not
        // keep the held programs held. The engine has its own.
        Guarded(_holds.Close);
        Guarded(() => _holds.Release("", now, "Released: PcTuner was closing."));
    }

    private MetricInfo? Describe(string id)
    {
        if (!MetricCatalog.TryParse(id, out var definition)) return null;
        return new MetricInfo { Id = definition.Id, Name = definition.Name, Unit = definition.Unit, Group = definition.Group, About = definition.About, Latest = _metrics.Latest(id) };
    }

    private static void Guarded(Action step)
    {
        try
        {
            step();
        }
        catch (Exception e)
        {
            Log.Error("shutdown step failed", e);
        }
    }

    private static Reply Yes(string message) => new() { Ok = true, Message = message };

    private static Reply No(string message) => new() { Ok = false, Message = message };
}
