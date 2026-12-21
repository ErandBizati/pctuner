using PcTuner.Core.Store;

namespace PcTuner.Core.Watch;

/// <summary>
/// Timed watches on programs: "watch chrome.exe for 30 minutes and tell me what it did". Each second the
/// collector hands over the full process list; every running watch adds up the processes of its program and
/// keeps totals, peaks and two small traces. When the time is up the watch becomes a report with a short
/// summary in plain words.
///
/// - Times come from the snapshot (and from the caller for a command), as in the history store, so a
///   recording played back gives the same report. The clock is only asked when a command carries no time.
/// - Only time that was really observed is counted. A sample after a sleep, and the time the collector was
///   not running, add nothing; the report says how much of what was asked for it actually saw.
/// - A program is its file name and nothing else. No path or command line is read, kept or written.
/// - Running watches and the newest reports are kept in one file through <see cref="SafeFile{T}"/>, so a
///   watch carries on after the collector restarts. The collector is the only writer of that file.
/// </summary>
public sealed class WatchRunner
{
    public const int Schema = 1;
    public const double MinMinutes = 1;
    public const double MaxMinutes = 24 * 60;
    /// <summary>Each watch walks the process list once a second, so the number at once is kept small.</summary>
    public const int MaxRunning = 8;
    public const int ReportsKept = 50;
    /// <summary>A sample that covers more than this was not a second of watching: the PC slept or the collector stalled.</summary>
    public const double GapSeconds = 10;
    /// <summary>
    /// The most points in a trace, whatever the length of the watch. A longer watch gets a wider step, so a
    /// report is the same size for one minute as for a day.
    /// </summary>
    public const int MaxTracePoints = 240;
    /// <summary>Findings kept per watch. More than this at once would be noise, and the file must stay bounded.</summary>
    public const int MaxFindings = 20;
    /// <summary>A stored watch claiming more live processes than this is not believed (Windows itself rarely runs this many).</summary>
    public const int MaxLiveProcesses = 10_000;
    /// <summary>A running watch is written this often, so a crash loses at most this much of it. A save flushes to the disk, so not every second.</summary>
    public const double SaveEverySeconds = 60;
    /// <summary>While a watch runs, <see cref="Version"/> grows this often so the dashboard sees it progress without a resend every second.</summary>
    public const double ProgressEverySeconds = 5;

    /// <summary>
    /// One watch as it is kept: the record the dashboard sees, and the running sums the record's averages and
    /// the summary are made from. Properties, not fields, because this is what goes into the file.
    /// </summary>
    private sealed class Entry
    {
        public WatchRecord Record { get; set; } = new();
        /// <summary>When it stopped being a running watch. Reports are listed newest first by this.</summary>
        public DateTimeOffset? Ended { get; set; }
        /// <summary>Whether the program has had a process at any point.</summary>
        public bool Seen { get; set; }
        /// <summary>Whether the first look has been taken. What was already running then did not "start".</summary>
        public bool Baselined { get; set; }
        public bool WasRunning { get; set; }
        /// <summary>Times it went from no process at all to running again.</summary>
        public int Relaunches { get; set; }
        public double CpuPercentSeconds { get; set; }
        public double GpuPercentSeconds { get; set; }
        public double BackgroundSeconds { get; set; }
        public double BackgroundCpuPercentSeconds { get; set; }
        // Kept as fractions: a slow trickle of a few bytes a second would round away to nothing each tick.
        public double ReadBytes { get; set; }
        public double WrittenBytes { get; set; }
        /// <summary>The furthest private memory fell below its highest point so far.</summary>
        public long LargestFallBytes { get; set; }
        /// <summary>Its processes at the last look: pid to create time. Windows reuses pids, so both are needed.</summary>
        public Dictionary<int, long> Live { get; set; } = [];
        /// <summary>Null where nothing was observed. JSON cannot hold "not a number", so the file holds null and the report NaN.</summary>
        public List<float?> Cpu { get; set; } = [];
        public List<float?> Private { get; set; } = [];
        // The trace point being filled.
        public int Bucket { get; set; } = -1;
        public double BucketSeconds { get; set; }
        public double BucketCpu { get; set; }
        public double BucketPrivate { get; set; }
    }

