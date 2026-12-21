namespace PcTuner.Core.Storage;

/// <summary>What is known about a folder beyond its sizes.</summary>
[Flags]
public enum FolderFlags : byte
{
    None = 0,
    /// <summary>Windows refused to list it (usually another account's or the system's folder). Its size is unknown and counted as 0.</summary>
    Refused = 1,
    /// <summary>A junction, symbolic link or mount point. Recorded with size 0 and not entered, so nothing is counted twice.</summary>
    Link = 2,
    /// <summary>Listing stopped part-way (an error after some entries), or some entries had names that cannot be stored.</summary>
    Incomplete = 4,
}

/// <summary>One of the largest files in a folder.</summary>
/// <param name="LastWrite">Last change as a Windows file time (UTC); 0 when unknown.</param>
/// <param name="Link">A symbolic link to a file: listed with size 0, never followed.</param>
public readonly record struct MapFile(string Name, long Bytes, long AllocatedBytes, long LastWrite, bool Link)
{
    public DateTime? LastWriteUtc => DriveMap.FromFileTime(LastWrite);
}

/// <summary>
/// One folder of a drive map. The totals cover the folder and everything below it; <see cref="Files"/> are
/// its own largest files (largest first), and <c>Rest*</c> describe its own files that were not kept.
/// </summary>
public sealed class MapFolder
{
    public MapFolder(string name, int parent, FolderFlags flags, long lastWrite)
    {
        Name = name;
        Parent = parent;
        Flags = flags;
        NewestChange = lastWrite;
    }

    /// <summary>The folder's name; for the root, the drive (<c>C:</c>).</summary>
    public string Name { get; }

    /// <summary>The index of the folder it is in; -1 for the root. Always lower than this folder's own index.</summary>
    public int Parent { get; }

    public FolderFlags Flags { get; internal set; }

    /// <summary>Bytes of every file in it and below it (file sizes as Windows reports them).</summary>
    public long TotalBytes { get; internal set; }

    /// <summary>Space those files take on the disk (compressed, sparse and tiny files differ from their size).</summary>
    public long AllocatedBytes { get; internal set; }

    /// <summary>Files in it and below it.</summary>
    public long FileCount { get; internal set; }

    /// <summary>Folders below it (links included, the folder itself not).</summary>
    public long FolderCount { get; internal set; }

    /// <summary>The newest last-change time of the folder, its files and everything below it, as a Windows file time (UTC); 0 when unknown.</summary>
    public long NewestChange { get; internal set; }

    public DateTime? NewestChangeUtc => DriveMap.FromFileTime(NewestChange);

    /// <summary>Its own largest files, largest first, at most the scan's cap.</summary>
    public IReadOnlyList<MapFile> Files { get; internal set; } = [];

    /// <summary>Its own files that were not kept: how many, and their bytes ("N smaller files, X bytes").</summary>
    public long RestCount { get; internal set; }

    public long RestBytes { get; internal set; }
    public long RestAllocatedBytes { get; internal set; }

    public bool IsRefused => Flags.HasFlag(FolderFlags.Refused);
    public bool IsLink => Flags.HasFlag(FolderFlags.Link);
}

/// <summary>Facts about the drive and the scan that made a map.</summary>
/// <param name="Drive">The drive letter, upper case.</param>
public sealed record DriveHeader(
    char Drive,
    uint VolumeSerial,
    string Label,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    DateTimeOffset ScanStarted,
    TimeSpan ScanDuration);

/// <summary>
/// A map of one drive: every folder that could be listed, with sizes rolled up to the root, and per folder
/// its largest files. Folder 0 is the root; a folder's parent always comes before it, so a list in index
/// order is also a walk from the top. Read-only once built.
/// </summary>
public sealed class DriveMap
{
    private List<int>[]? _children;

    public DriveMap(DriveHeader header, IReadOnlyList<MapFolder> folders, long droppedFiles = 0)
    {
        if (folders.Count == 0) throw new ArgumentException("a map has at least its root", nameof(folders));
        Header = header;
        Folders = folders;
        DroppedFiles = droppedFiles;
        foreach (var f in folders)
        {
            if (f.IsRefused) RefusedFolders++;
            if (f.IsLink) Links++;
        }
    }

    public DriveHeader Header { get; }
    public IReadOnlyList<MapFolder> Folders { get; }
    public MapFolder Root => Folders[0];

    /// <summary>Folders Windows refused to list.</summary>
    public int RefusedFolders { get; }

    /// <summary>Junctions, symbolic links and mount points found and not entered.</summary>
    public int Links { get; }

    /// <summary>Files moved into their folder's remainder so the stored map stays under its size cap.</summary>
    public long DroppedFiles { get; }

    /// <summary>The indexes of the folders directly inside a folder, largest first.</summary>
    public IReadOnlyList<int> ChildrenOf(int folder)
    {
        if (_children is null)
        {
            var children = new List<int>[Folders.Count];
            for (int i = 1; i < Folders.Count; i++) (children[Folders[i].Parent] ??= []).Add(i);
            foreach (var list in children) list?.Sort((a, b) => Folders[b].TotalBytes.CompareTo(Folders[a].TotalBytes));
            _children = children;
        }
        return (IReadOnlyList<int>?)_children[folder] ?? [];
    }

    /// <summary>The full path of a folder, like <c>C:\Users\Public</c> (the root is <c>C:\</c>).</summary>
    public string PathOf(int folder)
    {
        if (folder == 0) return Folders[0].Name + "\\";
        var names = new Stack<string>();
        for (int i = folder; i > 0; i = Folders[i].Parent) names.Push(Folders[i].Name);
        return Folders[0].Name + "\\" + string.Join('\\', names);
    }

