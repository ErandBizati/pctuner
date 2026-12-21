using System.IO;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Devices;

namespace PcTuner.Tests;

/// <summary>A pretend sound system: the test says what Windows reports and what the level reads.</summary>
internal sealed class FakeSoundSource : ISoundSource
{
    public static readonly EndpointRef Speakers = new("{out}.usb-interface", "Speakers (USB Audio Interface)", "USB speakers");
    public static readonly EndpointRef Monitor = new("{out}.monitor", "Monitor speakers", "display audio");
    public static readonly EndpointRef Mic = new("{in}.usb-interface", "Line (USB Audio Interface)", "USB line connection");

    private readonly List<RawEvent> _events = [];
    public SoundReading? Latest { get; set; }
    public string? Unavailable { get; set; }
    public int ProbesAsked { get; private set; }

    public List<RawEvent> Drain()
    {
        var taken = _events.ToList();
        _events.Clear();
        return taken;
    }

    public void RequestProbe() => ProbesAsked++;
    public void Say(RawEvent e) => _events.Add(e);

    public void Dispose()
    {
    }
}

/// <summary>Sound and devices that drop out: what is flagged, what is only written down, and what is ignored.</summary>
public class DeviceWatchTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public readonly FakeSoundSource Source = new();
        public readonly DeviceWatch Watch;
        public readonly RuleSettings Settings;
        public DateTimeOffset Now = Noon;
        public EndpointRef? Output = FakeSoundSource.Speakers;
        public EndpointRef? Input = FakeSoundSource.Mic;
        public ServiceRun Service = ServiceRun.Running;
        public StreamProbe? Probe;
        public int EnginePid = 4000;
        public string App = "";

        public Rig(RuleSettings? settings = null, DeviceJournal? journal = null)
        {
            Settings = settings ?? new RuleSettings();
            Watch = new DeviceWatch(Settings, journal ?? new DeviceJournal(), Source);
        }

        /// <summary>One second: the level on the output (null: unreadable), and whether the source answered at all.</summary>
        public void Step(float? peak = 0, bool answered = true, double elapsed = 1, float? input = 0)
        {
            Now = Now.AddSeconds(elapsed > 0 ? elapsed : 1);
            if (answered)
                Source.Latest = new SoundReading
                {
                    At = Now, Output = Output, Input = Input, OutputPeak = peak, InputPeak = input,
                    AudioService = Service, EndpointBuilder = ServiceRun.Running, Probe = Probe,
                };
            var all = new List<ProcessInfo> { new() { Pid = 4, Name = "System" } };
            if (EnginePid != 0) all.Add(new ProcessInfo { Pid = EnginePid, Name = "audiodg.exe", CreateTime = EnginePid * 10L });
            Watch.Observe(Now, elapsed, all, App);
        }

        public void Steps(int count, float? peak = 0)
        {
            for (int i = 0; i < count; i++) Step(peak);
        }

        /// <summary>Past the quiet spell after a start, with sound playing.</summary>
        public Rig Playing()
        {
            Step(0.2f, elapsed: 0);
            for (int i = 0; i < 130; i++) Step(0.2f + i % 7 * 0.01f);
            return this;
        }

        public void State(EndpointRef device, bool active) => Source.Say(new RawEvent(Now, RawKind.EndpointState, device.Id, active));

        /// <summary>Windows reports the device gone and falls back to another (or to none).</summary>
        public void Lose(EndpointRef device, EndpointRef? fallback)
        {
            State(device, false);
            if (device == Output) Output = fallback;
            else Input = fallback;
        }

        public void Return(EndpointRef device, bool output = true)
        {
            State(device, true);
            if (output) Output = device;
            else Input = device;
        }

        public SoundProblem? Problem(string kind) => Watch.Problems.FirstOrDefault(p => p.Kind == kind);
        public List<DeviceEntry> Entries => Watch.Journal.Newest(Now, 400);
        public DeviceEntry? Entry(DeviceEventKind kind) => Entries.FirstOrDefault(e => e.Kind == kind);

        /// <summary>The finding as the rules word it, from what the watch flags now.</summary>
        public Finding? Finding(Func<RuleContext, Finding?> rule)
        {
            var facts = new EnvironmentFacts { Sound = Watch.Report(Now).Problems };
            return rule(new RuleContext([new Snapshot { Time = Now }], Settings, facts));
        }
    }

    // --- a device that goes away ---

    [Fact]
    public void The_default_output_going_away_while_sound_plays_is_flagged_and_stays_up_after_it_returns()
    {
        var rig = new Rig().Playing();
        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(5);

        var lost = rig.Problem(DeviceWatch.LostId);
        Assert.NotNull(lost);
        Assert.True(lost.InUse);
        Assert.Null(lost.Until);
        Assert.Equal("sound output", lost.Class);
        Assert.True(rig.Entry(DeviceEventKind.OutputLost)!.Playing);
        Assert.Null(rig.Entry(DeviceEventKind.DefaultChanged));

        rig.Steps(7);
        rig.Return(FakeSoundSource.Speakers);
        rig.Steps(5, 0.2f);
        lost = rig.Problem(DeviceWatch.LostId);
        Assert.NotNull(lost!.Until);
        Assert.InRange(lost.Seconds, 10, 14);
        Assert.NotNull(rig.Entry(DeviceEventKind.OutputBack));
        Assert.Null(rig.Entry(DeviceEventKind.DefaultChanged)); // Windows going back to it is not someone's choice

        // Still up nine minutes later, so that it is there when someone looks; gone after the hold time.
        rig.Steps(9 * 60, 0.2f);
        Assert.NotNull(rig.Problem(DeviceWatch.LostId));
        rig.Steps(2 * 60, 0.2f);
        Assert.Null(rig.Problem(DeviceWatch.LostId));
    }

    [Fact]
    public void A_device_that_goes_away_with_nothing_playing_is_written_down_and_not_flagged()
    {
        var rig = new Rig();
        rig.Step(0, elapsed: 0);
        rig.Steps(130);
        rig.Lose(FakeSoundSource.Speakers, null);
        rig.Steps(6);

        Assert.Empty(rig.Watch.Problems);
        var entry = rig.Entry(DeviceEventKind.OutputLost);
        Assert.NotNull(entry);
        Assert.False(entry.Playing);
        Assert.Equal("", entry.Quiet);
    }

    [Fact]
    public void Choosing_another_output_is_written_down_as_a_change_and_never_flagged()
    {
        var rig = new Rig().Playing();
        rig.Output = FakeSoundSource.Monitor; // the old one is still there
        rig.Steps(8, 0.2f);

        Assert.Empty(rig.Watch.Problems);
        Assert.NotNull(rig.Entry(DeviceEventKind.DefaultChanged));
        Assert.Null(rig.Entry(DeviceEventKind.OutputLost));
    }

    [Fact]
    public void A_fallback_named_before_Windows_reports_the_old_device_gone_is_still_a_loss()
    {
        var rig = new Rig().Playing();
        rig.Output = FakeSoundSource.Monitor;
        rig.Step(0);
        rig.State(FakeSoundSource.Speakers, false); // the report arrives a moment after the new default
        rig.Steps(6);

        Assert.NotNull(rig.Problem(DeviceWatch.LostId));
        Assert.NotNull(rig.Entry(DeviceEventKind.OutputLost));
        Assert.Null(rig.Entry(DeviceEventKind.DefaultChanged));
    }

    [Fact]
    public void The_microphone_going_away_while_in_use_is_flagged_as_the_microphone()
    {
        var rig = new Rig();
        rig.Step(0, elapsed: 0, input: 0.1f);
        for (int i = 0; i < 130; i++) rig.Step(0, input: 0.1f);
        rig.Lose(FakeSoundSource.Mic, null);
        rig.Steps(5);

        var lost = rig.Problem(DeviceWatch.LostId);
        Assert.NotNull(lost);
        Assert.Equal("microphone", lost.Class);
        Assert.Contains("microphone", rig.Finding(DeviceRules.DeviceLost)!.Title);
    }

    [Fact]
    public void A_device_that_never_comes_back_is_withdrawn_after_the_give_up_time()
    {
        var rig = new Rig().Playing();
        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(29 * 60);
        Assert.NotNull(rig.Problem(DeviceWatch.LostId));
        rig.Steps(2 * 60);
        Assert.Null(rig.Problem(DeviceWatch.LostId));
        Assert.NotNull(rig.Entry(DeviceEventKind.OutputLost)); // the journal keeps it
    }

    [Fact]
    public void Three_losses_in_ten_minutes_are_flapping_and_two_are_not()
    {
        var rig = new Rig().Playing();
        for (int i = 0; i < 2; i++)
        {
            rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
            rig.Steps(8);
            rig.Return(FakeSoundSource.Speakers);
            rig.Steps(60, 0.2f);
        }
        Assert.Null(rig.Problem(DeviceWatch.FlappingId));

        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(8);
        var flap = rig.Problem(DeviceWatch.FlappingId);
        Assert.NotNull(flap);
        Assert.Equal(3, flap.Count);
        Assert.True(flap.InUse);
        var finding = rig.Finding(DeviceRules.DeviceFlapping)!;
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("3 times", finding.Evidence);
    }

    // --- what must not be flagged ---

    [Fact]
    public void Nothing_is_counted_in_the_first_minutes_after_the_collector_starts()
    {
        var rig = new Rig();
        rig.Step(0.3f, elapsed: 0);
        rig.Steps(10, 0.3f);
        for (int i = 0; i < 4; i++)
        {
            rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
            rig.Steps(5, 0.3f);
            rig.Return(FakeSoundSource.Speakers);
            rig.Steps(5, 0.3f);
        }

        Assert.Empty(rig.Watch.Problems);
        var losses = rig.Entries.Where(e => e.Kind == DeviceEventKind.OutputLost).ToList();
        Assert.Equal(4, losses.Count);
        Assert.All(losses, e => Assert.Equal("start", e.Quiet));
    }

    [Fact]
    public void A_burst_of_changes_as_the_PC_wakes_is_written_down_and_not_counted()
    {
        var rig = new Rig().Playing();
        rig.Step(0.2f, elapsed: 0); // a gap: the PC slept, the sampler restarts
        for (int i = 0; i < 4; i++)
        {
            rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
            rig.Steps(5, 0.2f);
            rig.Return(FakeSoundSource.Speakers);
            rig.Steps(5, 0.2f);
        }
        Assert.Empty(rig.Watch.Problems);
        Assert.All(rig.Entries.Where(e => e.Kind == DeviceEventKind.OutputLost), e => Assert.Equal("resume", e.Quiet));

        // Well after waking, the same thing counts again.
        rig.Steps(120, 0.2f);
        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(5);
        Assert.NotNull(rig.Problem(DeviceWatch.LostId));
    }

    [Fact]
    public void Windows_saying_it_is_going_to_sleep_covers_the_changes_just_before_it()
    {
        var rig = new Rig().Playing();
        rig.Lose(FakeSoundSource.Speakers, null);
        rig.Step(0);
        rig.Source.Say(new RawEvent(rig.Now, RawKind.Suspend)); // the notice arrives after the device went
        rig.Steps(6);

        Assert.Empty(rig.Watch.Problems);
        Assert.Equal("resume", rig.Entry(DeviceEventKind.OutputLost)!.Quiet);
        Assert.NotNull(rig.Entry(DeviceEventKind.Power));
    }

    [Fact]
    public void A_display_switching_off_takes_its_sound_output_with_it_and_that_is_not_a_fault()
    {
        var rig = new Rig { Output = FakeSoundSource.Monitor };
        rig.Playing();
        rig.Source.Say(new RawEvent(rig.Now, RawKind.DisplayOff));
        rig.Lose(FakeSoundSource.Monitor, null);
        rig.Steps(10);
        rig.Source.Say(new RawEvent(rig.Now, RawKind.DisplayOn));
        rig.Return(FakeSoundSource.Monitor);
        rig.Steps(10);

        Assert.Empty(rig.Watch.Problems);
        Assert.Equal("display", rig.Entry(DeviceEventKind.OutputLost)!.Quiet);
        Assert.Null(rig.Entry(DeviceEventKind.Power)); // not journaled: it happens all day
    }

    [Fact]
    public void Another_device_changing_state_is_nobodys_business()
    {
        var rig = new Rig().Playing();
        for (int i = 0; i < 30; i++)
        {
            rig.State(FakeSoundSource.Monitor, i % 2 == 0);
            rig.Step(0.2f);
        }
        Assert.Empty(rig.Watch.Problems);
        Assert.Empty(rig.Entries);
    }

    // --- sound that stops while the device is still listed ---

    [Fact]
    public void Sound_going_exactly_silent_asks_for_one_test_stream_and_a_flowing_one_flags_nothing()
    {
        var rig = new Rig().Playing();
        rig.Steps(7);
        Assert.Equal(0, rig.Source.ProbesAsked);
        rig.Steps(1);
        Assert.Equal(1, rig.Source.ProbesAsked);

        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Flowing, PositionMs: 48);
        rig.Steps(30);
        Assert.Empty(rig.Watch.Problems);
        Assert.Empty(rig.Entries);
        Assert.Equal(1, rig.Source.ProbesAsked);
    }

    [Fact]
    public void A_test_stream_that_does_not_move_is_a_warning_until_one_moves_again()
    {
        var rig = new Rig().Playing();
        rig.Steps(8);
        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Stalled, OtherSessions: 2);
        rig.Steps(5);

        var stalled = rig.Problem(DeviceWatch.StalledId);
        Assert.NotNull(stalled);
        Assert.True(stalled.Confirmed);
        Assert.Null(stalled.Until);
        var finding = rig.Finding(DeviceRules.OutputStalled)!;
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("did not move", finding.Evidence);
        Assert.NotEmpty(rig.Entry(DeviceEventKind.OutputStalled)!.Signals);

        // It keeps asking while it lasts, and a stream that moves again ends it.
        rig.Steps(40);
        Assert.True(rig.Source.ProbesAsked >= 2);
        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Flowing, PositionMs: 50);
        rig.Steps(5, 0.2f);
        Assert.NotNull(rig.Problem(DeviceWatch.StalledId)!.Until);
        Assert.NotNull(rig.Entry(DeviceEventKind.OutputFlowing));
    }

    [Fact]
    public void A_program_that_holds_a_silent_stream_open_never_asks_for_a_test_stream()
    {
        var rig = new Rig();
        rig.Step(0, elapsed: 0);
        rig.Steps(600);
        Assert.Equal(0, rig.Source.ProbesAsked);
        Assert.Empty(rig.Watch.Problems);
    }

    [Fact]
    public void A_short_blip_of_sound_followed_by_silence_does_not_ask()
    {
        var rig = new Rig();
        rig.Step(0, elapsed: 0);
        rig.Steps(130);
        rig.Steps(3, 0.4f); // a notification sound
        rig.Steps(60);
        Assert.Equal(0, rig.Source.ProbesAsked);
    }

    [Fact]
    public void Test_streams_are_asked_for_at_most_once_in_the_probe_interval()
    {
        var rig = new Rig().Playing();
        rig.Steps(8);
        Assert.Equal(1, rig.Source.ProbesAsked);
        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Flowing, PositionMs: 50);
        for (int i = 0; i < 10; i++) rig.Step(0.3f + i * 0.01f);
        rig.Steps(20);
        Assert.Equal(1, rig.Source.ProbesAsked); // the second silence came within two minutes of the first
        for (int i = 0; i < 100; i++) rig.Step(0.3f + i % 9 * 0.01f);
        rig.Steps(20);
        Assert.Equal(2, rig.Source.ProbesAsked);
    }

    [Fact]
    public void A_level_that_stays_the_same_to_the_last_digit_asks_and_full_scale_does_not()
    {
        var frozen = new Rig().Playing();
        frozen.Steps(9, 0.0131f);
        Assert.Equal(1, frozen.Source.ProbesAsked);

        var loud = new Rig().Playing();
        loud.Steps(60, 1.0f);
        Assert.Equal(0, loud.Source.ProbesAsked);
    }

    [Fact]
    public void A_level_that_cannot_be_read_asks()
    {
        var rig = new Rig().Playing();
        rig.Steps(8, null);
        Assert.Equal(1, rig.Source.ProbesAsked);
    }

    [Fact]
    public void A_test_stream_that_cannot_be_opened_is_a_possible_sign_and_a_device_held_by_another_program_is_nothing()
    {
        var failed = new Rig().Playing();
        failed.Steps(8);
        failed.Probe = new StreamProbe(failed.Now, ProbeOutcome.Failed, unchecked((int)0x88890004));
        failed.Steps(5);
        var unsure = failed.Problem(DeviceWatch.StalledId);
        Assert.NotNull(unsure);
        Assert.False(unsure.Confirmed);
        var finding = failed.Finding(DeviceRules.OutputStalled)!;
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("may", finding.Title);
        Assert.Contains("0x88890004", finding.Evidence);

        var busy = new Rig().Playing();
        busy.Steps(8);
        busy.Probe = new StreamProbe(busy.Now, ProbeOutcome.Busy, unchecked((int)0x8889000A));
        busy.Steps(5);
        Assert.Empty(busy.Watch.Problems);
        Assert.Empty(busy.Entries);

        var idle = new Rig().Playing();
        idle.Steps(8);
        idle.Probe = new StreamProbe(idle.Now, ProbeOutcome.NotInUse);
        idle.Steps(5);
        Assert.Empty(idle.Watch.Problems);
    }

    [Fact]
    public void An_audio_service_that_stops_answering_is_a_possible_sign_until_it_answers()
    {
        var rig = new Rig().Playing();
        for (int i = 0; i < 5; i++) rig.Step(answered: false);
        Assert.Empty(rig.Watch.Problems);
        for (int i = 0; i < 6; i++) rig.Step(answered: false);

        var unsure = rig.Problem(DeviceWatch.StalledId);
        Assert.NotNull(unsure);
        Assert.False(unsure.Confirmed);
        Assert.Null(unsure.Until);
        Assert.Contains("did not answer", rig.Finding(DeviceRules.OutputStalled)!.Evidence);

        rig.Steps(3, 0.2f);
        Assert.NotNull(rig.Problem(DeviceWatch.StalledId)!.Until);
    }

    [Fact]
    public void A_service_that_answers_again_before_the_sign_is_judged_does_not_leave_the_sign_up_for_good()
    {
        // Six seconds without an answer, then answers at once: the sign is judged three seconds after it was
        // noticed, by which time the service is answering again and nothing later would end it.
        var rig = new Rig().Playing();
        for (int i = 0; i < 6; i++) rig.Step(answered: false);
        rig.Steps(5, 0.2f);

        var unsure = rig.Problem(DeviceWatch.StalledId);
        Assert.NotNull(unsure);
        Assert.False(unsure.Confirmed);
        Assert.NotNull(unsure.Until);
        rig.Steps((int)(rig.Settings.SoundHoldMinutes * 60) + 10, 0.2f);
        Assert.Empty(rig.Watch.Problems);
    }

    [Fact]
    public void A_watch_thread_that_stopped_is_not_an_audio_service_that_does_not_answer()
    {
        var rig = new Rig().Playing();
        rig.Source.Unavailable = "The sound and device watch stopped after an error.";
        for (int i = 0; i < 30; i++) rig.Step(answered: false);
        Assert.Empty(rig.Watch.Problems);
        Assert.Empty(rig.Entries);
        Assert.False(rig.Watch.Report(rig.Now).Watching);
    }

    [Theory]
    [InlineData(ProbeOutcome.NotInUse)]
    [InlineData(ProbeOutcome.Busy)]
    [InlineData(ProbeOutcome.NoDevice)]
    public void A_stall_that_can_no_longer_be_tested_ends_and_does_not_claim_a_stream_moved(ProbeOutcome later)
    {
        var rig = new Rig().Playing();
        rig.Steps(8);
        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Stalled, OtherSessions: 2);
        rig.Steps(5);
        Assert.Null(rig.Problem(DeviceWatch.StalledId)!.Until);

        // The program that was playing gives up and closes its sound: the next test has nothing to go on.
        rig.Steps(40);
        int asked = rig.Source.ProbesAsked;
        rig.Probe = new StreamProbe(rig.Now, later);
        rig.Steps(3);

        var ended = rig.Problem(DeviceWatch.StalledId)!;
        Assert.NotNull(ended.Until);
        Assert.False(ended.Flowed);
        string evidence = rig.Finding(DeviceRules.OutputStalled)!.Evidence;
        Assert.Contains("not tested again", evidence);
        Assert.DoesNotContain("moved again", evidence);

        // It stops asking, and goes after the hold time like anything else that ended.
        rig.Steps(200);
        Assert.Equal(asked, rig.Source.ProbesAsked);
        rig.Steps((int)(rig.Settings.SoundHoldMinutes * 60));
        Assert.Null(rig.Problem(DeviceWatch.StalledId));
    }

    [Fact]
    public void Unplugging_a_stalled_device_ends_the_stall_and_a_stream_that_moves_says_so()
    {
        var rig = new Rig().Playing();
        rig.Steps(8);
        rig.Probe = new StreamProbe(rig.Now, ProbeOutcome.Stalled, OtherSessions: 2);
        rig.Steps(5);
        Assert.Null(rig.Problem(DeviceWatch.StalledId)!.Until);

        rig.Lose(FakeSoundSource.Speakers, null);
        rig.Steps(5);
        Assert.NotNull(rig.Problem(DeviceWatch.StalledId)!.Until);
        Assert.Contains("not tested again", rig.Finding(DeviceRules.OutputStalled)!.Evidence);

        // The other ending: a later stream moves.
        var other = new Rig().Playing();
        other.Steps(8);
        other.Probe = new StreamProbe(other.Now, ProbeOutcome.Stalled, OtherSessions: 2);
        other.Steps(40);
        other.Probe = new StreamProbe(other.Now, ProbeOutcome.Flowing, PositionMs: 50);
        other.Steps(5, 0.2f);
        Assert.True(other.Problem(DeviceWatch.StalledId)!.Flowed);
        Assert.Contains("moved again", other.Finding(DeviceRules.OutputStalled)!.Evidence);
    }

    [Fact]
    public void Moving_to_a_remote_screen_swaps_the_sound_devices_and_that_is_not_a_fault()
    {
        var rig = new Rig().Playing();
        rig.Source.Say(new RawEvent(rig.Now, RawKind.Session));
        rig.Lose(FakeSoundSource.Speakers, new EndpointRef("{out}.remote", "Remote Audio", "sound output"));
        rig.Steps(10, 0.2f);
        Assert.Empty(rig.Watch.Problems);
        Assert.Equal("session", rig.Entry(DeviceEventKind.OutputLost)!.Quiet);
    }

    [Fact]
    public void A_stale_reading_right_after_waking_is_not_a_sign()
    {
        var rig = new Rig().Playing();
        rig.Step(answered: false, elapsed: 0);
        for (int i = 0; i < 4; i++) rig.Step(answered: false);
        rig.Steps(20, 0.2f);
        Assert.Empty(rig.Watch.Problems);
    }

    // --- the audio service and the engine's process ---

    [Fact]
    public void A_stopped_audio_service_is_flagged_after_ten_seconds_and_cleared_when_it_runs_again()
    {
        var rig = new Rig().Playing();
        rig.Service = ServiceRun.Stopped;
        rig.Steps(8);
        Assert.Null(rig.Problem(DeviceWatch.EngineId));
        rig.Steps(8);
        var stopped = rig.Problem(DeviceWatch.EngineId);
        Assert.NotNull(stopped);
        Assert.Null(stopped.Until);
        var finding = rig.Finding(DeviceRules.EngineStopped)!;
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("Windows Audio service is not running", finding.Evidence);
        Assert.Contains("administrator", finding.Advice);

        rig.Service = ServiceRun.Running;
        rig.Steps(6);
        Assert.NotNull(rig.Problem(DeviceWatch.EngineId)!.Until);
        Assert.NotNull(rig.Entry(DeviceEventKind.ServiceBack));
    }

    [Fact]
    public void A_service_still_starting_with_the_PC_is_not_flagged_until_the_quiet_spell_is_over()
    {
        var rig = new Rig { Service = ServiceRun.Stopped };
        rig.Step(0, elapsed: 0);
        rig.Steps(60);
        Assert.Empty(rig.Watch.Problems);
        rig.Service = ServiceRun.Running;
        rig.Steps(120);
        Assert.Empty(rig.Watch.Problems);
        Assert.Empty(rig.Entries);
    }

    [Fact]
    public void The_audio_engine_process_being_replaced_while_sound_plays_is_flagged_and_while_idle_is_not()
    {
        var playing = new Rig().Playing();
        playing.EnginePid = 5000;
        playing.Steps(5, 0.2f);
        Assert.NotNull(playing.Problem(DeviceWatch.EngineId));
        Assert.Contains("restarted", playing.Finding(DeviceRules.EngineStopped)!.Title);

        var idle = new Rig();
        idle.Step(0, elapsed: 0);
        idle.Steps(130);
        idle.EnginePid = 0; // closed because nothing needs it
        idle.Steps(10);
        idle.EnginePid = 5000;
        idle.Steps(10);
        Assert.Empty(idle.Watch.Problems);
        Assert.NotNull(idle.Entry(DeviceEventKind.EngineEnded));
    }

    // --- USB devices ---

    private const string Interface = @"USB\VID_1234&PID_5678\A1B2C3";

    private static void Replug(Rig rig, string device = Interface, string kind = "USB audio device", int awaySeconds = 4)
    {
        rig.Source.Say(new RawEvent(rig.Now, RawKind.UsbRemoved, device, Class: kind, Name: "USB Audio Interface"));
        rig.Steps(awaySeconds);
        rig.Source.Say(new RawEvent(rig.Now, RawKind.UsbArrived, device, Class: kind, Name: "USB Audio Interface"));
        rig.Steps(5);
    }

    [Fact]
    public void A_USB_device_that_leaves_and_returns_three_times_in_half_an_hour_keeps_reconnecting()
    {
        var rig = new Rig().Playing();
        Replug(rig, kind: "USB input device");
        rig.Steps(120);
        Replug(rig, kind: "USB input device");
        Assert.Null(rig.Problem(DeviceWatch.ReconnectingId));
        rig.Steps(120);
        Replug(rig, kind: "USB input device");

        var problem = rig.Problem(DeviceWatch.ReconnectingId);
        Assert.NotNull(problem);
        Assert.Equal(3, problem.Count);
        var finding = rig.Finding(DeviceRules.Reconnecting)!;
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("3 times", finding.Evidence);
        Assert.Contains("USB Audio Interface", finding.Evidence);
        Assert.DoesNotContain("USB Audio Interface", finding.Title);
        Assert.Equal(4, rig.Entry(DeviceEventKind.UsbReturned)!.Seconds);
    }

    [Fact]
    public void A_USB_audio_device_replugged_on_three_separate_occasions_in_a_week_is_noted()
    {
        var rig = new Rig().Playing();
        Replug(rig);
        rig.Step(0.2f, elapsed: 26 * 3600);
        rig.Steps(200, 0.2f);
        Replug(rig);
        Assert.Null(rig.Problem(DeviceWatch.ReconnectingId));
        rig.Step(0.2f, elapsed: 30 * 3600);
        rig.Steps(200, 0.2f);
        Replug(rig);

        var problem = rig.Problem(DeviceWatch.ReconnectingId);
        Assert.NotNull(problem);
        Assert.Equal("occasions", problem.Detail);
        Assert.Equal(3, problem.Count);
        Assert.Contains("3 separate occasions", rig.Finding(DeviceRules.Reconnecting)!.Evidence);
        // What the levels were before it was pulled is kept with the entry: evidence for the next real failure.
        Assert.NotEmpty(rig.Entry(DeviceEventKind.UsbRemoved)!.Signals);
    }

    [Fact]
    public void Other_USB_devices_replugged_now_and_then_and_devices_being_plugged_in_are_not_noted()
    {
        var rig = new Rig().Playing();
        for (int i = 0; i < 4; i++)
        {
            Replug(rig, kind: "USB storage");
            rig.Step(0.2f, elapsed: 20 * 3600);
            rig.Steps(200, 0.2f);
        }
        rig.Source.Say(new RawEvent(rig.Now, RawKind.UsbArrived, @"USB\VID_9999&PID_0001\NEW", Class: "USB input device"));
        rig.Steps(10);

        Assert.Empty(rig.Watch.Problems);
        Assert.DoesNotContain(rig.Entries, e => e.Device == DeviceKey.Of(@"USB\VID_9999&PID_0001\NEW"));
    }

    // --- what is kept, and what is never kept ---

    [Fact]
    public void The_journal_holds_a_kind_a_class_and_a_key_and_never_a_name()
    {
        using var folder = new TempFolder();
        string path = Path.Combine(folder.Path, "devices.json");
        var rig = new Rig(journal: new DeviceJournal(path)).Playing();
        rig.App = @"C:\Games\Starfall\Starfall.exe";
        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(6);
        Replug(rig);
        rig.Watch.Journal.Save(rig.Now, force: true);

        string text = File.ReadAllText(path);
        Assert.DoesNotContain("USB Audio Interface", text);
        Assert.DoesNotContain("Monitor speakers", text);
        Assert.DoesNotContain("usb-interface", text);
        Assert.DoesNotContain("VID_1234", text);
        Assert.DoesNotContain("Games", text);
        Assert.Contains("Starfall.exe", text);
        Assert.Contains(FakeSoundSource.Speakers.Key, text);

        var again = new DeviceJournal(path, () => rig.Now);
        Assert.Equal(rig.Watch.Journal.Count, again.Count);
        var lost = again.Newest(rig.Now, 100).First(e => e.Kind == DeviceEventKind.OutputLost);
        Assert.True(lost.Playing);
        Assert.Equal("sound output", lost.Class);

        // The dashboard's copy has the name filled in, for the screen only.
        var shown = rig.Watch.Report(rig.Now);
        Assert.Equal("Speakers (USB Audio Interface)", shown.Recent.First(e => e.Kind == DeviceEventKind.OutputLost).Name);
        Assert.Equal("Speakers (USB Audio Interface)", shown.Problems.First(p => p.Kind == DeviceWatch.LostId).Device);
    }

    [Fact]
    public void The_journal_is_capped_and_drops_what_is_past_its_keep_time()
    {
        var journal = new DeviceJournal();
        for (int i = 0; i < DeviceJournal.MaxEntries + 50; i++)
            journal.Add(new DeviceEntry { At = Noon.AddSeconds(i), Kind = DeviceEventKind.UsbReturned, Device = "abc123" });
        Assert.Equal(DeviceJournal.MaxEntries, journal.Count);

        journal.Add(new DeviceEntry { At = Noon + DeviceJournal.Keep + TimeSpan.FromDays(1), Kind = DeviceEventKind.UsbReturned, Device = "abc123" });
        Assert.Equal(1, journal.Count);
    }

    [Fact]
    public void A_journal_file_that_is_damaged_or_holds_nonsense_starts_afresh_without_throwing()
    {
        using var folder = new TempFolder();
        string path = Path.Combine(folder.Path, "devices.json");
        File.WriteAllText(path, "{ not json");
        var journal = new DeviceJournal(path);
        Assert.Equal(0, journal.Count);
        journal.Add(new DeviceEntry { At = Noon, Kind = DeviceEventKind.OutputLost, Device = "abc123", Seconds = double.NaN, App = @"C:\Users\someone\game.exe" });
        var kept = journal.Newest(Noon)[0];
        Assert.Equal(0, kept.Seconds);
        Assert.Equal("game.exe", kept.App);
    }

    [Fact]
    public void Occasions_within_an_hour_of_each_other_count_once()
    {
        var entries = new[] { 0, 10, 50, 200, 215, 900 }.Select(m => new DeviceEntry { At = Noon.AddMinutes(m) });
        Assert.Equal(3, DeviceJournal.Occasions(entries, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Titles_never_name_a_device_and_no_wording_passes_judgement()
    {
        var rig = new Rig().Playing();
        rig.Lose(FakeSoundSource.Speakers, FakeSoundSource.Monitor);
        rig.Steps(6);
        var finding = rig.Finding(DeviceRules.DeviceLost)!;
        Assert.DoesNotContain("USB Audio Interface", finding.Title);
        Assert.Contains("USB Audio Interface", finding.Evidence);
        foreach (string text in new[] { finding.Title, finding.Evidence, finding.Advice })
            Assert.DoesNotContain("malicious", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void With_no_sound_source_the_watch_does_nothing()
    {
        var watch = new DeviceWatch(new RuleSettings(), new DeviceJournal(), null);
        watch.Observe(Noon, 0, [], "");
        watch.Observe(Noon.AddSeconds(1), 1, [], "");
        Assert.Empty(watch.Problems);
        Assert.False(watch.Report(Noon).Watching);
    }

    // --- words for devices ---

    [Theory]
    [InlineData(@"\\?\USB#VID_1234&PID_5678#A1B2C3#{a5dcbf10-6530-11d2-901f-00c04fb951ed}", @"USB\VID_1234&PID_5678\A1B2C3")]
    [InlineData(@"\\?\usb#vid_1234&pid_5678#5&2b0c&0&3#{a5dcbf10-6530-11d2-901f-00c04fb951ed}", @"USB\VID_1234&PID_5678\5&2B0C&0&3")]
    [InlineData("nonsense", "")]
    [InlineData("", "")]
    public void A_notification_path_becomes_the_device_instance_path(string link, string expected) =>
        Assert.Equal(expected, UsbDevices.InstancePath(link));

    [Theory]
    [InlineData("USB,MEDIA,HIDClass", "USB audio device")]
    [InlineData("USB,Camera,MEDIA", "USB audio device")]
    [InlineData("USB,Image", "USB camera")]
    [InlineData("HIDClass", "USB input device")]
    [InlineData("USB,DiskDrive", "USB storage")]
    [InlineData("USB", "USB device")]
    [InlineData("", "USB device")]
    public void A_device_is_described_by_the_most_telling_of_its_classes(string classes, string expected) =>
        Assert.Equal(expected, UsbDevices.Classify(classes.Split(',')));

    [Theory]
    [InlineData(1, "USB", 0, "USB speakers")]
    [InlineData(1, "SOMEMAKERUSB", 0, "USB speakers")]
    [InlineData(1, "ROOT", 0, "virtual speakers")]
    [InlineData(9, "HDAUDIO", 0, "display audio")]
    [InlineData(4, "BTHENUM", 1, "Bluetooth microphone")]
    [InlineData(10, "", 0, "sound output")]
    [InlineData(10, "", 1, "sound input")]
    public void A_sound_device_is_described_without_its_name(int form, string bus, int flow, string expected) =>
        Assert.Equal(expected, SoundReader.Kind(form, bus, flow));

    [Fact]
    public void A_key_is_the_same_for_the_same_device_and_names_nothing()
    {
        string key = DeviceKey.Of(@"USB\VID_1234&PID_5678\A1B2C3");
        Assert.Equal(key, DeviceKey.Of(@"usb\vid_1234&pid_5678\a1b2c3"));
        Assert.Equal(6, key.Length);
        Assert.Equal("", DeviceKey.Of(""));
        Assert.Equal("USB speakers " + key, DeviceKey.ForLog("USB speakers", key));
    }

    // --- through the collector ---

    [Fact]
    public void The_collector_sends_the_sound_block_and_raises_the_finding_through_the_rule_engine()
    {
        var source = new FakeSoundSource();
        var settings = new RuleSettings { DeviceQuietStartSeconds = 0 };
        double seconds = 0;
        var collector = new SnapshotCollector([], new Analyzer(settings, new FakeProbe()), () => seconds)
        {
            Devices = new DeviceWatch(settings, new DeviceJournal(), source),
        };
        EndpointRef? output = FakeSoundSource.Speakers;
        var start = DateTimeOffset.Now;
        Snapshot Tick(float peak)
        {
            seconds += 1;
            source.Latest = new SoundReading { At = start.AddSeconds(seconds), Output = output, OutputPeak = peak, AudioService = ServiceRun.Running, EndpointBuilder = ServiceRun.Running };
            return collector.Collect();
        }

        collector.Collect();
        Snapshot last = Tick(0.3f);
        Assert.NotNull(last.Sound);
        Assert.Equal("Speakers (USB Audio Interface)", last.Sound.Output);
        for (int i = 0; i < 12; i++) last = Tick(0.3f);
        Assert.DoesNotContain(last.Findings, f => f.Id.StartsWith("sound"));

        // The collector stamps samples with the real clock, so this part waits out the settle time for real.
        source.Say(new RawEvent(DateTimeOffset.Now, RawKind.EndpointState, FakeSoundSource.Speakers.Id, false));
        output = null;
        Tick(0);
        Thread.Sleep(DeviceWatch.Settle + TimeSpan.FromMilliseconds(300));
        bool sent = false;
        for (int i = 0; i < 8; i++)
        {
            last = Tick(0);
            sent |= last.Sound is { Problems.Count: > 0 };
        }
        Assert.True(sent);
        var finding = Assert.Single(last.Findings, f => f.Id == DeviceWatch.LostId);
        Assert.Equal(Severity.Warning, finding.Severity);
    }
}
