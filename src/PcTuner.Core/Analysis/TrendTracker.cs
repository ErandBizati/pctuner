namespace PcTuner.Core.Analysis;

/// <summary>What the long-term checks currently see. Rebuilt at each checkpoint; empty until there is enough history.</summary>
public sealed class TrendReport
{
    public static readonly TrendReport Empty = new();

    public List<Writer> Writers { get; init; } = [];
    public List<CpuHog> CpuHogs { get; init; } = [];
    public List<GpuHog> GpuHogs { get; init; } = [];
    public List<MemoryGrowth> MemoryGrowers { get; init; } = [];
    public List<HandleUse> HandleHogs { get; init; } = [];

    /// <param name="ActiveMinutes">Minutes within the window in which it wrote a meaningful amount.</param>
    /// <param name="DiskBytes">What the physical disks recorded as written over the same window.</param>
    public sealed record Writer(string Name, double Bytes, int Minutes, int ActiveMinutes, double DiskBytes);
    public sealed record CpuHog(string Name, double PercentOfOneCore, int Minutes);
    public sealed record GpuHog(string Name, double Percent, int Minutes);
    public sealed record MemoryGrowth(string Name, long FromBytes, long ToBytes, int Minutes);
    /// <param name="Growth">Handles gained over the window, or 0 when it is flagged for its total alone.</param>
    public sealed record HandleUse(string Name, int Handles, int Growth, int Minutes);
}

/// <summary>
/// Watches every process over minutes rather than seconds, for problems a top-consumers list never shows:
/// something writing steadily, memory or handles that only ever grow, a process spinning in the background.
///
/// It runs on the full process list, before the collector trims it. State is compact: one bucket per
/// minute per program for the things that add up (bytes written, CPU time), and one checkpoint per minute
/// per process for the things that are levels (memory, handles). It can only judge what it has watched,
/// so nothing is reported until a check has its full window of history.
/// </summary>
public sealed class TrendTracker
{
    private sealed class Program
    {
        public required double[] WriteBytes;
        public required double[] GpuPercentSeconds;
        public required bool[] Attended; // in front, or the primary app, at some point in that minute
        public int LastActiveMinute;
    }

    private sealed class Process
    {
        public required string Name;
        public required long CreateTime;
        public required long[] PrivateBytes;
        public required int[] Handles;
        public required double[] CpuSeconds;
        public required bool[] Attended;
        public int Checkpoints;
        public int LastSeenMinute;
    }

    /// <summary>History is kept in one-minute steps; every window in the settings is a number of these.</summary>
    private const int CheckpointSeconds = 60;

    private readonly RuleSettings _settings;
    private readonly int _slots;
    private readonly Dictionary<string, Program> _programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, Process> _processes = [];
    private readonly double[] _diskWriteBytes;
    private readonly bool[] _primaryPresent;
    private double _secondsIntoMinute;
    private int _minute; // completed checkpoints so far

    public TrendTracker(RuleSettings settings)
    {
        _settings = settings;
        _slots = Math.Max(Math.Max(settings.WriterWindowMinutes, settings.HogWindowMinutes), settings.GrowthWindowMinutes) + 1;
        _diskWriteBytes = new double[_slots];
        _primaryPresent = new bool[_slots];
    }

    public TrendReport Report { get; private set; } = TrendReport.Empty;

    /// <summary>Minutes of history so far, and how many the slowest check needs.</summary>
    public double WatchedMinutes => _minute * CheckpointSeconds / 60.0;
    public double NeededMinutes => (_slots - 1) * CheckpointSeconds / 60.0;

    /// <param name="all">Every running process, untrimmed.</param>
    public void Observe(List<ProcessInfo> all, double elapsedSeconds, int foregroundPid, int primaryPid, double diskWriteBytesPerSec)
    {
        if (elapsedSeconds <= 0) return;

        int slot = _minute % _slots;
        _diskWriteBytes[slot] += diskWriteBytesPerSec * elapsedSeconds;
        if (primaryPid != 0) _primaryPresent[slot] = true;

        foreach (var info in all)
        {
            bool attended = info.Pid == foregroundPid || info.Pid == primaryPid;

            if (!_programs.TryGetValue(info.Name, out var program))
            {
                _programs[info.Name] = program = new Program
                {
                    WriteBytes = new double[_slots], GpuPercentSeconds = new double[_slots], Attended = new bool[_slots],
                };
            }
            program.WriteBytes[slot] += info.WriteBytesPerSec * elapsedSeconds;
            program.GpuPercentSeconds[slot] += info.GpuPercent * elapsedSeconds;
            program.Attended[slot] |= attended;
            program.LastActiveMinute = _minute;

            // Pids are reused, so a different create time means a different process under the same number.
            if (!_processes.TryGetValue(info.Pid, out var process) || process.CreateTime != info.CreateTime)
            {
                _processes[info.Pid] = process = new Process
                {
                    Name = info.Name, CreateTime = info.CreateTime,
                    PrivateBytes = new long[_slots], Handles = new int[_slots],
                    CpuSeconds = new double[_slots], Attended = new bool[_slots],
                };
            }
            process.CpuSeconds[slot] += info.CpuPercent / 100 * Environment.ProcessorCount * elapsedSeconds;
            process.Attended[slot] |= attended;
            process.LastSeenMinute = _minute;
            // Overwritten every tick, so at the checkpoint the slot holds the level at the end of the minute.
            process.PrivateBytes[slot] = info.PrivateBytes;
            process.Handles[slot] = info.Handles;
        }

        _secondsIntoMinute += elapsedSeconds;
        if (_secondsIntoMinute >= CheckpointSeconds) Checkpoint();
    }

