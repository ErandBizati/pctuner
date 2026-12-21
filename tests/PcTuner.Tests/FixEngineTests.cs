using System.IO;
using PcTuner.Core.Fixes;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>
/// Everything here runs against <see cref="FakeFixTarget"/> and a journal in a temporary folder. No test
/// touches the real registry or power plan.
/// </summary>
public sealed class FixEngineTests : IDisposable
{
    private const string GameBar = @"Software\Microsoft\GameBar";
    private const string Key = @"Software\PcTunerTest";
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pctuner-fix-tests", Guid.NewGuid().ToString("N"));
    private string JournalPath => Path.Combine(_folder, "fixes.json");

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private FixEngine Engine(FakeFixTarget pc, FixCatalog? catalog = null, string? path = null) =>
        new(pc, new FixJournal(path ?? JournalPath, () => Now), () => Now, catalog);

    /// <summary>A PC with Game Mode switched off and the Power saver plan active: both built-in fixes apply.</summary>
    private static FakeFixTarget NeedsBoth()
    {
        var pc = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
        pc.SetUser(GameBar, "AutoGameModeEnabled", SettingValue.Dword(0));
        return pc;
    }

    /// <summary>One fix of three steps: a value that exists, a value that does not exist yet, and the power plan.</summary>
    private static FixCatalog ThreeSteps(string key = Key) => new(
    [
        new FixDefinition
        {
            Id = "three", Title = "Three steps", What = "w", Why = "y", WhenItDoesNotHelp = "n", Risk = "r", HowToUndo = "Undo puts it back.",
            Source = "test", Reversible = true,
            Steps =
            [
                FixStepSpec.UserDword(key, "A", from: 0, to: 1),
                new FixStepSpec { Kind = FixStepKind.UserRegistryValue, Key = key, Name = "B", ChangeWhen = [SettingValue.Missing], SetTo = SettingValue.Text("on") },
                FixStepSpec.Plan(PowerSchemes.PowerSaver, PowerSchemes.Balanced),
            ],
        },
    ]);

    private static FakeFixTarget ThreeStepPc()
    {
        var pc = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
        pc.SetUser(Key, "A", SettingValue.Dword(0)); // B does not exist
        return pc;
    }

    // ---- Preview -----------------------------------------------------------------------------------------

    [Fact]
    public void Propose_reads_only_and_shows_each_step_before_and_after_with_its_undo()
    {
        var pc = NeedsBoth();
        var proposals = Engine(pc).Propose();

        var gameMode = proposals.Single(p => p.Fix.Id == "game-mode-on");
        Assert.True(gameMode.Applicable);
        Assert.Equal([@"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled: 0 -> 1"], gameMode.Steps);
        Assert.Equal([@"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled: 1 -> 0"], gameMode.UndoSteps);

        var plan = proposals.Single(p => p.Fix.Id == "leave-power-saver");
        Assert.True(plan.Applicable);
        Assert.Equal(["Active power plan: Power saver -> Balanced"], plan.Steps);
        Assert.Equal(["Active power plan: Balanced -> Power saver"], plan.UndoSteps);

        Assert.Equal(0, pc.Writes);
        Assert.False(File.Exists(JournalPath)); // looking does not even create the log
    }

    [Fact]
    public void Advice_is_never_applicable_and_says_whether_it_needs_an_administrator()
    {
        var proposals = Engine(NeedsBoth()).Propose();

        foreach (var advice in proposals.Where(p => p.Fix.AdviceOnly))
        {
            Assert.False(advice.Applicable);
            Assert.Empty(advice.Steps);
            Assert.Equal(advice.Fix.NeedsElevation ? NotApplicableReason.NeedsElevation : NotApplicableReason.AdviceOnly, advice.Reason);
            Assert.NotEmpty(advice.ReasonText);
        }
    }

    [Theory]
    [InlineData(null)] // no value at all: the Windows default, which is on
    [InlineData(1u)]
    [InlineData(2u)]   // not a state the research describes: left alone
    public void Game_mode_is_only_offered_when_it_is_switched_off(uint? value)
    {
        var pc = new FakeFixTarget();
        pc.SetUser(GameBar, "AutoGameModeEnabled", value is { } v ? SettingValue.Dword(v) : SettingValue.Missing);

        var proposal = Engine(pc).Propose().Single(p => p.Fix.Id == "game-mode-on");

        Assert.False(proposal.Applicable);
        Assert.Equal(NotApplicableReason.AlreadySet, proposal.Reason);
        Assert.Contains("AutoGameModeEnabled is", proposal.ReasonText);
    }