    private sealed class Stored
    {
        public List<Entry> Watches { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly SafeFile<Stored>? _file;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<Entry> _running = [];
    private readonly List<Entry> _reports = []; // newest first
    private readonly Dictionary<int, long> _now = []; // reused each look: the program's processes in this sample
    private DateTimeOffset _saved;
    private bool _unsaved;
    private double _sinceProgress;

    /// <summary>
    /// Grows when a watch starts, stops, finishes or is forgotten, and every few seconds while one is running
    /// (its numbers change every second; resending them that often would be waste).
    /// </summary>
    public int Version { get; private set; }

    /// <summary>What happened when the stored watches were read, for the log and for tests.</summary>
    public LoadOutcome LastLoad { get; } = LoadOutcome.Missing;

    /// <param name="path">The file the watches are kept in. Null keeps them in memory only.</param>
    /// <param name="clock">Asked only by <see cref="Stop(string)"/> and <see cref="Forget(string)"/>, which carry no time of their own.</param>
    public WatchRunner(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.Now);
        if (path is null) return;

        _file = new SafeFile<Stored>(path, Schema);
        var stored = _file.Load();
        LastLoad = _file.LastLoad;
        if (stored?.Watches is null) return;

        // The checksum proves the file is whole, not that it is sensible: it may have been written by hand.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int refused = 0;
        foreach (var entry in stored.Watches)
        {
            if (!Usable(entry) || !ids.Add(entry.Record.Id))
            {
                refused++;
                continue;
            }
            if (entry.Record.State != WatchState.Running) _reports.Add(entry);
            else if (_running.Count < MaxRunning && !_running.Exists(r => SameProgram(r, entry.Record.Program))) _running.Add(entry);
            else refused++;
        }
        _reports.Sort((a, b) => (b.Ended ?? b.Record.Start).CompareTo(a.Ended ?? a.Record.Start));
        if (_reports.Count > ReportsKept) _reports.RemoveRange(ReportsKept, _reports.Count - ReportsKept);
        if (refused > 0) Log.Warn($"{refused} stored watches could not be used and were dropped");
        // A watch whose time ran out while the collector was down is still listed as running here. It is
        // finished, with what it has, by the first sample or the first report: only they know what time it is.
    }

    /// <summary>Whether a stored entry can be trusted enough to carry on with, mending what can be mended.</summary>
    private static bool Usable(Entry? entry)
    {
        if (entry?.Record is not { } r || !WatchText.IsId(r.Id) || !WatchText.IsProgramName(r.Program, out _)) return false;
        if (!(r.Minutes >= MinMinutes && r.Minutes <= MaxMinutes) || !Enum.IsDefined(r.State)) return false;
        if (!(r.ObservedSeconds >= 0) || !(r.RunningSeconds >= 0)) return false;
        // A start at the edge of the calendar would overflow as soon as its end is worked out.
        if (r.Start.Year is < 2000 or > 2200) return false;

        r.Label = WatchText.CleanLabel(r.Label);
        r.Summary ??= "";
        r.Findings = [.. (r.Findings ?? []).Where(f => f is not null && !string.IsNullOrEmpty(f.Id)).Take(MaxFindings)];
        foreach (var finding in r.Findings) finding.Title ??= "";
        // The traces live in the entry; whatever the record holds is not used.
        r.CpuTrace = [];
        r.PrivateTrace = [];
        r.TraceStepSeconds = StepFor(r.Minutes);

        entry.Cpu ??= [];
        entry.Private ??= [];
        if (entry.Cpu.Count > MaxTracePoints) entry.Cpu.RemoveRange(MaxTracePoints, entry.Cpu.Count - MaxTracePoints);
        if (entry.Private.Count > MaxTracePoints) entry.Private.RemoveRange(MaxTracePoints, entry.Private.Count - MaxTracePoints);
        if (entry.Live is null || entry.Live.Count > MaxLiveProcesses)
        {
            // Without the list, what is running at the next look is taken as the starting point again.
            entry.Live = [];
            entry.Baselined = false;
        }
        return true;
    }

