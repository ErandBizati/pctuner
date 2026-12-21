namespace PcTuner.Core.Store;

// What the collector sends the dashboard about its long memory. These are wire types: the dashboard of a
// different build must still read them, so fields are only ever added.

/// <summary>What a program was caught doing. The ledger records behaviour that was measured, never intent.</summary>
public enum OffenceKind
{
    MemoryLeak,
    HandleLeak,
    ConstantWriter,
    BackgroundCpu,
    BackgroundGpu,
    RestartLoop,
    Crash,
    Hang,
    /// <summary>Using far more of something than this program usually does on this PC.</summary>
    UnusualUse,
    Other,
    /// <summary>
    /// Its use rose with several spikes of the processor or graphics card within an hour, more than any other
    /// program's and more than half of each rise, while it was in the background. Added after <see cref="Other"/> so
    /// the numbers on the wire stay the same; ledger.json stores the name.
    /// </summary>
    BackgroundBursts,
}

/// <summary>One sighting handed to the ledger.</summary>
/// <param name="Program">The program's file name, e.g. "Discord.exe". Never a path or a command line.</param>
/// <param name="Measure">The figure behind it (MB/min, handles, percent...), or 0 when there is none.</param>
/// <param name="Unit">What <paramref name="Measure"/> is in, as it should be shown: "MB/min", "handles", "% of a core".</param>
/// <param name="Detail">One sentence of what was seen, already free of account names.</param>
public sealed record Offence(string Program, OffenceKind Kind, DateTimeOffset At, double Measure = 0, string Unit = "", string Detail = "");

/// <summary>The dashboard's copy of the ledger. Sent when it changes and every so often, like the health list.</summary>
public sealed class LedgerInfo
{
    /// <summary>Programs with something on record, the heaviest record first.</summary>
    public List<OffenderRecord> Offenders { get; set; } = [];
    /// <summary>Programs using far more than they usually do, right now.</summary>
    public List<UsageAnomaly> Anomalies { get; set; } = [];
    /// <summary>When the oldest thing in the ledger was recorded.</summary>
    public DateTimeOffset Since { get; set; }
    /// <summary>How many programs have a usual range on record.</summary>
    public int ProgramsKnown { get; set; }
    /// <summary>How many days of the last 30 the collector ran on, so a clean record can be weighed.</summary>
    public int DaysWatched { get; set; }
}

public sealed class OffenderRecord
{
    public string Program { get; set; } = "";
    /// <summary>
    /// 0 to 100: how much attention the record deserves. Rises with how many kinds of thing were seen, on how
    /// many separate days, and how recently; fades as days pass without a repeat. It ranks the list and
    /// nothing else: it is not a verdict on the program.
    /// </summary>
    public double Score { get; set; }
    public List<OffenceTally> Offences { get; set; } = [];
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    /// <summary>Separate calendar days on which anything was recorded.</summary>
    public int DaysSeen { get; set; }
    /// <summary>True when something was recorded in the last few minutes.</summary>
    public bool ActiveNow { get; set; }
    /// <summary>One line for the list, e.g. "Leaked memory on 6 days, last yesterday".</summary>
    public string Summary { get; set; } = "";
    /// <summary>Occurrences per day for the last 30 days, oldest first, for a small chart.</summary>
    public int[] Daily { get; set; } = [];
}

public sealed class OffenceTally
{
    public OffenceKind Kind { get; set; }
    /// <summary>Separate episodes: sightings close together in time count as one.</summary>
    public int Episodes { get; set; }
    /// <summary>How long it lasted, added up over every episode.</summary>
    public double Minutes { get; set; }
    public double WorstMeasure { get; set; }
    public string Unit { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public string LastDetail { get; set; } = "";
}

public sealed class UsageAnomaly
{
    public string Program { get; set; } = "";
    /// <summary>"memory", "CPU" or "handles".</summary>
    public string Metric { get; set; } = "";
    public double Now { get; set; }
    public double UsualLow { get; set; }
    public double UsualHigh { get; set; }
    /// <summary>What the three numbers are in: "GB", "%", "handles".</summary>
    public string Unit { get; set; } = "";
    public int DaysOfHistory { get; set; }
}

/// <summary>The last day of readings, one point a minute, and the sessions on record. Sent once a minute.</summary>
public sealed class TimelineInfo
{
    /// <summary>The time of the first point. Points are <see cref="StepSeconds"/> apart; NaN marks a minute not watched.</summary>
    public DateTimeOffset Start { get; set; }
    public int StepSeconds { get; set; } = 60;
    public float[] Cpu { get; set; } = [];
    public float[] Gpu { get; set; } = [];
    /// <summary>RAM in use, percent.</summary>
    public float[] Memory { get; set; } = [];
    /// <summary>Commit against its limit, percent.</summary>
    public float[] Commit { get; set; } = [];
    public float[] GpuTemperature { get; set; } = [];
    /// <summary>The busiest single thread of the CPU, percent, per minute (the maximum seen in that minute).</summary>
    public float[] BusiestCore { get; set; } = [];
    /// <summary>Findings appearing and clearing, oldest first.</summary>
    public List<TimelineMark> Marks { get; set; } = [];
    /// <summary>Sessions of a primary app (usually a game), newest first.</summary>
    public List<SessionRecord> Sessions { get; set; } = [];
    /// <summary>How many days of history are on disk.</summary>
    public int DaysKept { get; set; }
}

public sealed class TimelineMark
{
    public DateTimeOffset At { get; set; }
    /// <summary>The finding's id.</summary>
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public Severity Severity { get; set; }
    /// <summary>True when it appeared, false when it cleared.</summary>
    public bool Raised { get; set; }
}

/// <summary>One stretch of a primary app running, with what was measured during it.</summary>
public sealed class SessionRecord
{
    public string Program { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public DateTimeOffset End { get; set; }
    public double Minutes { get; set; }
    public double AvgCpu { get; set; }
    public double MaxCpu { get; set; }
    public double AvgGpu { get; set; }
    public double? MaxGpuTemperature { get; set; }
    public long PeakVramBytes { get; set; }
    public long PeakPrivateBytes { get; set; }
    /// <summary>Average frames per second, when frame capture was running.</summary>
    public double? AvgFps { get; set; }
    /// <summary>The 1% low, when frame capture was running.</summary>
    public double? LowFps { get; set; }
    /// <summary>Titles of the findings that fired during it, each once, with the minutes it was showing.</summary>
    public List<SessionFinding> Findings { get; set; } = [];
    /// <summary>True while the session is still going.</summary>
    public bool Running { get; set; }
}

public sealed class SessionFinding
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public Severity Severity { get; set; }
    public double Minutes { get; set; }
}