    private void Checkpoint()
    {
        _secondsIntoMinute = 0;
        foreach (var process in _processes.Values)
            if (process.LastSeenMinute == _minute) process.Checkpoints++;
        _minute++;

        Report = new TrendReport
        {
            Writers = FindWriters(),
            CpuHogs = FindCpuHogs(),
            GpuHogs = FindGpuHogs(),
            MemoryGrowers = FindMemoryGrowers(),
            HandleHogs = FindHandleHogs(),
        };

        // Forget what has gone, then clear the slot the next minute will reuse.
        foreach (var gone in _processes.Where(p => p.Value.LastSeenMinute < _minute - 1).Select(p => p.Key).ToList())
            _processes.Remove(gone);
        foreach (var idle in _programs.Where(p => p.Value.LastActiveMinute < _minute - _slots).Select(p => p.Key).ToList())
            _programs.Remove(idle);

        int next = _minute % _slots;
        _diskWriteBytes[next] = 0;
        _primaryPresent[next] = false;
        foreach (var program in _programs.Values)
        {
            program.WriteBytes[next] = 0;
            program.GpuPercentSeconds[next] = 0;
            program.Attended[next] = false;
        }
        foreach (var process in _processes.Values)
        {
            process.CpuSeconds[next] = 0;
            process.Attended[next] = false;
        }
    }

    /// <summary>The ring slots for the last <paramref name="minutes"/> completed minutes, oldest first.</summary>
    private IEnumerable<int> Window(int minutes)
    {
        for (int m = _minute - minutes; m < _minute; m++) yield return m % _slots;
    }

    private bool Ignored(string name) => _settings.TrendIgnore.Contains(name, StringComparer.OrdinalIgnoreCase);

    private List<TrendReport.Writer> FindWriters()
    {
        int minutes = _settings.WriterWindowMinutes;
        if (_minute < minutes) return [];

        double secondsPerSlot = CheckpointSeconds;
        double threshold = _settings.WriterMinMbPerSec * (1 << 20) * secondsPerSlot * minutes;
        double diskBytes = Window(minutes).Sum(s => _diskWriteBytes[s]);

        var found = new List<TrendReport.Writer>();
        foreach (var (name, program) in _programs)
        {
            if (Ignored(name)) continue;
            double bytes = Window(minutes).Sum(s => program.WriteBytes[s]);
            if (bytes < threshold) continue;

            // "Constantly" means in most minutes. A one-off burst (an install, a download, a backup finishing)
            // can beat the average on its own, and is not what this check is for.
            int active = Window(minutes).Count(s => program.WriteBytes[s] >= threshold / minutes / 4);
            if (active < minutes * 0.8) continue;

            // The per-process figure counts pipes and sockets too. Only call it disk writing when the disks
            // themselves recorded at least half that much.
            if (diskBytes < bytes / 2) continue;

            found.Add(new TrendReport.Writer(name, bytes, minutes, active, diskBytes));
        }
        return [.. found.OrderByDescending(w => w.Bytes)];
    }

