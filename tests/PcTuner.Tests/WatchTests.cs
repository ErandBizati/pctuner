using System.IO;
using PcTuner.Core;
using PcTuner.Core.Store;
using PcTuner.Core.Watch;

namespace PcTuner.Tests;

/// <summary>Timed watches on a program: what is added up, what is not counted, and what survives a restart.</summary>
public class WatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const long Mb = 1L << 20, Gb = 1L << 30;
    private const string Chrome = "chrome.exe";

    private static ProcessInfo P(
        int pid, string name = Chrome, long created = 1, double cpu = 0, double gpu = 0, long priv = Gb, long ws = 0,
        long vram = 0, double read = 0, double write = 0, double faults = 0, int handles = 0) => new()
    {
        Pid = pid, Name = name, CreateTime = created, CpuPercent = cpu, GpuPercent = gpu, PrivateBytes = priv,
        WorkingSetBytes = ws, VramBytes = vram, ReadBytesPerSec = read, WriteBytesPerSec = write,
        HardFaultsPerSec = faults, Handles = handles,
    };

    private static Snapshot Snap(DateTimeOffset at, params ProcessInfo[] processes) => new() { Time = at, Processes = [.. processes] };

    /// <summary>One sample a second for seconds <paramref name="from"/>+1 to <paramref name="to"/> after <see cref="T0"/>.</summary>
    private static void Run(WatchRunner runner, int from, int to, Func<int, ProcessInfo[]> at, Func<int, int>? front = null, Action<int, Snapshot>? shape = null)
    {
        for (int i = from + 1; i <= to; i++)
        {
            var snapshot = Snap(T0.AddSeconds(i), at(i));
            shape?.Invoke(i, snapshot);
            runner.Observe(snapshot, 1, front?.Invoke(i) ?? 0);
        }
    }

    private static WatchRecord Started(WatchRunner runner, double minutes = 1, string program = Chrome, string label = "")
    {
        var record = runner.Start(program, minutes, label, T0, out string? refusal);
        Assert.Null(refusal);
        return record!;
    }

    private static WatchRecord OnlyReport(WatchRunner runner, DateTimeOffset now) => Assert.Single(runner.Report(now).Reports);

    // --- what is added up ---

    [Fact]
    public void Every_field_is_accumulated_over_a_watch()
    {
        var runner = new WatchRunner();
        Started(runner, label: "morning");

        // Half a minute in front and light, then half a minute in the background and heavier.
        Run(runner, 0, 60,
            i => i <= 30
                ? [P(7, cpu: 10, gpu: 20, priv: 1 * Gb, ws: 2 * Gb, vram: 512 * Mb, read: 1 * Mb, write: 2 * Mb, faults: 5, handles: 100)]
                : [P(7, cpu: 30, gpu: 60, priv: 3 * Gb, ws: 1 * Gb, vram: 1 * Gb, read: 1 * Mb, write: 2 * Mb, faults: 5, handles: 300)],
            front: i => i <= 30 ? 7 : 999);

        Assert.False(runner.AnyRunning);
        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(WatchState.Finished, r.State);
        Assert.Equal(Chrome, r.Program);
        Assert.Equal("morning", r.Label);
        Assert.Equal(T0, r.Start);
        Assert.Equal(1, r.Minutes);
        Assert.Equal(60, r.ObservedSeconds);
        Assert.Equal(60, r.RunningSeconds);
        Assert.Equal(20, r.CpuAvgPercent);
        Assert.Equal(30, r.CpuMaxPercent);
        Assert.Equal(Math.Round((0.10 * 30 + 0.30 * 30) * Environment.ProcessorCount, 1), r.CpuSeconds);
        Assert.Equal(40, r.GpuAvgPercent);
        Assert.Equal(60, r.GpuMaxPercent);
        Assert.Equal(1 * Gb, r.PrivateStartBytes);
        Assert.Equal(3 * Gb, r.PrivateEndBytes);
        Assert.Equal(1 * Gb, r.PrivateMinBytes);
        Assert.Equal(3 * Gb, r.PrivateMaxBytes);
        Assert.Equal(2 * Gb, r.WorkingSetMaxBytes);
        Assert.Equal(1 * Gb, r.VramMaxBytes);
        Assert.Equal(60 * Mb, r.BytesRead);
        Assert.Equal(120 * Mb, r.BytesWritten);
        Assert.Equal(300, r.HardFaults);
        Assert.Equal(100, r.HandlesStart);
        Assert.Equal(300, r.HandlesEnd);
        Assert.Equal(1, r.ProcessesMax);
        Assert.Equal(0, r.Starts);
        Assert.Equal(0, r.Exits);
        Assert.Equal(30, r.ForegroundSeconds);
        Assert.NotEqual("", r.Summary);

        // A one-minute watch has one point a second.
        Assert.Equal(1, r.TraceStepSeconds);
        Assert.Equal(60, r.CpuTrace.Length);
        Assert.Equal(60, r.PrivateTrace.Length);
        Assert.Equal(10f, r.CpuTrace[0]);
        Assert.Equal(30f, r.CpuTrace[59]);
        Assert.Equal((float)(1 * Gb), r.PrivateTrace[29]);
        Assert.Equal((float)(3 * Gb), r.PrivateTrace[30]);
    }

    [Fact]
    public void Every_process_of_the_program_is_added_up_from_the_untrimmed_list()
    {
        var runner = new WatchRunner();
        Started(runner);

        Run(runner, 0, 60, _ => [], shape: (_, s) =>
        {
            // What is published was trimmed to the notable processes; the full list has the small ones too.
            s.Processes = [P(1, cpu: 5, priv: 2 * Gb, handles: 10)];
            s.AllProcesses =
            [
                P(1, cpu: 5, priv: 2 * Gb, handles: 10, write: 1 * Mb),
                P(2, name: "CHROME.EXE", cpu: 3, priv: 1 * Gb, handles: 20, write: 1 * Mb),
                P(3, cpu: 2, priv: 512 * Mb, handles: 30, gpu: 70),
                P(4, name: "chrome.exe.bak", cpu: 50, priv: 9 * Gb),
                P(5, name: "notchrome.exe", cpu: 50, priv: 9 * Gb),
            ];
        });

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(3, r.ProcessesMax);
        Assert.Equal(10, r.CpuAvgPercent);
        Assert.Equal(3 * Gb + 512 * Mb, r.PrivateMaxBytes);
        Assert.Equal(60, r.HandlesEnd);
        Assert.Equal(120 * Mb, r.BytesWritten);
        Assert.Equal(70, r.GpuMaxPercent);
    }

    [Fact]
    public void Gpu_use_of_many_processes_is_never_more_than_the_whole_card()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 60, _ => [P(1, gpu: 70), P(2, gpu: 70)]);

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(100, r.GpuMaxPercent);
        Assert.Equal(100, r.GpuAvgPercent);
    }

    [Fact]
    public void Starts_and_exits_are_counted_by_pid_and_create_time()
    {
        var runner = new WatchRunner();
        var watch = Started(runner);

        runner.Observe(Snap(T0.AddSeconds(1), P(1, created: 10), P(2, created: 20)), 1, 0); // already there: not starts
        runner.Observe(Snap(T0.AddSeconds(2), P(1, created: 10), P(2, created: 20), P(3, created: 30)), 1, 0); // one start
        runner.Observe(Snap(T0.AddSeconds(3), P(1, created: 10), P(3, created: 30)), 1, 0); // one exit
        // Pid 1 is now a different process: the old one ended and Windows gave the number away.
        runner.Observe(Snap(T0.AddSeconds(4), P(1, created: 99), P(3, created: 30)), 1, 0);

        var running = Assert.Single(runner.Report(T0.AddSeconds(4)).Running);
        Assert.Equal(2, running.Starts);
        Assert.Equal(2, running.Exits);
        Assert.Equal(3, running.ProcessesMax);

        // The two still alive when the watch ends did not exit.
        Assert.True(runner.Stop(watch.Id, T0.AddSeconds(5)));
        var r = OnlyReport(runner, T0.AddSeconds(5));
        Assert.Equal(2, r.Starts);
        Assert.Equal(2, r.Exits);
    }

    [Fact]
    public void A_program_that_launches_after_the_watch_began_counts_as_started()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 60, i => i <= 10 ? [] : [P(1), P(2)]);

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(2, r.Starts);
        Assert.Equal(0, r.Exits);
        Assert.Equal(60, r.ObservedSeconds);
        Assert.Equal(50, r.RunningSeconds);
    }

    [Fact]
    public void Levels_are_only_read_while_the_program_runs()
    {
        var runner = new WatchRunner();
        Started(runner);
        // Runs, is closed for ten seconds, comes back smaller.
        Run(runner, 0, 60, i => i <= 20 ? [P(1, priv: 4 * Gb, handles: 400)] : i <= 30 ? [] : [P(2, created: 2, priv: 2 * Gb, handles: 200)]);

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(4 * Gb, r.PrivateStartBytes);
        Assert.Equal(2 * Gb, r.PrivateMinBytes); // not zero: being closed is not a reading of no memory
        Assert.Equal(4 * Gb, r.PrivateMaxBytes);
        Assert.Equal(2 * Gb, r.PrivateEndBytes);
        Assert.Equal(400, r.HandlesStart);
        Assert.Equal(200, r.HandlesEnd);
        Assert.Equal(50, r.RunningSeconds);
        Assert.Equal(1, r.Starts);
        Assert.Equal(1, r.Exits);
        // While it was closed the trace shows nothing used, which is what was measured.
        Assert.Equal(0f, r.PrivateTrace[25]);
        Assert.Contains("running for 50 seconds of it", r.Summary);
    }

    [Fact]
    public void Findings_about_the_program_or_shown_while_it_was_the_primary_app_are_kept_with_their_time()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 60, _ => [P(1)], shape: (i, s) =>
        {
            if (i <= 30) s.Findings.Add(new Finding { Id = "writer:chrome", Title = "chrome.exe writes constantly", Severity = Severity.Warning, Subject = "Chrome.exe" });
            // About another program, and gone before this one became the primary app: not this watch's business.
            if (i <= 45) s.Findings.Add(new Finding { Id = "hog:other", Title = "other.exe is busy", Subject = "other.exe" });
            s.Findings.Add(new Finding { Id = "vram", Title = "Graphics memory is full", Severity = i > 50 ? Severity.Critical : Severity.Info });
            if (i > 45) s.Workload = new WorkloadInfo { PrimaryPid = 1, PrimaryName = Chrome };
        });

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(2, r.Findings.Count);
        Assert.Equal("writer:chrome", r.Findings[0].Id); // longest shown first
        Assert.Equal(0.5, r.Findings[0].Minutes);
        Assert.Equal(Severity.Warning, r.Findings[0].Severity);
        Assert.Equal("vram", r.Findings[1].Id);
        Assert.Equal(0.25, r.Findings[1].Minutes);
        Assert.Equal(Severity.Critical, r.Findings[1].Severity); // the worst it reached
        Assert.Equal("Graphics memory is full", r.Findings[1].Title);
    }

    [Fact]
    public void Findings_per_watch_are_capped()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 60, _ => [P(1)], shape: (_, s) =>
        {
            for (int n = 0; n < WatchRunner.MaxFindings * 3; n++) s.Findings.Add(new Finding { Id = "f" + n, Title = "t", Subject = Chrome });
        });

        Assert.Equal(WatchRunner.MaxFindings, OnlyReport(runner, T0.AddSeconds(60)).Findings.Count);
    }

    // --- what is not counted ---

    [Fact]
    public void A_sleep_gap_is_not_observed_time()
    {
        var runner = new WatchRunner();
        Started(runner, minutes: 120);

        Run(runner, 0, 10, _ => [P(1, cpu: 10, write: 1 * Mb), P(2, created: 2)]);
        // The PC slept for an hour. The first sample after it covers the whole hour and has lost a process.
        runner.Observe(Snap(T0.AddSeconds(3610), P(1, cpu: 90, write: 500 * Mb)), 3600, 0);
        Run(runner, 3610, 3620, _ => [P(1, cpu: 10, write: 1 * Mb)]);

        var r = Assert.Single(runner.Report(T0.AddSeconds(3620)).Running);
        Assert.Equal(20, r.ObservedSeconds);
        Assert.Equal(20, r.RunningSeconds);
        Assert.Equal(20 * Mb, r.BytesWritten);
        Assert.Equal(10, r.CpuMaxPercent);
        Assert.Equal(1, r.Exits); // seen to be gone, even though the sample's rates were not used

        // The hour asleep is a hole in the trace, not a flat line.
        Assert.Equal(30, r.TraceStepSeconds);
        Assert.Equal(121, r.CpuTrace.Length);
        Assert.Equal(10f, r.CpuTrace[0]);
        Assert.True(float.IsNaN(r.CpuTrace[1]));
        Assert.True(float.IsNaN(r.PrivateTrace[119]));
        Assert.Equal(10f, r.CpuTrace[120]);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(10.5)]
    public void A_sample_with_no_usable_length_adds_no_time(double elapsed)
    {
        var runner = new WatchRunner();
        Started(runner);
        runner.Observe(Snap(T0.AddSeconds(1), P(1, cpu: 50, write: Gb)), elapsed, 1);

        var r = Assert.Single(runner.Report(T0.AddSeconds(1)).Running);
        Assert.Equal(0, r.ObservedSeconds);
        Assert.Equal(0, r.RunningSeconds);
        Assert.Equal(0, r.BytesWritten);
        Assert.Equal(0, r.CpuMaxPercent);
        Assert.Equal(0, r.ForegroundSeconds);
        Assert.Empty(r.CpuTrace);
        Assert.Equal(Gb, r.PrivateStartBytes); // it was still seen to exist
    }

    [Fact]
    public void A_priming_sample_adds_no_time()
    {
        var runner = new WatchRunner();
        Started(runner);
        var priming = Snap(T0.AddSeconds(1), P(1));
        priming.Priming = true;
        runner.Observe(priming, 1, 0);
        runner.Observe(Snap(T0.AddSeconds(2), P(1)), 1, 0);

        Assert.Equal(1, Assert.Single(runner.Report(T0.AddSeconds(2)).Running).ObservedSeconds);
    }

    [Fact]
    public void A_sample_that_straddles_the_start_or_the_end_counts_for_its_part()
    {
        var runner = new WatchRunner();
        Started(runner);
        for (int i = 0; i <= 60; i++) runner.Observe(Snap(T0.AddSeconds(i + 0.5), P(1, write: 1 * Mb)), 1, 0);

        var r = OnlyReport(runner, T0.AddSeconds(61));
        Assert.Equal(60, r.ObservedSeconds);
        Assert.Equal(60 * Mb, r.BytesWritten);
    }

    [Fact]
    public void A_sample_from_before_the_watch_began_is_ignored()
    {
        var runner = new WatchRunner();
        Started(runner);
        runner.Observe(Snap(T0.AddSeconds(-30), P(1)), 1, 0); // the clock was set back

        var r = Assert.Single(runner.Report(T0).Running);
        Assert.Equal(0, r.ObservedSeconds);
        Assert.Equal(0, r.PrivateStartBytes);
    }

    [Fact]
    public void A_watch_that_begins_impossibly_far_ahead_of_the_clock_does_not_hold_a_place_for_good()
    {
        // A clock set back by more than a day, or a file edited by hand.
        var byReport = new WatchRunner();
        byReport.Start(Chrome, 5, "", T0.AddDays(400), out _);
        Assert.True(byReport.AnyRunning);
        Assert.Empty(byReport.Report(T0).Running);
        Assert.Equal(WatchState.ProgramNeverSeen, Assert.Single(byReport.Report(T0).Reports).State);

        var bySample = new WatchRunner();
        bySample.Start(Chrome, 5, "", T0.AddDays(400), out _);
        bySample.Observe(Snap(T0, P(1)), 1, 0);
        Assert.False(bySample.AnyRunning);
        var r = OnlyReport(bySample, T0);
        Assert.Equal(0, r.ObservedSeconds);
        Assert.Contains("None of the 5 minutes asked for could be observed", r.Summary);

        // A small step back is only waited out.
        var patient = new WatchRunner();
        patient.Start(Chrome, 5, "", T0.AddHours(1), out _);
        patient.Observe(Snap(T0, P(1)), 1, 0);
        Assert.Single(patient.Report(T0).Running);
    }

    [Fact]
    public void A_program_that_never_appears_ends_as_never_seen()
    {
        using var folder = new TempFolder();
        var runner = new WatchRunner(folder.File("watches.json"));
        Started(runner);
        Run(runner, 0, 60, _ => [P(1, name: "other.exe", cpu: 80)]);

        var r = OnlyReport(runner, T0.AddSeconds(60));
        Assert.Equal(WatchState.ProgramNeverSeen, r.State);
        Assert.Equal(60, r.ObservedSeconds);
        Assert.Equal(0, r.RunningSeconds);
        Assert.Equal(0, r.CpuAvgPercent);
        Assert.Equal(0, r.ProcessesMax);
        Assert.Equal("chrome.exe was not running at any point in the 1 minute it was watched, so there is nothing to measure.", r.Summary);

        // A report with nothing in it still saves and reads back (no "not a number" slips into the file).
        var again = OnlyReport(new WatchRunner(folder.File("watches.json")), T0.AddSeconds(61));
        Assert.Equal(WatchState.ProgramNeverSeen, again.State);
        Assert.Equal(r.Summary, again.Summary);
        Assert.Equal(60, again.CpuTrace.Length);
    }

    // --- finishing ---

    [Fact]
    public void A_watch_finishes_by_itself_when_its_time_is_up()
    {
        var runner = new WatchRunner();
        var watch = Started(runner);
        Assert.Equal(WatchState.Running, watch.State);
        Assert.True(runner.AnyRunning);
        Assert.Equal(T0.AddMinutes(1), runner.LatestEnd);

        Run(runner, 0, 59, _ => [P(1)]);
        Assert.True(runner.AnyRunning);
        var info = runner.Report(T0.AddSeconds(59));
        Assert.Empty(info.Reports);
        Assert.Equal("", Assert.Single(info.Running).Summary);
        int before = runner.Version;

        Run(runner, 59, 60, _ => [P(1)]);
        Assert.False(runner.AnyRunning);
        Assert.Null(runner.LatestEnd);
        Assert.True(runner.Version > before);
        info = runner.Report(T0.AddSeconds(60));
        Assert.Empty(info.Running);
        Assert.Equal(WatchState.Finished, Assert.Single(info.Reports).State);
        Assert.Equal(watch.Id, info.Reports[0].Id);
    }

    [Fact]
    public void A_watch_whose_time_is_up_finishes_when_reported_even_with_no_sample()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 20, _ => [P(1)]);

        var info = runner.Report(T0.AddMinutes(5));
        Assert.Empty(info.Running);
        var r = Assert.Single(info.Reports);
        Assert.Equal(WatchState.Finished, r.State);
        Assert.Equal(20, r.ObservedSeconds);
        Assert.Contains("watched for 20 seconds of the 1 minute asked for", r.Summary);
    }

    [Fact]
    public void The_latest_end_is_that_of_the_longest_running_watch()
    {
        var runner = new WatchRunner();
        Started(runner, minutes: 5, program: "a.exe");
        Started(runner, minutes: 90, program: "b.exe");
        Started(runner, minutes: 10, program: "c.exe");
        Assert.Equal(T0.AddMinutes(90), runner.LatestEnd);
    }

    [Fact]
    public void The_version_grows_on_changes_and_now_and_then_while_running()
    {
        var runner = new WatchRunner();
        int v0 = runner.Version;
        var watch = Started(runner, minutes: 10);
        int v1 = runner.Version;
        Assert.True(v1 > v0);

        Run(runner, 0, 3, _ => [P(1)]);
        Assert.Equal(v1, runner.Version); // not every second
        Run(runner, 3, 10, _ => [P(1)]);
        int v2 = runner.Version;
        Assert.True(v2 > v1);

        Assert.True(runner.Stop(watch.Id, T0.AddSeconds(10)));
        int v3 = runner.Version;
        Assert.True(v3 > v2);
        Assert.True(runner.Forget(watch.Id, T0.AddSeconds(11)));
        Assert.True(runner.Version > v3);
    }

    [Fact]
    public void Stop_makes_a_report_and_forget_removes_only_reports()
    {
        var runner = new WatchRunner(clock: () => T0.AddSeconds(30));
        var watch = Started(runner, minutes: 10);
        Run(runner, 0, 30, _ => [P(1)]);

        Assert.False(runner.Forget(watch.Id)); // still running
        Assert.False(runner.Stop("nosuchwatch"));
        Assert.True(runner.Stop(watch.Id));
        Assert.False(runner.Stop(watch.Id)); // already stopped
        Assert.False(runner.AnyRunning);

        var r = OnlyReport(runner, T0.AddSeconds(30));
        Assert.Equal(WatchState.Stopped, r.State);
        Assert.Equal(30, r.ObservedSeconds);
        Assert.StartsWith("chrome.exe was watched for 30 seconds before the watch was stopped and was running the whole time.", r.Summary);

        Assert.False(runner.Forget("nosuchwatch"));
        Assert.True(runner.Forget(watch.Id));
        Assert.Empty(runner.Report(T0.AddSeconds(31)).Reports);
    }

    [Fact]
    public void What_is_reported_is_a_copy()
    {
        var runner = new WatchRunner();
        Started(runner);
        Run(runner, 0, 5, _ => [P(1, cpu: 10)]);

        var first = Assert.Single(runner.Report(T0.AddSeconds(5)).Running);
        first.Program = "changed.exe";
        first.CpuTrace[0] = 99;
        var second = Assert.Single(runner.Report(T0.AddSeconds(5)).Running);
        Assert.Equal(Chrome, second.Program);
        Assert.Equal(10f, second.CpuTrace[0]);
    }

    // --- traces ---

    [Theory]
    [InlineData(1, 1, 60)]
    [InlineData(4, 1, 240)]
    [InlineData(30, 8, 225)]
    [InlineData(24 * 60, 360, 240)]
    public void Traces_have_a_bounded_number_of_points_whatever_the_length(int minutes, int step, int points)
    {
        var runner = new WatchRunner(); // memory only: a day of samples must not mean a day of saves
        Started(runner, minutes);
        var process = P(1, cpu: 10);
        for (int i = 1; i <= minutes * 60; i++) runner.Observe(Snap(T0.AddSeconds(i), process), 1, 0);

        var r = OnlyReport(runner, T0.AddMinutes(minutes));
        Assert.Equal(step, r.TraceStepSeconds);
        Assert.Equal(points, r.CpuTrace.Length);
        Assert.Equal(points, r.PrivateTrace.Length);
        Assert.True(points <= WatchRunner.MaxTracePoints);
        Assert.All(r.CpuTrace, v => Assert.Equal(10f, v, 3));
        Assert.Equal(minutes * 60, r.ObservedSeconds);
    }

    // --- restarts and the file ---

    [Fact]
    public void A_running_watch_carries_on_after_the_collector_restarts()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");

        var first = new WatchRunner(path);
        var watch = Started(first, label: "across a restart");
        Run(first, 0, 20, _ => [P(1, cpu: 10, write: 1 * Mb), P(2, created: 2)]);
        first.Flush(T0.AddSeconds(20));

        // Down for twenty seconds. Process 2 ended in that time and process 3 began.
        var second = new WatchRunner(path);
        Assert.Equal(LoadOutcome.Read, second.LastLoad);
        Assert.True(second.AnyRunning);
        Assert.Equal(T0.AddMinutes(1), second.LatestEnd);
        Run(second, 40, 60, _ => [P(1, cpu: 30, write: 1 * Mb), P(3, created: 3)]);

        Assert.False(second.AnyRunning);
        var r = OnlyReport(second, T0.AddSeconds(60));
        Assert.Equal(watch.Id, r.Id);
        Assert.Equal("across a restart", r.Label);
        Assert.Equal(WatchState.Finished, r.State);
        Assert.Equal(40, r.ObservedSeconds); // the twenty seconds down were not observed
        Assert.Equal(20, r.CpuAvgPercent);
        Assert.Equal(40 * Mb, r.BytesWritten);
        Assert.Equal(1, r.Starts);
        Assert.Equal(1, r.Exits);
        Assert.Equal(60, r.CpuTrace.Length);
        Assert.Equal(10f, r.CpuTrace[19]);
        Assert.True(float.IsNaN(r.CpuTrace[30]));
        Assert.Equal(30f, r.CpuTrace[59]);

        // And the finished report is itself on disk.
        Assert.Equal(r.Summary, OnlyReport(new WatchRunner(path), T0.AddSeconds(61)).Summary);
    }

    [Fact]
    public void A_watch_that_ran_out_while_the_collector_was_down_finishes_with_what_it_has()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");

        var first = new WatchRunner(path);
        Started(first);
        Run(first, 0, 20, _ => [P(1, cpu: 10)]);
        first.Flush(T0.AddSeconds(20));

        var second = new WatchRunner(path);
        // The first sample after the restart is long past the end: nothing in it belongs to the watch.
        second.Observe(Snap(T0.AddHours(3), P(1, cpu: 99, priv: 50 * Gb)), 1, 0);

        var r = OnlyReport(second, T0.AddHours(3));
        Assert.Equal(WatchState.Finished, r.State);
        Assert.Equal(20, r.ObservedSeconds);
        Assert.Equal(10, r.CpuMaxPercent);
        Assert.Equal(Gb, r.PrivateMaxBytes);
    }

    [Fact]
    public void A_running_watch_is_saved_now_and_then_without_a_flush()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");

        var first = new WatchRunner(path);
        Started(first, minutes: 10);
        Run(first, 0, (int)WatchRunner.SaveEverySeconds + 5, _ => [P(1)]);

        // As after a crash: nothing was flushed, and at most one save interval is missing.
        var r = Assert.Single(new WatchRunner(path).Report(T0.AddMinutes(2)).Running);
        Assert.InRange(r.ObservedSeconds, 5, WatchRunner.SaveEverySeconds + 5);
        Assert.True(r.ObservedSeconds >= WatchRunner.SaveEverySeconds);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_watching_starts_afresh()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");
        File.WriteAllText(path, "{ \"schema\": 1, this is not json");

        var runner = new WatchRunner(path);
        Assert.Equal(LoadOutcome.Damaged, runner.LastLoad);
        Assert.False(runner.AnyRunning);
        Assert.Empty(runner.Report(T0).Reports);
        Assert.Single(Directory.GetFiles(folder.Path, "watches.json.damaged-*"));

        Started(runner);
        Assert.True(new WatchRunner(path).AnyRunning);
    }

    /// <summary>The same shape as the runner's own file, so a test can write what a hand edit might.</summary>
    private sealed class FileDoc
    {
        public List<FileEntry?> Watches { get; set; } = [];
    }

    private sealed class FileEntry
    {
        public WatchRecord? Record { get; set; }
        public DateTimeOffset? Ended { get; set; }
        public List<float?>? Cpu { get; set; }
    }

    [Fact]
    public void A_whole_file_holding_nonsense_is_not_trusted()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");
        static WatchRecord R(string id, string program, double minutes = 5, WatchState state = WatchState.Running) =>
            new() { Id = id, Program = program, Minutes = minutes, State = state, Start = T0, Label = "ok\u0000\n" + new string('x', 10_000) };

        var doc = new FileDoc
        {
            Watches =
            [
                null,
                new FileEntry { Record = null },
                new FileEntry { Record = R("a1", @"C:\Windows\System32\cmd.exe") },
                new FileEntry { Record = R("a2", "..") },
                new FileEntry { Record = R("a3", "huge.exe", minutes: 1e12) },
                new FileEntry { Record = R("../../x", "badid.exe") },
                new FileEntry { Record = R("good1", "good.exe"), Cpu = [.. Enumerable.Repeat<float?>(1f, 5000)] },
                new FileEntry { Record = R("good1", "sameid.exe") },
                new FileEntry { Record = R("good2", "GOOD.EXE") }, // a second running watch on the same program
                new FileEntry { Record = R("done1", "done.exe", state: WatchState.Finished), Ended = T0 },
            ],
        };
        Assert.True(new SafeFile<FileDoc>(path, WatchRunner.Schema).Save(doc, T0));

        var runner = new WatchRunner(path);
        Assert.Equal(LoadOutcome.Read, runner.LastLoad);
        var info = runner.Report(T0.AddSeconds(1));
        var running = Assert.Single(info.Running);
        Assert.Equal("good.exe", running.Program);
        Assert.Equal("ok" + new string('x', WatchText.MaxLabelLength - 2), running.Label);
        Assert.Equal(WatchRunner.MaxTracePoints, running.CpuTrace.Length);
        Assert.Equal("done.exe", Assert.Single(info.Reports).Program);
    }

    // --- hostile input ---

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(@"..\chrome.exe")]
    [InlineData("../chrome.exe")]
    [InlineData(@"C:\Windows\System32\cmd.exe")]
    [InlineData(@"\\server\share\x.exe")]
    [InlineData("C:chrome.exe")]
    [InlineData("chrome.exe:stream")]
    [InlineData("chrome*.exe")]
    [InlineData("chrome?.exe")]
    [InlineData("a|b.exe")]
    [InlineData("\"chrome.exe\"")]
    [InlineData("<chrome>.exe")]
    [InlineData("chrome.exe ")]
    [InlineData(" chrome.exe")]
    [InlineData("chrome.exe.")]
    [InlineData("chrome\0.exe")]
    [InlineData("chrome\n.exe")]
    [InlineData("chrome\t.exe")]
    [InlineData("chrome\u202Eexe.txt")] // the mark that reverses how the rest is displayed
    public void A_program_that_is_not_a_bare_file_name_is_refused(string? program)
    {
        var runner = new WatchRunner();
        Assert.Null(runner.Start(program!, 5, "", T0, out string? refusal));
        Assert.False(string.IsNullOrWhiteSpace(refusal));
        Assert.False(runner.AnyRunning);
        Assert.Equal(0, runner.Version);
    }

    [Fact]
    public void A_program_name_that_is_too_long_is_refused_and_ordinary_odd_names_are_not()
    {
        var runner = new WatchRunner();
        Assert.Null(runner.Start(new string('a', WatchText.MaxProgramLength + 1), 5, "", T0, out string? refusal));
        Assert.NotNull(refusal);

        foreach (string name in new[] { new string('a', WatchText.MaxProgramLength), "System", "Memory Compression", "My App (x86) v1.2.exe", "café.exe" })
        {
            Assert.NotNull(runner.Start(name, 5, "", T0, out refusal));
            Assert.Null(refusal);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(0.99)]
    [InlineData(24 * 60 + 0.01)]
    [InlineData(1e300)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Minutes_outside_the_limits_are_refused(double minutes)
    {
        var runner = new WatchRunner();
        Assert.Null(runner.Start(Chrome, minutes, "", T0, out string? refusal));
        Assert.Equal("A watch can run from 1 minute to 24 hours.", refusal);
        Assert.False(runner.AnyRunning);
    }

    [Fact]
    public void The_shortest_and_the_longest_watch_are_accepted()
    {
        var runner = new WatchRunner();
        Assert.NotNull(runner.Start("a.exe", WatchRunner.MinMinutes, "", T0, out _));
        Assert.NotNull(runner.Start("b.exe", WatchRunner.MaxMinutes, "", T0, out _));
    }

    [Fact]
    public void A_label_is_cut_to_length_and_loses_what_cannot_be_shown()
    {
        var runner = new WatchRunner();

        var huge = runner.Start("a.exe", 5, new string('x', 10_000), T0, out _)!;
        Assert.Equal(new string('x', WatchText.MaxLabelLength), huge.Label);

        var control = runner.Start("b.exe", 5, "  after\r\nthe\tupdate\0\u001b[31m \u202Egnp.exe\u2028 ", T0, out _)!;
        Assert.Equal("aftertheupdate[31m gnp.exe", control.Label);

        var missing = runner.Start("c.exe", 5, null!, T0, out _)!;
        Assert.Equal("", missing.Label);

        // Cut between the halves of an emoji, the half is dropped, never left dangling.
        var emoji = runner.Start("d.exe", 5, new string('x', WatchText.MaxLabelLength - 1) + "😀", T0, out _)!;
        Assert.Equal(new string('x', WatchText.MaxLabelLength - 1), emoji.Label);

        // A lone half of a pair is not text.
        var broken = runner.Start("e.exe", 5, "ok\uD83D", T0, out _)!;
        Assert.Equal("ok", broken.Label);
    }

    // --- caps ---

    [Fact]
    public void Only_so_many_watches_run_at_once_and_one_per_program()
    {
        var runner = new WatchRunner();
        for (int i = 0; i < WatchRunner.MaxRunning; i++) Started(runner, program: $"p{i}.exe");

        Assert.Null(runner.Start("onemore.exe", 5, "", T0, out string? refusal));
        Assert.Contains("the most at once", refusal);

        Assert.Null(runner.Start("P0.EXE", 5, "", T0, out refusal));
        Assert.Equal("P0.EXE is already being watched.", refusal);

        // Once one has ended there is room again, and the same program may be watched again.
        var first = runner.Report(T0).Running[0];
        Assert.True(runner.Stop(first.Id, T0.AddSeconds(1)));
        Assert.NotNull(runner.Start(first.Program, 5, "", T0.AddSeconds(2), out refusal));
        Assert.Equal(WatchRunner.MaxRunning, runner.Report(T0.AddSeconds(2)).Running.Count);
    }

    [Fact]
    public void A_watch_whose_time_is_up_does_not_take_a_place()
    {
        var runner = new WatchRunner();
        for (int i = 0; i < WatchRunner.MaxRunning; i++) Started(runner, program: $"p{i}.exe");

        // No sample has arrived to finish them, but their minute is long over.
        Assert.NotNull(runner.Start("later.exe", 5, "", T0.AddMinutes(2), out string? refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void Only_the_newest_reports_are_kept()
    {
        using var folder = new TempFolder();
        string path = folder.File("watches.json");
        var runner = new WatchRunner(path);
        for (int i = 0; i < WatchRunner.ReportsKept + 5; i++)
        {
            var watch = runner.Start($"p{i}.exe", 5, "", T0.AddSeconds(i), out _)!;
            Assert.True(runner.Stop(watch.Id, T0.AddSeconds(i)));
        }

        foreach (var reports in new[] { runner.Report(T0.AddHours(1)).Reports, new WatchRunner(path).Report(T0.AddHours(1)).Reports })
        {
            Assert.Equal(WatchRunner.ReportsKept, reports.Count);
            Assert.Equal($"p{WatchRunner.ReportsKept + 4}.exe", reports[0].Program); // newest first
            Assert.Equal("p5.exe", reports[^1].Program);
        }
    }

    // --- the summary ---

    private static WatchRecord Watched(int minutes, Func<int, ProcessInfo[]> at, Func<int, int>? front = null)
    {
        var runner = new WatchRunner();
        Started(runner, minutes);
        Run(runner, 0, minutes * 60, at, front);
        return OnlyReport(runner, T0.AddMinutes(minutes));
    }

    [Fact]
    public void Summary_says_nothing_stood_out_when_nothing_did()
    {
        var r = Watched(2, _ => [P(1, cpu: 2, priv: 300 * Mb)], front: _ => 1);
        Assert.Equal(
            "chrome.exe was watched for 2 minutes and was running the whole time. Nothing stood out: it averaged 2% of the whole CPU "
            + "and its private memory stayed between 300 MB and 300 MB.", r.Summary);
    }

    [Fact]
    public void Summary_names_memory_that_grew_and_never_came_back()
    {
        // From 1 GB to 2 GB in even steps.
        var r = Watched(2, i => [P(1, priv: Gb + (long)(Gb * (i - 1) / 119.0))], front: _ => 1);
        Assert.Equal(
            "chrome.exe was watched for 2 minutes and was running the whole time. "
            + "Its private memory grew by 1.0 GB, from 1.0 GB to 2.0 GB, without dropping back.", r.Summary);
    }

    [Fact]
    public void Summary_does_not_call_growth_steady_when_memory_dropped_on_the_way()
    {
        var r = Watched(2, i => [P(1, priv: i == 60 ? 500 * Mb : Gb + (long)(Gb * (i - 1) / 119.0))], front: _ => 1);
        Assert.Contains("grew by 1.0 GB, from 1.0 GB to 2.0 GB, with drops along the way.", r.Summary);
    }

    [Fact]
    public void Summary_does_not_mention_growth_below_the_stated_amount()
    {
        var r = Watched(2, i => [P(1, priv: i < 60 ? Gb : Gb + WatchSummary.MemoryGrowthBytes - Mb)], front: _ => 1);
        Assert.DoesNotContain("grew", r.Summary);
        Assert.Contains("Nothing stood out", r.Summary);
    }

    [Fact]
    public void Summary_names_what_it_wrote_and_its_background_cpu()
    {
        var r = Watched(2, _ => [P(1, cpu: 8, write: 12 * Mb), P(2, cpu: 4, write: 8 * Mb)]); // never in front
        Assert.Equal(
            "chrome.exe was watched for 2 minutes and was running the whole time. "
            + "It wrote 2.3 GB (files, pipes and network together). "
            + "It averaged 12% of the whole CPU while it was not the app in front.", r.Summary);
    }

    [Fact]
    public void Summary_does_not_call_cpu_use_background_when_it_was_the_app_in_front()
    {
        var modest = Watched(2, _ => [P(1, cpu: 12)], front: _ => 1);
        Assert.Contains("Nothing stood out", modest.Summary);

        var heavy = Watched(2, _ => [P(1, cpu: 40)], front: _ => 1);
        Assert.EndsWith("It averaged 40% of the whole CPU while it ran.", heavy.Summary);
        Assert.DoesNotContain("not the app in front", heavy.Summary);
    }

    [Fact]
    public void Summary_names_a_program_that_kept_closing_and_coming_back()
    {
        // Gone for five seconds three times; a different process each time it returns.
        var r = Watched(2, i => i % 30 is >= 25 and < 30 ? [] : [P(1 + i / 30, created: 1 + i / 30, cpu: 1, priv: 100 * Mb)], front: i => 1 + i / 30);
        Assert.Equal(
            "chrome.exe was watched for 2 minutes and was running for 100 seconds of it. It closed and started again 4 times.",
            r.Summary);
        Assert.Equal(4, r.Starts);
        Assert.Equal(4, r.Exits);
    }

    [Fact]
    public void Summary_says_so_when_part_of_the_time_was_not_watched()
    {
        var runner = new WatchRunner();
        Started(runner, minutes: 10);
        Run(runner, 0, 120, _ => [P(1, cpu: 1)], front: _ => 1);
        runner.Observe(Snap(T0.AddSeconds(540), P(1)), 420, 1); // asleep for seven minutes
        Run(runner, 540, 600, _ => [P(1, cpu: 1)], front: _ => 1);

        var r = OnlyReport(runner, T0.AddMinutes(10));
        Assert.Equal(180, r.ObservedSeconds);
        Assert.StartsWith(
            "chrome.exe was watched for 3 minutes of the 10 minutes asked for (the PC slept or the monitor was not running for the rest) and was running the whole time.",
            r.Summary);
    }

    [Fact]
    public void Summary_is_at_most_three_sentences_and_never_passes_judgement()
    {
        // Everything at once: growth, restarts, heavy writing, background CPU.
        var r = Watched(5, i => i % 60 is >= 50 ? [] : [P(1 + i / 60, created: 1 + i / 60, cpu: 50, write: 50 * Mb, priv: Gb + i * 10 * Mb)]);

        Assert.Equal(1 + WatchSummary.MostStandouts, r.Summary.Split(". ").Length);
        foreach (string word in new[] { "malicious", "malware", "virus", "broken", "faulty", "leak", "bug", "suspicious", "bad" })
            Assert.DoesNotContain(word, r.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Summary_reads_the_same_whatever_the_language_of_the_pc()
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE"); // writes 2,3
            var r = Watched(2, _ => [P(1, cpu: 12.5, write: 20 * Mb)]);
            Assert.Contains("It wrote 2.3 GB", r.Summary);
            Assert.Contains("12.5% of the whole CPU", r.Summary);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
        }
    }
}
