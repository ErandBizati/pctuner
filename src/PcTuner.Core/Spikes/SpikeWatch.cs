using PcTuner.Core.Analysis;
using PcTuner.Core.Store;

namespace PcTuner.Core.Spikes;

/// <summary>
/// Notices when the processor, one logical processor or a graphics card rises well above its usual level for
/// a moment, and which programs' use rose with it. Fed every sample with every process (before the collector
/// trims the list). It works only on what the collector has already read: no system calls of its own, except
/// asking which window is in front once a sample while a spike is open.
///
/// Per sample the work is one dictionary lookup per process and a few additions per program and per reading;
/// nothing is allocated unless a program is seen for the first time or a spike starts or ends.
///
/// Windows does not say which program ran on which logical processor without an administrator's trace, so a
/// core spike is tied to programs only by time: their use rose at the same moment.
/// </summary>
public sealed class SpikeWatch
{
    /// <summary>A process started this long before a spike, or during it, counts as newly started.</summary>
    public const double NewProcessSeconds = 5;
    /// <summary>A program whose use rose less than this (points of the whole processor or of a GPU engine) is not listed.</summary>
    public const double MinRise = 0.5;
    /// <summary>
    /// The app in front (or the primary app) whose own use rose at least this much during a spike (points of
    /// the whole processor or of a GPU engine) is taken to have had a hand in it: the spike is not put on a
    /// background program's record.
    /// </summary>
    public const double FocusRisePoints = 2;
    private const int ForgetAfterSamples = 120;
    /// <summary>A process this many generations below the app in front still counts as its work.</summary>
    private const int FocusGenerations = 2;
    /// <summary>Shells start most programs on the PC, so with one in front only its own processes are in focus.</summary>
    private static readonly HashSet<string> Shells = new(["explorer.exe"], StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(1);

    private sealed class ProgramState
    {
        public double Cpu, Gpu, BaseCpu, BaseGpu;
        /// <summary>When its oldest process started, in the kernel's units; 0 when unknown (taken as old).</summary>
        public long OldestCreate;
        public long Tick;
        public bool Fresh = true;
        /// <summary>One of its processes is the app in front or the primary app (this sample, during a spike).</summary>
        public bool Focus;
        /// <summary>One of its processes was started by the app in front or the primary app, or by a process one of them started.</summary>
        public bool StartedByFocus;
    }

    private sealed class Rise
    {
        public double Max;
        public bool New, Focus, StartedByFocus;
    }

    private sealed class Open
    {
        public required SpikeSignal Kind;
        public required int Index;
        public required DateTimeOffset Start;
        public required long StartFileTime;
        public required double Baseline;
        public required double EndBelow;
        public required int Units;
        public double? DriversBaseline, DriversPeak;
        public double Seconds, Peak;
        public readonly Dictionary<string, Rise> Rises = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<int> Indexes = [];
    }

    private sealed class Signal(SpikeSignal kind, int index)
    {
        public readonly SpikeSignal Kind = kind;
        public readonly int Index = index;
        public double Baseline;
        public bool Seen;
        /// <summary>Seconds since its usual level started; a signal made again (cores or cards came and went) warms up on its own.</summary>
        public double Warm;
        public Open? Spike;
    }

    private readonly RuleSettings _settings;
    private readonly Signal _cpu = new(SpikeSignal.Cpu, -1);
    private Signal[] _cores = [];
    private Signal[] _gpus = [];
    private readonly List<Open> _open = [];
    private readonly Dictionary<string, ProgramState> _programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _stale = [];
    private readonly List<SpikeEntry> _closed = [];
    private readonly List<Offence> _notes = [];
    private readonly Dictionary<int, (int Parent, long Create)> _family = [];
    private readonly HashSet<string> _neverNoted;
    private long _tick;
    private double _warm;
    private double _drivers;
    private bool _driversSeen;

    public SpikeWatch(RuleSettings settings, SpikeJournal journal)
    {
        _settings = settings;
        Journal = journal;
        _neverNoted = new HashSet<string>(settings.NeverBackground.Concat(settings.TrendIgnore), StringComparer.OrdinalIgnoreCase);
    }

    public SpikeJournal Journal { get; }

    /// <summary>The spikes that ended in the last call to <see cref="Observe"/>.</summary>
    public IReadOnlyList<SpikeEntry> Closed => _closed;

    /// <summary>Sightings for the ledger from the last call: programs that explained repeated spikes in the background.</summary>
    public IReadOnlyList<Offence> Notes => _notes;

    /// <summary>True while any reading is in a spike.</summary>
    public bool InSpike => _open.Count > 0;

    /// <param name="all">Every process, untrimmed.</param>
    /// <param name="elapsedSeconds">
    /// Seconds since the last sample. 0 (the first sample, or the first after the PC slept) closes any spike
    /// that was open and starts the usual levels again: nothing is judged until they have warmed up.
    /// </param>
    /// <param name="foreground">Which process owns the window in front; asked only while a spike is open.</param>
    /// <param name="primaryPid">The app the analysis is centred on, or 0.</param>
    public void Observe(Snapshot snapshot, IReadOnlyList<ProcessInfo> all, double elapsedSeconds, Func<int>? foreground = null, int primaryPid = 0)
    {
        _closed.Clear();
        _notes.Clear();
        var now = snapshot.Time;

        if (!(elapsedSeconds > 0) || !double.IsFinite(elapsedSeconds))
        {
            Restart(now);
            return;
        }

        double w = 1 - Math.Exp(-elapsedSeconds / Math.Max(1, _settings.SpikeBaselineSeconds));
        bool warm = _warm >= _settings.SpikeWarmupSeconds;
        double? drivers = snapshot.Cpu.DpcPercent is null && snapshot.Cpu.InterruptPercent is null
            ? null : (snapshot.Cpu.DpcPercent ?? 0) + (snapshot.Cpu.InterruptPercent ?? 0);
        if (drivers is { } d && !double.IsFinite(d)) drivers = null;

        // --- programs: every process added up by name, with dictionaries kept from sample to sample ---
        _tick++;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p.Name.Length == 0) continue;
            if (!_programs.TryGetValue(p.Name, out var state)) _programs[p.Name] = state = new ProgramState();
            if (state.Tick != _tick)
            {
                state.Tick = _tick;
                state.Cpu = state.Gpu = 0;
                state.OldestCreate = long.MaxValue;
                state.Focus = state.StartedByFocus = false;
            }
            if (double.IsFinite(p.CpuPercent)) state.Cpu += p.CpuPercent;
            if (double.IsFinite(p.GpuPercent)) state.Gpu += p.GpuPercent;
            // A program is newly started only if all of it is: a browser that opens one more helper is not.
            if (p.CreateTime < state.OldestCreate) state.OldestCreate = Math.Max(0, p.CreateTime);
        }