    /// <summary>The trace step for a watch of this length: one second, or wider so the whole watch fits in <see cref="MaxTracePoints"/>.</summary>
    private static double StepFor(double minutes) => Math.Max(1, Math.Ceiling(minutes * 60 / MaxTracePoints));

    private static DateTimeOffset EndOf(Entry entry) => entry.Record.Start.AddMinutes(entry.Record.Minutes);

    private static bool SameProgram(Entry entry, string program) => entry.Record.Program.Equals(program, StringComparison.OrdinalIgnoreCase);

    // --- commands ---

    /// <summary>
    /// Starts a watch. Everything given is treated as untrusted. Returns the new watch, or null with one plain
    /// sentence in <paramref name="refusal"/> saying why not.
    /// </summary>
    public WatchRecord? Start(string program, double minutes, string label, DateTimeOffset now, out string? refusal)
    {
        if (!WatchText.IsProgramName(program, out refusal)) return null;
        // Written so that "not a number" fails it too.
        if (!(minutes >= MinMinutes && minutes <= MaxMinutes))
        {
            refusal = $"A watch can run from {WatchText.Duration(MinMinutes * 60)} to {WatchText.Duration(MaxMinutes * 60)}.";
            return null;
        }

        lock (_gate)
        {
            FinishDue(now);
            if (_running.Exists(r => SameProgram(r, program)))
            {
                refusal = $"{program} is already being watched.";
                return null;
            }
            if (_running.Count >= MaxRunning)
            {
                refusal = $"{MaxRunning} watches are running, which is the most at once. Stop one first.";
                return null;
            }

            var entry = new Entry
            {
                Record = new WatchRecord
                {
                    Id = WatchText.NewId(), Program = program, Label = WatchText.CleanLabel(label),
                    Start = now, Minutes = minutes, State = WatchState.Running, TraceStepSeconds = StepFor(minutes),
                },
            };
            _running.Add(entry);
            Version++;
            Save(now);
            return Copy(entry);
        }
    }

    /// <summary>Ends a running watch now. It becomes a report on what it saw up to here. False when there is no such running watch.</summary>
    public bool Stop(string id) => Stop(id, _clock());

    public bool Stop(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            var entry = _running.Find(r => r.Record.Id == id);
            if (entry is null) return false;
            Finish(entry, now, WatchState.Stopped);
            Save(now);
            return true;
        }
    }

    /// <summary>Removes a report. A watch still running is not a report: stop it first. False when there is no such report.</summary>
    public bool Forget(string id) => Forget(id, _clock());

