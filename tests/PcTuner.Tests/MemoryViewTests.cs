using PcTuner.App;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Samplers;

namespace PcTuner.Tests;

/// <summary>What the memory view adds up, remembers and says.</summary>
public class MemoryViewTests
{
    private const long Mb = 1L << 20;

    private static ProcessInfo P(int pid, string name, long mb, double cpu = 0, double write = 0, int handles = 100) => new()
    {
        Pid = pid, Name = name, PrivateBytes = mb * Mb, WorkingSetBytes = mb * Mb / 2, CpuPercent = cpu,
        WriteBytesPerSec = write, Handles = handles, CreateTime = pid,
    };

    private static List<ProgramUse> Minutes(ProgramTracker tracker, int minutes, Func<int, List<ProcessInfo>> at)
    {
        List<ProgramUse> last = [];
        for (int second = 0; second < minutes * 60; second++) last = tracker.Observe(at(second / 60), second == 0 ? 0 : 1);
        return last;
    }

    [Fact]
    public void Processes_of_one_program_are_added_up_and_the_largest_listed()
    {
        var use = new ProgramTracker().Observe(
            [.. Enumerable.Range(1, 20).Select(i => P(i, i % 2 == 0 ? "Chrome.exe" : "chrome.exe", 10 * i)), P(99, "game.exe", 50)], 1);

        Assert.Equal(["chrome.exe", "game.exe"], use.Select(u => u.Name.ToLowerInvariant()));
        Assert.Equal(20, use[0].Processes);
        Assert.Equal(2100 * Mb, use[0].PrivateBytes);
        Assert.Equal(1050 * Mb, use[0].WorkingSetBytes);
        Assert.Equal(ProgramTracker.ProcessesPerProgram, use[0].Largest.Count);
        Assert.Equal(20, use[0].Largest[0].Pid);
        Assert.True(use[0].Largest.Zip(use[0].Largest.Skip(1)).All(x => x.First.PrivateBytes >= x.Second.PrivateBytes));
    }

    [Fact]
    public void Only_the_largest_programs_are_published()
    {
        var use = new ProgramTracker().Observe([.. Enumerable.Range(1, 60).Select(i => P(i, $"app{i}.exe", i))], 1);
        Assert.Equal(ProgramTracker.Published, use.Count);
        Assert.Equal("app60.exe", use[0].Name);
    }

    [Fact]
    public void Change_is_measured_over_ten_minutes_and_only_once_there_is_history()
    {
        var tracker = new ProgramTracker();
        var first = tracker.Observe([P(1, "a.exe", 100)], 0);
        Assert.Equal(0, first[0].ChangeMinutes);

        var after3 = Minutes(new ProgramTracker(), 3, m => [P(1, "a.exe", 100 + 100 * m)]);
        Assert.Equal(2, after3[0].ChangeMinutes); // two full minutes have passed
        Assert.Equal(200 * Mb, after3[0].ChangeBytes);

        var after30 = Minutes(new ProgramTracker(), 30, m => [P(1, "a.exe", 100 + 100 * m)]);
        Assert.Equal(ProgramTracker.ChangeWindowMinutes, after30[0].ChangeMinutes);
        Assert.Equal(1000 * Mb, after30[0].ChangeBytes);
    }

    [Fact]
    public void A_sleep_does_not_stretch_the_minutes()
    {
        // The collector restarts its clock after a long gap, so the tracker is told 0 elapsed for that sample.
        var tracker = new ProgramTracker();
        Minutes(tracker, 4, _ => [P(1, "a.exe", 100)]);
        var use = tracker.Observe([P(1, "a.exe", 900)], 0);
        Assert.Equal(800 * Mb, use[0].ChangeBytes);
        Assert.True(use[0].ChangeMinutes < 5);
    }

    [Fact]
    public void A_program_that_comes_back_starts_fresh_once_it_has_been_gone_long_enough()
    {
        var tracker = new ProgramTracker();
        Minutes(tracker, 2, _ => [P(1, "a.exe", 100)]);
        Minutes(tracker, 13, _ => [P(2, "b.exe", 1)]);
        var use = tracker.Observe([P(3, "a.exe", 500)], 1);
        Assert.Equal(0, use[0].ChangeMinutes);
    }

