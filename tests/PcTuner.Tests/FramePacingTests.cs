using System.Text.Json;
using PcTuner.App;
using PcTuner.Core;
using Box = PcTuner.App.Occlusion.Box;

namespace PcTuner.Tests;

/// <summary>
/// What PcTuner's own window costs is decided by how often the Cockpit is drawn and whether it is drawn at
/// all. Both are plain rules, checked here without a window.
/// </summary>
public class FramePacingTests
{
    // The default settings, in the window the user is working in, with fans to turn.
    private static readonly SceneMoment Default = new(
        Seen: true, Permitted: true, Mode: MotionMode.WhileFocused, Focused: true, Travel: true,
        Spin: new CockpitSettings().Spin, Pace: new CockpitSettings().Pace);

    [Fact]
    public void The_default_is_calm_and_only_while_focused()
    {
        Assert.Equal("calm", new CockpitSettings().Pace);
        Assert.Equal("focused", new CockpitSettings().Spin);
        Assert.Equal(FramePacing.Calm, FramePacing.FramesPerSecond(Default));
        // In the background the default draws one picture per reading: no loop at all.
        Assert.Equal(0, FramePacing.FramesPerSecond(Default with { Focused = false }));
        Assert.Equal(0, FramePacing.FramesPerSecond(Default with { Focused = false, Settling = true }));
    }

    [Fact]
    public void A_window_nobody_can_see_draws_nothing_whatever_is_chosen()
    {
        // Minimised, covered, on another desktop, display off: all arrive as "not seen".
        foreach (string pace in (string[])["calm", "full", "still"])
            foreach (string spin in (string[])["focused", "always", "samples"])
                foreach (var mode in Enum.GetValues<MotionMode>())
                    foreach (bool focused in (bool[])[true, false])
                    {
                        var hidden = new SceneMoment(false, true, mode, focused, true, spin, pace, Drifting: true, Handled: true, Settling: true);
                        Assert.Equal(0, FramePacing.FramesPerSecond(hidden));
                        Assert.False(FramePacing.MayAnimate(hidden));
                    }
    }

    [Fact]
    public void Reduced_motion_battery_and_remote_sessions_draw_single_pictures()
    {
        // Windows' animation effects off, animations Off, battery power and a remote session all arrive as "not permitted".
        var spared = Default with { Permitted = false, Spin = "always", Pace = "full", Mode = MotionMode.Always, Handled = true, Settling = true };
        Assert.Equal(0, FramePacing.FramesPerSecond(spared));
        // So does the motion style Still, in which nothing travels.
        Assert.Equal(0, FramePacing.FramesPerSecond(Default with { Travel = false, Spin = "always", Settling = true }));
    }

    [Theory]
    [InlineData("full", true, FramePacing.Display)]
    [InlineData("full", false, FramePacing.FullBackground)]
    [InlineData("calm", true, FramePacing.Calm)]
    [InlineData("calm", false, FramePacing.CalmBackground)]
    [InlineData("still", true, 0)]
    [InlineData("still", false, 0)]
    public void Fans_that_always_turn_are_paced_by_the_choice_and_by_focus(string pace, bool focused, int expected)
    {
        Assert.Equal(expected, FramePacing.FramesPerSecond(Default with { Spin = "always", Pace = pace, Focused = focused }));
    }

    [Fact]
    public void The_background_never_costs_more_than_the_foreground_and_calm_never_more_than_full()
    {
        foreach (string spin in (string[])["focused", "always", "samples"])
            foreach (var mode in Enum.GetValues<MotionMode>())
                foreach (bool settling in (bool[])[true, false])
                    foreach (bool drifting in (bool[])[true, false])
                    {
                        var at = Default with { Spin = spin, Mode = mode, Settling = settling, Drifting = drifting };
                        int Rate(string pace, bool focused) => FramePacing.FramesPerSecond(at with { Pace = pace, Focused = focused });
                        foreach (string pace in (string[])["calm", "full", "still"]) Assert.True(Rate(pace, false) <= Rate(pace, true));
                        foreach (bool focused in (bool[])[true, false])
                        {
                            Assert.True(Rate("still", focused) <= Rate("calm", focused));
                            Assert.True(Rate("calm", focused) <= Rate("full", focused));
                        }
                    }
    }

