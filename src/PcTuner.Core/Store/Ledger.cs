namespace PcTuner.Core.Store;

/// <summary>
/// The collector's long memory of programs, kept across restarts in <c>ledger.json</c>. Two things live here:
///
/// - What programs were caught doing (leaking, writing constantly, crashing...), as episodes with days and
///   durations, so that something which misbehaves every few days is recognised as a repeat.
/// - What each program usually uses on this PC (memory, CPU, handles), so that "far more than usual" can be
///   said about one program without a threshold that fits every program.
///
/// It records what was measured and never what a program intended; nothing here offers to end a process.
/// Nothing in it leaves the PC. Safe to use from several threads.
/// </summary>
public sealed class Ledger
{
    public const int Schema = 1;

    /// <summary>Sightings of the same thing closer together than this are one episode.</summary>
    public static readonly TimeSpan EpisodeGap = TimeSpan.FromMinutes(30);
    /// <summary>A program not seen doing anything for this long is forgotten.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(90);
    public const int MaxPrograms = 500;
    public const int MaxDetail = 300;
    /// <summary>Days in the small chart, and days of usage a usual range is drawn from.</summary>
    public const int ChartDays = 30;
    public const int MaxBaselines = 400;
    /// <summary>A usual range needs this many separate earlier days and this many minutes on record.</summary>
    public const int UsualMinDays = 3;
    public const int UsualMinMinutes = 60;
    /// <summary>Minutes in a row a program must be far above its usual range before it is reported.</summary>
    public const int UnusualAfterMinutes = 5;

    private static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(1);
    // Usual ranges change every minute. Saving for that alone would rewrite the whole file every minute for
    // as long as the PC is on, which is the constant writing this app exists to point out.
    private static readonly TimeSpan SaveUsageEvery = TimeSpan.FromMinutes(10);

    private static readonly string[] NoBaseline = ["System", "Registry", "Memory Compression", "Secure System", "Idle", ""];

    // --- what is stored ---

    private sealed class Stored
    {
        public List<Program> Programs { get; set; } = [];
        public List<StoredUsage> Usage { get; set; } = [];
        public List<string> DaysWatched { get; set; } = [];
        /// <summary>The day the unfinished minute counts in <see cref="Usage"/> belong to.</summary>
        public string Today { get; set; } = "";
    }

    private sealed class Program
    {
        public string Name { get; set; } = "";
        public List<Tally> Tallies { get; set; } = [];
    }

    private sealed class Tally
    {
        public OffenceKind Kind { get; set; }
        public int Episodes { get; set; }
        public double Minutes { get; set; }
        public double WorstMeasure { get; set; }
        public string Unit { get; set; } = "";
        public DateTimeOffset FirstSeen { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        /// <summary>When the episode still running began, so a sighting that arrives late can be placed.</summary>
        public DateTimeOffset EpisodeStart { get; set; }
        public string LastDetail { get; set; } = "";
        /// <summary>Episodes per day ("2026-12-01"), for the days within <see cref="Keep"/>.</summary>
        public Dictionary<string, int> Days { get; set; } = [];
    }

    private sealed class StoredUsage
    {
        public string Name { get; set; } = "";
        public DateTimeOffset LastSeen { get; set; }
        public List<UsageDay> Days { get; set; } = [];
        public int TodayMinutes { get; set; }
        /// <summary>Today's minute counts per metric, as pairs of (bin, count): most bins are empty.</summary>
        public int[][] Today { get; set; } = [];
    }

    /// <summary>One finished day of one program: how many minutes it ran, and its low and high per metric.</summary>
    private sealed class UsageDay
    {
        public string D { get; set; } = "";
        public int N { get; set; }
        public float[] Low { get; set; } = [];
        public float[] High { get; set; } = [];
    }

    // --- usual ranges ---

    private const int Memory = 0, Cpu = 1, Handles = 2, Metrics = 3;

    /// <param name="Smallest">Values below this all count as "next to nothing" in the day's counts.</param>
    /// <param name="Floor">How far above the usual high a value must be, whatever the doubling rule says.</param>
    private sealed record Metric(string Name, string Unit, double Smallest, double Floor, double ShownPer);

    // Memory is kept in MB and shown in GB.
    private static readonly Metric[] Kinds =
    [
        new("memory", "GB", 1, 512, 1024),
        new("CPU", "%", 0.01, 10, 1),
        new("handles", "handles", 1, 5000, 1),
    ];

