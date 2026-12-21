using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcTuner.Core.Storage;

/// <summary>Where a volume's change journal stands (USN_JOURNAL_DATA_V0: id 0, FirstUsn 8, NextUsn 16).</summary>
public readonly record struct JournalState(ulong Id, long FirstUsn, long NextUsn);

/// <summary>A volume's change journal as the reader sees it. The real one asks Windows; tests pretend.</summary>
public interface IJournalSource
{
    /// <summary>Asks where the journal stands. False, with the Windows error code, when it cannot be asked.</summary>
    bool Query(out JournalState state, out int error);

    /// <summary>
    /// Reads records from <paramref name="start"/> into <paramref name="buffer"/> (the next USN in the first
    /// 8 bytes, then records), returning at once if there are none. False with the Windows error code.
    /// </summary>
    bool Read(long start, ulong journalId, Span<byte> buffer, out int got, out int error);
}

/// <summary>
/// "What is being written right now" for one drive, read from its NTFS change journal without
/// administrator rights. Starts from the newest record when opened, so only changes made after that are
/// seen. Each <see cref="Poll"/> reads what is new (at most <see cref="MaxBytesPerPoll"/>), gathers it by
/// file, looks up to a fixed number of new files up by id, and returns the last few minutes of changes.
///
/// What it cannot do: say which program made a change (Windows tells only an administrator's trace that),
/// give byte counts (the journal has none; the file's size is shown), or name a file that was gone before
/// it was looked up (the unprivileged read returns records without names; the folder it was in is shown
/// when that can still be found).
///
/// When the journal has moved past where reading stopped (it wraps around when full), or was deleted and
/// made again with a new id, reading starts again from the newest record and <see cref="Restarts"/> says
/// how often that happened. When reading keeps failing although the journal can be asked where it stands,
/// <see cref="Problem"/> says so after <see cref="FailedReadsBeforeProblem"/> polls in a row, until a read works.
/// Nothing here throws.
/// </summary>
public sealed class ChangeJournal : IDisposable
{
    public const int MaxBytesPerPoll = 512 * 1024;
    /// <summary>Reads that fail this many polls in a row, while the journal can still be asked where it stands, are a problem said in words.</summary>
    public const int FailedReadsBeforeProblem = 3;
    private const int ReadBuffer = 64 * 1024;

    private readonly IJournalSource? _source;
    private readonly IDisposable? _owned;
    private readonly byte[] _buffer = [];
    private readonly List<UsnRecord> _records = [];
    private ulong _id;
    private long _next;
    private int _failedReads;

    /// <summary>For tests and for <see cref="Open"/>.</summary>
    public ChangeJournal(char drive, IJournalSource source, IFileResolver resolver, int resolvePerPoll = 200, TimeSpan? keep = null, int maxTracked = 4000, int maxCached = 20000)
    {
        Drive = char.ToUpperInvariant(drive);
        Tracker = new ChangeTracker(resolver, resolvePerPoll, keep, maxTracked, maxCached);
        _source = source;
        _owned = source as IDisposable;
        _buffer = new byte[ReadBuffer];
        if (!source.Query(out var state, out int error))
        {
            Problem = QueryProblem(error);
            _source = null;
            return;
        }
        _id = state.Id;
        _next = state.NextUsn;
    }

    private ChangeJournal(char drive, string problem)
    {
        Drive = drive;
        Problem = problem;
        Tracker = new ChangeTracker(new NoResolver());
    }

    public char Drive { get; }

    /// <summary>Why changes cannot be read from this drive, in words; null when they can.</summary>
    public string? Problem { get; private set; }

    /// <summary>How many times reading had to start again from the newest record (some changes were missed).</summary>
    public int Restarts { get; private set; }

    /// <summary>Records read by the last poll.</summary>
    public int LastRecords { get; private set; }

    public ChangeTracker Tracker { get; }

