using PcTuner.Core.Hold;
using PcTuner.Core.Metrics;
using PcTuner.Core.Watch;

namespace PcTuner.Core.Control;

// What a dashboard may ask its collector, and what it gets back. Both travel on the same pipe as the
// snapshots, one JSON object per line:
//
//   dashboard -> collector   a Command
//   collector -> dashboard   a snapshot, or {"reply":{...}} sent only to the dashboard that asked
//
// The collector treats every command as untrusted input: unknown kinds and oversize or malformed lines are
// refused, text is length-checked, and nothing in a command is ever used as a path, a registry key or a
// command line. A program is named by its file name only.

public static class CommandKind
{
    public const string Query = "query";              // Metrics, From, To, MaxPoints        -> Reply.Series
    public const string WatchStart = "watch.start";   // Program, Minutes, Label             -> Reply.Watch
    public const string WatchStop = "watch.stop";     // Target (watch id)
    public const string WatchForget = "watch.forget"; // Target (report id)
    public const string AlertSet = "alert.set";       // Alert (Id empty = new)              -> Reply.Alert
    public const string AlertRemove = "alert.remove"; // Target (alert id)
    public const string HoldCheck = "hold.check";     // Program                             -> Reply.HoldCheck
    public const string HoldStart = "hold.start";     // Program, Minutes (0 = until released) -> Reply.Hold
    public const string HoldRelease = "hold.release"; // Target (hold id), or "" for all
    public const string Linger = "linger";            // nothing: asks what would keep the collector alive
}

public sealed class Command
{
    public const int MaxLineBytes = 8 << 10;
    public const int MaxMetrics = 8;
    public const int MaxPoints = 2000;
    public const int MaxText = 120;

    /// <summary>Chosen by the dashboard; comes back on the reply.</summary>
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Program { get; set; } = "";
    public string Target { get; set; } = "";
    public string Label { get; set; } = "";
    public double Minutes { get; set; }
    public List<string> Metrics { get; set; } = [];
    public DateTimeOffset? From { get; set; }
    public DateTimeOffset? To { get; set; }
    public int MaxPointsWanted { get; set; }
    public AlertRule? Alert { get; set; }
}

public sealed class Reply
{
    public string Id { get; set; } = "";
    public bool Ok { get; set; }
    /// <summary>One plain sentence: what was done, or why it was refused.</summary>
    public string Message { get; set; } = "";
    public SeriesSet? Series { get; set; }
    public WatchRecord? Watch { get; set; }
    public AlertRule? Alert { get; set; }
    public HoldCheck? HoldCheck { get; set; }
    public HoldRecord? Hold { get; set; }
}

/// <summary>What the collector does with a command. Implementations must be safe to call from any thread.</summary>
public interface ICommandHandler
{
    Reply Handle(Command command);
}