    [Fact]
    public void The_plan_fix_is_not_offered_on_any_plan_but_power_saver_nor_without_a_balanced_plan()
    {
        var onHigh = new FakeFixTarget { ActiveScheme = PowerSchemes.HighPerformance };
        Assert.Equal(NotApplicableReason.AlreadySet, Engine(onHigh).Propose().Single(p => p.Fix.Id == "leave-power-saver").Reason);

        var noBalanced = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
        noBalanced.Schemes.Remove(PowerSchemes.Balanced);
        var proposal = Engine(noBalanced, path: Path.Combine(_folder, "b.json")).Propose().Single(p => p.Fix.Id == "leave-power-saver");
        Assert.False(proposal.Applicable);
        Assert.Equal(NotApplicableReason.NotPresent, proposal.Reason);
    }

    [Fact]
    public void A_setting_that_cannot_be_read_is_not_offered()
    {
        var pc = NeedsBoth();
        pc.FailReads = true;

        var proposals = Engine(pc).Propose();

        Assert.All(proposals.Where(p => !p.Fix.AdviceOnly), p => Assert.Equal(NotApplicableReason.Unreadable, p.Reason));
        Assert.Contains(proposals, p => p.Observed.Any(o => o.Contains("could not be read")));
    }

    [Fact]
    public void Advice_shows_the_current_machine_value_beside_it()
    {
        var pc = new FakeFixTarget();
        pc.SetMachine(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", SettingValue.Dword(2));

        var hags = Engine(pc).Propose().Single(p => p.Fix.Id == "hags-vram");

        Assert.Contains(hags.Observed, o => o.EndsWith(@"HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers\HwSchMode = 2"));
    }

    [Fact]
    public void Running_as_administrator_is_pointed_out_for_per_user_settings()
    {
        var pc = NeedsBoth();
        pc.IsElevated = true;

        var proposals = Engine(pc).Propose();

        Assert.Contains("administrator", proposals.Single(p => p.Fix.Id == "game-mode-on").Note);
        Assert.Equal("", proposals.Single(p => p.Fix.Id == "leave-power-saver").Note);
    }

    // ---- Apply and undo ----------------------------------------------------------------------------------

    [Fact]
    public void Apply_then_undo_returns_the_pc_to_exactly_where_it_started_including_a_value_that_did_not_exist()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var applied = engine.Apply("three");

        Assert.True(applied.Success, applied.Message);
        Assert.Equal(FixOutcome.Applied, applied.Outcome);
        Assert.Equal(SettingValue.Dword(1), pc.User(Key, "A"));
        Assert.Equal(SettingValue.Text("on"), pc.User(Key, "B"));
        Assert.Equal(PowerSchemes.Balanced, pc.ActiveScheme);
        var entry = Assert.Single(engine.History);
        Assert.Equal(JournalState.Applied, entry.State);
        Assert.Equal(SettingValue.Missing, entry.Steps[1].Before);

        var undone = engine.Undo(entry.Id);

        Assert.True(undone.Success, undone.Message);
        Assert.Equal(FixOutcome.Undone, undone.Outcome);
        Assert.Equal(start, pc.Snapshot());
        Assert.Contains($@"delete HKCU\{Key}\B", pc.Calls); // "did not exist" is restored by deleting, not by writing a guess
        Assert.Equal(JournalState.Undone, entry.State);
        Assert.Equal(Now, entry.UndoneAt);
    }

    [Fact]
    public void Both_built_in_fixes_apply_and_undo_cleanly()
    {
        var pc = NeedsBoth();
        string start = pc.Snapshot();
        var engine = Engine(pc);

        foreach (string id in new[] { "game-mode-on", "leave-power-saver" })
        {
            engine.Propose();
            Assert.True(engine.Apply(id).Success);
        }
        Assert.Equal(SettingValue.Dword(1), pc.User(GameBar, "AutoGameModeEnabled"));
        Assert.Equal(PowerSchemes.Balanced, pc.ActiveScheme);

        foreach (var entry in engine.History) Assert.True(engine.Undo(entry.Id).Success);
        Assert.Equal(start, pc.Snapshot());
    }

