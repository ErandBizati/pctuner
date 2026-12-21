using PcTuner.Core.Store;

namespace PcTuner.Core.Metrics;

/// <summary>
/// The recorder behind "look up any figure and compare it with another". It is given every sample, keeps
/// each metric at two grains, and answers questions about any stretch of the last week:
///
/// - the last 15 minutes at one point a second, in memory only;
/// - the last 7 days at one point a minute (the minute's mean, each sample weighed by the time it covers),
///   in memory and in a file per day, so it is still there after a restart.
///
/// WHAT IS NOT RECORDED IS A GAP. A second or minute nobody watched (PC asleep, collector not running), a
/// sensor that gave nothing, a program that was not running: each is NaN. Never zero, and never a line drawn
/// between its neighbours. A sample that claims to cover more than <see cref="MaxSampleSeconds"/> is dropped
/// whole, because its rates are averages over a sleep and would otherwise be poured into one minute.
///
/// WHICH PROGRAMS. Every program is added up every second, but only some keep a recording: the top
/// <see cref="NotablePerMeasure"/> of each minute by CPU, private memory, GPU and bytes written, and those
/// pinned by a watch or an alert. At most <see cref="MaxPrograms"/> at once; when a new one needs a place,
/// the one that was last notable longest ago goes, with its recording. Pinned programs never go.
///
/// MEMORY. A series is at most 49,680 bytes: 900 seconds and 16 half-day blocks of 720 minutes, 4 bytes a
/// point. There are at most <see cref="MaxSeries"/> series (160 system, 24 programs x 10), so the recording
/// can never pass <see cref="MaxBytes"/>, 19.9 MB, and that only on a PC that never sleeps with every
/// program running all week. Minute blocks exist only where something was recorded: a 16-thread PC with one
/// card and two disks, on ten hours a day, comes to about 5 MB by the same arithmetic (worked out, not
/// measured; the bound counts the points, not the few hundred small objects around them). Only the mean of a minute is kept, not its
/// peak: that would double both the memory and the files, and the wire format has no place to show it.
///
/// TIME comes from the samples, never from the clock, so a recording played back gives the same result. The
/// clock is asked only which files are too old, and what "now" is before the first sample arrives.
///
/// THREADS. One lock around everything. <see cref="Observe"/> is called by the sampling thread and holds it
/// for some tens of microseconds; the other methods may be called from any thread.
/// </summary>
public sealed class MetricStore
{
    public const int SecondsKept = MetricSeries.SecondsKept;
    public const int MinutesKept = 7 * 24 * 60;
    /// <summary>
    /// A sample covering more than this is not recorded. The collector already restarts its counters after a
    /// gap this long; the store does not rely on that.
    /// </summary>
    public const double MaxSampleSeconds = 10;

    public const int MaxPrograms = 24;
    /// <summary>Pinned programs cannot be evicted, so there must be fewer of them than places.</summary>
    public const int MaxPinned = 16;
    public const int NotablePerMeasure = 3;
    /// <summary>Different program names added up within one minute. Past this, new names wait for the next minute.</summary>
    public const int MaxSeenPrograms = 2048;
    /// <summary>
    /// System series at once. A PC has at most <see cref="MetricCatalog.MaxSystemMetrics"/> at one time, but
    /// disks come and go, and each one that was ever plugged in keeps its series for a week.
    /// </summary>
    public const int MaxSystemSeries = 160;
    public const int MaxSeries = MaxSystemSeries + MaxPrograms * MetricCatalog.MeasureCount;
    /// <summary>The most the recording can hold: every series full, plus the seconds watched in each minute.</summary>
    public const long MaxBytes = (long)MaxSeries * MetricSeries.MaxBytes + MinuteBlocks.MaxBytes;

    public const int MaxQueryIds = 8;
    public const int MaxQueryPoints = 2000;
    public const int DefaultQueryPoints = 600;
    /// <summary>Ids named in <see cref="SeriesSet.Unknown"/>. The list is an answer to untrusted input and must not grow with it.</summary>
    public const int MaxUnknownListed = 16;
    /// <summary>
    /// Programs listed by <see cref="Catalog"/>: the tracked ones first, then the snapshot's own lists until
    /// this many. With the system metrics that caps a catalog at 160 + 40 x 10 = 560 entries.
    /// </summary>
    public const int MaxCatalogPrograms = 40;

    /// <summary>A stored minute this far ahead of the clock is still read back; the samples' times and the clock can disagree a little.</summary>
    private const int AheadMinutes = 60;
    /// <summary>Program names considered when the files are read back. A file is not trusted to hold a sane number.</summary>
    private const int MaxSurveyedPrograms = 4096;
    private const int Measures = MetricCatalog.MeasureCount;
    private const int NotableKinds = 4;

    /// <summary>One system metric this PC could have. The series appears the first time it has a value.</summary>
    private sealed class Slot(MetricDefinition definition)
    {
        public readonly MetricDefinition Definition = definition;
        public MetricSeries? Series;
    }

