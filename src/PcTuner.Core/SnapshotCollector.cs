using System.Diagnostics;
using PcTuner.Core.Analysis;
using PcTuner.Core.Health;
using PcTuner.Core.Native;
using PcTuner.Core.Samplers;

namespace PcTuner.Core;

/// <summary>Runs every sampler once per tick, assembles the result and has it analysed.</summary>
public sealed class SnapshotCollector : IDisposable
{
    private const int MaxConsecutiveFailures = 5;

    // Samples are a second apart. A wait much longer than that means the PC slept (the clock used here keeps
    // counting through sleep) or the collector was frozen. Dividing what happened before and after by the
    // whole gap would publish near-zero rates and pour hours into one minute of the long-term history, so
    // such a sample only restarts the counters, exactly as the first one does.
    private const double MaxGapSeconds = 10;

    private readonly List<ISampler> _samplers;
    private readonly int[] _failures;
    private readonly Analyzer? _analyzer;
    private readonly ProgramTracker _programs = new();
    private readonly Why.UseTracker _use = new();
    private int _healthVersion = -1;
    private int _sinceHealth;

    private const int HealthEverySamples = 5;

    // The setup audit, the record and the history are large and change slowly. They go out when they change,
    // and again this often so a dashboard that has just connected is not left waiting.
    private const int SlowPartsEverySamples = 30;
    private Machine.MachineInfo? _machine, _machineSent;
    private int _sinceMachine;

    /// <summary>The long-term record of what programs were caught doing; null leaves it out (a one-off dump).</summary>
    public Store.Ledger? Ledger { get; set; }

    /// <summary>The last day's history and the play sessions; null leaves them out.</summary>
    public Store.HistoryStore? History { get; set; }

    /// <summary>Notices spikes and keeps the week's journal of them; null leaves them out.</summary>
    public Spikes.SpikeWatch? Spikes { get; set; }

    /// <summary>Watches sound and devices that drop out, and keeps their journal; null leaves them out.</summary>
    public Devices.DeviceWatch? Devices { get; set; }

    // Which finding means which entry in the record. Only findings that name one program are kept: the
    // record is about what a program was measured doing, never a verdict on what it is.
    private static readonly Dictionary<string, (Store.OffenceKind Kind, string Unit)> Recorded = new()
    {
        ["constant-writer"] = (Store.OffenceKind.ConstantWriter, ""),
        ["memory-growth"] = (Store.OffenceKind.MemoryLeak, ""),
        ["handle-hog"] = (Store.OffenceKind.HandleLeak, ""),
        ["background-cpu-hog"] = (Store.OffenceKind.BackgroundCpu, ""),
        ["background-gpu-hog"] = (Store.OffenceKind.BackgroundGpu, ""),
    };
    private const int NoteEverySamples = 60;
    private const int SlowPartsAtMostEverySamples = 5;
    private bool _resend;
    private int _sinceNote = NoteEverySamples, _ledgerVersion = -1, _sinceLedger, _historyVersion = -1, _sinceTimeline;
    private int _spikesVersion = -1, _sinceSpikes;
    private Devices.SoundInfo? _soundSent;
    private int _sinceSound;
    private readonly Func<int> _foreground;

    /// <summary>
    /// The latest read of how the PC is set up. Set from another thread by whoever runs the audit; sent along
    /// with the next sample and repeated now and then.
    /// </summary>
    public Machine.MachineInfo? Machine
    {
        get => Volatile.Read(ref _machine);
        set => Volatile.Write(ref _machine, value);
    }

    /// <summary>
    /// Set by the collector program: records every metric, runs watches, alerts and holds, and answers the
    /// dashboard's commands. Null leaves all of that out (a one-off dump, tests).
    /// </summary>
    public Control.Brain? Brain { get; set; }

    /// <summary>Set by the collector program to have faults looked for and sent along; null leaves that out.</summary>
    public HealthMonitor? Health { get; set; }
    private readonly ProcessSampler? _processes;
    private readonly Frames.FrameSampler? _frames;
    private readonly Func<double> _seconds;
    private readonly int _ownPid = Environment.ProcessId;
    private double _lastSeconds = -1;

    /// <summary>The app the last analysed sample was centred on, or 0 for none.</summary>
    public int PrimaryPid { get; private set; }