    /// <summary>The index of the folder at a full path, or -1 when the map has no such folder.</summary>
    public int Find(string path)
    {
        string root = Folders[0].Name;
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return -1;
        int at = 0;
        foreach (string part in path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            int next = -1;
            foreach (int child in ChildrenOf(at))
            {
                if (string.Equals(Folders[child].Name, part, StringComparison.OrdinalIgnoreCase))
                {
                    next = child;
                    break;
                }
            }
            if (next < 0) return -1;
            at = next;
        }
        return at;
    }

    internal static DateTime? FromFileTime(long fileTime) =>
        fileTime > 0 && fileTime < DateTime.MaxValue.ToFileTimeUtc() ? DateTime.FromFileTimeUtc(fileTime) : null;
}

/// <summary>
/// Builds a <see cref="DriveMap"/> from folders and their files as they are listed. Folders must be added
/// under a parent already added; a folder's own files are given once, when it is listed, and only its
/// largest are kept. <see cref="Build"/> rolls every total up to the root.
/// </summary>
public sealed class DriveMapBuilder
{
    public const int DefaultFilesPerFolder = 30;

    private readonly List<MapFolder> _folders = [];
    private readonly int _filesPerFolder;
    private bool _built;

    public DriveMapBuilder(string rootName, long rootLastWrite = 0, int filesPerFolder = DefaultFilesPerFolder)
    {
        _filesPerFolder = Math.Max(0, filesPerFolder);
        _folders.Add(new MapFolder(rootName, -1, FolderFlags.None, rootLastWrite));
    }

    public int Count => _folders.Count;
    public MapFolder this[int index] => _folders[index];

    /// <summary>Adds a folder inside <paramref name="parent"/> and returns its index.</summary>
    public int AddFolder(int parent, string name, long lastWrite, FolderFlags flags = FolderFlags.None)
    {
        if ((uint)parent >= (uint)_folders.Count) throw new ArgumentOutOfRangeException(nameof(parent));
        _folders.Add(new MapFolder(name, parent, flags, lastWrite));
        return _folders.Count - 1;
    }

    public void Flag(int folder, FolderFlags flags) => _folders[folder].Flags |= flags;

    /// <summary>
    /// Sets a folder's own files: keeps the largest (ties by name, so the result does not depend on the
    /// order Windows lists them in) and counts the others as its remainder.
    /// </summary>
    /// <param name="unkept">Files that are counted but never kept by name (their names could not be stored).</param>
    public void SetFiles(int folder, List<MapFile> files, IReadOnlyList<MapFile>? unkept = null)
    {
        var f = _folders[folder];
        long total = 0, allocated = 0, newest = f.NewestChange;
        unkept ??= [];
        foreach (var file in files.Concat(unkept))
        {
            total += file.Bytes;
            allocated += file.AllocatedBytes;
            if (file.LastWrite > newest) newest = file.LastWrite;
        }

        MapFile[] kept;
        if (files.Count <= _filesPerFolder)
        {
            kept = [.. files];
            Array.Sort(kept, Largest);
        }
        else
        {
            files.Sort(Largest);
            kept = files.GetRange(0, _filesPerFolder).ToArray();
        }

        long keptBytes = 0, keptAllocated = 0;
        foreach (var file in kept)
        {
            keptBytes += file.Bytes;
            keptAllocated += file.AllocatedBytes;
        }

        f.Files = kept;
        f.RestCount = files.Count + unkept.Count - kept.Length;
        f.RestBytes = total - keptBytes;
        f.RestAllocatedBytes = allocated - keptAllocated;
        f.TotalBytes = total;
        f.AllocatedBytes = allocated;
        f.FileCount = files.Count + unkept.Count;
        f.NewestChange = newest;
    }

    /// <summary>Rolls the totals up to the root and returns the finished map. Call once.</summary>
    public DriveMap Build(DriveHeader header)
    {
        if (_built) throw new InvalidOperationException("the map was already built");
        _built = true;
        // A parent always has a lower index than its folders, so one pass from the end adds every folder
        // into its parent after everything below it has been added into it.
        for (int i = _folders.Count - 1; i > 0; i--)
        {
            var f = _folders[i];
            var p = _folders[f.Parent];
            p.TotalBytes += f.TotalBytes;
            p.AllocatedBytes += f.AllocatedBytes;
            p.FileCount += f.FileCount;
            p.FolderCount += 1 + f.FolderCount;
            if (f.NewestChange > p.NewestChange) p.NewestChange = f.NewestChange;
        }
        return new DriveMap(header, _folders);
    }

    internal static int Largest(MapFile a, MapFile b)
    {
        int bySize = b.Bytes.CompareTo(a.Bytes);
        return bySize != 0 ? bySize : string.CompareOrdinal(a.Name, b.Name);
    }
}

/// <summary>Which names a map may hold. A stored name is later joined into a path, so it must be one part of a path, nothing more.</summary>
public static class MapNames
{
    public const int MaxLength = 255;

    public static bool IsValid(string name)
    {
        if (name.Length is 0 or > MaxLength || name is "." or "..") return false;
        foreach (char c in name)
            if (c is '\\' or '/' or ':' or '\0') return false;
        return true;
    }

    /// <summary>A root's name: a drive letter and a colon.</summary>
    public static bool IsDriveName(string name) => name.Length == 2 && char.IsAsciiLetterUpper(name[0]) && name[1] == ':';
}
