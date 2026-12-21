using System.Diagnostics;
using System.IO;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Spikes;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>Spikes: when a reading rises well above its usual level, and whose use rose with it.</summary>
public class SpikeTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const int Cores = 16;

    /// <summary>A pretend PC fed to the watch one second at a time.</summary>
    private sealed class Rig
    {
        public readonly SpikeWatch Watch;
        public readonly SpikeJournal Journal;
        public DateTimeOffset Now = Noon;
        public int Foreground;
        public int Primary;
        /// <summary>Which process started which (pid to parent pid); a pid not listed has no known parent.</summary>
        public readonly Dictionary<int, int> Parents = [];
        public readonly List<SpikeEntry> Closed = [];
        public readonly List<Offence> Notes = [];

        public Rig(RuleSettings? settings = null, SpikeJournal? journal = null)
        {
            Journal = journal ?? new SpikeJournal();
            Watch = new SpikeWatch(settings ?? new RuleSettings(), Journal);
        }

        /// <summary>One sample. Each program is (name, pid, CPU share of the whole processor, GPU, start time).</summary>
        public void Step(double cpu, double[]? cores = null, double? gpu = null, double? dpc = 1,
            (string Name, int Pid, double Cpu, double Gpu, DateTimeOffset? Started)[]? programs = null, double elapsed = 1)
        {
            if (elapsed > 0) Now = Now.AddSeconds(elapsed);
            var snap = new Snapshot { Time = Now };
            snap.Cpu.TotalPercent = cpu;
            snap.Cpu.CorePercent = cores ?? Enumerable.Repeat(cpu, Cores).ToArray();
            snap.Cpu.DpcPercent = dpc;
            snap.Cpu.InterruptPercent = dpc is null ? null : 0;
            if (gpu is { } g) snap.Gpus.Add(new GpuInfo { Name = "card", UtilPercent = g });
            foreach (var p in programs ?? [])
                snap.Processes.Add(new ProcessInfo
                {
                    Name = p.Name, Pid = p.Pid, CpuPercent = p.Cpu, GpuPercent = p.Gpu,
                    CreateTime = (p.Started ?? Noon.AddDays(-1)).UtcDateTime.ToFileTimeUtc(),
                    ParentPid = Parents.GetValueOrDefault(p.Pid),
                });
            Watch.Observe(snap, snap.Processes, elapsed, () => Foreground, Primary);
            Closed.AddRange(Watch.Closed);
            Notes.AddRange(Watch.Notes);
        }

        public void Repeat(int seconds, double cpu, double[]? cores = null, double? gpu = null, double? dpc = 1,
            (string, int, double, double, DateTimeOffset?)[]? programs = null)
        {
            for (int i = 0; i < seconds; i++) Step(cpu, cores, gpu, dpc, programs);
        }
    }

    private static (string, int, double, double, DateTimeOffset?) P(string name, int pid, double cpu, double gpu = 0, DateTimeOffset? started = null) =>
        (name, pid, cpu, gpu, started);

    private static double[] CoresWith(int index, double value, double rest = 10)
    {
        var cores = Enumerable.Repeat(rest, Cores).ToArray();
        cores[index] = value;
        return cores;
    }

    // --- detection thresholds ---

    [Theory]
    [InlineData(10, 49, false)] // 39 points up, but under 50%
    [InlineData(10, 50, true)]
    [InlineData(40, 59, false)] // over 50%, but only 19 points up
    [InlineData(40, 60, true)]
    public void The_processor_spikes_when_well_above_its_usual_level_and_above_half(double usual, double value, bool spike)
    {
        var rig = new Rig();
        rig.Repeat(30, usual, cores: Enumerable.Repeat(10.0, Cores).ToArray());
        rig.Step(value, cores: Enumerable.Repeat(10.0, Cores).ToArray());
        rig.Repeat(3, usual, cores: Enumerable.Repeat(10.0, Cores).ToArray());
        Assert.Equal(spike, rig.Closed.Any(c => c.Signal == SpikeSignal.Cpu));
    }

    [Theory]
    [InlineData(20, 89, false)]
    [InlineData(20, 90, true)]
    [InlineData(60, 100, false)] // a core that is usually busy is not spiking when it is busier
    public void One_core_spikes_above_90_when_it_is_usually_below_half(double usual, double value, bool spike)
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(4, usual));
        rig.Step(10, cores: CoresWith(4, value));
        rig.Repeat(3, 10, cores: CoresWith(4, usual));
        var core = rig.Closed.SingleOrDefault(c => c.Signal == SpikeSignal.Core);
        Assert.Equal(spike, core is not null);
        if (core is not null) Assert.Equal((4, Cores), (core.Index, core.Units));
    }

    [Theory]
    [InlineData(10, 59, false)]
    [InlineData(10, 60, true)]
    [InlineData(50, 74, false)]
    [InlineData(50, 75, true)]
    public void The_graphics_card_spikes_25_points_up_and_above_60(double usual, double value, bool spike)
    {
        var rig = new Rig();
        rig.Repeat(30, 10, gpu: usual);
        rig.Step(10, gpu: value);
        rig.Repeat(3, 10, gpu: usual);
        Assert.Equal(spike, rig.Closed.Any(c => c.Signal == SpikeSignal.Gpu));
    }

    [Fact]
    public void Thresholds_come_from_the_rules()
    {
        var rig = new Rig(new RuleSettings { SpikeCpuMinPercent = 30, SpikeCpuRisePoints = 10 });
        rig.Repeat(30, 10);
        rig.Step(35);
        rig.Repeat(3, 10);
        Assert.Single(rig.Closed);
    }

    // --- start and end ---

    [Fact]
    public void A_spike_starts_at_its_first_high_sample_and_ends_when_the_reading_falls_back_halfway()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        var start = rig.Now.AddSeconds(1);
        rig.Step(80);
        rig.Step(90);
        rig.Step(35); // still above halfway between the usual 10 and the 50 it had to reach
        Assert.Empty(rig.Closed);
        Assert.True(rig.Watch.InSpike);
        rig.Step(25);

        var spike = Assert.Single(rig.Closed);
        Assert.Equal((SpikeSignal.Cpu, -1, start, 3.0, 90.0, 1), (spike.Signal, spike.Index, spike.At, spike.Seconds, spike.Peak, spike.Times));
        Assert.InRange(spike.Baseline, 9.9, 10.1);
        Assert.False(rig.Watch.InSpike);
    }

    [Fact]
    public void A_rise_that_lasts_becomes_the_new_level_instead_of_an_endless_spike()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        rig.Repeat(200, 80); // a game loading and then playing
        var spike = Assert.Single(rig.Closed);
        Assert.Equal(60, spike.Seconds);
        Assert.False(rig.Watch.InSpike);
    }

    [Fact]
    public void The_processor_and_its_cores_rising_together_are_one_spike()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        rig.Repeat(2, 95); // every core at 95 too
        rig.Repeat(3, 10);
        var spike = Assert.Single(rig.Closed);
        Assert.Equal(SpikeSignal.Cpu, spike.Signal);
    }

    [Fact]
    public void Several_cores_spiking_at_once_are_one_spike_that_lists_them()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(0, 10));
        var cores = CoresWith(2, 100);
        cores[7] = 95;
        rig.Step(15, cores: cores);
        rig.Repeat(3, 10, cores: CoresWith(0, 10));
        var spike = Assert.Single(rig.Closed);
        Assert.Equal((SpikeSignal.Core, 2), (spike.Signal, spike.Index));
        Assert.Equal([2, 7], spike.Indexes);
    }

    // --- whose use rose ---

    [Fact]
    public void One_program_rising_explains_the_spike()
    {
        var rig = new Rig();
        var quiet = new[] { P("busy.exe", 10, 1), P("other.exe", 11, 5) };
        var busy = new[] { P("busy.exe", 10, 61), P("other.exe", 11, 6) };
        rig.Repeat(30, 10, programs: quiet);
        rig.Repeat(3, 70, programs: busy);
        rig.Repeat(3, 10, programs: quiet);

        var spike = Assert.Single(rig.Closed);
        Assert.True(spike.Explained);
        var lead = spike.Programs[0];
        Assert.Equal(("busy.exe", false, false, true), (lead.Name, lead.InFocus, lead.NewlyStarted, lead.Background));
        Assert.InRange(lead.Rise, 59, 61);
        Assert.InRange(lead.Share, 0.95, 1);
        Assert.Equal("other.exe", spike.Programs[1].Name);

        string text = Report(rig).Explanation;
        Assert.Contains("busy.exe, in the background,", text);
        Assert.Contains("from 10% to 70% for 3 s", text);
        Assert.Contains("of the rise", text);
    }

    [Fact]
    public void Processes_of_one_program_are_added_up()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, programs: [P("chrome.exe", 1, 1), P("chrome.exe", 2, 1)]);
        rig.Repeat(2, 70, programs: [P("chrome.exe", 1, 31), P("chrome.exe", 2, 31)]);
        rig.Repeat(3, 10, programs: [P("chrome.exe", 1, 1), P("chrome.exe", 2, 1)]);
        var lead = Assert.Single(Assert.Single(rig.Closed).Programs);
        Assert.InRange(lead.Rise, 59, 61);
    }

    [Fact]
    public void When_nobody_rose_but_drivers_did_it_says_so()
    {
        var rig = new Rig();
        var steady = new[] { P("app.exe", 10, 8) };
        rig.Repeat(30, 10, dpc: 1, programs: steady);
        rig.Repeat(3, 60, dpc: 30, programs: steady);
        rig.Repeat(3, 10, dpc: 1, programs: steady);

        var spike = Assert.Single(rig.Closed);
        Assert.False(spike.Explained);
        Assert.Empty(spike.Programs);
        Assert.True(spike.DriversRose);
        Assert.Equal(30, spike.DriversPeak);
        Assert.InRange(spike.DriversBaseline ?? -1, 0.9, 1.1);
        string text = Report(rig).Explanation;
        Assert.Contains("no program's use rose", text);
        Assert.Contains("drivers (DPC and interrupts) rose to 30%", text);
    }

    [Fact]
    public void A_small_rise_does_not_explain_a_big_spike()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, programs: [P("a.exe", 1, 2)]);
        rig.Repeat(2, 70, dpc: 2, programs: [P("a.exe", 1, 12)]);
        rig.Repeat(3, 10, programs: [P("a.exe", 1, 2)]);
        var spike = Assert.Single(rig.Closed);
        Assert.False(spike.Explained);
        Assert.False(spike.DriversRose);
        string text = Report(rig).Explanation;
        Assert.Contains("no program accounts for most of it (the largest rise was a.exe, 10 points)", text);
        Assert.Contains("drivers took 2%", text);
    }

    [Fact]
    public void A_program_started_during_the_spike_is_marked_as_newly_started()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, programs: [P("old.exe", 1, 5)]);
        var started = rig.Now.AddSeconds(0.5);
        rig.Repeat(3, 70, programs: [P("old.exe", 1, 5), P("setup.exe", 99, 60, started: started)]);
        rig.Repeat(3, 10, programs: [P("old.exe", 1, 5)]);

        var lead = Assert.Single(rig.Closed).Programs[0];
        Assert.Equal(("setup.exe", true, false), (lead.Name, lead.NewlyStarted, lead.Background));
        Assert.Contains("setup.exe, just started,", Report(rig).Explanation);
    }

    [Fact]
    public void A_program_running_all_along_that_opens_one_more_process_is_not_newly_started()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, programs: [P("browser.exe", 1, 1)]);
        var started = rig.Now.AddSeconds(0.5);
        rig.Repeat(3, 70, programs: [P("browser.exe", 1, 1), P("browser.exe", 2, 60, started: started)]);
        rig.Repeat(3, 10, programs: [P("browser.exe", 1, 1)]);

        var lead = Assert.Single(rig.Closed).Programs[0];
        Assert.Equal(("browser.exe", false, true), (lead.Name, lead.NewlyStarted, lead.Background));
    }

    [Fact]
    public void A_process_whose_start_time_is_unknown_counts_as_old()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        var snap = new Snapshot { Time = rig.Now.AddSeconds(1) };
        snap.Cpu.TotalPercent = 70;
        snap.Cpu.CorePercent = Enumerable.Repeat(70.0, Cores).ToArray();
        snap.Processes.Add(new ProcessInfo { Name = "x.exe", Pid = 3, CpuPercent = 60, CreateTime = 0 });
        rig.Watch.Observe(snap, snap.Processes, 1);
        rig.Now = snap.Time;
        rig.Repeat(3, 10);
        Assert.True(Assert.Single(rig.Closed).Programs[0].Background);
    }

    [Fact]
    public void Core_spikes_never_put_a_program_on_record()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(3, 10), programs: [P("tool.exe", 5, 0.2)]);
        for (int i = 0; i < 5; i++)
        {
            rig.Repeat(2, 16, cores: CoresWith(3, 100), programs: [P("tool.exe", 5, 6.2)]);
            rig.Repeat(120, 10, cores: CoresWith(3, 10), programs: [P("tool.exe", 5, 0.2)]);
        }
        Assert.Equal(5, rig.Journal.Count);
        Assert.All(rig.Closed, c => Assert.True(c.Explained && c.Programs[0].Background));
        Assert.Empty(rig.Notes);
        Assert.Equal(0, rig.Journal.BackgroundLed("tool.exe", Noon));
    }

    [Fact]
    public void The_app_in_front_and_the_primary_app_are_in_focus()
    {
        var rig = new Rig { Foreground = 7 };
        rig.Repeat(30, 10, programs: [P("game.exe", 7, 5), P("enc.exe", 8, 1)]);
        rig.Repeat(3, 70, programs: [P("game.exe", 7, 65), P("enc.exe", 8, 1)]);
        rig.Repeat(3, 10, programs: [P("game.exe", 7, 5), P("enc.exe", 8, 1)]);
        var lead = Assert.Single(rig.Closed).Programs[0];
        Assert.Equal(("game.exe", true, false), (lead.Name, lead.InFocus, lead.Background));
        Assert.Contains("the app in front", Report(rig).Explanation);

        var primary = new Rig { Primary = 8 };
        primary.Repeat(30, 10, programs: [P("enc.exe", 8, 1)]);
        primary.Repeat(2, 70, programs: [P("enc.exe", 8, 61)]);
        primary.Repeat(3, 10, programs: [P("enc.exe", 8, 1)]);
        Assert.True(Assert.Single(primary.Closed).Programs[0].InFocus);
    }

    [Fact]
    public void A_core_spike_names_what_rose_at_the_same_moment_and_never_ties_it_to_the_core()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(3, 10), programs: [P("tool.exe", 5, 0.2)]);
        // 6 points of a 16-thread processor is 96% of one core.
        rig.Repeat(2, 16, cores: CoresWith(3, 100), programs: [P("tool.exe", 5, 6.2)]);
        rig.Repeat(3, 10, cores: CoresWith(3, 10), programs: [P("tool.exe", 5, 0.2)]);

        var spike = Assert.Single(rig.Closed);
        Assert.Equal((SpikeSignal.Core, 3, true), (spike.Signal, spike.Index, spike.Explained));
        string text = Report(rig).Explanation;
        Assert.Contains("Logical processor 3 went from 10% to 100%", text);
        Assert.Contains("Windows does not say which program ran on that core", text);
        Assert.Contains("at the same moment tool.exe, in the background, rose by 96% of one core", text);
        Assert.DoesNotContain("ran on core", text);
    }

    [Fact]
    public void A_core_spike_with_nobody_rising_says_so()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(3, 10));
        rig.Repeat(2, 15, cores: CoresWith(3, 100));
        rig.Repeat(3, 10, cores: CoresWith(3, 10));
        Assert.Contains("no program's use rose at the same moment", Report(rig).Explanation);
    }

    [Fact]
    public void A_graphics_spike_is_tied_to_graphics_use()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, gpu: 5, programs: [P("render.exe", 3, 2, gpu: 2), P("cpuhog.exe", 4, 1)]);
        rig.Repeat(3, 10, gpu: 90, programs: [P("render.exe", 3, 2, gpu: 85), P("cpuhog.exe", 4, 1)]);
        rig.Repeat(3, 10, gpu: 5, programs: [P("render.exe", 3, 2, gpu: 2), P("cpuhog.exe", 4, 1)]);
        var spike = Assert.Single(rig.Closed);
        Assert.Equal((SpikeSignal.Gpu, 0, 1), (spike.Signal, spike.Index, spike.Units));
        Assert.Equal("render.exe", Assert.Single(spike.Programs).Name);
        Assert.StartsWith("The graphics card went from 5% to 90%", Report(rig).Explanation);
    }

    [Fact]
    public void No_explanation_passes_judgement()
    {
        string[] never = ["malicious", "virus", "malware", "suspicious", "junk", "bloat", "kill", "end task", "ran on core"];
        var texts = new List<string>();
        foreach (var signal in Enum.GetValues<SpikeSignal>())
            foreach (bool explained in new[] { true, false })
                foreach (int programs in new[] { 0, 1 })
                    foreach (double? drivers in new double?[] { null, 3, 20 })
                        foreach (int units in new[] { 1, 2 })
                        {
                            var e = new SpikeEntry
                            {
                                Signal = signal, Index = 1, Units = units, Peak = 90, Baseline = 10, Seconds = 3, Explained = explained && programs > 0,
                                DriversPeak = drivers, DriversBaseline = 1, DriversRose = drivers > 10,
                                Programs = [.. Enumerable.Range(0, programs).Select(_ => new SpikeProgram { Name = "a.exe", Rise = 40, Share = 0.6, Background = true })],
                            };
                            texts.Add(SpikeJournal.Explain(e));
                        }
        foreach (string text in texts)
        {
            foreach (string word in never) Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".", text);
            Assert.DoesNotContain(". ", text); // one sentence
        }
        Assert.All(texts.Where(t => t.StartsWith("Logical processor", StringComparison.Ordinal)), t => Assert.Contains("same moment", t));
    }

    [Fact]
    public void A_program_that_comes_back_is_measured_against_what_it_did_lately_not_before_it_left()
    {
        // steady.exe ran at 30% for minutes, was gone for 100 s and came back at 50%: the processor went from 6%
        // to 55%, and that is steady.exe's doing, not "no program accounts for most of it".
        var rig = new Rig();
        rig.Repeat(120, 36, programs: [P("steady.exe", 10, 30), P("other.exe", 11, 6)]);
        rig.Repeat(100, 6, programs: [P("other.exe", 11, 6)]);
        rig.Repeat(3, 55, programs: [P("steady.exe", 12, 49), P("other.exe", 11, 6)]);
        rig.Repeat(3, 6, programs: [P("other.exe", 11, 6)]);

        var spike = Assert.Single(rig.Closed);
        Assert.InRange(spike.Baseline, 6, 8); // the processor's own usual level had nearly come down to 6
        Assert.True(spike.Explained);
        Assert.Equal("steady.exe", spike.Programs[0].Name);
        Assert.True(spike.Programs[0].Rise > 45, $"rise {spike.Programs[0].Rise}");
    }

    [Fact]
    public void A_program_gone_for_a_moment_keeps_most_of_its_usual_level()
    {
        var rig = new Rig();
        rig.Repeat(120, 40, programs: [P("steady.exe", 10, 30), P("other.exe", 11, 6)]);
        rig.Repeat(2, 10, programs: [P("other.exe", 11, 6)]);
        rig.Repeat(3, 85, programs: [P("steady.exe", 12, 35), P("hog.exe", 13, 44), P("other.exe", 11, 6)]);
        rig.Repeat(3, 40, programs: [P("steady.exe", 12, 30), P("other.exe", 11, 6)]);

        var spike = Assert.Single(rig.Closed);
        Assert.Equal("hog.exe", spike.Programs[0].Name);
        // About 2 s of decay on a 30 s level: steady.exe's rise is its own 5 points and a little more.
        var steady = spike.Programs.Single(p => p.Name == "steady.exe");
        Assert.InRange(steady.Rise, 5, 10);
    }

    // --- work the app in front hands to a helper ---

    [Fact]
    public void A_helper_the_app_in_front_started_is_in_focus()
    {
        // The editor in front builds in a long-lived compiler server it started.
        var rig = new Rig { Foreground = 7 };
        rig.Parents[20] = 7;
        var idle = new[] { P("devenv.exe", 7, 2), P("VBCSCompiler.exe", 20, 0.1) };
        var build = new[] { P("devenv.exe", 7, 2), P("VBCSCompiler.exe", 20, 60) };
        rig.Repeat(30, 10, programs: idle);
        for (int i = 0; i < 3; i++)
        {
            rig.Repeat(3, 72, programs: build);
            rig.Repeat(120, 10, programs: idle);
        }

        Assert.Equal(3, rig.Closed.Count);
        Assert.All(rig.Closed, c => Assert.Equal(("VBCSCompiler.exe", true, true, false), (c.Programs[0].Name, c.Programs[0].InFocus, c.Programs[0].StartedByFocus, c.Programs[0].Background)));
        Assert.Empty(rig.Notes);
        Assert.Equal(0, rig.Journal.BackgroundLed("VBCSCompiler.exe", Noon));
        Assert.Contains("VBCSCompiler.exe, started by the app in front,", SpikeJournal.Explain(rig.Closed[0]));
        Assert.Contains("VBCSCompiler.exe, started by the app in front,", rig.Journal.Report(rig.Now).Spikes[0].Explanation); // kept and sent
    }

    [Fact]
    public void A_helper_started_by_a_process_the_app_in_front_started_is_in_focus_too()
    {
        var rig = new Rig { Foreground = 7 };
        rig.Parents[15] = 7;  // devenv.exe -> MSBuild.exe
        rig.Parents[20] = 15; // MSBuild.exe -> VBCSCompiler.exe
        var idle = new[] { P("devenv.exe", 7, 2), P("MSBuild.exe", 15, 0.1), P("VBCSCompiler.exe", 20, 0.1) };
        rig.Repeat(30, 10, programs: idle);
        rig.Repeat(3, 72, programs: [P("devenv.exe", 7, 2), P("MSBuild.exe", 15, 0.1), P("VBCSCompiler.exe", 20, 60)]);
        rig.Repeat(3, 10, programs: idle);
        Assert.True(Assert.Single(rig.Closed).Programs[0].InFocus);

        // The primary app counts the same way.
        var primary = new Rig { Primary = 8 };
        primary.Parents[21] = 8;
        primary.Repeat(30, 10, programs: [P("game.exe", 8, 5), P("shadercache.exe", 21, 0.1)]);
        primary.Repeat(3, 72, programs: [P("game.exe", 8, 5), P("shadercache.exe", 21, 60)]);
        primary.Repeat(3, 10, programs: [P("game.exe", 8, 5), P("shadercache.exe", 21, 0.1)]);
        Assert.True(Assert.Single(primary.Closed).Programs[0].InFocus);
    }

    [Fact]
    public void Three_generations_down_or_a_parent_younger_than_its_child_is_not_the_app_in_front()
    {
        // Too far down: devenv -> a -> b -> c.
        var far = new Rig { Foreground = 7 };
        far.Parents[15] = 7;
        far.Parents[16] = 15;
        far.Parents[20] = 16;
        var idle = new[] { P("devenv.exe", 7, 2), P("a.exe", 15, 0), P("b.exe", 16, 0), P("c.exe", 20, 0.1) };
        far.Repeat(30, 10, programs: idle);
        far.Repeat(3, 72, programs: [P("devenv.exe", 7, 2), P("a.exe", 15, 0), P("b.exe", 16, 0), P("c.exe", 20, 60)]);
        far.Repeat(3, 10, programs: idle);
        Assert.True(Assert.Single(far.Closed).Programs[0].Background);

        // The helper's parent exited and its number went to the app now in front, which started later.
        var reused = new Rig { Foreground = 7 };
        reused.Parents[20] = 7;
        var later = Noon.AddHours(-1);
        reused.Repeat(30, 10, programs: [P("game.exe", 7, 2, started: later), P("helper.exe", 20, 0.1)]);
        reused.Repeat(3, 72, programs: [P("game.exe", 7, 2, started: later), P("helper.exe", 20, 60)]);
        reused.Repeat(3, 10, programs: [P("game.exe", 7, 2, started: later), P("helper.exe", 20, 0.1)]);
        var lead = Assert.Single(reused.Closed).Programs[0];
        Assert.Equal(("helper.exe", false, true), (lead.Name, lead.InFocus, lead.Background));
    }

    [Fact]
    public void With_the_shell_in_front_the_programs_it_started_are_not_in_focus()
    {
        var rig = new Rig { Foreground = 3 };
        rig.Parents[30] = 3;
        rig.Repeat(30, 10, programs: [P("explorer.exe", 3, 1), P("updater.exe", 30, 1)]);
        for (int i = 0; i < 3; i++)
        {
            rig.Repeat(2, 80, programs: [P("explorer.exe", 3, 1), P("updater.exe", 30, 71)]);
            rig.Repeat(120, 10, programs: [P("explorer.exe", 3, 1), P("updater.exe", 30, 1)]);
        }
        Assert.All(rig.Closed, c => Assert.True(c.Programs[0].Background));
        Assert.Equal("updater.exe", Assert.Single(rig.Notes).Program);
    }

    [Fact]
    public void A_background_rise_that_coincides_with_the_app_in_front_rising_is_never_put_on_record()
    {
        // The compiler server outlived the build node that started it, so parentage cannot tie it to the editor;
        // but the editor in front rose with it every time.
        var rig = new Rig { Foreground = 7 };
        rig.Parents[20] = 999; // exited long ago
        var idle = new[] { P("devenv.exe", 7, 2), P("VBCSCompiler.exe", 20, 0.1) };
        var build = new[] { P("devenv.exe", 7, 6), P("VBCSCompiler.exe", 20, 60) };
        rig.Repeat(30, 10, programs: idle);
        for (int i = 0; i < 4; i++)
        {
            rig.Repeat(3, 76, programs: build);
            rig.Repeat(120, 10, programs: idle);
        }

        Assert.Equal(4, rig.Closed.Count);
        Assert.All(rig.Closed, c =>
        {
            Assert.True(c.FocusRose);
            Assert.Equal(("VBCSCompiler.exe", true), (c.Programs[0].Name, c.Programs[0].Background));
        });
        Assert.Empty(rig.Notes);
        Assert.Equal(0, rig.Journal.BackgroundLed("VBCSCompiler.exe", Noon));
        Assert.Contains("VBCSCompiler.exe, in the background while the app in front also rose,", SpikeJournal.Explain(rig.Closed[0]));
    }

    [Fact]
    public void A_flat_app_in_front_does_not_hide_a_background_burst()
    {
        var rig = new Rig { Foreground = 7 };
        rig.Repeat(30, 10, programs: [P("game.exe", 7, 5), P("updater.exe", 3, 1)]);
        for (int i = 0; i < 3; i++)
        {
            rig.Repeat(2, 80, programs: [P("game.exe", 7, 6), P("updater.exe", 3, 71)]); // the game moved by 1 point
            rig.Repeat(120, 10, programs: [P("game.exe", 7, 5), P("updater.exe", 3, 1)]);
        }
        Assert.All(rig.Closed, c => Assert.False(c.FocusRose));
        Assert.Equal("updater.exe", Assert.Single(rig.Notes).Program);
    }

    [Fact]
    public void Spikes_with_and_without_the_app_in_front_rising_are_kept_apart()
    {
        var journal = new SpikeJournal();
        var first = Entry(Noon);
        var second = Entry(Noon.AddSeconds(20));
        second.FocusRose = true;
        journal.Add(first);
        journal.Add(second);
        Assert.Equal(2, journal.Count);
        Assert.Equal(1, journal.BackgroundLed("a.exe", Noon.AddHours(-1)));
    }

    [Fact]
    public void The_sampler_reads_which_process_started_which()
    {
        using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul")
        {
            UseShellExecute = false, CreateNoWindow = true,
        })!;
        try
        {
            using var sampler = new PcTuner.Core.Samplers.ProcessSampler();
            var snap = new Snapshot();
            sampler.Sample(snap, 1);
            var found = Assert.Single(snap.Processes, p => p.Pid == child.Id);
            Assert.Equal(Environment.ProcessId, found.ParentPid);
            var self = Assert.Single(snap.Processes, p => p.Pid == Environment.ProcessId);
            Assert.True(self.ParentPid > 0);
            Assert.True(self.CreateTime <= found.CreateTime);
        }
        finally
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit(5000);
        }
    }

    [Fact]
    public void The_parent_is_not_sent_to_the_dashboard()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(new ProcessInfo { Pid = 5, Name = "a.exe", ParentPid = 4 }, SnapshotJson.Options);
        Assert.DoesNotContain("arent", json);
    }

    // --- the ledger ---

    [Fact]
    public void Repeated_background_spikes_from_one_program_go_on_its_record()
    {
        var rig = new Rig();
        var quiet = new[] { P("updater.exe", 3, 1) };
        var burst = new[] { P("updater.exe", 3, 71) };
        rig.Repeat(30, 10, programs: quiet);
        for (int i = 0; i < 3; i++)
        {
            rig.Repeat(2, 80, programs: burst);
            rig.Repeat(120, 10, programs: quiet); // two minutes apart: not merged, still within the hour
        }

        Assert.Equal(3, rig.Journal.Count);
        var note = Assert.Single(rig.Notes);
        Assert.Equal(("updater.exe", OffenceKind.BackgroundBursts, 3.0), (note.Program, note.Kind, note.Measure));
        Assert.Contains("same moment", note.Detail);

        var ledger = new Ledger(null, () => rig.Now, TimeZoneInfo.Utc);
        foreach (var n in rig.Notes) ledger.Note(n);
        var record = Assert.Single(ledger.Report(rig.Now).Offenders);
        Assert.Equal(OffenceKind.BackgroundBursts, Assert.Single(record.Offences).Kind);
        Assert.StartsWith("Had repeated bursts in the background", record.Summary);
    }

    [Theory]
    [InlineData("game.exe", 7)]  // in front
    [InlineData("dwm.exe", 3)]   // never counted as background
    public void Spikes_from_the_app_in_front_or_from_Windows_itself_are_not_put_on_record(string name, int pid)
    {
        var rig = new Rig { Foreground = 7 };
        rig.Repeat(30, 10, programs: [P(name, pid, 1)]);
        for (int i = 0; i < 4; i++)
        {
            rig.Repeat(2, 80, programs: [P(name, pid, 71)]);
            rig.Repeat(120, 10, programs: [P(name, pid, 1)]);
        }
        Assert.Equal(4, rig.Journal.Count);
        Assert.Empty(rig.Notes);
    }

    [Fact]
    public void A_ledger_with_the_new_kind_is_saved_and_read_back()
    {
        string folder = TempFolder();
        try
        {
            string path = Path.Combine(folder, "ledger.json");
            var ledger = new Ledger(path, () => Noon, TimeZoneInfo.Utc);
            ledger.Note(new Offence("updater.exe", OffenceKind.BackgroundBursts, Noon, 3, "spikes in an hour", "d"));
            ledger.Note(new Offence("leaky.exe", OffenceKind.MemoryLeak, Noon, 3, "MB/min", "d"));
            ledger.Save(Noon, force: true);
            Assert.Contains("\"backgroundBursts\"", File.ReadAllText(path));

            var again = new Ledger(path, () => Noon, TimeZoneInfo.Utc);
            Assert.Equal(LoadOutcome.Read, again.LoadOutcome);
            var kinds = again.Report(Noon).Offenders.SelectMany(o => o.Offences).Select(o => o.Kind).Order().ToList();
            Assert.Equal([OffenceKind.MemoryLeak, OffenceKind.BackgroundBursts], kinds);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_new_kind_keeps_the_numbers_of_the_old_ones_on_the_wire()
    {
        Assert.Equal(9, (int)OffenceKind.Other);
        Assert.Equal(10, (int)OffenceKind.BackgroundBursts);
    }

    // --- merging and caps ---

    private static SpikeEntry Entry(DateTimeOffset at, string? lead = "a.exe", SpikeSignal signal = SpikeSignal.Cpu, double peak = 80, int index = -1) => new()
    {
        At = at, LastAt = at, Signal = signal, Index = index, Indexes = index >= 0 ? [index] : [], Peak = peak, Baseline = 10, Seconds = 2,
        Explained = lead is not null,
        Programs = lead is null ? [] : [new SpikeProgram { Name = lead, Rise = 60, Share = 0.9, Background = true }],
    };

    [Fact]
    public void Repeats_of_the_same_cause_within_a_minute_are_one_entry_with_a_count()
    {
        var journal = new SpikeJournal();
        journal.Add(Entry(Noon));
        journal.Add(Entry(Noon.AddSeconds(30), peak: 95));
        journal.Add(Entry(Noon.AddSeconds(80)));                         // within a minute of the last one
        journal.Add(Entry(Noon.AddSeconds(100), lead: "b.exe"));         // another cause
        journal.Add(Entry(Noon.AddSeconds(105), signal: SpikeSignal.Gpu)); // another kind of reading
        journal.Add(Entry(Noon.AddSeconds(110), lead: null));            // nobody explains it
        journal.Add(Entry(Noon.AddSeconds(200)));                         // two minutes after the last of them

        var spikes = journal.Report(Noon.AddSeconds(200)).Spikes;
        Assert.Equal(5, spikes.Count);
        var merged = spikes.Single(s => s.Times == 3);
        Assert.Equal((Noon, Noon.AddSeconds(80), 95.0), (merged.At, merged.LastAt, merged.Peak));
        Assert.Equal(Noon.AddSeconds(200), spikes[0].LastAt); // newest first
    }

    [Fact]
    public void Core_spikes_of_one_cause_on_different_cores_are_merged_and_list_every_core()
    {
        var journal = new SpikeJournal();
        journal.Add(Entry(Noon, signal: SpikeSignal.Core, index: 3));
        journal.Add(Entry(Noon.AddSeconds(10), signal: SpikeSignal.Core, index: 9));
        var spike = Assert.Single(journal.Report(Noon).Spikes);
        Assert.Equal((2, 3), (spike.Times, spike.Index));
        Assert.Equal([3, 9], spike.Indexes);
    }

    [Fact]
    public void At_most_300_entries_and_7_days_are_kept()
    {
        var journal = new SpikeJournal();
        for (int i = 0; i < 400; i++) journal.Add(Entry(Noon.AddMinutes(2 * i), lead: $"p{i}.exe"));
        var last = Noon.AddMinutes(2 * 399);
        var info = journal.Report(last, max: 1000);
        Assert.Equal((300, 300), (info.Kept, info.Spikes.Count));
        Assert.Equal(Noon.AddMinutes(200), info.Since); // the oldest 100 went
        Assert.Equal(60, journal.Report(last).Spikes.Count); // what is sent is capped

        var week = new SpikeJournal();
        week.Add(Entry(Noon));
        week.Add(Entry(Noon.AddDays(3), lead: "b.exe"));
        week.Add(Entry(Noon.AddDays(7.5), lead: "c.exe"));
        Assert.Equal(2, week.Count);
        Assert.Equal(1, week.Report(Noon.AddDays(10.5)).Kept);
    }

    // --- the file ---

    [Fact]
    public void The_journal_is_saved_and_read_back()
    {
        string folder = TempFolder();
        try
        {
            string path = Path.Combine(folder, "spikes.json");
            var journal = new SpikeJournal(path, () => Noon);
            Assert.Equal(LoadOutcome.Missing, journal.LoadOutcome);
            var spike = Entry(Noon, signal: SpikeSignal.Core, index: 5);
            spike.Units = 16;
            spike.DriversPeak = double.NaN; // a counter that misread must not stop the file being written
            spike.Programs[0].Name = @"C:\Users\somebody\AppData\Local\a.exe";
            journal.Add(spike);
            journal.Add(Entry(Noon.AddMinutes(5), lead: null));
            journal.Save(Noon.AddMinutes(5), force: true);
            Assert.DoesNotContain("somebody", File.ReadAllText(path));

            var again = new SpikeJournal(path, () => Noon.AddMinutes(6));
            Assert.Equal(LoadOutcome.Read, again.LoadOutcome);
            var spikes = again.Report(Noon.AddMinutes(6)).Spikes;
            Assert.Equal(2, spikes.Count);
            var core = spikes.Single(s => s.Signal == SpikeSignal.Core);
            Assert.Equal((5, 16, "a.exe", (double?)null), (core.Index, core.Units, core.Programs[0].Name, core.DriversPeak));
            Assert.Equal([5], core.Indexes);
            Assert.NotEmpty(core.Explanation);

            // Read a week later, nothing is left.
            Assert.Equal(0, new SpikeJournal(path, () => Noon.AddDays(8)).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_journal_starts_empty()
    {
        string folder = TempFolder();
        try
        {
            string path = Path.Combine(folder, "spikes.json");
            File.WriteAllText(path, "{ \"schema\": 1, \"data\": { \"entries\": [ {\"peak\": 1} ] }, \"sha256\": \"00\" }");
            var journal = new SpikeJournal(path, () => Noon);
            Assert.Equal(LoadOutcome.Damaged, journal.LoadOutcome);
            Assert.Equal(0, journal.Count);
            Assert.Single(Directory.GetFiles(folder, "spikes.json.damaged-*"));

            journal.Add(Entry(Noon));
            journal.Save(Noon, force: true);
            Assert.Equal(1, new SpikeJournal(path, () => Noon).Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_file_with_strange_contents_is_cleaned_on_reading()
    {
        string folder = TempFolder();
        try
        {
            // A file with a good checksum but contents no build would write: too many programs, paths, numbers
            // out of range, an unknown kind of reading, and an empty entry.
            string path = Path.Combine(folder, "spikes.json");
            string programs = string.Join(",", Enumerable.Range(0, 9).Select(i => $$"""{"name":"C:\\x\\p{{i}}.exe","share":7,"rise":1}"""));
            string data = $$"""{"entries":[{"at":"2026-12-01T11:00:00+00:00","signal":"cpu","index":4,"times":-4,"seconds":-1,"peak":90,"programs":[{{programs}},null],"explanation":"planted"},{"at":"2026-12-01T11:00:00+00:00","signal":7},null]}""";
            string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data)));
            File.WriteAllText(path, $$"""{"schema":1,"savedAt":"2026-12-01T11:00:00+00:00","sha256":"{{hash}}","data":{{data}}}""");

            var journal = new SpikeJournal(path, () => Noon);
            Assert.Equal(LoadOutcome.Read, journal.LoadOutcome);
            var spike = Assert.Single(journal.Report(Noon).Spikes);
            Assert.Equal((5, 1, 0.0, -1, "p0.exe"), (spike.Programs.Count, spike.Times, spike.Seconds, spike.Index, spike.Programs[0].Name));
            Assert.Equal(1.0, spike.Programs[0].Share);
            Assert.DoesNotContain("planted", spike.Explanation);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    // --- sleep and start ---

    [Fact]
    public void Nothing_is_judged_before_the_usual_level_has_warmed_up()
    {
        var rig = new Rig();
        rig.Step(0, elapsed: 0); // priming
        rig.Repeat(3, 10);
        rig.Repeat(3, 90);
        rig.Repeat(3, 10);
        Assert.Empty(rig.Closed);
    }

    [Fact]
    public void A_priming_sample_after_a_sleep_closes_what_was_open_and_starts_again()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        rig.Step(90);
        Assert.True(rig.Watch.InSpike);

        rig.Now = rig.Now.AddHours(8);
        rig.Step(95, elapsed: 0); // the PC slept: this sample only restarts the counters
        Assert.False(rig.Watch.InSpike);
        Assert.Single(rig.Closed); // what was open is kept as far as it went

        // The level after waking is new; a high reading straight away is not a spike, nor is a priming sample.
        rig.Repeat(5, 90);
        rig.Step(95, elapsed: 0);
        rig.Repeat(5, 10);
        Assert.Single(rig.Closed);
    }

    [Fact]
    public void Cores_that_were_missing_for_one_sample_warm_up_again_before_they_are_judged()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, cores: CoresWith(3, 10));
        rig.Step(10, cores: []);              // the sampler had no per-core readings this once
        rig.Step(10, cores: CoresWith(3, 10)); // one sample of usual level
        rig.Step(16, cores: CoresWith(3, 100));
        rig.Repeat(3, 10, cores: CoresWith(3, 10));
        Assert.Empty(rig.Closed);

        // Once warmed up again, the same rise is a spike.
        rig.Repeat(15, 10, cores: CoresWith(3, 10));
        rig.Step(16, cores: CoresWith(3, 100));
        rig.Repeat(3, 10, cores: CoresWith(3, 10));
        Assert.Equal(SpikeSignal.Core, Assert.Single(rig.Closed).Signal);
    }

    [Fact]
    public void A_graphics_card_that_was_missing_for_one_sample_warms_up_again_before_it_is_judged()
    {
        var rig = new Rig();
        rig.Repeat(30, 10, gpu: 10);
        rig.Step(10, gpu: null);
        rig.Step(10, gpu: 10);
        rig.Step(10, gpu: 90);
        rig.Repeat(3, 10, gpu: 10);
        Assert.Empty(rig.Closed);

        rig.Repeat(15, 10, gpu: 10);
        rig.Step(10, gpu: 90);
        rig.Repeat(3, 10, gpu: 10);
        Assert.Equal(SpikeSignal.Gpu, Assert.Single(rig.Closed).Signal);
    }

    [Fact]
    public void Elapsed_zero_or_not_a_number_never_creates_a_spike()
    {
        var rig = new Rig();
        rig.Repeat(30, 10);
        rig.Step(99, elapsed: 0);
        rig.Step(99, elapsed: double.NaN);
        rig.Repeat(5, 10);
        Assert.Empty(rig.Closed);
    }

    // --- wiring ---

    private sealed class Pretend(Func<int, double> cpu) : ISampler
    {
        private int _n;
        public void Sample(Snapshot snapshot, double elapsedSeconds)
        {
            double value = cpu(_n++);
            snapshot.Cpu.TotalPercent = value;
            snapshot.Cpu.CorePercent = [value, value];
            snapshot.Processes.Add(new ProcessInfo { Pid = 50, Name = "burst.exe", CpuPercent = value - 5 });
        }
        public void Dispose() { }
    }

    [Fact]
    public void The_collector_sends_the_spikes_when_they_change_and_every_30_samples()
    {
        int at = 0;
        using var collector = new SnapshotCollector([new Pretend(n => n is >= 20 and < 23 ? 90 : 10)], seconds: () => at++);
        collector.Spikes = new SpikeWatch(new RuleSettings(), new SpikeJournal());
        var sent = new List<(int Sample, SpikeInfo Info)>();
        for (int i = 0; i < 70; i++)
            if (collector.Collect() is { Spikes: { } info }) sent.Add((i, info));

        Assert.True(sent.Count >= 2);
        var withSpike = sent.First(s => s.Info.Spikes.Count > 0);
        Assert.InRange(withSpike.Sample, 23, 30);
        var lead = Assert.Single(withSpike.Info.Spikes).Programs[0];
        Assert.Equal("burst.exe", lead.Name);
        Assert.All(sent.Zip(sent.Skip(1)), pair => Assert.InRange(pair.Second.Sample - pair.First.Sample, 1, 30));
    }

    private static SpikeEntry Report(Rig rig) => Assert.Single(rig.Journal.Report(rig.Now).Spikes);

    private static string TempFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "pctuner-spikes-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
