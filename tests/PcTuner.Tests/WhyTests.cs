using System.IO;
using PcTuner.App;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Guided;
using PcTuner.Core.Why;

namespace PcTuner.Tests;

/// <summary>
/// "What is using it, and why": the totals by program, the report for a part, the catalog of words, the
/// findings for a part that is busy while nothing demanding runs, and the checks of their step-by-step fixes.
/// </summary>
public class WhyTests
{
    private const long Gb = 1L << 30, Mb = 1L << 20;
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 20, 0, 0, TimeSpan.Zero);

    private static ProcessInfo P(int pid, string name, double cpu = 0, double d3 = 0, double decode = 0, double encode = 0, double vramGb = 0) => new()
    {
        Pid = pid, Name = name, CpuPercent = cpu, VramBytes = (long)(vramGb * Gb),
        GpuEngines = d3 + decode + encode > 0 ? [d3, 0, 0, decode, encode, 0] : null,
    };

    /// <summary>A quiet desktop like the one this was built for: wallpaper, PcTuner and the compositor on the card.</summary>
    private static List<ProcessInfo> Desktop(double wallpaper = 24, double tuner = 20, double compositor = 19) =>
    [
        P(1, "wallpaper64.exe", cpu: 2, d3: wallpaper, vramGb: 0.3), P(2, "PcTuner.App.exe", cpu: 2, d3: tuner, vramGb: 0.25),
        P(3, "dwm.exe", cpu: 1, d3: compositor, vramGb: 0.5), P(4, "browser.exe", cpu: 1.5, d3: 0.6), P(5, "browser.exe", cpu: 2.5), P(6, "browser.exe", cpu: 0.5),
        P(7, "mystery.exe", cpu: 3),
    ];

    private static UseInfo UseOf(List<ProcessInfo> processes, double cpuTotal = 15, int foreground = 0) =>
        new UseTracker().Observe(processes, cpuTotal, foreground, 1);

    private static Snapshot Sample(List<ProcessInfo> processes, double driver = 42, double cpu = 15, int foreground = 0, int primary = 0)
    {
        var s = Scenario.Snap(cpu: cpu, gpu: driver, processes: [.. processes]);
        s.Use = UseOf(processes, cpu, foreground);
        if (primary != 0) s.Workload = new WorkloadInfo { PrimaryPid = primary, PrimaryName = processes.First(p => p.Pid == primary).Name };
        return s;
    }

    // --- engines ---

    [Theory]
    [InlineData("3D", GpuEngineKind.ThreeD)]
    [InlineData("3d", GpuEngineKind.ThreeD)]
    [InlineData("Graphics_1", GpuEngineKind.ThreeD)]
    [InlineData("VideoDecode", GpuEngineKind.VideoDecode)]
    [InlineData("videoencode", GpuEngineKind.VideoEncode)]
    [InlineData("Copy", GpuEngineKind.Copy)]
    [InlineData("Compute_0", GpuEngineKind.Compute)]
    [InlineData("Cuda", GpuEngineKind.Compute)]
    [InlineData("Security", GpuEngineKind.Other)]
    [InlineData("", GpuEngineKind.Other)]
    public void An_engine_type_from_a_counter_name_is_sorted_into_its_kind(string type, GpuEngineKind kind) => Assert.Equal(kind, GpuEngines.Parse(type));

    [Fact]
    public void A_programs_figure_is_its_busiest_engine_not_its_engines_added_up()
    {
        // Task Manager's column: decoding at 23% and drawing at 10% reads 23%, on the video decode engine.
        Assert.Equal(((int)GpuEngineKind.VideoDecode, 23.0), GpuEngines.Busiest([10, 0, 0, 23, 0, 0]));
        Assert.Equal((-1, 0.0), GpuEngines.Busiest(null));
        Assert.Equal((-1, 0.0), GpuEngines.Busiest([0, 0, 0, 0, 0, 0]));
        Assert.Equal(GpuEngines.Kinds, GpuEngines.Keys.Length);
        Assert.Equal(GpuEngines.Kinds, Enum.GetValues<GpuEngineKind>().Length);
    }

    // --- totals by program ---

    [Fact]
    public void Processes_of_one_program_are_added_up_and_counted()
    {
        var use = UseOf(Desktop());
        var browser = use.Programs.Single(p => p.Name == "browser.exe");
        Assert.Equal(3, browser.Processes);
        Assert.Equal(4.5, browser.Cpu, 3);
        Assert.Equal(0.6, browser.Gpu, 3);
        Assert.Equal(12.5, use.CpuPrograms, 3);
    }

    [Fact]
    public void The_engine_totals_are_the_programs_shares_added_up()
    {
        var use = UseOf(Desktop());
        Assert.Equal(63.6, use.GpuEngines[(int)GpuEngineKind.ThreeD], 3);
        Assert.Equal(use.GpuEngines[0], use.Programs.Sum(p => GpuEngines.At(p.Engines, 0)), 3);
        Assert.Null(use.Programs.Single(p => p.Name == "mystery.exe").Engines); // never used the card
    }

    [Fact]
    public void The_last_minute_follows_a_change_slowly_and_the_figure_for_now_quickly()
    {
        var tracker = new UseTracker();
        UseInfo use = new();
        for (int i = 0; i < 60; i++) use = tracker.Observe([P(1, "a.exe", cpu: 10, d3: 40)], 12, 0, 1);
        Assert.Equal(10, use.Programs[0].CpuMinute, 1);
        Assert.Equal(60, use.MinuteSeconds);

        for (int i = 0; i < 10; i++) use = tracker.Observe([P(1, "a.exe", cpu: 50, d3: 80)], 52, 0, 1);
        var a = use.Programs[0];
        Assert.InRange(a.Cpu, 43, 50);        // nearly there after ten seconds
        Assert.InRange(a.CpuMinute, 18, 26);  // still mostly the old level
        Assert.InRange(a.GpuMinute, 48, 56);
        Assert.InRange(use.GpuEnginesMinute[0], 48, 56);
    }

    [Fact]
    public void The_program_in_front_is_named_and_always_sent()
    {
        var processes = Enumerable.Range(1, 40).Select(i => P(i, $"busy{i}.exe", cpu: 1 + i * 0.1)).ToList();
        processes.Add(P(99, "quiet.exe", cpu: 0.2));
        var use = UseOf(processes, foreground: 99);
        Assert.Equal("quiet.exe", use.Foreground);
        Assert.Contains(use.Programs, p => p.Name == "quiet.exe");
        Assert.True(use.Programs.Count <= UseTracker.PerAxis + 1); // the heaviest on the processor, and the one in front
        Assert.Equal("", UseOf(processes, foreground: 12345).Foreground);
    }

    [Fact]
    public void A_program_that_has_gone_runs_down_and_is_forgotten()
    {
        var tracker = new UseTracker();
        tracker.Observe([P(1, "gone.exe", cpu: 30, d3: 30)], 30, 0, 1);
        UseInfo use = new();
        for (int i = 0; i < 20; i++) use = tracker.Observe([P(2, "stays.exe", cpu: 1)], 1, 0, 1);
        Assert.InRange(use.Programs.Single(p => p.Name == "gone.exe").CpuMinute, 10, 20);
        Assert.Equal(0, use.Programs.Single(p => p.Name == "gone.exe").Processes);
        for (int i = 0; i < 400; i++) use = tracker.Observe([P(2, "stays.exe", cpu: 1)], 1, 0, 1);
        Assert.DoesNotContain(use.Programs, p => p.Name == "gone.exe");
        Assert.Empty(use.GpuEngines); // nothing is using the card any more
    }

    [Fact]
    public void The_totals_travel_on_the_wire_and_a_line_without_them_still_reads()
    {
        var s = Sample(Desktop(), foreground: 2);
        string line = System.Text.Json.JsonSerializer.Serialize(s, SnapshotJson.Options);
        var back = SnapshotJson.Parse(line)!;
        Assert.Equal("PcTuner.App.exe", back.Use!.Foreground);
        Assert.Equal(s.Use!.GpuEngines, back.Use.GpuEngines);
        Assert.Equal(24, back.Use.Programs.Single(p => p.Name == "wallpaper64.exe").Gpu, 3);
        // A program that does not use the card costs the line nothing for it, and the list by process is as it was.
        Assert.DoesNotContain("engines", line[line.IndexOf("mystery.exe", line.IndexOf("\"use\""), StringComparison.Ordinal)..].Split('}')[0]);
        Assert.DoesNotContain("gpuEngines\":[", line[..line.IndexOf("\"use\"", StringComparison.Ordinal)]);

        var old = SnapshotJson.Parse("""{"time":"2026-03-01T20:00:00+00:00","cpu":{"totalPercent":12},"memory":{"totalBytes":100}}""")!;
        Assert.Null(old.Use);
        Assert.Null(old.Memory.FreeBytes);
        Assert.Contains("does not send", WhyBuilder.Build(WhyPart.Processor, old, new WhyContext()).Missing);
    }

    // --- the report ---

    [Theory]
    [InlineData("cpu.total", WhyPart.Processor, -1)]
    [InlineData("cpu.core.7", WhyPart.Processor, 7)]
    [InlineData("gpu.0.util", WhyPart.Graphics, 0)]
    [InlineData("gpu.1.temp", WhyPart.Graphics, 1)]
    [InlineData("gpu.0.vram", WhyPart.GraphicsMemory, 0)]
    [InlineData("mem.used", WhyPart.Memory, -1)]
    [InlineData("mem.commit", WhyPart.Commit, -1)]
    public void The_parts_of_the_drawing_that_have_users_are_known_by_their_tags(string tag, WhyPart part, int index)
    {
        Assert.Equal(part, WhyBuilder.PartOf(tag, out int at));
        Assert.Equal(index, at);
    }

    [Theory]
    [InlineData("cpu.clock")]
    [InlineData("disk.C.busy")]
    [InlineData("net.recv")]
    [InlineData("app:chrome.exe")]
    [InlineData("gpu.x.util")]
    public void Other_places_have_no_such_panel(string tag) => Assert.Null(WhyBuilder.PartOf(tag, out _));

    [Fact]
    public void The_graphics_card_lists_who_is_using_it_with_shares_that_add_up()
    {
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(), driver: 42, foreground: 2), new WhyContext());

        Assert.Equal("Windows counts 64% of the card's 3D engine in use.", report.Headline);
        Assert.Equal(["wallpaper64.exe", "PcTuner.App.exe", "dwm.exe", "browser.exe"], report.Users.Select(u => u.Name));
        Assert.Equal(["24%", "20%", "19%", "1%"], report.Users.Select(u => u.Figure));
        Assert.Equal("Desktop Window Manager", report.Users[2].Label);
        Assert.Equal(["in front"], report.Users[1].Tags);
        Assert.Equal(["background"], report.Users[0].Tags);
        Assert.Contains("add up to 64 of 64%.", report.Remainder);
        Assert.Contains("as Task Manager shows it", report.Remainder);
        // The driver's figure is another count: it is named as such, and nothing is subtracted from it.
        Assert.Contains(report.Facts, f => f.Contains("driver's own figure is 42%") && f.Contains("need not agree"));
        Assert.DoesNotContain("not attributed", report.Remainder);
        Assert.InRange(report.Users[0].Share, 0.36, 0.39);
        Assert.True(report.Users.Sum(u => u.Share) <= 1.0001);
    }

    [Fact]
    public void What_the_list_leaves_out_and_what_windows_does_not_attribute_are_said_apart()
    {
        var many = Enumerable.Range(1, 9).Select(i => P(i, $"app{i}.exe", d3: 10 - i)).ToList();
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(many, driver: 80), new WhyContext());
        Assert.Equal(WhyBuilder.UsersShown, report.Users.Count);
        // 9+8+...+1 = 45 on the engine; the six listed are 9+8+7+6+5+4 = 39.
        Assert.Contains("add up to 39 of 45%; other programs use the other 6%.", report.Remainder);
        Assert.Contains("35 points higher than any engine's total: that part is not attributed to a program by Windows", report.Remainder);
    }

    [Fact]
    public void Each_engine_is_named_and_video_engines_get_their_own_line()
    {
        List<ProcessInfo> processes = [P(1, "wallpaper64.exe", d3: 10, decode: 24), P(2, "Encoder.exe", d3: 3, encode: 22), P(3, "dwm.exe", d3: 17)];
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(processes), new WhyContext());

        Assert.Equal("Windows counts 30% of the card's 3D engine in use.", report.Headline);
        Assert.Contains(report.Facts, f => f.Contains("video decode 24%, video encode 22%"));
        var wallpaper = report.Users[0];
        Assert.Equal(("wallpaper64.exe", "24%"), (wallpaper.Name, wallpaper.Figure));
        Assert.StartsWith("video decode  ·  3D 10%", wallpaper.Detail);
        Assert.Contains(report.Why, l => l.Program == "wallpaper64" && l.Text.Contains("animated wallpaper") && l.Basis.Contains("known programs"));
        Assert.Contains(report.Why, l => l.Program == "wallpaper64" && l.Text.Contains("24% for wallpaper64 on the video decode engine") && l.Basis == "Windows reports the engine");
        Assert.Contains(report.Why, l => l.Program == "Encoder" && l.Text.Contains("video encode engine, which is what recording"));
        Assert.Contains(report.Suggestions, x => x.Id == "recording-is-on" && x.Text.Contains("22%"));
        // The sum is of one engine, and says which: a figure from another engine is not added to it.
        Assert.Contains("On the 3D engine the programs listed add up to 30 of 30%", report.Remainder);
    }

    [Fact]
    public void The_monitors_are_named_when_they_were_read_and_left_out_when_not()
    {
        var s = Sample(Desktop());
        var with = WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext { Displays = [new(1, 2560, 1440, 144, 144), new(2, 1920, 1080, 60, 60), new(3, 1920, 1080, 60, 60)] });
        Assert.Contains(with.Why, l => l.Text.Contains("the number of monitors (3 here: 144, 60 and 60 Hz)."));
        var without = WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext());
        Assert.Contains(without.Why, l => l.Text.EndsWith("the number of monitors."));
        Assert.Equal(" (one here, at 60 Hz)", WhyBuilder.Displays([new(1, 1920, 1080, 60, 60)]));
    }

    [Fact]
    public void A_program_nobody_has_described_gets_an_honest_general_line()
    {
        List<ProcessInfo> processes = [P(1, "mystery.exe", cpu: 12, d3: 30, vramGb: 1), P(2, "front.exe", cpu: 5, d3: 12), P(3, "Game.exe", cpu: 20, d3: 40)];
        var s = Sample(processes, foreground: 2, primary: 3);

        var card = WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext());
        Assert.Contains(card.Why, l => l.Text == "mystery is using the 3D engine (30%) while it is not the window in front. PcTuner does not know this program.");
        Assert.Contains(card.Why, l => l.Text.StartsWith("front is the window in front and is using the 3D engine (12%)"));
        Assert.Contains(card.Why, l => l.Text.StartsWith("Game is the program PcTuner's analysis is centred on"));
        Assert.Equal(["in focus"], card.Users.Single(u => u.Name == "Game.exe").Tags);

        var processor = WhyBuilder.Build(WhyPart.Processor, s, new WhyContext());
        Assert.Contains(processor.Why, l => l.Text.Contains("mystery is using 12% of the processor while it is not the window in front. PcTuner does not know this program."));
        var memory = WhyBuilder.Build(WhyPart.GraphicsMemory, s, new WhyContext());
        Assert.Contains(memory.Why, l => l.Text == "mystery holds 1.0 GB of the card's memory. PcTuner does not know this program.");
    }

    [Fact]
    public void The_processor_groups_programs_and_says_what_no_program_accounts_for()
    {
        var s = Sample(Desktop(), cpu: 20);
        s.Cpu.DpcPercent = 1.5;
        s.Cpu.InterruptPercent = 0.5;
        s.Cpu.CorePercent = [.. Enumerable.Repeat(12.0, 15), 60];
        var report = WhyBuilder.Build(WhyPart.Processor, s, new WhyContext { Core = 15, OnRecord = new Dictionary<string, string> { ["mystery.exe"] = "Busy in the background on 4 days." } });

        Assert.Equal("The processor is 20% busy.", report.Headline);
        Assert.Equal("browser.exe", report.Users[0].Name);
        Assert.Equal("4.5%", report.Users[0].Figure);
        Assert.Equal("3 processes", report.Users[0].Detail);
        Assert.Contains("on record", report.Users.Single(u => u.Name == "mystery.exe").Tags);
        Assert.Contains(report.Facts, f => f.StartsWith("Logical processor 15 is at 60%."));
        Assert.Contains(report.Facts, f => f.StartsWith("1 of its 16 logical processors is above half busy; the busiest is at 60%."));
        Assert.Contains(report.Facts, f => f == "Drivers (DPC and interrupts) take 2.0% of it. No program owns that time.");
        Assert.Contains("add up to 12.5 of the 12.5% that programs account for.", report.Remainder);
        Assert.Contains("the other 7.5% is not attributed to a program by Windows", report.Remainder);
        Assert.Contains(report.Why, l => l.Text.Contains("browser is a web browser running as 3 processes"));
        Assert.Contains(report.Suggestions, x => x.Id == "on-record:mystery.exe" && x.View == "record" && x.Text.Contains("Busy in the background on 4 days."));
    }

    [Fact]
    public void One_full_logical_processor_on_a_quiet_processor_is_called_one_busy_thread()
    {
        var s = Sample([P(1, "solver.exe", cpu: 6.2)], cpu: 8);
        s.Cpu.CorePercent = [.. Enumerable.Repeat(2.0, 15), 99];
        var report = WhyBuilder.Build(WhyPart.Processor, s, new WhyContext());
        Assert.Contains(report.Facts, f => f.EndsWith("That is the shape of one busy thread, not of a full processor."));
        Assert.Contains(report.Suggestions, x => x.Id == "one-thread" && x.Note);

        s.Cpu.CorePercent = [.. Enumerable.Repeat(95.0, 16)];
        s.Cpu.TotalPercent = 95;
        var full = WhyBuilder.Build(WhyPart.Processor, s, new WhyContext());
        Assert.Contains(full.Facts, f => f.EndsWith("The load is spread over all of them."));
        Assert.DoesNotContain(full.Suggestions, x => x.Id == "one-thread");
    }

    private static Snapshot MemorySample()
    {
        var s = Scenario.Snap();
        s.Memory = new MemoryInfo
        {
            TotalBytes = 32 * Gb, AvailableBytes = 19 * Gb, FreeBytes = 6 * Gb, ModifiedBytes = 300 * Mb, CompressedBytes = 900 * Mb,
            CommitBytes = 24 * Gb, CommitLimitBytes = 40 * Gb, PrivateBytes = 16 * Gb, KernelBytes = 3 * Gb, PageFileBytes = 8 * Gb, PageFileUsedBytes = 1 * Gb,
        };
        s.Programs =
        [
            new ProgramUse { Name = "browser.exe", Processes = 34, PrivateBytes = 7 * Gb, WorkingSetBytes = 5 * Gb, ChangeBytes = 20 * Mb, ChangeMinutes = 10 },
            new ProgramUse { Name = "leaky.exe", Processes = 1, PrivateBytes = 2 * Gb, WorkingSetBytes = 6 * Gb, ChangeBytes = 1200 * Mb, ChangeMinutes = 10 },
            new ProgramUse { Name = "small.exe", Processes = 1, PrivateBytes = 10 * Mb, WorkingSetBytes = 12 * Mb },
        ];
        return s;
    }

    [Fact]
    public void Memory_says_what_is_in_use_what_is_only_cached_and_who_holds_it()
    {
        var report = WhyBuilder.Build(WhyPart.Memory, MemorySample(), new WhyContext());

        Assert.Equal("13.0 GB of 32.0 GB of RAM is in use (41%).", report.Headline);
        Assert.Contains(report.Facts, f => f.StartsWith("900 MB of that is compressed memory"));
        Assert.Contains(report.Facts, f => f.StartsWith("13.0 GB is cached (standby)") && f.EndsWith("6.0 GB is free."));
        Assert.Contains(report.Facts, f => f.StartsWith("300 MB is waiting to be written to disk"));
        Assert.Contains(report.Facts, f => f.StartsWith("24.0 GB of 40.0 GB is promised to programs (commit), 60% of the limit."));
        Assert.Contains(report.Facts, f => f.StartsWith("The page file holds 1.0 GB of its 8.0 GB"));
        // By what is in RAM now, so the leaking program is first here; a program too small to matter is not listed.
        Assert.Equal(["leaky.exe", "browser.exe"], report.Users.Select(u => u.Name));
        Assert.Equal("6.0 GB", report.Users[0].Figure);
        Assert.Equal("2.0 GB promised  ·  grew 1.2 GB in 10 min", report.Users[0].Detail);
        Assert.Equal("34 processes  ·  7.0 GB promised", report.Users[1].Detail);
        Assert.Contains("counted once for each", report.Remainder);
        Assert.Contains(report.Why, l => l.Text.Contains("Each tab and extension is a process of its own (34 processes here)"));
        Assert.Contains(report.Suggestions, x => x.Id == "growing:leaky.exe" && x.Text.StartsWith("leaky grew 1.2 GB in 10 min."));
        Assert.Contains(report.Suggestions, x => x.Id == "browser-tabs-memory" && x.Text.StartsWith("browser: 34 processes, 5.0 GB."));
        Assert.Contains(report.Suggestions, x => x.Id == "standby-is-not-in-use" && x.Note);
    }

    [Fact]
    public void Commit_ranks_by_what_was_promised_and_accounts_for_the_rest()
    {
        var report = WhyBuilder.Build(WhyPart.Commit, MemorySample(), new WhyContext());
        Assert.Equal("24.0 GB of 40.0 GB is promised to programs (commit), 60% of the limit.", report.Headline);
        Assert.Equal(["browser.exe", "leaky.exe"], report.Users.Select(u => u.Name));
        Assert.Equal("7.0 GB", report.Users[0].Figure);
        Assert.Contains("hold 9.0 GB of the 16.0 GB that programs hold; the kernel holds 3.0 GB, and 5.0 GB is shared or not attributed to a program by Windows", report.Remainder);
        Assert.DoesNotContain(report.Suggestions, x => x.Id == "commit-high");

        var full = MemorySample();
        full.Memory.CommitBytes = 36 * Gb;
        Assert.Contains(WhyBuilder.Build(WhyPart.Commit, full, new WhyContext()).Suggestions, x => x.Id == "commit-high" && x.Text.StartsWith("Commit is at 90% of its limit."));
    }

    [Fact]
    public void Memory_without_the_page_lists_says_available_and_does_not_guess_the_split()
    {
        var s = MemorySample();
        s.Memory.FreeBytes = null;
        var report = WhyBuilder.Build(WhyPart.Memory, s, new WhyContext());
        Assert.Contains(report.Facts, f => f.StartsWith("19.0 GB is available: free, or cached"));
        Assert.DoesNotContain(report.Suggestions, x => x.Id == "standby-is-not-in-use");
    }

    // --- suggestions ---

    [Fact]
    public void Suggestions_put_what_can_be_done_first_and_larger_shares_before_smaller()
    {
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(), foreground: 2), new WhyContext());
        Assert.Equal(["pause-wallpaper", "pctuner-motion", "compositor-is-normal"], report.Suggestions.Select(x => x.Id));
        var wallpaper = report.Suggestions[0];
        Assert.Equal("graphics-busy-at-idle", wallpaper.Fix);
        Assert.Contains("(24%)", wallpaper.Effect);
        // It names the setting as Customize shows it: MOVEMENT, "How smoothly", Calm and Still.
        Assert.Contains("In Customize, under MOVEMENT, set \"How smoothly\" to Calm (the default) or Still.", report.Suggestions[1].Text);
        Assert.Contains(CockpitChoice("calm"), report.Suggestions[1].Text);
        Assert.Contains(CockpitChoice("still"), report.Suggestions[1].Text);
        Assert.True(report.Suggestions[2].Note);
        Assert.Equal("display-advanced", report.Suggestions[2].Open);

        // With the shares the other way round, so is the order; a note stays last however large its share.
        var turned = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(wallpaper: 8, tuner: 30, compositor: 45), foreground: 2), new WhyContext());
        Assert.Equal(["pctuner-motion", "pause-wallpaper", "compositor-is-normal"], turned.Suggestions.Select(x => x.Id));

        // Below its level a suggestion is not made at all: there would be nothing to gain.
        var quiet = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(wallpaper: 2, tuner: 2, compositor: 4)), new WhyContext());
        Assert.Empty(quiet.Suggestions);
    }

    [Fact]
    public void Pctuners_own_window_is_a_suggestion_only_when_its_share_is_notable()
    {
        // At the default pace the Cockpit measured about 3% of the card: it is listed, with what it is, and
        // nothing is suggested about it. At the Full pace (about 7%) the setting is pointed at.
        var calm = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(tuner: 3.2), foreground: 2), new WhyContext());
        Assert.Contains(calm.Users, u => u.Name == "PcTuner.App.exe" && u.Figure == "3%");
        Assert.Contains(calm.Why, l => l.Text.StartsWith("This is PcTuner's own window."));
        Assert.DoesNotContain(calm.Suggestions, x => x.Id == "pctuner-motion");

        var full = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(tuner: 7.4), foreground: 2), new WhyContext());
        var own = full.Suggestions.Single(x => x.Id == "pctuner-motion");
        Assert.StartsWith("PcTuner's own drawing is using 7.4%.", own.Text);
        Assert.Equal(["pause-wallpaper", "pctuner-motion", "compositor-is-normal"], full.Suggestions.Select(x => x.Id));
    }

    private static string CockpitChoice(string id) => id switch { "calm" => "Calm", "still" => "Still", _ => throw new ArgumentException(id) };

    [Fact]
    public void The_footers_own_share_and_the_panels_row_are_one_figure()
    {
        // One window open: what the collector reports for it (the footer) is the program's row in the panel,
        // from the same pass over the processes and steadied over the same few seconds.
        var tracker = new UseTracker();
        UseInfo use = new();
        double[] readings = [2.0, 9.0, 3.0, 3.5, 1.0, 4.0];
        foreach (double d3 in readings)
            use = tracker.Observe([P(1, "wallpaper64.exe", d3: 24), P(2, "PcTuner.App.exe", cpu: d3 / 2, d3: d3)], 15, 2, 1);
        var row = use.Programs.Single(p => p.Name == "PcTuner.App.exe");
        var window = Assert.Single(tracker.Windows);
        Assert.Equal(2, window.Pid);
        Assert.Equal(row.Gpu, window.GpuPercent);
        Assert.Equal(row.Cpu, window.CpuPercent);
        Assert.NotEqual(4.0, window.GpuPercent); // steadied, not the reading of the moment

        // Two windows: each has its own figure, and the row is the two added up, said as two processes.
        var two = new UseTracker();
        var both = two.Observe([P(2, "PcTuner.App.exe", d3: 3), P(9, "pctuner.app.exe", d3: 2)], 15, 2, 1);
        Assert.Equal([3.0, 2.0], two.Windows.Select(w => w.GpuPercent));
        Assert.Equal(5.0, both.Programs.Single().Gpu);
        var s = Scenario.Snap(processes: []);
        s.Use = both;
        Assert.Contains("2 processes", WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext()).Users.Single().Detail);
        // The window that is asked says how much of the row is its own: the figure in its footer.
        var mine = new WhyContext { Own = two.Windows.Single(w => w.Pid == 9) };
        Assert.Contains("2 PcTuner windows added up; this one is 2.0%", WhyBuilder.Build(WhyPart.Graphics, s, mine).Users.Single().Detail);

        // A window that has closed is gone from the list, and its process id starts afresh if used again.
        two.Observe([P(2, "PcTuner.App.exe", d3: 3)], 15, 2, 1);
        Assert.Equal([2], two.Windows.Select(w => w.Pid));
    }

    [Fact]
    public void A_share_of_an_engine_is_never_over_a_hundred()
    {
        // Two graphics cards, or several engines of one kind: the counters of one program can add up to more.
        var use = UseOf([P(1, "render.exe", d3: 95), P(2, "render.exe", d3: 90), P(3, "other.exe", d3: 40)]);
        Assert.Equal(100, use.Programs.Single(p => p.Name == "render.exe").Gpu);
        Assert.Equal(100, use.GpuEngines[(int)GpuEngineKind.ThreeD]);
        var s = Scenario.Snap(processes: []);
        s.Use = use;
        var report = WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext());
        Assert.StartsWith("Windows counts 100% of the card's 3D engine in use.", report.Headline);
        Assert.Contains("add up to 100 of 100%", report.Remainder);
        Assert.All(report.Users, u => Assert.InRange(u.Share, 0, 1));
    }

    [Fact]
    public void Without_a_catalog_every_program_still_gets_a_plain_line()
    {
        var bare = new WhyContext { Catalog = WhyCatalog.LoadOrEmpty("{ this is not a catalog") };
        var card = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(), foreground: 2), bare);
        Assert.Equal("wallpaper64 is using the 3D engine (24%). PcTuner has no description of this program.", card.Why[0].Text);
        Assert.Equal("by measurement", card.Why[0].Basis);
        Assert.Empty(card.Suggestions);
        Assert.NotEmpty(WhyBuilder.Build(WhyPart.Processor, Sample(Desktop(), foreground: 2), bare).Why);
        Assert.NotEmpty(WhyBuilder.Build(WhyPart.GraphicsMemory, Sample(Desktop(), foreground: 2), bare).Why);
        Assert.NotEmpty(WhyBuilder.Build(WhyPart.Memory, MemorySample(), bare).Why);
    }

    [Fact]
    public void The_drivers_figure_is_the_clicked_cards()
    {
        var s = Sample(Desktop(), driver: 42);
        s.Gpus.Add(new GpuInfo { Name = "Second card", UtilPercent = 7, VramUsedBytes = 1 * Gb, VramTotalBytes = 4 * Gb });
        int second = s.Gpus.Count - 1;
        Assert.Contains(WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext { Card = second }).Facts, f => f.StartsWith("The graphics driver's own figure is 7%"));
        Assert.StartsWith("1.0 GB of the card's 4.0 GB", WhyBuilder.Build(WhyPart.GraphicsMemory, s, new WhyContext { Card = second }).Headline);
        // A card that is not there (an older sample, a card unplugged) falls back to the main one.
        Assert.Contains(WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext { Card = 9 }).Facts, f => f.StartsWith("The graphics driver's own figure is 42%"));
    }

    [Fact]
    public void A_suggestion_offers_a_fix_only_when_that_fix_exists_and_never_more_than_four_are_made()
    {
        var none = new WhyContext { Fixes = new GuidedCatalog([]) };
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop(), foreground: 2), none);
        Assert.Equal("", report.Suggestions.Single(x => x.Id == "pause-wallpaper").Fix);

        var many = Enumerable.Range(0, 9).Select(i => new WhySuggestion { Id = $"s{i}", Weight = i, Note = i % 2 == 0 }).ToList();
        var ranked = WhyBuilder.Ranked(many, new WhyContext());
        Assert.Equal(["s7", "s5", "s3", "s1"], ranked.Select(x => x.Id));
    }

    [Fact]
    public void A_browser_in_the_background_on_the_3d_engine_is_said_to_have_a_tab_moving()
    {
        List<ProcessInfo> processes = [P(1, "browser.exe", cpu: 9, d3: 14), P(2, "other.exe", cpu: 1)];
        var behind = WhyBuilder.Build(WhyPart.Graphics, Sample(processes, foreground: 2), new WhyContext());
        Assert.Contains(behind.Why, l => l.Text.Contains("a tab is probably animating or playing something in the background") && l.Basis == "by engine and focus");
        Assert.Contains(behind.Suggestions, x => x.Id == "browser-background-tab");

        var front = WhyBuilder.Build(WhyPart.Graphics, Sample(processes, foreground: 1), new WhyContext());
        Assert.DoesNotContain(front.Why, l => l.Text.Contains("in the background"));
        Assert.DoesNotContain(front.Suggestions, x => x.Id == "browser-background-tab");
    }

    // --- the catalog ---

    [Fact]
    public void The_shipped_catalog_is_sound_and_judges_no_program()
    {
        Assert.Empty(WhyCatalog.Default.Problems(GuidedCatalog.Default));
        Assert.True(WhyCatalog.Default.Programs.Count >= 12);
        Assert.True(WhyCatalog.Default.Evidence.Count >= 10);
        Assert.True(WhyCatalog.Default.Suggestions.Count >= 6);
        // The words the owner ruled out, wherever they might hide.
        string all = string.Join("\n", WhyCatalog.Default.Programs.SelectMany(p => new[] { p.Label, p.Gpu, p.Cpu, p.Memory })
            .Concat(WhyCatalog.Default.Evidence.SelectMany(e => new[] { e.Why, e.Basis }))
            .Concat(WhyCatalog.Default.Suggestions.SelectMany(s => new[] { s.Text, s.Effect })));
        foreach (string word in (string[])["malicious", "virus", "junk", "bloat", "wasting"]) Assert.DoesNotContain(word, all, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_catalog_says_what_is_wrong_with_a_bad_entry()
    {
        var bad = WhyCatalog.Parse("""
            { "programs": [ { "id": "Bad Id", "match": [ "C:\\x\\a.exe", "*" ], "family": "tool", "cpu": "This is junk and a {mystery}." },
                            { "id": "second", "match": [ "same.exe" ], "cpu": "x" }, { "id": "third", "match": [ "same.exe" ] } ],
              "evidence": [ { "id": "e", "part": "disk", "engine": "warp", "focus": "sideways", "family": "nobody", "why": "It is wasting the card." } ],
              "suggestions": [ { "id": "s", "part": "gpu", "text": "Use taskkill on it.", "open": "cmd", "fix": "no-such-fix" } ] }
            """);
        var problems = bad.Problems(GuidedCatalog.Default);
        Assert.Contains(problems, p => p.Contains("lower-case"));
        Assert.Contains(problems, p => p.Contains("must be a file name, not a path"));
        Assert.Contains(problems, p => p.Contains("too loose"));
        Assert.Contains(problems, p => p.Contains("\"junk\" is a word or advice PcTuner does not use"));
        Assert.Contains(problems, p => p.Contains("unknown placeholder \"{mystery}\""));
        Assert.Contains(problems, p => p.Contains("already belongs to \"second\""));
        Assert.Contains(problems, p => p.Contains("no line for any part"));
        Assert.Contains(problems, p => p.Contains("unknown part \"disk\""));
        Assert.Contains(problems, p => p.Contains("unknown engine \"warp\""));
        Assert.Contains(problems, p => p.Contains("unknown focus \"sideways\""));
        Assert.Contains(problems, p => p.Contains("no known program is of the family \"nobody\""));
        Assert.Contains(problems, p => p.Contains("\"wasting\""));
        Assert.Contains(problems, p => p.Contains("no basis"));
        Assert.Contains(problems, p => p.Contains("no general line for the part \"gpu\""));
        Assert.Contains(problems, p => p.Contains("\"taskkill\""));
        Assert.Contains(problems, p => p.Contains("unknown page \"cmd\""));
        Assert.Contains(problems, p => p.Contains("no step-by-step fix has the id \"no-such-fix\""));
        Assert.Contains(problems, p => p.Contains("tied to nothing measured"));
        Assert.Contains(problems, p => p.Contains("minShare must be above zero"));
        Assert.Contains(problems, p => p.Contains("no effect"));
    }

    [Fact]
    public void A_broken_catalog_is_read_as_no_catalog_and_the_panel_still_has_words()
    {
        Assert.Empty(WhyCatalog.LoadOrEmpty("{ not json").Programs);
        Assert.Empty(WhyCatalog.LoadOrEmpty("[1, 2]").Evidence);
        var some = WhyCatalog.LoadOrEmpty("""
            { "programs": [ null, { "id": "ok", "match": [ "ok.exe" ], "cpu": "fine" }, { "id": "no-match" }, { "id": "x", "match": [ null ] } ],
              "evidence": [ { "id": "e", "part": "cpu", "why": "w" }, { "id": "bad-part", "part": "disk", "why": "w" }, { "id": "no-text", "part": "cpu" } ],
              "suggestions": [ { "id": "s", "part": "cpu", "text": "t", "open": "cmd" }, { "id": "t", "part": "cpu", "text": "t" } ] }
            """);
        Assert.Equal("ok", Assert.Single(some.Programs).Id);
        Assert.Equal("e", Assert.Single(some.Evidence).Id);
        Assert.Equal("t", Assert.Single(some.Suggestions).Id); // a page that is not on the fixed list can never be offered

        // With nothing to go on, the list of users and the figures are still there, each with a plain line
        // that says what was measured and that PcTuner has no description; nothing is suggested.
        var report = WhyBuilder.Build(WhyPart.Graphics, Sample(Desktop()), new WhyContext { Catalog = WhyCatalog.Empty });
        Assert.Equal(4, report.Users.Count);
        Assert.Equal("dwm", report.Users[2].Label);
        Assert.Equal(3, report.Why.Count); // the fourth is under 1%: listed, not explained
        Assert.All(report.Why, l => Assert.EndsWith("PcTuner has no description of this program.", l.Text));
        Assert.Empty(report.Suggestions);
    }

    [Theory]
    [InlineData("dwm.exe", "DWM.EXE", true)]
    [InlineData("wallpaper*.exe", "wallpaper64.exe", true)]
    [InlineData("wallpaper*.exe", "wallpaper.exe", true)]
    [InlineData("wallpaper*.exe", "mywallpaper64.exe", false)]
    [InlineData("*helper.exe", "steamwebhelper.exe", true)]
    [InlineData("a*b*c.exe", "abc.exe", false)]
    [InlineData("dwm.exe", "dwm.exe.bak", false)]
    public void A_program_is_matched_by_its_file_name(string pattern, string name, bool matches) => Assert.Equal(matches, WhyCatalog.Matches(pattern, name));

    [Fact]
    public void Programs_are_called_by_a_name_people_know()
    {
        Assert.Equal("Desktop Window Manager", WhyCatalog.Default.Label("dwm.exe"));
        Assert.Equal("PcTuner (this window)", WhyCatalog.Default.Label("PcTuner.App.exe"));
        Assert.Equal("PcTuner", WhyCatalog.Default.ShortLabel("PcTuner.App.exe"));
        Assert.Equal("wallpaper64", WhyCatalog.Default.Label("wallpaper64.exe"));
        Assert.Equal("unknown-thing", WhyCatalog.Default.Label("unknown-thing.exe"));
    }

    // --- busy with nothing demanding running ---

    /// <summary>Runs the same seconds through the real analyzer, as the collector does, and returns the last sample.</summary>
    private static Snapshot Idle(Analyzer analyzer, ref DateTimeOffset clock, UseTracker tracker, int seconds, Func<List<ProcessInfo>> processes,
        int foreground = 0, int primary = 0, double driver = 42, double memoryPercent = 50)
    {
        Snapshot last = Scenario.Snap();
        for (int i = 0; i < seconds; i++)
        {
            var now = processes();
            last = Scenario.Snap(cpu: Math.Max(15, now.Sum(p => p.CpuPercent) + 1), gpu: driver, processes: [.. now]);
            last.Time = clock = clock.AddSeconds(1);
            last.Memory.AvailableBytes = (long)(last.Memory.TotalBytes * (100 - memoryPercent) / 100);
            last.Use = tracker.Observe(now, last.Cpu.TotalPercent, foreground, 1);
            // The workload is the detector's to say; these tests put a game there by its figures.
            analyzer.Analyze(last);
        }
        if (primary != 0) Assert.Equal(primary, last.Workload.PrimaryPid);
        return last;
    }

    private static (Analyzer Analyzer, UseTracker Tracker) Fresh(RuleSettings? settings = null) => (new Analyzer(settings ?? new RuleSettings(), new FakeProbe()), new UseTracker());

    [Fact]
    public void A_busy_card_on_a_quiet_desktop_is_flagged_after_a_minute_with_who_is_using_it()
    {
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        var early = Idle(analyzer, ref clock, tracker, 55, () => Desktop(), foreground: 2);
        Assert.Null(early.Find(IdleRules.GraphicsId)); // not for a level that has not lasted

        var later = Idle(analyzer, ref clock, tracker, 12, () => Desktop(), foreground: 2);
        var finding = later.Find(IdleRules.GraphicsId);
        Assert.NotNull(finding);
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Equal("The graphics card is busy with nothing demanding running", finding.Title);
        Assert.Contains("For the last minute Windows has counted about 64% of the card's 3D engine in use", finding.Evidence);
        Assert.Contains("in use, and PcTuner has detected no game or other heavy graphics program.", finding.Evidence);
        Assert.Contains("Using it now: wallpaper64 24%, PcTuner 20%, Desktop Window Manager 19%: 63 of 64%.", finding.Evidence);
        Assert.Contains("PcTuner is the window in front; its own 20% is counted with the rest.", finding.Evidence);
        Assert.Contains("a video call, a video playing or a recording counts", finding.Advice);
        Assert.Contains("The graphics driver's own load figure is 42%", finding.Evidence);
        Assert.Contains("not a fault", finding.Advice);
        Assert.Equal("", finding.Subject); // about the PC, so it goes on no program's record
        Assert.Equal("graphics-busy-at-idle", GuidedCatalog.Default.For(IdleRules.GraphicsId)?.Id);

        var longer = Idle(analyzer, ref clock, tracker, 180, () => Desktop(), foreground: 2);
        Assert.Contains("For the last 4 minutes", longer.Find(IdleRules.GraphicsId)!.Evidence);
    }

    [Fact]
    public void A_level_that_hovers_at_the_threshold_does_not_make_the_finding_come_and_go()
    {
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Idle(analyzer, ref clock, tracker, 80, () => Desktop(wallpaper: 20, tuner: 0.2, compositor: 15)); // 35.8% in the background
        int second = 0, flips = 0;
        bool up = true;
        for (int i = 0; i < 240; i++)
        {
            // Wobbling between 27% and 33%: under the level it was raised at, never clearly under.
            var s = Idle(analyzer, ref clock, tracker, 1, () => Desktop(wallpaper: second++ % 8 < 4 ? 14 : 20, tuner: 0.2, compositor: 12.2));
            bool now = s.Find(IdleRules.GraphicsId) is not null;
            if (now != up) flips++;
            up = now;
        }
        Assert.Equal(0, flips);
        Assert.True(up);

        // Clearly lower for long enough, and it goes; and it takes another full minute to come back.
        var gone = Idle(analyzer, ref clock, tracker, 45, () => Desktop(wallpaper: 3, tuner: 0.2, compositor: 6));
        Assert.Null(gone.Find(IdleRules.GraphicsId));
        Assert.Null(Idle(analyzer, ref clock, tracker, 40, () => Desktop()).Find(IdleRules.GraphicsId));
        Assert.NotNull(Idle(analyzer, ref clock, tracker, 40, () => Desktop()).Find(IdleRules.GraphicsId));
    }

    [Fact]
    public void A_wobble_that_never_holds_for_a_minute_is_never_flagged()
    {
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        int second = 0;
        for (int i = 0; i < 300; i++)
        {
            // Forty seconds busy, twenty quiet, over and over.
            var s = Idle(analyzer, ref clock, tracker, 1, () => second++ % 60 < 40 ? Desktop() : Desktop(wallpaper: 1, tuner: 1, compositor: 3));
            Assert.Null(s.Find(IdleRules.GraphicsId));
        }
    }

    [Fact]
    public void Use_by_the_window_in_front_is_the_persons_own_and_is_not_flagged()
    {
        // Watching a video: the browser is in front and is nearly all of the use.
        List<ProcessInfo> watching() => [P(1, "browser.exe", cpu: 6, d3: 18, decode: 45), P(2, "dwm.exe", cpu: 1, d3: 9)];
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Assert.Null(Idle(analyzer, ref clock, tracker, 150, watching, foreground: 1).Find(IdleRules.GraphicsId));

        // The same video behind another window is what the finding is for, and it says which engine.
        var behind = Idle(analyzer, ref clock, tracker, 90, watching, foreground: 2).Find(IdleRules.GraphicsId);
        Assert.NotNull(behind);
        Assert.Contains("45% of the card's video decode engine", behind.Evidence);
        Assert.Contains("Using it now: browser 45%: 45 of 45%.", behind.Evidence);
    }

    [Fact]
    public void With_pctuner_small_the_finding_is_about_the_others_and_says_how_small()
    {
        // The Cockpit at its default pace: about 3% while it has the focus. The card is busy without it.
        List<ProcessInfo> desk() => [P(1, "wallpaper64.exe", cpu: 2, d3: 28), P(2, "PcTuner.App.exe", cpu: 1, d3: 3), P(3, "dwm.exe", cpu: 1, d3: 17)];
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        var finding = Idle(analyzer, ref clock, tracker, 70, desk, foreground: 2).Find(IdleRules.GraphicsId);
        Assert.NotNull(finding);
        Assert.Contains("Using it now: wallpaper64 28%, Desktop Window Manager 17%, PcTuner 3%: 48 of 48%.", finding.Evidence);
        Assert.Contains("PcTuner is the window in front; its own 3% is counted with the rest.", finding.Evidence);

        // Not drawing at all (another view, or covered): said as under 1%, and the others alone decide.
        List<ProcessInfo> resting() => [P(1, "wallpaper64.exe", cpu: 2, d3: 28), P(2, "PcTuner.App.exe", cpu: 1, d3: 0.2), P(3, "dwm.exe", cpu: 1, d3: 17)];
        (analyzer, tracker) = Fresh();
        clock = T0;
        Assert.Contains("its own share, under 1%, is counted with the rest.", Idle(analyzer, ref clock, tracker, 70, resting, foreground: 2).Find(IdleRules.GraphicsId)!.Evidence);

        // And PcTuner alone, at any pace it has, is far from the level: no finding about itself.
        List<ProcessInfo> alone() => [P(2, "PcTuner.App.exe", cpu: 2, d3: 7.4), P(3, "dwm.exe", cpu: 1, d3: 12)];
        (analyzer, tracker) = Fresh();
        clock = T0;
        Assert.Null(Idle(analyzer, ref clock, tracker, 120, alone, foreground: 2).Find(IdleRules.GraphicsId));
    }

    [Fact]
    public void Looking_at_pctuner_itself_does_not_hide_a_busy_card()
    {
        // The PC this was written for: a wallpaper playing video, the compositor, and PcTuner's own window in front.
        // Leaving PcTuner out as "the window in front" would put the rest at 28%, under the level, with the card half busy.
        List<ProcessInfo> desk() => [P(1, "wallpaper64.exe", cpu: 2, d3: 10, decode: 25), P(2, "PcTuner.App.exe", cpu: 2, d3: 21), P(3, "dwm.exe", cpu: 1, d3: 18)];
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        var finding = Idle(analyzer, ref clock, tracker, 70, desk, foreground: 2).Find(IdleRules.GraphicsId);
        Assert.NotNull(finding);
        Assert.Contains("49% of the card's 3D engine", finding.Evidence);
        Assert.Contains("Using it now: PcTuner 21%, Desktop Window Manager 18%, wallpaper64 10%: 49 of 49%.", finding.Evidence);
        Assert.Contains("PcTuner is the window in front; its own 21% is counted with the rest.", finding.Evidence);
        Assert.False(IdleUse.IsFront(UseOf(desk(), foreground: 2), "PcTuner.App.exe"));
        Assert.True(IdleUse.IsFront(UseOf(desk(), foreground: 3), "dwm.exe"));
    }

    [Fact]
    public void A_gap_between_samples_is_not_counted_as_time_the_level_held()
    {
        // The PC slept for an hour mid-way: that hour is neither evidence that the card was busy nor that it was not.
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Assert.Null(Idle(analyzer, ref clock, tracker, 30, () => Desktop()).Find(IdleRules.GraphicsId));
        clock = clock.AddHours(1);
        Assert.Null(Idle(analyzer, ref clock, tracker, 20, () => Desktop()).Find(IdleRules.GraphicsId));
        var held = Idle(analyzer, ref clock, tracker, 15, () => Desktop()).Find(IdleRules.GraphicsId);
        Assert.Contains("For the last minute", held!.Evidence);
    }

    [Fact]
    public void With_a_game_running_the_card_is_not_idle_and_the_finding_goes_at_once()
    {
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Assert.NotNull(Idle(analyzer, ref clock, tracker, 80, () => Desktop()).Find(IdleRules.GraphicsId));

        List<ProcessInfo> playing()
        {
            var all = Desktop();
            var game = P(Scenario.GamePid, "Game.exe", cpu: 20, d3: 60, vramGb: 4);
            game.GpuPercent = 60;
            all.Add(game);
            return all;
        }
        var s = Idle(analyzer, ref clock, tracker, 20, playing, foreground: Scenario.GamePid, primary: Scenario.GamePid);
        Assert.Null(s.Find(IdleRules.GraphicsId));
        Assert.Null(s.Find(IdleRules.ProcessorId));
    }

    [Fact]
    public void Without_the_totals_by_program_nothing_about_idle_use_is_said()
    {
        // An analyzer fed samples with no totals (a test, a one-off) raises none of these, however busy the card reads.
        var result = Scenario.Run(() => Scenario.Snap(cpu: 60, gpu: 70), samples: 200);
        Assert.Null(result.Find(IdleRules.GraphicsId));
        Assert.Null(result.Find(IdleRules.ProcessorId));
    }

    [Fact]
    public void A_processor_busy_in_the_background_is_flagged_with_the_programs_and_their_process_counts()
    {
        List<ProcessInfo> busy() =>
        [
            P(1, "indexer.exe", cpu: 18), P(2, "sync.exe", cpu: 6), P(3, "sync.exe", cpu: 5), P(4, "editor.exe", cpu: 9), P(5, "small.exe", cpu: 2),
        ];
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Assert.Null(Idle(analyzer, ref clock, tracker, 50, busy, foreground: 4).Find(IdleRules.ProcessorId));
        var finding = Idle(analyzer, ref clock, tracker, 20, busy, foreground: 4).Find(IdleRules.ProcessorId);
        Assert.NotNull(finding);
        Assert.Contains("programs other than the window in front have used about 31% of the processor (40% with it)", finding.Evidence);
        Assert.Contains("Using the most: indexer 18%, sync 11% (2 processes), small 2%: 31 of 31%.", finding.Evidence);
        Assert.DoesNotContain("editor", finding.Evidence); // the window in front is not on the list
        Assert.Equal("processor-busy-in-background", GuidedCatalog.Default.For(IdleRules.ProcessorId)?.Id);

        // The same load in the window in front is somebody working.
        var (other, tracker2) = Fresh();
        List<ProcessInfo> working() => [P(1, "editor.exe", cpu: 34), P(2, "small.exe", cpu: 6)];
        Assert.Null(Idle(other, ref clock, tracker2, 120, working, foreground: 1).Find(IdleRules.ProcessorId));
    }

    [Fact]
    public void Memory_mostly_in_use_with_no_game_is_flagged_and_the_levels_come_from_the_settings()
    {
        var (analyzer, tracker) = Fresh();
        var clock = T0;
        Assert.Null(Idle(analyzer, ref clock, tracker, 120, () => Desktop(1, 1, 1), memoryPercent: 80).Find(IdleRules.MemoryId));
        var finding = Idle(analyzer, ref clock, tracker, 70, () => Desktop(1, 1, 1), memoryPercent: 90).Find(IdleRules.MemoryId);
        Assert.NotNull(finding);
        Assert.Contains("28.8 of 32.0 GB of RAM is in use (90%)", finding.Evidence);
        Assert.Equal("memory-mostly-in-use", GuidedCatalog.Default.For(IdleRules.MemoryId)?.Id);

        var strict = Fresh(new RuleSettings { IdleGpuPercent = 10, IdleHoldSeconds = 5 });
        Assert.NotNull(Idle(strict.Analyzer, ref clock, strict.Tracker, 12, () => Desktop(8, 1, 6)).Find(IdleRules.GraphicsId));
        var lax = Fresh(new RuleSettings { IdleGpuPercent = 80 });
        Assert.Null(Idle(lax.Analyzer, ref clock, lax.Tracker, 120, () => Desktop()).Find(IdleRules.GraphicsId));
    }

    [Fact]
    public void The_levels_can_be_set_in_the_rules_file()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "rules.json");
        Assert.True(File.Exists(path), "the collector's rules.json should be copied beside the tests");
        var shipped = RuleSettings.Load(path);
        Assert.Equal((30, 25, 85, 60, 20), (shipped.IdleGpuPercent, shipped.IdleCpuPercent, shipped.IdleMemoryPercent, shipped.IdleHoldSeconds, shipped.IdleClearSeconds));
    }

    // --- the checks of the step-by-step fixes ---

    [Fact]
    public void The_graphics_check_reads_the_background_share_and_waits_for_it_to_settle()
    {
        var busy = UseOf(Desktop(tuner: 2.4), foreground: 4); // the browser is in front; 45.4% is everything else
        var input = new CheckInput { FindingId = IdleRules.GraphicsId, Now = T0, Use = busy };
        var before = GuidedChecks.Run("graphics-idle", input);
        Assert.Equal(Verdict.StillHappening, before.Verdict);
        Assert.Equal("Programs other than the window in front still use 45% of the card's 3D engine. The most is wallpaper64 at 24%.", before.Text);
        // With PcTuner's own window in front nothing is left out, and the words say so.
        Assert.Equal("Programs, PcTuner's own window included, still use 64% of the card's 3D engine. The most is wallpaper64 at 24%.",
            GuidedChecks.Run("graphics-idle", input with { Use = UseOf(Desktop(), foreground: 2) }).Text);

        var justDone = GuidedChecks.Run("graphics-idle", input with { StepAt = T0.AddSeconds(-4) });
        Assert.Equal((Verdict.CannotTellYet, 11), (justDone.Verdict, justDone.WaitSeconds));

        var paused = UseOf(Desktop(wallpaper: 0.5, tuner: 2.4), foreground: 4);
        var after = GuidedChecks.Run("graphics-idle", input with { Use = paused, StepAt = T0.AddSeconds(-20) });
        Assert.Equal(Verdict.Fixed, after.Verdict);
        Assert.Contains("Programs other than the window in front now use 22% of the card's busiest engine", after.Text);

        // Between the level it clears at and the level it is raised at, it is not called fixed.
        var between = GuidedChecks.Run("graphics-idle", input with { Use = UseOf(Desktop(wallpaper: 7, tuner: 2.4), foreground: 4), StepAt = T0.AddSeconds(-20) });
        Assert.Equal(Verdict.StillHappening, between.Verdict);

        Assert.Equal(Verdict.CannotTellYet, GuidedChecks.Run("graphics-idle", input with { Live = false }).Verdict);
        // A collector that does not send the totals: the check falls back on whether the finding is still listed.
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("graphics-idle", input with { Use = null }).Verdict);
    }

    [Fact]
    public void The_processor_and_memory_checks_say_what_they_read()
    {
        List<ProcessInfo> busy = [P(1, "indexer.exe", cpu: 30), P(2, "editor.exe", cpu: 9)];
        var input = new CheckInput { FindingId = IdleRules.ProcessorId, Now = T0, Use = UseOf(busy, foreground: 2) };
        Assert.Equal("Programs other than the window in front still use 30% of the processor. The most is indexer at 30%.", GuidedChecks.Run("processor-idle", input).Text);
        Assert.Equal(Verdict.Fixed, GuidedChecks.Run("processor-idle", input with { Use = UseOf([P(2, "editor.exe", cpu: 40)], foreground: 2) }).Verdict);

        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("memory-idle", new CheckInput { Now = T0, MemoryInUsePercent = 86 }).Verdict);
        Assert.Equal(Verdict.StillHappening, GuidedChecks.Run("memory-idle", new CheckInput { Now = T0, MemoryInUsePercent = 70 }).Verdict);
        Assert.Equal("61% of RAM is in use now. PcTuner flags it from 85% up.", GuidedChecks.Run("memory-idle", new CheckInput { Now = T0, MemoryInUsePercent = 61 }).Text);
    }

    // --- the list on screen ---

    private static WhyUser U(string name, double value) => new(name, name, value, 0, "", "", []);

    [Fact]
    public void Near_equals_keep_their_places_and_a_clear_lead_takes_one()
    {
        IReadOnlyList<string> shown = ["a", "b", "c"];
        // b edges past a: no change. c is new information only when it is clearly ahead.
        Assert.Equal(["a", "b", "c"], WhyOrder.Stable(shown, [U("b", 21), U("a", 20), U("c", 5)]).Select(u => u.Name));
        Assert.Equal(["b", "a", "c"], WhyOrder.Stable(shown, [U("b", 30), U("a", 20), U("c", 5)]).Select(u => u.Name));
        // One that left is dropped; a newcomer goes below those already there unless it is clearly ahead of them.
        Assert.Equal(["a", "c", "d"], WhyOrder.Stable(shown, [U("a", 20), U("d", 5.2), U("c", 5)]).Select(u => u.Name));
        Assert.Equal(["d", "a", "c"], WhyOrder.Stable(shown, [U("d", 60), U("a", 20), U("c", 5)]).Select(u => u.Name));
        Assert.Equal(["x", "y"], WhyOrder.Stable([], [U("x", 2), U("y", 1)]).Select(u => u.Name));
        Assert.Empty(WhyOrder.Stable(shown, []));
    }

    // --- the demo ---

    [Fact]
    public void The_demos_figures_add_up_in_every_second_of_the_script()
    {
        for (int second = 0; second < DemoFeed.LoopSeconds; second++)
        {
            var s = DemoFeed.At(second, sound: false);
            var use = s.Use!;
            Assert.True(use.CpuPrograms <= s.Cpu.TotalPercent + 0.01, $"second {second}: programs use {use.CpuPrograms}% of a processor at {s.Cpu.TotalPercent}%");
            Assert.True(use.GpuEngines.Max() <= 100, $"second {second}: an engine at {use.GpuEngines.Max()}%");
            Assert.True(use.Programs.Sum(p => p.VramBytes) <= s.Gpus[0].VramUsedBytes, $"second {second}: programs hold more of the card's memory than is in use");
            Assert.Equal(use.GpuEngines[0], use.Programs.Sum(p => GpuEngines.At(p.Engines, 0)), 6);
            Assert.DoesNotContain(s.Findings, f => f.Id == IdleRules.GraphicsId); // the game script has no quiet minute
            foreach (WhyPart part in Enum.GetValues<WhyPart>()) Assert.NotEmpty(WhyBuilder.Build(part, s, new WhyContext()).Users);
        }
    }

    [Fact]
    public void The_quiet_desktop_of_the_demo_shows_the_card_busy_and_says_who()
    {
        {
            for (int second = 0; second < DemoFeed.LoopSeconds; second++)
            {
                var s = DemoFeed.At(second, sound: false, quiet: true);
                Assert.Equal(0, s.Workload.PrimaryPid);
                Assert.True(s.Use!.CpuPrograms <= s.Cpu.TotalPercent + 0.01);
                var finding = Assert.Single(s.Findings);
                Assert.Equal(IdleRules.GraphicsId, finding.Id);
                Assert.Contains("wallpaper64", finding.Evidence);
                Assert.Contains("PcTuner is the window in front", finding.Evidence);

                var report = WhyBuilder.Build(WhyPart.Graphics, s, new WhyContext());
                Assert.Equal(["wallpaper64.exe", "dwm.exe", "PcTuner.App.exe"], report.Users.Take(3).Select(u => u.Name));
                Assert.Equal("pause-wallpaper", report.Suggestions[0].Id);
                // PcTuner's own window at its default pace is a few percent: listed, and nothing is suggested about it.
                Assert.InRange(report.Users[2].Value, 2.5, 4);
                Assert.DoesNotContain(report.Suggestions, x => x.Id == "pctuner-motion");
                // As on a real desktop: the wallpaper's figure is its video, on another engine than the headline's.
                Assert.StartsWith("video decode", report.Users[0].Detail);
                Assert.StartsWith("Windows counts 3", report.Headline);

                // With the wallpaper paused, as the demo's walk pretends, what is left is under the level.
                double left = IdleUse.OfGraphics(s.Use!).Background - GpuEngines.At(s.Use!.Programs.Single(p => p.Name == "wallpaper64.exe").Engines, 0);
                Assert.InRange(left, 15, 30 * IdleWatch.ClearRatio - 0.5);
            }
        }
    }
}
