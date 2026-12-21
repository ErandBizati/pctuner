using PcTuner.Core.Cleanup;

namespace PcTuner.App;

/// <summary>
/// The words of the Leftovers section, kept apart from the page so they are tested on their own. Facts only:
/// never "malicious", "virus", "junk", "bloat" or "threat" (a test reads every string here).
/// </summary>
public static class LeftoverText
{
    /// <summary>What "Look for leftovers" reads, said before anything runs.</summary>
    public const string WhatItReads =
        "It reads the installed programs, program folders, services, scheduled tasks, start-up entries and shortcuts, and which programs are running, then lists what programs no longer installed seem to have left behind. It takes about 5 seconds and changes nothing.";

    /// <summary>The one line under a group that starts folded.</summary>
    public const string FoldedNote =
        "Saved games and settings of programs that are no longer installed. Keep these if you might play or use the program again.";

    public const string RecycleBinNote = "It goes to the Recycle Bin and can be restored from there.";

    public const string MapGoneNote = "Moved to the Recycle Bin. The map is a copy of the drive as it was scanned: scan again to refresh it.";

    public static string Kind(LeftoverKind kind) => kind switch
    {
        LeftoverKind.ProgramFolder => "Folder",
        LeftoverKind.BrokenUninstallEntry => "Uninstall entry",
        LeftoverKind.Service => "Service",
        LeftoverKind.ScheduledTask => "Scheduled task",
        LeftoverKind.StartupEntry => "Start-up entry",
        LeftoverKind.Shortcut => "Shortcut",
        LeftoverKind.Process => "Running program",
        LeftoverKind.InstalledProgram => "Installed app",
        LeftoverKind.DriveMapItem => "File or folder",
        _ => kind.ToString(),
    };

    public static string Confidence(Confidence confidence) => confidence == Core.Cleanup.Confidence.Strong ? "Clear signs" : "Possible";

    /// <summary>What can be done, short, for the list's column.</summary>
    public static string ActionShort(Leftover item) => item.Action switch
    {
        LeftoverAction.Recycle => "Recycle Bin",
        LeftoverAction.RemoveRunValue => "Remove entry",
        LeftoverAction.ManualStep => item.NeedsAdministrator ? "Administrator" : "Steps for you",
        _ => "Nothing to do",
    };

    /// <summary>What can be done, as a sentence, for the side panel.</summary>
    public static string ActionLong(Leftover item) => item.Action switch
    {
        LeftoverAction.Recycle => "PcTuner can move it to the Recycle Bin, after you look at what would happen.",
        LeftoverAction.RemoveRunValue => "PcTuner can remove this start-up entry. The removal log keeps it, so it can be put back.",
        LeftoverAction.ManualStep => item.NeedsAdministrator
            ? "Only an administrator can remove it; PcTuner never uses administrator rights. The steps are below."
            : "PcTuner does not do this itself; the steps are below.",
        _ => "Nothing to do here; the reason is below.",
    };

    /// <summary>"at least 1.2 GB", "340 MB", or "" when not measured.</summary>
    public static string Size(Leftover item) => item.SizeBytes is { } b ? (item.SizeIsLowerBound ? "at least " : "") + StorageText.Size(b) : "";

    /// <summary>"2 years ago", or "" when not known.</summary>
    public static string LastChange(Leftover item, DateTime nowUtc) => item.LastChangeUtc is { } t ? StorageText.Age(t, nowUtc) : "";

    /// <summary>"12 items  ·  3.4 GB" for a group's heading ("at least" when any size is a lower bound).</summary>
    public static string GroupSummary(LeftoverGroupView group)
    {
        string count = group.Items.Count == 1 ? "1 item" : $"{group.Items.Count:N0} items";
        return group.Bytes > 0 ? $"{count}  ·  {(group.AnyLowerBound ? "at least " : "")}{StorageText.Size(group.Bytes)}" : count;
    }

    /// <summary>Whether the side panel offers Windows' Installed apps: uninstall entries, installed programs, and steps that name it.</summary>
    public static bool OffersInstalledApps(Leftover item) =>
        item.Kind is LeftoverKind.BrokenUninstallEntry or LeftoverKind.InstalledProgram
        || item.ManualStep.Contains(CleanupEngine.InstalledAppsUri, StringComparison.OrdinalIgnoreCase)
        || item.ManualStep.Contains("Installed apps", StringComparison.OrdinalIgnoreCase);

