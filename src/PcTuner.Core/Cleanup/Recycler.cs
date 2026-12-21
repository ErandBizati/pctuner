using System.Runtime.InteropServices;

namespace PcTuner.Core.Cleanup;

public enum RemovalOutcome
{
    /// <summary>In the Recycle Bin; nothing is left at the path.</summary>
    Recycled,
    /// <summary>
    /// Gone, but the Recycle Bin of its drive did not grow: Windows asked whether to delete it permanently
    /// (too large for the bin, or a bin of size 0) and the user said yes. It cannot be restored.
    /// </summary>
    DeletedPermanently,
    /// <summary>The guard or a check refused; nothing was touched.</summary>
    Refused,
    /// <summary>Windows moved some of a folder but not all of it (usually a file in use).</summary>
    PartlyMoved,
    /// <summary>Windows asked whether to delete it permanently and the answer was no, or the operation was cancelled.</summary>
    Declined,
    /// <summary>Windows did not move it.</summary>
    Failed,
}

public sealed record RemovalResult(RemovalOutcome Outcome, string Message)
{
    public bool Gone => Outcome is RemovalOutcome.Recycled or RemovalOutcome.DeletedPermanently;
}

/// <summary>How full a drive's Recycle Bin is: items and bytes, as SHQueryRecycleBinW says.</summary>
public readonly record struct BinSize(long Items, long Bytes);

/// <summary>
/// Moves one file or folder to the Recycle Bin. Never deletes permanently on its own: if the item cannot go
/// to the bin, Windows itself asks first. Behind an interface so the engine is tested without touching files.
/// </summary>
public interface IRemover
{
    /// <summary>Checks <paramref name="path"/> with <see cref="PathGuard"/> once more and, if allowed, moves it to the Recycle Bin.</summary>
    RemovalResult Recycle(string path, GuardContext guard);
}

/// <summary>
/// The real Recycle Bin, through SHFileOperationW with FOF_ALLOWUNDO | FOF_NOCONFIRMATION |
/// FOF_WANTNUKEWARNING | FOF_NOERRORUI | FOF_SILENT. A drive without a Recycle Bin is refused before Windows
/// is asked; an item too large for the bin (or a bin set to size 0) makes Windows ask the user whether to
/// delete it permanently. The bin's item count and size are read before and after: when the item is gone
/// but the bin did not grow, the result says it was removed permanently, because the user agreed to that
/// question, never that it is in the Recycle Bin.
///
/// The call runs on a thread of its own (single-threaded apartment), because the shell may show that
/// question, owned by <see cref="OwnerWindow"/> so it comes up in front of the dashboard. The thread is
/// joined without a time limit: the shell may still act after any time limit, so reporting early could say
/// "not removed" about something Windows then removes. <see cref="CleanupEngine"/> does not hold its lock
/// across this call, so the rest of the engine answers at once while Windows waits for the user.
/// </summary>
public sealed class Recycler(IntPtr ownerWindow = default) : IRemover
{
    private const uint FoDelete = 3;
    private const ushort Flags = 0x0004 /* FOF_SILENT */ | 0x0010 /* FOF_NOCONFIRMATION */ | 0x0040 /* FOF_ALLOWUNDO */
                                 | 0x0400 /* FOF_NOERRORUI */ | 0x4000 /* FOF_WANTNUKEWARNING */;

    /// <summary>The dashboard's window, which owns any question Windows asks; zero for none.</summary>
    public IntPtr OwnerWindow { get; set; } = ownerWindow;

