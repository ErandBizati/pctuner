using System.Diagnostics;

namespace PcTuner.Core.Health;

/// <summary>
/// Looks for things that are not working as they should and writes them in the notebook. It reads only, needs
/// no administrator rights, and runs on a low-priority thread of its own, so a slow log or a busy moment never
/// delays the live readings.
/// </summary>
public sealed class HealthMonitor : IDisposable
{
    private static readonly TimeSpan FirstLook = TimeSpan.FromDays(14); // how far back the logs are read the first time
    private static readonly TimeSpan EventsEvery = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StandingEvery = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DisplaysEvery = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource _stop = new();
    private readonly LoopWatch _loops = new();
    private readonly HashSet<string> _explained = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _reasons = new(StringComparer.OrdinalIgnoreCase);
    private readonly SlowLeak _leaks = new();
    private readonly Dictionary<string, DateTimeOffset> _standing = new(StringComparer.OrdinalIgnoreCase);
    private readonly DeviceChurn _churn = new();
    private readonly Dictionary<string, string?> _deviceNames = new(StringComparer.OrdinalIgnoreCase);
    private string? _displays;

    public HealthJournal Journal { get; }
    public DateTimeOffset Started { get; } = DateTimeOffset.Now;

    public HealthMonitor(HealthJournal journal) => Journal = journal;

    /// <summary>The whole process list, once a second, from the collector's own thread. Cheap: it only counts.</summary>
    public void Observe(List<ProcessInfo> all, double elapsedSeconds, int foregroundPid, int primaryPid)
    {
        foreach (var s in _leaks.Observe(all, elapsedSeconds, foregroundPid, primaryPid, DateTimeOffset.Now)) Journal.Add(s);
    }

    public void Start()
    {
        var thread = new Thread(Run) { IsBackground = true, Name = "health", Priority = ThreadPriority.Lowest };
        thread.Start();
    }

