using System.Text.Json.Serialization;

namespace PcTuner.Core.Health;

/// <summary>Something that is not working as it should, seen once or many times.</summary>
public sealed class HealthIssue
{
    /// <summary>Stable across runs: the same fault in the same program is one issue, however often it happens.</summary>
    public string Id { get; set; } = "";
    public Severity Severity { get; set; }
    public string Title { get; set; } = "";
    /// <summary>What was observed the last time.</summary>
    public string Detail { get; set; } = "";
    public string Advice { get; set; } = "";
    /// <summary>Where it was read from, e.g. "System log" or "watching processes".</summary>
    public string Source { get; set; } = "";
    public DateTimeOffset FirstSeen { get; set; }
    public DateTimeOffset LastSeen { get; set; }
    public int Count { get; set; }
    /// <summary>The latest few times it happened, newest first.</summary>
    public List<DateTimeOffset> Recent { get; set; } = [];
    /// <summary>What else was noted shortly before the latest occurrence. A lead to follow, not a cause.</summary>
    public string Near { get; set; } = "";
    /// <summary>
    /// A change rather than a fault, such as the displays being rearranged. Kept so that faults can be placed
    /// against it, and not shown among the problems.
    /// </summary>
    public bool IsNote { get; set; }
    /// <summary>
    /// The program this is about, as a file name such as "explorer.exe"; empty when it is not about one
    /// program. Never a path: a path names the user's folders.
    /// </summary>
    public string Program { get; set; } = "";
    /// <summary>What kind of thing the program was caught doing, for the long-term ledger. Null when it is not about one program.</summary>
    public Store.OffenceKind? Offence { get; set; }
    /// <summary>
    /// How many times it happened on each of the last <see cref="HealthJournal.DaysKept"/> days it happened on,
    /// by local date ("2026-12-01"). This is what lets a fault be described as a rate and not just as present.
    /// </summary>
    public Dictionary<string, int> Days { get; set; } = [];
    /// <summary>Separate occasions: sightings within an hour of each other count as one. 0 in entries from before this was counted.</summary>
    public int Occasions { get; set; }

    [JsonIgnore] public bool IsRecent => IsRecentAt(DateTimeOffset.Now);

    public bool IsRecentAt(DateTimeOffset now) => now - LastSeen < TimeSpan.FromHours(24);
}

/// <summary>One sighting of a fault, as a detector reports it.</summary>
/// <param name="Count">How many times it happened since the detector last reported.</param>
/// <param name="Program">The program it is about, as a file name; empty when it is not about one program.</param>
/// <param name="Offence">What the program was caught doing, when the sighting is about one program.</param>
public sealed record Sighting(
    string Id, Severity Severity, string Title, string Detail, string Advice, string Source, DateTimeOffset At,
    int Count = 1, bool IsNote = false, string Program = "", Store.OffenceKind? Offence = null);
