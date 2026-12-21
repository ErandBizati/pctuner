namespace PcTuner.Core.Storage;

/// <summary>A file found by its id: where it is now and how large it is.</summary>
/// <param name="Refused">The file exists but Windows refused to open it even to read its name (another
/// account's or the system's); <see cref="Path"/> is then empty.</param>
public readonly record struct ResolvedFile(string Path, long Bytes, bool IsFolder, bool Refused = false)
{
    /// <summary>A file that exists but may not be opened.</summary>
    public static ResolvedFile NotAllowed => new("", 0, false, true);
}

/// <summary>Looks a file up by its id. The real one opens it by id on the volume; tests pretend.</summary>
public interface IFileResolver
{
    /// <summary>
    /// The file's path and size; <see cref="ResolvedFile.NotAllowed"/> when it exists but may not be opened;
    /// null when there is no longer a file with this id.
    /// </summary>
    ResolvedFile? Resolve(FileRef id);
}

/// <summary>
/// A file that changed recently, as the live-writes list shows it.
/// </summary>
/// <param name="Path">Where the file is, or null when it was gone before it could be looked up or Windows refused to name it.</param>
/// <param name="Folder">For a file with no known path: the folder it was in, when that could be found.</param>
/// <param name="What">The kinds as words: "created, written".</param>
/// <param name="Count">How many journal records named it.</param>
/// <param name="Bytes">Its size when last looked at; null when it is gone or was not looked at. The journal has no byte counts.</param>
/// <param name="Refused">The file exists but Windows would not open it for this account, so its name is unknown.</param>
public sealed record FileChange(string? Path, string? Folder, ChangeKinds Kinds, string What, int Count, DateTimeOffset Last, long? Bytes, bool Gone, bool Refused = false);

/// <summary>
/// Gathers journal records by file and turns ids into paths, within fixed bounds: at most
/// <c>resolvePerPoll</c> lookups each time <see cref="Resolve"/> runs (the rest wait for the next), at most
/// <c>maxTracked</c> files kept (the longest unchanged are dropped first), changes older than
/// <c>keep</c> forgotten, and bounded caches of paths already found and ids already gone, so the same file
/// is not opened again and again. Folders are left out.
/// </summary>
public sealed class ChangeTracker
{
    private sealed class Entry(FileRef id)
    {
        public readonly FileRef Id = id;
        public FileRef Parent;
        public ChangeKinds Kinds;
        public int Count;
        public long Last; // file time
        public bool NeedsLook = true;
        public bool Deleted;
        public bool IsFolder;
        public bool Gone;
        public bool Refused;
        public string? Path;
        public string? Folder;
        public long? Bytes;
    }

    private readonly IFileResolver _resolver;
    private readonly int _resolvePerPoll;
    private readonly long _keepTicks;
    private readonly int _maxTracked;
    private readonly Dictionary<FileRef, Entry> _entries = [];
    private readonly BoundedCache<FileRef, string> _paths;
    private readonly BoundedCache<FileRef, string> _folders;
    private readonly BoundedCache<FileRef, bool> _gone;
    private readonly BoundedCache<FileRef, bool> _refused;

    public ChangeTracker(IFileResolver resolver, int resolvePerPoll = 200, TimeSpan? keep = null, int maxTracked = 4000, int maxCached = 20000)
    {
        _resolver = resolver;
        _resolvePerPoll = Math.Max(0, resolvePerPoll);
        _keepTicks = (keep ?? TimeSpan.FromMinutes(5)).Ticks;
        _maxTracked = Math.Max(1, maxTracked);
        _paths = new BoundedCache<FileRef, string>(maxCached);
        _folders = new BoundedCache<FileRef, string>(Math.Max(1, maxCached / 4));
        _gone = new BoundedCache<FileRef, bool>(maxCached);
        _refused = new BoundedCache<FileRef, bool>(Math.Max(1, maxCached / 4));
    }

    /// <summary>Files being followed now.</summary>
    public int Tracked => _entries.Count;

    /// <summary>Files changed but not yet looked up (the lookups per poll ran out).</summary>
    public int Pending => _entries.Values.Count(e => e.NeedsLook && !e.Deleted);

    public int CachedPaths => _paths.Count;
    public int CachedFolders => _folders.Count;
    public int GoneIds => _gone.Count;
    public int RefusedIds => _refused.Count;

    /// <summary>Lookups made by the last <see cref="Resolve"/>.</summary>
    public int LastLookups { get; private set; }

    public void Add(List<UsnRecord> records)
    {
        foreach (var r in records)
        {
            if (r.IsFolder) continue;
            if (!_entries.TryGetValue(r.File, out var e)) _entries[r.File] = e = new Entry(r.File);
            if (e.IsFolder) continue;
            e.Kinds |= UsnReasons.Kinds(r.Reason);
            e.Count++;
            if (r.TimeStamp > e.Last) e.Last = r.TimeStamp;
            e.Parent = r.Parent;
            e.NeedsLook = true;
            if ((r.Reason & UsnReasons.RenameNewName) != 0)
            {
                // Its old path is no longer where it is.
                _paths.Remove(r.File);
                e.Path = null;
            }
            if ((r.Reason & UsnReasons.FileDelete) != 0) e.Deleted = true;
        }
        if (_entries.Count > _maxTracked) Trim(_maxTracked);
    }