    // A day of minute values is kept as counts in bins that each span an eighth of a doubling (about 9%),
    // not as 1,440 numbers: that is 400 bytes per metric however long the program ran, and a day's low and
    // high (the 10th and 90th percentile) can be read from it to within a few percent.
    private const int Bins = 200;
    private const double BinsPerDoubling = 8;

    private sealed class Usage
    {
        public required string Name;
        public bool Ignored;
        public DateTimeOffset LastSeen;
        public List<UsageDay> Days = [];
        public ushort[]?[] Today = new ushort[Metrics][];
        public int TodayMinutes;

        // The minute being watched: each metric times seconds, and the seconds the program was there.
        public readonly double[] Sum = new double[Metrics];
        public double Seconds;
        public long Tick;

        // The usual range, worked out from earlier days whenever the day changes. UsualDays is 0 for none.
        public readonly double[] UsualLow = new double[Metrics];
        public readonly double[] UsualHigh = new double[Metrics];
        public int UsualDays;

        public readonly int[] Streak = new int[Metrics];
        public readonly bool[] Unusual = new bool[Metrics];
        public readonly double[] Latest = new double[Metrics];
    }

    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly SafeFile<Stored>? _file;
    private readonly TimeZoneInfo _zone;
    private readonly Dictionary<string, Program> _programs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Usage> _usage = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _daysWatched = new(StringComparer.Ordinal);
    private DateOnly _today;
    private string _todayKey = "";
    private double _minuteSeconds;
    private long _tick;
    private int _baselines; // entries of _usage that are not the ignored names
    private bool _dayKnown; // the day has been checked since this ledger was made
    private bool _full;     // every baseline slot belongs to a program running this minute
    private DateTimeOffset _latest;
    private DateTimeOffset _lastSave;
    private bool _changed, _usageChanged;

    /// <summary>
    /// Grows whenever what <see cref="Report"/> returns changes for a reason other than time passing: a
    /// sighting, an unusual use starting, continuing or ending, a new day. Scores and "last yesterday" also
    /// drift with the clock alone, which is why the report is sent every so often as well.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>What the last load found, for the log and for tests.</summary>
    public LoadOutcome LoadOutcome { get; } = LoadOutcome.Missing;

    public static string DefaultPath => DataFolder.PathOf("ledger.json");

    /// <param name="path">Where it is kept. Null keeps it in memory only (tests, a one-off dump).</param>
    /// <param name="clock">Only used to drop what is past its keep time when the file is read.</param>
    /// <param name="zone">Whose calendar days count. The PC's own, unless a test says otherwise.</param>
    public Ledger(string? path = null, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null)
    {
        _zone = zone ?? TimeZoneInfo.Local;
        foreach (string name in NoBaseline) _usage[name] = new Usage { Name = name, Ignored = true };
        if (path is null) return;

        _file = new SafeFile<Stored>(path, Schema);
        var stored = _file.Load();
        LoadOutcome = _file.LastLoad;
        if (stored is null) return;

        try
        {
            Restore(stored);
            Prune((clock ?? (() => DateTimeOffset.Now))());
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            // The file passed its checksum but does not hold what this build expects (a hand-made file, say).
            // Monitoring matters more than the record: start afresh.
            Log.Warn($"the ledger could not be used and is started afresh: {e.Message}");
            _programs.Clear();
            _daysWatched.Clear();
            foreach (string name in _usage.Where(u => !u.Value.Ignored).Select(u => u.Key).ToList()) _usage.Remove(name);
            _baselines = 0;
        }
    }

    // --- sightings ---

