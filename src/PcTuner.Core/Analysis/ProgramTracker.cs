namespace PcTuner.Core.Analysis;

/// <summary>
/// Adds the process list up by program once a sample, and remembers how much each program held minute by
/// minute, so the memory view can say what is growing. Like the other long-term checks it can only say what
/// changed while it was watching.
/// </summary>
public sealed class ProgramTracker
{
    public const int Published = 20;
    public const int ProcessesPerProgram = 6;
    public const int ChangeWindowMinutes = 10;

    private const int Slots = ChangeWindowMinutes + 1; // the minute in progress, and the ten before it
    private const double SmoothingSeconds = 5;

    private sealed class History
    {
        public readonly long[] Commit = new long[Slots];
        public required int Started; // the first minute it was seen
        public double Cpu, Gpu, Read, Write;
        public bool Smoothed;
        public int LastSeen;
    }

    private readonly Dictionary<string, History> _history = new(StringComparer.OrdinalIgnoreCase);
    private double _secondsIntoMinute;
    private int _minute;

    /// <summary>Returns the programs holding the most commit, largest first.</summary>
    /// <param name="all">Every running process.</param>
    public List<ProgramUse> Observe(List<ProcessInfo> all, double elapsedSeconds)
    {
        if (elapsedSeconds > 0) _secondsIntoMinute += elapsedSeconds;
        while (_secondsIntoMinute >= 60)
        {
            _secondsIntoMinute -= 60;
            _minute++;
            // A program's new minute starts from what it held at the end of the last one.
            foreach (var h in _history.Values) h.Commit[_minute % Slots] = h.Commit[(_minute - 1) % Slots];
        }

        var result = new List<ProgramUse>();
        foreach (var group in all.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
        {
            var use = new ProgramUse { Name = group.Key };
            double cpu = 0, gpu = 0, read = 0, write = 0;
            foreach (var p in group)
            {
                use.Processes++;
                use.PrivateBytes += p.PrivateBytes;
                use.WorkingSetBytes += p.WorkingSetBytes;
                use.Handles += p.Handles;
                use.VramBytes += p.VramBytes;
                cpu += p.CpuPercent;
                gpu += p.GpuPercent;
                read += p.ReadBytesPerSec;
                write += p.WriteBytesPerSec;
            }

            if (!_history.TryGetValue(group.Key, out var h))
                _history[group.Key] = h = new History { Started = _minute };
            h.Commit[_minute % Slots] = use.PrivateBytes;
            h.LastSeen = _minute;

            // The first reading is taken as it stands; after that each moves part of the way towards the
            // newest, so a figure that jumps about every second can still be read.
            double weight = h.Smoothed ? 1 - Math.Exp(-Math.Max(0, elapsedSeconds) / SmoothingSeconds) : 1;
            h.Smoothed = true;
            use.CpuPercent = h.Cpu += weight * (cpu - h.Cpu);
            use.GpuPercent = h.Gpu += weight * (gpu - h.Gpu);
            use.ReadBytesPerSec = h.Read += weight * (read - h.Read);
            use.WriteBytesPerSec = h.Write += weight * (write - h.Write);

            int back = Math.Min(_minute - h.Started, ChangeWindowMinutes);
            if (back > 0)
            {
                use.ChangeMinutes = back;
                use.ChangeBytes = use.PrivateBytes - h.Commit[(_minute - back) % Slots];
            }
            result.Add(use);
        }

        foreach (var gone in _history.Where(x => x.Value.LastSeen < _minute - ChangeWindowMinutes).Select(x => x.Key).ToList())
            _history.Remove(gone);

        result = [.. result.OrderByDescending(u => u.PrivateBytes).Take(Published)];
        foreach (var use in result)
        {
            use.Largest = [.. all.Where(p => p.Name.Equals(use.Name, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.PrivateBytes).Take(ProcessesPerProgram)
                .Select(p => new ProcessPart
                {
                    Pid = p.Pid, PrivateBytes = p.PrivateBytes, WorkingSetBytes = p.WorkingSetBytes,
                    CpuPercent = p.CpuPercent, Handles = p.Handles,
                })];
        }
        return result;
    }
}
