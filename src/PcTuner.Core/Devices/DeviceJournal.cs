using PcTuner.Core.Store;

namespace PcTuner.Core.Devices;

/// <summary>
/// What the device watch saw in the last weeks, kept across restarts in <c>devices.json</c>: a sound device
/// going away and coming back, a USB device reconnecting, the audio service stopping. The collector is its
/// only writer. It holds no device names (a kind, a class and a short key) and nothing about what was played.
/// Safe to use from several threads.
/// </summary>
public sealed class DeviceJournal
{
    public const int Schema = 1;
    public const int MaxEntries = 400;
    /// <summary>How many entries go to the dashboard, newest first.</summary>
    public const int MaxSent = 30;
    public const int MaxSignals = 24;
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(1);

    private sealed class Stored
    {
        public List<DeviceEntry> Entries { get; set; } = [];
    }

    private readonly object _gate = new();
    private readonly object _saveGate = new();
    private readonly SafeFile<Stored>? _file;
    private readonly List<DeviceEntry> _entries = []; // oldest first
    private DateTimeOffset _lastSave;
    private bool _changed;

    /// <summary>Grows whenever an entry is added or dropped.</summary>
    public int Version { get; private set; }

    public LoadOutcome LoadOutcome { get; } = LoadOutcome.Missing;

    public static string DefaultPath => DataFolder.PathOf("devices.json");

    /// <param name="path">Where it is kept. Null keeps it in memory only (tests, a one-off dump).</param>
    /// <param name="clock">Only used to drop what is past its keep time when the file is read.</param>
    public DeviceJournal(string? path = null, Func<DateTimeOffset>? clock = null)
    {
        if (path is null) return;
        _file = new SafeFile<Stored>(path, Schema);
        var stored = _file.Load();
        LoadOutcome = _file.LastLoad;
        if (stored is null) return;
        try
        {
            foreach (var e in stored.Entries ?? [])
            {
                if (e is null || !Enum.IsDefined(e.Kind)) continue;
                _entries.Add(Clean(e));
            }
            _entries.Sort((a, b) => a.At.CompareTo(b.At));
            Prune((clock ?? (() => DateTimeOffset.Now))());
        }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException)
        {
            Log.Warn($"the device journal could not be used and is started afresh: {e.Message}");
            _entries.Clear();
        }
    }

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    public void Add(DeviceEntry entry)
    {
        Clean(entry);
        lock (_gate)
        {
            _entries.Add(entry);
            if (_entries.Count > 1 && _entries[^2].At > entry.At) _entries.Sort((a, b) => a.At.CompareTo(b.At));
            Prune(entry.At);
            _changed = true;
            Version++;
        }
    }

    /// <summary>The entries of one kind for one device since a time that count (those in a quiet spell do not), oldest first.</summary>
    public List<DeviceEntry> Counted(DeviceEventKind kind, string device, DateTimeOffset since)
    {
        lock (_gate)
            return [.. _entries.Where(e => e.Kind == kind && e.At >= since && e.Quiet.Length == 0 && (device.Length == 0 || e.Device == device))];
    }

    /// <summary>How many separate occasions those entries make: ones within <paramref name="apart"/> of each other are one.</summary>
    public static int Occasions(IEnumerable<DeviceEntry> entries, TimeSpan apart)
    {
        int count = 0;
        DateTimeOffset? last = null;
        foreach (var e in entries.OrderBy(e => e.At))
        {
            if (last is null || e.At - last.Value > apart) count++;
            last = e.At;
        }
        return count;
    }

    /// <summary>The newest entries, newest first, as copies.</summary>
    public List<DeviceEntry> Newest(DateTimeOffset now, int max = MaxSent)
    {
        lock (_gate)
        {
            Prune(now);
            return [.. _entries.AsEnumerable().Reverse().Take(Math.Max(0, max)).Select(Copy)];
        }
    }

    private void Prune(DateTimeOffset now)
    {
        var oldest = now - Keep;
        int old = 0;
        while (old < _entries.Count && _entries[old].At < oldest) old++;
        if (_entries.Count - old > MaxEntries) old = _entries.Count - MaxEntries;
        if (old > 0)
        {
            _entries.RemoveRange(0, old);
            Version++;
        }
    }

    /// <summary>
    /// Writes the journal if anything changed, at most once a minute; <paramref name="force"/> writes now
    /// (shutdown). A failure is logged and tried again a minute later.
    /// </summary>
    public void Save(DateTimeOffset now, bool force = false)
    {
        Stored copy;
        lock (_gate)
        {
            if (_file is null || _file.Newer || !_changed) return;
            if (!force && (now - _lastSave).Duration() < SaveEvery) return;
            copy = new Stored { Entries = [.. _entries.Select(Copy)] };
            _changed = false;
            _lastSave = now;
        }
        bool saved;
        lock (_saveGate) saved = _file.Save(copy, now);
        if (!saved) lock (_gate) _changed = true;
    }

    private static DeviceEntry Copy(DeviceEntry e) => new()
    {
        At = e.At, Kind = e.Kind, Device = e.Device, Class = e.Class, Playing = e.Playing, App = e.App, Quiet = e.Quiet,
        Seconds = e.Seconds, Detail = e.Detail, Signals = [.. e.Signals],
    };

    /// <summary>
    /// Makes an entry safe to keep and send, whether it came from the watch or from a file: a finite number,
    /// a file name only, short texts, and never the name field.
    /// </summary>
    private static DeviceEntry Clean(DeviceEntry e)
    {
        static string Short(string? text, int max) => string.IsNullOrEmpty(text) ? "" : text.Length > max ? text[..max] : text;
        e.Seconds = double.IsFinite(e.Seconds) ? Math.Max(0, Math.Round(e.Seconds, 1)) : 0;
        e.Device = Short(e.Device, 16);
        e.Class = Short(e.Class, 60);
        e.Quiet = Short(e.Quiet, 16);
        e.Detail = Short(e.Detail, 300);
        string app = Short(e.App, 260).Trim().Trim('"');
        int cut = app.LastIndexOfAny(['\\', '/']);
        e.App = cut < 0 ? app : app[(cut + 1)..];
        e.Signals = [.. (e.Signals ?? []).Where(s => s is not null).Take(MaxSignals).Select(s => Short(s, 120))];
        e.Name = "";
        return e;
    }
}