    [Fact]
    public void Each_reading_settles_in_a_short_burst_then_stops()
    {
        var samples = Default with { Spin = "samples" };
        Assert.Equal(FramePacing.Calm, FramePacing.FramesPerSecond(samples with { Settling = true }));
        Assert.Equal(0, FramePacing.FramesPerSecond(samples));
        // Animations set to Always let it settle in the background too, at the background's pace.
        Assert.Equal(FramePacing.CalmBackground, FramePacing.FramesPerSecond(samples with { Settling = true, Focused = false, Mode = MotionMode.Always }));
        Assert.Equal(0, FramePacing.FramesPerSecond(samples with { Focused = false, Mode = MotionMode.Always }));
    }

    [Fact]
    public void What_the_user_handles_is_smooth_at_every_pace_and_only_for_as_long()
    {
        foreach (string pace in (string[])["calm", "full", "still"])
        {
            Assert.Equal(FramePacing.Display, FramePacing.FramesPerSecond(Default with { Pace = pace, Spin = "samples", Handled = true }));
            Assert.True(FramePacing.FramesPerSecond(Default with { Pace = pace, Spin = "samples" }) == 0);
        }
    }

    [Fact]
    public void Still_stops_the_fans_and_the_turntable()
    {
        var still = Default with { Pace = "still", Spin = "always", Drifting = true, Settling = true };
        Assert.False(FramePacing.Spinning(still));
        Assert.Equal(0, FramePacing.FramesPerSecond(still));
        Assert.True(FramePacing.Spinning(Default with { Spin = "always", Focused = false }));
        Assert.False(FramePacing.Spinning(Default with { Focused = false }));
        Assert.False(FramePacing.Spinning(Default with { Spin = "samples" }));
    }

    [Fact]
    public void The_low_paces_are_kept_by_a_timer_and_the_calm_default_fits_the_budget()
    {
        Assert.True(FramePacing.Calm <= FramePacing.TimerUpTo && FramePacing.FullBackground <= FramePacing.TimerUpTo);
        Assert.True(FramePacing.Display > FramePacing.TimerUpTo);
        Assert.True(FramePacing.CalmBackground < FramePacing.Calm && FramePacing.Calm < FramePacing.FullBackground);
        // Windows' timer ticks every 15.625 ms and rounds a wait up to its next tick: each pace must come out as asked.
        foreach (int pace in (int[])[FramePacing.Calm, FramePacing.CalmBackground, FramePacing.FullBackground])
        {
            double fires = Math.Ceiling(FramePacing.TimerInterval(pace).TotalMilliseconds / 15.625) * 15.625;
            Assert.Equal(pace, 1000 / fires, 6);
        }
    }

    [Theory]
    [InlineData(5, 40, 5)]      // a slow fan turns as far as its speed says
    [InlineData(43, 40, 16)]    // a busy one at eight pictures a second would pass the next blade's place: held under half way
    [InlineData(-43, 40, -16)]  // the other way round too
    [InlineData(0.32, 0.5, 0.2)]
    public void Nothing_that_repeats_steps_past_half_way_to_the_next(double wanted, double period, double expected)
    {
        Assert.Equal(expected, FramePacing.Step(wanted, period), 9);
    }

    // --- whether anyone can see it ---