    /// <summary>The first press's button: "Move to Recycle Bin…" or "Remove this start-up entry…"; empty when nothing is offered.</summary>
    public static string FirstPress(Leftover item) => item.Action switch
    {
        LeftoverAction.Recycle => "Move to Recycle Bin…",
        LeftoverAction.RemoveRunValue => "Remove this start-up entry…",
        _ => "",
    };

    /// <summary>The heading of an outcome, for every <see cref="CleanupOutcome"/>.</summary>
    public static string OutcomeTitle(CleanupOutcome outcome, bool runValue = false) => outcome switch
    {
        CleanupOutcome.WouldRemove => runValue ? "Ready to remove" : "Ready to move",
        CleanupOutcome.Removed => runValue ? "Removed from start-up" : "Moved to the Recycle Bin",
        CleanupOutcome.PartlyRemoved => "Only part of it moved",
        CleanupOutcome.WouldPutBack => "Ready to put back",
        CleanupOutcome.PutBack => "Put back",
        CleanupOutcome.ManualOnly => "A step for you or an administrator",
        CleanupOutcome.NotPreviewed => "Look at it first",
        CleanupOutcome.ChangedSincePreview => "It changed since you looked",
        CleanupOutcome.Refused => "PcTuner leaves this one",
        CleanupOutcome.JournalUnavailable => "The removal log is not available",
        CleanupOutcome.Failed => "Windows did not remove it",
        CleanupOutcome.UnknownEntry => "Not in the removal log",
        CleanupOutcome.NothingToPutBack => "Nothing to put back",
        CleanupOutcome.AlreadyThere => "It is there again",
        CleanupOutcome.RemovedPermanently => "Removed permanently",
        CleanupOutcome.Busy => "Another removal is still running",
        _ => outcome.ToString(),
    };

    /// <summary>The sentence under an outcome's heading: the engine's own message, led by what the heading alone does not say.</summary>
    public static string OutcomeDetail(CleanupOutcome outcome, string message) => outcome switch
    {
        CleanupOutcome.RemovedPermanently => "Windows removed it permanently because you agreed to its question, so it is not in the Recycle Bin. " + message,
        CleanupOutcome.Busy => "Windows may be asking a question in its own window. " + message,
        CleanupOutcome.PartlyRemoved => message + " Look at it again before trying once more.",
        _ => message,
    };

    /// <summary>True when the item is gone from where it was, so its row leaves the list.</summary>
    public static bool Gone(CleanupOutcome outcome) => outcome is CleanupOutcome.Removed or CleanupOutcome.RemovedPermanently;

    /// <summary>Whether the outcome is good news (calm colour) or not (warning colour).</summary>
    public static bool Good(CleanupOutcome outcome) => outcome is CleanupOutcome.WouldRemove or CleanupOutcome.Removed or CleanupOutcome.WouldPutBack or CleanupOutcome.PutBack;

    /// <summary>One line of the history: "14 Dec 21:03  ·  Moved to the Recycle Bin".</summary>
    public static string HistoryState(CleanupEntry entry) => entry.State switch
    {
        CleanupState.Done when entry.Permanent => "Removed permanently",
        CleanupState.Done => entry.Action == LeftoverAction.RemoveRunValue ? "Removed from start-up" : "Moved to the Recycle Bin",
        CleanupState.Partly => "Only part of it moved",
        CleanupState.Failed => "Not removed",
        CleanupState.Interrupted => "Interrupted",
        CleanupState.PutBack => "Put back",
        _ => "Pending",
    };

    /// <summary>Per-group counts for the log: names and numbers only, never a path or a title.</summary>
    public static string ForLog(IReadOnlyList<LeftoverGroupView> groups, LeftoverReport report) =>
        $"{report.Items.Count} items in {report.Elapsed.TotalSeconds:0.0} s{(report.Cancelled ? " (cancelled)" : "")}{(report.StoppedAtTimeLimit ? " (time limit)" : "")}: "
        + string.Join("; ", groups.Select(g => $"{g.Name} {g.Items.Count}"))
        + $"; {report.Items.Count(i => i.Action == LeftoverAction.Recycle)} offered for the Recycle Bin, {report.Items.Count(i => i.Action == LeftoverAction.RemoveRunValue)} start-up values, {report.Notes.Count} notes";
}

