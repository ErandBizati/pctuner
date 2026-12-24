using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcTuner.Core;

/// <summary>One sample of the whole machine. This is the wire format between the service and the UI.</summary>
public sealed class Snapshot
{
    /// <summary>
    /// True for a sample taken only to restart the rate counters: the first one, and the first after the PC
    /// slept or the collector stalled. Its rates are zero and it was not analysed, so it is never published.
    /// </summary>
    [JsonIgnore] public bool Priming { get; set; }

    public DateTimeOffset Time { get; set; }
    public CpuInfo Cpu { get; set; } = new();
    public MemoryInfo Memory { get; set; } = new();
    public List<GpuInfo> Gpus { get; set; } = [];
    public List<DiskInfo> Disks { get; set; } = [];
    public List<ProcessInfo> Processes { get; set; } = [];
    /// <summary>
    /// Every process, before <see cref="Processes"/> was trimmed to the notable ones. For adding up programs
    /// that run as many small processes; not published. Null when the list was never trimmed.
    /// </summary>
    [JsonIgnore] public List<ProcessInfo>? AllProcesses { get; set; }
    /// <summary>The programs holding the most commit, each added up over all its processes, largest first.</summary>
    public List<ProgramUse> Programs { get; set; } = [];
    /// <summary>
    /// Who is using the processor and the graphics card: the heaviest programs on each, added up over all their
    /// processes, now and over about the last minute, with the totals they are shares of. Null from a
    /// collector that does not send it, and on a sample whose totals could not be made.
    /// </summary>
    public Why.UseInfo? Use { get; set; }
    /// <summary>
    /// Things that are not working as they should, or null when this sample does not carry them: they are sent
    /// when they change and every few seconds, not every time.
    /// </summary>
    public HealthInfo? Health { get; set; }
    /// <summary>How the PC is set up. Sent when it changes and every so often; null otherwise.</summary>
    public Machine.MachineInfo? Machine { get; set; }
    /// <summary>What the collector remembers about programs across days. Sent like <see cref="Health"/>.</summary>
    public Store.LedgerInfo? Ledger { get; set; }
    /// <summary>The last day, minute by minute, and the sessions on record. Sent once a minute; null otherwise.</summary>
    public Store.TimelineInfo? Timeline { get; set; }
    /// <summary>Every metric that can be looked up, with its newest value. Sent every few seconds; null otherwise.</summary>
    public Metrics.CatalogInfo? Catalog { get; set; }
    /// <summary>Timed watches, their reports and the user's alerts. Sent when they change and now and then.</summary>
    public Watch.WatchInfo? Watches { get; set; }
    /// <summary>Programs on hold. Sent when it changes and now and then.</summary>
    public Hold.HoldInfo? Holds { get; set; }
    /// <summary>
    /// Spikes of the last week, newest first, each with whose use rose with it. Sent when the journal changes
    /// (at most every few seconds) and every 30 samples; null otherwise.
    /// </summary>
    public Spikes.SpikeInfo? Spikes { get; set; }
    /// <summary>
    /// Sound and the devices that drop out: the default output and input, what is flagged, and the newest
    /// journal lines. Sent when it changes and every 30 samples; null otherwise.
    /// </summary>
    public Devices.SoundInfo? Sound { get; set; }
    /// <summary>Frame pacing of the primary app, when frame capture is running; null otherwise.</summary>
    public Frames.FrameInfo? Frames { get; set; }

    /// <summary>Why frame timing cannot be captured on this PC, in plain words; null while it can.</summary>
    public string? FramesUnavailable { get; set; }
    public NetworkInfo Network { get; set; } = new();
    public WorkloadInfo Workload { get; set; } = new();
    /// <summary>What the rule engine currently believes is holding the machine back, most severe first.</summary>
    public List<Finding> Findings { get; set; } = [];
    /// <summary>
    /// How long the collector has been watching. The slow checks (constant writers, memory growth) can only
    /// judge what happened since it started, and stay silent until they have a full window of history.
    /// </summary>
    public double WatchedMinutes { get; set; }
    /// <summary>Minutes of history the slowest check needs before every long-term check is active.</summary>
    public double WatchNeededMinutes { get; set; }
    public SelfInfo Self { get; set; } = new();
}

public sealed class HealthInfo
{
    public List<Health.HealthIssue> Issues { get; set; } = [];
    public DateTimeOffset WatchingSince { get; set; }
}