    /// <param name="seconds">A clock for tests; by default a stopwatch started now.</param>
    public SnapshotCollector(IEnumerable<ISampler> samplers, Analyzer? analyzer = null, Func<double>? seconds = null)
    {
        _samplers = [.. samplers];
        _failures = new int[_samplers.Count];
        _analyzer = analyzer;
        _processes = _samplers.OfType<ProcessSampler>().FirstOrDefault();
        _frames = _samplers.OfType<Frames.FrameSampler>().FirstOrDefault();
        if (seconds is null)
        {
            var clock = Stopwatch.StartNew();
            seconds = () => clock.Elapsed.TotalSeconds;
        }
        _seconds = seconds;
        _foreground = Foreground; // made once: a method group passed every second would allocate every second
    }

    /// <summary>The samplers that work on this machine without elevation or extra drivers.</summary>
    /// <param name="frames">
    /// Capture frame timing. It starts a Windows trace session, which a one-off dump must not: a session of the
    /// same name is taken from whichever collector holds it.
    /// </param>
    public static SnapshotCollector CreateDefault(RuleSettings settings, bool frames = true)
    {
        var counters = new PdhQuery();
        var samplers = new List<ISampler>
        {
            counters, // first: refreshes the counters the samplers below read
            new CpuSampler(counters),
            new SystemCountersSampler(counters), // after CpuSampler: adds to its part of the snapshot
            new MemorySampler(),
            new DiskSampler(counters),
            new ProcessSampler(),
            new GpuProcessSampler(counters), // after ProcessSampler: annotates its rows
        };
        if (NvidiaGpuSampler.TryCreate() is { } nvidia) samplers.Add(nvidia);
        // After ProcessSampler: it names its app. A separate test copy gets its own session name.
        if (frames && settings.FrameCapture && Frames.FrameSampler.TryCreate(Frames.FrameSampler.SessionBaseName + SnapshotJson.Instance) is { } capture)
            samplers.Add(capture);
        return new SnapshotCollector(samplers, new Analyzer(settings, new Win32EnvironmentProbe()));
    }

    /// <summary>
    /// Takes one sample. The first call, and the first after a long gap, only restart the rate counters:
    /// those snapshots have <see cref="Snapshot.Priming"/> set and should be discarded.
    /// </summary>
    public Snapshot Collect()
    {
        double now = _seconds();
        double elapsed = _lastSeconds < 0 ? 0 : now - _lastSeconds;
        _lastSeconds = now;
        if (elapsed > MaxGapSeconds)
        {
            Log.Info($"no sample for {elapsed:0} s (the PC slept or the collector stalled); rates restart from here");
            elapsed = 0;
        }

        var snapshot = new Snapshot { Time = DateTimeOffset.Now, Priming = elapsed <= 0 };
        for (int i = 0; i < _samplers.Count; i++)
        {
            if (_failures[i] >= MaxConsecutiveFailures) continue;

            // Each sampler talks to a different driver or API, any of which can misbehave after a driver update
            // or on unfamiliar hardware. One of them failing must cost that reading, not the whole collector,
            // so this is deliberately a catch-all; a sampler that keeps failing is switched off and logged.
            try
            {
                _samplers[i].Sample(snapshot, elapsed);
                _failures[i] = 0;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                string name = _samplers[i].GetType().Name;
                if (++_failures[i] == 1) Log.Error($"{name} failed", e);
                if (_failures[i] == MaxConsecutiveFailures)
                    Log.Error($"{name} failed {MaxConsecutiveFailures} times in a row and has been switched off");
            }
        }

        var self = snapshot.Processes.Find(p => p.Pid == _ownPid);
        snapshot.Self.CpuPercent = self?.CpuPercent ?? 0;
        snapshot.Self.WorkingSetBytes = self?.WorkingSetBytes ?? 0;
        snapshot.Self.Windows = SelfInfo.WindowsAmong(snapshot.Processes);

        // The first call has no rates yet; analysing it would feed zeros into the averages.
        // Readings are still worth publishing if analysis itself fails, so it is isolated the same way.
        Guarded("long-term tracking", () => _analyzer?.ObserveAll(snapshot, elapsed), elapsed > 0);
        snapshot.AllProcesses = snapshot.Processes;
        if (Volatile.Read(ref _resend))
        {
            Volatile.Write(ref _resend, false);
            _machineSent = null;
            _sinceLedger = _sinceTimeline = _sinceSpikes = _sinceSound = SlowPartsEverySamples;
        }
        // Before the list is trimmed, and on priming samples too: the watch must see a gap to start afresh.
        Guarded("spikes", () => WatchSpikes(snapshot, elapsed), true);
        // On priming samples too, for the same reason; and before the analysis, which words what it flags.
        Guarded("devices", () => WatchDevices(snapshot, elapsed), true);
        Guarded("health", () => AddHealth(snapshot, elapsed), elapsed > 0);
        Guarded("program totals", () => snapshot.Programs = _programs.Observe(snapshot.Processes, elapsed), elapsed > 0);
        // Before the list is trimmed as well: who is using the processor and the card, added up by program.
        Guarded("use by program", () =>
        {
            snapshot.Use = _use.Observe(snapshot.Processes, snapshot.Cpu.TotalPercent, Foreground(), elapsed);
            // The footer's "this window" is then the same figure as the window's row in the panels: one pass,
            // one steadying. Until there are totals, it is the reading of the moment set above.
            snapshot.Self.Windows = _use.Windows;
        }, elapsed > 0);
        snapshot.Processes = KeepNotable(snapshot.Processes, PrimaryPid);
        var machine = Machine;
        if (_analyzer is not null) _analyzer.Machine = machine;
        Guarded("analysis", () => _analyzer?.Analyze(snapshot), elapsed > 0);
        if (machine is not null && elapsed > 0 && (!ReferenceEquals(machine, _machineSent) || ++_sinceMachine >= SlowPartsEverySamples))
        {
            snapshot.Machine = _machineSent = machine;
            _sinceMachine = 0;
        }
        Guarded("the record", () => Remember(snapshot, elapsed), elapsed > 0);
        Guarded("metrics, watches and holds", () => Brain?.Observe(snapshot, elapsed, Foreground(), snapshot.Time), elapsed > 0);
        // A priming sample was not analysed, so it says nothing about which app is primary: keep the last answer,
        // or the app would lose its place in the trimmed list and its thread tracking after every resume.
        if (!snapshot.Priming) PrimaryPid = snapshot.Workload.PrimaryPid;
        if (_processes is not null) _processes.ThreadPid = PrimaryPid;
        if (_frames is not null)
        {
            _frames.TargetPid = PrimaryPid;
            snapshot.FramesUnavailable = _frames.Unavailable ?? _frames.NoFrames;
        }

        snapshot.Self.SampleMilliseconds = (_seconds() - now) * 1000;
        return snapshot;
    }