    private void Run()
    {
        DateTime events = default, standing = default, displays = default, loops = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!_stop.IsCancellationRequested)
        {
            var now = DateTime.UtcNow;
            if (now >= displays) { Guarded("display layout", CheckDisplays); displays = now + DisplaysEvery; }
            if (now >= events) { Guarded("event logs", ReadEvents); events = now + EventsEvery; }
            if (now >= standing) { Guarded("services and devices", CheckStanding); standing = now + StandingEvery; }
            if (now >= loops) { Guarded("restart loops", CheckLoops); loops = DateTime.UtcNow + LoopWatch.Every; }
            Guarded("saving", () => Journal.Save(DateTimeOffset.Now));
            _stop.Token.WaitHandle.WaitOne(1000);
        }
        Journal.Save(DateTimeOffset.Now);
    }

    /// <summary>For <c>--health</c>: one pass over everything, then the given minutes of looking for restart loops.</summary>
    public void RunOnce(double minutes, Action<string> say)
    {
        ReadEvents();
        CheckStanding();
        CheckDisplays();
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalMinutes < minutes)
        {
            var burst = Stopwatch.StartNew();
            using var self = Process.GetCurrentProcess();
            var before = self.TotalProcessorTime;
            var seen = LoopWatch.Burst(_stop.Token);
            self.Refresh();
            say($"looked for {burst.Elapsed.TotalSeconds:0.0} s, used {(self.TotalProcessorTime - before).TotalMilliseconds:0} ms of CPU: "
                + (seen.Count == 0 ? "nothing started and ended" : string.Join(", ", seen.GroupBy(s => $"{s.Name} from {s.ParentName}").Select(g => $"{g.Key} x{g.Count()} ({g.Max(s => s.LivedSeconds):0.00} s)"))));
            foreach (var f in _loops.Add(seen, Math.Max(1, burst.Elapsed.TotalSeconds))) Report(f);
            Thread.Sleep(5000);
        }
    }

    private static void Guarded(string what, Action step)
    {
        try
        {
            step();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"health check \"{what}\" failed", e);
        }
    }

    private void ReadEvents()
    {
        foreach (string log in EventLogReader.Logs)
        {
            var from = Journal.ReadUntil(log) ?? DateTimeOffset.Now - FirstLook;
            var newest = from;
            foreach (var e in EventLogReader.Read(log, from))
            {
                if (e.At > newest) newest = e.At;
                if (_churn.Add(e, DeviceName) is { } storm) Journal.Add(storm);
                if (EventRules.Classify(e, DeviceName) is not { } s) continue;
                // Where the rate is what matters, the counts on record are written into what is shown.
                Journal.Add(EventRules.IsCounted(s.Id) ? EventRules.WithTrend(s, Journal.Days(s.Id)) : s);
            }
            Journal.MarkRead(log, newest); // the newest event seen, not the time now, so none can slip between
        }
    }

    /// <summary>Asked of Windows once per device: the name does not change, and the first reading covers two weeks of events.</summary>
    private string? DeviceName(string instanceId)
    {
        if (!_deviceNames.TryGetValue(instanceId, out string? name))
        {
            if (_deviceNames.Count > 500) _deviceNames.Clear();
            _deviceNames[instanceId] = name = SystemChecks.DeviceName(instanceId);
        }
        return name;
    }

    private void CheckDisplays()
    {
        string now = SystemChecks.DisplayLayout();
        if (_displays is { } before && before != now)
            Journal.Add(new Sighting("displays", Severity.Info, "The displays were rearranged", $"{before} became {now}.", "", "displays", DateTimeOffset.Now, IsNote: true));
        _displays = now;
    }

    private void CheckStanding()
    {
        var now = DateTimeOffset.Now;
        foreach (var s in SystemChecks.Judge(SystemChecks.Services(), now).Concat(SystemChecks.Judge(SystemChecks.ProblemDevices(), now)))
        {
            // A standing condition is counted when it appears, not every ten minutes while it lasts.
            bool known = _standing.ContainsKey(s.Id) || Journal.Has(s.Id);
            _standing[s.Id] = now;
            Journal.Add(s with { Count = known ? 0 : 1 });
        }
        foreach (var gone in _standing.Where(x => x.Value < now).Select(x => x.Key).ToList()) _standing.Remove(gone);
    }

    private void CheckLoops()
    {
        var clock = Stopwatch.StartNew();
        var seen = LoopWatch.Burst(_stop.Token);
        foreach (var f in _loops.Add(seen, Math.Max(1, clock.Elapsed.TotalSeconds))) Report(f);
    }

    private void Report(LoopFinding f)
    {
        string why = "";
        if (f.Path is { } path)
        {
            // The files are read once per program; the answer does not change while it is running.
            if (_explained.Add(path))
            {
                _reasons[path] = string.Join(" ", new ImportCheck().Explain(path).Take(2));
                GC.Collect(); // it reads whole libraries, tens of megabytes, once; hand them back at once
            }
            why = _reasons.GetValueOrDefault(path, "");
        }
        Journal.Add(Describe(f, why, DateTimeOffset.Now));
    }

    /// <summary>A restart loop in words. Public for tests.</summary>
    /// <param name="why">What reading the program's files found, or "" when nothing was found.</param>
    public static Sighting Describe(LoopFinding f, string why, DateTimeOffset now)
    {
        string short_ = f.LongestSeconds < 1 ? "a moment" : $"{f.LongestSeconds:0.0} s";
        return new Sighting($"loop:{f.Name}", Severity.Warning, $"{f.Name} keeps starting and stopping",
            $"{f.Parent} starts it about {f.PerMinute:0} times a minute and each time it ends within {short_}."
            + (why.Length > 0 ? " " + why : ""),
            why.Length > 0
                ? "The cause above was worked out from the files, without running the program."
                : "It is most likely failing to start. Update or reinstall the program it belongs to; its own log usually says why.",
            "watching processes", now, Count: Math.Max(1, (int)Math.Round(f.PerMinute * LoopWatch.Every.TotalMinutes)),
            Program: f.Name, Offence: Store.OffenceKind.RestartLoop);
    }

    public void Dispose() => _stop.Cancel();
}