    public bool Forget(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_reports.RemoveAll(r => r.Record.Id == id) == 0) return false;
            Version++;
            Save(now);
            return true;
        }
    }

    public bool AnyRunning
    {
        get { lock (_gate) return _running.Count > 0; }
    }

    /// <summary>When the last running watch is due to end, so the collector knows how long it is still needed. Null when none is running.</summary>
    public DateTimeOffset? LatestEnd
    {
        get { lock (_gate) return _running.Count == 0 ? null : _running.Max(EndOf); }
    }

    /// <summary>What is being watched and the reports, as copies the caller may keep.</summary>
    public WatchInfo Report(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (FinishDue(now)) Save(now);
            return new WatchInfo
            {
                Running = [.. _running.Select(Copy)],
                Reports = [.. _reports.Select(Copy)],
            };
        }
    }

    /// <summary>On shutdown: writes the running watches as far as they have got.</summary>
    public void Flush(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_unsaved || _running.Count > 0) Save(now);
        }
    }

    // --- taking a sample in ---

    /// <summary>
    /// Takes in one sample. Called once a second; uses the untrimmed process list when the snapshot has one.
    /// </summary>
    /// <param name="elapsedSeconds">The time this sample covers. More than <see cref="GapSeconds"/> means the PC slept, and none of it is counted.</param>
    /// <param name="foregroundPid">The process whose window is in front, or 0.</param>
    public void Observe(Snapshot s, double elapsedSeconds, int foregroundPid)
    {
        lock (_gate)
        {
            if (_running.Count == 0) return;

            var at = s.Time;
            // A priming sample has no rates and a gap sample has rates spread over hours. Neither is a second
            // of watching, but both still show which processes exist, so starts and exits stay right.
            bool counts = !s.Priming && elapsedSeconds > 0 && elapsedSeconds <= GapSeconds;
            double elapsed = counts ? elapsedSeconds : 0;
            var processes = s.AllProcesses ?? s.Processes ?? [];

            bool finished = false;
            foreach (var entry in _running.ToArray())
            {
                double sinceStart = (at - entry.Record.Start).TotalSeconds;
                double pastEnd = (at - EndOf(entry)).TotalSeconds;
                if (sinceStart < 0)
                {
                    // The clock was set back; wait for it to catch up. A start further ahead than any watch
                    // lasts is not a correction of the clock, and waiting for it would hold a place for good.
                    if (sinceStart < -MaxMinutes * 60)
                    {
                        Finish(entry, at, entry.Seen ? WatchState.Finished : WatchState.ProgramNeverSeen);
                        finished = true;
                    }
                    continue;
                }

                // A sample that lies wholly after the end (the collector was down when the time ran out) says
                // nothing about the watched time. One that straddles the start or the end counts for its part.
                if (!(pastEnd >= elapsed && pastEnd > 0))
                    Take(entry, s, processes, Math.Max(0, Math.Min(elapsed, Math.Min(sinceStart, elapsed - Math.Max(0, pastEnd)))), foregroundPid);

                if (pastEnd >= 0)
                {
                    Finish(entry, at, entry.Seen ? WatchState.Finished : WatchState.ProgramNeverSeen);
                    finished = true;
                }
            }

            _sinceProgress += elapsed;
            if (_sinceProgress >= ProgressEverySeconds)
            {
                _sinceProgress = 0;
                Version++;
            }

            _unsaved = true;
            if (finished || (at - _saved).Duration().TotalSeconds >= SaveEverySeconds) Save(at);
        }
    }

    /// <param name="seconds">How much of this sample counts as watched time. 0 for a look that only keeps track of processes.</param>
    private void Take(Entry entry, Snapshot s, List<ProcessInfo> processes, double seconds, int foregroundPid)
    {
        var r = entry.Record;

        // Every process of the program, added up.
        int count = 0, handles = 0;
        double cpu = 0, gpu = 0, read = 0, written = 0, faults = 0;
        long privateBytes = 0, workingSet = 0, vram = 0;
        bool inFront = false;
        _now.Clear();
        foreach (var process in processes)
        {
            if (process?.Name is null || !process.Name.Equals(r.Program, StringComparison.OrdinalIgnoreCase)) continue;
            count++;
            cpu += process.CpuPercent;
            gpu += process.GpuPercent;
            read += process.ReadBytesPerSec;
            written += process.WriteBytesPerSec;
            faults += process.HardFaultsPerSec;
            handles += process.Handles;
            privateBytes += process.PrivateBytes;
            workingSet += process.WorkingSetBytes;
            vram += process.VramBytes;
            inFront |= process.Pid == foregroundPid && foregroundPid != 0;
            _now[process.Pid] = process.CreateTime;
        }
        // Each process reports its busiest engine, so several of them can add up to more than the card has.
        gpu = Math.Min(gpu, 100);

        // Starts and exits. What was already running at the first look is where the count begins.
        if (entry.Baselined)
        {
            foreach (var (pid, created) in _now)
            {
                if (!entry.Live.TryGetValue(pid, out long was)) r.Starts++;
                else if (was != created)
                {
                    // The same number on a different process: the old one ended and Windows gave its pid away.
                    r.Exits++;
                    r.Starts++;
                }
            }
            foreach (int pid in entry.Live.Keys)
                if (!_now.ContainsKey(pid)) r.Exits++;
        }
        entry.Baselined = true;
        entry.Live.Clear();
        foreach (var (pid, created) in _now) entry.Live[pid] = created;

        r.ObservedSeconds += seconds;

        bool running = count > 0;
        if (running)
        {
            // Levels are only read while it runs. Counting an absence as zero bytes would make every
            // minimum zero and every return look like growth.
            if (!entry.Seen)
            {
                entry.Seen = true;
                r.PrivateStartBytes = r.PrivateMinBytes = privateBytes;
                r.HandlesStart = handles;
            }
            else if (!entry.WasRunning) entry.Relaunches++;

            r.PrivateEndBytes = privateBytes;
            r.HandlesEnd = handles;
            if (privateBytes < r.PrivateMinBytes) r.PrivateMinBytes = privateBytes;
            if (privateBytes > r.PrivateMaxBytes) r.PrivateMaxBytes = privateBytes;
            if (r.PrivateMaxBytes - privateBytes > entry.LargestFallBytes) entry.LargestFallBytes = r.PrivateMaxBytes - privateBytes;
            if (workingSet > r.WorkingSetMaxBytes) r.WorkingSetMaxBytes = workingSet;
            if (vram > r.VramMaxBytes) r.VramMaxBytes = vram;
            if (count > r.ProcessesMax) r.ProcessesMax = count;

            if (seconds > 0)
            {
                r.RunningSeconds += seconds;
                if (cpu > r.CpuMaxPercent) r.CpuMaxPercent = cpu;
                if (gpu > r.GpuMaxPercent) r.GpuMaxPercent = gpu;
                entry.CpuPercentSeconds += cpu * seconds;
                entry.GpuPercentSeconds += gpu * seconds;
                // The averages are over the time it ran, not the time watched: "how busy was it while it was there".
                r.CpuAvgPercent = entry.CpuPercentSeconds / r.RunningSeconds;
                r.GpuAvgPercent = entry.GpuPercentSeconds / r.RunningSeconds;
                // Percent of the whole CPU, turned into seconds of one core, as the long-term checks count it.
                r.CpuSeconds += cpu / 100 * Environment.ProcessorCount * seconds;
                entry.ReadBytes += read * seconds;
                entry.WrittenBytes += written * seconds;
                r.BytesRead = (long)entry.ReadBytes;
                r.BytesWritten = (long)entry.WrittenBytes;
                r.HardFaults += faults * seconds;
                if (inFront) r.ForegroundSeconds += seconds;
                else
                {
                    entry.BackgroundSeconds += seconds;
                    entry.BackgroundCpuPercentSeconds += cpu * seconds;
                }
            }
        }
        entry.WasRunning = running;

        if (seconds <= 0) return;

        // Findings about this program, and whatever showed while it was the app the analysis is centred on.
        bool primary = s.Workload is { PrimaryPid: not 0 } workload && r.Program.Equals(workload.PrimaryName, StringComparison.OrdinalIgnoreCase);
        foreach (var finding in s.Findings ?? [])
        {
            if (finding is null || string.IsNullOrEmpty(finding.Id)) continue;
            if (!primary && !r.Program.Equals(finding.Subject, StringComparison.OrdinalIgnoreCase)) continue;

            var seen = r.Findings.Find(f => f.Id == finding.Id);
            if (seen is null)
            {
                if (r.Findings.Count >= MaxFindings) continue;
                r.Findings.Add(seen = new SessionFinding { Id = finding.Id, Severity = finding.Severity });
            }
            seen.Title = finding.Title ?? "";
            if (finding.Severity > seen.Severity) seen.Severity = finding.Severity;
            seen.Minutes += seconds / 60;
        }

        // The traces. The point is chosen by the clock, so time that was not watched stays empty and does
        // not pull the rest of the line to the left.
        double middle = (s.Time - r.Start).TotalSeconds - seconds / 2;
        int bucket = Math.Clamp((int)(middle / r.TraceStepSeconds), 0, MaxTracePoints - 1);
        if (bucket != entry.Bucket)
        {
            entry.Bucket = bucket;
            entry.BucketSeconds = entry.BucketCpu = entry.BucketPrivate = 0;
        }
        while (entry.Cpu.Count <= bucket) entry.Cpu.Add(null);
        while (entry.Private.Count <= bucket) entry.Private.Add(null);
        entry.BucketSeconds += seconds;
        entry.BucketCpu += cpu * seconds;
        entry.BucketPrivate += (double)privateBytes * seconds;
        // Not running is a real reading of nothing used, and is drawn as zero; not watched is drawn as a gap.
        entry.Cpu[bucket] = (float)(entry.BucketCpu / entry.BucketSeconds);
        entry.Private[bucket] = (float)(entry.BucketPrivate / entry.BucketSeconds);
    }

    /// <summary>Finishes every watch whose time is up. True when any was.</summary>
    private bool FinishDue(DateTimeOffset now)
    {
        bool any = false;
        foreach (var entry in _running.ToArray())
        {
            // Due, or begun so far ahead of the clock (see Observe) that it can never be watched.
            if (now < EndOf(entry) && (entry.Record.Start - now).TotalMinutes <= MaxMinutes) continue;
            Finish(entry, now, entry.Seen ? WatchState.Finished : WatchState.ProgramNeverSeen);
            any = true;
        }
        return any;
    }

    private void Finish(Entry entry, DateTimeOffset at, WatchState state)
    {
        var r = entry.Record;
        r.State = state;
        entry.Ended = at;
        // The processes still alive did not exit, and the list is of no use to a report.
        entry.Live.Clear();
        double backgroundCpu = entry.BackgroundSeconds > 0 ? entry.BackgroundCpuPercentSeconds / entry.BackgroundSeconds : 0;
        r.Summary = WatchSummary.Describe(Rounded(r), entry.Seen, entry.Relaunches, entry.LargestFallBytes, entry.BackgroundSeconds, backgroundCpu);

        _running.Remove(entry);
        _reports.Insert(0, entry);
        if (_reports.Count > ReportsKept) _reports.RemoveRange(ReportsKept, _reports.Count - ReportsKept);
        Version++;
        _unsaved = true;
    }

    private void Save(DateTimeOffset now)
    {
        _saved = now;
        if (_file is null || _file.Newer) return;
        // A failed write is logged by the file and tried again at the next save.
        if (_file.Save(new Stored { Watches = [.. _running, .. _reports] }, now)) _unsaved = false;
    }

    // --- copies for the dashboard ---

    private static WatchRecord Copy(Entry entry)
    {
        var copy = Rounded(entry.Record);
        copy.CpuTrace = [.. entry.Cpu.Select(v => v ?? float.NaN)];
        copy.PrivateTrace = [.. entry.Private.Select(v => v ?? float.NaN)];
        return copy;
    }

    /// <summary>A separate copy with the figures rounded for reading. The kept record stays exact, so rounding never adds up.</summary>
    private static WatchRecord Rounded(WatchRecord r) => new()
    {
        Id = r.Id, Program = r.Program, Label = r.Label, Start = r.Start, Minutes = r.Minutes, State = r.State,
        ObservedSeconds = Math.Round(r.ObservedSeconds, 1),
        RunningSeconds = Math.Round(r.RunningSeconds, 1),
        CpuAvgPercent = Math.Round(r.CpuAvgPercent, 1),
        CpuMaxPercent = Math.Round(r.CpuMaxPercent, 1),
        CpuSeconds = Math.Round(r.CpuSeconds, 1),
        GpuAvgPercent = Math.Round(r.GpuAvgPercent, 1),
        GpuMaxPercent = Math.Round(r.GpuMaxPercent, 1),
        PrivateStartBytes = r.PrivateStartBytes, PrivateEndBytes = r.PrivateEndBytes,
        PrivateMinBytes = r.PrivateMinBytes, PrivateMaxBytes = r.PrivateMaxBytes,
        WorkingSetMaxBytes = r.WorkingSetMaxBytes, VramMaxBytes = r.VramMaxBytes,
        BytesRead = r.BytesRead, BytesWritten = r.BytesWritten,
        HardFaults = Math.Round(r.HardFaults),
        HandlesStart = r.HandlesStart, HandlesEnd = r.HandlesEnd,
        ProcessesMax = r.ProcessesMax, Starts = r.Starts, Exits = r.Exits,
        ForegroundSeconds = Math.Round(r.ForegroundSeconds, 1),
        Findings = [.. r.Findings.OrderByDescending(f => f.Minutes)
            .Select(f => new SessionFinding { Id = f.Id, Title = f.Title, Severity = f.Severity, Minutes = Math.Round(f.Minutes, 2) })],
        TraceStepSeconds = r.TraceStepSeconds,
        Summary = r.Summary,
    };
}