    private void AddHealth(Snapshot snapshot, double elapsed)
    {
        if (Health is not { } health) return;
        health.Observe(snapshot.Processes, elapsed, Foreground(), PrimaryPid);

        if (_analyzer is not null && health.Journal.Version != _healthVersion)
            _analyzer.Problems = [.. health.Journal.Problems(DateTimeOffset.Now).Where(i => i.Severity >= Severity.Warning)];

        // A dashboard that has just connected needs the list even when nothing is new, so it is repeated.
        if (health.Journal.Version == _healthVersion && ++_sinceHealth < HealthEverySamples) return;
        _healthVersion = health.Journal.Version;
        _sinceHealth = 0;
        snapshot.Health = new HealthInfo { Issues = [.. health.Journal.Problems(DateTimeOffset.Now).Take(60)], WatchingSince = health.Started };
    }

    private void WatchSpikes(Snapshot snapshot, double elapsed)
    {
        if (Spikes is not { } spikes) return;
        var now = snapshot.Time;
        spikes.Observe(snapshot, snapshot.AllProcesses ?? snapshot.Processes, elapsed, _foreground, PrimaryPid);
        // A program that keeps explaining spikes in the background goes on its record.
        if (Ledger is { } ledger)
            foreach (var note in spikes.Notes) ledger.Note(note);
        spikes.Journal.Save(now);
        if (elapsed <= 0) return;

        _sinceSpikes++;
        if ((spikes.Journal.Version != _spikesVersion && _sinceSpikes >= SlowPartsAtMostEverySamples) || _sinceSpikes >= SlowPartsEverySamples)
        {
            snapshot.Spikes = spikes.Journal.Report(now);
            _spikesVersion = spikes.Journal.Version;
            _sinceSpikes = 0;
        }
    }

    private void WatchDevices(Snapshot snapshot, double elapsed)
    {
        if (Devices is not { } devices) return;
        var now = snapshot.Time;
        var all = snapshot.AllProcesses ?? snapshot.Processes;
        string app = "";
        if (PrimaryPid != 0)
            for (int i = 0; i < all.Count; i++)
                if (all[i].Pid == PrimaryPid) { app = all[i].Name; break; }
        devices.Observe(now, elapsed, all, app);
        if (_analyzer is not null) _analyzer.Sound = devices.Problems;
        devices.Journal.Save(now);
        if (elapsed <= 0) return;

        // The report is made again only when something changed, so comparing the object is comparing the content.
        var report = devices.Report(now);
        if (!ReferenceEquals(report, _soundSent) || ++_sinceSound >= SlowPartsEverySamples)
        {
            snapshot.Sound = _soundSent = report;
            _sinceSound = 0;
        }
    }