    public RemovalResult Recycle(string path, GuardContext guard)
    {
        var verdict = PathGuard.Check(path, guard);
        if (!verdict.Allowed) return new(RemovalOutcome.Refused, verdict.Reason);
        string full = verdict.Path;

        if (IntPtr.Size != 8) return new(RemovalOutcome.Refused, "This build only uses the Recycle Bin from a 64-bit process.");
        if (BinOf(full[..3]) is not { } before)
            return new(RemovalOutcome.Refused, $"{full[..2]} has no Recycle Bin, so removing it would be permanent. PcTuner leaves it.");

        bool folder = Directory.Exists(full);
        int code = -1;
        bool aborted = false;
        Exception? failure = null;
        IntPtr owner = OwnerWindow;
        var thread = new Thread(() =>
        {
            try
            {
                (code, aborted) = Move(full, owner);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failure = e;
            }
        }) { IsBackground = true, Name = "PcTuner recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        bool stillThere = File.Exists(full) || Directory.Exists(full);
        return Judge(full, folder, stillThere, failure, aborted, code, before, BinOf(full[..3]));
    }

    /// <summary>What happened, from the facts after the call. Separate so it is tested without moving anything.</summary>
    public static RemovalResult Judge(string full, bool folder, bool stillThere, Exception? failure, bool aborted, int code, BinSize before, BinSize? after)
    {
        if (failure is not null)
            return new(RemovalOutcome.Failed, $"Windows could not be asked to move {full} ({failure.GetType().Name}). {(stillThere ? "It is still there." : "")}".Trim());
        if (!stillThere)
        {
            // Grew in items or in bytes (a file of 0 bytes adds an item). Unknown after: say what is certain.
            if (after is { } a && a.Items <= before.Items && a.Bytes <= before.Bytes)
                return new(RemovalOutcome.DeletedPermanently,
                    $"{full} was removed permanently (you agreed to Windows' question): it did not go to the Recycle Bin, so it cannot be restored from there.");
            if (after is null)
                return new(RemovalOutcome.Recycled, $"{full} is gone. It should be in the Recycle Bin, but the Recycle Bin could not be read afterwards to confirm it.");
            return new(RemovalOutcome.Recycled, $"{full} is in the Recycle Bin. Open the Recycle Bin to restore it.");
        }
        if (aborted) return new(RemovalOutcome.Declined, $"{full} was not removed: the operation was cancelled, or Windows asked whether to delete it permanently and was told no.");
        if (code != 0) return new(RemovalOutcome.Failed, $"Windows did not move {full} (code 0x{code:X}). It may be in use or need administrator rights. Nothing else was changed.");
        return folder
            ? new(RemovalOutcome.PartlyMoved, $"Part of {full} went to the Recycle Bin, but the folder is still there: some of it is probably in use or protected. What moved can be restored from the Recycle Bin.")
            : new(RemovalOutcome.Failed, $"Windows reported success, but {full} is still there.");
    }

    /// <summary>Whether the drive with this root has a Recycle Bin Windows will use.</summary>
    public static bool HasRecycleBin(string root) => BinOf(root) is not null;

    /// <summary>The Recycle Bin of the drive with this root (<c>C:\</c>), or null when it has none.</summary>
    public static BinSize? BinOf(string root)
    {
        var info = new ShQueryRbInfo { Size = (uint)Marshal.SizeOf<ShQueryRbInfo>() };
        return SHQueryRecycleBinW(root, ref info) == 0 ? new BinSize(info.Items, info.Bytes) : null;
    }

    private static (int Code, bool Aborted) Move(string full, IntPtr owner)
    {
        // pFrom is a list of names, each ending in a null, the list ending in a second null.
        IntPtr from = Marshal.StringToHGlobalUni(full + "\0");
        try
        {
            var op = new ShFileOpStruct { Window = owner, Function = FoDelete, From = from, To = IntPtr.Zero, Flags = Flags };
            int code = SHFileOperationW(ref op);
            return (code, op.AnyOperationsAborted);
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    // SHFILEOPSTRUCTW as laid out for 64-bit (natural alignment; the 1-byte packing applies to 32-bit only).
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr Window;
        public uint Function;
        public IntPtr From;
        public IntPtr To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public IntPtr ProgressTitle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public uint Size;
        public long Bytes;
        public long Items;
    }

    // https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shfileoperationw
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct operation);

    // https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shqueryrecyclebinw
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string root, ref ShQueryRbInfo info);
}

/// <summary>Removes from a <see cref="PretendFileFacts"/>, after the same guard check. Records every call.</summary>
public sealed class PretendRemover(PretendFileFacts files) : IRemover
{
    public List<string> Recycled { get; } = [];
    public List<string> Asked { get; } = [];
    /// <summary>When set, the next call reports this outcome without removing anything.</summary>
    public RemovalOutcome? Fail { get; set; }

    public RemovalResult Recycle(string path, GuardContext guard)
    {
        Asked.Add(path);
        var verdict = PathGuard.Check(path, guard);
        if (!verdict.Allowed) return new(RemovalOutcome.Refused, verdict.Reason);
        if (Fail is { } fail) return new(fail, $"pretend {fail}");
        files.Remove(verdict.Path);
        Recycled.Add(verdict.Path);
        return new(RemovalOutcome.Recycled, $"{verdict.Path} is in the Recycle Bin.");
    }
}
