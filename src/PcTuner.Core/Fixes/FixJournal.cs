using System.Globalization;
using System.Text.Json.Serialization;
using PcTuner.Core.Store;

namespace PcTuner.Core.Fixes;

public enum JournalState
{
    /// <summary>Saved with the before-values; the writes have not finished. Only ever seen on disk.</summary>
    Pending,
    Applied,
    /// <summary>A write failed; the steps say what was put back and what, if anything, was not.</summary>
    Failed,
    /// <summary>Found as Pending when the program started: it stopped part-way. The before-values are there to restore.</summary>
    Interrupted,
    Undone,
}

public enum StepOutcome
{
    NotWritten,
    Written,
    /// <summary>Written, then put back because a later step failed.</summary>
    RolledBack,
    /// <summary>Written, and could not be put back. The entry can still be undone later.</summary>
    LeftChanged,
    Undone,
}

public sealed class JournalStep
{
    public FixStepKind Kind { get; set; }
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>What was there before, including "did not exist".</summary>
    public SettingValue Before { get; set; } = SettingValue.Missing;
    public SettingValue After { get; set; } = SettingValue.Missing;
    public StepOutcome Outcome { get; set; }

    [JsonIgnore]
    public string Location => Kind == FixStepKind.PowerScheme ? "Active power plan" : $@"HKCU\{Key.Trim('\\')}\{Name}";
}

public sealed class JournalEntry
{
    public string Id { get; set; } = "";
    public string FixId { get; set; } = "";
    public string Title { get; set; } = "";
    [JsonIgnore]
    public DateTimeOffset Time { get; set; }
    public List<JournalStep> Steps { get; set; } = [];
    public JournalState State { get; set; }
    [JsonIgnore]
    public DateTimeOffset? UndoneAt { get; set; }

    // Times are stored as text, not as JSON dates. SafeFile checksums the document, then writes it a
    // second time inside its envelope, and on that second pass the "+" of a time zone east of Greenwich
    // (or of UTC itself, "+00:00") comes out as an escape sequence. The checksum then never matches and the
    // whole journal is set aside as damaged at the next start. Text is escaped the same way both times.
    [JsonPropertyName("time")]
    public string TimeText
    {
        get => Format(Time);
        set => Time = Parse(value) ?? default;
    }

    [JsonPropertyName("undoneAt")]
    public string? UndoneAtText
    {
        get => UndoneAt is { } at ? Format(at) : null;
        set => UndoneAt = Parse(value);
    }

    /// <summary>What went wrong, for Failed and Interrupted entries.</summary>
    public string Note { get; set; } = "";

    private static string Format(DateTimeOffset time) => time.ToString("o", CultureInfo.InvariantCulture);

    private static DateTimeOffset? Parse(string? text) =>
        DateTimeOffset.TryParseExact(text, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time) ? time : null;
}

/// <summary>
/// The log of every change PcTuner has made, kept in <c>%LOCALAPPDATA%\PcTuner\fixes.json</c> through
/// <see cref="SafeFile{T}"/>. It is written ahead: an entry with the before-values is on disk before the
/// first setting is touched, so a crash at any point leaves enough to put things back.
///
/// It lives in the user's own folder because the dashboard that applies fixes is unelevated and only
/// changes that user's own settings. The research's advice to keep a journal where a standard user cannot
/// edit it applies to an elevated service acting on the journal, which this build does not have.
/// </summary>
public sealed class FixJournal
{
    public const int Schema = 1;
    public const int Keep = 200;

    private sealed class Stored
    {
        public List<JournalEntry> Entries { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly SafeFile<Stored> _file;
    private readonly List<JournalEntry> _entries = []; // oldest first

    public FixJournal(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        _file = new SafeFile<Stored>(path ?? DataFolder.PathOf("fixes.json"), Schema);
        var stored = _file.Load();
        if (stored is not null) _entries.AddRange(stored.Entries.Where(e => e.Id.Length > 0));

        // An entry still Pending was cut short: the program died between saving it and finishing the writes.
        bool found = false;
        foreach (var entry in _entries.Where(e => e.State == JournalState.Pending))
        {
            entry.State = JournalState.Interrupted;
            entry.Note = "PcTuner stopped before this fix finished. Some of these settings may have been changed; undo puts back whichever were.";
            found = true;
        }
        if (found && CanSave) Save((clock ?? (() => DateTimeOffset.Now))());
    }

    public string Path => _file.Path;

    /// <summary>True when the file on disk was written by a newer build. Nothing is saved, so nothing may be changed.</summary>
    public bool Newer => _file.Newer;

    /// <summary>
    /// False when saving would be refused or would destroy history: a newer build's file, or a file that
    /// exists but could not be opened (saving over it would lose every entry in it).
    /// </summary>
    public bool CanSave => !_file.Newer && _file.LastLoad != LoadOutcome.Unreadable;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<JournalEntry> Entries
    {
        get { lock (_gate) return [.. Enumerable.Reverse(_entries)]; }
    }

    /// <summary>Entries cut short by a crash, for the screen to offer a restore.</summary>
    public IReadOnlyList<JournalEntry> Interrupted
    {
        get { lock (_gate) return [.. Enumerable.Reverse(_entries).Where(e => e.State == JournalState.Interrupted)]; }
    }

    public JournalEntry? Find(string id)
    {
        lock (_gate) return _entries.Find(e => e.Id == id);
    }

    /// <summary>Adds an entry and saves. False, with the entry not kept, when it could not be saved.</summary>
    public bool Add(JournalEntry entry, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!CanSave) return false;
            _entries.Add(entry);
            if (Save(now)) return true;
            _entries.Remove(entry);
            return false;
        }
    }

    /// <summary>Saves after an entry was changed in place. False when it could not be saved.</summary>
    public bool Update(DateTimeOffset now)
    {
        lock (_gate) return CanSave && Save(now);
    }

    private bool Save(DateTimeOffset now)
    {
        // The newest 200. An entry that still stands for a change in progress is never dropped, whatever
        // its age: it is the only record of what to put back.
        int excess = _entries.Count - Keep;
        for (int i = 0; excess > 0 && i < _entries.Count;)
        {
            if (_entries[i].State is JournalState.Pending or JournalState.Interrupted) { i++; continue; }
            _entries.RemoveAt(i);
            excess--;
        }
        return _file.Save(new Stored { Entries = _entries }, now);
    }
}
