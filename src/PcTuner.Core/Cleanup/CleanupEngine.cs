namespace PcTuner.Core.Cleanup;

public enum CleanupOutcome
{
    /// <summary>Preview: allowed, and this is what the second press would do.</summary>
    WouldRemove,
    Removed,
    PartlyRemoved,
    WouldPutBack,
    PutBack,
    /// <summary>Only a person (usually an administrator) can do this; the steps are in the message.</summary>
    ManualOnly,
    /// <summary>The second press came without a preview of this item since the last removal.</summary>
    NotPreviewed,
    /// <summary>The item is not what the preview showed any more (gone, changed, its target came back, a program now names it).</summary>
    ChangedSincePreview,
    /// <summary>The guard refused: a protected folder, a link, not a local drive, in use...</summary>
    Refused,
    JournalUnavailable,
    Failed,
    UnknownEntry,
    NothingToPutBack,
    /// <summary>Put back refused: a value of that name is there again.</summary>
    AlreadyThere,
    /// <summary>Gone, but not to the Recycle Bin: Windows asked whether to delete it permanently and the user agreed.</summary>
    RemovedPermanently,
    /// <summary>Another removal is waiting for Windows (perhaps for an answer to its question); nothing was done.</summary>
    Busy,
}

/// <summary>What the first press shows: the exact item, its size, and what the second press would do.</summary>
public sealed record CleanupPreview
{
    public required bool Allowed { get; init; }
    public required string ItemId { get; init; }
    public required string Title { get; init; }
    /// <summary>What the second press would do, in a sentence; or why it cannot, when not allowed.</summary>
    public required string Message { get; init; }
    public CleanupOutcome Outcome { get; init; }
    public string? Path { get; init; }
    public string? Registry { get; init; }
    public long? SizeBytes { get; init; }
    public bool SizeIsLowerBound { get; init; }
    public int? FileCount { get; init; }
    public DateTime? LastChangeUtc { get; init; }
    public IReadOnlyList<string> Evidence { get; init; } = [];
}

public sealed record CleanupResult
{
    public required bool Success { get; init; }
    public required CleanupOutcome Outcome { get; init; }
    public required string Message { get; init; }
    public CleanupEntry? Entry { get; init; }
    public bool DryRun { get; init; }
}

/// <summary>
/// Removes one leftover the user picked, in two presses, as the fixes do:
///   1. <see cref="Preview"/> re-reads the item and says exactly what would happen (a dry run);
///   2. <see cref="Remove"/> re-reads it again from disk or the registry, re-runs the guard with a fresh list
///      of running processes, re-checks that the reason it was listed still holds, writes the log entry, acts,
///      and records the outcome. Files and folders only ever go to the Recycle Bin.
/// <see cref="PutBack"/> restores a removed HKCU Run or RunOnce value. Services, scheduled tasks, machine-wide
/// keys and folders shared by every account are never acted on: their manual steps are returned instead.
///
/// Lives in the dashboard; the collector and the pipe never reach it. Safe to call from any thread; calls
/// are serialised, except that the lock is not held while Windows moves an item (it may be waiting for the
/// user to answer its "delete permanently?" question): during that time every other call returns
/// <see cref="CleanupOutcome.Busy"/> at once instead of waiting. Nothing here trusts the <see cref="Leftover"/>
/// it is handed beyond its id, kind and location.
///
/// A folder is re-checked at both presses against what the finder checks: no installed program's folder is
/// it, inside it or holds it (unless that is a publisher folder whose sub-folders are separate programs); no
/// program's name ties it; nothing that exists points into it or into the program folder holding it; nothing
/// in it changed in the last <see cref="RecentDays"/> days; it holds no link or junction; and the walk that
/// says so finished within <see cref="MeasureTime"/> (a folder too large to look through is refused, since a
/// link in the part not looked at cannot be ruled out). At the second press the folder is walked first, then
/// everything is checked, then the guard's list of running programs is read once more and the guard run again
/// just before the log entry is written and Windows is asked, so that list is as fresh as it can be.
/// </summary>
public sealed partial class CleanupEngine
{
    /// <summary>Windows' Installed apps page, for the dashboard to open. PcTuner never runs an uninstaller.</summary>
    public const string InstalledAppsUri = "ms-settings:appsfeatures";
    /// <summary>The Recycle Bin, for the dashboard to open with explorer.exe.</summary>
    public const string RecycleBinShellPath = "shell:RecycleBinFolder";
    /// <summary>A folder with a change newer than this many days is in use and is not removed.</summary>
    public const int RecentDays = 30;

    /// <summary>How long one press may walk a folder.</summary>
    public static readonly TimeSpan MeasureTime = TimeSpan.FromSeconds(10);

    /// <summary>What a first press showed. For a drive-map path also what it measured, so the second press can tell it changed.</summary>
    private sealed record Previewed(string? Path, bool IsFolder, RunValue? Value, FolderMeasure? Measure = null, long? FileBytes = null, DateTime? FileWriteUtc = null);

    private readonly object _gate = new();
    private readonly CleanupSources _sources;
    private readonly IRemover _remover;
    private readonly IRunValues _runValues;
    private readonly CleanupJournal _journal;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, Previewed> _previewed = new(StringComparer.Ordinal);
    /// <summary>The path Windows is moving now, outside the lock; null when none.</summary>
    private string? _busy;

