namespace PcTuner.Core.Health;

/// <summary>
/// Catches the leaks that take days: a few handles or a few hundred kilobytes a minute, far too slow for the
/// half-hour checks. Each process is noted every quarter of an hour, and one that has grown in nearly every
/// step for hours, without once giving any back, is reported. The app in front is left alone: it is doing
/// what the user asked.
/// </summary>
public sealed class SlowLeak
{
    public const int StepMinutes = 15;
    private const int Slots = 49;               // twelve hours
    private const int MinSteps = 12;            // three hours before anything is said
    private const int MaxFlatSteps = 2;         // steps allowed without growth over the window
    private const int HandlesMin = 1500;        // in the window
    private const long BytesMin = 48L << 20;
    private const double GrowthMin = 0.1;       // and by this share of what it held at the start

    private sealed class Track
    {
        public required string Name;
        public required long Created;
        public readonly List<(int Handles, long Bytes, bool Attended)> Steps = [];
        public int LastStep;
    }

    private readonly Dictionary<int, Track> _tracks = [];
    private double _seconds;
    private int _step;
    private HashSet<int> _attended = [];

    /// <summary>Feeds one sample. Returns findings only on the sample that completes a quarter of an hour.</summary>
    public List<Sighting> Observe(List<ProcessInfo> all, double elapsedSeconds, int foregroundPid, int primaryPid, DateTimeOffset now)
    {
        if (foregroundPid != 0) _attended.Add(foregroundPid);
        if (primaryPid != 0) _attended.Add(primaryPid);
        _seconds += elapsedSeconds;
        if (_seconds < StepMinutes * 60) return [];
        _seconds = 0;
        _step++;

        var found = new List<Sighting>();
        foreach (var p in all)
        {
            if (!_tracks.TryGetValue(p.Pid, out var t) || t.Created != p.CreateTime)
                _tracks[p.Pid] = t = new Track { Name = p.Name, Created = p.CreateTime };
            t.LastStep = _step;
            t.Steps.Add((p.Handles, p.PrivateBytes, _attended.Contains(p.Pid)));
            if (t.Steps.Count > Slots) t.Steps.RemoveAt(0);

            // The kernel's own bookkeeping is not an app's leak.
            if (p.Name is "System" or "Registry" or "Memory Compression" or "Secure System") continue;
            if (Judge(t, now) is { } s) found.Add(s);
        }
        foreach (var gone in _tracks.Where(x => x.Value.LastStep < _step).Select(x => x.Key).ToList()) _tracks.Remove(gone);
        _attended = [];
        return found;
    }

    private static Sighting? Judge(Track t, DateTimeOffset now)
    {
        if (t.Steps.Count <= MinSteps) return null;
        var window = t.Steps.TakeLast(MinSteps + 1).ToList();
        if (window.Any(s => s.Attended)) return null;

        double hours = MinSteps * StepMinutes / 60.0;
        var handles = window.ConvertAll(s => (double)s.Handles);
        if (Climbs(handles, HandlesMin))
        {
            int grew = (int)(handles[^1] - handles[0]);
            return new Sighting($"leak-handles:{t.Name}", Severity.Warning, $"{t.Name} keeps opening things without closing them",
                $"It gained {grew:N0} handles in {hours:0} hours (about {grew / (hours * 60):0} a minute) and now holds {handles[^1]:N0}.",
                "It is a slow leak. Restarting the program or its service resets it; only an update fixes it. Note when it starts and stops climbing: that is often the clue to what sets it off.",
                "watching processes", now, Program: t.Name, Offence: Store.OffenceKind.HandleLeak);
        }

        var bytes = window.ConvertAll(s => (double)s.Bytes);
        if (!Climbs(bytes, BytesMin)) return null;
        double mb = (bytes[^1] - bytes[0]) / (1 << 20);
        return new Sighting($"leak-memory:{t.Name}", Severity.Info, $"{t.Name} is slowly using more and more memory",
            $"It gained {mb:N0} MB in {hours:0} hours ({mb / (hours * 60):0.00} MB a minute, about {mb / hours * 24 / 1024:0.0} GB a day) and now holds {bytes[^1] / (1 << 20):N0} MB.",
            "It has not given any of it back. Restarting the program resets it; check for an update.", "watching processes", now,
            Program: t.Name, Offence: Store.OffenceKind.MemoryLeak);
    }

    /// <summary>Grew enough, in nearly every step, and never gave a meaningful part back.</summary>
    private static bool Climbs(List<double> v, double atLeast)
    {
        double grew = v[^1] - v[0];
        if (grew < atLeast || grew < v[0] * GrowthMin) return false;

        double step = grew / (v.Count - 1);
        int flat = 0;
        for (int i = 1; i < v.Count; i++)
        {
            double d = v[i] - v[i - 1];
            if (d < -step) return false; // gave back more than a step's worth: not a one-way leak
            if (d < step * 0.25) flat++;
        }
        return flat <= MaxFlatSteps;
    }
}