    /// <summary>
    /// Opens a drive's journal through a handle on its root folder (the only way Windows allows without
    /// administrator rights). A drive that is not a fixed NTFS drive, or has no journal, gives a journal
    /// whose <see cref="Problem"/> says so and whose polls return nothing.
    /// </summary>
    public static ChangeJournal Open(char drive, int resolvePerPoll = 200, TimeSpan? keep = null)
    {
        try
        {
            if (!char.IsAsciiLetter(drive)) return new ChangeJournal('?', "not a drive letter");
            drive = char.ToUpperInvariant(drive);
            if (!StorageNative.IsFixedDrive(drive)) return new ChangeJournal(drive, "live writes are read from fixed local drives only");
            var (_, _, fileSystem) = StorageNative.Volume(drive);
            if (fileSystem.Length == 0) return new ChangeJournal(drive, "the drive could not be read");
            if (!string.Equals(fileSystem, "NTFS", StringComparison.OrdinalIgnoreCase))
                return new ChangeJournal(drive, $"this drive uses {fileSystem}; live writes can be read from NTFS drives only");

            var volume = WindowsJournal.Open(drive, out int error);
            if (volume is null) return new ChangeJournal(drive, $"the drive's root folder could not be opened (error {error})");
            return new ChangeJournal(drive, volume, volume, resolvePerPoll, keep);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return new ChangeJournal(char.IsAsciiLetter(drive) ? char.ToUpperInvariant(drive) : '?', $"the change journal could not be opened ({e.GetType().Name})");
        }
    }

    /// <summary>
    /// Reads what is new and returns the changes of the last few minutes, newest first. Empty when the
    /// drive cannot be read (see <see cref="Problem"/>).
    /// </summary>
    public IReadOnlyList<FileChange> Poll(DateTimeOffset now)
    {
        LastRecords = 0;
        if (_source is null) return [];
        try
        {
            for (int read = 0; read < MaxBytesPerPoll; )
            {
                if (!_source.Read(_next, _id, _buffer, out int got, out int error))
                {
                    StartAgain(error);
                    break;
                }
                // A read that works: whatever was wrong is over.
                _failedReads = 0;
                Problem = null;
                read += Math.Max(got, 8);
                _records.Clear();
                if (!UsnRecords.ParseReadOutput(_buffer.AsSpan(0, Math.Clamp(got, 0, _buffer.Length)), _records, out long next)) break;
                LastRecords += _records.Count;
                Tracker.Add(_records);
                if (next <= _next || _records.Count == 0)
                {
                    if (next > _next) _next = next;
                    break;
                }
                _next = next;
            }
            Tracker.Resolve();
            return Tracker.Current(now);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Problem = $"the change journal could not be read ({e.GetType().Name})";
            return [];
        }
    }

    private void StartAgain(int readError)
    {
        if (!_source!.Query(out var state, out int error))
        {
            // Said as it is; a journal that comes back after this starts counting failed reads afresh.
            _failedReads = 0;
            Problem = QueryProblem(error);
            return;
        }
        _failedReads++;
        // Wrapped (the record to continue from was overwritten), a new journal, or a read Windows refused:
        // carry on from the newest record. What happened in between is missed, and counted.
        if (state.Id != _id) Tracker.Clear();
        _id = state.Id;
        _next = state.NextUsn;
        Restarts++;
        // Once is a wrap or a new journal. Every poll in a row is reading that does not work: said, not hidden
        // behind a journal that answers where it stands.
        if (_failedReads >= FailedReadsBeforeProblem)
            Problem = $"the change journal could not be read (error {readError}, {_failedReads} polls in a row)";
        else Problem = null;
    }

    internal static string QueryProblem(int error) => error switch
    {
        StorageNative.ErrorJournalNotActive or StorageNative.ErrorJournalDeleteInProgress => "no change journal on this drive",
        StorageNative.ErrorInvalidFunction or StorageNative.ErrorNotSupported => "this drive does not keep a change journal",
        StorageNative.ErrorAccessDenied => "Windows refused to read this drive's change journal",
        _ => $"the change journal could not be read (error {error})",
    };

    public void Dispose() => _owned?.Dispose();

    private sealed class NoResolver : IFileResolver
    {
        public ResolvedFile? Resolve(FileRef id) => null;
    }
}

/// <summary>The real journal and id lookups of one NTFS volume, through a handle on its root folder.</summary>
internal sealed unsafe class WindowsJournal : IJournalSource, IFileResolver, IDisposable
{
    private readonly SafeFileHandle _root;