    public CleanupEngine(CleanupSources sources, IRemover remover, IRunValues runValues, CleanupJournal journal, Func<DateTimeOffset>? clock = null)
    {
        _sources = sources;
        _remover = remover;
        _runValues = runValues;
        _journal = journal;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>
    /// The real PC: Windows sources, the Recycle Bin, HKCU's Run keys and <c>cleanup.json</c>.
    /// <paramref name="ownerWindow"/> is the dashboard's window, which owns any question Windows asks while moving an item.
    /// </summary>
    public static CleanupEngine ForThisPc(IntPtr ownerWindow = default) =>
        new(CleanupSources.Windows(), new Recycler(ownerWindow), new WindowsRunValues(), new CleanupJournal());

    /// <summary>Every removal so far, newest first.</summary>
    public IReadOnlyList<CleanupEntry> History => _journal.Entries;

    public string JournalPath => _journal.Path;

    /// <summary>The first press. Writes nothing.</summary>
    public CleanupPreview Preview(Leftover item)
    {
        lock (_gate)
        {
            if (_busy is { } busy) return NotAllowed(item, CleanupOutcome.Busy, BusyMessage(busy));
            _previewed.Remove(item.Id);
            switch (item.Action)
            {
                case LeftoverAction.Recycle:
                {
                    if (item.Path is null) return NotAllowed(item, CleanupOutcome.Refused, "This item has no file or folder to remove.");
                    var check = CheckRecycle(item, item.Path, null);
                    if (check.Problem is { } problem) return NotAllowed(item, check.Outcome, problem);
                    var m = check.Measure;
                    _previewed[item.Id] = new Previewed(check.Path, check.IsFolder, null);
                    string size = m is null ? "" : $" ({(m.Complete ? "" : "at least ")}{m.Files} file{(m.Files == 1 ? "" : "s")}, {(m.Complete ? "" : "at least ")}{Leftover.Bytes(m.Bytes)})";
                    string unseen = check.Uninspected > 0
                        ? $" {check.Uninspected} running program{(check.Uninspected == 1 ? "" : "s")} could not be looked into (they run as administrator or are protected); if one uses this, Windows may refuse the move or move only part of it."
                        : "";
                    return new CleanupPreview
                    {
                        Allowed = true, ItemId = item.Id, Title = item.Title, Outcome = CleanupOutcome.WouldRemove, Path = check.Path,
                        SizeBytes = m?.Bytes, SizeIsLowerBound = m is { Complete: false }, FileCount = m?.Files, LastChangeUtc = m?.NewestChangeUtc ?? item.LastChangeUtc,
                        Evidence = item.Evidence,
                        Message = $"Press again to move {check.Path}{size} to the Recycle Bin. It can be restored from there.{unseen}",
                    };
                }
                case LeftoverAction.RemoveRunValue:
                {
                    var check = CheckRunValue(item);
                    if (check.Problem is { } problem) return NotAllowed(item, check.Outcome, problem);
                    var value = check.Value!;
                    _previewed[item.Id] = new Previewed(null, false, value);
                    return new CleanupPreview
                    {
                        Allowed = true, ItemId = item.Id, Title = item.Title, Outcome = CleanupOutcome.WouldRemove, Registry = _runValues.Location(value.Key),
                        Evidence = item.Evidence,
                        Message = $"Press again to remove the value \"{value.Name}\" ({value.Data}) from {_runValues.Location(value.Key)}. The removal log keeps its name and command, so it can be put back.",
                    };
                }
                default:
                    return NotAllowed(item, CleanupOutcome.ManualOnly,
                        item.ManualStep.Length > 0 ? item.ManualStep : "PcTuner does not remove this kind of item.");
            }
        }
    }

    /// <summary>The second press. Only acts on an item previewed since its last removal, and re-checks everything first.</summary>
    public CleanupResult Remove(Leftover item)
    {
        Prepared prepared;
        lock (_gate)
        {
            if (_busy is { } busy) return Refuse(CleanupOutcome.Busy, BusyMessage(busy));
            if (!_previewed.Remove(item.Id, out var shown))
                return Refuse(CleanupOutcome.NotPreviewed, $"\"{item.Title}\" has not been previewed since the last change. Look at what would happen first.");
            if (_journal.Newer)
                return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) was written by a newer version of PcTuner, so this version removes nothing.");
            if (!_journal.CanSave)
                return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) could not be opened, so nothing was removed. PcTuner only removes what it can write down first.");

            switch (item.Action)
            {
                case LeftoverAction.Recycle:
                    var ready = PrepareFile(item, shown);
                    if (ready.Refusal is { } refusal) return refusal;
                    prepared = ready.Prepared!;
                    _busy = prepared.Path;
                    break;
                case LeftoverAction.RemoveRunValue:
                    return RemoveValue(item, shown);
                default:
                    return Refuse(CleanupOutcome.ManualOnly, item.ManualStep.Length > 0 ? item.ManualStep : "PcTuner does not remove this kind of item.");
            }
        }