    /// <summary>Records one sighting. Sightings close together in time make one episode, however many there are.</summary>
    public void Note(Offence offence)
    {
        string name = FileName(offence.Program);
        if (name.Length == 0) return;
        double measure = double.IsFinite(offence.Measure) ? offence.Measure : 0;
        var at = offence.At;
        string day = LocalDay.Key(at, _zone);

        lock (_gate)
        {
            if (at > _latest) _latest = at;
            if (!_programs.TryGetValue(name, out var program)) _programs[name] = program = new Program { Name = name };

            var tally = program.Tallies.Find(t => t.Kind == offence.Kind);
            if (tally is null)
            {
                program.Tallies.Add(tally = new Tally { Kind = offence.Kind, FirstSeen = at, LastSeen = at, EpisodeStart = at, Episodes = 1 });
                tally.Days[day] = 1;
                Describe(tally, offence);
            }
            else if (at >= tally.LastSeen)
            {
                var gap = at - tally.LastSeen;
                if (gap < EpisodeGap)
                {
                    // Still the same episode: it has now lasted this much longer.
                    tally.Minutes += gap.TotalMinutes;
                    tally.Days.TryAdd(day, 1); // an episode that runs past midnight was seen on both days
                }
                else
                {
                    tally.Episodes++;
                    tally.EpisodeStart = at;
                    tally.Days[day] = tally.Days.GetValueOrDefault(day) + 1;
                }
                tally.LastSeen = at;
                Describe(tally, offence);
            }
            else if (at >= tally.EpisodeStart - EpisodeGap)
            {
                // Out of order but part of the episode on record (two logs are read one after the other).
                if (at < tally.EpisodeStart)
                {
                    tally.Minutes += (tally.EpisodeStart - at).TotalMinutes;
                    tally.EpisodeStart = at;
                    tally.Days.TryAdd(day, 1);
                }
            }
            else
            {
                // Older than anything in the current episode: an earlier episode nobody had told us about.
                tally.Episodes++;
                tally.Days[day] = tally.Days.GetValueOrDefault(day) + 1;
            }

            if (at < tally.FirstSeen) tally.FirstSeen = at;
            if (measure > tally.WorstMeasure) tally.WorstMeasure = measure;
            if (tally.Unit.Length == 0) tally.Unit = offence.Unit ?? "";

            if (_programs.Count > MaxPrograms) Prune(_latest);
            _changed = true;
            Version++;
        }
    }

    // Only the newest sighting sets the words that are shown.
    private static void Describe(Tally tally, Offence offence)
    {
        if (!string.IsNullOrEmpty(offence.Unit)) tally.Unit = offence.Unit;
        string detail = Health.HealthJournal.Scrub(offence.Detail ?? "");
        tally.LastDetail = detail.Length > MaxDetail ? detail[..MaxDetail] : detail;
    }

    /// <summary>Only the file name is kept: a path can hold an account name, a command line a password.</summary>
    private static string FileName(string? program)
    {
        if (string.IsNullOrWhiteSpace(program)) return "";
        string name = program.Trim().Trim('"');
        int cut = name.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? name : name[(cut + 1)..].Trim();
    }

    /// <summary>
    /// How much attention a record deserves, 0 to 100. It ranks the list and is not a verdict.
    ///
    ///   days    up to 60:  60 x (1 - 0.8^days)        1 day 12, 3 days 29, 6 days 44, 14 days 57
    ///   kinds   up to 25:  25 x (1 - 0.5^kinds)       1 kind 12.5, 2 kinds 19, 3 kinds 22
    ///   amount  up to 15:  15 x (1 - e^-(episodes + hours) / 8)
    ///   then halved for every 7 days since it was last seen.
    ///
    /// Separate days weigh most because coming back is what makes a repeat: one episode, however long, cannot
    /// score above 39.5, and the same thing on three separate days always scores above 46. Kinds come next:
    /// a program that both leaks and crashes says more than one that leaks twice as long. The amount only
    /// separates records that are otherwise alike. Each part levels off, so no single number runs away.
    /// </summary>
    public static double Score(int kinds, int days, int episodes, double minutes, double daysSinceLast)
    {
        if (kinds <= 0 || days <= 0) return 0;
        double fromDays = 60 * (1 - Math.Pow(0.8, days));
        double fromKinds = 25 * (1 - Math.Pow(0.5, kinds));
        double fromAmount = 15 * (1 - Math.Exp(-(Math.Max(0, episodes) + Math.Max(0, minutes) / 60) / 8));
        double fade = Math.Pow(0.5, Math.Max(0, daysSinceLast) / 7);
        return Math.Round(Math.Clamp((fromDays + fromKinds + fromAmount) * fade, 0, 100), 1);
    }

    private static double ScoreOf(Program program, DateTimeOffset now) => Score(
        program.Tallies.Count,
        program.Tallies.SelectMany(t => t.Days.Keys).Distinct(StringComparer.Ordinal).Count(),
        program.Tallies.Sum(t => t.Episodes),
        program.Tallies.Sum(t => t.Minutes),
        (now - LastSeenOf(program)).TotalDays);

    private static DateTimeOffset LastSeenOf(Program program) => program.Tallies.Count == 0 ? default : program.Tallies.Max(t => t.LastSeen);