    private WindowsJournal(SafeFileHandle root) => _root = root;

    public static WindowsJournal? Open(char drive, out int error)
    {
        var root = StorageNative.CreateFileW($"{drive}:\\", StorageNative.FileTraverse | StorageNative.FileReadAttributes | StorageNative.Synchronize,
            StorageNative.ShareAll, IntPtr.Zero, StorageNative.OpenExisting, StorageNative.BackupSemantics, IntPtr.Zero);
        error = root.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        if (!root.IsInvalid) return new WindowsJournal(root);
        root.Dispose();
        return null;
    }

    public bool Query(out JournalState state, out int error)
    {
        byte* data = stackalloc byte[80]; // USN_JOURNAL_DATA_V2 is the largest form: 80 bytes
        state = default;
        if (!StorageNative.DeviceIoControl(_root, StorageNative.FsctlQueryUsnJournal, null, 0, data, 80, out uint got, IntPtr.Zero) || got < 24)
        {
            error = Marshal.GetLastPInvokeError();
            if (error == 0) error = StorageNative.ErrorInvalidFunction;
            return false;
        }
        error = 0;
        state = new JournalState(*(ulong*)data, *(long*)(data + 8), *(long*)(data + 16));
        return true;
    }

    public bool Read(long start, ulong journalId, Span<byte> buffer, out int got, out int error)
    {
        // READ_USN_JOURNAL_DATA_V1 (48 bytes): StartUsn 0, ReasonMask 8, ReturnOnlyOnClose 12, Timeout 16,
        // BytesToWaitFor 24, UsnJournalID 32, MinMajorVersion 40, MaxMajorVersion 42. BytesToWaitFor 0
        // returns at once.
        byte* input = stackalloc byte[48];
        new Span<byte>(input, 48).Clear();
        *(long*)input = start;
        *(uint*)(input + 8) = 0xFFFFFFFF;
        *(ulong*)(input + 32) = journalId;
        *(ushort*)(input + 40) = 2;
        *(ushort*)(input + 42) = 3;
        fixed (byte* output = buffer)
        {
            if (!StorageNative.DeviceIoControl(_root, StorageNative.FsctlReadUnprivilegedUsnJournal, input, 48, output, (uint)buffer.Length, out uint returned, IntPtr.Zero))
            {
                got = 0;
                error = Marshal.GetLastPInvokeError();
                return false;
            }
            got = (int)returned;
            error = 0;
            return true;
        }
    }

    public ResolvedFile? Resolve(FileRef id)
    {
        // FILE_ID_DESCRIPTOR (WinBase.h): dwSize 0, Type 4 (0 = 64-bit FileId, 2 = 128-bit ExtendedFileId), id at 8. 24 bytes.
        byte* descriptor = stackalloc byte[24];
        new Span<byte>(descriptor, 24).Clear();
        *(int*)descriptor = 24;
        *(int*)(descriptor + 4) = id.High == 0 ? 0 : 2;
        *(ulong*)(descriptor + 8) = id.Low;
        *(ulong*)(descriptor + 16) = id.High;
        using var file = StorageNative.OpenFileById(_root, descriptor, StorageNative.FileReadAttributes, StorageNative.ShareAll, IntPtr.Zero,
            StorageNative.BackupSemantics | StorageNative.OpenReparsePoint);
        if (file.IsInvalid)
        {
            // Access denied means the file is there and belongs to someone else; anything else (87 for an
            // id that no longer exists, seen for every deleted file) means it is gone.
            return Marshal.GetLastPInvokeError() == StorageNative.ErrorAccessDenied ? ResolvedFile.NotAllowed : null;
        }
        if (StorageNative.FinalPath(file) is not { } path) return ResolvedFile.NotAllowed;

        byte* standard = stackalloc byte[StorageNative.StandardSize];
        if (!StorageNative.GetFileInformationByHandleEx(file, StorageNative.FileStandardInfo, standard, StorageNative.StandardSize))
            return new ResolvedFile(path, 0, false);
        return new ResolvedFile(path, BinaryPrimitives.ReadInt64LittleEndian(new ReadOnlySpan<byte>(standard + 8, 8)), standard[21] != 0);
    }

    public void Dispose() => _root.Dispose();
}
