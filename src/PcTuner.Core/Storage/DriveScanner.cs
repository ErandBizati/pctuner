using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcTuner.Core.Storage;

/// <summary>One entry of a folder listing.</summary>
/// <param name="ReparseTag">The reparse tag when <paramref name="Attributes"/> marks a reparse point; 0 otherwise.</param>
/// <param name="LastWrite">Last change as a Windows file time (UTC).</param>
public readonly record struct DirEntry(string Name, FileAttributes Attributes, uint ReparseTag, long Bytes, long AllocatedBytes, long LastWrite)
{
    /// <summary>The bit Windows sets on tags that stand for another name (junctions, symbolic links, mount points).</summary>
    public const uint NameSurrogate = 0x20000000;

    public bool IsFolder => Attributes.HasFlag(FileAttributes.Directory);

    /// <summary>
    /// A link to somewhere else: a reparse point whose tag is a name surrogate (a junction, a symbolic link,
    /// a mount point), or one whose tag is unknown. Other reparse points are the file or folder itself
    /// stored differently (OneDrive's cloud files, deduplicated files) and are counted and entered.
    /// </summary>
    public bool IsLink => Attributes.HasFlag(FileAttributes.ReparsePoint) && (ReparseTag == 0 || (ReparseTag & NameSurrogate) != 0);
}

public enum ListOutcome
{
    Listed,
    /// <summary>The folder could not be opened for listing.</summary>
    Refused,
    /// <summary>Some entries were read, then listing failed.</summary>
    Incomplete,
}

/// <summary>Lists one folder. The real one asks Windows; tests use a pretend tree.</summary>
public interface IDirectoryLister
{
    /// <summary>
    /// Adds the entries of the folder at <paramref name="path"/> (a full path such as <c>C:\Users</c>, the
    /// root as <c>C:\</c>) to <paramref name="into"/>, without <c>.</c> and <c>..</c>. Checks the token
    /// between reads and throws <see cref="OperationCanceledException"/> when it is cancelled.
    /// </summary>
    ListOutcome List(string path, List<DirEntry> into, CancellationToken token);
}

/// <summary>How far a scan has got.</summary>
public readonly record struct ScanProgress(long Folders, long Files, long Bytes);

/// <summary>
/// Walks a drive, or any folder, one folder at a time on the calling thread and builds a <see cref="DriveMap"/>.
/// Links (junctions, symbolic links, mount points) are recorded with size 0 and never entered; folders
/// Windows refuses are recorded and counted. On the development PC one thread was faster than four.
/// </summary>
public sealed class DriveScanner
{
    private readonly IDirectoryLister _lister;
    private readonly int _filesPerFolder;

    public DriveScanner(IDirectoryLister lister, int filesPerFolder = DriveMapBuilder.DefaultFilesPerFolder)
    {
        _lister = lister;
        _filesPerFolder = filesPerFolder;
    }

    /// <summary>The longest time between two progress reports while scanning (one more comes at the end).</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Scans everything under <paramref name="rootPath"/> (<c>C:\</c>, or a folder in tests). The root is
    /// named <paramref name="rootName"/> in the map. Throws <see cref="OperationCanceledException"/> when
    /// cancelled; nothing else is thrown for a folder that cannot be read.
    /// </summary>
    public DriveMap Scan(string rootPath, string rootName, DriveHeader header, Action<ScanProgress>? progress = null, CancellationToken token = default)
    {
        var builder = new DriveMapBuilder(rootName, 0, _filesPerFolder);
        var entries = new List<DirEntry>();
        var files = new List<MapFile>();
        var unnamed = new List<MapFile>();
        var pending = new Stack<(int Index, string Path)>();
        pending.Push((0, rootPath));

        long folders = 0, fileCount = 0, bytes = 0;
        long interval = (long)(ProgressInterval.TotalSeconds * Stopwatch.Frequency);
        long nextReport = Stopwatch.GetTimestamp() + interval;

        while (pending.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (index, path) = pending.Pop();
            folders++;

            entries.Clear();
            var outcome = _lister.List(path, entries, token);
            if (outcome == ListOutcome.Refused)
            {
                builder.Flag(index, FolderFlags.Refused);
                continue;
            }
            if (outcome == ListOutcome.Incomplete) builder.Flag(index, FolderFlags.Incomplete);

            files.Clear();
            unnamed.Clear();
            foreach (var e in entries)
            {
                if (!MapNames.IsValid(e.Name))
                {
                    // A name that cannot be stored safely as one part of a path: a file is counted in the
                    // folder's remainder only, a folder is not entered.
                    builder.Flag(index, FolderFlags.Incomplete);
                    if (!e.IsFolder && !e.IsLink) unnamed.Add(new MapFile("", e.Bytes, e.AllocatedBytes, e.LastWrite, false));
                    continue;
                }
                if (e.IsFolder)
                {
                    if (e.IsLink)
                    {
                        builder.AddFolder(index, e.Name, e.LastWrite, FolderFlags.Link);
                        continue;
                    }
                    int child = builder.AddFolder(index, e.Name, e.LastWrite);
                    pending.Push((child, Join(path, e.Name)));
                    continue;
                }
                bool link = e.IsLink;
                files.Add(new MapFile(e.Name, link ? 0 : e.Bytes, link ? 0 : e.AllocatedBytes, e.LastWrite, link));
            }
            builder.SetFiles(index, files, unnamed);
            fileCount += files.Count + unnamed.Count;
            foreach (var f in files) bytes += f.Bytes;
            foreach (var f in unnamed) bytes += f.Bytes;

            if (progress is not null && Stopwatch.GetTimestamp() >= nextReport)
            {
                progress(new ScanProgress(folders, fileCount, bytes));
                nextReport = Stopwatch.GetTimestamp() + interval;
            }
        }
        progress?.Invoke(new ScanProgress(folders, fileCount, bytes));
        return builder.Build(header);
    }

