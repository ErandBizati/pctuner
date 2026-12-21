namespace PcTuner.Core.Fixes;

/// <summary>
/// One entry of the catalog: something PcTuner can change for the user, or something it can only explain.
/// The wording rule is the same as for findings: say what changes, what was measured and by whom, when it
/// does not help, and how to put it back. No promises of frame rate.
/// </summary>
public sealed record FixDefinition
{
    public required string Id { get; init; }
    public required string Title { get; init; }

    /// <summary>What it changes, in plain words.</summary>
    public required string What { get; init; }

    /// <summary>The benefit as the research states it: who measured what, when, with the note's own caveats.</summary>
    public required string Why { get; init; }

    /// <summary>The cases in which it does nothing, or the wrong thing.</summary>
    public required string WhenItDoesNotHelp { get; init; }

    public required string Risk { get; init; }

    /// <summary>How it is put back, in words; the exact steps come with the proposal.</summary>
    public required string HowToUndo { get; init; }

    /// <summary>The research note, and section, this entry was written from.</summary>
    public required string Source { get; init; }

    /// <summary>True when putting the previous value back restores the PC exactly.</summary>
    public bool Reversible { get; init; }
    public bool NeedsRestart { get; init; }
    public bool NeedsSignOut { get; init; }

    /// <summary>The change needs administrator rights. This build has no elevated path, so such an entry is always advice.</summary>
    public bool NeedsElevation { get; init; }

    /// <summary>PcTuner will not make this change itself; <see cref="ManualSteps"/> says how the user can.</summary>
    public bool AdviceOnly { get; init; }
    public IReadOnlyList<string> ManualSteps { get; init; } = [];

    /// <summary>What an applicable fix writes. Empty for advice.</summary>
    public IReadOnlyList<FixStepSpec> Steps { get; init; } = [];

    /// <summary>Values read (never written) to show the current state beside the entry.</summary>
    public IReadOnlyList<FixReading> Readings { get; init; } = [];

    /// <summary>What the proposal says when no step has anything to change.</summary>
    public string AlreadySetText { get; init; } = "Already set.";
}

public enum FixStepKind
{
    /// <summary>One value under HKEY_CURRENT_USER.</summary>
    UserRegistryValue,
    /// <summary>The active power plan.</summary>
    PowerScheme,
}

/// <summary>
/// One setting a fix changes: where it is, the states in which the fix touches it, and what it is set to.
/// Declared as data so that the preview, the write, the undo and the catalog tests all read the same thing.
/// A step is only ever taken from one of the listed states; any other state is left alone, because it was
/// not what the research describes and may be deliberate.
/// </summary>
public sealed record FixStepSpec
{
    public required FixStepKind Kind { get; init; }
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public required IReadOnlyList<SettingValue> ChangeWhen { get; init; }
    public required SettingValue SetTo { get; init; }

    /// <summary>How the setting is named in a preview line.</summary>
    public string Location => Kind == FixStepKind.PowerScheme ? "Active power plan" : $@"HKCU\{Key.Trim('\\')}\{Name}";

    public static FixStepSpec UserDword(string key, string name, uint from, uint to) => new()
    {
        Kind = FixStepKind.UserRegistryValue, Key = key, Name = name,
        ChangeWhen = [SettingValue.Dword(from)], SetTo = SettingValue.Dword(to),
    };

    public static FixStepSpec Plan(Guid from, Guid to) => new()
    {
        Kind = FixStepKind.PowerScheme,
        ChangeWhen = [SettingValue.Scheme(from)], SetTo = SettingValue.Scheme(to),
    };
}

/// <summary>A machine-hive value shown for context, e.g. beside advice about a setting only an administrator can change.</summary>
public sealed record FixReading(string Label, string Key, string Name)
{
    public string Location => $@"HKLM\{Key.Trim('\\')}\{Name}";
}

/// <summary>
/// A popular tweak PcTuner will not do, with the research's reason, so the screen can show "things PcTuner
/// will not do, and why" instead of leaving people to wonder whether it was overlooked.
/// </summary>
public sealed record RejectedLever(string Id, string Title, string Reason, string Source);

public enum NotApplicableReason
{
    None,
    /// <summary>Every setting the fix changes is already where the fix would put it, or in a state it does not touch.</summary>
    AlreadySet,
    /// <summary>What the fix switches to, or changes, does not exist on this PC.</summary>
    NotPresent,
    /// <summary>It needs administrator rights, which this build never uses.</summary>
    NeedsElevation,
    /// <summary>Advice by design: a BIOS setting, a Settings page, a cable.</summary>
    AdviceOnly,
    /// <summary>The current state could not be read, so nothing is offered.</summary>
    Unreadable,
}

/// <summary>What the screen shows before anything happens.</summary>
public sealed record FixProposal
{
    public required FixDefinition Fix { get; init; }
    public bool Applicable { get; init; }
    public NotApplicableReason Reason { get; init; }

    /// <summary>Why it is not applicable, in a sentence; empty when it is.</summary>
    public string ReasonText { get; init; } = "";

    /// <summary>Each change as <c>where: before -> after</c>.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>The same settings as <c>where: after -> before</c>, in the order undo would take them.</summary>
    public IReadOnlyList<string> UndoSteps { get; init; } = [];

    /// <summary>Current values read for context, as <c>label: where = value</c>.</summary>
    public IReadOnlyList<string> Observed { get; init; } = [];

    /// <summary>Something the user should know first, e.g. that PcTuner is running as administrator.</summary>
    public string Note { get; init; } = "";
}

public enum FixOutcome
{
    Applied,
    Undone,
    /// <summary>A dry run: this is what would have been written.</summary>
    WouldApply,
    WouldUndo,

    // Refusals. None of them has changed anything.
    UnknownFix,
    UnknownEntry,
    AdviceOnly,
    /// <summary>Apply was called for a fix whose current preview the user has not been shown.</summary>
    NotPreviewed,
    NotApplicable,
    /// <summary>A value is no longer what the preview showed.</summary>
    ChangedSincePreview,
    /// <summary>The journal could not be saved or read: no log, no change.</summary>
    JournalUnavailable,
    /// <summary>fixes.json was written by a newer build and is left alone.</summary>
    NewerBuild,
    /// <summary>A value is neither what the fix left nor what was there before: someone changed it since.</summary>
    Conflict,
    AlreadyUndone,
    NothingToUndo,
    Unreadable,

    /// <summary>A write was refused or did not take; what had been written was put back, or the message says what was not.</summary>
    Failed,

    /// <summary>
    /// A refusal, added last so the numbers of the others stay as they were: a log entry asks for something
    /// no fix in the catalog could have done. The log was edited, or damaged, or written by a build with a
    /// different catalog. Undo acts only on what a known fix would have written; nothing was changed.
    /// </summary>
    NotFromCatalog,
}

/// <summary>
/// The answer to Apply or Undo. Always a result, never an exception: a refusal is a normal thing to show.
/// </summary>
public sealed record FixResult
{
    public bool Success { get; init; }
    public FixOutcome Outcome { get; init; }
    public bool DryRun { get; init; }

    /// <summary>One or two plain sentences for the user.</summary>
    public string Message { get; init; } = "";

    /// <summary>What was, or would be, written; for a failure, what was and was not changed.</summary>
    public IReadOnlyList<string> Steps { get; init; } = [];

    /// <summary>The journal entry this produced or acted on, if any.</summary>
    public JournalEntry? Entry { get; init; }
}
