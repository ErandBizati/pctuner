using System.Globalization;
using PcTuner.Core.Store;

namespace PcTuner.Core.Spikes;

/// <summary>
/// The spikes seen in the last week, kept across restarts in <c>spikes.json</c>. The collector is its only
/// writer. Repeats of the same cause within a minute are one entry with a count. It records what was measured,
/// never what a program intended. Safe to use from several threads.
/// </summary>
public sealed class SpikeJournal
{
    public const int Schema = 1;
    public const int MaxEntries = 300;
    /// <summary>How many entries go to the dashboard, newest first.</summary>
    public const int MaxSent = 60;
    public const int MaxPrograms = 5;
    public const int MaxIndexes = 64;
    public static readonly TimeSpan Keep = TimeSpan.FromDays(7);
    /// <summary>A spike of the same cause starting within this long of the last one joins its entry.</summary>
    public static readonly TimeSpan MergeWithin = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(1);

    private sealed class Stored
    {
        public List<SpikeEntry> Entries { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly SafeFile<Stored>? _file;
    private readonly List<SpikeEntry> _entries = []; // oldest first
    private DateTimeOffset _lastSave;
    private bool _changed;

    /// <summary>Grows whenever an entry is added, merged or dropped.</summary>
    public int Version { get; private set; }

    public LoadOutcome LoadOutcome { get; } = LoadOutcome.Missing;

    public static string DefaultPath => DataFolder.PathOf("spikes.json");

    /// <param name="path">Where it is kept. Null keeps it in memory only (tests, a one-off dump).</param>
    /// <param name="clock">Only used to drop what is past its keep time when the file is read.</param>
    public SpikeJournal(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        if (path is null) return;
        _file = new SafeFile<Stored>(path, Schema);
        var stored = _file.Load();
        LoadOutcome = _file.LastLoad;
        if (stored is null) return;
        try
        {
            Restore(stored, (clock ?? (() => DateTimeOffset.Now))());
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            Log.Warn($"the spike journal could not be used and is started afresh: {e.Message}");
            _entries.Clear();
        }
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>Records one finished spike, joining it to a recent entry of the same cause when there is one.</summary>
    public void Add(SpikeEntry spike)
    {
        Clean(spike);
        lock (_gate)
        {
            var into = FindSame(spike);
            if (into is null)
            {
                _entries.Add(spike);
                // Spikes are added in the order they end, which is nearly the order they start.
                if (_entries.Count > 1 && _entries[^2].At > spike.At) _entries.Sort((a, b) => a.At.CompareTo(b.At));
            }
            else Merge(into, spike);
            Prune(spike.LastAt);
            _changed = true;
            Version++;
        }
    }

    /// <summary>The cause an entry is merged by: the kind of reading and the program that explains it, if any.</summary>
    private static string Cause(SpikeEntry e) => e.Explained && e.Programs.Count > 0 ? e.Programs[0].Name : "";

    private SpikeEntry? FindSame(SpikeEntry spike)
    {
        string cause = Cause(spike);
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var e = _entries[i];
            // Not stopped at the first entry too old: a merged entry can have started early and repeated late.
            // At most 300 entries, once per spike.
            if ((spike.At - e.LastAt).Duration() > MergeWithin) continue;
            if (e.Signal == spike.Signal && e.FocusRose == spike.FocusRose && string.Equals(Cause(e), cause, StringComparison.OrdinalIgnoreCase)) return e;
        }
        return null;
    }

    private static void Merge(SpikeEntry into, SpikeEntry spike)
    {
        into.Times += spike.Times;
        if (spike.At < into.At) into.At = spike.At;
        if (spike.LastAt > into.LastAt) into.LastAt = spike.LastAt;
        into.Seconds = Math.Max(into.Seconds, spike.Seconds);
        foreach (int i in spike.Indexes)
            if (into.Indexes.Count < MaxIndexes && !into.Indexes.Contains(i)) into.Indexes.Add(i);
        // The highest of them is the one described.
        if (spike.Peak > into.Peak)
        {
            into.Peak = spike.Peak;
            into.Baseline = spike.Baseline;
            into.Index = spike.Index;
            into.Units = spike.Units;
            into.Programs = spike.Programs;
            into.Explained = spike.Explained;
            into.DriversPeak = spike.DriversPeak;
            into.DriversBaseline = spike.DriversBaseline;
            into.DriversRose = spike.DriversRose;
        }
    }

    private void Prune(DateTimeOffset now)
    {
        var oldest = now - Keep;
        int old = 0;
        while (old < _entries.Count && _entries[old].LastAt < oldest) old++;
        if (_entries.Count - old > MaxEntries) old = _entries.Count - MaxEntries;
        if (old > 0) _entries.RemoveRange(0, old);
    }

    /// <summary>
    /// How many spikes of the processor or the graphics card in the window a program explained while it was in
    /// the background (neither in focus nor newly started). Core spikes are left out: a program is tied to one
    /// only by time. So are spikes in which the app in front rose too. Used to put repeated background bursts on the program's record.
    /// </summary>
    public int BackgroundLed(string program, DateTimeOffset since)
    {
        int count = 0;
        lock (_gate)
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                var e = _entries[i];
                if (e.LastAt < since || e.Signal == SpikeSignal.Core || e.FocusRose) continue;
                if (e.Explained && e.Programs.Count > 0 && e.Programs[0].Background
                    && string.Equals(e.Programs[0].Name, program, StringComparison.OrdinalIgnoreCase))
                    count += e.Times;
            }
        }
        return count;
    }