    [Fact]
    public void Undo_goes_back_to_the_plan_that_was_active_not_to_a_fixed_one()
    {
        // The fix only starts from Power saver, so a custom catalog stands in for "whatever was active".
        var custom = Guid.NewGuid();
        var pc = new FakeFixTarget { ActiveScheme = custom };
        pc.Schemes.Add(custom);
        var catalog = new FixCatalog([new FixDefinition
        {
            Id = "p", Title = "p", What = "w", Why = "y", WhenItDoesNotHelp = "n", Risk = "r", HowToUndo = "u", Source = "test", Reversible = true,
            Steps = [FixStepSpec.Plan(custom, PowerSchemes.Balanced)],
        }]);
        var engine = Engine(pc, catalog);
        engine.Propose();
        engine.Apply("p");

        engine.Undo(engine.History[0].Id);

        Assert.Equal(custom, pc.ActiveScheme);
    }

    [Fact]
    public void A_dry_run_writes_nothing_to_the_pc_or_the_log_and_says_what_it_would_do()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var dry = engine.Apply("three", dryRun: true);

        Assert.True(dry.Success);
        Assert.True(dry.DryRun);
        Assert.Equal(FixOutcome.WouldApply, dry.Outcome);
        Assert.Equal(3, dry.Steps.Count);
        Assert.Equal($@"HKCU\{Key}\B: (not set) -> ""on""", dry.Steps[1]);
        Assert.Equal(0, pc.Writes);
        Assert.Equal(start, pc.Snapshot());
        Assert.False(File.Exists(JournalPath));
        Assert.Empty(engine.History);

        // The preview is still good, so the real thing can follow; and undo has a dry run too.
        Assert.True(engine.Apply("three").Success);
        byte[] log = File.ReadAllBytes(JournalPath);
        int writes = pc.Writes;

        var dryUndo = engine.Undo(engine.History[0].Id, dryRun: true);

