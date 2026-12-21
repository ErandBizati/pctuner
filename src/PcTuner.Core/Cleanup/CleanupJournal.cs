using System.Globalization;
using System.Text.Json.Serialization;
using PcTuner.Core.Store;

namespace PcTuner.Core.Cleanup;

public enum CleanupState
{
    /// <summary>Saved before acting; the action has not finished. Only ever seen on disk.</summary>
    Pending,
    /// <summary>Removed: in the Recycle Bin, or the Run value deleted.</summary>
    Done,
    /// <summary>Part of a folder went to the Recycle Bin; the rest is still there.</summary>
    Partly,
    /// <summary>Windows refused or the user declined; nothing, or nothing known, was removed.</summary>
    Failed,
    /// <summary>Found as Pending at start: PcTuner stopped part-way. Check the Recycle Bin or the Run key.</summary>
    Interrupted,
    /// <summary>A removed Run value that was written back.</summary>
    PutBack,
}

/// <summary>One removal: what, where, how big, why, and how it went.</summary>
public sealed class CleanupEntry
{
    public string Id { get; set; } = "";
    [JsonIgnore]
    public DateTimeOffset Time { get; set; }
    public LeftoverKind Kind { get; set; }
    public LeftoverAction Action { get; set; }
    public string Title { get; set; } = "";
    /// <summary>The file or folder moved to the Recycle Bin.</summary>
    public string? Path { get; set; }
    public long? SizeBytes { get; set; }
    public bool SizeIsLowerBound { get; set; }

    /// <summary>For a Run value: which of the two keys, its name, its data exactly as stored and whether it was REG_EXPAND_SZ.</summary>
    public RunKey? RunKey { get; set; }
    public string? ValueName { get; set; }
    public string? ValueData { get; set; }
    public bool ValueExpandable { get; set; }

    public List<string> Evidence { get; set; } = [];
    public CleanupState State { get; set; }
    /// <summary>Done, but not to the Recycle Bin: Windows asked whether to delete it permanently and the user agreed.</summary>
    public bool Permanent { get; set; }
    /// <summary>What happened, in words.</summary>
    public string Outcome { get; set; } = "";

    [JsonIgnore]
    public DateTimeOffset? PutBackAt { get; set; }

    // Stored as text, for the reason given on JournalEntry.TimeText in the fixes journal.
    [JsonPropertyName("time")]
    public string TimeText
    {
        get => Time.ToString("o", CultureInfo.InvariantCulture);
        set => Time = DateTimeOffset.TryParseExact(value, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : default;
    }

    [JsonPropertyName("putBackAt")]
    public string? PutBackAtText
    {
        get => PutBackAt?.ToString("o", CultureInfo.InvariantCulture);
        set => PutBackAt = DateTimeOffset.TryParseExact(value, "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
    }
}

/// <summary>
/// The removal log, <c>cleanup.json</c> in the data folder, through <see cref="SafeFile{T}"/>. The dashboard is
/// its only writer. Written ahead: an entry is on disk before anything is removed, so a crash leaves a record.
/// </summary>
public sealed class CleanupJournal
{
    public const int Schema = 1;
    public const int Keep = 500;

    private sealed class Stored
    {
        public List<CleanupEntry> Entries { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly SafeFile<Stored> _file;
    private readonly List<CleanupEntry> _entries = []; // oldest first

    public CleanupJournal(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        _file = new SafeFile<Stored>(path ?? DataFolder.PathOf("cleanup.json"), Schema);
        var stored = _file.Load();
        if (stored is not null) _entries.AddRange(stored.Entries.Where(e => e.Id.Length > 0));

        bool found = false;
        foreach (var entry in _entries.Where(e => e.State == CleanupState.Pending))
        {
            entry.State = CleanupState.Interrupted;
            entry.Outcome = "PcTuner stopped before this removal finished. Look in the Recycle Bin, or in the Run key, to see whether it went.";
            found = true;
        }
        if (found && CanSave) Save((clock ?? (() => DateTimeOffset.Now))());
    }

    public string Path => _file.Path;
    public bool Newer => _file.Newer;
    public bool CanSave => !_file.Newer && _file.LastLoad != LoadOutcome.Unreadable;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CleanupEntry> Entries
    {
        get { lock (_gate) return [.. Enumerable.Reverse(_entries)]; }
    }

    public CleanupEntry? Find(string id)
    {
        lock (_gate) return _entries.Find(e => e.Id == id);
    }

    public bool Add(CleanupEntry entry, DateTimeOffset now)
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

    public bool Update(DateTimeOffset now)
    {
        lock (_gate) return CanSave && Save(now);
    }

    private bool Save(DateTimeOffset now)
    {
        int excess = _entries.Count - Keep;
        for (int i = 0; excess > 0 && i < _entries.Count;)
        {
            // A removed Run value is the only record of what to put back: kept whatever its age.
            if (_entries[i].State is CleanupState.Pending or CleanupState.Interrupted
                || (_entries[i].State == CleanupState.Done && _entries[i].Action == LeftoverAction.RemoveRunValue))
            {
                i++;
                continue;
            }
            _entries.RemoveAt(i);
            excess--;
        }
        return _file.Save(new Stored { Entries = _entries }, now);
    }
}
