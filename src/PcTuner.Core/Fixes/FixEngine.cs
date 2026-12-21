namespace PcTuner.Core.Fixes;

/// <summary>
/// Previews, applies and undoes the catalog's fixes. Nothing here runs on its own: the dashboard calls
/// <see cref="Propose"/> to show what would change, and <see cref="Apply"/> only when the user presses the
/// button for one fix.
///
/// The order of work for a change is fixed, and each stage is a reason to stop:
///   1. the fix must have been previewed, and the PC must still look the way the preview said;
///   2. the journal entry, with every before-value, must be saved (no log, no change);
///   3. each setting is read once more, written, and read back; the first surprise stops the run and
///      whatever was already written is put back.
/// Every refusal is a <see cref="FixResult"/> with a plain message. Safe to call from any thread.
/// </summary>
public sealed class FixEngine
{
    private sealed record PlannedStep(FixStepSpec Spec, SettingValue Before, SettingValue After)
    {
        public string Line => $"{Spec.Location}: {Before.Display()} -> {After.Display()}";
        public string UndoLine => $"{Spec.Location}: {After.Display()} -> {Before.Display()}";
    }

    private sealed record Plan(List<PlannedStep> Steps, NotApplicableReason Reason, string ReasonText);

    private readonly object _gate = new();
    private readonly IFixTarget _target;
    private readonly FixJournal _journal;
    private readonly Func<DateTimeOffset> _clock;
    private readonly FixCatalog _catalog;

    // What the last preview showed for each fix. Apply compares against it, so that what gets written is
    // what the user was shown, not what the PC happens to hold a minute later.
    private readonly Dictionary<string, List<string>> _previewed = new(StringComparer.Ordinal);

    /// <param name="catalog">The fixes on offer; the built-in catalog when omitted. Tests pass their own.</param>
    public FixEngine(IFixTarget target, FixJournal journal, Func<DateTimeOffset>? clock = null, FixCatalog? catalog = null)
    {
        _target = target;
        _journal = journal;
        _clock = clock ?? (() => DateTimeOffset.Now);
        _catalog = catalog ?? FixCatalog.Default;
    }

    public FixCatalog Catalog => _catalog;

    /// <summary>Every change made so far, newest first, including failed and interrupted ones.</summary>
    public IReadOnlyList<JournalEntry> History => _journal.Entries;

    /// <summary>Reads the PC and says, for every catalog entry, what would change. Writes nothing.</summary>
    public IReadOnlyList<FixProposal> Propose()
    {
        lock (_gate)
        {
            _previewed.Clear();
            var proposals = new List<FixProposal>();
            foreach (var fix in _catalog.Fixes)
            {
                var plan = MakePlan(fix);
                if (!fix.AdviceOnly) _previewed[fix.Id] = [.. plan.Steps.Select(s => s.Line)]; // empty: previewed, nothing to do
                proposals.Add(new FixProposal
                {
                    Fix = fix,
                    Applicable = plan.Reason == NotApplicableReason.None,
                    Reason = plan.Reason,
                    ReasonText = plan.ReasonText,
                    Steps = [.. plan.Steps.Select(s => s.Line)],
                    UndoSteps = [.. Enumerable.Reverse(plan.Steps).Select(s => s.UndoLine)],
                    Observed = Observe(fix),
                    Note = plan.Reason == NotApplicableReason.None && _target.IsElevated
                           && plan.Steps.Exists(s => s.Spec.Kind == FixStepKind.UserRegistryValue)
                        ? "PcTuner is running as administrator. This changes a per-user setting of the account PcTuner runs as, which may not be the account that is signed in."
                        : "",
                });
            }
            return proposals;
        }
    }

