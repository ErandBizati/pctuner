using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace PcTuner.Core.Cleanup;

/// <summary>What is at a path. Missing means Windows said "not found"; anything it would not say is Unknown.</summary>
public enum PathState
{
    Exists,
    /// <summary>Windows answered "file not found" or "path not found" on a fixed local drive.</summary>
    Missing,
    /// <summary>Access was refused, the drive is absent or removable, or the path is not one PcTuner can judge.</summary>
    Unknown,
}

/// <summary>The size and newest change of a folder, as far as a bounded walk got.</summary>
/// <param name="Complete">The walk saw everything: it did not stop at its time limit and no folder inside refused to be read.</param>
/// <param name="Refused">Folders inside (or the folder itself) that could not be read. Any makes the walk incomplete.</param>
/// <param name="Links">Links and junctions found inside (counted, never entered). PcTuner does not remove a folder that holds one.</param>
/// <param name="StoreApps">Files that mark an installed Store or Xbox app or game (<c>AppxManifest.xml</c>, <c>MicrosoftGame.config</c>, <c>.GamingRoot</c>).</param>
/// <param name="VmFiles">A virtual machine's disks, checkpoints or configuration (<see cref="IsVmFile"/>).</param>
public sealed record FolderMeasure(long Bytes, int Files, int Folders, DateTime? NewestChangeUtc, bool Complete, int Refused, int DriverFiles = 0, int Links = 0,
    int StoreApps = 0, int VmFiles = 0)
{
    public static readonly FolderMeasure None = new(0, 0, 0, null, false, 0);

    private static readonly string[] VmExtensions = [".vhd", ".vhdx", ".avhd", ".avhdx", ".vmcx", ".vmrs", ".vmgs"];

    /// <summary>Whether a file is a virtual machine's disk, checkpoint disk, configuration, run state or guest state (Hyper-V and others).</summary>
    public static bool IsVmFile(ReadOnlySpan<char> name)
    {
        foreach (string ext in VmExtensions)
            if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Whether a file marks an installed Store or Xbox app or game: its package manifest, its game configuration, or Xbox's games-folder marker.</summary>
    public static bool IsStoreMarker(ReadOnlySpan<char> name) =>
        name.Equals("AppxManifest.xml", StringComparison.OrdinalIgnoreCase) || name.Equals("MicrosoftGame.config", StringComparison.OrdinalIgnoreCase)
        || name.Equals(".GamingRoot", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file name is part of a driver package (.sys, .inf, .cat): such folders belong to Windows' driver store.</summary>
    public static bool IsDriverFile(ReadOnlySpan<char> name) =>
        name.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".inf", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".cat", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The file-system facts the guard and the finder rely on, behind an interface so tests can describe a
/// junction, a removable drive or a refused folder without making one. Nothing here changes anything.
/// </summary>
public interface IFileFacts
{
    /// <summary>What is at the path, and its attributes when something is. Never follows a link at the path itself.</summary>
    PathState Probe(string path, out FileAttributes attributes);

    /// <summary>The kind of drive a root like <c>C:\</c> is.</summary>
    DriveType DriveType(string root);

    /// <summary>The path with every 8.3 short name widened, or null when Windows cannot say.</summary>
    string? LongPath(string path);

    /// <summary>True when a drive letter is a <c>subst</c> alias for a folder on another drive.</summary>
    bool IsSubstituted(string root);

    /// <summary>When the item itself last changed (UTC), or null.</summary>
    DateTime? LastWriteUtc(string path);

    /// <summary>A file's size in bytes, or null when it is not a file or cannot be read.</summary>
    long? FileSize(string path);

    /// <summary>The first bytes of a small file (at most <paramref name="max"/>), or null when it cannot be read or is larger. Never follows a link.</summary>
    byte[]? ReadSmall(string path, int max);

    /// <summary>
    /// Walks a folder, counting links and junctions but never entering them, until it is done, <paramref name="deadline"/> is
    /// reached or <paramref name="cancel"/> fires; then says how far it got.
    /// </summary>
    FolderMeasure Measure(string folder, DateTime deadlineUtc, CancellationToken cancel);
}

/// <summary>The real file system.</summary>
public sealed class WindowsFileFacts : IFileFacts
{
    public PathState Probe(string path, out FileAttributes attributes)
    {
        attributes = 0;
        if (path.Length < 3 || path[1] != ':' || path[2] != '\\') return PathState.Unknown;
        if (DriveType(path[..3]) != System.IO.DriveType.Fixed) return PathState.Unknown;

        uint raw = GetFileAttributesW(path);
        if (raw != uint.MaxValue)
        {
            attributes = (FileAttributes)raw;
            return PathState.Exists;
        }
        int error = Marshal.GetLastWin32Error();
        // 2 file not found, 3 path not found. 123 (bad name) and everything else are not proof of absence.
        return error is 2 or 3 ? PathState.Missing : PathState.Unknown;
    }

    public DriveType DriveType(string root)
    {
        try
        {
            return new DriveInfo(root).DriveType;
        }
        catch (ArgumentException)
        {
            return System.IO.DriveType.Unknown;
        }
    }

    public string? LongPath(string path)
    {
        var buffer = new char[1024];
        uint got = GetLongPathNameW(path, buffer, (uint)buffer.Length);
        return got > 0 && got < buffer.Length ? new string(buffer, 0, (int)got) : null;
    }

    public bool IsSubstituted(string root)
    {
        if (root.Length < 2 || root[1] != ':') return false;
        var buffer = new char[1024];
        // A subst drive maps to "\??\C:\folder"; a real volume to "\Device\HarddiskVolumeN".
        uint got = QueryDosDeviceW(root[..2], buffer, (uint)buffer.Length);
        return got > 4 && new string(buffer, 0, 4) == @"\??\";
    }

    public DateTime? LastWriteUtc(string path)
    {
        try
        {
            if (Directory.Exists(path)) return Directory.GetLastWriteTimeUtc(path);
            if (File.Exists(path)) return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return null;
    }

    public long? FileSize(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    public byte[]? ReadSmall(string path, int max)
    {
        try
        {
            if (Probe(path, out var attributes) != PathState.Exists || attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > max) return null;
            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            return buffer;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return null;
    }

    /// <summary>
    /// Walks one folder at a time (never a recursive enumeration, which stops at the first folder it may not read
    /// or, told to ignore those, silently leaves them out): a folder that refuses is counted in
    /// <see cref="FolderMeasure.Refused"/> and makes the measure incomplete.
    /// </summary>
    public FolderMeasure Measure(string folder, DateTime deadlineUtc, CancellationToken cancel)
    {
        long bytes = 0;
        int files = 0, folders = 0;
        DateTime newest = DateTime.MinValue;
        bool timedOut = false;
        int refused = 0, drivers = 0, links = 0, store = 0, vms = 0;
        DirectoryInfo root;
        try
        {
            root = new DirectoryInfo(folder);
            if (!root.Exists) return FolderMeasure.None;
            newest = root.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            return FolderMeasure.None with { Refused = 1 };
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            // Hidden and system files count. Links and junctions are counted, never entered, and add nothing to the size.
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };
        var pending = new Stack<string>();
        pending.Push(folder);
        int seen = 0;
        DateTime future = DateTime.UtcNow.AddDays(2);
        while (pending.Count > 0 && !timedOut)
        {
            string dir = pending.Pop();
            try
            {
                var entries = new FileSystemEnumerable<(string Path, long Size, DateTime Write, bool Folder, bool Driver, bool Link, bool Store, bool Vm)>(dir,
                    (ref FileSystemEntry e) => (e.IsDirectory && (e.Attributes & FileAttributes.ReparsePoint) == 0 ? e.ToFullPath() : "",
                        e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.UtcDateTime, e.IsDirectory,
                        !e.IsDirectory && FolderMeasure.IsDriverFile(e.FileName), (e.Attributes & FileAttributes.ReparsePoint) != 0,
                        !e.IsDirectory && FolderMeasure.IsStoreMarker(e.FileName), !e.IsDirectory && FolderMeasure.IsVmFile(e.FileName)), options);
                foreach (var (path, size, write, isFolder, driver, link, isStore, vm) in entries)
                {
                    if (link) links++;
                    else if (isFolder)
                    {
                        folders++;
                        pending.Push(path);
                    }
                    else
                    {
                        files++;
                        bytes += size;
                        if (driver) drivers++;
                        if (isStore) store++;
                        if (vm) vms++;
                    }
                    if (write > newest && write < future) newest = write;
                    if ((++seen & 255) == 0 && (DateTime.UtcNow >= deadlineUtc || cancel.IsCancellationRequested))
                    {
                        timedOut = true;
                        break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                refused++;
            }
            if (!timedOut && (DateTime.UtcNow >= deadlineUtc || cancel.IsCancellationRequested) && pending.Count > 0) timedOut = true;
        }
        return new FolderMeasure(bytes, files, folders, newest == DateTime.MinValue ? null : newest, !timedOut && refused == 0, refused, drivers, links, store, vms);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFileAttributesW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string device, [Out] char[] target, uint size);
}

/// <summary>
/// A made-up file system for tests: every path that exists is listed with its attributes, size and last
/// change. Folders are implied by the files under them unless listed. Paths are compared without case.
/// </summary>
public sealed class PretendFileFacts : IFileFacts
{
    public sealed record Item(FileAttributes Attributes, long Size, DateTime WriteUtc);

    private readonly Dictionary<string, Item> _items = new(StringComparer.OrdinalIgnoreCase);

    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<char, DriveType> Drives { get; } = new() { ['C'] = System.IO.DriveType.Fixed, ['D'] = System.IO.DriveType.Fixed };
    public Dictionary<string, string> ShortNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<char> Substituted { get; } = [];
    public DateTime DefaultWriteUtc { get; set; } = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    /// <summary>When set, a walk stops at this many entries and reports itself incomplete.</summary>
    public int? MeasureLimit { get; set; }

    public PretendFileFacts File(string path, long size = 100, DateTime? writeUtc = null)
    {
        _items[path.TrimEnd('\\')] = new Item(FileAttributes.Archive, size, writeUtc ?? DefaultWriteUtc);
        return this;
    }

    public PretendFileFacts Folder(string path, DateTime? writeUtc = null, bool link = false)
    {
        _items[path.TrimEnd('\\')] = new Item(FileAttributes.Directory | (link ? FileAttributes.ReparsePoint : 0), 0, writeUtc ?? DefaultWriteUtc);
        return this;
    }

    public void Remove(string path)
    {
        string p = path.TrimEnd('\\');
        foreach (string key in _items.Keys.Where(k => k.Equals(p, StringComparison.OrdinalIgnoreCase) || k.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)).ToList())
            _items.Remove(key);
    }

    public bool Has(string path) => Probe(path, out _) == PathState.Exists;

    public PathState Probe(string path, out FileAttributes attributes)
    {
        attributes = 0;
        string p = path.Length > 3 ? path.TrimEnd('\\') : path;
        if (p.Length < 3 || p[1] != ':' || DriveType(p[..3]) != System.IO.DriveType.Fixed) return PathState.Unknown;
        if (Refused.Any(r => p.Equals(r, StringComparison.OrdinalIgnoreCase) || p.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)))
            return PathState.Unknown;
        if (p.Length == 3)
        {
            attributes = FileAttributes.Directory;
            return PathState.Exists;
        }
        if (_items.TryGetValue(p, out var item))
        {
            attributes = item.Attributes;
            return PathState.Exists;
        }
        if (_items.Keys.Any(k => k.StartsWith(p + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            attributes = FileAttributes.Directory;
            return PathState.Exists;
        }
        return PathState.Missing;
    }

    public DriveType DriveType(string root) =>
        root.Length > 0 && Drives.TryGetValue(char.ToUpperInvariant(root[0]), out var type) ? type : System.IO.DriveType.NoRootDirectory;

    public string? LongPath(string path) => ShortNames.TryGetValue(path, out var wide) ? wide : Has(path) ? path : null;

    public bool IsSubstituted(string root) => root.Length > 0 && Substituted.Contains(char.ToUpperInvariant(root[0]));

    public DateTime? LastWriteUtc(string path) =>
        _items.TryGetValue(path.TrimEnd('\\'), out var item) ? item.WriteUtc : Has(path) ? DefaultWriteUtc : null;

    /// <summary>Small files' contents, for <see cref="ReadSmall"/>. The path must also be listed with <see cref="File"/>.</summary>
    public Dictionary<string, byte[]> Contents { get; } = new(StringComparer.OrdinalIgnoreCase);

    public long? FileSize(string path) =>
        _items.TryGetValue(path.TrimEnd('\\'), out var item) && !item.Attributes.HasFlag(FileAttributes.Directory) && Probe(path, out _) == PathState.Exists ? item.Size : null;

    public byte[]? ReadSmall(string path, int max) =>
        Probe(path, out var a) == PathState.Exists && !a.HasFlag(FileAttributes.Directory) && Contents.TryGetValue(path.TrimEnd('\\'), out var bytes) && bytes.Length <= max ? bytes : null;

    /// <summary>Called as each walk starts, so a test can change the pretend PC while a folder is being walked.</summary>
    public Action<string>? Measuring { get; set; }

    public FolderMeasure Measure(string folder, DateTime deadlineUtc, CancellationToken cancel)
    {
        Measuring?.Invoke(folder);
        string p = folder.TrimEnd('\\') + "\\";
        long bytes = 0;
        int files = 0, folders = 0, seen = 0, drivers = 0, linkCount = 0, store = 0, vms = 0;
        DateTime? newest = LastWriteUtc(folder);
        bool complete = true;
        // A link below the folder is counted and not entered: anything under one is skipped.
        var links = _items.Where(kv => kv.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase) && kv.Value.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(kv => kv.Key + "\\").ToList();
        // A refused folder inside (or the folder itself) is counted once and its contents are not seen, as on Windows.
        var refused = Refused.Where(r => r.Equals(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || r.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.TrimEnd('\\') + "\\").ToList();
        if (refused.Any(r => r.Equals(p, StringComparison.OrdinalIgnoreCase)))
            return FolderMeasure.None with { Refused = 1 };
        foreach (var (key, item) in _items.Where(kv => kv.Key.StartsWith(p, StringComparison.OrdinalIgnoreCase)).OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (links.Any(l => key.StartsWith(l, StringComparison.OrdinalIgnoreCase))) continue;
            if (refused.Any(r => key.StartsWith(r, StringComparison.OrdinalIgnoreCase))) continue;
            if (cancel.IsCancellationRequested || (MeasureLimit is { } limit && seen >= limit))
            {
                complete = false;
                break;
            }
            seen++;
            if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                linkCount++;
                continue;
            }
            if (item.Attributes.HasFlag(FileAttributes.Directory)) folders++;
            else
            {
                files++;
                bytes += item.Size;
                string name = Path.GetFileName(key);
                if (FolderMeasure.IsDriverFile(name)) drivers++;
                if (FolderMeasure.IsStoreMarker(name)) store++;
                if (FolderMeasure.IsVmFile(name)) vms++;
            }
            if (newest is null || item.WriteUtc > newest) newest = item.WriteUtc;
        }
        return new FolderMeasure(bytes, files, folders, newest, complete && refused.Count == 0, refused.Count, drivers, linkCount, store, vms);
    }
}