        // --- readings ---
        var cores = snapshot.Cpu.CorePercent;
        if (_cores.Length != cores.Length)
        {
            CloseKind(SpikeSignal.Core, now);
            _cores = new Signal[cores.Length];
            for (int i = 0; i < cores.Length; i++) _cores[i] = new Signal(SpikeSignal.Core, i);
        }
        var gpus = snapshot.Gpus;
        if (_gpus.Length != gpus.Count)
        {
            CloseKind(SpikeSignal.Gpu, now);
            _gpus = new Signal[gpus.Count];
            for (int i = 0; i < gpus.Count; i++) _gpus[i] = new Signal(SpikeSignal.Gpu, i);
        }

        Step(_cpu, snapshot.Cpu.TotalPercent, now, elapsedSeconds, w, warm, drivers, 0);
        for (int i = 0; i < _cores.Length; i++) Step(_cores[i], cores[i], now, elapsedSeconds, w, warm, drivers, cores.Length);
        for (int i = 0; i < _gpus.Length; i++) Step(_gpus[i], gpus[i].UtilPercent, now, elapsedSeconds, w, warm, drivers, gpus.Count);

        // --- whose use rose, while anything is open ---
        bool cpuOpen = false, gpuOpen = false;
        foreach (var open in _open)
        {
            if (open.Kind == SpikeSignal.Gpu) gpuOpen = true;
            else cpuOpen = true;
            if (drivers is { } dv && (open.DriversPeak is null || dv > open.DriversPeak)) open.DriversPeak = dv;
        }