    // --- the dashboard's copy ---

    public SpikeInfo Report(DateTimeOffset now, int max = MaxSent)
    {
        lock (_gate)
        {
            Prune(now);
            var info = new SpikeInfo { Kept = _entries.Count, Since = _entries.Count > 0 ? _entries.Min(e => e.At) : default };
            foreach (var e in _entries.OrderByDescending(e => e.LastAt).Take(Math.Max(0, max)))
            {
                var copy = Copy(e);
                copy.Explanation = Explain(copy);
                info.Spikes.Add(copy);
            }
            return info;
        }
    }

    private static string N(double value, string format = "0") => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// One sentence from the facts: what rose, from what to what, for how long, and whose use rose with it.
    /// It names programs only for what was measured, and for a core spike says that Windows cannot tie a
    /// program to a core.
    /// </summary>
    public static string Explain(SpikeEntry e)
    {
        string what = e.Signal switch
        {
            SpikeSignal.Core => $"Logical processor {e.Index}",
            SpikeSignal.Gpu => e.Units > 1 ? $"Graphics card {e.Index}" : "The graphics card",
            _ => "The processor",
        };
        string length = e.Seconds < 1.5 ? "for about a second" : $"for {N(e.Seconds)} s";
        string head = $"{what} went from {N(e.Baseline)}% to {N(e.Peak)}% {length}";

        string drivers = e.DriversPeak is not { } peak ? ""
            : e.DriversRose ? $"; drivers (DPC and interrupts) rose to {N(peak, "0.#")}% of the processor"
            : $"; drivers took {N(peak, "0.#")}%";

        string Rise(SpikeProgram p) => e.Signal == SpikeSignal.Core
            ? $"{N(p.Rise * Math.Max(1, e.Units))}% of one core"
            : $"{N(p.Rise)} points";
        string Tag(SpikeProgram p) => p.NewlyStarted ? ", just started," : p.StartedByFocus ? ", started by the app in front,"
            : p.InFocus ? ", the app in front,"
            : e.FocusRose ? ", in the background while the app in front also rose," : ", in the background,";

        if (e.Signal == SpikeSignal.Core)
        {
            const string NoCore = "; Windows does not say which program ran on that core";
            if (e.Programs.Count == 0) return $"{head}{NoCore}, and no program's use rose at the same moment{drivers}.";
            var lead = e.Programs[0];
            if (e.Explained) return $"{head}{NoCore}, but at the same moment {lead.Name}{Tag(lead)} rose by {Rise(lead)}{drivers}.";
            return $"{head}{NoCore}; at the same moment the largest rise was {lead.Name}, {Rise(lead)}, less than half of it{drivers}.";
        }

        string cards = e.Signal == SpikeSignal.Gpu && e.Units > 1 ? "; Windows does not say which card a program used" : "";
        if (e.Programs.Count == 0) return $"{head}; no program's use rose at the same moment{drivers}{cards}.";
        var first = e.Programs[0];
        if (e.Explained)
            return $"{head}; {first.Name}{Tag(first)} rose by {Rise(first)} at the same moment, about {N(Math.Min(1, first.Share) * 100)}% of the rise{drivers}{cards}.";
        return $"{head}; no program accounts for most of it (the largest rise was {first.Name}, {Rise(first)}){drivers}{cards}.";
    }

