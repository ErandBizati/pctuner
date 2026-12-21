using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcTuner.Core.Store;

/// <summary>
/// The last day of readings at one point a minute, the findings that came and went, and the sessions of the
/// primary app, all kept across restarts of the collector.
///
/// - Minutes and marks go to one file per local day, <c>yyyy-MM-dd.jsonl</c>, one line each. A line is only
///   ever added, and the file is opened, written and closed each time, so a crash can cost at most the line
///   being written. Reading skips whatever is not a whole line.
/// - Sessions go to <c>sessions.json</c> through <see cref="SafeFile{T}"/>.
///
/// Every time comes from the snapshot, never from the clock, so a recording played back gives the same
/// history. Only the sweep of old files asks the clock what day it is.
/// </summary>
public sealed class HistoryStore
{
    public const int Schema = 1;
    public const int KeepDays = 30;
    /// <summary>A day file larger than this is left alone for the rest of the day. An ordinary day is about a third of a megabyte.</summary>
    public const long MaxDayBytes = 8L << 20;
    public const int MaxSessions = 200;
    public const int SessionsShown = 50;
    /// <summary>The primary app may be gone this long (alt-tab, a loading screen) and it is still the same session.</summary>
    public static readonly TimeSpan SessionGap = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan ShortestSession = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan SaveSessionsEvery = TimeSpan.FromMinutes(5);
    private const int Points = 24 * 60;
    private const int TopPrograms = 3;

    /// <summary>One line of a day file: a minute's readings, or a mark when <see cref="Mark"/> is set.</summary>
    private sealed class Line
    {
        public DateTimeOffset T { get; set; }
        /// <summary>Seconds of the minute that were watched. Two lines for one minute are weighed by it.</summary>
        public float Secs { get; set; }
        public float? Cpu { get; set; }
        public float? Gpu { get; set; }
        public float? Mem { get; set; }
        public float? Commit { get; set; }
        public float? GpuTemp { get; set; }
        public float? Core { get; set; }
        public List<TopProgram>? Top { get; set; }
        public TimelineMark? Mark { get; set; }
    }

    private sealed class TopProgram
    {
        public string N { get; set; } = "";
        public float P { get; set; }
    }

    private sealed class StoredSessions
    {
        public List<SessionRecord> Sessions { get; set; } = [];
    }

    // A reading that was not there is left out of the line: JSON has no way to write "not a number".
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private struct Point
    {
        public float Secs, Cpu, Gpu, Mem, Commit, GpuTemperature, Core;
    }

    /// <summary>A mean that copes with a reading being absent for part of the time.</summary>
    private struct Mean
    {
        private double _sum, _seconds;
        public void Add(double value, double seconds)
        {
            if (!double.IsFinite(value)) return;
            _sum += value * seconds;
            _seconds += seconds;
        }
        public readonly double Seconds => _seconds;
        public readonly double Sum => _sum;
        public readonly float Value => _seconds > 0 ? (float)Math.Round(_sum / _seconds, 1) : float.NaN;
        public static Mean Of(double value, double seconds)
        {
            var mean = new Mean();
            mean.Add(value, seconds);
            return mean;
        }
    }

    private sealed class Running
    {
        public required string Program;
        public DateTimeOffset Start, LastActive;
        public Mean Cpu, Gpu, Fps, LowFps;
        public double MaxCpu;
        public double? MaxGpuTemperature;
        public long PeakVramBytes, PeakPrivateBytes;
        public readonly Dictionary<string, SessionFinding> Findings = new(StringComparer.Ordinal);
    }

    private readonly object _gate = new();
    private readonly string? _folder;
    private readonly SafeFile<StoredSessions>? _sessionsFile;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _zone;

    private readonly Dictionary<long, Point> _points = [];
    private readonly List<TimelineMark> _marks = [];
    private readonly SortedSet<string> _days = new(StringComparer.Ordinal); // days with anything on record
    private Dictionary<string, Finding> _showing = new(StringComparer.Ordinal);
    private Dictionary<string, Finding> _spare = new(StringComparer.Ordinal);

    // The minute being watched.
    private long _minute = long.MinValue;
    private double _seconds;
    private Mean _cpu, _gpu, _memory, _commit;
    private float _gpuTemperature = float.NaN, _core = float.NaN;
    private readonly Dictionary<string, double> _programCpu = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<Running> _open = [];
    private List<SessionRecord> _sessions = []; // finished, newest first
    private DateTimeOffset _sessionsSaved;
    private bool _sessionsChanged;