/// <summary>What the machine is being used for right now, as far as it can be inferred from load.</summary>
public sealed class WorkloadInfo
{
    /// <summary>The GPU-heavy app the analysis is centred on (usually a game). 0 when there is none.</summary>
    public int PrimaryPid { get; set; }
    public string PrimaryName { get; set; } = "";
    /// <summary>True while the hardware video encoder is in use: streaming or recording.</summary>
    public bool Capturing { get; set; }
    public string CaptureName { get; set; } = "";
}

public enum Severity
{
    Info,
    Warning,
    Critical,
}

public sealed class Finding
{
    /// <summary>Stable across samples, so the UI can keep one card per finding as its text updates.</summary>
    public string Id { get; set; } = "";
    public Severity Severity { get; set; }
    public string Title { get; set; } = "";
    /// <summary>The measurements that triggered it.</summary>
    public string Evidence { get; set; } = "";
    public string Advice { get; set; } = "";
    /// <summary>
    /// The program the finding is about, as a file name ("Discord.exe"), when it is about one program. Empty
    /// otherwise. Lets the collector's long memory keep a record per program.
    /// </summary>
    public string Subject { get; set; } = "";
}

public sealed class NetworkInfo
{
    /// <summary>The adapter carrying the most traffic. Empty when none could be read.</summary>
    public string Adapter { get; set; } = "";
    public double ReceiveBytesPerSec { get; set; }
    public double SendBytesPerSec { get; set; }
    /// <summary>The link speed Windows reports for that adapter, in megabits per second. Null when unknown.</summary>
    public double? LinkMbps { get; set; }
}

public sealed class CpuInfo
{
    public string Name { get; set; } = "";
    public double TotalPercent { get; set; }
    /// <summary>Share of time each logical processor was busy. A pegged core shows here even when the total looks low.</summary>
    public double[] CorePercent { get; set; } = [];
    /// <summary>Average clock the cores are actually running at, in MHz. Null until the counter has two samples.</summary>
    public double? EffectiveMhz { get; set; }
    public int BaseMhz { get; set; }
    /// <summary>Needs a kernel driver, which phase 1 does not load. Always null for now.</summary>
    public double? TemperatureC { get; set; }
    /// <summary>
    /// Share of CPU time spent in deferred procedure calls and in interrupts: drivers' work, which no process
    /// owns and which runs ahead of every program. Null until the counters have two samples.
    /// </summary>
    public double? DpcPercent { get; set; }
    public double? InterruptPercent { get; set; }
    /// <summary>
    /// The ceiling the firmware or Windows is putting on processor speed, percent of maximum. 100 means no
    /// limit; below that, something (heat, a power limit, a power plan) is holding the processor back.
    /// </summary>
    public double? PerformanceLimitPercent { get; set; }
    /// <summary>Threads ready to run and waiting for a processor. Sustained values above the thread count mean contention.</summary>
    public double? QueueLength { get; set; }
    public double? ContextSwitchesPerSec { get; set; }
}

public sealed class MemoryInfo
{
    public long TotalBytes { get; set; }
    public long AvailableBytes { get; set; }
    public long CommitBytes { get; set; }
    public long CommitLimitBytes { get; set; }
    /// <summary>The most that has been committed since the PC started. 0 when unknown.</summary>
    public long CommitPeakBytes { get; set; }
    /// <summary>Commit belonging to programs: the private memory of every process added up.</summary>
    public long PrivateBytes { get; set; }
    /// <summary>The kernel's own pools.</summary>
    public long KernelBytes { get; set; }
    public long PageFileBytes { get; set; }
    public long PageFileUsedBytes { get; set; }
    /// <summary>
    /// Whether Windows decides the page file's size, in which case it can raise the commit limit as memory
    /// fills. Null when it could not be read.
    /// </summary>
    public bool? PageFileManaged { get; set; }

    /// <summary>
    /// Commit that no program or kernel pool accounts for: shared memory (including some GPU memory) and other
    /// system allocations. Windows does not say whose it is.
    /// </summary>
    [JsonIgnore] public long SharedBytes => Math.Max(0, CommitBytes - PrivateBytes - KernelBytes);
    /// <summary>
    /// Hard-fault events per second, summed over every process (the same unit as <see cref="ProcessInfo.HardFaultsPerSec"/>).
    /// This counts memory-mapped file reads too, such as a game streaming assets, so on its own it does not prove
    /// the machine is short of memory; read it together with commit and available memory.
    /// </summary>
    public double HardFaultsPerSec { get; set; }