    // --- the file ---

    /// <summary>
    /// Writes the journal if anything changed, at most once a minute; <paramref name="force"/> writes now
    /// (shutdown). A failure is logged and tried again a minute later.
    /// </summary>
    public void Save(DateTimeOffset now, bool force = false)
    {
        Stored copy;
        lock (_gate)
        {
            if (_file is null || _file.Newer || !_changed) return;
            if (!force && (now - _lastSave).Duration() < SaveEvery) return;
            copy = new Stored { Entries = [.. _entries.Select(Copy)] };
            _changed = false;
            _lastSave = now;
        }
        bool saved;
        lock (_saveGate) saved = _file.Save(copy, now);
        if (!saved) lock (_gate) _changed = true;
    }

    private static SpikeEntry Copy(SpikeEntry e) => new()
    {
        At = e.At, LastAt = e.LastAt, Seconds = e.Seconds, Signal = e.Signal, Index = e.Index, Indexes = [.. e.Indexes],
        Units = e.Units, Peak = e.Peak, Baseline = e.Baseline, Times = e.Times, Explained = e.Explained,
        DriversPeak = e.DriversPeak, DriversBaseline = e.DriversBaseline, DriversRose = e.DriversRose, FocusRose = e.FocusRose,
        Programs = [.. e.Programs.Select(p => new SpikeProgram
        {
            Name = p.Name, Rise = p.Rise, Share = p.Share, InFocus = p.InFocus, StartedByFocus = p.StartedByFocus,
            NewlyStarted = p.NewlyStarted, Background = p.Background,
        })],
    };

    private void Restore(Stored stored, DateTimeOffset now)
    {
        foreach (var e in stored.Entries ?? [])
        {
            if (e is null || !Enum.IsDefined(e.Signal)) continue;
            Clean(e);
            _entries.Add(e);
        }
        _entries.Sort((a, b) => a.At.CompareTo(b.At));
        Prune(now);
    }

    /// <summary>
    /// Makes an entry safe to keep and send, whether it came from the detector or from a file: finite numbers
    /// (the file format refuses NaN), file names only, the caps, and no text carried over.
    /// </summary>
    private static void Clean(SpikeEntry e)
    {
        static double F(double v) => double.IsFinite(v) ? Math.Round(v, 2) : 0;
        static double? Fn(double? v) => v is { } x && double.IsFinite(x) ? Math.Round(x, 2) : null;
        e.Seconds = Math.Max(0, F(e.Seconds));
        e.Peak = F(e.Peak);
        e.Baseline = F(e.Baseline);
        e.DriversPeak = Fn(e.DriversPeak);
        e.DriversBaseline = Fn(e.DriversBaseline);
        e.Times = Math.Max(1, e.Times);
        e.Units = Math.Max(0, e.Units);
        if (e.LastAt < e.At) e.LastAt = e.At;
        if (e.Signal == SpikeSignal.Cpu) e.Index = -1;
        e.Indexes = [.. (e.Indexes ?? []).Where(i => i >= 0).Distinct().Take(MaxIndexes)];
        e.Programs = [.. (e.Programs ?? []).Where(p => p is not null).Select(p =>
        {
            p.Name = FileName(p.Name);
            p.Rise = F(p.Rise);
            p.Share = Math.Clamp(F(p.Share), 0, 1);
            return p;
        }).Where(p => p.Name.Length > 0).Take(MaxPrograms)];
        if (e.Programs.Count == 0) e.Explained = false;
        e.Explanation = "";
    }

    /// <summary>Only the file name is kept: a path can hold an account name.</summary>
    private static string FileName(string? program)
    {
        if (string.IsNullOrWhiteSpace(program)) return "";
        string name = program.Trim().Trim('"');
        int cut = name.LastIndexOfAny(['\\', '/']);
        name = cut < 0 ? name : name[(cut + 1)..].Trim();
        return name.Length > 260 ? name[..260] : name;
    }
}
