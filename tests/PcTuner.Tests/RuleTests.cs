using System.IO;
using System.Text.Json;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

public class RuleTests
{
    [Fact]
    public void Quiet_machine_raises_nothing()
    {
        var result = Run(() => Snap(cpu: 15, gpu: 20));
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Saturated_cpu_is_reported_with_its_biggest_users()
    {
        var result = Run(() => Snap(cpu: 97, gpu: 80, processes: [Game(cpu: 50), Process(2, "Discord.exe", cpu: 15)]));

        var finding = result.Find("cpu-saturated");
        Assert.NotNull(finding);
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Contains("Game 50%", finding.Evidence);
        Assert.Contains("Discord 15%", finding.Evidence);
    }

    [Fact]
    public void One_pegged_thread_with_an_idle_gpu_is_a_thread_limit()
    {
        var result = Run(() => Snap(cpu: 35, gpu: 60, processes: [Game(cpu: 30, gpu: 60, thread: 97)]));

        Assert.NotNull(result.Find("cpu-thread-limited"));
        Assert.Null(result.Find("cpu-saturated"));
        Assert.Null(result.Find("gpu-saturated"));
    }

    [Theory]
    [InlineData(35, 98)] // GPU is full: the GPU is the limit, not the thread
    [InlineData(96, 60)] // whole CPU is full: that is saturation, not a single-thread limit
    public void Thread_limit_is_not_claimed_when_something_else_explains_it(double cpu, double gpu)
    {
        var result = Run(() => Snap(cpu: cpu, gpu: gpu, processes: [Game(cpu: 30, gpu: gpu, thread: 97)]));
        Assert.Null(result.Find("cpu-thread-limited"));
    }

    [Fact]
    public void A_full_gpu_is_information_not_a_fault()
    {
        var result = Run(() => Snap(gpu: 98, processes: [Game(gpu: 98)]));
        Assert.Equal(Severity.Info, result.Find("gpu-saturated")?.Severity);
    }

    [Theory]
    [InlineData(86, null)]
    [InlineData(93, Severity.Warning)]
    [InlineData(98, Severity.Critical)]
    public void Commit_is_only_a_finding_near_its_limit(double commitPercent, Severity? expected)
    {
        var result = Run(() => Snap(commitPercent: commitPercent));
        Assert.Equal(expected, result.Find("commit-nearly-full")?.Severity);
    }

    [Fact]
    public void A_browser_of_many_small_processes_is_named_as_the_largest_memory_user()
    {
        // Seen on the development PC: Chrome held 8.5 GB in 59 processes, none big enough to be listed on its
        // own, and the finding named three programs a third of that size instead.
        double now = 0;
        using var collector = new SnapshotCollector(
            [new ManySmallProcesses()], new Analyzer(new RuleSettings(), new FakeProbe()), () => now++);

        Snapshot last = collector.Collect();
        for (int i = 0; i < 12; i++) last = collector.Collect();

        Assert.True(last.Processes.Count < 70); // the published list is still trimmed
        Assert.Contains("Largest: browser 6.0 GB, Big", last.Find("commit-nearly-full")?.Evidence);
    }

    private sealed class ManySmallProcesses : ISampler
    {
        public void Sample(Snapshot snapshot, double elapsedSeconds)
        {
            snapshot.Memory = Snap(commitPercent: 98).Memory;
            for (int i = 0; i < 12; i++) snapshot.Processes.Add(Background(10 + i, $"Big{i}.exe", privateGb: 1.5));
            for (int i = 0; i < 60; i++) snapshot.Processes.Add(Background(100 + i, "browser.exe", privateGb: 0.1));
        }

        public void Dispose() { }
    }

    [Fact]
    public void Hard_faults_alone_do_not_raise_a_memory_finding()
    {
        var result = Run(() =>
        {
            var snapshot = Snap(commitPercent: 86);
            snapshot.Memory.HardFaultsPerSec = 5000;
            return snapshot;
        });
        Assert.Empty(result.Findings);
    }

    [Fact]
    public void Background_gpu_use_names_the_app_but_never_the_compositor_or_the_encoder()
    {
        var result = Run(() => Snap(gpu: 85, encoder: 12, processes:
        [
            Game(),
            Process(2, "wallpaper64.exe", gpu: 30),
            Process(3, "dwm.exe", gpu: 40),
            Process(4, "nvcontainer.exe", gpu: 2, encode: 13),
        ]));

        var finding = result.Find("background-gpu");
        Assert.NotNull(finding);
        Assert.Contains("wallpaper64 30%", finding.Evidence);
        Assert.DoesNotContain("dwm", finding.Evidence);
        Assert.DoesNotContain("nvcontainer", finding.Evidence);
    }

    [Fact]
    public void Background_findings_need_a_primary_app()
    {
        var result = Run(() => Snap(cpu: 80, processes: [Process(2, "wallpaper64.exe", cpu: 40, gpu: 30)]));
        Assert.Null(result.Find("background-gpu"));
        Assert.Null(result.Find("background-cpu"));
    }

    [Fact]
    public void Background_cpu_is_reported_when_the_cpu_is_tight()
    {
        var result = Run(() => Snap(cpu: 85, processes: [Game(cpu: 45), Process(2, "Encoder.exe", cpu: 30)]));

        var finding = result.Find("background-cpu");
        Assert.NotNull(finding);
        Assert.Contains("40%", finding.Evidence); // 85 total minus the game's 45
        Assert.Contains("Encoder 30%", finding.Evidence);
    }

    [Fact]
    public void Refresh_rate_is_flagged_only_when_a_higher_one_exists_at_this_resolution()
    {
        var below = Run(() => Snap(), probe: new FakeProbe { Displays = [new DisplayMode(1, 1920, 1080, 60, 75)] });
        var atTop = Run(() => Snap(), probe: new FakeProbe { Displays = [new DisplayMode(1, 1920, 1080, 75, 75)] });

        var tvTiming = Run(() => Snap(), probe: new FakeProbe { Displays = [new DisplayMode(1, 1920, 1080, 59, 60)] });

        Assert.Contains("75 Hz", below.Find("refresh-rate-low")?.Evidence);
        Assert.Null(atTop.Find("refresh-rate-low"));
        Assert.Null(tvTiming.Find("refresh-rate-low"));
    }

    [Fact]
    public void With_several_displays_only_the_slow_one_is_named()
    {
        var probe = new FakeProbe
        {
            Displays = [new DisplayMode(1, 1920, 1080, 144, 144), new DisplayMode(2, 1920, 1080, 60, 75)],
        };
        var finding = Run(() => Snap(), probe: probe).Find("refresh-rate-low");

        Assert.Equal("Display 2 is below its top refresh rate", finding?.Title);
        Assert.DoesNotContain("144", finding?.Evidence);
    }

    [Fact]
    public void Environment_rules_fire_from_probe_facts()
    {
        var probe = new FakeProbe { Plan = PowerPlan.PowerSaver, OnHardDisk = true };
        var result = Run(() => Snap(processes: [Game()]), probe: probe);

        Assert.NotNull(result.Find("power-saver"));
        Assert.NotNull(result.Find("app-on-hard-disk"));
    }

    [Fact]
    public void Low_clock_under_load_is_reported()
    {
        var result = Run(() => Snap(cpu: 85, clockPercent: 45));
        Assert.Contains("45%", result.Find("cpu-clock-low")?.Evidence);
    }

    [Fact]
    public void Throttling_vram_and_encoder_rules_fire()
    {
        var result = Run(() =>
        {
            var snapshot = Snap(vramPercent: 96, encoder: 92, processes: [Game(vramGb: 7)]);
            snapshot.Gpus[0].ThrottleReasons.Add("thermal");
            return snapshot;
        });

        Assert.NotNull(result.Find("vram-nearly-full"));
        Assert.NotNull(result.Find("encoder-overloaded"));
        Assert.Contains("thermal", result.Find("gpu-throttled")?.Evidence);
    }

    [Fact]
    public void Findings_are_ordered_most_severe_first()
    {
        var result = Run(() => Snap(cpu: 97, gpu: 98, commitPercent: 98, processes: [Game(cpu: 50, gpu: 98)]));

        var severities = result.Findings.Select(f => f.Severity).ToList();
        Assert.Equal(severities.OrderByDescending(s => s), severities);
        Assert.Equal("commit-nearly-full", result.Findings[0].Id);
    }

    [Fact]
    public void A_finding_needs_several_samples_to_appear_and_several_to_clear()
    {
        var settings = new RuleSettings { WindowSamples = 1, RaiseAfterSamples = 3, ClearAfterSamples = 4 };
        var analyzer = new Analyzer(settings, new FakeProbe());
        Snapshot Busy() => Snap(cpu: 99);
        Snapshot Calm() => Snap(cpu: 10);

        Assert.Null(Run(analyzer, Busy, 2).Find("cpu-saturated"));    // 2 hits: not yet
        Assert.NotNull(Run(analyzer, Busy, 1).Find("cpu-saturated")); // 3rd hit raises it
        Assert.NotNull(Run(analyzer, Calm, 3).Find("cpu-saturated")); // 3 misses: still shown
        Assert.Null(Run(analyzer, Calm, 1).Find("cpu-saturated"));    // 4th miss clears it
    }

    [Fact]
    public void A_single_noisy_sample_does_not_clear_a_finding()
    {
        var settings = new RuleSettings { WindowSamples = 1 };
        var analyzer = new Analyzer(settings, new FakeProbe());

        Run(analyzer, () => Snap(cpu: 99), 5);
        Run(analyzer, () => Snap(cpu: 10), 1);
        Assert.NotNull(Run(analyzer, () => Snap(cpu: 99), 1).Find("cpu-saturated"));
    }

    [Fact]
    public void Shipped_rules_file_matches_the_built_in_defaults()
    {
        var shipped = RuleSettings.Load(Path.Combine(AppContext.BaseDirectory, "rules.json"));

        Assert.Equal(
            JsonSerializer.Serialize(new RuleSettings(), RuleSettings.JsonOptions),
            JsonSerializer.Serialize(shipped, RuleSettings.JsonOptions));
    }
}
