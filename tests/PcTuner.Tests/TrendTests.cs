using System.IO;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

/// <summary>
/// The long-term checks, including the innocent patterns each one must stay quiet for. Each step of a
/// scenario is one minute of history (see <see cref="Scenario.Watch"/>).
/// </summary>
public class TrendTests
{
    // --- constant writers (window: 20 minutes at 1 MB/s) ---

    [Fact]
    public void A_process_that_writes_steadily_is_reported_with_what_it_wrote()
    {
        var result = Watch(30, _ => [Background(5, "Logger.exe", writeMb: 3)], diskWriteMb: 3);

        var finding = result.Find("constant-writer");
        Assert.NotNull(finding);
        Assert.Contains("Logger", finding.Title);
        Assert.Contains("3.0 MB/s", finding.Evidence);
        Assert.Contains("20 of those minutes", finding.Evidence);
    }

    [Fact]
    public void The_reported_nvidia_logging_rate_is_caught_and_explained()
    {
        // About 1.4 MB/s was reproduced for the November 2026 driver bug.
        var result = Watch(30, _ => [Background(5, "NVDisplay.Container.exe", writeMb: 1.4)], diskWriteMb: 1.6);

        var finding = result.Find("constant-writer");
        Assert.Contains("NVDisplay.Container", finding?.Title);
        Assert.Contains("621.35", finding?.Advice);
    }

    [Fact]
    public void Nvidia_replay_recording_is_explained_by_the_shipped_rules_file()
    {
        // Seen on the development PC: Instant Replay recording for hours, flagged at 1.8 MB/s. The published
        // program reads its notes from rules.json, and Windows reports this process name in lower case.
        var shipped = RuleSettings.Load(Path.Combine(AppContext.BaseDirectory, "rules.json"));
        var result = Watch(30, _ => [Background(5, "nvcontainer.exe", writeMb: 1.8)], diskWriteMb: 2.2, settings: shipped);

        Assert.Contains("Instant Replay", result.Find("constant-writer")?.Advice);
    }

    [Fact]
    public void Notes_read_from_a_file_match_process_names_in_any_case()
    {
        // Two keys that differ only in case must not stop the file loading; the later one wins.
        var loaded = System.Text.Json.JsonSerializer.Deserialize<RuleSettings>(
            """{ "writerNotes": { "LOGGER.EXE": "first", "logger.exe": "second" } }""", RuleSettings.JsonOptions)!;
        var result = Watch(30, _ => [Background(5, "Logger.exe", writeMb: 3)], diskWriteMb: 3, settings: loaded);

        Assert.EndsWith("second", result.Find("constant-writer")?.Advice);
    }

    [Fact]
    public void A_browser_saving_its_session_is_below_the_bar()
    {
        // The worst published figure for session saving was about 35 GB a day, or 0.4 MB/s.
        var result = Watch(30, _ => [Background(5, "browser.exe", writeMb: 0.4)], diskWriteMb: 0.5);
        Assert.Null(result.Find("constant-writer"));
    }

    [Fact]
    public void A_short_burst_is_not_constant_writing_even_when_it_is_large()
    {
        // An install or a download finishing: far over the average, but in 3 minutes of 20.
        var result = Watch(30, m => [Background(5, "Installer.exe", writeMb: m is >= 20 and < 23 ? 200 : 0)], diskWriteMb: 20);
        Assert.Null(result.Find("constant-writer"));
    }

    [Fact]
    public void Output_the_disks_never_recorded_is_not_called_disk_writing()
    {
        // The per-process counter includes pipes and sockets; a streaming or networked app looks like this.
        var result = Watch(30, _ => [Background(5, "Streamer.exe", writeMb: 6)], diskWriteMb: 0.2);
        Assert.Null(result.Find("constant-writer"));
    }

    [Fact]
    public void Nothing_is_judged_before_a_full_window_of_history()
    {
        var result = Watch(15, _ => [Background(5, "Logger.exe", writeMb: 3)], diskWriteMb: 3);
        Assert.Null(result.Find("constant-writer"));
        Assert.Equal(15, result.WatchedMinutes);
        Assert.Equal(30, result.WatchNeededMinutes);
    }

    [Fact]
    public void The_kernel_flushing_the_file_cache_is_not_an_app_to_blame()
    {
        var result = Watch(30, _ => [Background(4, "System", writeMb: 8)], diskWriteMb: 8);
        Assert.Null(result.Find("constant-writer"));
    }

    [Fact]
    public void Short_lived_processes_of_one_program_add_up()
    {
        // A helper that is restarted every minute never lives long enough to be caught one process at a time.
        var result = Watch(30, m => [Background(100 + m, "Helper.exe", writeMb: 2)], diskWriteMb: 2);
        Assert.Contains("Helper", result.Find("constant-writer")?.Title);
    }

    // --- background CPU (window: 10 minutes at 80% of one core) ---

    [Fact]
    public void A_process_spinning_in_the_background_is_reported()
    {
        var result = Watch(15, _ => [Background(5, "Stuck.exe", cores: 1)]);

        var finding = result.Find("background-cpu-hog");
        Assert.Contains("Stuck", finding?.Title);
        Assert.Contains("100% of a CPU core", finding?.Evidence);
    }

