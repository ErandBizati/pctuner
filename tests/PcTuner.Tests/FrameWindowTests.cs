using PcTuner.Core.Frames;

namespace PcTuner.Tests;

public class FrameWindowTests
{
    // Timestamps in microseconds, so a frame time reads directly: 16_667 is a 60 fps frame.
    private const long Second = 1_000_000;
    private const int Pid = 100;

    private static FrameWindow Window() => new(windowSeconds: 5, ticksPerSecond: Second);

    /// <summary>Presents one frame after another with the given frame times; returns the time of the last one.</summary>
    private static long Present(FrameWindow window, IEnumerable<long> frameTimes, long start = 0, int pid = Pid, ulong swapChain = 0)
    {
        long now = start;
        window.Add(pid, now, swapChain);
        foreach (long frame in frameTimes)
        {
            now += frame;
            window.Add(pid, now, swapChain);
        }
        return now;
    }

    [Fact]
    public void A_steady_144_fps_stream_reads_as_144_with_no_stutter()
    {
        var window = Window();
        long now = Present(window, Enumerable.Repeat(Second / 144, 144 * 8));

        var frames = window.Measure(Pid, now)!;

        Assert.Equal(144, frames.Fps, 0.1);
        Assert.Equal(144, frames.LowFps, 0.1);
        Assert.Equal(6.944, frames.FrameMsMedian, 0.001);
        Assert.Equal(frames.FrameMsMedian, frames.FrameMsWorst, 0.001);
        Assert.Equal(0, frames.Stutters);
        Assert.Equal(720, frames.FramesInWindow); // five seconds' worth, although eight were presented
        Assert.Equal(5, frames.WindowSeconds, 0.01);
        Assert.InRange(frames.RecentMs.Length, 144, 145); // the last second (a frame is 6.944 ms, cut to whole microseconds)
    }

    [Fact]
    public void Three_long_frames_in_a_60_fps_stream_are_three_stutters()
    {
        var window = Window();
        var times = Enumerable.Repeat(16_667L, 280).ToArray();
        times[50] = times[150] = times[250] = 50_000;
        long now = Present(window, times);

        var frames = window.Measure(Pid, now)!;

        Assert.Equal(3, frames.Stutters);
        Assert.Equal(50, frames.FrameMsWorst, 0.001);
        Assert.Equal(16.667, frames.FrameMsMedian, 0.001);
        Assert.Equal(16.667, frames.FrameMsP95, 0.001);
        Assert.Equal(50, frames.FrameMsP99, 0.001); // 280 frames: the 99th percentile is the third slowest
        Assert.Equal(20, frames.LowFps, 0.01);       // the slowest hundredth is two frames of 50 ms
        Assert.InRange(frames.Fps, 58, 60);          // the long frames cost a little of the average
    }

    [Fact]
    public void One_percent_low_is_the_frame_rate_over_the_slowest_hundredth_of_frames()
    {
        var window = Window();
        var times = Enumerable.Repeat(10_000L, 200).ToArray();
        times[20] = 40_000;
        times[120] = 60_000;
        long now = Present(window, times);

        // Two frames of 200 took 100 ms between them: 20 fps. Not the average of 25 and 16.7.
        Assert.Equal(20, window.Measure(Pid, now)!.LowFps, 0.001);
    }

    [Fact]
    public void One_percent_low_of_fewer_than_100_frames_is_the_single_slowest_frame()
    {
        var window = Window();
        var times = Enumerable.Repeat(10_000L, 50).ToArray();
        times[25] = 100_000;
        long now = Present(window, times);

        Assert.Equal(10, window.Measure(Pid, now)!.LowFps, 0.001);
    }

    [Fact]
    public void A_gap_of_more_than_a_second_is_a_pause_not_a_frame()
    {
        var window = Window();
        long paused = Present(window, Enumerable.Repeat(10_000L, 30));
        long now = Present(window, Enumerable.Repeat(10_000L, 30), start: paused + 3 * Second);

        var frames = window.Measure(Pid, now)!;

        Assert.Equal(60, frames.FramesInWindow);
        Assert.Equal(10, frames.FrameMsWorst, 0.001);
        Assert.Equal(0, frames.Stutters);
        Assert.Equal(100, frames.Fps, 0.001);          // over the time spent drawing, not the pause
        Assert.Equal(0.6, frames.WindowSeconds, 0.001);
    }

    [Fact]
    public void A_frame_of_just_under_a_second_still_counts()
    {
        var window = Window();
        var times = Enumerable.Repeat(10_000L, 40).ToArray();
        times[20] = 900_000;
        long now = Present(window, times);

        var frames = window.Measure(Pid, now)!;
        Assert.Equal(900, frames.FrameMsWorst, 0.001);
        Assert.Equal(1, frames.Stutters);
    }

    [Fact]
    public void Too_few_frames_give_nothing()
    {
        var window = Window();
        long now = Present(window, Enumerable.Repeat(10_000L, FrameWindow.MinFrames - 1));
        Assert.Null(window.Measure(Pid, now));

        window.Add(Pid, now += 10_000);
        Assert.NotNull(window.Measure(Pid, now));

        Assert.Null(window.Measure(Pid + 1, now)); // a process that never presented
    }

