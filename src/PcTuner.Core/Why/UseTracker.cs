namespace PcTuner.Core.Why;

/// <summary>
/// Adds the whole process list up by program once a sample, for the processor and for each kind of graphics
/// engine, and keeps two running averages of each: a few seconds, so a figure can be read, and about a minute.
/// One pass over the processes and one over the programs; nothing is asked of Windows here.
/// </summary>
public sealed class UseTracker
{
    /// <summary>How many programs are sent for each thing they can be ranked by.</summary>
    public const int PerAxis = 8;
    public const double NowSeconds = 5;
    /// <summary>
    /// The time constant of the "last minute" average: after a change, two thirds of it shows within this
    /// long and nearly all of it within a minute.
    /// </summary>
    public const double MinuteSeconds = 30;
    // A program that has gone is forgotten after this long; until then its averages run down towards zero.
    private const double ForgetSeconds = 120;
    // Below these a program is not worth a line: it is not sent for that axis.
    private const double CpuWorthSending = 0.05, GpuWorthSending = 0.1;
    private const long VramWorthSending = 16L << 20;

    private sealed class State
    {
        public required string Name;
        public int Processes;
        public double CpuNow, Cpu, CpuMinute, GpuMinute, Gone;
        public long Vram;
        public readonly double[] EnginesNow = new double[GpuEngines.Kinds];
        public readonly double[] Engines = new double[GpuEngines.Kinds];
        public bool Primed, UsedCard;
    }

    /// <summary>One dashboard window, by process id: steadied exactly as the programs are, so the footer and the panel say the same.</summary>
    private sealed class Window
    {
        public double Cpu;
        public long WorkingSet;
        public readonly double[] Engines = new double[GpuEngines.Kinds];
        public bool Primed, Seen;
    }

    private readonly Dictionary<int, Window> _windows = [];
    private readonly Dictionary<string, State> _programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<State> _ranked = [];
    private readonly HashSet<State> _chosen = [];
    private readonly double[] _engines = new double[GpuEngines.Kinds], _enginesMinute = new double[GpuEngines.Kinds];
    private double _cpuPrograms, _cpuProgramsMinute, _cpuMinute, _watched;
    private bool _primed;

    /// <summary>
    /// What each open dashboard window uses, from the same pass and steadied over the same few seconds as
    /// <see cref="UseInfo.Programs"/>: with one window open, its figures here are the figures of the
    /// "PcTuner" row in the panels. The graphics figure is its busiest engine, as for every program.
    /// </summary>
    public List<OwnWindow> Windows { get; private set; } = [];