    private List<TrendReport.CpuHog> FindCpuHogs()
    {
        int minutes = _settings.HogWindowMinutes;
        // While a game runs, what else is using the CPU is already covered by its own finding, and ordinary
        // companions (voice chat, a launcher, a browser) are busy for good reason.
        if (_minute < minutes || Window(minutes).Any(s => _primaryPresent[s])) return [];

        double secondsPerSlot = CheckpointSeconds;
        var found = new List<TrendReport.CpuHog>();
        // Judged one process at a time, not summed by name: many small processes sharing a name (a browser's
        // tabs, the dozens of svchost.exe) add up to a core between them without any one of them being stuck.
        foreach (var process in _processes.Values)
        {
            if (process.Checkpoints < minutes || process.LastSeenMinute < _minute - 1 || Ignored(process.Name)
                || Window(minutes).Any(s => process.Attended[s])) continue;

            double share = 100 * Window(minutes).Sum(s => process.CpuSeconds[s]) / (secondsPerSlot * minutes);
            // Busy in every minute, not one long burst: an antivirus scan or an update finishes and stops.
            bool steady = Window(minutes).All(s => 100 * process.CpuSeconds[s] / secondsPerSlot >= _settings.HogMinPercentOfOneCore / 2);
            if (share >= _settings.HogMinPercentOfOneCore && steady)
                found.Add(new TrendReport.CpuHog(process.Name, share, minutes));
        }
        return [.. found.OrderByDescending(h => h.PercentOfOneCore)];
    }

    private List<TrendReport.GpuHog> FindGpuHogs()
    {
        int minutes = _settings.HogWindowMinutes;
        // While a game runs, background GPU use is already covered by its own finding.
        if (_minute < minutes || Window(minutes).Any(s => _primaryPresent[s])) return [];

        double secondsPerSlot = CheckpointSeconds;
        var found = new List<TrendReport.GpuHog>();
        foreach (var (name, program) in _programs)
        {
            if (Ignored(name) || _settings.NeverBackground.Contains(name, StringComparer.OrdinalIgnoreCase)
                || Window(minutes).Any(s => program.Attended[s])) continue;

            double percent = Window(minutes).Sum(s => program.GpuPercentSeconds[s]) / (secondsPerSlot * minutes);
            bool steady = Window(minutes).All(s => program.GpuPercentSeconds[s] / secondsPerSlot >= _settings.HogGpuMinPercent / 2);
            if (percent >= _settings.HogGpuMinPercent && steady)
                found.Add(new TrendReport.GpuHog(name, percent, minutes));
        }
        return [.. found.OrderByDescending(h => h.Percent)];
    }

    private List<TrendReport.MemoryGrowth> FindMemoryGrowers()
    {
        int minutes = _settings.GrowthWindowMinutes;
        var found = new List<TrendReport.MemoryGrowth>();
        foreach (var process in _processes.Values)
        {
            // A game loading levels grows for good reasons; so does whatever the user is actively working in.
            if (process.Checkpoints <= minutes || Ignored(process.Name)
                || Window(minutes + 1).Any(s => process.Attended[s])) continue;

            var series = Window(minutes + 1).Select(s => (double)process.PrivateBytes[s]).ToArray();
            if (GrowsSteadily(series, _settings.GrowthMinMb * (1 << 20)))
                found.Add(new TrendReport.MemoryGrowth(process.Name, (long)series[0], (long)series[^1], minutes));
        }
        return [.. found.OrderByDescending(g => g.ToBytes - g.FromBytes)];
    }

    private List<TrendReport.HandleUse> FindHandleHogs()
    {
        int minutes = _settings.GrowthWindowMinutes;
        int latest = (_minute - 1) % _slots;
        var found = new List<TrendReport.HandleUse>();
        foreach (var process in _processes.Values)
        {
            if (Ignored(process.Name) || process.LastSeenMinute < _minute - 1) continue;

            int handles = process.Handles[latest];
            int growth = 0;
            if (process.Checkpoints > minutes)
            {
                var series = Window(minutes + 1).Select(s => (double)process.Handles[s]).ToArray();
                if (GrowsSteadily(series, _settings.HandleGrowthMin)) growth = (int)(series[^1] - series[0]);
            }

            // A very large total needs no history to be worth showing; steady growth needs the window.
            if (handles >= _settings.HandleCountHigh || growth > 0)
                found.Add(new TrendReport.HandleUse(process.Name, handles, growth, minutes));
        }
        return [.. found.OrderByDescending(h => h.Handles)];
    }

    /// <summary>
    /// True for the shape of a leak: the series ends well above where it started, never gives much back, and
    /// is still climbing in every third of the window. That rules out the three innocent shapes: a level
    /// load (no growth), a start-up ramp that plateaus (flat final third), and a garbage-collected sawtooth
    /// (large drops).
    /// </summary>
    internal static bool GrowsSteadily(double[] series, double minimumGrowth)
    {
        double growth = series[^1] - series[0];
        if (growth < minimumGrowth) return false;

        for (int i = 1; i < series.Length; i++)
            if (series[i - 1] - series[i] > growth * 0.2) return false;

        int third = (series.Length - 1) / 3;
        if (third < 1) return true;
        return series[third] - series[0] >= growth * 0.1
               && series[2 * third] - series[third] >= growth * 0.1
               && series[^1] - series[2 * third] >= growth * 0.1;
    }
}