    /// <summary>Forgets what is past its keep time, and the least notable programs when there are too many.</summary>
    private void Prune(DateTimeOffset now)
    {
        string oldestDay = LocalDay.Key(now - Keep, _zone);
        foreach (var (name, program) in _programs.ToList())
        {
            program.Tallies.RemoveAll(t => now - t.LastSeen > Keep);
            foreach (var tally in program.Tallies)
            {
                foreach (string day in tally.Days.Keys.Where(d => string.CompareOrdinal(d, oldestDay) < 0).ToList()) tally.Days.Remove(day);
                // A tally always has the day it was last seen on, whatever a damaged or hand-made file said.
                if (tally.Days.Count == 0) tally.Days[LocalDay.Key(tally.LastSeen, _zone)] = 1;
            }
            if (program.Tallies.Count > 0) continue;
            _programs.Remove(name);
            _changed = true;
            Version++;
        }

        if (_programs.Count <= MaxPrograms) return;
        foreach (var extra in _programs.Values.OrderByDescending(p => ScoreOf(p, now)).ThenByDescending(LastSeenOf).Skip(MaxPrograms).ToList())
            _programs.Remove(extra.Name);
        _changed = true;
        Version++;
    }

    // --- usual ranges ---

    /// <summary>
    /// Takes in one sample of every process. Called every second, so the per-process work is one dictionary
    /// lookup and a few additions; everything else happens once a minute.
    /// </summary>
    /// <param name="all">Every running process, untrimmed.</param>
    public void ObserveUsage(IReadOnlyList<ProcessInfo> all, double elapsedSeconds, DateTimeOffset now)
    {
        if (!(elapsedSeconds > 0) || double.IsInfinity(elapsedSeconds)) return;

        lock (_gate)
        {
            if (now > _latest) _latest = now;
            // Which day it is gets looked at on the first sample and then once a minute, not every second.
            if (!_dayKnown) StartDay(LocalDay.Of(now, _zone));

            _tick++;
            // By index: enumerating through the interface would allocate an enumerator every second.
            for (int i = 0; i < all.Count; i++)
            {
                var process = all[i];
                if (!_usage.TryGetValue(process.Name, out var usage))
                {
                    usage = Admit(process.Name, now);
                    if (usage is null) continue;
                }
                if (usage.Ignored) continue;

                if (usage.Tick != _tick)
                {
                    usage.Tick = _tick;
                    usage.Seconds += elapsedSeconds;
                }
                usage.Sum[Memory] += process.PrivateBytes * elapsedSeconds;
                usage.Sum[Cpu] += process.CpuPercent * elapsedSeconds;
                usage.Sum[Handles] += process.Handles * elapsedSeconds;
            }

            _minuteSeconds += elapsedSeconds;
            if (_minuteSeconds >= 60) CloseMinute(now);
        }
    }

    /// <summary>Makes room for a program not seen before. Null when every slot is taken by something running now.</summary>
    private Usage? Admit(string name, DateTimeOffset now)
    {
        if (_baselines >= MaxBaselines)
        {
            if (_full) return null;
            // The least recently seen goes. One that was seen this very minute is still running, and dropping
            // it would only swap two programs back and forth every second.
            var oldest = _usage.Values.Where(u => !u.Ignored && u.Seconds == 0).MinBy(u => u.LastSeen);
            if (oldest is null)
            {
                _full = true; // until the minute ends
                return null;
            }
            _usage.Remove(oldest.Name);
            _baselines--;
        }

        var usage = new Usage { Name = name, LastSeen = now };
        _usage[name] = usage;
        _baselines++;
        return usage;
    }