    /// <summary>
    /// Makes one fix's changes. With <paramref name="dryRun"/> it goes through every check and reports what
    /// it would write, but touches neither the PC nor the journal.
    /// </summary>
    public FixResult Apply(string fixId, bool dryRun = false)
    {
        lock (_gate)
        {
            if (_catalog.Find(fixId) is not { } fix)
                return Refuse(FixOutcome.UnknownFix, $"There is no fix called \"{fixId}\".", dryRun);
            if (fix.AdviceOnly || fix.Steps.Count == 0)
                return Refuse(FixOutcome.AdviceOnly, $"\"{fix.Title}\" is advice: PcTuner does not change it for you. The steps to do it yourself are listed with it.", dryRun);
            if (JournalProblem(dryRun) is { } problem) return problem;
            if (!_previewed.TryGetValue(fix.Id, out var shown))
                return Refuse(FixOutcome.NotPreviewed, $"\"{fix.Title}\" has not been previewed since the last change. Look at what it would change first.", dryRun);

            var plan = MakePlan(fix);
            var lines = plan.Steps.Select(s => s.Line).ToList();
            if (shown.Count == 0 && lines.Count == 0)
                return Refuse(FixOutcome.NotApplicable, $"There is nothing for \"{fix.Title}\" to change. {plan.ReasonText}", dryRun);
            if (plan.Reason != NotApplicableReason.None || !lines.SequenceEqual(shown))
            {
                _previewed.Remove(fix.Id);
                string before = shown.Count > 0 ? string.Join("; ", shown) : "nothing to change";
                string now = plan.Reason != NotApplicableReason.None ? plan.ReasonText : string.Join("; ", lines);
                return Refuse(FixOutcome.ChangedSincePreview,
                    $"The PC no longer looks the way the preview showed, so nothing was changed. Look at the preview again. Preview: {before}. Now: {now}",
                    dryRun, lines);
            }

            if (dryRun)
                return new FixResult
                {
                    Success = true, Outcome = FixOutcome.WouldApply, DryRun = true, Steps = lines,
                    Message = $"Dry run: \"{fix.Title}\" would make {Count(lines.Count, "change")}. Nothing was written.",
                };

            // Write-ahead: the before-values are on disk before anything is touched.
            var entry = new JournalEntry
            {
                Id = Guid.NewGuid().ToString("N"), FixId = fix.Id, Title = fix.Title, Time = _clock(),
                State = JournalState.Pending,
                Steps = [.. plan.Steps.Select(s => new JournalStep
                {
                    Kind = s.Spec.Kind, Key = s.Spec.Key, Name = s.Spec.Name, Before = s.Before, After = s.After,
                })],
            };
            if (!_journal.Add(entry, _clock()))
                return Refuse(FixOutcome.JournalUnavailable,
                    $"The log of changes ({_journal.Path}) could not be saved, so nothing was changed. PcTuner only changes what it can write down first.", dryRun);

            _previewed.Remove(fix.Id); // one preview, one apply
            string? failure = null;
            foreach (var step in entry.Steps)
            {
                failure = WriteStep(step);
                if (failure is not null) break;
            }

            if (failure is null)
            {
                entry.State = JournalState.Applied;
                bool saved = _journal.Update(_clock());
                Log.Info($"fix applied: {fix.Id} ({string.Join("; ", lines)})");
                return new FixResult
                {
                    Success = true, Outcome = FixOutcome.Applied, Steps = lines, Entry = entry,
                    Message = $"Done: {fix.Title}. {fix.HowToUndo}"
                              + (fix.NeedsRestart ? " It takes effect after a restart." : fix.NeedsSignOut ? " It takes effect after you sign out and in again." : "")
                              + (saved ? "" : " The log could not be updated afterwards; it will list this change as interrupted, and undo still works."),
                };
            }

            RollBack(entry);
            entry.State = JournalState.Failed;
            entry.Note = failure;
            _journal.Update(_clock());
            bool clean = !entry.Steps.Exists(s => s.Outcome == StepOutcome.LeftChanged);
            Log.Warn($"fix failed: {fix.Id}: {failure}");
            return new FixResult
            {
                Success = false, Outcome = FixOutcome.Failed, Entry = entry, Steps = [.. entry.Steps.Select(Describe)],
                Message = clean
                    ? $"{failure} Everything is as it was before."
                    : $"{failure} Not everything could be put back: see the steps. Undo is still available for this entry.",
            };
        }
    }