    [Fact]
    public void Cpu_is_smoothed_but_starts_from_the_first_reading()
    {
        var tracker = new ProgramTracker();
        Assert.Equal(20, tracker.Observe([P(1, "a.exe", 10, cpu: 20)], 1)[0].CpuPercent, 3);
        double next = tracker.Observe([P(1, "a.exe", 10, cpu: 0)], 1)[0].CpuPercent;
        Assert.InRange(next, 10, 19.9);
        double later = 0;
        for (int i = 0; i < 60; i++) later = tracker.Observe([P(1, "a.exe", 10, cpu: 0)], 1)[0].CpuPercent;
        Assert.True(later < 0.01);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, "idle")]
    [InlineData(12.34, 0, 0, 0, 0, "CPU 12.3%")]
    [InlineData(0.4, 0.4, 50_000, 0, 0, "idle")]
    [InlineData(2, 0, 300_000, 0, 0, "CPU 2%, writing 293 KB/s")]
    [InlineData(0, 8, 0, 0, 0, "GPU 8%")]
    [InlineData(0, 0, 0, 100, 10, "growing")]
    [InlineData(0, 0, 0, -100, 10, "releasing")]
    [InlineData(0, 0, 0, 100, 2, "idle")]
    public void The_doing_column_says_what_is_worth_saying(
        double cpu, double gpu, double write, long changeMb, double minutes, string expected) =>
        Assert.Equal(expected, ProgramActivity.Describe(new ProgramUse
        {
            CpuPercent = cpu, GpuPercent = gpu, WriteBytesPerSec = write, ChangeBytes = changeMb * Mb, ChangeMinutes = minutes,
        }));

    [Fact]
    public void Large_reads_read_as_reading()
    {
        Assert.Equal("reading 5.0 MB/s", ProgramActivity.Describe(new ProgramUse { ReadBytesPerSec = 5 * Mb, WriteBytesPerSec = 10 }));
    }

    [Theory]
    [InlineData(5000, "+2.00 GB")]
    [InlineData(1, "steady")]
    [InlineData(-200, "−200 MB")]
    public void Changes_are_written_with_their_direction(int mb, string expected)
    {
        long bytes = mb == 5000 ? 2048 * Mb : mb * Mb;
        Assert.Equal(expected, MemoryText.Change(new ProgramUse { ChangeMinutes = 10, ChangeBytes = bytes }));
    }

    [Fact]
    public void Without_history_the_change_is_not_made_up() => Assert.Equal("…", MemoryText.Change(new ProgramUse()));

    [Theory]
    [InlineData("\"C:\\Program Files\\Google\\Chrome\\chrome.exe\" --type=renderer --lang=en", "page or tab")]
    [InlineData("chrome.exe --type=renderer --extension-process", "extension")]
    [InlineData("chrome.exe --type=gpu-process --x=1", "graphics")]
    [InlineData("chrome.exe --type=utility --utility-sub-type=network.mojom.NetworkService --lang=en", "network service")]
    [InlineData("chrome.exe --type=crashpad-handler", "crash reporter")]
    [InlineData("C:\\WINDOWS\\system32\\svchost.exe -k netsvcs -p -s Themes", "service Themes")]
    [InlineData("\"C:\\Program Files\\nodejs\\node.exe\" \"C:\\work\\server.js\" --port 3000", "runs server.js")]
    [InlineData("python.exe -m http.server 8761", "runs http")]
    [InlineData("node -e \"console.log(1)\"", "runs an inline script")]
    [InlineData("C:\\Users\\me\\AppData\\claude-code\\2.1\\claude.exe --resume x", "Claude Code session")]
    [InlineData("C:\\WINDOWS\\explorer.exe", null)]
    [InlineData("", null)]
    public void A_process_role_is_read_from_its_command_line(string commandLine, string? expected) =>
        Assert.Equal(expected, ProcessRole.Describe(commandLine));

    [Fact]
    public void Main_process_is_claimed_only_when_there_is_exactly_one()
    {
        var roles = new Dictionary<int, string?> { [1] = null, [2] = "page or tab", [3] = "graphics" };
        Assert.Equal("main process", ProcessRole.MainProcess(1, [1, 2, 3], roles));
        Assert.Null(ProcessRole.MainProcess(2, [1, 2, 3], roles));

        // Several without a role are separate programs or sessions: calling them all "main" would be wrong.
        var sessions = new Dictionary<int, string?> { [1] = null, [2] = null, [3] = "page or tab" };
        Assert.Null(ProcessRole.MainProcess(1, [1, 2, 3], sessions));
        Assert.Null(ProcessRole.MainProcess(2, [1, 2, 3], sessions));

        Assert.Null(ProcessRole.MainProcess(1, [1], new Dictionary<int, string?> { [1] = null }));
    }

    [Theory]
    [InlineData("node server.js --token=hunter2")]
    [InlineData("chrome.exe --type=renderer --api-key=hunter2")]
    [InlineData("python -c \"password='hunter2'\"")]
    [InlineData("svchost.exe -k netsvcs --secret hunter2")]
    public void A_secret_in_a_command_line_is_never_shown(string commandLine) =>
        Assert.DoesNotContain("hunter2", ProcessRole.Describe(commandLine) ?? "");

    [Fact]
    public void A_role_can_be_read_for_a_real_process()
    {
        using var node = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        })!;
        try
        {
            Assert.Null(ProcessRole.Read(node.Id)); // ping has no role to tell, and reading it must not fail
            Assert.Null(ProcessRole.Read(-1));
        }
        finally
        {
            node.Kill();
        }
    }

    [Theory]
    [InlineData(new[] { "c:\\pagefile.sys 0 0" }, true)]
    [InlineData(new[] { "?:\\pagefile.sys" }, true)]
    [InlineData(new[] { "c:\\pagefile.sys 4096 8192" }, false)]
    [InlineData(new[] { "c:\\pagefile.sys 4096 8192", "d:\\pagefile.sys 0 0" }, true)]
    [InlineData(new string[0], false)]
    [InlineData(null, null)]
    public void A_page_file_setting_says_whether_windows_sizes_it(string[]? entries, bool? expected) =>
        Assert.Equal(expected, MemorySampler.IsManaged(entries));

    [Theory]
    [InlineData(true, Severity.Warning, "Windows sizes the page file")]
    [InlineData(false, Severity.Critical, "enlarge the page file")]
    [InlineData(null, Severity.Critical, "enlarge the page file")]
    public void The_commit_finding_knows_whether_the_limit_can_rise(bool? managed, Severity expected, string advice)
    {
        var result = Scenario.Run(() =>
        {
            var s = Scenario.Snap(commitPercent: 98);
            s.Memory.PageFileManaged = managed;
            return s;
        });
        var finding = result.Find("commit-nearly-full");
        Assert.Equal(expected, finding?.Severity);
        Assert.Contains(advice, finding?.Advice);
    }

    [Fact]
    public void Programs_close_in_size_do_not_trade_places_and_a_clear_winner_does()
    {
        var ranker = new MemoryRanker();
        ProgramUse U(string n, long mb) => new() { Name = n, PrivateBytes = mb * Mb };
        Assert.Equal(["a", "b"], ranker.Rank([U("a", 1000), U("b", 990)]).Select(u => u.Name));
        Assert.Equal(["a", "b"], ranker.Rank([U("a", 1000), U("b", 1030)]).Select(u => u.Name));
        Assert.Equal(["b", "a"], ranker.Rank([U("a", 1000), U("b", 1200)]).Select(u => u.Name));
        Assert.Equal(["c", "b", "a"], ranker.Rank([U("a", 1000), U("b", 1200), U("c", 2000)]).Select(u => u.Name));
        Assert.Equal(["c", "a"], ranker.Rank([U("a", 1000), U("c", 2000)]).Select(u => u.Name));
    }

    [Fact]
    public void A_colour_stays_with_its_program()
    {
        var slots = new ColorSlots(3);
        var first = slots.Assign(["a", "b", "c"]);
        var second = slots.Assign(["c", "a", "b"]); // a new order, the same programs
        Assert.Equal(first["a"], second["a"]);
        Assert.Equal(first["c"], second["c"]);

        var third = slots.Assign(["a", "b", "d"]); // c left, d came
        Assert.Equal(first["a"], third["a"]);
        Assert.Equal(first["b"], third["b"]);
        Assert.Equal(first["c"], third["d"]);
    }

    [Fact]
    public void Breakdown_never_goes_negative()
    {
        // Private memory is sampled a moment apart from the commit total, so it can read slightly larger.
        Assert.Equal(0, new MemoryInfo { CommitBytes = 10, PrivateBytes = 12, KernelBytes = 1 }.SharedBytes);
    }
}