    [Fact]
    public void A_window_in_use_is_never_taken_for_hidden()
    {
        var plain = new Presence.Signs(Minimised: false, Cloaked: false, DisplayOff: false, Locked: false, Covered: false, Remote: false, Touched: false);
        Assert.Equal(Presence.Sight.Seen, Presence.Of(plain));
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { Minimised = true }));
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { Cloaked = true }));
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { DisplayOff = true }));
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { Locked = true }));
        Assert.Equal(Presence.Sight.Covered, Presence.Of(plain with { Covered = true }));

        // The pointer or the keyboard used inside it settles it, whatever a notice or the outlines of other windows said.
        Assert.Equal(Presence.Sight.Seen, Presence.Of(plain with { Covered = true, Touched = true }));
        Assert.Equal(Presence.Sight.Seen, Presence.Of(plain with { DisplayOff = true, Locked = true, Touched = true }));
        // Minimised and another desktop are certain: nothing can be used in a window that is not on the screen.
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { Minimised = true, Touched = true }));

        // In a remote session the display that is off is the one on the desk, not the one being looked at.
        Assert.Equal(Presence.Sight.Seen, Presence.Of(plain with { DisplayOff = true, Remote = true }));
        Assert.Equal(Presence.Sight.Unseen, Presence.Of(plain with { Locked = true, Remote = true }));
    }

    [Fact]
    public void A_covered_window_still_shows_one_reading_in_five()
    {
        // Covered is worked out from outlines and styles, which is not proof: a picture that is at most five
        // seconds old is the price of being wrong, and a fifth of one picture a second is the price of being right.
        int shown = 0, heldBack = 0;
        for (int reading = 0; reading < 20; reading++)
        {
            if (Presence.Glimpse(Presence.Sight.Covered, heldBack)) { shown++; heldBack = 0; }
            else heldBack++;
        }
        Assert.Equal(4, shown);
        // Minimised, another desktop, the display off, locked: none at all, however long.
        Assert.False(Presence.Glimpse(Presence.Sight.Unseen, 1000));
        Assert.False(Presence.Glimpse(Presence.Sight.Seen, 1000));
    }

    // --- covered by other windows ---

    private static readonly Box Window = new(100, 60, 1700, 960);

    [Fact]
    public void A_window_is_covered_only_when_no_pixel_shows()
    {
        Assert.True(Occlusion.Hides(0x100, "TaskManagerWindow"));
        Assert.True(Occlusion.Hides(0x200100, "Chrome_WidgetWin_1"));              // a browser, or an Electron app
        Assert.False(Occlusion.Hides(0x280100, "Chrome_WidgetWin_1"));             // the same, layered: may be see-through
        Assert.False(Occlusion.Hides(0x200100, "CASCADIA_HOSTING_WINDOW_CLASS"));  // composed by its app: cannot tell
        Assert.False(Occlusion.Hides(0x8080080, "CEF-OSC-WIDGET"));                // an overlay
        Assert.False(Occlusion.Hides(0x20, "Anything"));
        Assert.False(Occlusion.Covered(Window, []));
        Assert.True(Occlusion.Covered(Window, [new Box(0, 0, 1920, 1080)]));
        Assert.True(Occlusion.Covered(Window, [Window]));
        // One pixel short on one side.
        Assert.False(Occlusion.Covered(Window, [new Box(0, 0, 1699, 1080)]));
        Assert.False(Occlusion.Covered(Window, [new Box(101, 0, 1920, 1080)]));
        Assert.False(Occlusion.Covered(Window, [new Box(0, 61, 1920, 1080)]));
        Assert.False(Occlusion.Covered(Window, [new Box(0, 0, 1920, 959)]));
        // Elsewhere, or empty.
        Assert.False(Occlusion.Covered(Window, [new Box(1920, 0, 3840, 1080), new Box(0, 0, 0, 0)]));
        Assert.False(Occlusion.Covered(new Box(0, 0, 0, 0), [new Box(0, 0, 1920, 1080)]));
    }

    [Fact]
    public void Several_windows_can_cover_it_between_them()
    {
        // Two halves side by side, overlapping.
        Assert.True(Occlusion.Covered(Window, [new Box(0, 0, 1000, 1080), new Box(900, 0, 1920, 1080)]));
        // Two halves with a one-pixel gap between them.
        Assert.False(Occlusion.Covered(Window, [new Box(0, 0, 1000, 1080), new Box(1001, 0, 1920, 1080)]));
        // Four quarters and a small one over the middle, in any order.
        Box[] quarters = [new(0, 0, 900, 500), new(900, 0, 1920, 500), new(0, 500, 900, 1080), new(900, 500, 1920, 1080)];
        Assert.True(Occlusion.Covered(Window, quarters));
        Assert.True(Occlusion.Covered(Window, quarters.Reverse()));
        Assert.False(Occlusion.Covered(Window, quarters.Take(3)));
        // A window in the middle with a ring of four round it.
        Box[] ring = [new(400, 300, 1200, 700), new(0, 0, 1920, 300), new(0, 700, 1920, 1080), new(0, 300, 400, 700), new(1200, 300, 1920, 700)];
        Assert.True(Occlusion.Covered(Window, ring));
        Assert.False(Occlusion.Covered(Window, ring.Skip(1)));
    }

    [Fact]
    public void A_desktop_shattered_into_very_many_pieces_counts_as_visible()
    {
        // A comb of thin windows leaves hundreds of strips; the answer must be the safe one and must come quickly.
        var comb = Enumerable.Range(0, 2000).Select(i => new Box(100 + i * 2, 60 + i % 7, 101 + i * 2, 900));
        Assert.False(Occlusion.Covered(Window, comb));
    }

    [Fact]
    public void A_maximized_window_stays_inside_its_monitor()
    {
        // The working area of a 1920 x 1080 monitor with a taskbar at the bottom, and of one above it.
        foreach (var work in (Box[])[new(0, 0, 1920, 1032), new(0, -1080, 1920, -48), new(1920, 0, 3840, 1080)])
        {
            var box = Occlusion.Maximized(work);
            Assert.True(box.Left >= work.Left && box.Top >= work.Top && box.Right <= work.Right && box.Bottom <= work.Bottom);
            // Not the working area itself: Windows would add its resize border again, onto the monitors beside.
            Assert.NotEqual(work, box);
            Assert.Equal(1, (work.Bottom - work.Top) - (box.Bottom - box.Top));
            Assert.Equal(work.Right - work.Left, box.Right - box.Left);
        }
    }

    [Fact]
    public void On_a_monitor_larger_than_the_primary_one_maximizing_is_left_to_windows()
    {
        // Windows reads the size asked for against the primary monitor and adds the difference to a larger
        // one, so "one row short" of a 2560 x 1440 monitor beside a 1920 x 1080 primary would come out
        // 3200 x 1759. There the answer is left alone.
        Box primary = new(0, 0, 1920, 1080), primaryWork = new(0, 0, 1920, 1032);
        Assert.Equal(new Box(0, 0, 1920, 1031), Occlusion.MaximizedOn(primary, primaryWork, primary: true, 1920, 1080));
        // The same size beside it, and a smaller one: asked for as on the primary.
        Assert.Equal(new Box(1920, 0, 3840, 1031), Occlusion.MaximizedOn(new(1920, 0, 3840, 1080), new(1920, 0, 3840, 1032), primary: false, 1920, 1080));
        Assert.Equal(new Box(-1280, 0, 0, 1023), Occlusion.MaximizedOn(new(-1280, 0, 0, 1024), new(-1280, 0, 0, 1024), primary: false, 1920, 1080));
        // Larger in either direction: Windows' own.
        Assert.Null(Occlusion.MaximizedOn(new(1920, 0, 4480, 1440), new(1920, 0, 4480, 1392), primary: false, 1920, 1080));
        Assert.Null(Occlusion.MaximizedOn(new(1920, 0, 5360, 1080), new(1920, 0, 5360, 1032), primary: false, 1920, 1080));
        Assert.Null(Occlusion.MaximizedOn(new(1920, 0, 3000, 1920), new(1920, 0, 3000, 1872), primary: false, 1920, 1080));
        // A large primary is the primary: nothing is added to what is asked for on it.
        Assert.Equal(new Box(0, 0, 3840, 2111), Occlusion.MaximizedOn(new(0, 0, 3840, 2160), new(0, 0, 3840, 2112), primary: true, 3840, 2160));
    }

    // --- settings ---

    [Fact]
    public void The_pace_is_saved_and_an_unknown_one_is_the_default()
    {
        var settings = new AppSettings { Cockpit = new CockpitSettings { Pace = "full", Spin = "always" } };
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) } };
        var read = AppSettings.Read(JsonSerializer.Serialize(settings, options));
        Assert.Equal("full", read.Cockpit.Checked().Pace);
        Assert.Equal("always", read.Cockpit.Checked().Spin);

        // A file from before there was a pace, such as the one this was measured against: the rest is kept, the pace is Calm.
        var older = AppSettings.Read("""{ "motion": "whileFocused", "cockpit": { "spin": "always", "cooler": "aio360" } }""");
        Assert.Equal("calm", older.Cockpit.Checked().Pace);
        Assert.Equal("always", older.Cockpit.Checked().Spin);
        Assert.Equal("aio360", older.Cockpit.Checked().Cooler);

        Assert.Equal("calm", (new CockpitSettings { Pace = "frantic" }).Checked().Pace);
        foreach (var (id, _) in CockpitSettings.PaceChoices) Assert.Equal(id, (new CockpitSettings { Pace = id }).Checked().Pace);
        var look = new CockpitSettings();
        Assert.True(CockpitSettings.TrySet(ref look, "pace", "still"));
        Assert.Equal("still", look.Pace);
    }

    // --- the footer ---

    [Fact]
    public void The_collector_reports_each_dashboard_window_and_the_footer_shows_this_one()
    {
        List<ProcessInfo> processes =
        [
            new() { Pid = 10, Name = "game.exe", CpuPercent = 40, GpuPercent = 90 },
            new() { Pid = 20, Name = "PcTuner.App.exe", CpuPercent = 0.4, GpuPercent = 2.1, WorkingSetBytes = 150 << 20 },
            new() { Pid = 30, Name = "pctuner.app.exe", CpuPercent = 0.1, GpuPercent = 0 },
            new() { Pid = 40, Name = "PcTuner.Service.exe", CpuPercent = 0.2 },
        ];
        var windows = SelfInfo.WindowsAmong(processes);
        Assert.Equal([20, 30], windows.Select(w => w.Pid));
        Assert.Equal(2.1, windows[0].GpuPercent);

        var self = new SelfInfo { CpuPercent = 0.2, WorkingSetBytes = 70 << 20, SampleMilliseconds = 12, Windows = windows };
        string footer = ViewText.OwnCost(self, 20);
        Assert.Contains("collector 0.20% CPU", footer);
        Assert.Contains("this window 0.4% CPU", footer);
        Assert.Contains("2.1% GPU", footer);
        // Another window's figures are not this one's, and with none reported nothing is claimed.
        Assert.DoesNotContain("this window", ViewText.OwnCost(self, 99));
        Assert.DoesNotContain("GPU", ViewText.OwnCost(new SelfInfo { CpuPercent = 0.2 }, 20));

        // It survives the trip from the collector, and a line from an older collector simply has none.
        var sent = SnapshotJson.Parse(JsonSerializer.Serialize(new Snapshot { Self = self }, SnapshotJson.Options))!;
        Assert.Equal(2.1, sent.Self.Windows!.Single(w => w.Pid == 20).GpuPercent);
        Assert.Null(SnapshotJson.Parse("""{ "self": { "cpuPercent": 0.2 } }""")!.Self.Windows);
    }
}