    /// <summary>
    /// Puts back what one journal entry changed. Each setting is only restored if it still holds what the
    /// fix left there; if someone has changed it since, nothing at all is touched and both values are shown.
    /// </summary>
    public FixResult Undo(string journalEntryId, bool dryRun = false)
    {
        lock (_gate)
        {
            if (_journal.Find(journalEntryId) is not { } entry)
                return Refuse(FixOutcome.UnknownEntry, "That entry is not in the log of changes.", dryRun);
            if (JournalProblem(dryRun) is { } problem) return problem;
            if (entry.State == JournalState.Undone)
                return Refuse(FixOutcome.AlreadyUndone, $"\"{entry.Title}\" was already undone on {entry.UndoneAt:yyyy-MM-dd HH:mm}.", dryRun, entry: entry);

            // After a failure only the steps that could not be put back are still open.
            var open = entry.State == JournalState.Failed
                ? entry.Steps.Where(s => s.Outcome == StepOutcome.LeftChanged).ToList()
                : [.. entry.Steps];
            if (open.Count == 0)
                return Refuse(FixOutcome.NothingToUndo, $"\"{entry.Title}\" did not go through and everything was put back at the time, so there is nothing to undo.", dryRun, entry: entry);
            open.Reverse();

            // The log is a file anyone running as this user can edit. Before a single setting is even read,
            // every step must be one that the fix the entry names could have written.
            if (Foreign(entry, open) is { } foreign)
            {
                Log.Warn($"undo refused: entry {entry.Id} ({entry.FixId}): {foreign}");
                return Refuse(FixOutcome.NotFromCatalog,
                    $"The log entry for \"{entry.Title}\" does not match anything PcTuner could have changed, so nothing was touched. {foreign} "
                    + "The log may have been edited or damaged. If one of these settings does need putting back, set it by hand.",
                    dryRun, entry: entry);
            }

            // Look at everything before touching anything: one conflict stops the whole undo.
            var restore = new List<JournalStep>();
            var conflicts = new List<string>();
            foreach (var step in open)
            {
                SettingValue current;
                try
                {
                    current = Read(step.Kind, step.Key, step.Name);
                }
                catch (FixTargetException e)
                {
                    return Refuse(FixOutcome.Unreadable, $"{step.Location} could not be read, so nothing was changed. {e.Message}", dryRun, entry: entry);
                }

                if (current == step.After) restore.Add(step);
                else if (current != step.Before)
                    conflicts.Add($"{step.Location} is now {current.Display()}; PcTuner left it at {step.After.Display()} and it was {step.Before.Display()} before");
            }

            if (conflicts.Count > 0)
                return Refuse(FixOutcome.Conflict,
                    $"Something else has changed this since, so nothing was touched. {string.Join(". ", conflicts)}. If you want the old value back, set it by hand.",
                    dryRun, conflicts, entry);

            var lines = restore.Select(s => $"{s.Location}: {s.After.Display()} -> {s.Before.Display()}").ToList();
            if (dryRun)
                return new FixResult
                {
                    Success = true, Outcome = FixOutcome.WouldUndo, DryRun = true, Steps = lines, Entry = entry,
                    Message = lines.Count > 0
                        ? $"Dry run: undoing \"{entry.Title}\" would make {Count(lines.Count, "change")}. Nothing was written."
                        : $"Dry run: everything \"{entry.Title}\" changed is already back to what it was. Nothing would be written.",
                };

            // The same rule as for a change: prove the log can be written before touching the PC.
            if (!_journal.Update(_clock()))
                return Refuse(FixOutcome.JournalUnavailable,
                    $"The log of changes ({_journal.Path}) could not be saved, so nothing was changed.", dryRun, entry: entry);

            foreach (var step in restore)
            {
                string? failure = Restore(step);
                if (failure is null)
                {
                    step.Outcome = StepOutcome.Undone;
                    continue;
                }

                // What was restored stays restored; the rest still holds what the fix left, so trying again is safe.
                _journal.Update(_clock());
                Log.Warn($"undo failed: {entry.FixId}: {failure}");
                return new FixResult
                {
                    Success = false, Outcome = FixOutcome.Failed, Entry = entry, Steps = [.. entry.Steps.Select(Describe)],
                    Message = $"{failure} The undo stopped there; the steps show what was put back. It can be tried again.",
                };
            }

            foreach (var step in open) step.Outcome = StepOutcome.Undone;
            entry.State = JournalState.Undone;
            entry.UndoneAt = _clock();
            bool saved = _journal.Update(_clock());
            Log.Info($"fix undone: {entry.FixId} ({string.Join("; ", lines)})");
            return new FixResult
            {
                Success = true, Outcome = FixOutcome.Undone, Steps = lines, Entry = entry,
                Message = (lines.Count > 0
                              ? $"Undone: {entry.Title}. {Count(lines.Count, "setting")} put back to what {(lines.Count == 1 ? "it was" : "they were")}."
                              : $"Everything \"{entry.Title}\" changed was already back to what it was; nothing needed writing.")
                          + (saved ? "" : " The log could not be updated afterwards."),
            };
        }
    }

