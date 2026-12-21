using PcTuner.App;
using PcTuner.Core.Spikes;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>How the dashboard words and sorts spikes: the history cards, the filter, the inspector's part, the demo's journal.</summary>
public class SpikeViewTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    private static SpikeEntry Spike(SpikeSignal signal, double baseline, double peak, int index = -1, int units = 0, params SpikeProgram[] programs) => new()
    {
        At = Noon, LastAt = Noon, Seconds = 8, Signal = signal, Index = index, Indexes = index >= 0 ? [index] : [], Units = units,
        Baseline = baseline, Peak = peak, Programs = [.. programs], Explained = programs.Length > 0 && programs[0].Share >= 0.5,
    };

    private static SpikeProgram Program(string name, double rise, double share, bool focus = false, bool started = false) => new()
    {
        Name = name, Rise = rise, Share = share, InFocus = focus, NewlyStarted = started, Background = !focus && !started,
    };

    [Fact]
    public void What_spiked_says_the_reading_and_how_far_it_went()
    {
        Assert.Equal("Processor 31% → 100%", SpikeText.What(Spike(SpikeSignal.Cpu, 31.2, 99.8)));
        Assert.Equal("Graphics card 40% → 92%", SpikeText.What(Spike(SpikeSignal.Gpu, 40, 92, index: 0, units: 1)));
        Assert.Equal("Graphics card 1 40% → 92%", SpikeText.What(Spike(SpikeSignal.Gpu, 40, 92, index: 1, units: 2)));
        Assert.Equal("Logical processor 7 at 98%", SpikeText.What(Spike(SpikeSignal.Core, 20, 98, index: 7, units: 16)));
    }

    [Fact]
    public void A_core_spike_over_several_processors_counts_the_others()
    {
        var one = Spike(SpikeSignal.Core, 20, 98, index: 7, units: 16);
        one.Indexes = [7, 12];
        Assert.Equal("Logical processor 7 at 98% (and 1 other)", SpikeText.What(one));
        one.Indexes = [3, 7, 12];
        Assert.Equal("Logical processor 7 at 98% (and 2 others)", SpikeText.What(one));
    }

    [Fact]
    public void A_programs_rise_is_given_in_the_same_units_as_the_collectors_sentence()
    {
        var p = Program("busy.exe", 6, 0.8);
        var core = Spike(SpikeSignal.Core, 20, 98, index: 3, units: 16, p);
        Assert.Equal("+96% of one core", SpikeText.Rise(core, p));
        Assert.Contains("96% of one core", SpikeJournal.Explain(core));

        var whole = Spike(SpikeSignal.Cpu, 30, 90, programs: p);
        Assert.Equal("+6 points", SpikeText.Rise(whole, p));
        Assert.Contains("rose by 6 points", SpikeJournal.Explain(whole));
    }

    [Fact]
    public void Tags_bars_and_drivers()
    {
        Assert.Equal("in focus", SpikeText.Tag(Program("game.exe", 40, 0.8, focus: true)));
        Assert.Equal("just started", SpikeText.Tag(Program("setup.exe", 40, 0.8, started: true)));
        Assert.Equal("just started", SpikeText.Tag(Program("setup.exe", 40, 0.8, focus: true, started: true)));
        Assert.Equal("background", SpikeText.Tag(Program("sync.exe", 40, 0.8)));

        Assert.Equal(1, SpikeText.Share(Program("a", 1, 1.7)));
        Assert.Equal(0, SpikeText.Share(Program("a", 1, double.NaN)));

        var e = Spike(SpikeSignal.Core, 20, 98, index: 2, units: 16);
        (e.DriversBaseline, e.DriversPeak, e.DriversRose) = (0.7, 6.4, true);
        Assert.Equal("Drivers (DPC and interrupts) 0.7% → 6.4% of the processor", SpikeText.Drivers(e));
        e.DriversRose = false;
        Assert.Equal("", SpikeText.Drivers(e));
    }

    [Fact]
    public void When_gives_the_length_and_the_span_of_merged_spikes()
    {
        var e = Spike(SpikeSignal.Gpu, 6, 71, index: 0, units: 1);
        Assert.Equal("", SpikeText.Count(e));
        Assert.EndsWith("  ·  8 s", SpikeText.When(e, Noon));
        (e.Times, e.LastAt) = (3, Noon.AddMinutes(2));
        Assert.Equal("×3", SpikeText.Count(e));
        Assert.Contains(" to ", SpikeText.When(e, Noon));
        Assert.Equal("about a second", SpikeText.Length(1));
        Assert.Equal("2 min 5 s", SpikeText.Length(125));
    }

    [Fact]
    public void The_filter_keeps_one_kind_of_reading()
    {
        SpikeEntry[] all = [Spike(SpikeSignal.Cpu, 30, 90), Spike(SpikeSignal.Core, 20, 98, 1, 16), Spike(SpikeSignal.Gpu, 30, 90, 0, 1)];
        Assert.Equal(3, all.Count(e => SpikeText.Matches(e, SpikeFilter.All)));
        Assert.Equal([SpikeSignal.Cpu], all.Where(e => SpikeText.Matches(e, SpikeFilter.Processor)).Select(e => e.Signal));
        Assert.Equal([SpikeSignal.Core], all.Where(e => SpikeText.Matches(e, SpikeFilter.Core)).Select(e => e.Signal));
        Assert.Equal([SpikeSignal.Gpu], all.Where(e => SpikeText.Matches(e, SpikeFilter.Graphics)).Select(e => e.Signal));
    }

    [Fact]
    public void A_part_of_the_drawing_gets_its_own_spikes()
    {
        var cpu = Spike(SpikeSignal.Cpu, 30, 90);
        var core7 = Spike(SpikeSignal.Core, 20, 98, 7, 16);
        var core3 = Spike(SpikeSignal.Core, 20, 98, 3, 16);
        core3.Indexes = [3, 9];
        var gpu0 = Spike(SpikeSignal.Gpu, 30, 90, 0, 2);
        var gpu1 = Spike(SpikeSignal.Gpu, 30, 90, 1, 2);
        SpikeEntry[] all = [cpu, core7, core3, gpu0, gpu1];

        Assert.Equal([cpu, core7, core3], SpikeText.ForPart("cpu.total", all));
        Assert.Equal([core7], SpikeText.ForPart("cpu.core.7", all));
        Assert.Equal([core3], SpikeText.ForPart("cpu.core.9", all)); // it was among the processors that rose
        Assert.Empty(SpikeText.ForPart("cpu.core.5", all)!);
        Assert.Equal([gpu0], SpikeText.ForPart("gpu.0.util", all));
        Assert.Equal([gpu1], SpikeText.ForPart("gpu.1.temp", all));
        Assert.Null(SpikeText.ForPart("disk.0.active", all));
        Assert.Null(SpikeText.ForPart("app:chrome.exe", all));
    }

    [Fact]
    public void The_inspector_never_ties_a_program_to_a_core()
    {
        var core = Spike(SpikeSignal.Core, 20, 98, 7, 16, Program("busy.exe", 4, 0.7));
        Assert.Equal("busy rose at the same moment; not tied to the core", SpikeText.Who(core));
        Assert.Contains("Windows does not say which program ran on that core", SpikeJournal.Explain(core));

        var game = Spike(SpikeSignal.Cpu, 40, 100, programs: Program("Starfall.exe", 41, 0.79, focus: true));
        Assert.Equal("Starfall, in focus, +41 points", SpikeText.Who(game));
        Assert.Equal("No program accounts for most of it", SpikeText.Who(Spike(SpikeSignal.Cpu, 40, 100, programs: Program("a.exe", 5, 0.2))));
        Assert.Equal("No program's use rose with it", SpikeText.Who(Spike(SpikeSignal.Gpu, 40, 100, 0, 1)));
    }

    [Fact]
    public void An_entry_read_with_nulls_for_its_text_and_programs_is_still_shown()
    {
        var odd = Spike(SpikeSignal.Cpu, 30, 90);
        odd.Explanation = null!;
        odd.Programs = null!;
        Assert.Equal("No program's use rose with it", SpikeText.Who(odd));
        Assert.Equal(SpikeText.Signature(new SpikeInfo { Kept = 1, Spikes = [odd] }), SpikeText.Signature(new SpikeInfo { Kept = 1, Spikes = [odd] }));
    }

    [Fact]
    public void A_resend_of_the_same_journal_has_the_same_signature_and_a_merge_does_not()
    {
        SpikeInfo Info() => new() { Kept = 1, Spikes = [Spike(SpikeSignal.Cpu, 30, 90)] };
        var a = Info();
        Assert.Equal(SpikeText.Signature(a), SpikeText.Signature(Info()));
        string key = SpikeText.Key(a.Spikes[0]);
        a.Spikes[0].Times = 2;
        a.Spikes[0].LastAt = Noon.AddSeconds(40);
        Assert.NotEqual(SpikeText.Signature(Info()), SpikeText.Signature(a));
        Assert.Equal(key, SpikeText.Key(a.Spikes[0])); // the card is updated in place, not replaced
    }

    [Fact]
    public void Repeated_background_bursts_have_their_own_words_on_the_record()
    {
        Assert.Equal("Repeated background bursts", ViewText.Kind(OffenceKind.BackgroundBursts));
        var row = new OffenderRow();
        row.Update(new OffenderRecord
        {
            Program = "updater.exe", DaysSeen = 1, FirstSeen = Noon, LastSeen = Noon, Daily = [1],
            Offences = [new OffenceTally { Kind = OffenceKind.BackgroundBursts, Episodes = 2, Minutes = 3, WorstMeasure = 4, Unit = "spikes in an hour", FirstSeen = Noon, LastSeen = Noon }],
        }, Noon);
        Assert.Equal("Repeated background bursts: 2 times, up to 4 spikes in an hour.", row.Detail);
    }

    [Fact]
    public void The_demo_sends_the_same_plausible_journal_through_a_loop()
    {
        var first = DemoFeed.At(0).Spikes;
        Assert.NotNull(first);
        Assert.Null(DemoFeed.At(1).Spikes);
        Assert.Equal(SpikeText.Signature(first), SpikeText.Signature(DemoFeed.At(25).Spikes!));
        Assert.Equal(SpikeText.Signature(first), SpikeText.Signature(DemoFeed.At(30 * 7 + 5).Spikes!)); // and loop after loop

        Assert.Contains(first.Spikes, e => e.Signal == SpikeSignal.Cpu && e.Explained && e.Programs[0] is { Name: "Starfall.exe", InFocus: true });
        Assert.Contains(first.Spikes, e => e.Signal == SpikeSignal.Core && e.DriversRose && e.Units == 16);
        Assert.Contains(first.Spikes, e => e.Signal == SpikeSignal.Gpu && e.Times == 3 && e.Programs[0] is { Name: "wallpaper64.exe", Background: true });
        Assert.Equal(first.Spikes.OrderByDescending(e => e.LastAt), first.Spikes);

        // On the demo's day: inside the timeline it sends, and in a minute it was watching.
        var timeline = DemoFeed.At(0).Timeline!;
        foreach (var e in first.Spikes)
        {
            Assert.False(string.IsNullOrEmpty(e.Explanation));
            Assert.DoesNotContain("malicious", e.Explanation, StringComparison.OrdinalIgnoreCase);
            int minute = (int)(e.At - timeline.Start).TotalMinutes;
            Assert.InRange(minute, 0, timeline.Cpu.Length - 1);
            Assert.False(float.IsNaN(timeline.Cpu[minute]));
        }
    }
}