    private string _fullDay = "";   // the day whose file has reached its size limit
    private string _sweptDay = "";

    /// <summary>Grows each completed minute, when a session starts or ends, and when a finding appears or clears.</summary>
    public int Version { get; private set; }

    /// <summary>Lines in the day files that could not be read when the history was loaded (a torn write, a hand edit).</summary>
    public int SkippedLines { get; private set; }

    /// <param name="folder">Where the day files go. Null keeps everything in memory only.</param>
    /// <param name="clock">Only used to decide which files are too old to keep and which to read back.</param>
    /// <param name="zone">Whose calendar days the files are named after. The PC's own, unless a test says otherwise.</param>
    /// <param name="sessionsPath">Where the sessions are kept; <c>sessions.json</c> in <paramref name="folder"/> unless given.</param>
    public HistoryStore(string? folder = null, Func<DateTimeOffset>? clock = null, TimeZoneInfo? zone = null, string? sessionsPath = null)
    {
        _folder = folder;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _zone = zone ?? TimeZoneInfo.Local;
        if (folder is null) return;

        var now = _clock();
        Sweep(now);
        ReadBack(now);

        _sessionsFile = new SafeFile<StoredSessions>(sessionsPath ?? Path.Combine(folder, "sessions.json"), Schema);
        var stored = _sessionsFile.Load();
        if (stored?.Sessions is null) return;
        _sessions = [.. stored.Sessions.Where(s => s is not null && !string.IsNullOrEmpty(s.Program)).OrderByDescending(s => s.End).Take(MaxSessions)];
        foreach (var session in _sessions)
        {
            // Saved while it ran, and the collector never got to close it: it ended when it was last saved.
            session.Running = false;
            session.Findings ??= [];
        }
    }

    // --- taking a sample in ---

    /// <summary>Takes in one analysed sample. Its findings, workload and frame figures are expected to be set.</summary>
    public void Observe(Snapshot s, double elapsedSeconds)
    {
        if (!(elapsedSeconds > 0) || double.IsInfinity(elapsedSeconds)) return;

        lock (_gate)
        {
            var at = s.Time;
            long minute = at.UtcTicks / TimeSpan.TicksPerMinute;
            if (minute != _minute)
            {
                CompleteMinute();
                _minute = minute;
            }

            // Sessions the primary app has been away from for too long ended when it was last seen. That is
            // also what ends one over a sleep: no sample arrives, then one arrives hours later.
            for (int i = _open.Count - 1; i >= 0; i--)
                if ((at - _open[i].LastActive).Duration() >= SessionGap) Close(_open[i], at);

            Running? session = null;
            string primary = s.Workload.PrimaryName ?? "";
            if (s.Workload.PrimaryPid != 0 && primary.Length > 0)
            {
                session = _open.Find(o => o.Program.Equals(primary, StringComparison.OrdinalIgnoreCase));
                if (session is null)
                {
                    _open.Add(session = Resume(primary, at) ?? new Running { Program = primary, Start = at });
                    Version++;
                }
            }

            // One pass over the processes serves both the minute's busiest programs and the session's peaks.
            long vram = 0, privateBytes = 0;
            var processes = s.AllProcesses ?? s.Processes;
            for (int i = 0; i < processes.Count; i++)
            {
                var process = processes[i];
                CollectionsMarshal.GetValueRefOrAddDefault(_programCpu, process.Name, out _) += process.CpuPercent * elapsedSeconds;
                if (session is not null && process.Name.Equals(session.Program, StringComparison.OrdinalIgnoreCase))
                {
                    vram += process.VramBytes;
                    privateBytes += process.PrivateBytes;
                }
            }

            double gpu = double.NaN, temperature = double.NaN;
            foreach (var card in s.Gpus)
            {
                if (!(gpu >= card.UtilPercent)) gpu = card.UtilPercent; // the busiest card
                if (card.TemperatureC is { } c && !(temperature >= c)) temperature = c;
            }
            double core = double.NaN;
            foreach (double percent in s.Cpu.CorePercent)
                if (!(core >= percent)) core = percent;

            _seconds += elapsedSeconds;
            _cpu.Add(s.Cpu.TotalPercent, elapsedSeconds);
            _gpu.Add(gpu, elapsedSeconds);
            if (s.Memory.TotalBytes > 0) _memory.Add(100.0 * (s.Memory.TotalBytes - s.Memory.AvailableBytes) / s.Memory.TotalBytes, elapsedSeconds);
            if (s.Memory.CommitLimitBytes > 0) _commit.Add(100.0 * s.Memory.CommitBytes / s.Memory.CommitLimitBytes, elapsedSeconds);
            if (!(_gpuTemperature >= temperature)) _gpuTemperature = (float)temperature;
            if (!(_core >= core)) _core = (float)core;

            NoteFindings(s.Findings, at);

            if (session is not null)
            {
                session.LastActive = at;
                session.Cpu.Add(s.Cpu.TotalPercent, elapsedSeconds);
                session.Gpu.Add(gpu, elapsedSeconds);
                if (s.Cpu.TotalPercent > session.MaxCpu) session.MaxCpu = s.Cpu.TotalPercent;
                if (!double.IsNaN(temperature) && !(session.MaxGpuTemperature >= temperature)) session.MaxGpuTemperature = temperature;
                if (vram > session.PeakVramBytes) session.PeakVramBytes = vram;
                if (privateBytes > session.PeakPrivateBytes) session.PeakPrivateBytes = privateBytes;

                // Frame figures only count when they are this program's, and only for the time they were there.
                if (s.Frames is { Fps: > 0 } frames && frames.Program.Equals(session.Program, StringComparison.OrdinalIgnoreCase))
                {
                    session.Fps.Add(frames.Fps, elapsedSeconds);
                    session.LowFps.Add(frames.LowFps, elapsedSeconds);
                }

                foreach (var finding in s.Findings)
                {
                    if (!session.Findings.TryGetValue(finding.Id, out var seen))
                        session.Findings[finding.Id] = seen = new SessionFinding { Id = finding.Id, Severity = finding.Severity };
                    seen.Title = finding.Title;
                    if (finding.Severity > seen.Severity) seen.Severity = finding.Severity;
                    seen.Minutes += elapsedSeconds / 60;
                }
            }

            // While a session runs it is written every few minutes, so a crash cannot lose more than that.
            if (_open.Count > 0 && (at - _sessionsSaved).Duration() >= SaveSessionsEvery) SaveSessions(at, includeRunning: true);
        }
    }