    /// <summary>
    /// Memory nothing is using: the free and zeroed page lists. The rest of <see cref="AvailableBytes"/> is
    /// standby: cached files and data Windows keeps in case they are wanted again, and hands over at once
    /// when a program asks for memory. Null when it could not be read.
    /// </summary>
    public long? FreeBytes { get; set; }
    /// <summary>Changed pages waiting to be written to disk before their memory can be reused. Null when unknown.</summary>
    public long? ModifiedBytes { get; set; }
    /// <summary>
    /// What compressed memory occupies in RAM: the working set of Windows' "Memory Compression" process. It is
    /// part of memory in use. Null when that process was not seen.
    /// </summary>
    public long? CompressedBytes { get; set; }
}

public sealed class GpuInfo
{
    public string Name { get; set; } = "";
    public double UtilPercent { get; set; }
    public long VramUsedBytes { get; set; }
    public long VramTotalBytes { get; set; }
    public double? TemperatureC { get; set; }
    public double? PowerWatts { get; set; }
    public double? CoreClockMhz { get; set; }
    public double? FanPercent { get; set; }
    public double? EncoderPercent { get; set; }
    public double? DecoderPercent { get; set; }
    /// <summary>Why the driver is holding clocks down right now, e.g. "thermal" or "power cap". Empty when unthrottled.</summary>
    public List<string> ThrottleReasons { get; set; } = [];
}

public sealed class DiskInfo
{
    public string Name { get; set; } = "";
    public double ActivePercent { get; set; }
    public double QueueLength { get; set; }
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }
}

public sealed class ProcessInfo
{
    public int Pid { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Share of the whole CPU (all logical processors), as Task Manager shows it.</summary>
    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
    public double HardFaultsPerSec { get; set; }
    public int Handles { get; set; }
    /// <summary>
    /// Bytes per second this process read and wrote through any handle. This is I/O, not disk activity: it
    /// includes pipes, sockets and devices as well as files, and file writes the cache has not flushed yet.
    /// </summary>
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }

    /// <summary>
    /// When the process started, in the kernel's units. With the pid it identifies a process for good, since
    /// Windows reuses pids. Used by the collector's long-horizon tracking; not sent to the UI.
    /// </summary>
    [JsonIgnore] public long CreateTime { get; set; }

    /// <summary>
    /// The process that started this one (0 when unknown). Windows keeps the number after that process has
    /// exited and may give it to another, so it only holds when the parent's <see cref="CreateTime"/> is not
    /// later than this one's. Used by the spike watch to tie a helper to the app that started it; not sent to the UI.
    /// </summary>
    [JsonIgnore] public int ParentPid { get; set; }

    /// <summary>The busiest of this process's rendering and compute engines. Video encode and decode are excluded.</summary>
    public double GpuPercent { get; set; }
    /// <summary>Load this process puts on the hardware video encoder.</summary>
    public double GpuEncodePercent { get; set; }
    public long VramBytes { get; set; }
    /// <summary>
    /// Load on each kind of engine (see <see cref="Why.GpuEngineKind"/>), video decode included, added up over
    /// the engines of that kind. Null when the process did not use the card. For the collector's totals by
    /// program (<see cref="Snapshot.Use"/>); not sent to the UI process by process.
    /// </summary>
    [JsonIgnore] public double[]? GpuEngines { get; set; }
    /// <summary>
    /// How much of one core this process's busiest thread used. Only tracked for the primary app; null otherwise.
    /// Per-core load cannot show a single-thread limit, because Windows moves a busy thread between cores.
    /// </summary>
    public double? BusiestThreadPercent { get; set; }
}

/// <summary>The collector's own cost, and the dashboards', so the overhead budget is visible at all times.</summary>
public sealed class SelfInfo
{
    /// <summary>The file name every dashboard window runs as.</summary>
    public const string DashboardName = "PcTuner.App.exe";

    public double CpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
    public double SampleMilliseconds { get; set; }

    /// <summary>
    /// What each open dashboard costs, read by the same samplers as every other process: a window finds itself
    /// here by its process id. Kept apart from the list of processes because that list holds only the heaviest,
    /// and a dashboard that is doing its job is not among them. Steadied over a few seconds by
    /// <see cref="Why.UseTracker"/>, like the totals by program, so the footer and the panels agree. Null from
    /// a collector older than this.
    /// </summary>
    public List<OwnWindow>? Windows { get; set; }

