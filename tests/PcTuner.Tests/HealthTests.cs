using System.Diagnostics;
using System.IO;
using PcTuner.App;
using PcTuner.Core;
using PcTuner.Core.Health;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

/// <summary>Noticing what is not working properly: the logs, the notebook, restart loops, slow leaks and why a program cannot start.</summary>
public class HealthTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-5));
    private static readonly DateTimeOffset Midnight = Noon.Date;

    private static LoggedEvent Event(string provider, int id, int level, params string[] data) =>
        new("System", provider, id, level, Noon, data);

    // --- reading events ---

    private const string PopupXml = """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Application Popup' Guid='{47bfa2b7-bd54-4fac-b70b-29021084ca8f}'/>
        <EventID>26</EventID><Level>4</Level><TimeCreated SystemTime='2026-12-01T02:21:46.1234567Z'/></System>
        <EventData><Data Name='Caption'>explorer.exe - System Error</Data><Data Name='Message'>The system detected an overrun &amp; more.</Data></EventData></Event>
        """;

    [Fact]
    public void An_event_is_read_with_its_exact_time_and_values()
    {
        var e = EventLogReader.Parse("System", PopupXml);
        Assert.NotNull(e);
        Assert.Equal(("Application Popup", 26, 4), (e.Provider, e.Id, e.Level));
        Assert.Equal(["explorer.exe - System Error", "The system detected an overrun & more."], e.Data);
        // Losing the fraction would make the last event look new on every reading, and count it again each time.
        Assert.Equal(1234567, e.At.Ticks % TimeSpan.TicksPerSecond);
    }

    [Theory]
    [InlineData("<Event><System><Provider Name='x'/><EventID>7</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-01T02:21:46Z'/></System><EventData><Data></Data><Data>b</Data></EventData></Event>", "|b")]
    [InlineData("<Event><System><Provider Name='x'/><EventID>7</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-01T02:21:46Z'/></System><EventData><Data/><Data>b</Data><Data>c</Data></EventData></Event>", "|b|c")]
    [InlineData("<Event><System><Provider Name='x'/><EventID>7</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-01T02:21:46Z'/></System><UserData><y><Drive>C:</Drive><Code>5</Code></y></UserData></Event>", "C:|5")]
    [InlineData("<Event><System><Provider Name='x'/><EventID>7</EventID><Level>2</Level><TimeCreated SystemTime='2026-12-01T02:21:46Z'/></System></Event>", "")]
    public void Values_keep_their_places(string xml, string expected) =>
        Assert.Equal(expected, string.Join("|", EventLogReader.Parse("System", xml)!.Data));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("<Event>")]
    [InlineData("<Event><System><EventID>abc</EventID></System></Event>")]
    [InlineData("not xml at all")]
    public void An_unreadable_event_is_skipped(string? xml) => Assert.Null(EventLogReader.Parse("System", xml));

    [Fact]
    public void The_real_logs_can_be_read_and_nothing_old_comes_back()
    {
        foreach (string log in EventLogReader.Logs)
        {
            var after = DateTimeOffset.Now.AddDays(-14);
            var events = EventLogReader.Read(log, after);
            Assert.All(events, e => Assert.True(e.At > after));
            if (events.Count > 0) Assert.DoesNotContain(EventLogReader.Read(log, events.Max(e => e.At)), e => e.At <= events.Max(x => x.At));
        }
    }

    // --- what events mean ---

    [Fact]
    public void An_error_box_names_the_program_and_the_message()
    {
        var s = EventRules.Classify(EventLogReader.Parse("System", PopupXml)!);
        Assert.Equal("explorer.exe showed an error and stopped", s?.Title);
        Assert.Equal(Severity.Warning, s?.Severity);
        Assert.Contains("overrun", s?.Detail);
        Assert.Null(EventRules.Classify(Event("Application Popup", 26, 4, "", "")));
    }

    [Theory]
    [InlineData("Application Error", 1000, 2, "game.exe|1.0|x|driver.dll|1|y|c0000005|00", "crash:game.exe", "driver.dll", Severity.Warning)]
    [InlineData("Application Error", 1000, 2, "game.exe|1.0|x|game.exe|1|y|c0000409|00", "crash:game.exe", "the program itself", Severity.Warning)]
    [InlineData("Application Error", 1000, 2, "helper.exe|1|x|ntdll.dll|1|y|c0000139|00", "crash:helper.exe", "a function it needs was missing", Severity.Warning)]
    [InlineData("Microsoft-Windows-Winlogon", 1002, 4, "explorer.exe", "shell-restart", "restarted", Severity.Warning)]
    [InlineData("Microsoft-Windows-WHEA-Logger", 18, 2, "", "whea:error", "18", Severity.Critical)]
    [InlineData("Microsoft-Windows-WHEA-Logger", 17, 3, "", "whea:corrected", "17", Severity.Warning)]
    [InlineData("disk", 7, 2, @"\Device\Harddisk1\DR1", @"disk:disk:\Device\Harddisk1\DR1", "Harddisk1", Severity.Critical)]
    [InlineData("Microsoft-Windows-Kernel-Power", 41, 1, "0|0", "dirty-shutdown", "no crash code", Severity.Warning)]
    [InlineData("Microsoft-Windows-Kernel-Power", 41, 1, "159|0", "dirty-shutdown", "0x9f", Severity.Warning)]
    [InlineData("Tcpip", 4266, 3, "", "ports:udp", "temporary port", Severity.Info)]
    [InlineData("nvlddmkm", 153, 2, "x", "gpu-driver:nvlddmkm", "153", Severity.Warning)]
    public void Known_faults_are_put_into_words(string provider, int id, int level, string data, string key, string says, Severity severity)
    {
        var s = EventRules.Classify(Event(provider, id, level, data.Split('|')));
        Assert.Equal(key, s?.Id);
        Assert.Contains(says, s?.Detail);
        Assert.Equal(severity, s?.Severity);
        Assert.NotEmpty(s!.Advice);
    }

    [Theory]
    [InlineData("Microsoft-Windows-DistributedCOM", 10016, 3)]
    [InlineData("Microsoft-Windows-CertificateServicesClient-AutoEnrollment", 64, 3)]
    [InlineData("EventLog", 6008, 2)]
    [InlineData("SomethingNobodyKnows", 12, 3)] // an unknown warning
    [InlineData("SomethingNobodyKnows", 12, 4)]
    public void Harmless_and_vague_events_are_left_out(string provider, int id, int level) =>
        Assert.Null(EventRules.Classify(Event(provider, id, level, "x")));

    [Fact]
    public void An_error_nobody_wrote_a_rule_for_is_still_noted()
    {
        var s = EventRules.Classify(Event("OddDriver", 77, 2, "", "it  broke\r\n badly"));
        Assert.Equal("OddDriver logged an error (event 77)", s?.Title);
        Assert.Equal("it broke badly", s?.Detail);
        Assert.Equal(Severity.Info, s?.Severity);
    }

    [Fact]
    public void A_service_that_timed_out_and_failed_is_one_fault_in_words()
    {
        var timeout = EventRules.Classify(Event("Service Control Manager", 7009, 2, "45000", "Steam Client Service"));
        var failed = EventRules.Classify(Event("Service Control Manager", 7000, 2, "Steam Client Service", "%%1053"));
        Assert.Equal(timeout?.Id, failed?.Id);
        Assert.DoesNotContain("%%", failed?.Detail);
        Assert.Contains("did not respond", failed?.Detail);
    }

    [Fact]
    public void A_store_app_update_that_had_to_wait_is_not_a_fault()
    {
        Assert.Null(EventRules.Classify(Event("Microsoft-Windows-WindowsUpdateClient", 20, 2, "0x80073d02", "9PC1H9VN18CM-App")));
        Assert.NotNull(EventRules.Classify(Event("Microsoft-Windows-WindowsUpdateClient", 20, 2, "0x800f0922", "Update (KB5000000)")));
    }

    // --- the notebook ---

    private static Sighting Saw(string id, DateTimeOffset at, Severity severity = Severity.Warning, string detail = "d", int count = 1, bool note = false) =>
        new(id, severity, $"Title of {id}", detail, "advice", "test", at, count, note);

    [Fact]
    public void The_same_fault_is_one_entry_with_a_count_and_its_first_and_last_time()
    {
        var journal = new HealthJournal();
        journal.Add(Saw("a", Noon));
        journal.Add(Saw("a", Noon.AddHours(1), detail: "newer"));
        journal.Add(Saw("a", Noon.AddHours(-1), detail: "older, read later from another log"));

        var issue = Assert.Single(journal.Problems(Noon));
        Assert.Equal(3, issue.Count);
        Assert.Equal((Noon.AddHours(-1), Noon.AddHours(1)), (issue.FirstSeen, issue.LastSeen));
        Assert.Equal("newer", issue.Detail);
        Assert.Equal(Noon.AddHours(1), issue.Recent[0]);
    }

    [Fact]
    public void What_was_noted_just_before_is_kept_with_a_fault()
    {
        // The Explorer error of 30 Nov 2026 came under three minutes after the displays were rearranged.
        var journal = new HealthJournal();
        journal.Add(new Sighting("displays", Severity.Info, "The displays were rearranged", "x", "", "displays", Noon.AddMinutes(-3), IsNote: true));
        journal.Add(Saw("old", Noon.AddMinutes(-30)));
        journal.Add(Saw("popup", Noon));

        var popup = journal.Problems(Noon).Single(i => i.Id == "popup");
        Assert.Equal("3 min earlier: the displays were rearranged", popup.Near);
        Assert.DoesNotContain(journal.Problems(Noon), i => i.Id == "displays"); // a change is not a problem
    }

    [Fact]
    public void Recent_and_serious_come_first()
    {
        var journal = new HealthJournal();
        journal.Add(Saw("old critical", Noon.AddDays(-5), Severity.Critical));
        journal.Add(Saw("note", Noon.AddMinutes(-1), Severity.Info));
        journal.Add(Saw("warning", Noon.AddHours(-3)));
        Assert.Equal(["warning", "note", "old critical"], journal.Problems(Noon).Select(i => i.Id));
    }

    [Fact]
    public void The_notebook_survives_a_restart_and_a_damaged_file()
    {
        string path = Path.Combine(Path.GetTempPath(), $"pctuner-test-{Guid.NewGuid():N}.json");
        try
        {
            var first = new HealthJournal(path);
            first.Add(Saw("a", Noon));
            var mark = Noon.AddTicks(1234567);
            first.MarkRead("System", mark);
            first.Save(Noon);

            var second = new HealthJournal(path);
            Assert.Equal("a", Assert.Single(second.Problems(Noon)).Id);
            Assert.Equal(mark, second.ReadUntil("System")); // to the tick, or the last event would be counted again
            Assert.Null(second.ReadUntil("Application"));

            File.WriteAllText(path, "{ not json");
            Assert.Empty(new HealthJournal(path).Problems(Noon));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Old_entries_are_forgotten()
    {
        var journal = new HealthJournal();
        journal.Add(Saw("a", Noon.AddDays(-46)));
        journal.Add(Saw("b", Noon));
        journal.Save(Noon);
        Assert.Equal("b", Assert.Single(journal.Problems(Noon)).Id);
    }

    [Theory]
    [InlineData("someone.name+x@example.co.uk/session", "(account)/session")]
    [InlineData("nothing to hide", "nothing to hide")]
    public void Account_names_are_not_kept(string text, string expected)
    {
        var journal = new HealthJournal();
        journal.Add(Saw("a", Noon, detail: text));
        Assert.Equal(expected, journal.Problems(Noon)[0].Detail);
    }

    // --- restart loops ---

    private static SeenStart Start(string name, string parent, double lived = 0.1) => new(1, name, parent, null, lived);

    [Fact]
    public void A_helper_that_keeps_dying_is_reported_with_its_rate()
    {
        // Seen on the development PC: LuminalShine's display helper, started every 5 s and dead within 0.11 s.
        var watch = new LoopWatch();
        List<LoopFinding> found = [];
        for (int i = 0; i < 5; i++)
            found = watch.Add([Start("display_helper.exe", "host.exe"), Start("display_helper.exe", "host.exe"), Start("conhost.exe", "display_helper.exe")], 12);

        var loop = Assert.Single(found);
        Assert.Equal(("display_helper.exe", "host.exe"), (loop.Name, loop.Parent));
        Assert.Equal(10, loop.PerMinute, 1);
    }

    [Fact]
    public void One_busy_moment_is_not_a_loop()
    {
        var watch = new LoopWatch();
        Assert.Empty(watch.Add([.. Enumerable.Repeat(Start("helper.exe", "host.exe"), 40)], 12));
        Assert.Empty(watch.Add([], 12));
        Assert.Empty(watch.Add([Start("helper.exe", "host.exe")], 12));
    }

    [Theory]
    [InlineData("grep.exe", "bash.exe", 0.05)]       // a script
    [InlineData("sleep.exe", "", 2)]                  // a script's leftover, its parent gone
    [InlineData("conhost.exe", "host.exe", 0.05)]     // a console window
    [InlineData("msedge.exe", "msedge.exe", 0.2)]     // a browser's own processes
    [InlineData("worker.exe", "host.exe", 30)]        // it runs for a while: not failing at once
    public void Ordinary_traffic_is_not_a_loop(string name, string parent, double lived)
    {
        var watch = new LoopWatch();
        List<LoopFinding> found = [];
        for (int i = 0; i < 5; i++) found = watch.Add([.. Enumerable.Repeat(Start(name, parent, lived), 10)], 12);
        Assert.Empty(found);
    }

    [Fact]
    public void A_program_many_others_start_is_not_a_loop()
    {
        var watch = new LoopWatch();
        List<LoopFinding> found = [];
        for (int i = 0; i < 5; i++) found = watch.Add([Start("tool.exe", "a.exe"), Start("tool.exe", "b.exe")], 12);
        Assert.Empty(found);
    }

    [Fact]
    public async Task A_burst_sees_processes_that_live_for_a_fraction_of_a_second()
    {
        // A thread of its own, and sleeps that hold this one: with the whole suite running on a small build server,
        // the shared threads are all busy and the watch would start after the processes had come and gone.
        var burst = Task.Factory.StartNew(() => LoopWatch.Burst(CancellationToken.None, seconds: 4),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Thread.Sleep(1000);
        for (int i = 0; i < 4; i++)
        {
            using var p = System.Diagnostics.Process.Start(new ProcessStartInfo("ping.exe", "-n 2 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            Thread.Sleep(250);
            p.Kill();
        }
        var seen = await burst;
        var pings = seen.Where(s => s.Name.Equals("ping.exe", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.True(pings.Count >= 3, $"saw {pings.Count} of 4");
        Assert.All(pings, p => Assert.InRange(p.LivedSeconds, 0, 3));
        Assert.Contains(pings, p => p.Path?.EndsWith("ping.exe", StringComparison.OrdinalIgnoreCase) == true);
    }

    // --- slow leaks ---

    private static List<Sighting> Hours(double hours, Func<double, ProcessInfo> at, int foreground = 0)
    {
        var leak = new SlowLeak();
        var all = new List<Sighting>();
        for (double minute = 0; minute <= hours * 60; minute++)
            all.AddRange(leak.Observe([at(minute)], 60, foreground, 0, Noon.AddMinutes(minute)));
        return all;
    }

    private static ProcessInfo Leaky(double handles, double mb) => new()
    {
        Pid = 5, Name = "sensor.exe", CreateTime = 1, Handles = (int)handles, PrivateBytes = (long)(mb * (1 << 20)),
    };

    [Fact]
    public void The_corsair_handle_leak_is_caught_within_hours()
    {
        // Measured on 30 Nov 2026: 640 handles, then about 53 more every minute.
        var found = Hours(4, m => Leaky(640 + 53 * m, 150));
        Assert.Contains(found, s => s.Id == "leak-handles:sensor.exe");
        Assert.Contains("53 a minute", found[0].Detail);
        Assert.Empty(Hours(2.5, m => Leaky(640 + 53 * m, 150))); // not before there are three hours to judge by
    }

    [Theory]
    [InlineData(46)]
    [InlineData(257)]
    public void The_corsair_memory_leak_is_caught_however_big_it_already_is(double start)
    {
        // Measured on the same service: about 0.35 MB a minute, with the handles flat.
        var found = Hours(4, m => Leaky(640, start + 0.35 * m));
        Assert.Contains(found, s => s.Id == "leak-memory:sensor.exe" && s.Detail.Contains("0.35 MB a minute"));
    }

    [Fact]
    public void Programs_that_level_off_or_give_back_are_not_leaks()
    {
        Assert.Empty(Hours(6, m => Leaky(640 + (m % 120) * 60, 200 + m % 120)));       // a sawtooth
        Assert.Empty(Hours(6, m => Leaky(m < 60 ? 600 + 100 * m : 6600, m < 60 ? 100 + 4 * m : 340))); // a start-up that settles
        Assert.Empty(Hours(6, _ => Leaky(30_000, 4_000)));                             // large but steady
        Assert.Empty(Hours(6, m => Leaky(640 + 53 * m, 150), foreground: 5));          // what the user is working in
    }

    // --- why a program cannot start ---

    [Fact]
    public void A_stale_library_earlier_in_the_path_is_named_with_the_fix()
    {
        // The real case: an old copy of a shared library sits in a folder listed before the right one.
        string stale = Directory.CreateTempSubdirectory("pctuner-stale").FullName;
        string program = Directory.CreateTempSubdirectory("pctuner-app").FullName;
        try
        {
            string system = Environment.SystemDirectory;
            string exe = Path.Combine(program, "ping.exe");
            File.Copy(Path.Combine(system, "ping.exe"), exe);
            // Some other library, under the name of one that ping needs: it has none of the right functions.
            File.Copy(Path.Combine(system, "version.dll"), Path.Combine(stale, "WS2_32.dll"));

            var wrong = new ImportCheck([stale, system], systemFolders: []).Explain(exe);
            Assert.Contains(wrong, w => w.Contains("ping.exe needs") && w.Contains("WS2_32.dll", StringComparison.OrdinalIgnoreCase)
                                        && w.Contains(stale) && w.Contains($"Moving {system} above it would fix this"));

            var right = new ImportCheck([system, stale], systemFolders: []).Explain(exe);
            Assert.DoesNotContain(right, w => w.StartsWith("ping.exe", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(stale, true);
            Directory.Delete(program, true);
        }
    }

    [Fact]
    public void A_library_that_is_not_there_is_named()
    {
        string empty = Directory.CreateTempSubdirectory("pctuner-none").FullName;
        try
        {
            string exe = Path.Combine(empty, "ping.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
            Assert.Contains(new ImportCheck([], systemFolders: []).Explain(exe), w => w.Contains("is not on this PC where Windows looks for it"));
        }
        finally
        {
            Directory.Delete(empty, true);
        }
    }

    [Theory]
    [InlineData("ping.exe")]
    [InlineData("notepad.exe")]
    [InlineData("cmd.exe")]
    [InlineData("svchost.exe")]
    public void Programs_that_work_are_not_accused(string name) =>
        Assert.Empty(new ImportCheck().Explain(Path.Combine(Environment.SystemDirectory, name)));

    [Fact]
    public void A_file_that_is_not_a_program_is_not_explained()
    {
        string file = Path.GetTempFileName();
        File.WriteAllText(file, "MZ but nothing else");
        try { Assert.Empty(new ImportCheck().Explain(file)); }
        finally { File.Delete(file); }
        Assert.Empty(new ImportCheck().Explain(@"C:\does\not\exist.exe"));
    }

    // --- services, devices, displays ---

    [Fact]
    public void Only_services_that_should_be_running_and_failed_are_reported()
    {
        var found = SystemChecks.Judge(
        [
            new ServiceState("ok", "Ok", true, true, 0, 0),
            new ServiceState("failed", "Failed one", true, false, 1067, 0),
            new ServiceState("own", "Own error", true, false, 1066, 5),
            new ServiceState("manual", "Manual", false, false, 1067, 0),
            new ServiceState("clean", "Stopped cleanly", true, false, 0, 0),
            new ServiceState("never", "Never started", true, false, 1077, 0),
        ], Noon).ToList();
        Assert.Equal(["service-stopped:failed", "service-stopped:own"], found.Select(s => s.Id));
        Assert.Contains("5 of its own", found[1].Detail);
    }

    [Fact]
    public void A_device_problem_is_put_into_words()
    {
        var s = Assert.Single(SystemChecks.Judge([new DeviceState("x", "USB thing", 43)], Noon));
        Assert.Equal("\"USB thing\" is not working", s.Title);
        Assert.Contains("reported a fault", s.Detail);
    }

    [Fact]
    public void The_real_pc_can_be_asked()
    {
        var services = SystemChecks.Services();
        Assert.True(services.Count > 50);
        Assert.Contains(services, s => s is { Name: "EventLog", Running: true, ExitCode: 0 });
        Assert.NotNull(SystemChecks.ProblemDevices());
        Assert.NotEmpty(SystemChecks.DisplayLayout());
    }

    // --- the finding and the words on screen ---

    [Fact]
    public void A_recent_fault_raises_one_finding_that_points_to_the_view()
    {
        var analyzer = new Core.Analysis.Analyzer(new Core.Analysis.RuleSettings(), new FakeProbe())
        {
            Problems = [Issue("a", DateTimeOffset.Now.AddHours(-1)), Issue("b", DateTimeOffset.Now.AddHours(-2)), Issue("old", DateTimeOffset.Now.AddDays(-3))],
        };
        var finding = Run(analyzer, () => Snap(), 6).Find("health");
        Assert.Equal("2 things are not working properly", finding?.Title);
        Assert.Contains("Health view", finding?.Advice);

        Assert.Null(Run(() => Snap()).Find("health"));
    }

    private static HealthIssue Issue(string id, DateTimeOffset last, int count = 1) =>
        new() { Id = id, Title = $"Title {id}", Severity = Severity.Warning, LastSeen = last, FirstSeen = last.AddDays(-2), Count = count, Source = "System log" };

    [Fact]
    public void Times_are_written_the_way_people_say_them()
    {
        var now = new DateTimeOffset(DateTime.Today.AddHours(12));
        Assert.Equal("09:05", HealthText.Moment(now.AddHours(-2).AddMinutes(-55), now));
        Assert.Equal("yesterday 23:30", HealthText.Moment(now.AddHours(-12).AddMinutes(-30), now));
        Assert.EndsWith(" 12:00", HealthText.Moment(now.AddDays(-5), now));
        Assert.Equal("11:00  ·  System log", HealthText.When(Issue("a", now.AddHours(-1)), now));
        Assert.StartsWith("1,440 times  ·  last 11:00  ·  first ", HealthText.When(Issue("a", now.AddHours(-1), 1440), now));
    }
}