    /// <summary>A mark for every finding that appeared or went since the sample before.</summary>
    private void NoteFindings(List<Finding> findings, DateTimeOffset at)
    {
        var now = _spare;
        now.Clear();
        foreach (var finding in findings)
        {
            if (finding.Id.Length == 0) continue;
            now[finding.Id] = finding;
            if (!_showing.ContainsKey(finding.Id)) AddMark(finding, at, raised: true);
        }
        foreach (var was in _showing)
            if (!now.ContainsKey(was.Key)) AddMark(was.Value, at, raised: false);

        _spare = _showing;
        _showing = now;
    }

    private void AddMark(Finding finding, DateTimeOffset at, bool raised)
    {
        var mark = new TimelineMark { At = at, Id = finding.Id, Title = finding.Title, Severity = finding.Severity, Raised = raised };
        _marks.Add(mark);
        Append(at, new Line { T = at, Mark = mark });
        Version++;
    }

    private void CompleteMinute()
    {
        if (_seconds > 0)
        {
            var point = new Point
            {
                Secs = (float)Math.Round(_seconds, 1),
                Cpu = _cpu.Value, Gpu = _gpu.Value, Mem = _memory.Value, Commit = _commit.Value,
                GpuTemperature = _gpuTemperature, Core = _core,
            };
            var at = new DateTimeOffset(_minute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
            var local = TimeZoneInfo.ConvertTime(at, _zone);

            double seconds = _seconds;
            Append(local, new Line
            {
                T = local, Secs = point.Secs,
                Cpu = OrNull(point.Cpu), Gpu = OrNull(point.Gpu), Mem = OrNull(point.Mem), Commit = OrNull(point.Commit),
                GpuTemp = OrNull(point.GpuTemperature), Core = OrNull(point.Core),
                Top = [.. _programCpu.Where(p => p.Key.Length > 0 && p.Value > 0).OrderByDescending(p => p.Value).Take(TopPrograms)
                    .Select(p => new TopProgram { N = p.Key, P = (float)Math.Round(p.Value / seconds, 1) })],
            });

            _points[_minute] = _points.TryGetValue(_minute, out var had) ? Merge(had, point) : point;
            _days.Add(LocalDay.Key(local, _zone));
            foreach (long old in _points.Keys.Where(k => k < _minute - Points).ToList()) _points.Remove(old);
            _marks.RemoveAll(m => m.At < at.AddMinutes(-Points));
            Version++;

            string day = LocalDay.Key(_clock(), _zone);
            if (day != _sweptDay) Sweep(_clock());
        }

        _seconds = 0;
        _cpu = _gpu = _memory = _commit = default;
        _gpuTemperature = _core = float.NaN;
        _programCpu.Clear();
    }

    private static float? OrNull(float value) => float.IsFinite(value) ? value : null;

    /// <summary>Two parts of the same minute (the collector was restarted within it) as one point.</summary>
    private static Point Merge(Point a, Point b)
    {
        static float Mean(float x, float xs, float y, float ys) =>
            float.IsNaN(x) ? y : float.IsNaN(y) ? x : xs + ys > 0 ? (x * xs + y * ys) / (xs + ys) : x;
        static float Max(float x, float y) => float.IsNaN(x) ? y : float.IsNaN(y) ? x : Math.Max(x, y);
        return new Point
        {
            Secs = a.Secs + b.Secs,
            Cpu = Mean(a.Cpu, a.Secs, b.Cpu, b.Secs), Gpu = Mean(a.Gpu, a.Secs, b.Gpu, b.Secs),
            Mem = Mean(a.Mem, a.Secs, b.Mem, b.Secs), Commit = Mean(a.Commit, a.Secs, b.Commit, b.Secs),
            GpuTemperature = Max(a.GpuTemperature, b.GpuTemperature), Core = Max(a.Core, b.Core),
        };
    }

    // --- sessions ---

    private SessionRecord Record(Running session, bool running) => new()
    {
        Program = session.Program,
        Start = session.Start,
        End = session.LastActive,
        Minutes = Math.Round((session.LastActive - session.Start).TotalMinutes, 2),
        AvgCpu = Round(session.Cpu.Value),
        MaxCpu = Math.Round(session.MaxCpu, 1),
        AvgGpu = Round(session.Gpu.Value),
        MaxGpuTemperature = session.MaxGpuTemperature,
        PeakVramBytes = session.PeakVramBytes,
        PeakPrivateBytes = session.PeakPrivateBytes,
        AvgFps = session.Fps.Seconds > 0 ? Round(session.Fps.Value) : null,
        LowFps = session.LowFps.Seconds > 0 ? Round(session.LowFps.Value) : null,
        Findings = [.. session.Findings.Values.OrderByDescending(f => f.Minutes)
            .Select(f => new SessionFinding { Id = f.Id, Title = f.Title, Severity = f.Severity, Minutes = Math.Round(f.Minutes, 2) })],
        Running = running,
    };

    // A session with no GPU reading has an average of nothing; the record cannot hold "not a number".
    private static double Round(float value) => float.IsFinite(value) ? Math.Round(value, 1) : 0;

    private static bool LongEnough(Running session) => session.LastActive - session.Start >= ShortestSession;

    private void Close(Running session, DateTimeOffset at)
    {
        _open.Remove(session);
        Version++;
        if (!LongEnough(session)) return; // a launcher flashing past, a game that never got going

        _sessions.Insert(0, Record(session, running: false));
        if (_sessions.Count > MaxSessions) _sessions.RemoveRange(MaxSessions, _sessions.Count - MaxSessions);
        _sessionsChanged = true;
        SaveSessions(at, includeRunning: true);
    }

    /// <summary>
    /// Picks a finished session up again when the same program is back within the gap. Within one run that
    /// never happens (a session only ends after the gap), so this is for the collector having been restarted
    /// while the game carried on. The averages continue from the saved ones, weighed by the saved length.
    /// </summary>
    private Running? Resume(string program, DateTimeOffset at)
    {
        int i = _sessions.FindIndex(s => s.Program.Equals(program, StringComparison.OrdinalIgnoreCase)
            && at >= s.End && at - s.End < SessionGap);
        if (i < 0) return null;

        var saved = _sessions[i];
        _sessions.RemoveAt(i);
        _sessionsChanged = true;
        double seconds = Math.Max(1, saved.Minutes * 60);
        var session = new Running
        {
            Program = saved.Program, Start = saved.Start, LastActive = saved.End,
            Cpu = Mean.Of(saved.AvgCpu, seconds), Gpu = Mean.Of(saved.AvgGpu, seconds), MaxCpu = saved.MaxCpu,
            MaxGpuTemperature = saved.MaxGpuTemperature, PeakVramBytes = saved.PeakVramBytes, PeakPrivateBytes = saved.PeakPrivateBytes,
        };
        if (saved.AvgFps is { } fps) session.Fps = Mean.Of(fps, seconds);
        if (saved.LowFps is { } low) session.LowFps = Mean.Of(low, seconds);
        foreach (var finding in saved.Findings.Where(f => f is not null && !string.IsNullOrEmpty(f.Id)))
            session.Findings[finding.Id] = new SessionFinding { Id = finding.Id, Title = finding.Title, Severity = finding.Severity, Minutes = finding.Minutes };
        return session;
    }

    private void SaveSessions(DateTimeOffset at, bool includeRunning)
    {
        _sessionsSaved = at;
        if (_sessionsFile is null || _sessionsFile.Newer) return;

        var running = includeRunning ? _open.Where(LongEnough).Select(o => Record(o, running: true)).ToList() : [];
        if (running.Count == 0 && !_sessionsChanged) return;
        var stored = new StoredSessions { Sessions = [.. running.Concat(_sessions).OrderByDescending(s => s.End).Take(MaxSessions)] };
        // A failed write is tried again the next time a session ends or the five minutes come round.
        if (_sessionsFile.Save(stored, at)) _sessionsChanged = false;
    }

    // --- the dashboard's copy ---

    /// <summary>The 24 hours up to <paramref name="now"/>, one point a minute; NaN where nothing was watched.</summary>
    public TimelineInfo Report(DateTimeOffset now)
    {
        lock (_gate)
        {
            long last = now.UtcTicks / TimeSpan.TicksPerMinute, first = last - (Points - 1);
            var start = new DateTimeOffset(first * TimeSpan.TicksPerMinute, TimeSpan.Zero).ToOffset(now.Offset);
            var info = new TimelineInfo
            {
                Start = start,
                Cpu = Blank(), Gpu = Blank(), Memory = Blank(), Commit = Blank(), GpuTemperature = Blank(), BusiestCore = Blank(),
                Marks = [.. _marks.Where(m => m.At >= start && m.At <= now.AddMinutes(1)).OrderBy(m => m.At)
                    .Select(m => new TimelineMark { At = m.At, Id = m.Id, Title = m.Title, Severity = m.Severity, Raised = m.Raised })],
                Sessions = [.. _open.Where(LongEnough).Select(o => Record(o, running: true)).Concat(_sessions)
                    .OrderByDescending(s => s.End).Take(SessionsShown)],
                DaysKept = _days.Count,
            };

            void Put(long minute, Point point)
            {
                if (minute < first || minute > last) return;
                int i = (int)(minute - first);
                info.Cpu[i] = point.Cpu;
                info.Gpu[i] = point.Gpu;
                info.Memory[i] = point.Mem;
                info.Commit[i] = point.Commit;
                info.GpuTemperature[i] = point.GpuTemperature;
                info.BusiestCore[i] = point.Core;
            }
            foreach (var (minute, point) in _points) Put(minute, point);

            // The minute still being watched is shown as far as it has got, so the line reaches the present.
            if (_seconds > 0)
            {
                var soFar = new Point
                {
                    Secs = (float)_seconds, Cpu = _cpu.Value, Gpu = _gpu.Value, Mem = _memory.Value, Commit = _commit.Value,
                    GpuTemperature = _gpuTemperature, Core = _core,
                };
                Put(_minute, _points.TryGetValue(_minute, out var had) ? Merge(had, soFar) : soFar);
            }
            return info;
        }
    }

    private static float[] Blank()
    {
        var values = new float[Points];
        Array.Fill(values, float.NaN);
        return values;
    }

    /// <summary>On shutdown: writes the minute as far as it got and closes any session still running.</summary>
    public void Flush(DateTimeOffset now)
    {
        lock (_gate)
        {
            CompleteMinute();
            _minute = long.MinValue;
            foreach (var session in _open.ToList())
            {
                _open.Remove(session);
                if (!LongEnough(session)) continue;
                _sessions.Insert(0, Record(session, running: false));
                _sessionsChanged = true;
            }
            if (_sessions.Count > MaxSessions) _sessions.RemoveRange(MaxSessions, _sessions.Count - MaxSessions);
            SaveSessions(now, includeRunning: false);
            Version++;
        }
    }

    // --- the day files ---

    private string FileOf(string day) => Path.Combine(_folder!, day + ".jsonl");

    private void Append(DateTimeOffset at, Line line)
    {
        if (_folder is null) return;
        string day = LocalDay.Key(at, _zone);
        if (day == _fullDay) return;

        try
        {
            byte[] text = JsonSerializer.SerializeToUtf8Bytes(line, Json);
            Directory.CreateDirectory(_folder);
            using var file = new FileStream(FileOf(day), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            if (file.Length > MaxDayBytes)
            {
                // Nothing this class writes gets near this in a day. Something is wrong, and filling the disk
                // would make it worse.
                _fullDay = day;
                Log.Warn($"history file {day}.jsonl has passed {MaxDayBytes >> 20} MB; nothing more is added to it today");
                return;
            }

            // A crash part-way through a line leaves it without its end. Starting on a fresh line keeps the
            // damage to that one line; written straight after it, this line would be lost with it.
            if (file.Length > 0)
            {
                file.Seek(-1, SeekOrigin.End);
                if (file.ReadByte() != '\n') file.WriteByte((byte)'\n');
            }
            file.Seek(0, SeekOrigin.End);
            file.Write(text);
            file.WriteByte((byte)'\n');
            _days.Add(day);
        }
        // ArgumentException: a number JSON cannot hold slipped through. The line is lost, the collector is not.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Log.Warn($"history could not be written: {e.Message}");
        }
    }

    /// <summary>Deletes day files past their keep time. Only files this class names are ever touched.</summary>
    private void Sweep(DateTimeOffset now)
    {
        var today = LocalDay.Of(now, _zone);
        _sweptDay = LocalDay.Key(today);
        string oldest = LocalDay.Key(today.AddDays(-KeepDays));
        _days.RemoveWhere(d => string.CompareOrdinal(d, oldest) < 0);
        if (_folder is null) return;

        try
        {
            if (!Directory.Exists(_folder)) return;
            foreach (string path in Directory.GetFiles(_folder, "*.jsonl"))
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (!LocalDay.TryParse(name, out _)) continue;
                if (string.CompareOrdinal(name, oldest) < 0) File.Delete(path);
                else _days.Add(name);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"old history could not be cleared: {e.Message}");
        }
    }

