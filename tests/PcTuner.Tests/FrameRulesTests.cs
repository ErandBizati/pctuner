using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Frames;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

public class FrameRulesTests
{
    private static FrameInfo Steady() => new()
    {
        Program = "Game.exe", Fps = 143.4, LowFps = 96.2, FrameMsMedian = 6.9, FrameMsP95 = 7.4, FrameMsP99 = 9.8,
        FrameMsWorst = 12, Stutters = 0, FramesInWindow = 717, WindowSeconds = 5, Source = FrameSampler.SourceName,
    };

    private static FrameInfo Hitching() => new()
    {
        Program = "Game.exe", Fps = 131.2, LowFps = 31.4, FrameMsMedian = 6.9, FrameMsP95 = 8.1, FrameMsP99 = 24.6,
        FrameMsWorst = 48.3, Stutters = 9, FramesInWindow = 656, WindowSeconds = 5, Source = FrameSampler.SourceName,
    };

    /// <summary>A rule window of one sample per entry, with the game as the primary app in each.</summary>
    private static RuleContext Context(params FrameInfo?[] frames)
    {
        List<Snapshot> window = [];
        foreach (var info in frames)
        {
            var snapshot = Snap(cpu: 40, gpu: 70, processes: [Game()]);
            snapshot.Workload = new WorkloadInfo { PrimaryPid = GamePid, PrimaryName = "Game.exe" };
            snapshot.Frames = info;
            window.Add(snapshot);
        }
        return new RuleContext(window, new RuleSettings(), new EnvironmentFacts());
    }

    private static FrameInfo?[] Samples(int hitching, int steady) =>
        [.. Enumerable.Repeat(Steady(), steady), .. Enumerable.Repeat(Hitching(), hitching)];

    [Fact]
    public void Steady_frames_raise_nothing()
    {
        Assert.Null(FrameRules.UnevenFramePacing(Context(Samples(hitching: 0, steady: 10))));
    }

    [Fact]
    public void Frames_that_keep_hitching_are_reported_with_the_numbers()
    {
        var finding = FrameRules.UnevenFramePacing(Context(Samples(hitching: 10, steady: 0)));

        Assert.NotNull(finding);
        Assert.Equal(Severity.Warning, finding.Severity);
        Assert.Equal("Game.exe", finding.Subject);
        Assert.Contains("Game", finding.Title);
        Assert.Contains("131 fps", finding.Evidence);
        Assert.Contains("1% low 31", finding.Evidence);
        Assert.Contains("24.6 ms", finding.Evidence);
        Assert.Contains("9 of the last 656 frames", finding.Evidence);
        Assert.Contains("10 of the last 10 samples", finding.Evidence);
        Assert.Contains("the findings beside this one say what is short", finding.Advice);
        Assert.Contains("not what reached the screen", finding.Advice);
    }

    [Theory]
    [InlineData(6, true)]  // most of the window
    [InlineData(5, false)] // half is not most
    [InlineData(2, false)] // one bad moment
    public void It_takes_most_of_the_window_to_call_pacing_uneven(int hitching, bool expected)
    {
        var context = Context(Samples(hitching, steady: 10 - hitching));
        Assert.Equal(expected, FrameRules.UnevenFramePacing(context) is not null);
    }

    [Fact]
    public void A_window_that_was_uneven_but_no_longer_is_raises_nothing()
    {
        FrameInfo?[] recovered = [.. Enumerable.Repeat(Hitching(), 7), .. Enumerable.Repeat(Steady(), 3)];
        Assert.Null(FrameRules.UnevenFramePacing(Context(recovered)));
    }

    [Fact]
    public void A_few_long_frames_without_a_high_99th_percentile_are_not_uneven_pacing()
    {
        var once = Hitching();
        once.FrameMsP99 = 9.5; // under twice the 6.9 ms median: the hitches are rare one-offs
        Assert.Null(FrameRules.UnevenFramePacing(Context([.. Enumerable.Repeat(once, 10)])));

        var jitter = Hitching();
        jitter.Stutters = FrameRules.MinStuttersPerSample - 1;
        Assert.Null(FrameRules.UnevenFramePacing(Context([.. Enumerable.Repeat(jitter, 10)])));
    }

    [Fact]
    public void No_frame_data_means_no_finding_and_no_verdict()
    {
        var context = Context(new FrameInfo?[10]);
        Assert.Null(FrameRules.UnevenFramePacing(context));
        Assert.Null(FrameRules.Verdict(context));
    }

    [Fact]
    public void Samples_without_frames_count_against_most_of_the_window()
    {
        // Capture only just started: four uneven samples out of ten is not yet most.
        FrameInfo?[] starting = [.. new FrameInfo?[6], .. Enumerable.Repeat(Hitching(), 4)];
        Assert.Null(FrameRules.UnevenFramePacing(Context(starting)));
        Assert.NotNull(FrameRules.Verdict(Context(starting)));
    }

    [Fact]
    public void Frames_of_another_program_than_the_primary_app_are_ignored()
    {
        var context = Context(Samples(hitching: 10, steady: 0));
        foreach (var snapshot in context.Window) snapshot.Frames!.Program = "Launcher.exe";

        Assert.Null(FrameRules.UnevenFramePacing(context));
        Assert.Null(FrameRules.Verdict(context));
    }

    [Fact]
    public void Nothing_is_said_without_a_primary_app()
    {
        var context = Context(Samples(hitching: 10, steady: 0));
        context.Latest.Workload = new WorkloadInfo();

        Assert.Null(FrameRules.UnevenFramePacing(context));
        Assert.Null(FrameRules.Verdict(context));
    }

    [Fact]
    public void The_verdict_gives_the_measured_rate_and_says_when_it_is_uneven()
    {
        Assert.Equal("Measured frame rate: 143 fps, 1% low 96.", FrameRules.Verdict(Context(Samples(0, 10))));
        Assert.Equal("Measured frame rate: 131 fps, 1% low 31, uneven.", FrameRules.Verdict(Context(Samples(10, 0))));
    }
}