    /// <summary>The dashboards among these processes, with what each uses.</summary>
    public static List<OwnWindow> WindowsAmong(IEnumerable<ProcessInfo> processes) =>
        [.. processes.Where(p => string.Equals(p.Name, DashboardName, StringComparison.OrdinalIgnoreCase))
            .Select(p => new OwnWindow { Pid = p.Pid, CpuPercent = p.CpuPercent, GpuPercent = p.GpuPercent, WorkingSetBytes = p.WorkingSetBytes })];
}

/// <summary>One dashboard window's own use of the PC.</summary>
public sealed class OwnWindow
{
    public int Pid { get; set; }
    /// <summary>Share of all processor threads.</summary>
    public double CpuPercent { get; set; }
    /// <summary>Its busiest graphics engine, as Task Manager's GPU column shows a process.</summary>
    public double GpuPercent { get; set; }
    public long WorkingSetBytes { get; set; }
}

public static class SnapshotJson
{
    /// <summary>
    /// Empty in normal use. Setting the PCTUNER_INSTANCE environment variable gives a second, separate copy
    /// (its own pipe and its own "already running" check) for testing a build beside the installed one.
    /// Give that copy its own data folder too (PCTUNER_DATA), or two collectors would write the same files.
    /// </summary>
    public static string Instance { get; } = Environment.GetEnvironmentVariable("PCTUNER_INSTANCE") is { Length: > 0 } name
        ? "." + string.Concat(name.Where(char.IsLetterOrDigit))
        : "";

    public static string PipeName { get; } = "pctuner.snapshots" + Instance;

    /// <summary>
    /// The longest line either end accepts on the pipe, in bytes. The collector never sends a longer one and
    /// a dashboard treats a longer one as a protocol violation. Measured on the development PC, 2026-12-15,
    /// with <c>--dump</c> and on the pipe itself: an ordinary once-a-second line is about 21 KB (20,641 to
    /// 21,932 bytes); lines that also carry the slower parts were 36 to 74 KB; the largest of 21 lines, the
    /// one carrying the PC's setup and the day's timeline together, was 88,254 bytes. That run had no
    /// history, so its timeline was all gaps; a full day of real readings is estimated to add up to another
    /// 100 KB. 4 MiB is 47 times the largest line measured: room for a much busier PC, and still small enough
    /// that a planted server cannot make the dashboard hold more than a few megabytes for one line. A reply
    /// shares the cap; the largest allowed (8 series of 2,000 points) is a few hundred KB.
    /// </summary>
    public const int MaxLineBytes = 4 << 20;

    /// <summary>
    /// How deeply a snapshot may nest. The deepest of the lines measured above was 6 levels, so this is four
    /// times what is needed; .NET's default of 64 is more than a planted server needs to be given.
    /// </summary>
    public const int MaxDepth = 24;

    // The history has gaps (minutes nobody was watching), which it holds as NaN. JSON has no such number, so
    // both ends agree to write it as the text "NaN"; without this the collector cannot send a timeline at all.
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = MaxDepth,
    };

    /// <summary>
    /// Reads one line from the collector. A line that is not a snapshot (a truncated write, or a collector
    /// from a different build) is logged and returns null, so the reader can keep its last good reading and
    /// wait for the next line rather than fail. A line over <see cref="MaxLineBytes"/> is not parsed at all;
    /// a caller reading from a pipe should not even have buffered one (see CollectorClient).
    /// </summary>
    public static Snapshot? Parse(string line)
    {
        if (line.Length > MaxLineBytes) return TooLong();
        try
        {
            return Checked(JsonSerializer.Deserialize<Snapshot>(line, Options));
        }
        catch (JsonException e)
        {
            return NotOne(e);
        }
    }

    /// <summary>The same, for a line still in the bytes it arrived as.</summary>
    public static Snapshot? Parse(ReadOnlySpan<byte> utf8Line)
    {
        if (utf8Line.Length > MaxLineBytes) return TooLong();
        try
        {
            return Checked(JsonSerializer.Deserialize<Snapshot>(utf8Line, Options));
        }
        catch (JsonException e)
        {
            return NotOne(e);
        }
    }

    private static Snapshot? Checked(Snapshot? snapshot)
    {
        if (snapshot is null) Log.Warn("collector sent an empty snapshot; skipped");
        return snapshot;
    }

    private static Snapshot? TooLong()
    {
        Log.Warn($"collector sent a line longer than {MaxLineBytes} bytes; skipped");
        return null;
    }

    private static Snapshot? NotOne(JsonException e)
    {
        Log.Warn($"collector sent a line that is not a snapshot; skipped ({e.Message})");
        return null;
    }
}