    [Fact]
    public void Voice_chat_working_hard_beside_a_game_is_not_called_a_stuck_process()
    {
        // Two cores' worth across its processes for the whole session: busy, and doing what it was asked.
        var result = Watch(15, _ => [Game(), Background(5, "Discord.exe", cores: 1.6), Background(6, "Discord.exe", cores: 0.5)]);

        Assert.Null(result.Find("background-cpu-hog"));
    }

    [Fact]
    public void Many_small_processes_sharing_a_name_do_not_add_up_to_a_hog()
    {
        // Thirty service hosts at 5% of a core each total a core and a half, with none of them stuck.
        var result = Watch(15, _ => [.. Enumerable.Range(0, 30).Select(i => Background(300 + i, "svchost.exe", cores: 0.05))]);

        Assert.Null(result.Find("background-cpu-hog"));
    }

    [Fact]
    public void The_app_in_front_is_never_a_background_hog()
    {
        var probe = new FakeProbe { ForegroundPid = 5 };
        var result = Watch(15, _ => [Background(5, "Renderer.exe", cores: 4)], probe: probe);
        Assert.Null(result.Find("background-cpu-hog"));
    }

    [Fact]
    public void A_scan_that_finishes_is_not_reported()
    {
        // Antivirus or an updater: several busy minutes, then idle again.
        var result = Watch(15, m => [Background(5, "Scanner.exe", cores: m is >= 6 and < 12 ? 1 : 0)]);
        Assert.Null(result.Find("background-cpu-hog"));
    }

    // --- background GPU with no game running ---

    [Fact]
    public void Sustained_background_gpu_load_with_no_game_running_is_reported()
    {
        var result = Watch(15, _ => [Background(5, "Unknown.exe", gpu: 60)]);
        Assert.Contains("60% of a GPU engine", result.Find("background-gpu-hog")?.Evidence);
    }

    [Fact]
    public void While_a_game_runs_background_gpu_is_left_to_its_own_finding()
    {
        var result = Watch(15, _ => [Game(), Background(5, "wallpaper64.exe", gpu: 60)]);

        Assert.Null(result.Find("background-gpu-hog"));
        Assert.NotNull(result.Find("background-gpu"));
    }

    // --- memory growth (window: 30 minutes, at least 512 MB) ---

    [Fact]
    public void Memory_that_only_ever_grows_is_reported()
    {
        var result = Watch(40, m => [Background(5, "Leaky.exe", privateGb: 1 + m * 0.03)]);

        var finding = result.Find("memory-growth");
        Assert.Contains("Leaky", finding?.Title);
        Assert.Contains("over 30 minutes", finding?.Evidence);
    }

    [Theory]
    [InlineData("level")]    // a steady load
    [InlineData("plateau")]  // grows while starting up, then holds
    [InlineData("sawtooth")] // a garbage-collected runtime: climbs, then gives it back
    [InlineData("step")]     // one jump (a file opened, a level loaded), flat before and after
    public void Innocent_memory_shapes_are_not_reported(string shape)
    {
        double PrivateGb(int minute) => shape switch
        {
            "level" => 2.0,
            "plateau" => Math.Min(2.0, 1.0 + minute * 0.1),
            "sawtooth" => 1.0 + minute % 10 * 0.08,
            _ => minute < 25 ? 1.0 : 2.0,
        };
        var result = Watch(40, m => [Background(5, "App.exe", privateGb: PrivateGb(m))]);
        Assert.Null(result.Find("memory-growth"));
    }

    [Fact]
    public void A_game_growing_while_it_runs_is_not_called_a_leak()
    {
        var result = Watch(40, m =>
        {
            var game = Game();
            game.CreateTime = 1;
            game.PrivateBytes = (long)((4 + m * 0.05) * (1L << 30));
            return [game];
        });
        Assert.Null(result.Find("memory-growth"));
    }

    // --- handles ---

    [Fact]
    public void A_very_large_handle_count_is_reported_without_waiting_for_history()
    {
        var result = Watch(2, _ => [Background(5, "VendorService.exe", handles: 90_633)]);

        var finding = result.Find("handle-hog");
        Assert.Contains("90,633 handles", finding?.Evidence);
        Assert.DoesNotContain("more than", finding?.Evidence);
    }

    [Fact]
    public void Handles_that_keep_climbing_are_reported_with_the_growth()
    {
        var result = Watch(40, m => [Background(5, "Leaky.exe", handles: 2_000 + m * 300)]);
        Assert.Contains("more than 30 minutes ago", result.Find("handle-hog")?.Evidence);
    }

    [Fact]
    public void An_ordinary_handle_count_is_not_reported()
    {
        var result = Watch(40, m => [Background(5, "Browser.exe", handles: 4_000 + m % 5 * 40)]);
        Assert.Null(result.Find("handle-hog"));
    }

    [Fact]
    public void A_reused_pid_does_not_inherit_the_previous_process_history()
    {
        // Same pid, different start time halfway through: two different processes, neither watched for a full window.
        var result = Watch(40, m =>
        {
            var p = Background(5, "Short.exe", privateGb: 1 + m * 0.03);
            p.CreateTime = m < 20 ? 111 : 222;
            return [p];
        });
        Assert.Null(result.Find("memory-growth"));
    }
}