    private readonly object _gate = new();
    private readonly MetricFile? _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;

    private readonly Dictionary<string, MetricSeries> _system = new(StringComparer.Ordinal);
    private readonly List<MetricSeries> _systemList = [];
    private readonly List<Slot> _slots = [];
    private readonly List<string?> _diskNames = [];
    private int _cores = -1, _cards = -1;
    private bool _systemFull;

    private readonly Dictionary<string, TrackedProgram> _tracked = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<TrackedProgram> _trackedList = [];
    private readonly Dictionary<string, ProgramMinute> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ProgramMinute> _present = [];
    private readonly Stack<ProgramMinute> _spare = new();
    private readonly ProgramMinute?[] _top = new ProgramMinute?[NotableKinds * NotablePerMeasure];
    private readonly double[] _topScore = new double[NotableKinds * NotablePerMeasure];

    private readonly MinuteBlocks _watched = new(); // seconds watched in each minute, to weigh two parts of one minute
    private readonly List<MetricSeries> _fileSeries = [];
    private readonly List<float> _fileValues = [];

    private long _minute = long.MinValue;     // the minute being added up
    private double _minuteSeconds;
    private long _lastSecond = long.MinValue; // the newest second recorded
    private DateTimeOffset? _lastTime;
    private long _sample;
    private string _sweptDay = "";

    // What reading the files back is in the middle of.
    private long _loadMinute, _loadOldest, _loadNewest;
    private float _loadSeconds, _loadWatched;

    /// <summary>Stretches of the day files that failed their check when the recording was read back.</summary>
    public int DamagedRecords { get; private set; }

    /// <param name="folder">Where the day files go. Null keeps everything in memory only (tests, one-off dumps).</param>
    /// <param name="clock">Asked which files are too old, and what "now" is before the first sample.</param>
    /// <param name="zone">Whose calendar days the files are named after. The PC's own, unless a test says otherwise.</param>
    public MetricStore(string? folder = null, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        _zone = zone ?? TimeZoneInfo.Local;
        if (folder is null) return;

        _file = new MetricFile(folder, _zone);
        var now = _clock();
        _file.Sweep(now);
        _sweptDay = LocalDay.Key(now, _zone);
        ReadBack(now);
    }

    // --- taking a sample in ---

