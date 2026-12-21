using PcTuner.App;
using PcTuner.Core;

namespace PcTuner.Tests;

/// <summary>The dashboard's logic that does not need a window: spring maths, table ordering, the demo script.</summary>
public class DashboardLogicTests
{
    // Material 3's default spatial springs, at unit mass: frequency is the square root of stiffness.
    private static readonly double Default = Math.Sqrt(700);

    private static double SettleSeconds(double frequency, double damping)
    {
        double offset = -100, velocity = 0, t = 0;
        while (Math.Abs(offset) > 0.1 || Math.Abs(velocity) > 1)
        {
            (offset, velocity) = Springs.Solve(offset, velocity, frequency, damping, 1.0 / 144);
            t += 1.0 / 144;
            Assert.True(t < 5, "spring never came to rest");
        }
        return t;
    }

    [Fact]
    public void A_critically_damped_spring_never_passes_its_target()
    {
        double offset = -100, velocity = 0;
        for (int i = 0; i < 600; i++)
        {
            (offset, velocity) = Springs.Solve(offset, velocity, Default, damping: 1, t: 1.0 / 144);
            Assert.True(offset <= 1e-9, $"overshot to {offset} at frame {i}");
        }
        Assert.InRange(offset, -0.001, 0);
    }

    [Fact]
    public void A_loose_spring_overshoots_once_and_then_settles()
    {
        double offset = -100, velocity = 0, peak = 0;
        for (int i = 0; i < 1000; i++)
        {
            (offset, velocity) = Springs.Solve(offset, velocity, Math.Sqrt(380), damping: 0.6, t: 1.0 / 144);
            peak = Math.Max(peak, offset);
        }
        Assert.InRange(peak, 5, 15);          // about 9.5% overshoot at a damping ratio of 0.6
        Assert.InRange(offset, -0.01, 0.01);  // and it does come to rest
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(0.6)]
    [InlineData(1.0)]
    public void The_result_does_not_depend_on_frame_rate(double damping)
    {
        // One 100 ms step must land where ten 10 ms steps do: a slow frame cannot change the motion.
        var once = Springs.Solve(-80, 120, Default, damping, 0.1);

        (double Offset, double Velocity) many = (-80, 120);
        for (int i = 0; i < 10; i++) many = Springs.Solve(many.Offset, many.Velocity, Default, damping, 0.01);

        Assert.Equal(once.Offset, many.Offset, precision: 6);
        Assert.Equal(once.Velocity, many.Velocity, precision: 6);
    }

    [Fact]
    public void Springs_settle_in_the_time_a_transition_should_take()
    {
        Assert.InRange(SettleSeconds(Math.Sqrt(1400), 0.9), 0.1, 0.35); // fast
        Assert.InRange(SettleSeconds(Math.Sqrt(700), 0.9), 0.15, 0.5);  // default
        Assert.InRange(SettleSeconds(Math.Sqrt(300), 0.9), 0.25, 0.8);  // slow
    }

    [Fact]
    public void A_retargeted_spring_keeps_its_velocity()
    {
        // Mid-flight towards one target, the target moves. Position and speed carry over unchanged;
        // only where it is heading differs, which is what stops the motion looking like it restarted.
        var (offset, velocity) = Springs.Solve(-100, 0, Default, 0.9, 0.08);
        Assert.True(velocity > 100);

        double newOffset = offset - 50; // the target moved 50 further away
        var next = Springs.Solve(newOffset, velocity, Default, 0.9, 1.0 / 144);
        Assert.True(next.Velocity > velocity * 0.9, "velocity was lost on retarget");
    }