        return MoveOutsideLock(prepared);
    }

    /// <summary>Asks Windows to move a prepared item, without the lock: Windows may be waiting for the user. Other calls meanwhile get Busy at once.</summary>
    private CleanupResult MoveOutsideLock(Prepared prepared)
    {
        RemovalResult? result = null;
        try
        {
            result = _remover.Recycle(prepared.Path, prepared.Guard);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            result = new RemovalResult(RemovalOutcome.Failed, $"Moving {prepared.Path} failed ({e.GetType().Name}).");
        }
        finally
        {
            if (result is null)
                lock (_gate) _busy = null; // the log keeps it as interrupted
        }
        lock (_gate)
        {
            _busy = null;
            return FinishFile(prepared, result!);
        }
    }

    /// <summary>Writes a removed Run value back, only if no value of that name is there now.</summary>
    public CleanupResult PutBack(string entryId, bool dryRun = false)
    {
        lock (_gate)
        {
            if (_busy is { } busy) return Refuse(CleanupOutcome.Busy, BusyMessage(busy), dryRun);
            if (_journal.Find(entryId) is not { } entry) return Refuse(CleanupOutcome.UnknownEntry, "That entry is not in the removal log.", dryRun);
            if (entry.Action != LeftoverAction.RemoveRunValue || entry.RunKey is not { } key)
                return Refuse(CleanupOutcome.NothingToPutBack,
                    entry.Path is null ? "Only removed start-up values can be put back."
                    : entry.Permanent ? $"{entry.Path} was removed permanently (you agreed to Windows' question), so it is not in the Recycle Bin and cannot be put back."
                    : $"Files and folders are put back from the Recycle Bin: open it and restore {entry.Path}.", dryRun, entry);
            if (entry.State == CleanupState.PutBack)
                return Refuse(CleanupOutcome.NothingToPutBack, $"\"{entry.ValueName}\" was already put back on {entry.PutBackAt:yyyy-MM-dd HH:mm}.", dryRun, entry);
            if (entry.State is not (CleanupState.Done or CleanupState.Interrupted))
                return Refuse(CleanupOutcome.NothingToPutBack, "This removal did not go through, so there is nothing to put back.", dryRun, entry);

            // The log is a file anyone running as this user can edit: only a name and a command are taken
            // from it, and only into the key the enum names.
            string name = entry.ValueName ?? "", data = entry.ValueData ?? "";
            if (name.Length == 0 || name.Length > 255 || name.Any(char.IsControl) || data.Length == 0 || data.Length > 4096 || data.Any(char.IsControl))
                return Refuse(CleanupOutcome.NothingToPutBack, "The log entry is incomplete or damaged, so nothing was written.", dryRun, entry);

            RunValue? now;
            try
            {
                now = _runValues.Read(key, name);
            }
            catch (RunValueException e)
            {
                return Refuse(CleanupOutcome.Failed, $"{e.Message} Nothing was written.", dryRun, entry);
            }
            if (now is not null)
                return Refuse(CleanupOutcome.AlreadyThere, $"A value named \"{name}\" is in {_runValues.Location(key)} again ({now.Data}), so nothing was written.", dryRun, entry);

            var value = new RunValue(key, name, data, entry.ValueExpandable);
            if (dryRun)
                return new CleanupResult { Success = true, Outcome = CleanupOutcome.WouldPutBack, DryRun = true, Entry = entry,
                    Message = $"Dry run: \"{name}\" ({data}) would be written back to {_runValues.Location(key)}. Nothing was written." };

            if (!_journal.Update(_clock()))
                return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) could not be saved, so nothing was written.", false, entry);
            try
            {
                _runValues.Write(value);
                if (_runValues.Read(key, name) != value)
                    return Refuse(CleanupOutcome.Failed, $"\"{name}\" was written but does not read back as it was.", false, entry);
            }
            catch (RunValueException e)
            {
                return Refuse(CleanupOutcome.Failed, e.Message, false, entry);
            }

            entry.State = CleanupState.PutBack;
            entry.PutBackAt = _clock();
            entry.Outcome += " Put back.";
            bool saved = _journal.Update(_clock());
            Log.Info($"cleanup: put back {key} value {Scrub(name)}");
            return new CleanupResult { Success = true, Outcome = CleanupOutcome.PutBack, Entry = entry,
                Message = $"\"{name}\" is back in {_runValues.Location(key)}.{(saved ? "" : " The log could not be updated afterwards.")}" };
        }
    }

    // ---- Files and folders ---------------------------------------------------------------------------------

    private sealed record RecycleCheck(string? Problem, CleanupOutcome Outcome, string Path, bool IsFolder, GuardContext? Guard, int Uninspected, FolderMeasure? Measure = null);

    /// <summary>A removal checked and logged as pending, ready for Windows.</summary>
    private sealed record Prepared(Leftover Item, string Path, GuardContext Guard, CleanupEntry Entry, bool IsFolder);

    /// <summary>
    /// Everything that must hold for this item to be recycled, read now. For a folder, <paramref name="measured"/>
    /// is its walk made just before (the second press walks first, so the list of running programs the guard
    /// reads afterwards is the freshest); when null the folder is walked here, after the guard.
    /// </summary>
    private RecycleCheck CheckRecycle(Leftover item, string path, FolderMeasure? measured)
    {
        GuardContext guard;
        try
        {
            guard = _sources.GuardFor(path);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException)
        {
            return new($"The running programs could not be listed, so PcTuner cannot be sure nothing uses {path}. Nothing was removed.", CleanupOutcome.Refused, path, false, null, 0);
        }
        var verdict = PathGuard.Check(path, guard);
        if (!verdict.Allowed)
        {
            var outcome = verdict.Reason.StartsWith("There is nothing", StringComparison.Ordinal) ? CleanupOutcome.ChangedSincePreview : CleanupOutcome.Refused;
            return new(verdict.Reason, outcome, path, false, guard, guard.UninspectedProcesses);
        }
        string full = verdict.Path;
        _sources.Files.Probe(full, out var attributes);
        bool folder = attributes.HasFlag(FileAttributes.Directory);

        // Only the user's own places. Machine-wide folders and shortcuts are an administrator's, whatever the item says.
        if (!PerUser(full))
            return new($"{full} is shared by every account on the PC. PcTuner only removes items in your own folders; this one is an administrator's to remove.",
                CleanupOutcome.ManualOnly, full, folder, guard, 0);

        FolderMeasure? m = null;
        switch (item.Kind)
        {
            case LeftoverKind.ProgramFolder:
            {
                if (!folder) return new($"{full} is no longer a folder.", CleanupOutcome.ChangedSincePreview, full, folder, guard, 0);
                if (FolderProblem(full) is { } owned) return new(owned, CleanupOutcome.ChangedSincePreview, full, folder, guard, 0);

                m = measured ?? _sources.Files.Measure(full, DateTime.UtcNow + MeasureTime, CancellationToken.None);
                if (MeasureProblem(full, m) is { } walked) return new(walked, CleanupOutcome.Refused, full, folder, guard, 0, m);
                if (m.NewestChangeUtc is not { } newest)
                    return new($"PcTuner could not tell when anything in {full} last changed, so something may still use it.", CleanupOutcome.Refused, full, folder, guard, 0, m);
                int days = (int)Math.Max(0, (_clock().UtcDateTime - newest).TotalDays);
                if (days < RecentDays)
                    return new($"Something in {full} changed {days} day{(days == 1 ? "" : "s")} ago, so a program may still use it. PcTuner only removes folders unchanged for {RecentDays} days.",
                        CleanupOutcome.ChangedSincePreview, full, folder, guard, 0, m);
                break;
            }
            case LeftoverKind.Shortcut or LeftoverKind.StartupEntry:
            {
                if (folder || !full.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    return new($"{full} is not a shortcut file.", CleanupOutcome.Refused, full, folder, guard, 0);
                string? target = _sources.Shortcuts.TargetOf(full);
                if (target is null) return new($"{full} could not be read, so nothing was removed.", CleanupOutcome.Refused, full, folder, guard, 0);
                if (target.Length == 0 || _sources.Files.Probe(target, out _) != PathState.Missing)
                    return new($"What {full} points to is there now (or cannot be checked), so the shortcut is not removed.", CleanupOutcome.ChangedSincePreview, full, folder, guard, 0);
                break;
            }
            default:
                return new("PcTuner does not move this kind of item to the Recycle Bin.", CleanupOutcome.Refused, full, folder, guard, 0);
        }
        return new(null, CleanupOutcome.WouldRemove, full, folder, guard, guard.UninspectedProcesses, m);
    }

    /// <summary>
    /// The finder's reasons for not listing a folder, read again now: an installed program's folder is it, holds
    /// it or is inside it; a program's name ties it or a folder above it; something that exists points into it
    /// or into a folder above it. Every source must be readable, or nothing is removed.
    /// </summary>
    private string? FolderProblem(string full)
    {
        IReadOnlyList<InstalledProgram> programs;
        try
        {
            programs = _sources.Programs.Read(CancellationToken.None);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException)
        {
            return "The installed programs could not be read, so PcTuner cannot be sure this folder is not one's. Nothing was removed.";
        }
        var references = ReadReferences(out string? unread);
        if (references is null) return $"The {unread} could not be read, so PcTuner cannot be sure nothing starts from this folder. Nothing was removed.";
        var probe = CommandLine.ProbeWith(_sources.Files);
        var anchors = programs.SelectMany(p => Ownership.AnchorsOf(p, probe)).ToList();
        return Ownership.Problem(full, programs, anchors, references, Ownership.RootsOf(_sources.Folders));
    }

    /// <summary>
    /// What points at files that exist now: services and drivers, scheduled tasks, start-up entries, shortcuts and
    /// running programs. Null when one of them could not be read; <paramref name="unread"/> then says which.
    /// </summary>
    private List<(string Path, string What)>? ReadReferences(out string? unread)
    {
        unread = "services";
        try
        {
            var services = _sources.Services.Read(CancellationToken.None);
            unread = "scheduled tasks";
            var tasks = _sources.Tasks.Read(CancellationToken.None);
            unread = "start-up entries";
            var startup = _sources.Startup.Read(CancellationToken.None);
            unread = "shortcuts";
            var shortcuts = _sources.Shortcuts.Read(CancellationToken.None);
            unread = "running programs";
            var processes = _sources.Processes.Read(CancellationToken.None);
            unread = null;
            return Ownership.References(_sources.Files, services, tasks, startup, shortcuts, processes);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>
    /// Why a folder's walk rules it out, on both paths, or null: a link or junction inside, an installed Store or
    /// Xbox game or app inside, a virtual machine's disk inside, a part that could not be read, or a walk that
    /// did not finish in time. The marks found come first, so a large games folder says what it is.
    /// </summary>
    private static string? MeasureProblem(string full, FolderMeasure m)
    {
        if (m.Links > 0)
            return $"{full} holds {m.Links} link{(m.Links == 1 ? "" : "s")} or junction{(m.Links == 1 ? "" : "s")} to other places. {LeftoverFinder.LinksStep}";
        if (m.StoreApps > 0)
            return $"{full} holds an installed Store or Xbox game or app (a package manifest or game configuration was found inside). Remove it from Windows' Installed apps or the Xbox app.";
        if (m.VmFiles > 0)
            return $"{full} holds a virtual machine's disk or configuration ({m.VmFiles} file{(m.VmFiles == 1 ? "" : "s")} such as .vhdx or .vmcx). Remove the virtual machine in Hyper-V Manager (or the program that made it), not by deleting its files.";
        if (m.Refused > 0)
            return $"Windows would not let PcTuner read {(m.Refused == 1 ? "a folder" : $"{m.Refused} folders")} in {full}, so it cannot be sure what is there (an installed app, a link, a program's files). PcTuner leaves it.";
        if (!m.Complete)
            return $"PcTuner could not look through all of {full} within {MeasureTime.TotalSeconds:0} seconds, so it cannot be sure there is no link or junction inside. Open it in Explorer and delete it there if you are sure.";
        return null;
    }

    /// <summary>Walks the folder, then checks everything, then writes the log entry. Under the lock.</summary>
    private (Prepared? Prepared, CleanupResult? Refusal) PrepareFile(Leftover item, Previewed shown)
    {
        if (shown.Path is null) return (null, Refuse(CleanupOutcome.NotPreviewed, "The preview had no path. Preview it again."));
        // Walk first (up to MeasureTime), then check everything, then read the running programs again, then act.
        var measured = shown.IsFolder ? _sources.Files.Measure(shown.Path, DateTime.UtcNow + MeasureTime, CancellationToken.None) : null;
        var check = CheckRecycle(item, shown.Path, measured);
        if (check.Problem is { } problem) return (null, Refuse(check.Outcome, $"{problem} Nothing was removed."));
        if (check.IsFolder != shown.IsFolder || !PathGuard.Same(check.Path, shown.Path))
            return (null, Refuse(CleanupOutcome.ChangedSincePreview, $"{shown.Path} is not what the preview showed any more. Nothing was removed; preview it again."));

        return Commit(item, check.Path, check.Measure, check.IsFolder);
    }

    /// <summary>
    /// The last step before Windows is asked, shared by both kinds of removal: the checks before it read every
    /// source (seconds on a busy PC), so the running programs are read once more, last, and the guard run again;
    /// then the log entry is written. Under the lock.
    /// </summary>
    private (Prepared? Prepared, CleanupResult? Refusal) Commit(Leftover item, string path, FolderMeasure? m, bool folder)
    {
        GuardContext guard;
        try
        {
            guard = _sources.GuardFor(path);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException)
        {
            return (null, Refuse(CleanupOutcome.Refused, $"The running programs could not be listed, so PcTuner cannot be sure nothing uses {path}. Nothing was removed."));
        }
        var verdict = PathGuard.Check(path, guard);
        if (!verdict.Allowed) return (null, Refuse(CleanupOutcome.Refused, $"{verdict.Reason} Nothing was removed."));

        var entry = new CleanupEntry
        {
            Id = Guid.NewGuid().ToString("N"), Time = _clock(), Kind = item.Kind, Action = item.Action, Title = item.Title, Path = path,
            SizeBytes = m?.Bytes, SizeIsLowerBound = m is { Complete: false }, Evidence = [.. item.Evidence], State = CleanupState.Pending,
        };
        if (!_journal.Add(entry, _clock()))
            return (null, Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) could not be saved, so nothing was removed. PcTuner only removes what it can write down first."));
        return (new Prepared(item, path, guard, entry, folder), null);
    }

    // ---- A path from the drive map -----------------------------------------------------------------------

    /// <summary>What the log keeps as the evidence of a removal picked on the drive map.</summary>
    public const string MapEvidence = "Picked on the drive map, which is a copy of the drive as it was when scanned; it was read again from the drive at both presses.";

    private static string PathKey(string path) => "path|" + path.TrimEnd('\\').ToUpperInvariant();

    private static Leftover MapItem(string path, string full) => new()
    {
        Kind = LeftoverKind.DriveMapItem, Group = "", Action = LeftoverAction.Recycle, Path = full.Length > 0 ? full : path,
        Title = System.IO.Path.GetFileName((full.Length > 0 ? full : path ?? "").TrimEnd('\\')) is { Length: > 0 } name ? name : path ?? "",
        Evidence = [MapEvidence],
    };

    /// <summary>
    /// The first press for a file or folder picked on the drive map. Writes nothing. It is not a leftover, so the
    /// finder's reasons (no program names it, unchanged for 30 days) do not apply; what does: the guard with a
    /// fresh list of what running programs use under it (it also refuses Store and Xbox games and apps, Program
    /// Files, ProgramData, Windows and Hyper-V at the top of any drive), no folder shared by every account (Program
    /// Files, ProgramData, Public: an administrator's), no installed program's folder (it is, is inside, or holds
    /// one), not a virtual machine's disk, nothing existing pointing at it or into it (a service, driver, task,
    /// start-up entry, shortcut or running program), and for a folder a walk that reads every part of it within
    /// <see cref="MeasureTime"/> and finds no link, Store or Xbox install or virtual machine's disk inside. What the
    /// walk measured is kept: the second press refuses a folder or file that changed since.
    /// </summary>
    public CleanupPreview PreviewPath(string path)
    {
        lock (_gate)
        {
            var item = MapItem(path, "");
            if (_busy is { } busy) return NotAllowed(item, CleanupOutcome.Busy, BusyMessage(busy));
            _previewed.Remove(PathKey(path ?? ""));
            var check = CheckPath(path ?? "", null);
            item = MapItem(path ?? "", check.Path);
            if (check.Problem is { } problem) return NotAllowed(item, check.Outcome, problem);
            var m = check.Measure;
            _previewed[PathKey(path!)] = check.IsFolder
                ? new Previewed(check.Path, true, null, m)
                : new Previewed(check.Path, false, null, null, _sources.Files.FileSize(check.Path), _sources.Files.LastWriteUtc(check.Path));
            string size = m is null ? "" : $" ({m.Files:N0} file{(m.Files == 1 ? "" : "s")}, {Leftover.Bytes(m.Bytes)})";
            string unseen = check.Uninspected > 0
                ? $" {check.Uninspected} running program{(check.Uninspected == 1 ? "" : "s")} could not be looked into (they run as administrator or are protected); if one uses this, Windows may refuse the move or move only part of it."
                : "";
            return new CleanupPreview
            {
                Allowed = true, ItemId = PathKey(path!), Title = item.Title, Outcome = CleanupOutcome.WouldRemove, Path = check.Path,
                SizeBytes = m?.Bytes, FileCount = m?.Files, LastChangeUtc = m?.NewestChangeUtc ?? _sources.Files.LastWriteUtc(check.Path),
                Evidence = item.Evidence,
                Message = $"Press again to move {check.Path}{size} to the Recycle Bin. It can be restored from there.{unseen}",
            };
        }
    }

    /// <summary>The second press for a path from the drive map. Only acts on a path previewed since, and checks everything again first.</summary>
    public CleanupResult RemovePath(string path)
    {
        Prepared prepared;
        lock (_gate)
        {
            if (_busy is { } busy) return Refuse(CleanupOutcome.Busy, BusyMessage(busy));
            if (!_previewed.Remove(PathKey(path ?? ""), out var shown) || shown.Path is null)
                return Refuse(CleanupOutcome.NotPreviewed, $"{path} has not been previewed since the last change. Look at what would happen first.");
            if (_journal.Newer)
                return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) was written by a newer version of PcTuner, so this version removes nothing.");
            if (!_journal.CanSave)
                return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) could not be opened, so nothing was removed. PcTuner only removes what it can write down first.");

            // As for a leftover: walk first, then check everything, then the running programs once more, then act.
            var measured = shown.IsFolder ? _sources.Files.Measure(shown.Path, DateTime.UtcNow + MeasureTime, CancellationToken.None) : null;
            var check = CheckPath(shown.Path, measured);
            if (check.Problem is { } problem) return Refuse(check.Outcome, $"{problem} Nothing was removed.");
            if (check.IsFolder != shown.IsFolder || !PathGuard.Same(check.Path, shown.Path))
                return Refuse(CleanupOutcome.ChangedSincePreview, $"{shown.Path} is not what the preview showed any more. Nothing was removed; preview it again.");
            if (ChangedSince(shown, check) is { } changed)
                return Refuse(CleanupOutcome.ChangedSincePreview, $"{changed} since the preview, so it is not what you agreed to move. Nothing was removed; preview it again.");
            var ready = Commit(MapItem(path!, check.Path), check.Path, check.Measure, check.IsFolder);
            if (ready.Refusal is { } refusal) return refusal;
            prepared = ready.Prepared!;
            _busy = prepared.Path;
        }
        return MoveOutsideLock(prepared);
    }

    /// <summary>
    /// How a path from the map differs from what its first press measured, in words, or null when it does not:
    /// for a folder its file count, size or newest change; for a file its size or last change.
    /// </summary>
    private string? ChangedSince(Previewed shown, RecycleCheck check)
    {
        if (shown.IsFolder)
        {
            if (shown.Measure is not { } before || check.Measure is not { } now) return $"{check.Path} could not be measured the same way";
            if (now.Files != before.Files) return $"{check.Path} now holds {now.Files:N0} file{(now.Files == 1 ? "" : "s")}, not {before.Files:N0}";
            if (now.Bytes != before.Bytes) return $"{check.Path} is now {Leftover.Bytes(now.Bytes)}, not {Leftover.Bytes(before.Bytes)}";
            if (now.NewestChangeUtc != before.NewestChangeUtc) return $"Something in {check.Path} changed";
            return null;
        }
        long? bytes = _sources.Files.FileSize(check.Path);
        if (bytes != shown.FileBytes) return $"{check.Path} is now {(bytes is { } b ? Leftover.Bytes(b) : "of unknown size")}, not {(shown.FileBytes is { } a ? Leftover.Bytes(a) : "of unknown size")}";
        if (_sources.Files.LastWriteUtc(check.Path) != shown.FileWriteUtc) return $"{check.Path} was changed";
        return null;
    }

    /// <summary>Everything that must hold for a path from the drive map to be recycled, read now.</summary>
    private RecycleCheck CheckPath(string path, FolderMeasure? measured)
    {
        GuardContext guard;
        try
        {
            guard = _sources.GuardFor(path);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException)
        {
            return new($"The running programs could not be listed, so PcTuner cannot be sure nothing uses {path}.", CleanupOutcome.Refused, path, false, null, 0);
        }
        var verdict = PathGuard.Check(path, guard);
        if (!verdict.Allowed)
        {
            var outcome = verdict.Reason.StartsWith("There is nothing", StringComparison.Ordinal) ? CleanupOutcome.ChangedSincePreview : CleanupOutcome.Refused;
            return new(verdict.Reason, outcome, verdict.Path.Length > 0 ? verdict.Path : path, false, guard, guard.UninspectedProcesses);
        }
        string full = verdict.Path;
        _sources.Files.Probe(full, out var attributes);
        bool folder = attributes.HasFlag(FileAttributes.Directory);

        if (SharedByAll(full))
            return new($"{full} is in a folder shared by every account on the PC (Program Files, ProgramData or the Public profile). PcTuner leaves those to an administrator.",
                CleanupOutcome.ManualOnly, full, folder, guard, 0);

        IReadOnlyList<InstalledProgram> programs;
        try
        {
            programs = _sources.Programs.Read(CancellationToken.None);
        }
        catch (Exception e) when (e is SourceException or UnauthorizedAccessException or IOException)
        {
            return new($"The installed programs could not be read, so PcTuner cannot be sure {full} is not one's.", CleanupOutcome.Refused, full, folder, guard, 0);
        }
        var probe = CommandLine.ProbeWith(_sources.Files);
        switch (Ownership.Judge(full, programs.SelectMany(p => Ownership.AnchorsOf(p, probe)), out var owner))
        {
            case FolderOwner.Program:
                return new($"{full} is part of the installed program \"{Named(owner)}\" (its folder, or inside it). Uninstall it from Windows' Installed apps instead.",
                    CleanupOutcome.Refused, full, folder, guard, 0);
            case FolderOwner.Publisher:
                return new($"{full} holds installed programs (\"{Named(owner)}\"). Uninstall them from Windows' Installed apps instead.",
                    CleanupOutcome.Refused, full, folder, guard, 0);
        }
        if (!folder && FolderMeasure.IsVmFile(System.IO.Path.GetFileName(full)))
            return new($"{full} is a virtual machine's disk or configuration. Remove the virtual machine in Hyper-V Manager (or the program that made it), or detach the disk, not by deleting the file.",
                CleanupOutcome.Refused, full, folder, guard, 0);

        // Something that exists points at it or into it: a service or driver, a scheduled task, a start-up entry, a shortcut, a running program.
        var references = ReadReferences(out string? unread);
        if (references is null)
            return new($"The {unread} could not be read, so PcTuner cannot be sure nothing starts from {full}.", CleanupOutcome.Refused, full, folder, guard, 0);
        var users = Ownership.UsersOf(full, references);
        if (users.Count > 0)
            return new($"{full} is still used or started by {string.Join("; ", users)}. Remove those first.", CleanupOutcome.Refused, full, folder, guard, 0);

        FolderMeasure? m = null;
        if (folder)
        {
            m = measured ?? _sources.Files.Measure(full, DateTime.UtcNow + MeasureTime, CancellationToken.None);
            if (MeasureProblem(full, m) is { } walked) return new(walked, CleanupOutcome.Refused, full, folder, guard, 0, m);
        }
        return new(null, CleanupOutcome.WouldRemove, full, folder, guard, guard.UninspectedProcesses, m);
    }

    private static string Named(InstalledProgram? p) =>
        p is null ? "another program" : p.DisplayName.Length > 0 ? p.DisplayName : Ownership.KeyName(p.Key);

    /// <summary>In Program Files, Program Files (x86), ProgramData, the Public profile, or the all-users Start menu.</summary>
    private bool SharedByAll(string path)
    {
        var known = _sources.Folders;
        foreach (var shared in new[] { KnownFolder.ProgramFiles, KnownFolder.ProgramFilesX86, KnownFolder.ProgramData, KnownFolder.Public,
                     KnownFolder.CommonStartMenu, KnownFolder.PublicDesktop, KnownFolder.Windows })
        {
            if (known.Get(shared) is { } s && PathGuard.SameOrUnder(path, s)) return true;
        }
        return false;
    }

    /// <summary>Records what Windows did. Under the lock.</summary>
    private CleanupResult FinishFile(Prepared prepared, RemovalResult result)
    {
        var entry = prepared.Entry;
        entry.State = result.Outcome switch
        {
            RemovalOutcome.Recycled or RemovalOutcome.DeletedPermanently => CleanupState.Done,
            RemovalOutcome.PartlyMoved => CleanupState.Partly,
            _ => CleanupState.Failed,
        };
        entry.Permanent = result.Outcome == RemovalOutcome.DeletedPermanently;
        entry.Outcome = result.Message;
        bool saved = _journal.Update(_clock());
        Log.Info($"cleanup: {entry.State}{(entry.Permanent ? " (permanent)" : "")} {LogLine(prepared, entry)}");
        return new CleanupResult
        {
            Success = result.Gone, Entry = entry,
            Outcome = result.Outcome switch
            {
                RemovalOutcome.Recycled => CleanupOutcome.Removed,
                RemovalOutcome.DeletedPermanently => CleanupOutcome.RemovedPermanently,
                RemovalOutcome.PartlyMoved => CleanupOutcome.PartlyRemoved,
                RemovalOutcome.Refused => CleanupOutcome.Refused,
                _ => CleanupOutcome.Failed,
            },
            Message = result.Message + (saved ? "" : " The removal log could not be updated afterwards; it lists this as interrupted."),
        };
    }

    /// <summary>
    /// What the log keeps of a removal: the drive, the kind, file or folder, the size and only the name of the last
    /// folder (the folder itself, or the one a file was in), with account names scrubbed. Never the full path;
    /// that is in <c>cleanup.json</c>, which only this account can read.
    /// </summary>
    public static string LogLine(string path, LeftoverKind kind, bool isFolder, long? bytes)
    {
        string trimmed = path.Length > 3 ? path.TrimEnd('\\') : path;
        string drive = trimmed.Length >= 2 && trimmed[1] == ':' ? trimmed[..2].ToUpperInvariant() : "?";
        string? last = isFolder ? System.IO.Path.GetFileName(trimmed) : System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(trimmed) ?? "");
        string folder = string.IsNullOrEmpty(last) ? "(top of the drive)" : $"\"{Scrub(last)}\"";
        return $"{drive} {kind} {(isFolder ? "folder" : "file")} {(bytes is { } b ? Leftover.Bytes(b) : "size unknown")} in {folder}";
    }

    private static string LogLine(Prepared prepared, CleanupEntry entry) => LogLine(prepared.Path, entry.Kind, prepared.IsFolder, entry.SizeBytes);

    private static string BusyMessage(string path) =>
        $"PcTuner is still waiting for Windows to finish removing {path} (Windows may be asking a question in its own window). Nothing else was done; try again when it has finished.";

    // ---- Run values --------------------------------------------------------------------------------------

    private sealed record ValueCheck(string? Problem, CleanupOutcome Outcome, RunValue? Value);

    private ValueCheck CheckRunValue(Leftover item)
    {
        if (item.RunKey is not { } key || string.IsNullOrEmpty(item.ValueName))
            return new("This item does not name a start-up value.", CleanupOutcome.Refused, null);
        RunValue? value;
        try
        {
            value = _runValues.Read(key, item.ValueName);
        }
        catch (RunValueException e)
        {
            return new($"{e.Message} Nothing was removed.", CleanupOutcome.Failed, null);
        }
        if (value is null) return new($"\"{item.ValueName}\" is no longer in {_runValues.Location(key)}.", CleanupOutcome.ChangedSincePreview, null);
        if (item.ValueData is not null && value.Data != item.ValueData)
            return new($"\"{item.ValueName}\" now starts {value.Data}, not what was listed. Scan again.", CleanupOutcome.ChangedSincePreview, null);
        string? image = CommandLine.ImageOf(value.Data, null, CommandLine.ProbeWith(_sources.Files));
        if (image is null || _sources.Files.Probe(image, out _) != PathState.Missing)
            return new($"What \"{item.ValueName}\" starts is there now (or cannot be checked), so it is not removed.", CleanupOutcome.ChangedSincePreview, null);
        return new(null, CleanupOutcome.WouldRemove, value);
    }

    private CleanupResult RemoveValue(Leftover item, Previewed shown)
    {
        var check = CheckRunValue(item);
        if (check.Problem is { } problem) return Refuse(check.Outcome, problem);
        var value = check.Value!;
        if (value != shown.Value)
            return Refuse(CleanupOutcome.ChangedSincePreview, $"\"{value.Name}\" is not what the preview showed any more. Nothing was removed; preview it again.");

        var entry = new CleanupEntry
        {
            Id = Guid.NewGuid().ToString("N"), Time = _clock(), Kind = item.Kind, Action = item.Action, Title = item.Title,
            RunKey = value.Key, ValueName = value.Name, ValueData = value.Data, ValueExpandable = value.Expandable,
            Evidence = [.. item.Evidence], State = CleanupState.Pending,
        };
        if (!_journal.Add(entry, _clock()))
            return Refuse(CleanupOutcome.JournalUnavailable, $"The removal log ({_journal.Path}) could not be saved, so nothing was removed. PcTuner only removes what it can write down first.");

        string? failure = null;
        try
        {
            _runValues.Delete(value.Key, value.Name);
            if (_runValues.Read(value.Key, value.Name) is not null) failure = $"\"{value.Name}\" was removed but is still there when read back; something may be rewriting it.";
        }
        catch (RunValueException e)
        {
            failure = e.Message;
        }

        entry.State = failure is null ? CleanupState.Done : CleanupState.Failed;
        entry.Outcome = failure ?? $"Removed \"{value.Name}\" from {_runValues.Location(value.Key)}.";
        bool saved = _journal.Update(_clock());
        Log.Info($"cleanup: {entry.State} {value.Key} value {Scrub(value.Name)}");
        return new CleanupResult
        {
            Success = failure is null, Outcome = failure is null ? CleanupOutcome.Removed : CleanupOutcome.Failed, Entry = entry,
            Message = (failure ?? $"Removed \"{value.Name}\" from {_runValues.Location(value.Key)}. It can be put back from the removal log.")
                      + (saved ? "" : " The removal log could not be updated afterwards."),
        };
    }

    // ---- Helpers -----------------------------------------------------------------------------------------

    /// <summary>True when the path is in this account's own folders: its profile, or where its AppData, desktop or Start menu really are.</summary>
    private bool PerUser(string path)
    {
        var known = _sources.Folders;
        foreach (var shared in new[] { KnownFolder.ProgramFiles, KnownFolder.ProgramFilesX86, KnownFolder.ProgramData, KnownFolder.Public,
                     KnownFolder.CommonStartMenu, KnownFolder.PublicDesktop, KnownFolder.Windows })
        {
            if (known.Get(shared) is { } s && PathGuard.SameOrUnder(path, s)) return false;
        }
        foreach (var own in new[] { KnownFolder.Profile, KnownFolder.RoamingAppData, KnownFolder.LocalAppData, KnownFolder.LocalAppDataLow,
                     KnownFolder.UserProgramFiles, KnownFolder.Desktop, KnownFolder.StartMenu, KnownFolder.Programs, KnownFolder.Startup })
        {
            if (known.Get(own) is { } o && PathGuard.Under(path, o)) return true;
        }
        return false;
    }

    private static CleanupPreview NotAllowed(Leftover item, CleanupOutcome outcome, string reason) => new()
    {
        Allowed = false, ItemId = item.Id, Title = item.Title, Outcome = outcome, Message = reason, Path = item.Path, Registry = item.Registry,
        Evidence = item.Evidence,
    };

    private static CleanupResult Refuse(CleanupOutcome outcome, string message, bool dryRun = false, CleanupEntry? entry = null) =>
        new() { Success = false, Outcome = outcome, Message = message, DryRun = dryRun, Entry = entry };

    /// <summary>
    /// A path or name made fit for the log, which never holds account names: this profile folder becomes
    /// %USERPROFILE%, any other <c>X:\Users\name</c> too, and this account's name %USERNAME%.
    /// </summary>
    public static string Scrub(string text) => Scrub(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);

    public static string Scrub(string text, string profile, string user)
    {
        if (profile.Length > 3) text = text.Replace(profile.TrimEnd('\\'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        text = OtherProfile().Replace(text, "%USERPROFILE%");
        if (user.Length <= 2) return text;
        // The marker just written is left alone: an account called "User", "Profile" or "File" would otherwise
        // be found inside "%USERPROFILE%" and turn it into "%%USERNAME%PROFILE%".
        const string Marker = "%USERPROFILE%";
        return string.Join(Marker, text.Split(Marker).Select(piece => piece.Replace(user, "%USERNAME%", StringComparison.OrdinalIgnoreCase)));
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\""'\r\n]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex OtherProfile();
}
