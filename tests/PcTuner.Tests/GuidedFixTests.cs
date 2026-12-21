using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Devices;
using PcTuner.Core.Guided;
using Xunit;

namespace PcTuner.Tests;

public class GuidedFixTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 20, 0, 0, TimeSpan.Zero);

    private static GuidedFix Fix(string check = "finding-cleared", params string[] steps) => new()
    {
        Id = "test-fix", Title = "Test", Intro = "Intro", IfNothingHelped = "Nothing helped", Check = check, Findings = ["some-finding"],
        Steps = [.. (steps.Length == 0 ? ["one", "two", "three"] : steps).Select(s => new GuidedStep { Id = s, Title = $"Step {s}", Do = $"Do {s}", PointsTo = $"cause-{s}." })],
    };

    private static readonly CheckResult Still = new(Verdict.StillHappening, "still");
    private static readonly CheckResult Gone = new(Verdict.Fixed, "gone");
    private static CheckResult Wait(int seconds = 15) => new(Verdict.CannotTellYet, "wait", seconds);

    // --- the catalog ---

    [Fact]
    public void The_shipped_catalog_is_valid_against_the_rules_that_exist()
    {
        var known = Rules.All.Select(r => r.Id).ToList();
        Assert.Empty(GuidedCatalog.Default.Problems(known));
        Assert.True(GuidedCatalog.Default.Fixes.Count >= 5);
    }

    [Theory]
    [InlineData(DeviceWatch.StalledId)]
    [InlineData(DeviceWatch.LostId)]
    [InlineData(DeviceWatch.EngineId)]
    [InlineData(DeviceWatch.FlappingId)]
    [InlineData(DeviceWatch.ReconnectingId)]
    public void Every_sound_and_device_finding_has_a_fix_to_follow(string finding) => Assert.NotNull(GuidedCatalog.Default.For(finding));

    [Fact]
    public void A_finding_without_a_fix_has_none_and_sound_can_be_started_by_hand()
    {
        Assert.Null(GuidedCatalog.Default.For("cpu-limit"));
        Assert.Contains(GuidedCatalog.Default.Offered, f => f.Id == "no-sound");
    }

    [Fact]
    public void Steps_that_need_administrator_rights_come_last_in_every_fix()
    {
        foreach (var fix in GuidedCatalog.Default.Fixes)
        {
            var order = fix.Steps.Select(s => s.NeedsAdministrator).ToList();
            Assert.Equal(order.OrderBy(a => a), order);
        }
    }

    [Fact]
    public void The_catalog_says_what_is_wrong_with_a_bad_entry()
    {
        var bad = GuidedCatalog.Parse("""
            { "fixes": [ { "id": "Bad Id", "title": "T", "intro": "I", "ifNothingHelped": "N", "check": "no-such-check", "findings": ["no-such-finding"],
              "steps": [ { "id": "a", "title": "Admin", "do": "Change it.", "needsAdministrator": true },
                         { "id": "b", "title": "Open", "do": "Run a debloat script.", "open": "cmd" } ] } ] }
            """);
        var problems = bad.Problems(["some-finding"]);
        Assert.Contains(problems, p => p.Contains("lower-case"));
        Assert.Contains(problems, p => p.Contains("unknown check"));
        Assert.Contains(problems, p => p.Contains("no rule raises"));
        Assert.Contains(problems, p => p.Contains("unknown page \"cmd\""));
        Assert.Contains(problems, p => p.Contains("those go last"));
        Assert.Contains(problems, p => p.Contains("only describes"));
        Assert.Contains(problems, p => p.Contains("debloat"));
    }

    [Fact]
    public void Text_that_is_not_a_catalog_is_refused() => Assert.ThrowsAny<System.Text.Json.JsonException>(() => GuidedCatalog.Parse("{ not json"));

    [Fact]
    public void The_program_reads_a_broken_list_as_no_list_and_leaves_out_a_fix_that_could_not_be_walked()
    {
        Assert.Empty(GuidedCatalog.LoadOrEmpty("{ not json").Fixes);
        Assert.Empty(GuidedCatalog.LoadOrEmpty("[1, 2]").Fixes);
        Assert.Empty(GuidedCatalog.LoadOrEmpty("""{ "fixes": [ null, { "id": null }, { "id": "x", "steps": null } ] }""").Fixes);

        const string Step = """{ "id": "a", "title": "t", "do": "d" }""";
        var some = GuidedCatalog.LoadOrEmpty($$"""
            { "fixes": [
              { "id": "good", "title": "t", "intro": "i", "check": "finding-cleared", "findings": ["f"], "steps": [ {{Step}} ], "ifNothingHelped": "n" },
              { "id": "good", "title": "a second one with the same id", "intro": "i", "check": "finding-cleared", "steps": [ {{Step}} ] },
              { "id": "no-such-check", "title": "t", "intro": "i", "check": "run-a-script", "steps": [ {{Step}} ] },
              { "id": "no-steps", "title": "t", "intro": "i", "check": "finding-cleared", "steps": [] },
              { "id": "bad-page", "title": "t", "intro": "i", "check": "finding-cleared", "steps": [ { "id": "a", "title": "t", "do": "d", "open": "cmd" } ] },
              { "id": "null-text", "title": "t", "intro": "i", "check": "finding-cleared", "steps": [ { "id": "a", "title": null, "do": "d" } ] }
            ] }
            """);
        Assert.Equal("good", Assert.Single(some.Fixes).Id);
        Assert.Equal("t", some.Fixes[0].Title);
        // The shipped list loses nothing to this.
        Assert.Equal(GuidedCatalog.Default.Fixes.Count, GuidedCatalog.Default.Fixes.Select(f => f.Id).Distinct().Count());
        Assert.True(GuidedCatalog.Default.Fixes.Count >= 6);
    }

    [Fact]
    public void With_no_readings_from_the_collector_a_missing_finding_is_not_called_fixed()
    {
        var stale = new CheckInput { FindingId = "some-finding", Findings = [], Now = T0, StepAt = T0.AddSeconds(-60), Live = false };
        Assert.Equal(Verdict.CannotTellYet, GuidedChecks.FindingCleared(stale).Verdict);
        Assert.Equal(0, GuidedChecks.FindingCleared(stale).WaitSeconds);
        Assert.Equal(Verdict.CannotTellYet, GuidedChecks.NoNewDrop(stale with { StepAt = T0.AddSeconds(-600) }).Verdict);
        // With readings, the same input is the evidence it looks like.
        Assert.Equal(Verdict.Fixed, GuidedChecks.FindingCleared(stale with { Live = true }).Verdict);
    }

    [Fact]
    public void A_sound_check_that_never_returns_leaves_one_thread_behind_and_not_one_for_every_press()
    {
        using var release = new ManualResetEventSlim();
        int started = 0;
        SoundCheck Hang()
        {
            Interlocked.Increment(ref started);
            release.Wait();
            return new SoundCheck();
        }

        var limit = TimeSpan.FromMilliseconds(50);
        Assert.False(SoundProbe.Check(limit, Hang).Answered);
        for (int i = 0; i < 5; i++) Assert.False(SoundProbe.Check(limit, Hang).Answered);
        Assert.Equal(1, started);

        // Once the stuck look returns, looking works again.
        release.Set();
        Assert.True(SpinWait.SpinUntil(() => SoundProbe.Check(TimeSpan.FromSeconds(2), () => new SoundCheck { Peak = 0.5f }).Answered, 5000));
    }

    // --- the pages a step may open ---

    [Fact]
    public void A_page_is_a_settings_address_or_a_program_in_the_system_folder_and_nothing_else()
    {
        string[] programs = ["control.exe", "mmc.exe"];
        foreach (var target in OpenTargets.All)
        {
            var (file, arguments) = OpenTargets.Command(target, @"C:\Windows\System32");
            if (target.IsSettingsPage)
            {
                Assert.StartsWith("ms-settings:", file);
                Assert.Equal("", arguments);
            }
            else
            {
                Assert.Contains(target.Program, programs);
                Assert.Equal(@"C:\Windows\System32\" + target.Program, file);
                // The file it is given is named by its full path too, so one of the same name elsewhere is never opened.
                Assert.Matches(@"^""C:\\Windows\\System32\\[a-z]+\.(cpl|msc)""$", arguments);
            }
            Assert.StartsWith("Open ", target.Label);
        }
        Assert.Null(OpenTargets.Find("cmd"));
        Assert.False(OpenTargets.Open("no-such-page")); // nothing is started for an id that is not on the list
    }

    // --- the walk ---

    [Fact]
    public void A_walk_starts_at_the_first_step_and_the_first_look_never_ends_it()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        walk.Begin(Gone);
        Assert.False(walk.Finished);
        Assert.Equal(0, walk.Current);
        Assert.Equal([StepState.Current, StepState.Waiting, StepState.Waiting], walk.States);
        Assert.False(walk.Tried);
    }

    [Fact]
    public void A_step_that_did_not_help_moves_to_the_next_and_the_step_that_fixed_it_ends_the_walk()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        walk.Did(T0.AddSeconds(10));
        walk.Checked(Still, T0.AddSeconds(11));
        Assert.Equal(1, walk.Current);
        Assert.Null(walk.StepAt);
        walk.Did(T0.AddSeconds(30));
        walk.Checked(Gone, T0.AddSeconds(31));

        Assert.Equal(GuidedOutcome.Fixed, walk.Outcome);
        Assert.Equal(1, walk.FixedBy);
        Assert.False(walk.ConfirmedByUser);
        Assert.Equal([StepState.DidNotHelp, StepState.Fixed, StepState.Waiting], walk.States);
        var record = walk.ToRecord();
        Assert.Equal("two", record.Step);
        Assert.Equal(["one"], record.Tried);
    }

    [Fact]
    public void A_check_needs_the_step_to_have_been_done_first()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        walk.Checked(Gone, T0);
        Assert.False(walk.Finished);
        Assert.Equal(0, walk.Current);
    }

    [Fact]
    public void Cannot_tell_yet_keeps_the_step_and_sets_when_to_look_again()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        walk.Did(T0);
        walk.Checked(Wait(15), T0.AddSeconds(1));
        Assert.Equal(0, walk.Current);
        Assert.Equal(T0.AddSeconds(16), walk.RecheckAt);
        Assert.Equal(StepState.Current, walk.States[0]);

        walk.Checked(new CheckResult(Verdict.CannotTellYet, "play something"), T0.AddSeconds(16));
        Assert.Null(walk.RecheckAt); // waiting will not help; the person has to do something

        walk.Checked(Gone, T0.AddSeconds(40));
        Assert.Equal(0, walk.FixedBy);
    }

    [Fact]
    public void Skipping_marks_a_step_skipped_unless_it_was_done()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        walk.Skip(T0);
        walk.Did(T0.AddSeconds(5));
        walk.Checked(Wait(), T0.AddSeconds(6));
        walk.Skip(T0.AddSeconds(8)); // done, the check could not settle it, the person moved on
        Assert.Equal([StepState.Skipped, StepState.DidNotHelp, StepState.Current], walk.States);
        Assert.Null(walk.RecheckAt);
    }

    [Fact]
    public void Running_out_of_steps_ends_the_walk_as_not_fixed()
    {
        var walk = new GuidedSession(Fix(), "some-finding", T0);
        for (int i = 0; i < 3; i++)
        {
            walk.Did(T0.AddSeconds(i * 10));
            walk.Checked(Still, T0.AddSeconds(i * 10 + 1));
        }
        Assert.Equal(GuidedOutcome.NotFixed, walk.Outcome);
        Assert.Null(walk.CurrentStep);
        Assert.Equal(-1, walk.FixedBy);
        Assert.Equal("", walk.ToRecord().Step);
        Assert.Equal(["one", "two", "three"], walk.ToRecord().Tried);
    }

    [Fact]
    public void It_works_now_credits_the_step_in_hand_or_the_last_one_done_or_nothing()
    {
        var inHand = new GuidedSession(Fix(), "", T0);
        inHand.Did(T0);
        inHand.Checked(Wait(), T0);
        inHand.WorksNow(T0.AddSeconds(5));
        Assert.Equal((0, true, GuidedOutcome.Fixed), (inHand.FixedBy, inHand.ConfirmedByUser, inHand.Outcome));

        var lastDone = new GuidedSession(Fix(), "", T0);
        lastDone.Did(T0);
        lastDone.Checked(Still, T0);
        lastDone.Skip(T0); // step two skipped; three is current and not done
        lastDone.WorksNow(T0.AddSeconds(5));
        Assert.Equal(0, lastDone.FixedBy);
        Assert.Equal(StepState.Fixed, lastDone.States[0]);
        Assert.Empty(lastDone.ToRecord().Tried);

        var byItself = new GuidedSession(Fix(), "", T0);
        byItself.WorksNow(T0.AddSeconds(5));
        Assert.Equal((-1, GuidedOutcome.Fixed), (byItself.FixedBy, byItself.Outcome));
        Assert.True(byItself.Tried); // worth remembering: it cleared by itself
    }

    [Fact]
    public void Nothing_moves_a_walk_that_has_ended()
    {
        var walk = new GuidedSession(Fix(), "", T0);
        walk.Did(T0);
        walk.Checked(Gone, T0);
        walk.Skip(T0);
        walk.Did(T0);
        walk.Checked(Still, T0);
        walk.WorksNow(T0);
        walk.Close(T0);
        Assert.Equal((GuidedOutcome.Fixed, 0, false), (walk.Outcome, walk.FixedBy, walk.ConfirmedByUser));
    }

    [Fact]
    public void Closing_part_way_is_abandoned_and_only_worth_keeping_if_something_was_tried()
    {
        var untouched = new GuidedSession(Fix(), "", T0);
        untouched.Close(T0);
        Assert.Equal(GuidedOutcome.Abandoned, untouched.Outcome);
        Assert.False(untouched.Tried);

        var tried = new GuidedSession(Fix(), "", T0);
        tried.Did(T0);
        tried.Checked(Still, T0, "audio service running");
        tried.Close(T0);
        Assert.True(tried.Tried);
        Assert.Equal(["one: audio service running"], tried.ToRecord().Readings);
    }

    // --- the checks ---

    private static Finding F(string id) => new() { Id = id, Title = id, Evidence = "", Advice = "" };

    [Fact]
    public void Finding_cleared_waits_for_the_findings_to_settle_before_it_says_still()
    {
        var input = new CheckInput { FindingId = "x", Findings = [F("x")], Now = T0.AddSeconds(5), StepAt = T0 };
        var early = GuidedChecks.Run("finding-cleared", input);
        Assert.Equal((Verdict.CannotTellYet, 15), (early.Verdict, early.WaitSeconds));
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("finding-cleared", input with { Now = T0.AddSeconds(25) }).Verdict);
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("finding-cleared", input with { StepAt = null }).Verdict);
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("finding-cleared", input with { Findings = [F("y")] }).Verdict);
    }

    [Theory]
    [InlineData(PowerPlan.PowerSaver, Verdict.StillHappening)]
    [InlineData(PowerPlan.Balanced, Verdict.Fixed)]
    [InlineData(PowerPlan.HighPerformance, Verdict.Fixed)]
    [InlineData(PowerPlan.Unknown, Verdict.CannotTellYet)]
    public void The_power_plan_check_reads_the_plan(PowerPlan plan, Verdict expected) =>
        Assert.Equal(expected, GuidedChecks.Run("power-plan", new CheckInput { Plan = plan }).Verdict);

    [Fact]
    public void The_refresh_rate_check_mirrors_the_rule()
    {
        var low = new CheckInput { Displays = [new DisplayMode(1, 2560, 1440, 60, 144)] };
        var still = GuidedChecks.Run("refresh-rate", low);
        Assert.Equal(Verdict.StillHappening, still.Verdict);
        Assert.Contains("60 Hz", still.Text);
        Assert.Contains("144 Hz", still.Text);
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("refresh-rate", new CheckInput { Displays = [new DisplayMode(1, 2560, 1440, 143, 144)] }).Verdict); // within the margin
        Assert.Equal(Verdict.CannotTellYet, GuidedChecks.Run("refresh-rate", new CheckInput()).Verdict);
    }

    private static readonly EndpointRef Speakers = new("id", "Speakers (USB Audio Interface)", "USB speakers");

    private static SoundCheck Sound(ProbeOutcome outcome, float? peak = 0.2f, bool muted = false, float volume = 0.8f) => new()
    {
        Output = Speakers, Input = new EndpointRef("in", "Line (USB Audio Interface)", "USB line connection"), Peak = peak, Muted = muted, Volume = volume,
        Probe = new StreamProbe(T0, outcome, Error: outcome == ProbeOutcome.Failed ? unchecked((int)0x88890004) : 0),
    };

    private static CheckResult SoundVerdict(SoundCheck? sound, IReadOnlyList<SoundProblem>? problems = null, string finding = DeviceWatch.StalledId) =>
        GuidedChecks.Run("sound-output", new CheckInput { FindingId = finding, Sound = sound, SoundProblems = problems ?? [], Now = T0 });

    [Fact]
    public void Sound_is_fixed_only_when_the_device_takes_audio_and_sound_is_going_out()
    {
        var ok = SoundVerdict(Sound(ProbeOutcome.Flowing));
        Assert.Equal(Verdict.Fixed, ok.Verdict);
        Assert.Contains("If you can hear it", ok.Text); // the signals are right; ears decide

        var silent = SoundVerdict(Sound(ProbeOutcome.Flowing, peak: 0));
        Assert.Equal(Verdict.CannotTellYet, silent.Verdict);
        Assert.Equal(0, silent.WaitSeconds);
        Assert.Contains("Play something", silent.Text);
        Assert.Equal(Verdict.CannotTellYet, SoundVerdict(Sound(ProbeOutcome.Flowing, peak: null)).Verdict);
    }

    [Fact]
    public void Sound_is_still_broken_when_the_stream_stalls_fails_or_gets_no_answer()
    {
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.Stalled)).Verdict);
        var failed = SoundVerdict(Sound(ProbeOutcome.Failed));
        Assert.Equal(Verdict.StillHappening, failed.Verdict);
        Assert.Contains("0x88890004", failed.Text);
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.NoAnswer)).Verdict);
        Assert.Equal(Verdict.StillHappening, SoundVerdict(new SoundCheck { Answered = false }).Verdict);
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.Flowing) with { Output = null }).Verdict);
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.Flowing) with { AudioService = ServiceRun.Stopped }).Verdict);
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.Flowing) with { EndpointBuilder = ServiceRun.Stopped }).Verdict);
    }

    [Fact]
    public void Muted_or_zero_volume_is_named_as_the_reason()
    {
        var muted = SoundVerdict(Sound(ProbeOutcome.Flowing, peak: 0, muted: true));
        Assert.Equal(Verdict.StillHappening, muted.Verdict);
        Assert.Contains("muted", muted.Text);
        Assert.Contains("zero", SoundVerdict(Sound(ProbeOutcome.Flowing, peak: 0, volume: 0)).Text);
    }

    [Fact]
    public void A_device_held_exclusively_or_not_looked_at_cannot_be_judged()
    {
        Assert.Equal(Verdict.CannotTellYet, SoundVerdict(Sound(ProbeOutcome.Busy)).Verdict);
        Assert.Equal(Verdict.CannotTellYet, SoundVerdict(null).Verdict);
    }

    [Fact]
    public void A_walk_about_the_microphone_is_settled_by_the_microphone()
    {
        SoundProblem[] problems = [new() { Kind = DeviceWatch.LostId, Class = "microphone", Since = T0 }];
        Assert.Equal(Verdict.StillHappening, SoundVerdict(Sound(ProbeOutcome.Flowing) with { Input = null }, problems, DeviceWatch.LostId).Verdict);
        Assert.Equal(Verdict.Fixed, SoundVerdict(Sound(ProbeOutcome.Stalled), problems, DeviceWatch.LostId).Verdict);
    }

    [Fact]
    public void The_reading_kept_in_the_history_never_carries_the_device_name()
    {
        string summary = Sound(ProbeOutcome.Stalled).Summary();
        Assert.DoesNotContain("USB Audio Interface", summary);
        Assert.Contains("USB speakers", summary);
        Assert.Contains("Stalled", summary);
    }

    [Fact]
    public void A_dropping_device_is_fixed_only_after_it_stayed_connected_for_a_while()
    {
        static SoundProblem Drops(DateTimeOffset? until, int count = 4) => new() { Kind = DeviceWatch.FlappingId, Since = T0.AddMinutes(-8), Until = until, Count = count };
        var problem = Drops(T0.AddMinutes(-1));
        var input = new CheckInput { FindingId = DeviceWatch.FlappingId, SoundProblems = [problem], Now = T0.AddSeconds(30), StepAt = T0 };

        var early = GuidedChecks.Run("no-new-drop", input);
        Assert.Equal((Verdict.CannotTellYet, 90), (early.Verdict, early.WaitSeconds));
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("no-new-drop", input with { Now = T0.AddSeconds(121) }).Verdict);

        var again = input with { SoundProblems = [Drops(T0.AddSeconds(20), 5)] };
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("no-new-drop", again).Verdict);
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("no-new-drop", input with { SoundProblems = [Drops(null)] }).Verdict);
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("no-new-drop", input with { StepAt = null }).Verdict);
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("no-new-drop", input with { SoundProblems = [] }).Verdict);
    }

    [Fact]
    public void An_unknown_check_cannot_tell() => Assert.Equal(Verdict.CannotTellYet, GuidedChecks.Run("nope", new CheckInput()).Verdict);

    // --- what fixed it last time ---

    private static GuidedRecord Record(GuidedOutcome outcome, string step, int day) => new() { At = T0.AddDays(day), Fix = "test-fix", Outcome = outcome, Step = step };

    [Fact]
    public void The_history_says_what_fixed_it_last_time_and_what_a_repeat_points_to()
    {
        var history = new GuidedHistory();
        Assert.Equal("", history.Summary(Fix()));

        history.Add(Record(GuidedOutcome.Abandoned, "", 0), T0);
        Assert.Equal("", history.Summary(Fix())); // a walk left part-way says nothing

        history.Add(Record(GuidedOutcome.NotFixed, "", 1), T0);
        Assert.Contains("no step fixed it", history.Summary(Fix()));

        history.Add(Record(GuidedOutcome.Fixed, "two", 2), T0);
        string once = history.Summary(Fix());
        Assert.Contains("\"Step two\" fixed this", once);
        Assert.DoesNotContain("cause-two", once); // once is not a pattern

        history.Add(Record(GuidedOutcome.Fixed, "one", 3), T0);
        history.Add(Record(GuidedOutcome.Fixed, "two", 4), T0);
        string twice = history.Summary(Fix());
        Assert.Contains("2 of the 3 times", twice);
        Assert.Contains("cause-two", twice);
        Assert.Equal("two", history.LastFixedBy(Fix()));

        history.Add(Record(GuidedOutcome.Fixed, "", 5), T0);
        Assert.Contains("cleared without any of these steps", history.Summary(Fix()));
    }

    [Fact]
    public void The_history_survives_a_restart_and_keeps_only_the_newest()
    {
        using var folder = new TempFolder();
        string path = folder.File("guided-fixes.json");
        var first = new GuidedHistory(path);
        for (int i = 0; i < GuidedHistory.MaxRecords + 5; i++)
            Assert.True(first.Add(new GuidedRecord { At = T0.AddMinutes(i), Fix = "test-fix", Finding = "some-finding", Outcome = GuidedOutcome.Fixed, Step = i % 2 == 0 ? "one" : "two", Tried = ["three"], Readings = ["start: audio service running"] }, T0));

        var second = new GuidedHistory(path);
        Assert.Equal(GuidedHistory.MaxRecords, second.Records.Count);
        Assert.Equal(T0.AddMinutes(GuidedHistory.MaxRecords + 4), second.Records[^1].At);
        Assert.Equal(["three"], second.Records[^1].Tried);
        Assert.Equal(["start: audio service running"], second.Records[^1].Readings);
        Assert.Equal(first.Summary(Fix()), second.Summary(Fix()));
    }

    [Fact]
    public void What_the_history_file_says_is_cleaned_on_the_way_in()
    {
        using var folder = new TempFolder();
        string path = folder.File("guided-fixes.json");
        var history = new GuidedHistory(path);
        history.Add(new GuidedRecord { At = T0, Fix = "test-fix<script>", Outcome = GuidedOutcome.Fixed, Step = "two\r\n; rm", Readings = [new string('x', 5000)] }, T0);
        var loaded = new GuidedHistory(path).Records[0];
        Assert.Equal("test-fixscript", loaded.Fix);
        Assert.Equal("tworm", loaded.Step);
        Assert.True(loaded.Readings[0].Length <= 300);
    }

    [Fact]
    public void A_damaged_history_file_starts_empty()
    {
        using var folder = new TempFolder();
        string path = folder.File("guided-fixes.json");
        System.IO.File.WriteAllText(path, "{ this is not json");
        Assert.Empty(new GuidedHistory(path).Records);
    }

    // --- the demo ---

    [Fact]
    public void The_demo_shows_a_sound_finding_with_a_fix_and_with_generic_names()
    {
        Assert.DoesNotContain(PcTuner.App.DemoFeed.At(7, sound: false).Findings, f => f.Id == DeviceWatch.StalledId);
        Assert.Contains(PcTuner.App.DemoFeed.At(25, sound: false).Findings, f => f.Id == DeviceWatch.StalledId); // every loop shows it for a while
        var sample = PcTuner.App.DemoFeed.At(5, sound: true);
        var finding = Assert.Single(sample.Findings, f => f.Id == DeviceWatch.StalledId);
        Assert.Contains("USB Audio Interface", finding.Evidence);
        Assert.NotNull(GuidedCatalog.Default.For(finding.Id));
        Assert.NotNull(sample.Sound);
        Assert.Equal(sample.Findings.OrderByDescending(f => f.Severity), sample.Findings);
    }
}