    /// <summary>Folds the minute just watched into each program's day, and looks for unusual use.</summary>
    private void CloseMinute(DateTimeOffset now)
    {
        foreach (var usage in _usage.Values)
        {
            if (usage.Ignored) continue;
            // A program that was there for under half the minute has no fair average for it.
            bool present = usage.Seconds >= _minuteSeconds / 2;
            if (present)
            {
                usage.LastSeen = now;
                usage.TodayMinutes++;
                for (int m = 0; m < Metrics; m++)
                {
                    double value = usage.Sum[m] / usage.Seconds;
                    if (m == Memory) value /= 1 << 20;
                    usage.Latest[m] = value;
                    var counts = usage.Today[m] ??= new ushort[Bins];
                    int bin = BinOf(value, Kinds[m].Smallest);
                    if (counts[bin] < ushort.MaxValue) counts[bin]++;
                }
            }

            for (int m = 0; m < Metrics; m++)
            {
                bool above = present && usage.UsualDays > 0 && usage.Latest[m] > UnusualAbove(usage.UsualHigh[m], Kinds[m].Floor);
                if (above)
                {
                    usage.Streak[m]++;
                    if (usage.Streak[m] >= UnusualAfterMinutes)
                    {
                        usage.Unusual[m] = true;
                        // Noted every minute it holds, so the ledger sees one episode as long as it lasted.
                        Note(UnusualOffence(usage, m, now));
                    }
                }
                else
                {
                    usage.Streak[m] = 0;
                    if (usage.Unusual[m])
                    {
                        usage.Unusual[m] = false;
                        Version++;
                    }
                }
                usage.Sum[m] = 0;
            }
            usage.Seconds = 0;
        }

        _minuteSeconds = 0;
        _full = false;
        _usageChanged = true;

        // The minute just folded belonged to the day it started in; only now may the day move on.
        var day = LocalDay.Of(now, _zone);
        if (day != _today) StartDay(day);
    }

    /// <summary>The line a program must cross: double its usual high, and at least a fixed step above it.</summary>
    public static double UnusualAbove(double usualHigh, double floor) => Math.Max(2 * usualHigh, usualHigh + floor);

    private static Offence UnusualOffence(Usage usage, int m, DateTimeOffset now)
    {
        var kind = Kinds[m];
        string F(double v) => Shown(v / kind.ShownPer, kind);
        string what = m switch
        {
            Memory => $"Holding {F(usage.Latest[m])} GB of memory; it usually holds {F(usage.UsualLow[m])} to {F(usage.UsualHigh[m])} GB",
            Cpu => $"Using {F(usage.Latest[m])}% of the CPU; it usually uses {F(usage.UsualLow[m])} to {F(usage.UsualHigh[m])}%",
            _ => $"Holding {F(usage.Latest[m])} handles; it usually holds {F(usage.UsualLow[m])} to {F(usage.UsualHigh[m])}",
        };
        return new Offence(usage.Name, OffenceKind.UnusualUse, now, Math.Round(usage.Latest[m] / kind.ShownPer, 2), kind.Unit,
            $"{what} (from {usage.UsualDays} days on this PC).");
    }