        if (_open.Count > 0) MarkFocus(all, foreground is null ? 0 : foreground(), primaryPid);

        bool sweep = _tick % ForgetAfterSamples == 0;
        foreach (var (name, state) in _programs)
        {
            if (state.Tick != _tick)
            {
                // A program that is not running uses nothing, so its usual level falls towards 0 like any
                // other: one that comes back is measured against what it was doing lately, not before it left.
                if (!cpuOpen) state.BaseCpu -= w * state.BaseCpu;
                if (!gpuOpen) state.BaseGpu -= w * state.BaseGpu;
                if (sweep && _tick - state.Tick > ForgetAfterSamples) _stale.Add(name);
                continue;
            }
            if (state.Fresh)
            {
                // A program already running when watching began has been at this level all along. One that
                // appears later started from nothing, which is the rise it brings.
                state.Fresh = false;
                if (!warm)
                {
                    state.BaseCpu = state.Cpu;
                    state.BaseGpu = state.Gpu;
                }
            }

            for (int o = 0; o < _open.Count; o++)
            {
                var open = _open[o];
                double rise = open.Kind == SpikeSignal.Gpu ? state.Gpu - state.BaseGpu : state.Cpu - state.BaseCpu;
                if (rise < MinRise) continue;
                if (!open.Rises.TryGetValue(name, out var r)) open.Rises[name] = r = new Rise();
                if (rise > r.Max) r.Max = rise;
                if (state.OldestCreate > 0 && state.OldestCreate >= open.StartFileTime - (long)(NewProcessSeconds * TimeSpan.TicksPerSecond)) r.New = true;
                if (state.Focus) r.Focus = true;
                if (state.StartedByFocus) r.StartedByFocus = true;
            }

            // A program's usual level stands still while a spike of its kind is open, so the spike cannot raise
            // the bar it is measured against.
            if (!cpuOpen) state.BaseCpu += w * (state.Cpu - state.BaseCpu);
            if (!gpuOpen) state.BaseGpu += w * (state.Gpu - state.BaseGpu);
        }
        if (_stale.Count > 0)
        {
            foreach (string name in _stale) _programs.Remove(name);
            _stale.Clear();
        }