    /// <param name="all">Every running process, before the list is cut down.</param>
    /// <param name="cpuTotal">The processor as a whole, in percent.</param>
    /// <param name="foregroundPid">The process whose window is in front, or 0.</param>
    public UseInfo Observe(List<ProcessInfo> all, double cpuTotal, int foregroundPid, double elapsedSeconds)
    {
        double elapsed = Math.Max(0, elapsedSeconds);
        foreach (var state in _programs.Values)
        {
            state.Processes = 0;
            state.CpuNow = 0;
            state.Vram = 0;
            Array.Clear(state.EnginesNow);
        }

        double now = _primed ? Weight(elapsed, NowSeconds) : 1, minute = _primed ? Weight(elapsed, MinuteSeconds) : 1;
        foreach (var window in _windows.Values) window.Seen = false;
        string foreground = "";
        foreach (var p in all)
        {
            if (!_programs.TryGetValue(p.Name, out var state)) _programs[p.Name] = state = new State { Name = p.Name };
            state.Processes++;
            state.CpuNow += p.CpuPercent;
            state.Vram += p.VramBytes;
            if (p.GpuEngines is { } engines)
            {
                state.UsedCard = true;
                for (int k = 0; k < engines.Length && k < GpuEngines.Kinds; k++) state.EnginesNow[k] += engines[k];
            }
            if (p.Pid == foregroundPid && foregroundPid != 0) foreground = p.Name;
            if (p.Name.Equals(SelfInfo.DashboardName, StringComparison.OrdinalIgnoreCase)) ObserveWindow(p, now);
        }
        Windows = [];
        foreach (var (pid, window) in _windows)
        {
            if (!window.Seen) _windows.Remove(pid); // closed; a process id used again starts afresh
            else Windows.Add(new OwnWindow { Pid = pid, CpuPercent = Math.Round(window.Cpu, 2), GpuPercent = Math.Round(Busiest(window.Engines), 2), WorkingSetBytes = window.WorkingSet });
        }
        Windows.Sort((a, b) => a.Pid.CompareTo(b.Pid));

        double cpuPrograms = 0;
        Span<double> totals = stackalloc double[GpuEngines.Kinds];
        List<string>? forget = null;
        foreach (var state in _programs.Values)
        {
            // One program's processes on several engines of a kind, or on two graphics cards, can add up to
            // more than the whole of it. A share of an engine is never said to be over 100%.
            for (int k = 0; k < GpuEngines.Kinds; k++) state.EnginesNow[k] = Math.Min(100, state.EnginesNow[k]);
            // A program seen for the first time starts at what it reads, not at zero climbing up.
            double mine = state.Primed ? now : 1, mineMinute = state.Primed ? minute : 1;
            state.Primed = true;
            state.Cpu += mine * (state.CpuNow - state.Cpu);
            state.CpuMinute += mineMinute * (state.CpuNow - state.CpuMinute);
            cpuPrograms += state.CpuNow;
            if (state.UsedCard)
            {
                double busiest = 0;
                for (int k = 0; k < GpuEngines.Kinds; k++)
                {
                    state.Engines[k] += mine * (state.EnginesNow[k] - state.Engines[k]);
                    totals[k] += state.EnginesNow[k];
                    busiest = Math.Max(busiest, state.EnginesNow[k]);
                }
                state.GpuMinute += mineMinute * (busiest - state.GpuMinute);
            }

            state.Gone = state.Processes == 0 ? state.Gone + elapsed : 0;
            if (state.Gone > ForgetSeconds) (forget ??= []).Add(state.Name);
        }
        if (forget is not null)
            foreach (string name in forget) _programs.Remove(name);

        _cpuPrograms += now * (cpuPrograms - _cpuPrograms);
        _cpuProgramsMinute += minute * (cpuPrograms - _cpuProgramsMinute);
        _cpuMinute += minute * (cpuTotal - _cpuMinute);
        bool cardUsed = false;
        for (int k = 0; k < GpuEngines.Kinds; k++)
        {
            totals[k] = Math.Min(100, totals[k]);
            _engines[k] += now * (totals[k] - _engines[k]);
            _enginesMinute[k] += minute * (totals[k] - _enginesMinute[k]);
            cardUsed |= _enginesMinute[k] >= 0.005 || _engines[k] >= 0.005;
        }
        _primed = true;
        _watched = Math.Min(60, _watched + elapsed);

        var info = new UseInfo
        {
            GpuEngines = cardUsed ? Rounded(_engines) : [], GpuEnginesMinute = cardUsed ? Rounded(_enginesMinute) : [],
            CpuPrograms = Math.Round(_cpuPrograms, 2), CpuProgramsMinute = Math.Round(_cpuProgramsMinute, 2), CpuMinute = Math.Round(_cpuMinute, 2),
            Foreground = foreground, MinuteSeconds = Math.Round(_watched),
        };

        _chosen.Clear();
        Choose(s => Math.Max(s.Cpu, s.CpuMinute), CpuWorthSending);
        Choose(s => Math.Max(Busiest(s.Engines), s.GpuMinute), GpuWorthSending);
        Choose(s => s.Vram, VramWorthSending);
        if (foreground.Length > 0 && _programs.TryGetValue(foreground, out var front)) _chosen.Add(front);
        foreach (var state in _chosen)
        {
            bool card = state.UsedCard && (Busiest(state.Engines) >= 0.005 || state.GpuMinute >= 0.005);
            info.Programs.Add(new ProgramShare
            {
                Name = state.Name, Processes = state.Processes, Cpu = Math.Round(state.Cpu, 2), CpuMinute = Math.Round(state.CpuMinute, 2),
                Engines = card ? Rounded(state.Engines) : null, GpuMinute = card ? Math.Round(state.GpuMinute, 2) : 0, VramBytes = state.Vram,
            });
        }
        return info;
    }

    private void ObserveWindow(ProcessInfo p, double now)
    {
        if (!_windows.TryGetValue(p.Pid, out var window)) _windows[p.Pid] = window = new Window();
        double mine = window.Primed ? now : 1;
        window.Primed = window.Seen = true;
        window.Cpu += mine * (p.CpuPercent - window.Cpu);
        window.WorkingSet = p.WorkingSetBytes;
        for (int k = 0; k < GpuEngines.Kinds; k++)
            window.Engines[k] += mine * (Math.Min(100, GpuEngines.At(p.GpuEngines, k)) - window.Engines[k]);
    }

    private void Choose(Func<State, double> by, double atLeast)
    {
        _ranked.Clear();
        foreach (var state in _programs.Values)
            if (by(state) >= atLeast) _ranked.Add(state);
        _ranked.Sort((a, b) => by(b).CompareTo(by(a)));
        for (int i = 0; i < _ranked.Count && i < PerAxis; i++) _chosen.Add(_ranked[i]);
    }

    private static double Weight(double elapsed, double seconds) => 1 - Math.Exp(-elapsed / seconds);

    private static double Busiest(double[] engines)
    {
        double most = 0;
        foreach (double value in engines) most = Math.Max(most, value);
        return most;
    }

    private static double[] Rounded(double[] values)
    {
        var copy = new double[values.Length];
        for (int i = 0; i < values.Length; i++) copy[i] = Math.Round(values[i], 2);
        return copy;
    }
}