    [Fact]
    public void An_app_that_stopped_presenting_gives_nothing_rather_than_old_figures()
    {
        var window = Window();
        long last = Present(window, Enumerable.Repeat(10_000L, 100));

        Assert.NotNull(window.Measure(Pid, last + Second)); // events arrive up to a second late: still current
        Assert.Null(window.Measure(Pid, last + 3 * Second));
    }

    [Fact]
    public void The_graph_points_are_the_last_second_and_at_most_240()
    {
        var window = Window();
        long now = Present(window, Enumerable.Repeat(2_000L, 1500)); // 500 fps

        var recent = window.Measure(Pid, now)!.RecentMs;

        Assert.Equal(FrameWindow.MaxRecentPoints, recent.Length);
        Assert.All(recent, ms => Assert.Equal(2f, ms, 0.001f));
    }

    [Fact]
    public void Memory_is_bounded_for_a_very_fast_app_and_for_very_many_apps()
    {
        var window = Window();
        long now = Present(window, Enumerable.Repeat(500L, 100_000)); // 2000 fps for 50 s

        var frames = window.Measure(Pid, now)!;
        Assert.Equal(FrameWindow.MaxEventsPerProcess - 1, frames.FramesInWindow);
        Assert.Equal(2000, frames.Fps, 0.001); // a shorter stretch, the same answer

        for (int pid = 1000; pid < 1500; pid++) window.Add(pid, now);
        Assert.Equal(FrameWindow.MaxProcesses, window.Pids.Length);
        Assert.NotNull(window.Measure(Pid, now)); // the ones already held are kept
    }

    [Fact]
    public void A_process_not_seen_for_ten_seconds_is_forgotten()
    {
        var window = Window();
        long gone = Present(window, Enumerable.Repeat(10_000L, 50), pid: 1);
        long now = Present(window, Enumerable.Repeat(10_000L, 50), start: gone + 9 * Second, pid: 2);

        window.Forget(now);
        Assert.Equal([1, 2], window.Pids.Order());

        window.Forget(gone + 11 * Second);
        Assert.Equal([2], window.Pids);

        window.Forget(now + 11 * Second);
        Assert.Empty(window.Pids);
    }

    [Fact]
    public void Two_swap_chains_in_one_process_are_measured_apart_when_their_addresses_are_known()
    {
        // Two windows of one program, each drawing 60 fps, the second a millisecond after the first.
        var apart = Window();
        var together = Window();
        long now = 0;
        for (int i = 0; i < 300; i++)
        {
            now = i * 16_667L;
            apart.Add(Pid, now, swapChain: 0xA);
            apart.Add(Pid, now += 1_000, swapChain: 0xB);
            together.Add(Pid, now - 1_000);
            together.Add(Pid, now);
        }

        var frames = apart.Measure(Pid, now)!;
        Assert.Equal(60, frames.Fps, 0.01);
        Assert.Equal(0, frames.Stutters);

        // The limit when the address is not known: one stream at twice the rate, every other frame "long".
        var mixed = together.Measure(Pid, now)!;
        Assert.Equal(120, mixed.Fps, 0.5);
        Assert.True(mixed.Stutters > 100);
    }

    [Fact]
    public void More_swap_chains_than_are_kept_apart_still_give_figures()
    {
        // Seen live: a wallpaper program with nine swap chains at 20 fps each.
        var window = Window();
        long now = 0;
        for (int i = 0; i < 100; i++)
            for (uint chain = 1; chain <= FrameWindow.MaxSwapChainsPerProcess + 4; chain++)
                window.Add(Pid, now = i * 50_000L + chain * 1_000, chain);

        var frames = window.Measure(Pid, now)!;
        Assert.InRange(frames.Fps, 20, 20 * 5); // one chain's 20, or the shared stream of the five that did not fit
        Assert.Single(window.Pids);
    }

    [Fact]
    public void An_event_older_than_the_last_one_is_dropped()
    {
        var window = Window();
        long now = Present(window, Enumerable.Repeat(10_000L, 50));
        window.Add(Pid, now - 5_000);

        var frames = window.Measure(Pid, now)!;
        Assert.Equal(50, frames.FramesInWindow);
        Assert.Equal(10, frames.FrameMsWorst, 0.001);
    }

    [Fact]
    public async Task Adding_and_measuring_from_two_threads_at_once_is_safe()
    {
        var window = Window();
        long clock = 0;
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 200_000; i++) window.Add(Pid + i % 3, Interlocked.Add(ref clock, 1_000));
        });

        while (!writer.IsCompleted)
        {
            long now = Interlocked.Read(ref clock);
            if (window.Measure(Pid, now) is { } frames)
                Assert.InRange(frames.FrameMsMedian, 0.9, 3.1);
            window.Forget(now);
        }
        await writer;

        Assert.Equal(200_000, window.TotalEvents);
        Assert.NotNull(window.Measure(Pid, Interlocked.Read(ref clock)));
    }
}