    private void Remember(Snapshot snapshot, double elapsed)
    {
        var now = snapshot.Time;
        if (Ledger is { } ledger)
        {
            ledger.ObserveUsage(snapshot.AllProcesses ?? snapshot.Processes, elapsed, now);
            // A finding stays up for as long as its cause does; one note a minute is enough to time the episode.
            if (++_sinceNote >= NoteEverySamples)
            {
                foreach (var finding in snapshot.Findings)
                {
                    if (finding.Subject.Length == 0 || !Recorded.TryGetValue(finding.Id, out var kind)) continue;
                    ledger.Note(new Store.Offence(finding.Subject, kind.Kind, now, 0, kind.Unit, finding.Title));
                    _sinceNote = 0;
                }
            }
            ledger.Save(now);

            _sinceLedger++;
            if ((ledger.Version != _ledgerVersion && _sinceLedger >= SlowPartsAtMostEverySamples) || _sinceLedger >= SlowPartsEverySamples)
            {
                snapshot.Ledger = ledger.Report(now);
                _ledgerVersion = ledger.Version;
                _sinceLedger = 0;
            }
        }

        if (History is { } history)
        {
            history.Observe(snapshot, elapsed);
            _sinceTimeline++;
            if ((history.Version != _historyVersion && _sinceTimeline >= SlowPartsAtMostEverySamples) || _sinceTimeline >= SlowPartsEverySamples)
            {
                snapshot.Timeline = history.Report(now);
                _historyVersion = history.Version;
                _sinceTimeline = 0;
            }
        }
    }

    /// <summary>
    /// A dashboard has just connected. The setup audit, the record and the history go out with the next sample,
    /// not whenever they next change: until then its views of them would be empty.
    /// </summary>
    public void ResendSlowParts()
    {
        Volatile.Write(ref _resend, true);
        Brain?.Resend();
    }

    /// <summary>On shutdown: writes what the record and the history hold. Safe to call when neither is set.</summary>
    public void SaveStores()
    {
        var now = DateTimeOffset.Now;
        Guarded("saving the record", () => Ledger?.Save(now, force: true), true);
        Guarded("saving the history", () => History?.Flush(now), true);
        Guarded("saving the spikes", () => Spikes?.Journal.Save(now, force: true), true);
        Guarded("saving the device journal", () => Devices?.Journal.Save(now, force: true), true);
    }

    /// <summary>
    /// Closes the frame-timing trace session on its own, for an exit that cannot wait for the samplers:
    /// a session left behind keeps the graphics libraries writing events until the next start.
    /// </summary>
    public void StopFrameCapture() => Guarded("closing frame capture", () => _frames?.Dispose(), true);

    private int Foreground() => _analyzer?.ForegroundPid ?? 0;

    private static void Guarded(string what, Action step, bool run)
    {
        if (!run) return;
        try
        {
            step();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"{what} failed", e);
        }
    }

    /// <summary>
    /// Keeps the heaviest consumers on each axis rather than every process: analysis and the UI only care about
    /// what is actually taking CPU, GPU or memory, and neither should get 300 rows a second.
    /// </summary>
    private static List<ProcessInfo> KeepNotable(List<ProcessInfo> all, int primaryPid)
    {
        var keep = new HashSet<ProcessInfo>();
        keep.UnionWith(all.OrderByDescending(p => p.CpuPercent).Take(15));
        keep.UnionWith(all.OrderByDescending(p => p.PrivateBytes).Take(10));
        keep.UnionWith(all.Where(p => p.GpuPercent > 0).OrderByDescending(p => p.GpuPercent).Take(8));
        keep.UnionWith(all.Where(p => p.GpuEncodePercent > 0).OrderByDescending(p => p.GpuEncodePercent).Take(3));
        keep.UnionWith(all.Where(p => p.VramBytes > 0).OrderByDescending(p => p.VramBytes).Take(8));
        keep.UnionWith(all.Where(p => p.HardFaultsPerSec > 0).OrderByDescending(p => p.HardFaultsPerSec).Take(5));
        keep.UnionWith(all.Where(p => p.Pid == primaryPid));
        return [.. keep.OrderByDescending(p => p.CpuPercent).ThenByDescending(p => p.PrivateBytes)];
    }

    public void Dispose()
    {
        foreach (var sampler in _samplers) sampler.Dispose();
    }
}
