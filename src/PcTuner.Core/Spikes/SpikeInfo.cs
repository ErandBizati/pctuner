namespace PcTuner.Core.Spikes;

// What the collector sends the dashboard about spikes, and what it keeps in spikes.json. These are wire types:
// the dashboard of a different build must still read them, so fields are only ever added.

/// <summary>Which reading spiked.</summary>
public enum SpikeSignal
{
    /// <summary>The processor as a whole (all logical processors).</summary>
    Cpu,
    /// <summary>One logical processor; <see cref="SpikeEntry.Index"/> says which.</summary>
    Core,
    /// <summary>One graphics card's load; <see cref="SpikeEntry.Index"/> says which.</summary>
    Gpu,
}

/// <summary>The dashboard's copy of the spike journal. Sent when it changes and every so often, like the ledger.</summary>
public sealed class SpikeInfo
{
    /// <summary>The newest spikes, newest first (by when they last happened), at most <see cref="SpikeJournal.MaxSent"/>.</summary>
    public List<SpikeEntry> Spikes { get; set; } = [];
    /// <summary>How many entries the journal holds in all (at most <see cref="SpikeJournal.MaxEntries"/>).</summary>
    public int Kept { get; set; }
    /// <summary>When the oldest entry kept happened; default when there is none.</summary>
    public DateTimeOffset Since { get; set; }
}

/// <summary>
/// One spike, or several of the same cause within a minute of each other (<see cref="Times"/> &gt; 1). Says what
/// was measured: which reading rose, how far, for how long, and whose use rose with it. Never a verdict.
/// </summary>
public sealed class SpikeEntry
{
    /// <summary>When it started (the first of them, when several were merged).</summary>
    public DateTimeOffset At { get; set; }
    /// <summary>When the last of them started. Equal to <see cref="At"/> for a single spike.</summary>
    public DateTimeOffset LastAt { get; set; }
    /// <summary>How long it lasted, in seconds (the longest, when several were merged).</summary>
    public double Seconds { get; set; }
    public SpikeSignal Signal { get; set; }
    /// <summary>The logical processor or graphics card, counted from 0; -1 for the processor as a whole.</summary>
    public int Index { get; set; } = -1;
    /// <summary>
    /// Every logical processor (or card) that spiked in this entry, the first one included. Windows moves busy
    /// threads between processors, so one cause often shows on several.
    /// </summary>
    public List<int> Indexes { get; set; } = [];
    /// <summary>How many logical processors (for a core spike) or graphics cards (for a GPU spike) the PC had; 0 otherwise.</summary>
    public int Units { get; set; }
    /// <summary>The highest reading during it, percent.</summary>
    public double Peak { get; set; }
    /// <summary>The usual level just before it (a rolling average of about half a minute), percent.</summary>
    public double Baseline { get; set; }
    /// <summary>How many spikes of the same cause this entry stands for.</summary>
    public int Times { get; set; } = 1;
    /// <summary>The programs whose use rose the most over their own usual level during it, largest first, at most 5.</summary>
    public List<SpikeProgram> Programs { get; set; } = [];
    /// <summary>True when the first program accounts for at least half of the rise.</summary>
    public bool Explained { get; set; }
    /// <summary>
    /// Drivers' share of the processor (DPC plus interrupt time) at its highest during the spike, and just
    /// before it. Null when the counters could not be read.
    /// </summary>
    public double? DriversPeak { get; set; }
    public double? DriversBaseline { get; set; }
    /// <summary>True when the drivers' share rose noticeably during it.</summary>
    public bool DriversRose { get; set; }
    /// <summary>
    /// True when the app in front (or the app PcTuner's analysis was centred on) rose by
    /// <see cref="SpikeWatch.FocusRisePoints"/> or more during it. Such a spike never goes on a background
    /// program's record: the program may have been doing the front app's work.
    /// </summary>
    public bool FocusRose { get; set; }
    /// <summary>One plain sentence built from the facts above. Filled in when sent; not stored.</summary>
    public string Explanation { get; set; } = "";
}

/// <summary>One program's part in a spike. A program is all the processes of one file name added up.</summary>
public sealed class SpikeProgram
{
    /// <summary>The file name, e.g. "chrome.exe". Never a path.</summary>
    public string Name { get; set; } = "";
    /// <summary>
    /// How far its use rose over its own usual level, at most during the spike: in points of the whole
    /// processor (as Task Manager counts it) for a processor or core spike, in points of a graphics engine
    /// for a GPU spike.
    /// </summary>
    public double Rise { get; set; }
    /// <summary>
    /// Its rise against the spike's rise, 0 to 1. For a core spike the program's rise is counted in one core's
    /// worth, which is all it could add to one core; Windows does not say it ran on that core.
    /// </summary>
    public double Share { get; set; }
    /// <summary>
    /// It was the app in front, or the app PcTuner's analysis was centred on, or it was started by one of them
    /// (see <see cref="StartedByFocus"/>).
    /// </summary>
    public bool InFocus { get; set; }
    /// <summary>
    /// It was not the app in front itself, but one of its processes was started by that app (or the primary
    /// app), directly or through one process between them: a helper doing the app's work.
    /// </summary>
    public bool StartedByFocus { get; set; }
    /// <summary>One of its processes started during the spike or just before it.</summary>
    public bool NewlyStarted { get; set; }
    /// <summary>Neither in focus nor newly started.</summary>
    public bool Background { get; set; }
}
