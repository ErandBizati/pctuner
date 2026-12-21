using PcTuner.Core.Store;

namespace PcTuner.Core.Guided;

/// <summary>How one walk through a guided fix ended.</summary>
public sealed class GuidedRecord
{
    public DateTimeOffset At { get; set; }
    /// <summary>The guided fix, by id.</summary>
    public string Fix { get; set; } = "";
    /// <summary>The finding it was started from; "" when it was started by hand.</summary>
    public string Finding { get; set; } = "";
    public GuidedOutcome Outcome { get; set; }
    /// <summary>The step that fixed it, by id; "" when it cleared by itself or nothing fixed it.</summary>
    public string Step { get; set; } = "";
    /// <summary>The person said it works, as opposed to the check finding it fixed.</summary>
    public bool ByUser { get; set; }
    /// <summary>The steps that were done and did not help, by id.</summary>
    public List<string> Tried { get; set; } = [];
    /// <summary>What the checks read along the way. No device names.</summary>
    public List<string> Readings { get; set; } = [];
}

/// <summary>
/// What fixed it last time, kept in <c>guided-fixes.json</c> in PcTuner's data folder and nowhere else. A
/// fault that keeps coming back builds a history here, and the step that keeps fixing it points at the cause.
/// The dashboard is its only writer.
/// </summary>
public sealed class GuidedHistory
{
    public const int Schema = 1;
    public const int MaxRecords = 200;
    private const int MaxText = 300;

    private sealed class Stored
    {
        public List<GuidedRecord> Records { get; set; } = [];
    }

    private readonly SafeFile<Stored>? _file;
    private readonly List<GuidedRecord> _records = []; // oldest first

    public static string DefaultPath => DataFolder.PathOf("guided-fixes.json");

    /// <param name="path">Where it is kept. Null keeps it in memory only (tests, the demo).</param>
    public GuidedHistory(string? path = null)
    {
        if (path is null) return;
        _file = new SafeFile<Stored>(path, Schema, maxBytes: 4L << 20);
        if (_file.Load() is not { } stored) return;
        foreach (var r in stored.Records ?? [])
            if (r is not null && Enum.IsDefined(r.Outcome)) _records.Add(Clean(r));
        _records.Sort((a, b) => a.At.CompareTo(b.At));
        Trim();
    }

    public IReadOnlyList<GuidedRecord> Records => _records;

    /// <summary>Adds a walk and saves. Returns false when it could not be saved; it is still remembered until the window closes.</summary>
    public bool Add(GuidedRecord record, DateTimeOffset now)
    {
        _records.Add(Clean(record));
        Trim();
        if (_file is null) return true;
        if (_file.Newer) return false; // written by a newer build: left alone
        return _file.Save(new Stored { Records = [.. _records] }, now);
    }

    private void Trim()
    {
        if (_records.Count > MaxRecords) _records.RemoveRange(0, _records.Count - MaxRecords);
    }

    /// <summary>The file's contents are input, not instructions: ids are held to the shape of an id, texts are cut short.</summary>
    private static GuidedRecord Clean(GuidedRecord r)
    {
        static string Id(string? text) => string.IsNullOrEmpty(text) ? "" : new string([.. text.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').Take(64)]);
        static string Text(string? text) => string.IsNullOrEmpty(text) ? "" : text.Length > MaxText ? text[..MaxText] : text;
        r.Fix = Id(r.Fix);
        r.Finding = Id(r.Finding);
        r.Step = Id(r.Step);
        r.Tried = [.. (r.Tried ?? []).Select(Id).Where(s => s.Length > 0).Take(32)];
        r.Readings = [.. (r.Readings ?? []).Where(s => s is not null).Select(Text).Take(16)];
        return r;
    }

    /// <summary>
    /// What the history says about a fix, for the top of its panel: what fixed it last time, and, once the
    /// same step has fixed it more than once, what that points to. "" when it was never walked to an end.
    /// </summary>
    public string Summary(GuidedFix fix)
    {
        var ended = _records.Where(r => r.Fix == fix.Id && r.Outcome is GuidedOutcome.Fixed or GuidedOutcome.NotFixed).ToList();
        if (ended.Count == 0) return "";
        var fixes = ended.Where(r => r.Outcome == GuidedOutcome.Fixed).ToList();
        if (fixes.Count == 0)
            return $"Walked through {Times(ended.Count)} before ({ended[^1].At.ToLocalTime():d MMM}); no step fixed it then.";

        var last = fixes[^1];
        string when = last.At.ToLocalTime().ToString("d MMM");
        if (fix.Steps.FirstOrDefault(s => s.Id == last.Step) is not { } step)
            return $"Last time ({when}) it cleared without any of these steps.";

        string text = $"Last time ({when}), \"{step.Title}\" fixed this.";
        int same = fixes.Count(r => r.Step == step.Id);
        if (same >= 2)
        {
            text += $" That step has fixed it {same} of the {fixes.Count} times it was fixed.";
            if (step.PointsTo.Length > 0) text += " That points to this: " + step.PointsTo;
        }
        return text;
    }

    /// <summary>Which step to suggest starting at: the one that fixed it last time, when there is one.</summary>
    public string LastFixedBy(GuidedFix fix) => _records.LastOrDefault(r => r.Fix == fix.Id && r.Outcome == GuidedOutcome.Fixed)?.Step ?? "";

    private static string Times(int n) => n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";
}