/// <summary>One heading of the list: its items in order, their total size, and whether it starts folded.</summary>
public sealed record LeftoverGroupView(string Name, IReadOnlyList<Leftover> Items, long Bytes, bool AnyLowerBound, bool FoldedByDefault);

public static class LeftoverList
{
    /// <summary>
    /// The items under their headings, in the order <see cref="LeftoverGroup.All"/> gives (an unknown heading
    /// last); within one, clear signs first, then largest, then by title. Empty headings are left out.
    /// </summary>
    public static List<LeftoverGroupView> Group(IEnumerable<Leftover> items)
    {
        var order = LeftoverGroup.All;
        return [.. items
            .GroupBy(i => i.Group.Length > 0 ? i.Group : LeftoverGroup.ProgramFolders)
            .OrderBy(g => order.IndexOf(g.Key) is var at && at >= 0 ? at : int.MaxValue)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var sorted = g.OrderByDescending(i => i.Confidence).ThenByDescending(i => i.SizeBytes ?? -1).ThenBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                return new LeftoverGroupView(g.Key, sorted, sorted.Sum(i => i.SizeBytes ?? 0), sorted.Any(i => i.SizeIsLowerBound), LeftoverGroup.FoldedByDefault(g.Key));
            })];
    }

    private static int IndexOf(this IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == value) return i;
        return -1;
    }
}

public enum PressState
{
    /// <summary>Nothing asked yet for the item on screen.</summary>
    Idle,
    /// <summary>The first press is running.</summary>
    Previewing,
    /// <summary>The first press is back: what would happen is shown, with "Move it" when allowed.</summary>
    Previewed,
    /// <summary>The second press is running ("checking again…").</summary>
    Removing,
    /// <summary>The outcome is shown.</summary>
    Done,
}

/// <summary>
/// The two presses for one item at a time: first press (a preview that writes nothing), then, only when the
/// preview allowed it, the second press. An answer that comes back for an item no longer on screen is dropped,
/// and nothing else can start while the second press runs.
/// </summary>
public sealed class TwoPress
{
    public string? Key { get; private set; }
    public PressState State { get; private set; } = PressState.Idle;
    public CleanupPreview? Preview { get; private set; }
    public CleanupResult? Result { get; private set; }

    /// <summary>The second press is running: picking another item or starting again waits for it.</summary>
    public bool Locked => State == PressState.Removing;

    /// <summary>Whether "Move it" may be pressed.</summary>
    public bool CanRemove => State == PressState.Previewed && Preview is { Allowed: true };

    /// <summary>Another item is on screen: what was shown is dropped. False while a removal is running.</summary>
    public bool Show(string? key)
    {
        if (Locked) return false;
        if (key != Key)
        {
            Key = key;
            Clear();
        }
        return true;
    }

    /// <summary>The first press, for the item on screen. False when it cannot start now.</summary>
    public bool BeginPreview(string key)
    {
        if (Locked || State == PressState.Previewing) return false;
        Key = key;
        Preview = null;
        Result = null;
        State = PressState.Previewing;
        return true;
    }

    /// <summary>The first press's answer. Dropped when another item came on screen meanwhile.</summary>
    public bool Previewed(string key, CleanupPreview preview)
    {
        if (key != Key || State != PressState.Previewing) return false;
        Preview = preview;
        State = PressState.Previewed;
        return true;
    }

    /// <summary>The second press. Only after a preview that allowed it.</summary>
    public bool BeginRemove()
    {
        if (!CanRemove) return false;
        State = PressState.Removing;
        return true;
    }

    /// <summary>The second press's answer. Always taken: it says what happened to something real.</summary>
    public void Finished(CleanupResult result)
    {
        Result = result;
        State = PressState.Done;
    }

    /// <summary>"Keep it": back to the item, nothing done.</summary>
    public void Keep()
    {
        if (!Locked) Clear();
    }

    private void Clear()
    {
        Preview = null;
        Result = null;
        State = PressState.Idle;
    }
}