    /// <summary>
    /// Records one sample. <paramref name="elapsedSeconds"/> is the time it covers. Samples that only restart
    /// the counters (<see cref="Snapshot.Priming"/>), cover no time, or cover more than
    /// <see cref="MaxSampleSeconds"/> are not recorded, and leave a gap.
    /// </summary>
    public void Observe(Snapshot s, double elapsedSeconds)
    {
        if (s is null || s.Priming) return;
        if (!(elapsedSeconds > 0) || elapsedSeconds > MaxSampleSeconds) return; // NaN fails the first test

        lock (_gate)
        {
            long second = s.Time.ToUnixTimeSeconds();
            long minute = FloorMinute(second);
            if (minute != _minute)
            {
                CompleteMinute();
                _minute = minute;
            }

            // Which seconds this sample fills. Its figures are averages over the time it covers, so the
            // seconds since the sample before are its own: a timer that ticks every 1.02 s must not leave a
            // hole every fifty seconds. Seconds it does NOT cover (the collector was held up, the PC slept)
            // are written as gaps.
            long first = second, valueFrom = second;
            if (_lastSecond != long.MinValue && second > _lastSecond)
            {
                first = Math.Max(_lastSecond + 1, second - (SecondsKept - 1));
                bool covered = second - _lastSecond <= (long)Math.Ceiling(elapsedSeconds) + 1;
                valueFrom = covered ? first : second;
            }
            else if (second < _lastSecond)
            {
                // The clock was set back. The ring's seconds are no longer where their numbers say.
                ForgetSeconds();
            }
            _lastSecond = second;
            _lastTime = s.Time;
            _sample++;
            _minuteSeconds += elapsedSeconds;

            ArrangeSystem(s);
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                if (slot.Definition.Read(s) is not { } value || !double.IsFinite(value)) continue;
                var series = slot.Series ??= AddSystem(slot.Definition);
                if (series is null) continue;
                series.Sum += value * elapsedSeconds;
                series.Weight += elapsedSeconds;
                series.Now = (float)value;
                series.Sample = _sample;
            }
            for (int i = 0; i < _systemList.Count; i++)
            {
                var series = _systemList[i];
                series.WriteSeconds(first, valueFrom, second, series.Sample == _sample ? series.Now : float.NaN);
            }

            AddUpPrograms(s, elapsedSeconds);
            for (int i = 0; i < _trackedList.Count; i++)
            {
                var program = _trackedList[i];
                var now = program.Sample == _sample ? program.Minute?.Now : null; // null: not running in this sample
                for (int k = 0; k < Measures; k++)
                    program.Series[k].WriteSeconds(first, valueFrom, second, now is null ? float.NaN : (float)now[k]);
            }
        }
    }

    /// <summary>Rebuilds the list of system metrics when the PC's shape changes: a disk plugged in, a card gone.</summary>
    private void ArrangeSystem(Snapshot s)
    {
        int cores = s.Cpu?.CorePercent?.Length ?? 0, cards = s.Gpus?.Count ?? 0, disks = s.Disks?.Count ?? 0;
        bool same = cores == _cores && cards == _cards && disks == _diskNames.Count;
        for (int i = 0; same && i < disks; i++) same = string.Equals(s.Disks![i]?.Name, _diskNames[i], StringComparison.Ordinal);
        if (same) return;

        _cores = cores;
        _cards = cards;
        _diskNames.Clear();
        for (int i = 0; i < disks; i++) _diskNames.Add(s.Disks![i]?.Name);
        _slots.Clear();
        foreach (var definition in MetricCatalog.SystemMetrics(s))
            _slots.Add(new Slot(definition) { Series = _system.GetValueOrDefault(definition.Id) });
    }

    private MetricSeries? AddSystem(MetricDefinition definition)
    {
        if (_system.TryGetValue(definition.Id, out var series)) return series;
        if (_system.Count >= MaxSystemSeries)
        {
            if (!_systemFull) Log.Warn($"{MaxSystemSeries} system metrics are being recorded, the most there is room for; {definition.Id} and any later ones are not");
            _systemFull = true;
            return null;
        }
        series = new MetricSeries(definition);
        _system.Add(definition.Id, series);
        _systemList.Add(series);
        return series;
    }

    private void ForgetSeconds()
    {
        foreach (var series in _systemList) Array.Fill(series.Seconds, float.NaN);
        foreach (var program in _trackedList)
            foreach (var series in program.Series) Array.Fill(series.Seconds, float.NaN);
    }

    // --- programs ---

    /// <summary>One pass over the processes: each program's total for this sample, and its sums for the minute.</summary>
    private void AddUpPrograms(Snapshot s, double seconds)
    {
        _present.Clear();
        var processes = s.AllProcesses ?? s.Processes;
        if (processes is null) return;

        for (int i = 0; i < processes.Count; i++)
        {
            var process = processes[i];
            if (process?.Name is not { Length: > 0 } name) continue;
            if (!_seen.TryGetValue(name, out var program))
            {
                if (_seen.Count >= MaxSeenPrograms) continue;
                program = _spare.Count > 0 ? _spare.Pop() : new ProgramMinute();
                program.Name = name;
                // A name that could not stand in an id (see MetricCatalog.IsProgramName) is never recorded.
                program.Valid = MetricCatalog.IsProgramName(name);
                program.Tracked = program.Valid && _tracked.TryGetValue(name, out var tracked) ? tracked : null;
                _seen.Add(name, program);
            }
            if (!program.Valid) continue;
            if (program.Sample != _sample)
            {
                program.Sample = _sample;
                Array.Clear(program.Now);
                _present.Add(program);
            }

            var now = program.Now;
            Add(ref now[(int)ProgramMeasure.Cpu], process.CpuPercent);
            Add(ref now[(int)ProgramMeasure.Gpu], process.GpuPercent);
            Add(ref now[(int)ProgramMeasure.Private], process.PrivateBytes);
            Add(ref now[(int)ProgramMeasure.WorkingSet], process.WorkingSetBytes);
            Add(ref now[(int)ProgramMeasure.Vram], process.VramBytes);
            Add(ref now[(int)ProgramMeasure.Handles], process.Handles);
            Add(ref now[(int)ProgramMeasure.Read], process.ReadBytesPerSec);
            Add(ref now[(int)ProgramMeasure.Write], process.WriteBytesPerSec);
            Add(ref now[(int)ProgramMeasure.Faults], process.HardFaultsPerSec);
            now[(int)ProgramMeasure.Processes]++;
        }

        for (int i = 0; i < _present.Count; i++)
        {
            var program = _present[i];
            program.Seconds += seconds;
            for (int k = 0; k < Measures; k++) program.Sums[k] += program.Now[k] * seconds;
            if (program.Tracked is not { } tracked) continue;
            tracked.Sample = _sample;
            tracked.Minute = program;
        }
    }

    private static void Add(ref double total, double part)
    {
        if (double.IsFinite(part)) total += part;
    }

    /// <summary>
    /// Keeps a recording of a program whether or not it is notable, and never evicts it. For watches and
    /// alerts, which must not find their program's history gone. False when the name is not a bare file name
    /// or <see cref="MaxPinned"/> programs are pinned already.
    /// </summary>
    public bool Pin(string? program)
    {
        if (!MetricCatalog.IsProgramName(program)) return false;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(program!, out var tracked))
            {
                if (Pinned() >= MaxPinned) return false;
                tracked = Admit(program!, _minute, evenIfNotable: true);
                if (tracked is null) return false;
                if (_seen.TryGetValue(program!, out var minute)) minute.Tracked = tracked;
            }
            else if (!tracked.Pinned && Pinned() >= MaxPinned) return false;
            tracked.Pinned = true;
            return true;
        }
    }

    /// <summary>Lets a pinned program be evicted again, in its turn: it counts as notable until now.</summary>
    public void Unpin(string? program)
    {
        if (program is null) return;
        lock (_gate)
        {
            if (!_tracked.TryGetValue(program, out var tracked) || !tracked.Pinned) return;
            tracked.Pinned = false;
            if (_minute > tracked.LastNotable) tracked.LastNotable = _minute;
        }
    }

    /// <summary>The programs with a recording, for the log and for tests.</summary>
    public List<string> TrackedPrograms()
    {
        lock (_gate) return [.. _trackedList.Select(p => p.Name)];
    }

    private int Pinned()
    {
        int pinned = 0;
        foreach (var program in _trackedList)
            if (program.Pinned) pinned++;
        return pinned;
    }

    /// <summary>
    /// Gives a program a recording. When every place is taken, the unpinned program that was last notable
    /// longest ago makes way, unless it too was notable this very minute (then the newcomer waits its turn).
    /// </summary>
    private TrackedProgram? Admit(string name, long minute, bool evenIfNotable = false)
    {
        if (_trackedList.Count >= MaxPrograms)
        {
            TrackedProgram? oldest = null;
            foreach (var candidate in _trackedList)
                if (!candidate.Pinned && (oldest is null || candidate.LastNotable < oldest.LastNotable)) oldest = candidate;
            if (oldest is null || (!evenIfNotable && oldest.LastNotable >= minute)) return null;
            Evict(oldest);
        }

        var program = new TrackedProgram(name) { LastNotable = minute };
        _tracked.Add(name, program);
        _trackedList.Add(program);
        return program;
    }

    private void Evict(TrackedProgram program)
    {
        _tracked.Remove(program.Name);
        _trackedList.Remove(program);
        if (_seen.TryGetValue(program.Name, out var minute)) minute.Tracked = null;
    }

    /// <summary>At the end of a minute: the few programs that led it by CPU, private memory, GPU or writing keep or gain a recording.</summary>
    private void NoteNotable()
    {
        Array.Clear(_top);
        Array.Clear(_topScore);
        foreach (var program in _seen.Values)
        {
            if (!program.Valid || !(program.Seconds > 0)) continue;
            Consider(0, program, program.Sums[(int)ProgramMeasure.Cpu]);
            Consider(1, program, program.Sums[(int)ProgramMeasure.Private]);
            Consider(2, program, program.Sums[(int)ProgramMeasure.Gpu]);
            Consider(3, program, program.Sums[(int)ProgramMeasure.Write]);
        }

        foreach (var program in _top)
        {
            if (program is null) continue;
            if (program.Tracked is { } tracked) tracked.LastNotable = _minute;
            else program.Tracked = Admit(program.Name, _minute);
        }
    }

    /// <summary>Keeps the best few of one kind, largest first. Using none of something (no GPU, no writing) is never notable.</summary>
    private void Consider(int kind, ProgramMinute program, double score)
    {
        if (!(score > 0)) return;
        int from = kind * NotablePerMeasure, end = from + NotablePerMeasure;
        for (int i = from; i < end; i++)
        {
            if (_top[i] is not null && _topScore[i] >= score) continue;
            for (int j = end - 1; j > i; j--)
            {
                _top[j] = _top[j - 1];
                _topScore[j] = _topScore[j - 1];
            }
            _top[i] = program;
            _topScore[i] = score;
            return;
        }
    }

    // --- minutes ---

    /// <summary>Two parts of one minute (before and after a restart, or before and after a flush) as one mean, each weighed by its seconds.</summary>
    private static float Merge(float had, float hadSeconds, double fresh, double seconds) =>
        float.IsNaN(had) || !(hadSeconds > 0) ? (float)fresh : (float)((had * (double)hadSeconds + fresh * seconds) / (hadSeconds + seconds));

    private void CompleteMinute()
    {
        if (_minuteSeconds > 0)
        {
            NoteNotable();

            float watched = _watched.Get(_minute);
            _fileSeries.Clear();
            _fileValues.Clear();
            foreach (var series in _systemList)
                if (series.Weight > 0) Keep(series, series.Sum / series.Weight, watched);
            foreach (var program in _seen.Values)
            {
                if (program.Tracked is not { } tracked || !(program.Seconds > 0)) continue;
                for (int k = 0; k < Measures; k++) Keep(tracked.Series[k], program.Sums[k] / program.Seconds, watched);
            }
            _watched.Set(_minute, (float)((float.IsNaN(watched) ? 0 : watched) + _minuteSeconds));
            _file?.Append(_minute, (float)_minuteSeconds, _fileSeries, _fileValues);

            var now = _clock();
            if (LocalDay.Key(now, _zone) != _sweptDay) Tidy(now);
        }

        _minuteSeconds = 0;
        foreach (var series in _systemList) series.Sum = series.Weight = 0;
        foreach (var program in _trackedList) program.Minute = null;
        foreach (var program in _seen.Values)
        {
            program.Tracked = null;
            program.Seconds = 0;
            program.Sample = -1;
            Array.Clear(program.Sums);
            _spare.Push(program);
        }
        _seen.Clear();
    }

    private void Keep(MetricSeries series, double mean, float watched)
    {
        float value = (float)mean;
        if (!float.IsFinite(value)) return;
        series.Minutes.Set(_minute, Merge(series.Minutes.Get(_minute), watched, mean, _minuteSeconds));
        _fileSeries.Add(series);
        _fileValues.Add(value);
    }

    /// <summary>Once a day: old files go, and so does everything in memory that has aged out of the week.</summary>
    private void Tidy(DateTimeOffset now)
    {
        _sweptDay = LocalDay.Key(now, _zone);
        _file?.Sweep(now);

        long newest = _minute, oldest = newest - MinutesKept + 1;
        _watched.Trim(oldest, newest);

        // A disk that has not been seen for a week has nothing left; its series makes room for another.
        for (int i = _systemList.Count - 1; i >= 0; i--)
        {
            var series = _systemList[i];
            series.Minutes.Trim(oldest, newest);
            if (series.Minutes.Allocated > 0) continue;
            _systemList.RemoveAt(i);
            _system.Remove(series.Definition.Id);
            _cores = -1; // so the list of system metrics is put together again without it
            _systemFull = false;
        }

        for (int i = _trackedList.Count - 1; i >= 0; i--)
        {
            var program = _trackedList[i];
            foreach (var series in program.Series) series.Minutes.Trim(oldest, newest);
            if (!program.Pinned && program.LastNotable < oldest) Evict(program);
        }
    }

    /// <summary>
    /// On shutdown: keeps the minute as far as it got, in memory and on disk. If sampling carries on in the
    /// same minute, the rest becomes a second part and the two are weighed together. <paramref name="now"/>
    /// is not needed (the minute's time comes from its samples); it is there so every store is flushed alike.
    /// </summary>
    public void Flush(DateTimeOffset now)
    {
        lock (_gate)
        {
            CompleteMinute();
            _minute = long.MinValue;
        }
    }

    // --- reading the files back ---

    /// <summary>First pass over the files: nothing is loaded, only when each program was last on record.</summary>
    private sealed class Survey(MetricStore store) : IMetricSink
    {
        private sealed class Seen
        {
            public long Newest = long.MinValue;
        }

        private readonly Dictionary<string, Seen> _programs = new(StringComparer.OrdinalIgnoreCase);
        private long _minute;

        public object? Resolve(string id)
        {
            if (!MetricCatalog.TryParseProgram(id, out string? program, out _)) return null;
            if (_programs.TryGetValue(program, out var seen)) return seen;
            // The file is not trusted to hold a sane number of names. Past the cap, later names are not
            // candidates; a real week holds a few hundred.
            if (_programs.Count >= MaxSurveyedPrograms) return null;
            return _programs[program] = new Seen();
        }

        public bool BeginMinute(long minute, float seconds)
        {
            _minute = minute;
            return minute >= store._loadOldest && minute <= store._loadNewest;
        }

        public void Value(object series, float value)
        {
            var seen = (Seen)series;
            if (_minute > seen.Newest) seen.Newest = _minute;
        }

        public void EndMinute() { }

        /// <summary>The programs with a value inside the week, most recent first, as many as there are places.</summary>
        public HashSet<string> MostRecent() =>
            new(_programs.Where(p => p.Value.Newest != long.MinValue).OrderByDescending(p => p.Value.Newest).Take(MaxPrograms).Select(p => p.Key),
                StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Second pass: the minutes go into the series.</summary>
    private sealed class Loader(MetricStore store, HashSet<string> programs) : IMetricSink
    {
        public object? Resolve(string id) => store.LoadSeries(id, programs);

        public bool BeginMinute(long minute, float seconds)
        {
            if (minute < store._loadOldest || minute > store._loadNewest) return false;
            store._loadMinute = minute;
            store._loadSeconds = seconds;
            store._loadWatched = store._watched.Get(minute);
            return true;
        }

        public void Value(object target, float value)
        {
            var series = (MetricSeries)target;
            series.Minutes.Set(store._loadMinute, Merge(series.Minutes.Get(store._loadMinute), store._loadWatched, value, store._loadSeconds));
            if (series.Program is { } program && store._loadMinute > program.LastNotable) program.LastNotable = store._loadMinute;
        }

        public void EndMinute() =>
            store._watched.Set(store._loadMinute, (float.IsNaN(store._loadWatched) ? 0 : store._loadWatched) + store._loadSeconds);
    }

    /// <summary>
    /// The series a stored id belongs to. The file is input like any other: the id must pass
    /// <see cref="MetricCatalog.TryParse"/>, and the caps on series and programs hold here as they do live.
    /// Only the programs the first pass chose get a place.
    /// </summary>
    private MetricSeries? LoadSeries(string id, HashSet<string> programs)
    {
        if (!MetricCatalog.TryParse(id, out var definition)) return null;
        if (definition.Program is null) return AddSystem(definition);

        if (!_tracked.TryGetValue(definition.Program, out var program))
        {
            if (_trackedList.Count >= MaxPrograms || !programs.Contains(definition.Program)) return null;
            program = new TrackedProgram(definition.Program);
            _tracked.Add(program.Name, program);
            _trackedList.Add(program);
        }
        return program.Series[(int)definition.Measure];
    }

    /// <summary>
    /// Reads the week back. Twice over the files: there can be more programs on disk than places (the
    /// leaders of a minute change all day), and the ones to keep are those most recently on record, which
    /// is only known once every file has been seen. Reading 8 small files a second time, once at start, is
    /// cheaper than getting that wrong.
    /// </summary>
    private void ReadBack(DateTimeOffset now)
    {
        long minute = FloorMinute(now.ToUnixTimeSeconds());
        _loadNewest = minute + AheadMinutes;
        _loadOldest = minute - MinutesKept + 1;

        var today = LocalDay.Of(now, _zone);
        var paths = new List<string>();
        for (int back = -1; back <= MetricFile.KeepDays; back++) paths.Add(_file!.PathOf(LocalDay.Key(today.AddDays(-back))));

        var survey = new Survey(this);
        foreach (string path in paths)
            if (MetricFile.Read(path, survey, out _) == MetricFileState.Damaged) MetricFile.SetAside(path);

        var loader = new Loader(this, survey.MostRecent());
        foreach (string path in paths)
        {
            MetricFile.Read(path, loader, out int skipped);
            DamagedRecords += skipped;
        }
        if (DamagedRecords > 0) Log.Warn($"{DamagedRecords} damaged stretches of metric history were skipped");

        // A system metric that was named in a file but has no minute inside the week holds a place for nothing.
        for (int i = _systemList.Count - 1; i >= 0; i--)
        {
            if (_systemList[i].Minutes.Allocated > 0) continue;
            _system.Remove(_systemList[i].Definition.Id);
            _systemList.RemoveAt(i);
        }
    }

    // --- answering ---

    /// <summary>The newest moment on record: the last sample, or the clock when there has been none since the start.</summary>
    private DateTimeOffset Newest() => _lastTime ?? _clock();

    /// <summary>
    /// The value of one metric in the newest sample, or null: the id is not valid, the metric is not on
    /// record, or the newest sample had no reading for it (no sensor, program not running). It is the last
    /// sample's value and nothing older, so an alert never acts on a stale figure.
    ///
    /// Asking for a valid program metric whose program has no recording yet pins that program (see
    /// <see cref="Pin"/>, and its limit of <see cref="MaxPinned"/>) and returns null this time; values
    /// follow from the program's next sample. Alerts call this every second for a handful of ids.
    /// </summary>
    public double? Latest(string? id)
    {
        if (!MetricCatalog.TryParse(id, out var definition)) return null;
        lock (_gate)
        {
            MetricSeries? series;
            if (definition.Program is null) _system.TryGetValue(definition.Id, out series);
            else if (_tracked.TryGetValue(definition.Program, out var program)) series = program.Series[(int)definition.Measure];
            else
            {
                Pin(definition.Program);
                return null;
            }
            if (series is null || _lastSecond == long.MinValue) return null;
            float value = series.Seconds[MetricSeries.Place(_lastSecond)];
            return float.IsFinite(value) ? value : null;
        }
    }

    /// <summary>
    /// Up to <see cref="MaxQueryIds"/> series over one stretch of time, on one time axis. Nothing here trusts
    /// its arguments and nothing here throws for them:
    ///
    /// - <paramref name="to"/> defaults to now and <paramref name="from"/> to 15 minutes before it; both are
    ///   pulled inside the week on record, and a stretch that is empty or backwards becomes the 15 minutes
    ///   up to <paramref name="to"/>.
    /// - A stretch that lies wholly in the last 15 minutes is answered at one point a second; anything
    ///   reaching further back at one point a minute. (So ten minutes from three days ago are ten points.)
    /// - When that is more than <paramref name="maxPoints"/> (at most <see cref="MaxQueryPoints"/>; zero or
    ///   less means <see cref="DefaultQueryPoints"/>), neighbouring points are averaged, gaps left out; a
    ///   point is a gap only if every point it stands for was one.
    /// - Min, Max and Mean are over the recorded points before that averaging, and NaN when there are none.
    /// - An id that is not valid, not on record, or beyond the eighth is named in Unknown (the first
    ///   <see cref="MaxUnknownListed"/> of them). A program is on record only while it is tracked; asking
    ///   here does not start a recording, <see cref="Pin"/> does.
    /// </summary>
    public SeriesSet Query(IReadOnlyList<string>? ids, DateTimeOffset? from, DateTimeOffset? to, int maxPoints)
    {
        var set = new SeriesSet();
        lock (_gate)
        {
            var now = Newest();
            long newest = now.ToUnixTimeSeconds(), oldest = newest - (long)MinutesKept * 60 + 1;
            long last = to is { } t ? Math.Clamp(t.ToUnixTimeSeconds(), oldest, newest) : newest;
            long first = from is { } f ? Math.Clamp(f.ToUnixTimeSeconds(), oldest, newest) : last - (SecondsKept - 1);
            if (first >= last) first = last - (SecondsKept - 1);

            // The asker's clock and the newest sample can be a second apart, so the whole seconds window counts.
            bool bySecond = first >= newest - SecondsKept - 1;
            // A stretch that ends before the seconds kept begin is answered by the minute after all.
            if (bySecond && last < newest - (SecondsKept - 1)) bySecond = false;
            if (bySecond) first = Math.Min(last, Math.Max(first, newest - (SecondsKept - 1)));
            int step = bySecond ? 1 : 60;
            if (!bySecond)
            {
                last = FloorMinute(last);
                first = Math.Max(FloorMinute(first), last - (MinutesKept - 1)); // a week of seconds touches 10,081 minutes
            }
            int count = (int)(last - first + 1);
            int points = maxPoints <= 0 ? DefaultQueryPoints : Math.Min(maxPoints, MaxQueryPoints);
            int group = (count + points - 1) / points;

            set.Start = DateTimeOffset.FromUnixTimeSeconds(first * step).ToOffset(now.Offset);
            set.StepSeconds = step * group;

            int asked = 0;
            for (int i = 0; ids is not null && i < ids.Count; i++)
            {
                string? id = ids[i];
                if (id is null) continue;
                MetricSeries? series = null;
                if (asked < MaxQueryIds)
                {
                    asked++;
                    if (MetricCatalog.TryParse(id, out var definition))
                    {
                        if (definition.Program is null) _system.TryGetValue(definition.Id, out series);
                        else if (_tracked.TryGetValue(definition.Program, out var program)) series = program.Series[(int)definition.Measure];
                    }
                }
                if (series is null)
                {
                    if (set.Unknown.Count >= MaxUnknownListed) break;
                    set.Unknown.Add(id.Length > MetricCatalog.MaxIdLength ? id[..MetricCatalog.MaxIdLength] : id);
                    continue;
                }
                set.Series.Add(Extract(id, series, bySecond, first, count, group));
            }
        }
        return set;
    }

    private static long FloorMinute(long second)
    {
        long minute = Math.DivRem(second, 60, out long rest);
        return rest < 0 ? minute - 1 : minute;
    }

    private Series Extract(string id, MetricSeries series, bool bySecond, long first, int count, int group)
    {
        var values = new float[(count + group - 1) / group];
        double min = double.PositiveInfinity, max = double.NegativeInfinity, sum = 0;
        int recorded = 0;
        for (int i = 0; i < values.Length; i++)
        {
            double groupSum = 0;
            int inGroup = 0;
            for (int j = i * group; j < count && j < (i + 1) * group; j++)
            {
                float value = bySecond ? SecondAt(series, first + j) : MinuteAt(series, first + j);
                if (!float.IsFinite(value)) continue;
                groupSum += value;
                inGroup++;
                if (value < min) min = value;
                if (value > max) max = value;
            }
            values[i] = inGroup > 0 ? (float)(groupSum / inGroup) : float.NaN;
            sum += groupSum;
            recorded += inGroup;
        }

        return new Series
        {
            // The id as it was asked for, so the caller can match the answer to its question.
            Id = id, Name = series.Definition.Name, Unit = series.Definition.Unit, Values = values,
            Min = recorded > 0 ? min : double.NaN, Max = recorded > 0 ? max : double.NaN, Mean = recorded > 0 ? sum / recorded : double.NaN,
        };
    }

    private float SecondAt(MetricSeries series, long second) =>
        second <= _lastSecond && second > _lastSecond - SecondsKept ? series.Seconds[MetricSeries.Place(second)] : float.NaN;

    /// <summary>A minute's mean. The minute still being watched is given as far as it has got, so the line reaches the present.</summary>
    private float MinuteAt(MetricSeries series, long minute)
    {
        float stored = series.Minutes.Get(minute);
        if (minute != _minute || !(_minuteSeconds > 0)) return stored;

        double sum = series.Sum, weight = series.Weight;
        if (series.Program is { } program)
        {
            sum = program.Minute?.Sums[(int)series.Definition.Measure] ?? 0;
            weight = program.Minute?.Seconds ?? 0;
        }
        return weight > 0 ? Merge(stored, _watched.Get(minute), sum / weight, _minuteSeconds) : stored;
    }

    /// <summary>
    /// Everything that can be looked up now, each with its value in <paramref name="latest"/> (null where
    /// that snapshot has none): the system metrics that have ever had a value on this PC, the tracked
    /// programs, and then the programs in the snapshot's own lists, until <see cref="MaxCatalogPrograms"/>
    /// programs are listed. A listed program that is not tracked has a value but no history yet.
    /// </summary>
    public CatalogInfo Catalog(Snapshot? latest)
    {
        var info = new CatalogInfo { SecondsKept = SecondsKept, MinutesKept = MinutesKept };
        var programs = new Dictionary<string, double[]?>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(MaxCatalogPrograms);
        void List(string? name)
        {
            if (names.Count < MaxCatalogPrograms && MetricCatalog.IsProgramName(name) && programs.TryAdd(name!, null)) names.Add(name!);
        }

        lock (_gate)
        {
            // In the catalog's order while the PC's shape is known; whatever else is on record (a disk no
            // longer attached) after that.
            var listed = new HashSet<MetricSeries>();
            foreach (var slot in _slots)
                if (slot.Series is { } series && listed.Add(series)) info.Metrics.Add(series.Definition.ToInfo(latest is null ? null : series.Definition.Read(latest)));
            foreach (var series in _systemList)
                if (listed.Add(series)) info.Metrics.Add(series.Definition.ToInfo(latest is null ? null : series.Definition.Read(latest)));
            foreach (var program in _trackedList) List(program.Name);
        }

        // From here on only the caller's snapshot is read, so the sampling thread is not held up.
        if (latest?.Processes is { } shown)
            foreach (var process in shown) List(process?.Name);
        if (latest?.Programs is { } totals)
            foreach (var program in totals) List(program?.Name);

        if ((latest?.AllProcesses ?? latest?.Processes) is { } processes)
        {
            foreach (var process in processes)
            {
                if (process?.Name is not { } name || !programs.TryGetValue(name, out var sums)) continue;
                if (sums is null) programs[name] = sums = new double[Measures];
                for (int k = 0; k < Measures; k++) Add(ref sums[k], MetricCatalog.Part(process, (ProgramMeasure)k));
            }
        }

        foreach (string name in names)
        {
            var sums = programs[name];
            for (int k = 0; k < Measures; k++) info.Metrics.Add(MetricCatalog.Program(name, (ProgramMeasure)k).ToInfo(sums?[k]));
        }
        return info;
    }

    // --- for tests and the log ---

    /// <summary>Series on record: system metrics, plus ten for each tracked program. Never above <see cref="MaxSeries"/>.</summary>
    public int SeriesCount
    {
        get { lock (_gate) return _systemList.Count + _trackedList.Count * Measures; }
    }

    /// <summary>Bytes of recording held: every point of every series. Never above <see cref="MaxBytes"/>.</summary>
    public long RecordedBytes
    {
        get
        {
            lock (_gate)
            {
                long bytes = (long)_watched.Allocated * MinuteBlocks.BlockMinutes * sizeof(float);
                foreach (var series in _systemList) bytes += series.Bytes;
                foreach (var program in _trackedList)
                    foreach (var series in program.Series) bytes += series.Bytes;
                return bytes;
            }
        }
    }
}

/// <summary>One program's processes added up: for the sample in hand, and over the minute so far.</summary>
internal sealed class ProgramMinute
{
    public string Name = "";
    /// <summary>Whether the name can stand in an id. One that cannot is never recorded.</summary>
    public bool Valid;
    public TrackedProgram? Tracked;
    public long Sample = -1;
    public readonly double[] Now = new double[MetricCatalog.MeasureCount];  // this sample
    public readonly double[] Sums = new double[MetricCatalog.MeasureCount]; // value x seconds, this minute
    public double Seconds;
}

/// <summary>A program with a recording: one series for each thing that can be measured about it.</summary>
internal sealed class TrackedProgram
{
    public readonly string Name;
    public readonly MetricSeries[] Series = new MetricSeries[MetricCatalog.MeasureCount];
    public bool Pinned;
    /// <summary>The last minute it led by something, or had a value read back from a file. The oldest of these is evicted first.</summary>
    public long LastNotable = long.MinValue;
    /// <summary>The sample it was last running in, and its totals for the minute in progress (null once the minute is done).</summary>
    public long Sample = -1;
    public ProgramMinute? Minute;

    public TrackedProgram(string name)
    {
        Name = name;
        for (int k = 0; k < Series.Length; k++) Series[k] = new MetricSeries(MetricCatalog.Program(name, (ProgramMeasure)k)) { Program = this };
    }
}
