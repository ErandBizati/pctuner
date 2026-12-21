namespace PcTuner.Core.Watch;

// Wire types for timed watches ("watch this program for 30 minutes and tell me what it did") and for
// alerts the user sets on any metric. The collector runs both; the dashboard asks for them and shows them.

public enum WatchState { Running, Finished, Stopped, ProgramNeverSeen }

/// <summary>A watch on one program for a set time, and what it has measured so far or in the end.</summary>
public sealed class WatchRecord
{
    public string Id { get; set; } = "";
    /// <summary>File name, e.g. "chrome.exe". Every process with that name is added up.</summary>
    public string Program { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTimeOffset Start { get; set; }
    public double Minutes { get; set; }
    public WatchState State { get; set; }
    /// <summary>Seconds actually observed (less than asked while running, or when the PC slept).</summary>
    public double ObservedSeconds { get; set; }
    /// <summary>Seconds of that in which the program had at least one process running.</summary>
    public double RunningSeconds { get; set; }

    public double CpuAvgPercent { get; set; }
    public double CpuMaxPercent { get; set; }
    /// <summary>Processor time it used, in seconds of one core.</summary>
    public double CpuSeconds { get; set; }
    public double GpuAvgPercent { get; set; }
    public double GpuMaxPercent { get; set; }
    public long PrivateStartBytes { get; set; }
    public long PrivateEndBytes { get; set; }
    public long PrivateMinBytes { get; set; }
    public long PrivateMaxBytes { get; set; }
    public long WorkingSetMaxBytes { get; set; }
    public long VramMaxBytes { get; set; }
    public long BytesRead { get; set; }
    public long BytesWritten { get; set; }
    public double HardFaults { get; set; }
    public int HandlesStart { get; set; }
    public int HandlesEnd { get; set; }
    public int ProcessesMax { get; set; }
    /// <summary>Processes of it that started and that ended while watched.</summary>
    public int Starts { get; set; }
    public int Exits { get; set; }
    /// <summary>Seconds it was the app in focus.</summary>
    public double ForegroundSeconds { get; set; }
    /// <summary>Titles of findings that named it or showed while it was the app in focus, with seconds shown.</summary>
    public List<Store.SessionFinding> Findings { get; set; } = [];
    /// <summary>CPU percent and private bytes, one point per step, for the report's two small charts.</summary>
    public float[] CpuTrace { get; set; } = [];
    public float[] PrivateTrace { get; set; } = [];
    public double TraceStepSeconds { get; set; }
    /// <summary>Two or three plain sentences: what stood out, or that nothing did.</summary>
    public string Summary { get; set; } = "";
}

public enum AlertOp { Above, Below }

/// <summary>"Tell me when chrome's memory is above 8 GB for two minutes."</summary>
public sealed class AlertRule
{
    public string Id { get; set; } = "";
    /// <summary>A metric id from the catalog.</summary>
    public string Metric { get; set; } = "";
    public AlertOp Op { get; set; }
    public double Value { get; set; }
    /// <summary>How long the condition must hold before it counts.</summary>
    public double ForSeconds { get; set; } = 30;
    public bool Enabled { get; set; } = true;
    /// <summary>Filled in by the collector: whether it holds now, since when, and how often it has fired.</summary>
    public bool Firing { get; set; }
    public DateTimeOffset? FiringSince { get; set; }
    public DateTimeOffset? LastFired { get; set; }
    public int TimesFired { get; set; }
    public double? Latest { get; set; }
}

/// <summary>Sent when it changes and now and then: what is being watched, the newest reports, the alerts.</summary>
public sealed class WatchInfo
{
    public List<WatchRecord> Running { get; set; } = [];
    /// <summary>Finished watches, newest first.</summary>
    public List<WatchRecord> Reports { get; set; } = [];
    public List<AlertRule> Alerts { get; set; } = [];
}
