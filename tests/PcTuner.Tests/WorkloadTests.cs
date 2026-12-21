using PcTuner.Core.Analysis;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

public class WorkloadTests
{
    [Fact]
    public void The_game_is_primary_even_when_another_window_has_focus()
    {
        var probe = new FakeProbe { ForegroundPid = 7 };
        var result = Run(() => Snap(processes: [Game(), Process(7, "chat.exe", cpu: 2)]), probe: probe);

        Assert.Equal(GamePid, result.Workload.PrimaryPid);
        Assert.Equal("Game.exe", result.Workload.PrimaryName);
    }

    [Fact]
    public void A_game_at_its_menu_is_primary_while_it_is_in_front()
    {
        // Rendering, but almost nothing loaded into VRAM yet.
        var probe = new FakeProbe { ForegroundPid = GamePid };
        var result = Run(() => Snap(processes: [Game(gpu: 24, vramGb: 0.3)]), probe: probe);

        Assert.Equal(GamePid, result.Workload.PrimaryPid);
    }

    [Fact]
    public void A_small_primary_survives_alt_tab_while_it_keeps_rendering()
    {
        var probe = new FakeProbe { ForegroundPid = GamePid };
        var analyzer = new Analyzer(new RuleSettings(), probe);
        Run(analyzer, () => Snap(processes: [Game(gpu: 24, vramGb: 0.3)]), 12);

        probe.ForegroundPid = 7;
        var stillRendering = Run(analyzer, () => Snap(processes: [Game(gpu: 24, vramGb: 0.3)]), 12);
        Assert.Equal(GamePid, stillRendering.Workload.PrimaryPid);

        var wentIdle = Run(analyzer, () => Snap(processes: [Game(gpu: 0, vramGb: 0.3)]), 12);
        Assert.Equal(0, wentIdle.Workload.PrimaryPid);
    }

    [Fact]
    public void A_game_started_later_takes_over_from_a_light_app_that_was_in_front()
    {
        // A launcher or a capture tool with a live preview is in front first and becomes primary...
        var probe = new FakeProbe { ForegroundPid = 7 };
        var analyzer = new Analyzer(new RuleSettings(), probe);
        var launcher = Process(7, "Launcher.exe", gpu: 12, vramGb: 0.2);
        Assert.Equal(7, Run(analyzer, () => Snap(processes: [launcher]), 12).Workload.PrimaryPid);

        // ...then the game starts. It must not be left to show up as a "background app".
        var withGame = Run(analyzer, () => Snap(processes: [launcher, Game(gpu: 80)]), 12);
        Assert.Equal(GamePid, withGame.Workload.PrimaryPid);
        // The launcher is now the background app (it is still rendering), and the game is not.
        string evidence = withGame.Find("background-gpu")?.Evidence ?? "";
        Assert.Contains("Launcher", evidence);
        Assert.DoesNotContain("Game 80%", evidence);
    }

    [Fact]
    public void Two_heavy_apps_do_not_trade_the_primary_role_back_and_forth()
    {
        var analyzer = new Analyzer(new RuleSettings(), new FakeProbe());
        Run(analyzer, () => Snap(processes: [Game(gpu: 40)]), 12);

        var other = Process(200, "Other.exe", gpu: 90, vramGb: 3);
        Assert.Equal(GamePid, Run(analyzer, () => Snap(processes: [Game(gpu: 40), other]), 20).Workload.PrimaryPid);
    }

    [Fact]
    public void Light_gpu_users_and_the_compositor_are_never_primary()
    {
        var result = Run(() => Snap(processes:
        [
            Process(2, "wallpaper64.exe", gpu: 30, vramGb: 0.3),
            Process(3, "dwm.exe", gpu: 40, vramGb: 2),
            Process(4, "browser.exe", gpu: 1, vramGb: 1.5),
        ]));

        Assert.Equal(0, result.Workload.PrimaryPid);
    }

    [Fact]
    public void A_paused_game_stays_primary_until_it_exits()
    {
        var analyzer = new Analyzer(new RuleSettings(), new FakeProbe());
        Run(analyzer, () => Snap(processes: [Game(gpu: 70)]), 12);

        var paused = Run(analyzer, () => Snap(processes: [Game(gpu: 0)]), 20);
        Assert.Equal(GamePid, paused.Workload.PrimaryPid);

        var exited = Run(analyzer, () => Snap(), 1);
        Assert.Equal(0, exited.Workload.PrimaryPid);
    }

    [Fact]
    public void Between_two_candidates_the_focused_one_wins()
    {
        var probe = new FakeProbe { ForegroundPid = 200 };
        var result = Run(() => Snap(processes:
        [
            Game(gpu: 70),
            Process(200, "Other.exe", gpu: 30, vramGb: 3),
        ]), probe: probe);

        Assert.Equal(200, result.Workload.PrimaryPid);
    }

    [Fact]
    public void Encoder_use_marks_capture_and_names_the_process_doing_it()
    {
        var result = Run(() => Snap(encoder: 13, processes:
        [
            Game(),
            Process(4, "nvcontainer.exe", gpu: 2, encode: 13),
        ]));

        Assert.True(result.Workload.Capturing);
        Assert.Equal("nvcontainer.exe", result.Workload.CaptureName);
    }

    [Fact]
    public void No_encoder_use_means_no_capture()
    {
        var result = Run(() => Snap(encoder: 0, processes: [Game()]));
        Assert.False(result.Workload.Capturing);
    }
}