    /// <summary>
    /// Scans a whole fixed drive with Windows' own listing, filling in the drive's label, serial number,
    /// size and free space, and when and how long the scan took.
    /// </summary>
    public static DriveMap ScanDrive(char letter, Action<ScanProgress>? progress = null, CancellationToken token = default, int filesPerFolder = DriveMapBuilder.DefaultFilesPerFolder)
    {
        letter = char.ToUpperInvariant(letter);
        string root = $"{letter}:\\";
        var (label, serial, fileSystem) = StorageNative.Volume(letter);
        long total = 0, free = 0;
        try
        {
            var drive = new DriveInfo(root);
            total = drive.TotalSize;
            free = drive.TotalFreeSpace;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }

        var started = DateTimeOffset.Now;
        var clock = Stopwatch.StartNew();
        using var lister = new WindowsDirectoryLister();
        var map = new DriveScanner(lister, filesPerFolder).Scan(root, $"{letter}:", new DriveHeader(letter, serial, label, fileSystem, total, free, started, TimeSpan.Zero), progress, token);
        var header = map.Header with { ScanDuration = clock.Elapsed };
        return new DriveMap(header, map.Folders, map.DroppedFiles);
    }

    internal static string Join(string folder, string name) => folder.EndsWith('\\') ? folder + name : folder + "\\" + name;
}

/// <summary>
/// Lists a folder through a handle opened on the folder itself (never following a link to it) and
/// <c>GetFileInformationByHandleEx(FileFullDirectoryInfo)</c>, 64 KB of entries per call.
/// </summary>
public sealed unsafe class WindowsDirectoryLister : IDirectoryLister, IDisposable
{
    private const int BufferSize = 64 * 1024;
    private byte* _buffer = (byte*)NativeMemory.AlignedAlloc(BufferSize, 8);

    public ListOutcome List(string path, List<DirEntry> into, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        string open = path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
        if (!open.EndsWith('\\')) open += "\\";
        using var handle = StorageNative.CreateFileW(open, StorageNative.FileListDirectory | StorageNative.Synchronize, StorageNative.ShareAll,
            IntPtr.Zero, StorageNative.OpenExisting, StorageNative.BackupSemantics | StorageNative.OpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid) return ListOutcome.Refused;

        int before = into.Count;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (!StorageNative.GetFileInformationByHandleEx(handle, StorageNative.FileFullDirectoryInfo, _buffer, BufferSize))
            {
                int error = Marshal.GetLastPInvokeError();
                if (error == StorageNative.ErrorNoMoreFiles) return ListOutcome.Listed;
                return into.Count > before ? ListOutcome.Incomplete : ListOutcome.Refused;
            }
            Parse(new ReadOnlySpan<byte>(_buffer, BufferSize), into);
        }
    }

    /// <summary>Reads the FILE_FULL_DIR_INFO entries in one buffer. Stops at anything that does not fit.</summary>
    internal static void Parse(ReadOnlySpan<byte> buffer, List<DirEntry> into)
    {
        int at = 0;
        while (at >= 0 && at + StorageNative.DirName <= buffer.Length)
        {
            var e = buffer[at..];
            int next = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[StorageNative.DirNext..]);
            int nameBytes = (int)BinaryPrimitives.ReadUInt32LittleEndian(e[StorageNative.DirNameLength..]);
            if (nameBytes < 0 || StorageNative.DirName + nameBytes > e.Length || (next != 0 && next < StorageNative.DirName)) return;

            string name = new(MemoryMarshal.Cast<byte, char>(e.Slice(StorageNative.DirName, nameBytes & ~1)));
            if (name is not ("." or ".."))
            {
                var attributes = (FileAttributes)BinaryPrimitives.ReadUInt32LittleEndian(e[StorageNative.DirAttributes..]);
                uint tag = attributes.HasFlag(FileAttributes.ReparsePoint) ? BinaryPrimitives.ReadUInt32LittleEndian(e[StorageNative.DirEaSize..]) : 0;
                into.Add(new DirEntry(name, attributes, tag,
                    Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(e[StorageNative.DirEndOfFile..])),
                    Math.Max(0, BinaryPrimitives.ReadInt64LittleEndian(e[StorageNative.DirAllocation..])),
                    BinaryPrimitives.ReadInt64LittleEndian(e[StorageNative.DirLastWrite..])));
            }
            if (next == 0) return;
            at += next;
        }
    }

    public void Dispose()
    {
        if (_buffer is null) return;
        NativeMemory.AlignedFree(_buffer);
        _buffer = null;
    }
}