    private static string Shown(double value, Metric kind) =>
        value.ToString(kind.Unit == "handles" ? "#,0" : "0.#", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Closes the day that was being counted and starts the new one.</summary>
    private void StartDay(DateOnly day)
    {
        string key = LocalDay.Key(day);
        _dayKnown = true;
        if (_todayKey.Length > 0 && _todayKey != key) CloseDay();
        _today = day;
        _todayKey = key;

        string oldest = LocalDay.Key(day.AddDays(-ChartDays));
        _daysWatched.Add(key);
        _daysWatched.RemoveWhere(d => string.CompareOrdinal(d, oldest) <= 0);

        foreach (var (name, usage) in _usage.ToList())
        {
            if (usage.Ignored) continue;
            usage.Days.RemoveAll(d => string.CompareOrdinal(d.D, oldest) <= 0);
            if (usage.Days.Count == 0 && usage.TodayMinutes == 0 && usage.Seconds == 0)
            {
                _usage.Remove(name);
                _baselines--;
                continue;
            }
            SetUsual(usage);
        }
        _usageChanged = true;
        Version++;
    }

    /// <summary>Turns each program's minute counts for the day into one row: minutes, low and high.</summary>
    private void CloseDay()
    {
        foreach (var usage in _usage.Values)
        {
            if (usage.Ignored || usage.TodayMinutes == 0) continue;
            var row = new UsageDay { D = _todayKey, N = usage.TodayMinutes, Low = new float[Metrics], High = new float[Metrics] };
            for (int m = 0; m < Metrics; m++)
            {
                var counts = usage.Today[m];
                if (counts is null) continue;
                row.Low[m] = (float)Percentile(counts, 0.10, Kinds[m].Smallest);
                row.High[m] = (float)Percentile(counts, 0.90, Kinds[m].Smallest);
                Array.Clear(counts);
            }
            // The same day twice (the clock was set back) keeps the fuller of the two.
            var had = usage.Days.Find(d => d.D == row.D);
            if (had is null) usage.Days.Add(row);
            else if (row.N > had.N) usage.Days[usage.Days.IndexOf(had)] = row;
            usage.TodayMinutes = 0;
        }
    }

    /// <summary>
    /// The usual range: the median of the daily lows to the median of the daily highs, over earlier days
    /// only. Today is left out so that a program running away today cannot raise the bar it is judged by.
    /// </summary>
    private void SetUsual(Usage usage)
    {
        var days = usage.Days.Where(d => string.CompareOrdinal(d.D, _todayKey) < 0 && d.Low.Length == Metrics && d.High.Length == Metrics).ToList();
        if (days.Count < UsualMinDays || days.Sum(d => d.N) < UsualMinMinutes)
        {
            usage.UsualDays = 0;
            return;
        }
        usage.UsualDays = days.Count;
        for (int m = 0; m < Metrics; m++)
        {
            usage.UsualLow[m] = Median(days.Select(d => (double)d.Low[m]));
            usage.UsualHigh[m] = Median(days.Select(d => (double)d.High[m]));
        }
    }

    private static double Median(IEnumerable<double> values)
    {
        double[] sorted = [.. values.Order()];
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    private static int BinOf(double value, double smallest) =>
        !(value >= smallest) ? 0 : Math.Min(Bins - 1, 1 + (int)(Math.Log2(value / smallest) * BinsPerDoubling));

    // The middle of the bin, on the same doubling scale the bins are cut on.
    private static double ValueOf(int bin, double smallest) => bin == 0 ? 0 : smallest * Math.Pow(2, (bin - 0.5) / BinsPerDoubling);

    private static double Percentile(ushort[] counts, double share, double smallest)
    {
        int total = 0;
        foreach (ushort c in counts) total += c;
        if (total == 0) return 0;
        int rank = Math.Max(1, (int)Math.Ceiling(share * total)), seen = 0;
        for (int bin = 0; bin < counts.Length; bin++)
        {
            seen += counts[bin];
            if (seen >= rank) return ValueOf(bin, smallest);
        }
        return ValueOf(counts.Length - 1, smallest);
    }

    // --- the dashboard's copy ---

    public LedgerInfo Report(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (now > _latest) _latest = now;
            var today = LocalDay.Of(now, _zone);
            string oldestDay = LocalDay.Key(now - Keep, _zone);
            string oldestWatched = LocalDay.Key(today.AddDays(-ChartDays));
            string todayKey = LocalDay.Key(today);

            var info = new LedgerInfo
            {
                ProgramsKnown = _usage.Values.Count(u => !u.Ignored && u.UsualDays > 0),
                DaysWatched = _daysWatched.Count(d => string.CompareOrdinal(d, oldestWatched) > 0 && string.CompareOrdinal(d, todayKey) <= 0),
            };

            foreach (var program in _programs.Values)
            {
                var tallies = program.Tallies.Where(t => now - t.LastSeen <= Keep).ToList();
                if (tallies.Count == 0) continue;

                int DaysOf(Tally t) => t.Days.Keys.Count(d => string.CompareOrdinal(d, oldestDay) >= 0);
                // What came back on the most days leads, then what happened most often, then what is newest.
                var ordered = tallies.OrderByDescending(DaysOf).ThenByDescending(t => t.Episodes).ThenByDescending(t => t.LastSeen).ToList();
                var lastSeen = tallies.Max(t => t.LastSeen);
                var daily = new int[ChartDays];
                for (int i = 0; i < ChartDays; i++)
                {
                    string day = LocalDay.Key(today.AddDays(i - (ChartDays - 1)));
                    daily[i] = tallies.Sum(t => t.Days.GetValueOrDefault(day));
                }

                info.Offenders.Add(new OffenderRecord
                {
                    Program = program.Name,
                    Score = ScoreOf(program, now),
                    Offences = [.. ordered.Select(t => new OffenceTally
                    {
                        Kind = t.Kind, Episodes = t.Episodes, Minutes = Math.Round(t.Minutes, 1), WorstMeasure = t.WorstMeasure, Unit = t.Unit,
                        FirstSeen = t.FirstSeen, LastSeen = t.LastSeen, LastDetail = t.LastDetail,
                    })],
                    FirstSeen = tallies.Min(t => t.FirstSeen),
                    LastSeen = lastSeen,
                    DaysSeen = tallies.SelectMany(t => t.Days.Keys).Where(d => string.CompareOrdinal(d, oldestDay) >= 0).Distinct(StringComparer.Ordinal).Count(),
                    ActiveNow = (now - lastSeen).Duration() <= ActiveWindow,
                    Summary = Summarise(ordered, DaysOf, today),
                    Daily = daily,
                });
            }
            info.Offenders = [.. info.Offenders.OrderByDescending(o => o.Score).ThenByDescending(o => o.LastSeen)];

            foreach (var usage in _usage.Values)
            {
                if (usage.Ignored) continue;
                for (int m = 0; m < Metrics; m++)
                {
                    if (!usage.Unusual[m]) continue;
                    var kind = Kinds[m];
                    info.Anomalies.Add(new UsageAnomaly
                    {
                        Program = usage.Name, Metric = kind.Name, Unit = kind.Unit, DaysOfHistory = usage.UsualDays,
                        Now = Math.Round(usage.Latest[m] / kind.ShownPer, 2),
                        UsualLow = Math.Round(usage.UsualLow[m] / kind.ShownPer, 2),
                        UsualHigh = Math.Round(usage.UsualHigh[m] / kind.ShownPer, 2),
                    });
                }
            }
            info.Anomalies = [.. info.Anomalies.OrderBy(a => a.Program, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Metric, StringComparer.Ordinal)];

            // The oldest thing on record: the first sighting still kept, or the first day usage was watched.
            DateTimeOffset? since = info.Offenders.Count > 0 ? info.Offenders.Min(o => o.FirstSeen) : null;
            if (_daysWatched.Min is { } first && LocalDay.TryParse(first, out var firstDay))
            {
                var start = new DateTimeOffset(firstDay.ToDateTime(TimeOnly.MinValue), _zone.GetUtcOffset(firstDay.ToDateTime(TimeOnly.MinValue)));
                if (since is null || start < since) since = start;
            }
            info.Since = since ?? default;
            return info;
        }
    }

    /// <summary>What each kind is called, and whether it lasts (counted in days) or happens (counted in times).</summary>
    private static (string Phrase, bool Lasts) Words(OffenceKind kind) => kind switch
    {
        OffenceKind.MemoryLeak => ("Leaked memory", true),
        OffenceKind.HandleLeak => ("Leaked handles", true),
        OffenceKind.ConstantWriter => ("Wrote constantly", true),
        OffenceKind.BackgroundCpu => ("Kept the CPU busy in the background", true),
        OffenceKind.BackgroundGpu => ("Kept the GPU busy in the background", true),
        OffenceKind.RestartLoop => ("Kept restarting", true),
        OffenceKind.Crash => ("Crashed", false),
        OffenceKind.Hang => ("Stopped responding", false),
        OffenceKind.UnusualUse => ("Used far more than usual", true),
        OffenceKind.BackgroundBursts => ("Had repeated bursts in the background", false),
        _ => ("Was noted", false),
    };

    /// <summary>One plain line: what was seen and how often. It says nothing about why, and gives no advice.</summary>
    private string Summarise(List<Tally> ordered, Func<Tally, int> daysOf, DateOnly today)
    {
        string Part(Tally t)
        {
            var (phrase, lasts) = Words(t.Kind);
            int days = daysOf(t);
            if (lasts && days > 1) return $"{phrase} on {days} days";
            if (t.Episodes <= 1) return $"{phrase} once";
            return lasts ? $"{phrase} {t.Episodes} times in one day" : $"{phrase} {t.Episodes} times";
        }
        static string Lower(string s) => char.ToLowerInvariant(s[0]) + s[1..];

        var first = ordered[0];
        if (ordered.Count == 1)
        {
            int ago = today.DayNumber - LocalDay.Of(first.LastSeen, _zone).DayNumber;
            string when = ago <= 0 ? "today" : ago == 1 ? "yesterday" : ago < 14 ? $"{ago} days ago" : $"{ago / 7} weeks ago";
            return first.Episodes <= 1 && daysOf(first) <= 1 ? $"{Words(first.Kind).Phrase} {when}" : $"{Part(first)}, last {when}";
        }
        if (ordered.Count == 2) return $"{Part(first)} and {Lower(Part(ordered[1]))}";
        int more = ordered.Count - 2;
        return $"{Part(first)}, {Lower(Part(ordered[1]))} and {more} other {(more == 1 ? "thing" : "things")}";
    }

    // --- the file ---

    /// <summary>
    /// Writes the ledger if anything changed: at most once a minute for sightings, and every ten minutes when
    /// only the usual ranges moved. <paramref name="force"/> writes now (shutdown). A failure is logged and
    /// tried again a minute later.
    /// </summary>
    public void Save(DateTimeOffset now, bool force = false)
    {
        Stored copy;
        lock (_gate)
        {
            if (now > _latest) _latest = now;
            Prune(now);
            if (_file is null || _file.Newer) return;

            var since = (now - _lastSave).Duration();
            bool due = force ? _changed || _usageChanged : (_changed && since >= SaveEvery) || (_usageChanged && since >= SaveUsageEvery);
            if (!due) return;

            copy = Copy();
            _changed = _usageChanged = false;
            _lastSave = now;
        }

        // Written outside the gate: a slow disk must not hold up the sampling thread's next Note.
        bool saved;
        lock (_saveGate) saved = _file.Save(copy, now);
        if (!saved) lock (_gate) _changed = true;
    }

    private Stored Copy() => new()
    {
        Today = _todayKey,
        DaysWatched = [.. _daysWatched],
        Programs = [.. _programs.Values.Select(p => new Program
        {
            Name = p.Name,
            Tallies = [.. p.Tallies.Select(t => new Tally
            {
                Kind = t.Kind, Episodes = t.Episodes, Minutes = t.Minutes, WorstMeasure = t.WorstMeasure, Unit = t.Unit, FirstSeen = t.FirstSeen,
                LastSeen = t.LastSeen, EpisodeStart = t.EpisodeStart, LastDetail = t.LastDetail, Days = new(t.Days),
            })],
        })],
        // Finished days are never changed once written, so the rows themselves can be shared with the copy.
        Usage = [.. _usage.Values.Where(u => !u.Ignored && (u.Days.Count > 0 || u.TodayMinutes > 0)).Select(u => new StoredUsage
        {
            Name = u.Name, LastSeen = u.LastSeen, Days = [.. u.Days], TodayMinutes = u.TodayMinutes,
            Today = [.. u.Today.Select(Pairs)],
        })],
    };

    private static int[] Pairs(ushort[]? counts)
    {
        if (counts is null) return [];
        var pairs = new List<int>();
        for (int bin = 0; bin < counts.Length; bin++)
        {
            if (counts[bin] == 0) continue;
            pairs.Add(bin);
            pairs.Add(counts[bin]);
        }
        return [.. pairs];
    }

    private void Restore(Stored stored)
    {
        foreach (var program in stored.Programs ?? [])
        {
            string name = FileName(program?.Name);
            if (name.Length == 0 || program!.Tallies is null) continue;
            program.Name = name;
            program.Tallies.RemoveAll(t => t is null);
            foreach (var tally in program.Tallies)
            {
                tally.Days ??= [];
                tally.Unit ??= "";
                tally.LastDetail ??= "";
            }
            // One tally per kind, whatever the file says.
            program.Tallies = [.. program.Tallies.GroupBy(t => t.Kind).Select(g => g.First())];
            if (program.Tallies.Count > 0) _programs[name] = program;
        }

        foreach (string day in stored.DaysWatched ?? [])
            if (LocalDay.TryParse(day, out _)) _daysWatched.Add(day);

        if (LocalDay.TryParse(stored.Today, out var today))
        {
            _today = today;
            _todayKey = stored.Today;
        }

        foreach (var kept in (stored.Usage ?? []).Where(u => u is not null && !string.IsNullOrWhiteSpace(u.Name)).OrderByDescending(u => u.LastSeen).Take(MaxBaselines))
        {
            if (_usage.ContainsKey(kept.Name)) continue;
            var usage = new Usage
            {
                Name = kept.Name, LastSeen = kept.LastSeen,
                Days = [.. (kept.Days ?? []).Where(d => d is not null && LocalDay.TryParse(d.D, out _) && d.Low?.Length == Metrics && d.High?.Length == Metrics)],
            };
            // Today's counts only mean something if the day they belong to is known.
            if (_todayKey.Length > 0 && kept.Today is { Length: Metrics } && kept.TodayMinutes > 0)
            {
                usage.TodayMinutes = kept.TodayMinutes;
                for (int m = 0; m < Metrics; m++)
                {
                    int[] pairs = kept.Today[m] ?? [];
                    var counts = usage.Today[m] = new ushort[Bins];
                    for (int i = 0; i + 1 < pairs.Length; i += 2)
                        if (pairs[i] >= 0 && pairs[i] < Bins) counts[pairs[i]] = (ushort)Math.Clamp(pairs[i + 1], 0, ushort.MaxValue);
                }
            }
            _usage[usage.Name] = usage;
            _baselines++;
            if (_todayKey.Length > 0) SetUsual(usage);
        }
    }
}