    /// <summary>
    /// Why an entry's steps cannot have come from this catalog, or null when every one could. A step that
    /// <see cref="Apply"/> wrote always names a setting of the fix (same kind, key and value name), was
    /// taken from one of the states that step is allowed to change, and left exactly what that step sets.
    /// Undo writes a step's before-value back, so without this check an edited log could have any value of
    /// the user's registry hive written or deleted, or any power plan switched on.
    ///
    /// The price: if a later build changes what a fix sets, entries written by the older build are refused
    /// here and have to be put back by hand. A build that changes a fix should keep the old step listed.
    /// </summary>
    private string? Foreign(JournalEntry entry, List<JournalStep> steps)
    {
        if (_catalog.Find(entry.FixId) is not { } fix || fix.AdviceOnly)
            return $"This version has no fix called \"{entry.FixId}\" that changes anything.";

        foreach (var step in steps)
        {
            if (step.Before is null || step.After is null || step.Key is null || step.Name is null)
                return "A step in it is incomplete.";

            bool known = false;
            foreach (var spec in fix.Steps)
            {
                if (spec.Kind != step.Kind) continue;
                if (spec.Kind == FixStepKind.UserRegistryValue
                    && (!SameKey(spec.Key, step.Key) || !string.Equals(spec.Name, step.Name, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (step.After != spec.SetTo || !spec.ChangeWhen.Contains(step.Before)) continue;
                known = true;
                break;
            }
            if (!known) return $"\"{fix.Title}\" never changes {step.Location} from {step.Before.Display()} to {step.After.Display()}.";
        }
        return null;

        static bool SameKey(string a, string b) => string.Equals(a.Trim('\\'), b.Trim('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private Plan MakePlan(FixDefinition fix)
    {
        if (fix.AdviceOnly || fix.Steps.Count == 0)
            return fix.NeedsElevation
                ? new Plan([], NotApplicableReason.NeedsElevation, "Needs administrator rights, which PcTuner never uses. The steps to do it yourself are listed.")
                : new Plan([], NotApplicableReason.AdviceOnly, "Advice only: PcTuner cannot change this for you. The steps to do it yourself are listed.");

        var steps = new List<PlannedStep>();
        var seen = new List<string>();
        try
        {
            foreach (var spec in fix.Steps)
            {
                var current = Read(spec.Kind, spec.Key, spec.Name);
                seen.Add($"{spec.Location} is {current.Display()}");
                if (current == spec.SetTo || !spec.ChangeWhen.Contains(current)) continue;

                if (spec.Kind == FixStepKind.PowerScheme && spec.SetTo.AsScheme is { } wanted && !_target.PowerSchemeExists(wanted))
                    return new Plan([], NotApplicableReason.NotPresent, $"This PC has no {PowerSchemes.Name(wanted)} power plan to switch to.");
                steps.Add(new PlannedStep(spec, current, spec.SetTo));
            }
        }
        catch (FixTargetException e)
        {
            return new Plan([], NotApplicableReason.Unreadable, $"The current setting could not be read, so nothing is offered. {e.Message}");
        }

        return steps.Count > 0
            ? new Plan(steps, NotApplicableReason.None, "")
            : new Plan([], NotApplicableReason.AlreadySet, $"{fix.AlreadySetText} ({string.Join("; ", seen)}.)");
    }

    private IReadOnlyList<string> Observe(FixDefinition fix)
    {
        var observed = new List<string>();
        foreach (var reading in fix.Readings)
        {
            try
            {
                observed.Add($"{reading.Label}: {reading.Location} = {_target.ReadMachineValue(reading.Key, reading.Name).Display()}");
            }
            catch (FixTargetException)
            {
                observed.Add($"{reading.Label}: {reading.Location} could not be read");
            }
        }
        return observed;
    }

    /// <summary>Re-reads, writes and reads back one step. Null when it went through; otherwise what went wrong.</summary>
    private string? WriteStep(JournalStep step)
    {
        try
        {
            var current = Read(step.Kind, step.Key, step.Name);
            if (current != step.Before)
                return $"{step.Location} changed just before it was to be written (it was {step.Before.Display()}, it is now {current.Display()}), so the fix stopped.";

            step.Outcome = StepOutcome.Written; // from here on a rollback must look at this step
            Write(step.Kind, step.Key, step.Name, step.After);

            var landed = Read(step.Kind, step.Key, step.Name);
            return landed == step.After
                ? null
                : $"{step.Location} was written but reads back as {landed.Display()} instead of {step.After.Display()}; something else may be controlling it.";
        }
        catch (FixTargetException e)
        {
            return $"{step.Location} could not be changed. {e.Message}";
        }
    }

    /// <summary>
    /// After a failed step, puts back every step that was reached, newest first. The step that failed is
    /// looked at too: a write can report failure after it has landed.
    /// </summary>
    private void RollBack(JournalEntry entry)
    {
        foreach (var step in Enumerable.Reverse(entry.Steps).Where(s => s.Outcome == StepOutcome.Written))
        {
            try
            {
                var current = Read(step.Kind, step.Key, step.Name);
                if (current == step.Before) step.Outcome = StepOutcome.RolledBack;
                else if (current != step.After) step.Outcome = StepOutcome.LeftChanged; // not ours to overwrite
                else step.Outcome = Restore(step) is null ? StepOutcome.RolledBack : StepOutcome.LeftChanged;
            }
            catch (FixTargetException)
            {
                step.Outcome = StepOutcome.LeftChanged;
            }
        }
    }

    /// <summary>Writes a step's before-value (deleting the value if there was none) and reads it back.</summary>
    private string? Restore(JournalStep step)
    {
        try
        {
            Write(step.Kind, step.Key, step.Name, step.Before);
            var landed = Read(step.Kind, step.Key, step.Name);
            return landed == step.Before
                ? null
                : $"{step.Location} was put back but reads as {landed.Display()} instead of {step.Before.Display()}.";
        }
        catch (FixTargetException e)
        {
            return $"{step.Location} could not be put back to {step.Before.Display()}. {e.Message}";
        }
    }

    private SettingValue Read(FixStepKind kind, string key, string name) => kind == FixStepKind.PowerScheme
        ? SettingValue.Scheme(_target.GetActivePowerScheme())
        : _target.ReadUserValue(key, name);

    private void Write(FixStepKind kind, string key, string name, SettingValue value)
    {
        if (kind == FixStepKind.PowerScheme)
        {
            _target.SetActivePowerScheme(value.AsScheme ?? throw new FixTargetException("The power plan to switch to is not a plan identifier."));
            return;
        }

        switch (value.Kind)
        {
            case SettingKind.Missing: _target.DeleteUserValue(key, name); break;
            case SettingKind.Dword or SettingKind.Text: _target.WriteUserValue(key, name, value); break;
            default: throw new FixTargetException($"A value of kind {value.Kind} cannot be written back exactly.");
        }
    }

    private FixResult? JournalProblem(bool dryRun)
    {
        if (_journal.Newer)
            return Refuse(FixOutcome.NewerBuild,
                $"The log of changes ({_journal.Path}) was written by a newer version of PcTuner. This version leaves it alone, and without a log it changes nothing. Use the newer version.", dryRun);
        return _journal.CanSave
            ? null
            : Refuse(FixOutcome.JournalUnavailable,
                $"The log of changes ({_journal.Path}) could not be opened, so nothing was changed. PcTuner only changes what it can write down first.", dryRun);
    }

    private static FixResult Refuse(FixOutcome outcome, string message, bool dryRun, IReadOnlyList<string>? steps = null, JournalEntry? entry = null) =>
        new() { Success = false, Outcome = outcome, Message = message, DryRun = dryRun, Steps = steps ?? [], Entry = entry };

    private static string Describe(JournalStep step) => step.Outcome switch
    {
        StepOutcome.NotWritten => $"{step.Location}: not touched, still {step.Before.Display()}",
        StepOutcome.RolledBack => $"{step.Location}: back at {step.Before.Display()}",
        StepOutcome.LeftChanged => $"{step.Location}: STILL CHANGED, could not be put back to {step.Before.Display()}",
        StepOutcome.Undone => $"{step.Location}: put back to {step.Before.Display()}",
        _ => $"{step.Location}: {step.Before.Display()} -> {step.After.Display()}",
    };

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
}