        Assert.Equal(FixOutcome.WouldUndo, dryUndo.Outcome);
        Assert.Equal("Active power plan: Balanced -> Power saver", dryUndo.Steps[0]); // newest step first
        Assert.Equal(writes, pc.Writes);
        Assert.Equal(log, File.ReadAllBytes(JournalPath));
        Assert.Equal(JournalState.Applied, engine.History[0].State);
    }

    // ---- Refusals: each is a result with a message, and none changes anything ------------------------------

    [Fact]
    public void Apply_refuses_advice_an_unknown_fix_and_a_fix_that_was_not_previewed()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);

        Assert.Equal(FixOutcome.NotPreviewed, engine.Apply("game-mode-on").Outcome);
        engine.Propose();
        Assert.Equal(FixOutcome.AdviceOnly, engine.Apply("memory-profile").Outcome);
        Assert.Equal(FixOutcome.UnknownFix, engine.Apply("no-such-fix").Outcome);
        Assert.Equal(FixOutcome.UnknownEntry, engine.Undo("no-such-entry").Outcome);

        Assert.Equal(0, pc.Writes);
        Assert.Empty(engine.History);
        Assert.All(new[] { engine.Apply("memory-profile"), engine.Apply("no-such-fix") }, r =>
        {
            Assert.False(r.Success);
            Assert.NotEmpty(r.Message);
        });
    }

    [Fact]
    public void Apply_refuses_a_fix_that_has_nothing_to_change_and_one_that_only_became_applicable_after_the_preview()
    {
        var pc = new FakeFixTarget(); // Balanced, Game Mode at its default
        var engine = Engine(pc);
        engine.Propose();

        var nothing = engine.Apply("leave-power-saver");
        Assert.Equal(FixOutcome.NotApplicable, nothing.Outcome);
        Assert.Contains("Power saver plan is not active", nothing.Message);

        pc.ActiveScheme = PowerSchemes.PowerSaver; // now it would apply, but the user has not seen that preview
        Assert.Equal(FixOutcome.ChangedSincePreview, engine.Apply("leave-power-saver").Outcome);
        Assert.Equal(0, pc.Writes);
        Assert.Empty(engine.History);
    }

    [Fact]
    public void One_preview_allows_one_apply()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();
        Assert.True(engine.Apply("game-mode-on").Success);

        Assert.Equal(FixOutcome.NotPreviewed, engine.Apply("game-mode-on").Outcome);
        Assert.Equal(1, pc.Writes);
    }

    [Fact]
    public void Apply_refuses_when_the_value_is_no_longer_what_the_preview_showed()
    {
        var pc = ThreeStepPc();
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();
        pc.SetUser(Key, "B", SettingValue.Text("someone else")); // step B would no longer be taken

        var result = engine.Apply("three");

        Assert.False(result.Success);
        Assert.Equal(FixOutcome.ChangedSincePreview, result.Outcome);
        Assert.Contains("Preview:", result.Message);
        Assert.Equal(0, pc.Writes);
        Assert.Empty(engine.History);
    }

    [Fact]
    public void Apply_refuses_when_the_fix_stopped_applying_after_the_preview()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();
        pc.SetUser(GameBar, "AutoGameModeEnabled", SettingValue.Dword(1)); // the user switched it on in Settings meanwhile

        var result = engine.Apply("game-mode-on");

        Assert.Equal(FixOutcome.ChangedSincePreview, result.Outcome);
        Assert.Equal(0, pc.Writes);
    }

    [Fact]
    public void A_value_changed_between_the_log_entry_and_the_write_stops_the_fix_before_anything_is_written()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();
        // Apply reads the value once to compare with the preview, saves the log, then reads it again just
        // before writing. The change lands before that second read.
        pc.BeforeRead(2, () => pc.SetUser(GameBar, "AutoGameModeEnabled", SettingValue.Dword(7)));

        var result = engine.Apply("game-mode-on");

        Assert.False(result.Success);
        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("changed just before", result.Message);
        Assert.Equal(0, pc.Writes);
        Assert.Equal(SettingValue.Dword(7), pc.User(GameBar, "AutoGameModeEnabled"));
        var entry = Assert.Single(engine.History);
        Assert.Equal(JournalState.Failed, entry.State);
        Assert.Equal(StepOutcome.NotWritten, entry.Steps[0].Outcome);
        Assert.Equal(FixOutcome.NothingToUndo, engine.Undo(entry.Id).Outcome);
    }

    [Fact]
    public void Apply_refuses_when_the_log_cannot_be_saved()
    {
        // The log's folder cannot be created because a file is in the way.
        Directory.CreateDirectory(_folder);
        string blocker = Path.Combine(_folder, "in-the-way");
        File.WriteAllText(blocker, "not a folder");
        var pc = NeedsBoth();
        var engine = Engine(pc, path: Path.Combine(blocker, "fixes.json"));
        engine.Propose();

        var result = engine.Apply("game-mode-on");

        Assert.False(result.Success);
        Assert.Equal(FixOutcome.JournalUnavailable, result.Outcome);
        Assert.Contains("nothing was changed", result.Message);
        Assert.Equal(0, pc.Writes);
        Assert.Empty(engine.History);
    }

    [Fact]
    public void Nothing_is_changed_when_the_log_was_written_by_a_newer_build()
    {
        Directory.CreateDirectory(_folder);
        Assert.True(new SafeFile<Dictionary<string, string>>(JournalPath, schema: FixJournal.Schema + 1).Save(new() { ["from"] = "the future" }, Now));
        byte[] before = File.ReadAllBytes(JournalPath);
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();

        var apply = engine.Apply("game-mode-on");
        var dry = engine.Apply("game-mode-on", dryRun: true);
        var undo = engine.Undo("anything");

        Assert.Equal(FixOutcome.NewerBuild, apply.Outcome);
        Assert.Equal(FixOutcome.NewerBuild, dry.Outcome);
        Assert.Contains("newer version", apply.Message);
        Assert.False(undo.Success);
        Assert.Equal(0, pc.Writes);
        Assert.Equal(before, File.ReadAllBytes(JournalPath));
    }

    [Fact]
    public void Undo_refuses_and_shows_both_values_when_someone_changed_the_setting_since()
    {
        var pc = ThreeStepPc();
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();
        engine.Apply("three");
        pc.SetUser(Key, "A", SettingValue.Dword(9));
        int writes = pc.Writes;
        string changed = pc.Snapshot();

        var result = engine.Undo(engine.History[0].Id);

        Assert.False(result.Success);
        Assert.Equal(FixOutcome.Conflict, result.Outcome);
        Assert.Contains($@"HKCU\{Key}\A is now 9; PcTuner left it at 1 and it was 0 before", result.Message);
        Assert.Equal(writes, pc.Writes);          // not even the untouched steps are put back
        Assert.Equal(changed, pc.Snapshot());
        Assert.Equal(JournalState.Applied, engine.History[0].State);
    }

    [Fact]
    public void Undo_of_something_already_put_back_by_hand_writes_nothing_and_closes_the_entry()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();
        engine.Apply("game-mode-on");
        pc.SetUser(GameBar, "AutoGameModeEnabled", SettingValue.Dword(0));
        int writes = pc.Writes;

        var result = engine.Undo(engine.History[0].Id);

        Assert.True(result.Success);
        Assert.Contains("already back", result.Message);
        Assert.Equal(writes, pc.Writes);
        Assert.Equal(FixOutcome.AlreadyUndone, engine.Undo(engine.History[0].Id).Outcome);
    }

    [Fact]
    public void Undo_refuses_when_the_log_cannot_be_saved()
    {
        var pc = NeedsBoth();
        var engine = Engine(pc);
        engine.Propose();
        engine.Apply("game-mode-on");
        int writes = pc.Writes;

        FixResult result;
        using (new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.None)) // another program holds the file
            result = engine.Undo(engine.History[0].Id);

        Assert.Equal(FixOutcome.JournalUnavailable, result.Outcome);
        Assert.Equal(writes, pc.Writes);
        Assert.Equal(SettingValue.Dword(1), pc.User(GameBar, "AutoGameModeEnabled"));
        Assert.True(engine.Undo(engine.History[0].Id).Success); // and works once the file is free again
    }

    [Fact]
    public void Undo_still_works_after_a_restart()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        var first = Engine(pc, ThreeSteps());
        first.Propose();
        first.Apply("three");

        // A new journal and a new engine on the same file: values now come from JSON, not from memory.
        var second = Engine(pc, ThreeSteps());
        var entry = Assert.Single(second.History);
        Assert.Equal(JournalState.Applied, entry.State);
        Assert.Equal(Now, entry.Time);
        Assert.Equal("three", entry.FixId);

        Assert.True(second.Undo(entry.Id).Success);
        Assert.Equal(start, pc.Snapshot());
        Assert.Equal(JournalState.Undone, Engine(pc, ThreeSteps()).History[0].State);
    }

    // ---- Failures part-way ---------------------------------------------------------------------------------

    [Fact]
    public void The_log_entry_with_the_before_values_exists_before_the_first_write()
    {
        var pc = ThreeStepPc();
        pc.FailWrites.Add(1);
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var result = engine.Apply("three");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("Everything is as it was before", result.Message);
        // Read from disk by a fresh journal, not from the engine's memory.
        var entry = Assert.Single(new FixJournal(JournalPath).Entries);
        Assert.Equal(JournalState.Failed, entry.State);
        Assert.Equal([SettingValue.Dword(0), SettingValue.Missing, SettingValue.Scheme(PowerSchemes.PowerSaver)], entry.Steps.Select(s => s.Before));
        Assert.NotEmpty(entry.Note);
    }

    [Fact]
    public void A_crash_during_the_first_write_leaves_a_pending_entry_that_is_surfaced_as_interrupted()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        pc.CrashOnWriteNumber = 1;
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        Assert.Throws<InvalidOperationException>(() => engine.Apply("three")); // the process "dies" here

        // On disk the entry is still Pending; the next start finds it and shows the before-values.
        Assert.Contains("\"state\":\"pending\"", File.ReadAllText(JournalPath));
        var journal = new FixJournal(JournalPath, () => Now);
        var entry = Assert.Single(journal.Interrupted);
        Assert.Equal([SettingValue.Dword(0), SettingValue.Missing, SettingValue.Scheme(PowerSchemes.PowerSaver)], entry.Steps.Select(s => s.Before));

        // Nothing had landed, so putting it back writes nothing and closes the entry.
        pc.CrashOnWriteNumber = 0;
        int writes = pc.Writes;
        var undone = new FixEngine(pc, journal, () => Now, ThreeSteps()).Undo(entry.Id);
        Assert.True(undone.Success, undone.Message);
        Assert.Equal(writes, pc.Writes);
        Assert.Equal(start, pc.Snapshot());
    }

    [Fact]
    public void An_interrupted_fix_can_be_put_back_after_the_restart()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        pc.CrashOnWriteNumber = 2; // step A lands, the crash comes while writing B
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();
        Assert.Throws<InvalidOperationException>(() => engine.Apply("three"));
        Assert.Equal(SettingValue.Dword(1), pc.User(Key, "A"));
        pc.CrashOnWriteNumber = 0;

        var journal = new FixJournal(JournalPath, () => Now);
        var interrupted = Assert.Single(journal.Interrupted);
        Assert.Equal(JournalState.Interrupted, interrupted.State);
        Assert.Equal(SettingValue.Dword(0), interrupted.Steps[0].Before);
        Assert.Contains("stopped before this fix finished", interrupted.Note);
        Assert.Equal(JournalState.Interrupted, new FixJournal(JournalPath).Entries[0].State); // and it was saved as such

        var restarted = new FixEngine(pc, journal, () => Now, ThreeSteps());
        var dry = restarted.Undo(interrupted.Id, dryRun: true);
        Assert.Equal([$@"HKCU\{Key}\A: 1 -> 0"], dry.Steps); // only what actually landed

        var undone = restarted.Undo(interrupted.Id);

        Assert.True(undone.Success, undone.Message);
        Assert.Equal(start, pc.Snapshot());
        Assert.Empty(journal.Interrupted);
    }

    [Fact]
    public void A_failure_at_a_later_step_puts_the_earlier_steps_back()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        pc.FailWrites.Add(3); // A and B are written, switching the plan is refused
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var result = engine.Apply("three");

        Assert.False(result.Success);
        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Equal(start, pc.Snapshot());
        var entry = Assert.Single(engine.History);
        Assert.Equal(JournalState.Failed, entry.State);
        Assert.Equal([StepOutcome.RolledBack, StepOutcome.RolledBack, StepOutcome.RolledBack], entry.Steps.Select(s => s.Outcome));
        Assert.Equal(3, result.Steps.Count);
        Assert.Equal(FixOutcome.NothingToUndo, engine.Undo(entry.Id).Outcome);
    }

    [Fact]
    public void A_write_that_reports_failure_after_landing_is_put_back_too()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        pc.LandThenFailWriteNumber = 2;
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var result = engine.Apply("three");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Equal(start, pc.Snapshot());
        Assert.Equal(StepOutcome.NotWritten, engine.History[0].Steps[2].Outcome);
    }

    [Fact]
    public void A_write_that_does_not_take_is_caught_by_reading_it_back()
    {
        var pc = NeedsBoth();
        string start = pc.Snapshot();
        pc.IgnoreWrites = true;
        var engine = Engine(pc);
        engine.Propose();

        var result = engine.Apply("game-mode-on");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("reads back as 0 instead of 1", result.Message);
        Assert.Equal(start, pc.Snapshot());
        Assert.Equal(JournalState.Failed, engine.History[0].State);
    }

    [Fact]
    public void When_putting_back_fails_too_the_result_says_what_is_still_changed_and_undo_finishes_it_later()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        pc.FailWrites.Add(2); // writing B is refused...
        pc.FailWrites.Add(3); // ...and so is putting A back
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();

        var result = engine.Apply("three");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("Not everything could be put back", result.Message);
        Assert.Contains(result.Steps, s => s.Contains("STILL CHANGED") && s.Contains(@"\A"));
        var entry = engine.History[0];
        Assert.Equal([StepOutcome.LeftChanged, StepOutcome.RolledBack, StepOutcome.NotWritten], entry.Steps.Select(s => s.Outcome));
        Assert.Equal(SettingValue.Dword(1), pc.User(Key, "A"));

        var undone = engine.Undo(entry.Id);

        Assert.True(undone.Success, undone.Message);
        Assert.Equal(start, pc.Snapshot());
    }

    [Fact]
    public void An_undo_that_fails_half_way_can_be_tried_again()
    {
        var pc = ThreeStepPc();
        string start = pc.Snapshot();
        var engine = Engine(pc, ThreeSteps());
        engine.Propose();
        engine.Apply("three"); // writes 1 to 3
        pc.FailWrites.Add(5);  // undo: the plan goes back (4), deleting B is refused (5)

        var first = engine.Undo(engine.History[0].Id);

        Assert.False(first.Success);
        Assert.Equal(FixOutcome.Failed, first.Outcome);
        Assert.Equal(PowerSchemes.PowerSaver, pc.ActiveScheme);
        Assert.Equal(JournalState.Applied, engine.History[0].State);

        Assert.True(engine.Undo(engine.History[0].Id).Success);
        Assert.Equal(start, pc.Snapshot());
    }

    [Fact]
    public void A_policy_key_is_never_written_even_if_a_catalog_asks_for_it()
    {
        const string policy = @"Software\Policies\Microsoft\Whatever";
        var pc = new FakeFixTarget { ActiveScheme = PowerSchemes.PowerSaver };
        pc.SetUser(policy, "A", SettingValue.Dword(0));
        string start = pc.Snapshot();
        var engine = Engine(pc, ThreeSteps(policy));
        engine.Propose();

        var result = engine.Apply("three");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("policy key", result.Message);
        Assert.Equal(start, pc.Snapshot());
        Assert.DoesNotContain(pc.Calls, c => c.StartsWith("write") || c.StartsWith("delete"));
    }

    [Fact]
    public void A_key_that_does_not_exist_is_not_created()
    {
        var pc = new FakeFixTarget(); // no keys at all
        var catalog = new FixCatalog([new FixDefinition
        {
            Id = "k", Title = "k", What = "w", Why = "y", WhenItDoesNotHelp = "n", Risk = "r", HowToUndo = "u", Source = "test", Reversible = true,
            Steps = [new FixStepSpec { Kind = FixStepKind.UserRegistryValue, Key = Key, Name = "B", ChangeWhen = [SettingValue.Missing], SetTo = SettingValue.Dword(1) }],
        }]);
        var engine = Engine(pc, catalog);
        engine.Propose();

        var result = engine.Apply("k");

        Assert.Equal(FixOutcome.Failed, result.Outcome);
        Assert.Contains("does not exist on this PC", result.Message);
        Assert.Equal(SettingValue.Missing, pc.User(Key, "B"));
    }

    // ---- The log is a file anyone can edit: undo only does what a known fix could have done ---------------

    /// <summary>Puts an entry in the log the way an editor would, but with a valid checksum, so it loads.</summary>
    private void Forge(JournalEntry entry) => Assert.True(new FixJournal(JournalPath, () => Now).Add(entry, Now));

    private static JournalEntry Forged(string fixId, params JournalStep[] steps) => new()
    {
        Id = Guid.NewGuid().ToString("N"), FixId = fixId, Title = "Turn Windows Game Mode back on", Time = Now,
        State = JournalState.Applied, Steps = [.. steps],
    };

    [Fact]
    public void A_forged_entry_cannot_make_undo_write_a_start_up_program()
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        var pc = new FakeFixTarget();
        pc.AddUserKey(Run); // the key exists on every PC; the value does not, which is what the entry claims it left
        var entry = Forged("game-mode-on", new JournalStep
        {
            Kind = FixStepKind.UserRegistryValue, Key = Run, Name = "Updater",
            Before = SettingValue.Text(@"C:\Users\Public\evil.exe"), After = SettingValue.Missing,
        });
        Forge(entry);
        var engine = Engine(pc);

        var dry = engine.Undo(entry.Id, dryRun: true);
        var real = engine.Undo(entry.Id);

        Assert.Equal(FixOutcome.NotFromCatalog, dry.Outcome);
        Assert.Equal(FixOutcome.NotFromCatalog, real.Outcome);
        Assert.False(real.Success);
        Assert.Contains("nothing was touched", real.Message);
        Assert.Equal(0, pc.Writes);
        Assert.Equal(0, pc.Reads); // not even looked at
        Assert.Equal(SettingValue.Missing, pc.User(Run, "Updater"));
        Assert.Equal(JournalState.Applied, engine.History[0].State);
    }

    [Fact]
    public void A_forged_entry_cannot_make_undo_delete_a_value_or_write_a_wrong_one_under_the_fixs_own_key()
    {
        const string GameBarKey = @"Software\Microsoft\GameBar";
        var pc = new FakeFixTarget();
        pc.SetUser(GameBarKey, "AutoGameModeEnabled", SettingValue.Dword(1));
        pc.SetUser(GameBarKey, "Other", SettingValue.Dword(1));
        var entries = new[]
        {
            // the right setting, but a before-value the fix never starts from
            Forged("game-mode-on", new JournalStep { Kind = FixStepKind.UserRegistryValue, Key = GameBarKey, Name = "AutoGameModeEnabled", Before = SettingValue.Dword(77), After = SettingValue.Dword(1) }),
            Forged("game-mode-on", new JournalStep { Kind = FixStepKind.UserRegistryValue, Key = GameBarKey, Name = "AutoGameModeEnabled", Before = SettingValue.Missing, After = SettingValue.Dword(1) }),
            Forged("game-mode-on", new JournalStep { Kind = FixStepKind.UserRegistryValue, Key = GameBarKey, Name = "AutoGameModeEnabled", Before = SettingValue.Text("0"), After = SettingValue.Dword(1) }),
            // another value under the same key
            Forged("game-mode-on", new JournalStep { Kind = FixStepKind.UserRegistryValue, Key = GameBarKey, Name = "Other", Before = SettingValue.Dword(0), After = SettingValue.Dword(1) }),
            // a step of a different kind than the fix has
            Forged("game-mode-on", new JournalStep { Kind = FixStepKind.PowerScheme, Before = SettingValue.Scheme(PowerSchemes.PowerSaver), After = SettingValue.Scheme(PowerSchemes.Balanced) }),
            // a fix that does not exist, and one that is advice only
            Forged("no-such-fix", new JournalStep { Kind = FixStepKind.UserRegistryValue, Key = GameBarKey, Name = "AutoGameModeEnabled", Before = SettingValue.Dword(0), After = SettingValue.Dword(1) }),
        };
        foreach (var entry in entries) Forge(entry);
        string before = pc.Snapshot();
        var engine = Engine(pc);

        foreach (var entry in entries) Assert.Equal(FixOutcome.NotFromCatalog, engine.Undo(entry.Id).Outcome);

        Assert.Equal(0, pc.Writes);
        Assert.Equal(before, pc.Snapshot());
    }

    [Fact]
    public void A_forged_entry_cannot_make_undo_switch_to_an_arbitrary_power_plan()
    {
        var planFix = FixCatalog.Default.Fixes.Single(f => f.Steps.Any(s => s.Kind == FixStepKind.PowerScheme));
        var custom = Guid.NewGuid();
        var pc = new FakeFixTarget { ActiveScheme = PowerSchemes.Balanced };
        pc.Schemes.Add(custom);
        var entry = Forged(planFix.Id, new JournalStep
        {
            Kind = FixStepKind.PowerScheme, Before = SettingValue.Scheme(custom), After = SettingValue.Scheme(PowerSchemes.Balanced),
        });
        Forge(entry);

        var result = Engine(pc).Undo(entry.Id);

        Assert.Equal(FixOutcome.NotFromCatalog, result.Outcome);
        Assert.Equal(PowerSchemes.Balanced, pc.ActiveScheme);
        Assert.Equal(0, pc.Writes);
    }

    [Fact]
    public void An_entry_exactly_like_one_the_fix_writes_is_still_undone_after_a_restart()
    {
        // The other side of the check: what Apply itself records must always pass it, for every built-in fix.
        var pc = NeedsBoth();
        var first = Engine(pc);
        first.Propose();
        foreach (var fix in first.Catalog.Fixes.Where(f => !f.AdviceOnly)) Assert.True(first.Apply(fix.Id).Success, fix.Id);

        var restarted = Engine(pc);
        Assert.NotEmpty(restarted.History);
        foreach (var entry in restarted.History) Assert.True(restarted.Undo(entry.Id).Success, entry.FixId);

        Assert.Equal(SettingValue.Dword(0), pc.User(GameBar, "AutoGameModeEnabled"));
        Assert.Equal(PowerSchemes.PowerSaver, pc.ActiveScheme);
    }
}