    /// <summary>Looks up the files that changed since the last call, newest first, within the budget.</summary>
    public void Resolve()
    {
        int budget = _resolvePerPoll;
        // Ids never looked up come first; files already known only need their size read again.
        var waiting = _entries.Values.Where(e => e.NeedsLook && !e.IsFolder)
            .OrderBy(e => e.Deleted || _gone.Contains(e.Id) || _refused.Contains(e.Id) || _paths.Contains(e.Id) ? 1 : 0)
            .ThenByDescending(e => e.Last)
            .ToList();

        foreach (var e in waiting)
        {
            if (e.Deleted || _gone.Contains(e.Id))
            {
                // Gone: no lookup can find it. Its path is known only if it was found before it went.
                e.Path ??= _paths.Get(e.Id);
                e.Gone = true;
                e.Bytes = null;
                _paths.Remove(e.Id);
                _gone.Set(e.Id, true);
                if (e.Path is null && e.Folder is null) FindFolder(e, ref budget);
                e.NeedsLook = false;
                continue;
            }

            if (_refused.Contains(e.Id))
            {
                // Windows will not open it for this account; asking again would get the same answer.
                e.Refused = true;
                e.NeedsLook = false;
                continue;
            }

            string? cached = _paths.Get(e.Id);
            if (budget == 0)
            {
                if (cached is not null)
                {
                    e.Path = cached;
                    e.NeedsLook = false;
                }
                continue;
            }

            budget--;
            var found = _resolver.Resolve(e.Id);
            if (found is null)
            {
                _gone.Set(e.Id, true);
                _paths.Remove(e.Id);
                e.Gone = true;
                e.Path ??= cached;
                e.Bytes = null;
                if (e.Path is null) FindFolder(e, ref budget);
            }
            else if (found.Value.Refused)
            {
                _refused.Set(e.Id, true);
                e.Refused = true;
                if (e.Path is null) FindFolder(e, ref budget);
            }
            else if (found.Value.IsFolder)
            {
                e.IsFolder = true;
            }
            else
            {
                _paths.Set(e.Id, found.Value.Path);
                e.Path = found.Value.Path;
                e.Bytes = found.Value.Bytes;
                e.Gone = false;
            }
            e.NeedsLook = false;
        }
        LastLookups = _resolvePerPoll - budget;
    }

    /// <summary>The changes of the last few minutes that can be shown, newest first.</summary>
    public IReadOnlyList<FileChange> Current(DateTimeOffset now)
    {
        long oldest = now.UtcDateTime.ToFileTimeUtc() - _keepTicks;
        var stale = _entries.Values.Where(e => e.Last < oldest || e.IsFolder).Select(e => e.Id).ToList();
        foreach (var id in stale) _entries.Remove(id);

        return _entries.Values
            .Where(e => e.Path is not null || e.Gone || e.Refused)
            .OrderByDescending(e => e.Last)
            .Select(e => new FileChange(e.Path, e.Folder, e.Kinds, UsnReasons.Words(e.Kinds), e.Count, ToTime(e.Last), e.Gone ? null : e.Bytes, e.Gone, e.Refused && !e.Gone))
            .ToList();
    }

    /// <summary>Forgets every file being followed (the caches of paths and gone ids stay).</summary>
    public void Clear() => _entries.Clear();

    private string? FindFolder(Entry e, ref int budget)
    {
        if (e.Parent == default) return null;
        if (_folders.Get(e.Parent) is { } known) return e.Folder = known;
        if (budget == 0) return null;
        budget--;
        if (_resolver.Resolve(e.Parent) is { IsFolder: true } folder)
        {
            _folders.Set(e.Parent, folder.Path);
            e.Folder = folder.Path;
        }
        return e.Folder;
    }

    private void Trim(int keep)
    {
        foreach (var e in _entries.Values.OrderBy(e => e.Last).Take(_entries.Count - keep).ToList()) _entries.Remove(e.Id);
    }

    private static DateTimeOffset ToTime(long fileTime) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)).ToLocalTime() : DateTimeOffset.MinValue;
}

/// <summary>A dictionary that holds at most a fixed number of items; the oldest added are dropped first.</summary>
public sealed class BoundedCache<TKey, TValue>(int capacity) where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _items = [];
    private readonly Queue<TKey> _order = new();

    public int Capacity { get; } = Math.Max(1, capacity);
    public int Count => _items.Count;

    public bool Contains(TKey key) => _items.ContainsKey(key);

    public TValue? Get(TKey key) => _items.TryGetValue(key, out var value) ? value : default;

    public void Set(TKey key, TValue value)
    {
        if (!_items.ContainsKey(key)) _order.Enqueue(key);
        _items[key] = value;
        while (_items.Count > Capacity && _order.TryDequeue(out var oldest)) _items.Remove(oldest);
        // Keys removed by hand leave their place in the queue behind; it is tidied when it grows too long.
        if (_order.Count > 2 * Capacity)
        {
            var live = _order.Where(_items.ContainsKey).Distinct().ToList();
            _order.Clear();
            foreach (var k in live) _order.Enqueue(k);
        }
    }

    public bool Remove(TKey key) => _items.Remove(key);
}