    /// <summary>Reads the last 24 hours back, so the timeline is still there after the collector restarts.</summary>
    private void ReadBack(DateTimeOffset now)
    {
        var from = now.AddMinutes(-Points);
        long firstMinute = from.UtcTicks / TimeSpan.TicksPerMinute;
        // One day either side of what the clock says, in case the samples' times and the clock disagree a little.
        for (var day = LocalDay.Of(from, _zone).AddDays(-1); day <= LocalDay.Of(now, _zone).AddDays(1); day = day.AddDays(1))
        {
            string path = FileOf(LocalDay.Key(day));
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                if (info.Length > 4 * MaxDayBytes)
                {
                    Log.Warn($"history file {info.Name} is far larger than anything written here and was not read");
                    continue;
                }

                foreach (string text in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    Line? line = null;
                    try
                    {
                        line = JsonSerializer.Deserialize<Line>(text, Json);
                    }
                    catch (JsonException)
                    {
                    }

                    if (line is null || line.T == default || (line.Mark is null && !(line.Secs > 0)) || line.Mark is { Id: null or "" })
                    {
                        SkippedLines++;
                        continue;
                    }
                    if (line.T < from) continue;

                    if (line.Mark is { } mark)
                    {
                        mark.Title ??= "";
                        _marks.Add(mark);
                        continue;
                    }
                    long minute = line.T.UtcTicks / TimeSpan.TicksPerMinute;
                    if (minute < firstMinute) continue;
                    var point = new Point
                    {
                        Secs = line.Secs, Cpu = line.Cpu ?? float.NaN, Gpu = line.Gpu ?? float.NaN, Mem = line.Mem ?? float.NaN,
                        Commit = line.Commit ?? float.NaN, GpuTemperature = line.GpuTemp ?? float.NaN, Core = line.Core ?? float.NaN,
                    };
                    _points[minute] = _points.TryGetValue(minute, out var had) ? Merge(had, point) : point;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn($"history file {Path.GetFileName(path)} could not be read: {e.Message}");
            }
        }

        if (SkippedLines > 0) Log.Warn($"{SkippedLines} lines of history could not be read and were skipped");

        // Findings that had appeared and not cleared when the collector stopped are taken as still showing.
        // If one is gone by the first sample it gets its "cleared" mark then; if it is still there it does not
        // get a second "appeared".
        _marks.Sort((a, b) => a.At.CompareTo(b.At));
        foreach (var mark in _marks)
        {
            if (mark.Raised) _showing[mark.Id] = new Finding { Id = mark.Id, Title = mark.Title, Severity = mark.Severity };
            else _showing.Remove(mark.Id);
        }
    }
}