    [Fact]
    public void Every_profile_has_exits_no_slower_than_entrances_and_readable_values_never_bounce()
    {
        foreach (var profile in MotionProfile.All)
        {
            Assert.True(profile.Fast <= profile.Base && profile.Base <= profile.Slow, profile.Id);
            if (profile.EffectSpring is { } effect) Assert.Equal(1, effect.Damping);
            // The heartbeat plays every second, so it may not outlast any other change.
            Assert.True(profile.Pulse <= profile.Base, profile.Id);
        }
        Assert.Equal(MotionProfile.All.Count, MotionProfile.All.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void The_default_style_is_Research_and_an_unknown_or_dropped_style_falls_back_to_it()
    {
        Assert.Same(MotionProfile.Research, MotionProfile.Default);
        Assert.Equal("research", new AppSettings().MotionStyle);
        Assert.Same(MotionProfile.Research, MotionProfile.Find("no-such-style"));
        Assert.Same(MotionProfile.Research, MotionProfile.Find("instrument")); // saved by an older build
        Assert.Same(MotionProfile.Research, MotionProfile.Find(null));
        Assert.Same(MotionProfile.Still, MotionProfile.Find("STILL"));
        Assert.Contains(MotionProfile.Default, MotionProfile.All);
    }

    [Fact]
    public void A_spring_stops_once_the_rest_of_its_journey_cannot_be_seen()
    {
        var x = System.Windows.Media.TranslateTransform.XProperty;
        var opacity = System.Windows.UIElement.OpacityProperty;

        // Positions and opacity stop at the smallest visible step however far they travelled.
        Assert.Equal(Springs.RestDistance(x, 14), Springs.RestDistance(x, 400));
        Assert.InRange(Springs.RestDistance(x, 400), 0.05, 0.5);
        Assert.InRange(Springs.RestDistance(opacity, 1), 1.0 / 512, 1.0 / 128);

        // Anything else settles relative to its journey, and never at a distance of zero.
        var other = System.Windows.FrameworkElement.WidthProperty;
        Assert.Equal(0.1, Springs.RestDistance(other, 100), precision: 9);
        Assert.True(Springs.RestDistance(other, 0) > 0);

        double rest = Springs.RestDistance(x, 14);
        Assert.True(Springs.AtRest(0.1, 1, rest));
        Assert.False(Springs.AtRest(1, 0, rest));    // still visibly short of the target
        Assert.False(Springs.AtRest(0, 200, rest));  // passing through the target at speed is not rest
    }

    [Fact]
    public void A_fade_on_a_no_bounce_spring_ends_at_rest_within_a_third_of_a_second()
    {
        // The Research style's fade-in spring over a full fade, stepped at 144 Hz.
        double rest = Springs.RestDistance(System.Windows.UIElement.OpacityProperty, 1);
        double offset = -1, velocity = 0, t = 0;
        while (!Springs.AtRest(offset, velocity, rest))
        {
            (offset, velocity) = Springs.Solve(offset, velocity, Math.Sqrt(1600), 1, 1.0 / 144);
            t += 1.0 / 144;
            Assert.True(t < 1, "spring never came to rest");
        }
        Assert.InRange(t, 0.1, 0.33);
    }

    [Fact]
    public void The_bar_scale_rises_at_once_and_does_not_follow_the_leaders_jitter()
    {
        var scale = new BarScale();
        Assert.Equal(5, scale.Next(3.1));

        // The leader wanders between 2.5% and 4.5%: the scale, and so every other bar, stays put.
        for (int i = 0; i < 100; i++) Assert.Equal(5, scale.Next(i % 2 == 0 ? 2.5 : 4.5));

        Assert.Equal(50, scale.Next(41));  // a game starts: nothing may overflow, so it rises immediately
        Assert.Equal(100, scale.Next(100));
        Assert.Equal(100, scale.Next(250)); // out-of-range readings are capped, not followed
        Assert.Equal(100, scale.Next(double.NaN));
    }

    [Fact]
    public void The_bar_scale_falls_only_after_a_smaller_one_has_been_enough_for_a_while()
    {
        var scale = new BarScale();
        scale.Next(60);

        // A dip that does not last leaves the scale alone, and the wait starts again after it.
        for (int i = 0; i < 20; i++) Assert.Equal(100, scale.Next(3));
        Assert.Equal(100, scale.Next(60));

        // A sustained one lowers it, to a step that holds the highest value seen while waiting.
        for (int i = 0; i < 29; i++) Assert.Equal(100, scale.Next(i == 10 ? 7 : 3));
        Assert.Equal(10, scale.Next(3));
    }

    [Fact]
    public void A_value_sitting_near_a_step_does_not_make_the_bar_scale_flap()
    {
        var scale = new BarScale();
        scale.Next(5.2); // just over 5, so the scale is 10
        for (int i = 0; i < 200; i++) Assert.Equal(10, scale.Next(i % 2 == 0 ? 4.6 : 5.2));
    }

    private static List<ProcessInfo> Rows(params (int Pid, double Cpu)[] rows) =>
        [.. rows.Select(r => new ProcessInfo { Pid = r.Pid, Name = $"p{r.Pid}", CpuPercent = r.Cpu })];

    [Fact]
    public void Jitter_between_two_close_processes_does_not_reorder_the_table()
    {
        var ranker = new ProcessRanker();
        ranker.Rank(Rows((1, 10.0), (2, 9.5)));

        for (int i = 0; i < 30; i++)
        {
            // They trade the lead by a few tenths every second.
            var order = ranker.Rank(Rows((1, i % 2 == 0 ? 9.3 : 10.2), (2, i % 2 == 0 ? 10.1 : 9.4)));
            Assert.Equal([1, 2], order.Select(p => p.Pid));
        }
    }

    [Fact]
    public void A_process_that_clearly_pulls_ahead_does_move_up()
    {
        var ranker = new ProcessRanker();
        ranker.Rank(Rows((1, 10), (2, 4)));

        List<ProcessInfo> order = [];
        for (int i = 0; i < 6; i++) order = ranker.Rank(Rows((1, 10), (2, 25)));
        Assert.Equal([2, 1], order.Select(p => p.Pid));
    }

    [Fact]
    public void Processes_that_exit_leave_the_table_and_new_ones_join_at_the_bottom()
    {
        var ranker = new ProcessRanker();
        ranker.Rank(Rows((1, 10), (2, 5)));

        var order = ranker.Rank(Rows((2, 5), (3, 1)));
        Assert.Equal([2, 3], order.Select(p => p.Pid));
    }

    [Fact]
    public void The_demo_script_is_deterministic_and_covers_every_transition()
    {
        Assert.Equal(DemoFeed.At(7).Findings.Select(f => f.Id), DemoFeed.At(7 + DemoFeed.LoopSeconds).Findings.Select(f => f.Id));

        var perSecond = Enumerable.Range(0, DemoFeed.LoopSeconds).Select(s => DemoFeed.At(s).Findings).ToList();
        Assert.Contains(perSecond, f => f.Count == 0);                                      // the all-clear state
        Assert.Contains(perSecond, f => f.Count >= 4);                                      // a full list
        Assert.Contains(perSecond, f => f.Exists(x => x.Severity == Severity.Critical));    // a severity change
        Assert.All(perSecond, f => Assert.Equal(f.OrderByDescending(x => x.Severity), f)); // always ordered
    }
}