        if (drivers is { } level && !cpuOpen)
        {
            _drivers = _driversSeen ? _drivers + w * (level - _drivers) : level;
            _driversSeen = true;
        }
        _warm += elapsedSeconds;
    }

    /// <summary>
    /// Marks the programs that are the app in front or the primary app, or whose process was started by one of
    /// them (or by a process one of them started): a compiler server the editor in front hands its build to
    /// is the editor's work, not background work. A parent counts only if it is not younger than its child,
    /// since Windows gives the number of an exited process to new ones. Runs only while a spike is open.
    /// </summary>
    private void MarkFocus(IReadOnlyList<ProcessInfo> all, int focus, int primary)
    {
        if (focus == 0 && primary == 0) return;
        _family.Clear();
        int focusRoot = focus, primaryRoot = primary;
        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            _family.TryAdd(p.Pid, (p.ParentPid, p.CreateTime));
            if (p.Pid == focus && Shells.Contains(p.Name)) focusRoot = 0;
            if (p.Pid == primary && Shells.Contains(p.Name)) primaryRoot = 0;
        }

        for (int i = 0; i < all.Count; i++)
        {
            var p = all[i];
            if (p.Name.Length == 0 || !_programs.TryGetValue(p.Name, out var state)) continue;
            if (p.Pid == focus || p.Pid == primary) state.Focus = true;
            else if (!state.StartedByFocus && StartedBy(p.Pid, focusRoot, primaryRoot)) state.StartedByFocus = true;
        }
    }

    private bool StartedBy(int pid, int focus, int primary)
    {
        if (focus == 0 && primary == 0) return false;
        for (int generation = 0; generation < FocusGenerations; generation++)
        {
            if (!_family.TryGetValue(pid, out var self)) return false;
            int parent = self.Parent;
            if (parent == 0 || parent == pid || !_family.TryGetValue(parent, out var up) || up.Create > self.Create) return false;
            if (parent == focus || parent == primary) return true;
            pid = parent;
        }
        return false;
    }

    private double StartAt(Signal s) => s.Kind switch
    {
        SpikeSignal.Cpu => Math.Max(s.Baseline + _settings.SpikeCpuRisePoints, _settings.SpikeCpuMinPercent),
        SpikeSignal.Gpu => Math.Max(s.Baseline + _settings.SpikeGpuRisePoints, _settings.SpikeGpuMinPercent),
        _ => s.Baseline < _settings.SpikeCoreBaselineBelowPercent ? _settings.SpikeCoreMinPercent : double.PositiveInfinity,
    };

    private void Step(Signal s, double value, DateTimeOffset now, double elapsed, double w, bool warm, double? drivers, int units)
    {
        if (!double.IsFinite(value)) return;
        if (!s.Seen)
        {
            s.Baseline = value;
            s.Seen = true;
            s.Warm = 0;
            return;
        }
        s.Warm += elapsed;

        if (s.Spike is { } open)
        {
            if (value < open.EndBelow)
            {
                Close(s, now);
            }
            else
            {
                open.Seconds += elapsed;
                if (value > open.Peak) open.Peak = value;
                if (open.Seconds >= _settings.SpikeMaxSeconds)
                {
                    // A new level, not a spike: recorded as far as it went, and the usual level starts from here.
                    Close(s, now);
                    s.Baseline = value;
                }
                return; // the usual level stands still during a spike
            }
        }
        else if (warm && s.Warm >= _settings.SpikeWarmupSeconds && value >= StartAt(s) && Allowed(s))
        {
            double start = StartAt(s);
            var spike = new Open
            {
                Kind = s.Kind, Index = s.Index, Start = now, StartFileTime = now.UtcDateTime.ToFileTimeUtc(),
                Baseline = s.Baseline, EndBelow = s.Baseline + (start - s.Baseline) / 2, Units = units,
                DriversBaseline = _driversSeen && drivers is not null ? _drivers : null,
                Seconds = elapsed, Peak = value,
            };
            if (s.Kind != SpikeSignal.Cpu) spike.Indexes.Add(s.Index);
            s.Spike = spike;
            _open.Add(spike);
            if (s.Kind == SpikeSignal.Cpu) CancelCores();
            return;
        }

        s.Baseline += w * (value - s.Baseline);
    }

    /// <summary>
    /// One record per event: a core does not start its own spike while the processor as a whole is in one, or
    /// while another core's spike is open (it is listed in that one instead).
    /// </summary>
    private bool Allowed(Signal s)
    {
        if (s.Kind != SpikeSignal.Core) return true;
        if (_cpu.Spike is not null) return false;
        foreach (var open in _open)
        {
            if (open.Kind != SpikeSignal.Core) continue;
            if (!open.Indexes.Contains(s.Index)) open.Indexes.Add(s.Index);
            return false;
        }
        return true;
    }

    /// <summary>The processor as a whole has started a spike: the core spikes of the same moment are part of it.</summary>
    private void CancelCores()
    {
        foreach (var core in _cores)
        {
            if (core.Spike is null) continue;
            _open.Remove(core.Spike);
            core.Spike = null;
        }
    }

    private void CloseKind(SpikeSignal kind, DateTimeOffset now)
    {
        foreach (var s in kind == SpikeSignal.Core ? _cores : _gpus)
            if (s.Spike is not null) Close(s, now);
    }

    /// <summary>After a gap or at the start: what was open is recorded, and every usual level starts again.</summary>
    private void Restart(DateTimeOffset now)
    {
        if (_cpu.Spike is not null) Close(_cpu, now);
        CloseKind(SpikeSignal.Core, now);
        CloseKind(SpikeSignal.Gpu, now);
        _cpu.Seen = false;
        foreach (var s in _cores) s.Seen = false;
        foreach (var s in _gpus) s.Seen = false;
        _programs.Clear();
        _driversSeen = false;
        _warm = 0;
    }

    private void Close(Signal s, DateTimeOffset now)
    {
        var open = s.Spike!;
        s.Spike = null;
        _open.Remove(open);

        double rise = Math.Max(open.Peak - open.Baseline, 0.01);
        double scale = open.Kind == SpikeSignal.Core ? Math.Max(1, open.Units) : 1;
        var programs = open.Rises
            .OrderByDescending(r => r.Value.Max)
            .Take(SpikeJournal.MaxPrograms)
            .Select(r => new SpikeProgram
            {
                Name = r.Key,
                Rise = r.Value.Max,
                Share = Math.Min(1, r.Value.Max * scale / rise),
                InFocus = r.Value.Focus || r.Value.StartedByFocus,
                StartedByFocus = r.Value.StartedByFocus && !r.Value.Focus,
                NewlyStarted = r.Value.New,
                Background = !r.Value.Focus && !r.Value.StartedByFocus && !r.Value.New,
            })
            .ToList();

        // The app in front rose too: whatever else rose may have been doing its work (a helper whose parent has
        // exited cannot be tied to it by parentage).
        bool focusRose = false;
        foreach (var r in open.Rises.Values)
            if (r.Focus && r.Max >= FocusRisePoints) // the app itself, not a helper it started
            {
                focusRose = true;
                break;
            }

        var entry = new SpikeEntry
        {
            At = open.Start, LastAt = open.Start, Seconds = open.Seconds, Signal = open.Kind, Index = open.Index,
            Indexes = [.. open.Indexes], Units = open.Units, Peak = open.Peak, Baseline = open.Baseline,
            Programs = programs,
            Explained = programs.Count > 0 && programs[0].Share >= 0.5,
            DriversPeak = open.DriversPeak, DriversBaseline = open.DriversBaseline,
            DriversRose = open.DriversPeak is { } peak && open.DriversBaseline is { } before && peak - before >= _settings.SpikeDriversRisePoints,
            FocusRose = focusRose,
        };
        Journal.Add(entry);
        _closed.Add(entry);

        // Only the processor as a whole and the graphics card: for one core, a program is tied to the spike by
        // time alone, which is not enough to put on its record.
        // Nor a spike in which the app in front rose too.
        if (entry.Signal == SpikeSignal.Core || !entry.Explained || !programs[0].Background || entry.FocusRose || _neverNoted.Contains(programs[0].Name)) return;
        string name = programs[0].Name;
        int times = Journal.BackgroundLed(name, now - RepeatWindow);
        if (times < Math.Max(1, _settings.SpikeBackgroundRepeats)) return;
        string what = entry.Signal == SpikeSignal.Gpu ? "the graphics card" : "the processor";
        _notes.Add(new Offence(name, OffenceKind.BackgroundBursts, now, times, "spikes in an hour",
            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"Its use rose at the same moment as {times} spikes within an hour while it was in the background; the latest took {what} from {entry.Baseline:0}% to {entry.Peak:0}%.")));
    }
}
