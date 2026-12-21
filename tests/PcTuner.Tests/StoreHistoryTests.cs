using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcTuner.Core;
using PcTuner.Core.Frames;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>The last day minute by minute, findings coming and going, and sessions, all across restarts.</summary>
public class StoreHistoryTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const long Gb = 1L << 30;

    private static HistoryStore New(string? folder = null, DateTimeOffset? now = null) => new(folder, () => now ?? Noon, Zone);

    // The timeline holds NaN for minutes nobody watched, which plain JSON cannot write.
    private static readonly JsonSerializerOptions Wire = new(SnapshotJson.Options) { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private static string AsJson(object value) => JsonSerializer.Serialize(value, Wire);

    private static Finding Found(string id, Severity severity = Severity.Warning) => new() { Id = id, Title = $"Title of {id}", Severity = severity };

    private static Snapshot At(DateTimeOffset time, string? game = null, double cpu = 20, double gpu = 30, double? fps = null, params Finding[] findings)
    {
        var s = Scenario.Snap(cpu, gpu, processes:
        [
            Scenario.Process(1, "Chrome.exe", cpu: 3), Scenario.Process(2, "chrome.exe", cpu: 2), Scenario.Process(3, "Idle.exe", cpu: 0),
            Scenario.Process(4, "Editor.exe", cpu: 1), Scenario.Process(5, "Tiny.exe", cpu: 0.5),
        ]);
        s.Time = time;
        s.Gpus[0].TemperatureC = 60 + gpu / 10;
        s.Cpu.CorePercent[3] = cpu + 30;
        s.Findings = [.. findings];
        if (game is not null)
        {
            s.Processes.Add(Scenario.Process(100, game, cpu: 10, gpu: gpu, vramGb: 4));
            s.Processes.Add(Scenario.Process(101, game, cpu: 1, vramGb: 0.5));
            s.Workload = new WorkloadInfo { PrimaryPid = 100, PrimaryName = game };
            if (fps is { } f) s.Frames = new FrameInfo { Program = game, Fps = f, LowFps = f / 2 };
        }
        return s;
    }

    /// <summary>One sample every <paramref name="step"/> seconds. Returns the time after the last one.</summary>
    private static DateTimeOffset Run(HistoryStore store, DateTimeOffset from, int seconds, Func<DateTimeOffset, Snapshot> make, int step = 1)
    {
        for (int i = 0; i < seconds; i += step) store.Observe(make(from.AddSeconds(i)), step);
        return from.AddSeconds(seconds);
    }

    private static string DayFile(TempFolder folder, DateTimeOffset at) => folder.File(LocalDay.Key(at, Zone) + ".jsonl");

    // --- minutes ---

    [Fact]
    public void Each_minute_becomes_one_point_and_one_line()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        int version = store.Version;
        var at = Run(store, Noon, 60, t => At(t, cpu: 20, gpu: 30));
        at = Run(store, at, 30, t => At(t, cpu: 40, gpu: 50));
        Run(store, at, 30, t => At(t, cpu: 60, gpu: 90));
        Assert.True(store.Version > version);

        // The second minute is still being watched: one line so far, and the report shows it as far as it has got.
        string[] lines = File.ReadAllLines(DayFile(folder, Noon));
        string line = Assert.Single(lines);
        Assert.Contains("\"t\":\"2026-12-01T12:00:00+00:00\"", line);
        Assert.Contains("\"cpu\":20", line);
        Assert.Contains("\"top\":[{\"n\":\"Chrome.exe\",\"p\":5},{\"n\":\"Editor.exe\",\"p\":1},{\"n\":\"Tiny.exe\",\"p\":0.5}]", line); // kept for later use
        Assert.DoesNotContain("NaN", line);

        var now = Noon.AddMinutes(2);
        var report = store.Report(now);
        Assert.Equal((60, 1440, now.AddMinutes(-1439)), (report.StepSeconds, report.Cpu.Length, report.Start));
        Assert.All(new[] { report.Gpu, report.Memory, report.Commit, report.GpuTemperature, report.BusiestCore }, a => Assert.Equal(1440, a.Length));

        // 12:00 and 12:01 are the third- and second-last points; everything else was not watched.
        Assert.Equal((20f, 50f), (report.Cpu[^3], report.Cpu[^2]));
        Assert.Equal((30f, 70f), (report.Gpu[^3], report.Gpu[^2]));
        Assert.Equal((50f, 50f), (report.Memory[^3], report.Commit[^3]));   // 16 of 32 GB in use, 20 of 40 GB committed
        Assert.Equal((63f, 69f), (report.GpuTemperature[^3], report.GpuTemperature[^2])); // the highest seen in the minute
        Assert.Equal((50f, 90f), (report.BusiestCore[^3], report.BusiestCore[^2]));
        Assert.Equal(1438, report.Cpu.Count(float.IsNaN));
        Assert.True(float.IsNaN(report.Cpu[^1]) && float.IsNaN(report.Cpu[0]));
        Assert.Equal(1, report.DaysKept);

        store.Flush(now);
        Assert.Equal(2, File.ReadAllLines(DayFile(folder, Noon)).Length);
    }

    [Fact]
    public void Readings_that_are_missing_are_left_out_not_written_as_zero()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        Run(store, Noon, 60, t =>
        {
            var s = At(t);
            s.Gpus.Clear();
            s.Cpu.CorePercent = [];
            s.Memory = new MemoryInfo();
            return s;
        });
        store.Flush(Noon.AddMinutes(1));

        string line = Assert.Single(File.ReadAllLines(DayFile(folder, Noon)));
        Assert.DoesNotContain("gpu", line);
        Assert.DoesNotContain("mem", line);
        var report = New(folder.Path).Report(Noon.AddMinutes(1));
        Assert.Equal(20f, report.Cpu[^2]);
        Assert.True(float.IsNaN(report.Gpu[^2]) && float.IsNaN(report.GpuTemperature[^2]) && float.IsNaN(report.Memory[^2]) && float.IsNaN(report.BusiestCore[^2]));
    }

    [Fact]
    public void The_timeline_survives_a_restart_and_gaps_stay_gaps()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        Run(store, Noon.AddHours(-20), 180, t => At(t, cpu: 10));
        Run(store, Noon.AddHours(-2), 300, t => At(t, "Game.exe", cpu: 55, gpu: 95, fps: 100, Found("gpu-limited")));
        Run(store, Noon.AddMinutes(-3), 150, t => At(t, cpu: 30)); // stopped half-way through a minute
        store.Flush(Noon);
        var before = store.Report(Noon);
        Assert.Equal(3 + 5 + 3, before.Cpu.Count(v => !float.IsNaN(v)));

        var again = New(folder.Path);
        Assert.Equal(0, again.SkippedLines);
        Assert.Equal(AsJson(before), AsJson(again.Report(Noon)));
        Assert.Equal(2, again.Report(Noon).Marks.Count);
        Assert.Single(again.Report(Noon).Sessions);

        // Carrying on in the minute that was cut short gives one point for it, weighed by how long each part was.
        Run(again, Noon.AddSeconds(-30), 30, t => At(t, cpu: 60));
        again.Flush(Noon);
        Assert.Equal(45f, again.Report(Noon).Cpu[^2]); // 30 s at 30% and 30 s at 60%
        Assert.Equal(45f, New(folder.Path).Report(Noon).Cpu[^2]);

        // A day later only what is within 24 hours is still on the timeline; the files are still there.
        var later = New(folder.Path, Noon.AddHours(21));
        var report = later.Report(Noon.AddHours(21));
        Assert.Equal(5 + 3, report.Cpu.Count(v => !float.IsNaN(v)));
        Assert.Equal(2, report.DaysKept);
    }

    [Fact]
    public void The_history_is_filed_by_local_day()
    {
        using var folder = new TempFolder();
        var tokyo = TimeZoneInfo.CreateCustomTimeZone("test+9", TimeSpan.FromHours(9), "test+9", "test+9");
        var store = new HistoryStore(folder.Path, () => Noon.AddHours(4), tokyo);
        Run(store, Noon.AddHours(2).AddMinutes(58), 240, t => At(t)); // 23:58 to 00:02 there
        store.Flush(Noon.AddHours(4));

        Assert.Equal(2, File.ReadAllLines(folder.File("2026-12-01.jsonl")).Length);
        Assert.Equal(2, File.ReadAllLines(folder.File("2026-12-02.jsonl")).Length);
        Assert.Contains("\"t\":\"2026-12-02T00:00:00+09:00\"", File.ReadAllLines(folder.File("2026-12-02.jsonl"))[0]);
        Assert.Equal(4, new HistoryStore(folder.Path, () => Noon.AddHours(4), tokyo).Report(Noon.AddHours(4)).Cpu.Count(v => !float.IsNaN(v)));
    }

    // --- damaged and old files ---

    [Fact]
    public void A_torn_last_line_and_rubbish_lines_are_skipped_and_the_next_line_is_not_lost()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        Run(store, Noon.AddMinutes(-10), 120, t => At(t, cpu: 25));
        store.Flush(Noon);

        // Someone's stray text, a line of the wrong shape, binary, and then a write the power cut off.
        string path = DayFile(folder, Noon);
        string[] good = File.ReadAllLines(path);
        File.WriteAllText(path, good[0] + "\nnot json\n{\"t\":\"yesterday\"}\n[1,2,3]\n\0\0\0\n\n" + good[1] + "\n" + good[1][..(good[1].Length / 2)]);

        var again = New(folder.Path);
        Assert.Equal(5, again.SkippedLines);
        Assert.Equal(2, again.Report(Noon).Cpu.Count(v => !float.IsNaN(v)));

        // The next line written starts on a line of its own, so it is readable next time.
        Run(again, Noon.AddMinutes(-5), 60, t => At(t, cpu: 75));
        again.Flush(Noon);
        var third = New(folder.Path);
        Assert.Equal(5, third.SkippedLines);
        Assert.Equal(3, third.Report(Noon).Cpu.Count(v => !float.IsNaN(v)));
        Assert.Equal(75f, third.Report(Noon).Cpu[^6]);
    }

    [Fact]
    public void Day_files_older_than_thirty_days_are_deleted_and_nothing_else_is()
    {
        using var folder = new TempFolder();
        foreach (string name in new[] { "2026-10-01.jsonl", "2026-10-31.jsonl", "2026-11-01.jsonl", "2026-11-30.jsonl", "notes.jsonl", "2026-10-01.txt", "2026-10-01-copy.jsonl" })
            File.WriteAllText(folder.File(name), "");

        var store = New(folder.Path);
        Assert.Equal(["2026-10-01-copy.jsonl", "2026-10-01.txt", "2026-11-01.jsonl", "2026-11-30.jsonl", "notes.jsonl"],
            Directory.GetFiles(folder.Path).Select(Path.GetFileName).Order());
        Assert.Equal(2, store.Report(Noon).DaysKept);
    }

    [Fact]
    public void Old_files_are_also_cleared_when_the_day_changes_while_running()
    {
        using var folder = new TempFolder();
        var clock = Noon;
        var store = new HistoryStore(folder.Path, () => clock, Zone);
        File.WriteAllText(folder.File("2026-11-01.jsonl"), "");

        clock = Noon.AddDays(1);
        Run(store, clock, 120, t => At(t));
        Assert.False(File.Exists(folder.File("2026-11-01.jsonl")));
        Assert.True(File.Exists(folder.File("2026-12-02.jsonl")));
    }

    [Fact]
    public void A_day_file_that_has_grown_past_its_limit_is_left_alone()
    {
        using var folder = new TempFolder();
        string path = DayFile(folder, Noon);
        using (var file = new FileStream(path, FileMode.Create))
        {
            byte[] filler = new byte[1 << 20];
            Array.Fill(filler, (byte)'x');
            filler[^1] = (byte)'\n';
            for (int i = 0; i < 9; i++) file.Write(filler);
        }
        long size = new FileInfo(path).Length;

        var store = New(folder.Path);
        Assert.Equal(9, store.SkippedLines);
        Run(store, Noon, 180, t => At(t, null, 20, 30, null, Found("x")));
        store.Flush(Noon.AddMinutes(3));

        Assert.Equal(size, new FileInfo(path).Length);
        Assert.Equal(3, store.Report(Noon.AddMinutes(3)).Cpu.Count(v => !float.IsNaN(v))); // still kept in memory
    }

    [Fact]
    public void Storage_trouble_never_throws_and_memory_only_writes_nothing()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("blocker"), "a file where a folder is wanted");
        File.WriteAllText(folder.File("sessions.json"), "broken");
        Directory.CreateDirectory(folder.File("2026-12-01.jsonl")); // a folder where today's file should be

        foreach (var store in new[] { New(Path.Combine(folder.File("blocker"), "history")), New(folder.Path), New() })
        {
            var at = Run(store, Noon, 600, t => At(t, "Game.exe", 20, 30, null, Found("x")), step: 5);
            Run(store, at.AddMinutes(5), 60, t => At(t));
            store.Flush(at.AddMinutes(6));
            var report = store.Report(at.AddMinutes(6));
            Assert.Equal(11, report.Cpu.Count(v => !float.IsNaN(v)));
            Assert.Single(report.Sessions);
            Assert.Equal(2, report.Marks.Count);
            Assert.Equal(1, report.DaysKept);
        }
        Assert.Equal(["blocker", "sessions.json", "sessions.json.bak"], Directory.GetFiles(folder.Path).Select(Path.GetFileName).Where(n => !n!.Contains("damaged")).Order());
        Assert.Single(New(folder.Path).Report(Noon.AddHours(1)).Sessions);
    }

    // --- marks ---

    [Fact]
    public void A_finding_appearing_and_clearing_leaves_two_marks()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        var at = Run(store, Noon, 30, t => At(t));
        int version = store.Version;
        at = Run(store, at, 100, t => At(t, null, 20, 30, null, Found("ram-low", Severity.Critical), Found("disk-busy")));
        Assert.True(store.Version > version);
        at = Run(store, at, 50, t => At(t, null, 20, 30, null, Found("disk-busy")));
        Run(store, at, 20, t => At(t));

        var marks = store.Report(Noon.AddMinutes(5)).Marks;
        Assert.Equal(
            [("ram-low", true, 30), ("disk-busy", true, 30), ("ram-low", false, 130), ("disk-busy", false, 180)],
            marks.Select(m => (m.Id, m.Raised, (int)(m.At - Noon).TotalSeconds)));
        Assert.Equal(("Title of ram-low", Severity.Critical), (marks[2].Title, marks[2].Severity)); // a cleared mark still says what it was

        Assert.Equal(AsJson(marks), AsJson(New(folder.Path).Report(Noon.AddMinutes(5)).Marks));
        Assert.Contains("\"mark\":{\"at\":\"2026-12-01T12:00:30+00:00\",\"id\":\"ram-low\",\"title\":\"Title of ram-low\",\"severity\":\"critical\",\"raised\":true}", File.ReadAllText(DayFile(folder, Noon)));
    }

    [Fact]
    public void A_finding_still_showing_after_a_restart_is_not_marked_twice()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        Run(store, Noon, 60, t => At(t, null, 20, 30, null, Found("stays"), Found("goes")));
        store.Flush(Noon.AddMinutes(1));

        var again = New(folder.Path);
        Run(again, Noon.AddMinutes(10), 60, t => At(t, null, 20, 30, null, Found("stays"), Found("new")));
        Assert.Equal(
            [("stays", true, 0), ("goes", true, 0), ("new", true, 600), ("goes", false, 600)],
            again.Report(Noon.AddMinutes(11)).Marks.Select(m => (m.Id, m.Raised, (int)(m.At - Noon).TotalSeconds)));
    }

    // --- sessions ---

    [Fact]
    public void A_session_is_one_stretch_of_one_primary_app_with_what_was_measured()
    {
        var store = New();
        int version = store.Version;
        // Four minutes at 100 fps, a loading screen of 90 s with no primary app, then six minutes at 60 fps.
        var at = Run(store, Noon, 240, t => At(t, "Game.exe", cpu: 40, gpu: 90, fps: 100, Found("gpu-limited")));
        Assert.True(store.Version > version);
        at = Run(store, at, 90, t => At(t, cpu: 10, gpu: 5));
        at = Run(store, at, 360, t => At(t, "GAME.EXE", cpu: 60, gpu: 70, fps: 60, Found("gpu-limited"), Found("ram-low", Severity.Critical)));

        var running = Assert.Single(store.Report(at).Sessions);
        Assert.True(running.Running);

        version = store.Version;
        Run(store, at, 130, t => At(t, cpu: 10, gpu: 5)); // gone for more than two minutes: it ended when last seen
        Assert.True(store.Version > version);

        var session = Assert.Single(store.Report(at.AddMinutes(3)).Sessions);
        Assert.False(session.Running);
        Assert.Equal(("Game.exe", Noon, at.AddSeconds(-1)), (session.Program, session.Start, session.End));
        Assert.Equal(11.48, session.Minutes, 2);            // 689 s from first sample to last, the loading screen included
        Assert.Equal(52, session.AvgCpu, 1);                // 240 s at 40 and 360 s at 60: only the time it was the primary app
        Assert.Equal(60, session.MaxCpu);
        Assert.Equal(78, session.AvgGpu, 1);
        Assert.Equal(69, session.MaxGpuTemperature);
        Assert.Equal((long)(4.5 * Gb), session.PeakVramBytes); // both of its processes
        Assert.Equal(2 * Gb, session.PeakPrivateBytes);
        Assert.Equal(76, session.AvgFps!.Value, 1);         // weighed by time, not by sample count per phase
        Assert.Equal(38, session.LowFps!.Value, 1);         // the average of the 1% lows, weighed the same way

        Assert.Equal(["gpu-limited", "ram-low"], session.Findings.Select(f => f.Id));
        Assert.Equal((10.0, 6.0), (session.Findings[0].Minutes, session.Findings[1].Minutes));
        Assert.Equal(("Title of ram-low", Severity.Critical), (session.Findings[1].Title, session.Findings[1].Severity));
    }

    [Fact]
    public void Without_frame_capture_the_frame_figures_are_absent()
    {
        var store = New();
        var at = Run(store, Noon, 200, t =>
        {
            var s = At(t, "Game.exe");
            s.Frames = new FrameInfo { Program = "Other.exe", Fps = 300, LowFps = 200 }; // someone else's frames
            return s;
        });
        store.Flush(at);
        var session = Assert.Single(store.Report(at).Sessions);
        Assert.Null(session.AvgFps);
        Assert.Null(session.LowFps);
        Assert.Empty(session.Findings);
    }

    [Fact]
    public void Short_sessions_are_dropped_and_a_long_gap_or_another_app_starts_a_new_one()
    {
        var store = New();
        var at = Run(store, Noon, 110, t => At(t, "Launcher.exe"));       // under two minutes: not worth a record
        at = Run(store, at, 300, t => At(t, "Game.exe"));                 // straight on to the game
        at = Run(store, at, 30, t => At(t, "Overlay.exe"));               // something else takes the role for a moment
        at = Run(store, at, 200, t => At(t, "Game.exe"));                 // and the game has it back: still one session
        at = Run(store, at, 121, t => At(t));                             // over two minutes away
        at = Run(store, at, 180, t => At(t, "Game.exe"));                 // so this is a second one
        store.Flush(at);

        var sessions = store.Report(at).Sessions;
        Assert.Equal(["Game.exe", "Game.exe"], sessions.Select(s => s.Program));
        Assert.Equal([2.98, 8.82], sessions.Select(s => Math.Round(s.Minutes, 2))); // newest first
        Assert.All(sessions, s => Assert.False(s.Running));
    }

    [Fact]
    public void Sleep_ends_the_session_at_the_last_sample_before_it()
    {
        var store = New();
        var at = Run(store, Noon, 300, t => At(t, "Game.exe"));
        // No samples for three hours, then the game is still there when the PC wakes.
        var woke = at.AddHours(3);
        var end = Run(store, woke, 200, t => At(t, "Game.exe"));

        var sessions = store.Report(end).Sessions;
        Assert.Equal(2, sessions.Count);
        Assert.Equal((Noon, at.AddSeconds(-1), false), (sessions[1].Start, sessions[1].End, sessions[1].Running));
        Assert.Equal((woke, true), (sessions[0].Start, sessions[0].Running));
        // And the hours asleep are a gap on the timeline, not a flat line.
        Assert.Equal(5 + 4, store.Report(end).Cpu.Count(v => !float.IsNaN(v)));
    }

    [Fact]
    public void Sessions_are_kept_across_a_restart()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        var at = Run(store, Noon, 300, t => At(t, "First.exe", 30, 80, 90, Found("x")));
        at = Run(store, at.AddMinutes(10), 300, t => At(t, "Second.exe"));
        at = Run(store, at, 125, t => At(t));
        Assert.True(File.Exists(folder.File("sessions.json"))); // written when a session ends, not only on shutdown
        store.Flush(at);

        var again = New(folder.Path);
        Assert.Equal(AsJson(store.Report(at).Sessions), AsJson(again.Report(at).Sessions));
        Assert.Equal(["Second.exe", "First.exe"], again.Report(at).Sessions.Select(s => s.Program));
        Assert.Contains("\"severity\":\"warning\"", File.ReadAllText(folder.File("sessions.json")));
    }

    [Fact]
    public void A_crash_loses_at_most_five_minutes_of_a_session()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        var at = Run(store, Noon, 13 * 60, t => At(t, "Game.exe", 30, 80, 90)); // and then the collector is gone: no Flush

        var again = New(folder.Path);
        var session = Assert.Single(again.Report(at.AddHours(1)).Sessions);
        Assert.False(session.Running); // nobody is running it now
        Assert.InRange(session.Minutes, 8, 13);
        Assert.Equal(90, session.AvgFps);
    }

    [Fact]
    public void A_collector_restarted_while_the_game_runs_carries_the_session_on()
    {
        using var folder = new TempFolder();
        var store = New(folder.Path);
        var at = Run(store, Noon, 600, t => At(t, "Game.exe", cpu: 40, gpu: 90, fps: 100, Found("x")));
        store.Flush(at);
        Assert.False(Assert.Single(store.Report(at).Sessions).Running);

        // Back 40 seconds later (the dashboard was closed and opened again) with the game still going.
        var again = New(folder.Path);
        var end = Run(again, at.AddSeconds(40), 600, t => At(t, "Game.exe", cpu: 60, gpu: 70, fps: 60, Found("x"), Found("y")));
        var session = Assert.Single(again.Report(end).Sessions);
        Assert.Equal((Noon, true), (session.Start, session.Running));
        Assert.Equal(20.65, session.Minutes, 2);
        Assert.Equal(50, session.AvgCpu, 0);
        Assert.Equal(80, session.AvgFps!.Value, 0);
        Assert.Equal([("x", 20.0), ("y", 10.0)], session.Findings.Select(f => (f.Id, Math.Round(f.Minutes, 1))));

        // Had it been three minutes, they would be two sessions.
        again.Flush(end);
        var third = New(folder.Path);
        var last = Run(third, end.AddMinutes(3), 300, t => At(t, "Game.exe"));
        Assert.Equal(2, third.Report(last).Sessions.Count);
    }

    [Fact]
    public void The_newest_200_sessions_are_kept_and_the_newest_50_reported()
    {
        using var folder = new TempFolder();
        // 199 sessions already on record (written the way the store writes them), then three more are played.
        var start = Noon.AddDays(-20);
        var old = Enumerable.Range(0, 199).Select(i => new SessionRecord
        {
            Program = $"old{i}.exe", Start = start.AddHours(i), End = start.AddHours(i).AddMinutes(30), Minutes = 30, Running = i == 198,
        }).ToList();
        Assert.True(new SafeFile<Dictionary<string, List<SessionRecord>>>(folder.File("sessions.json"), HistoryStore.Schema).Save(new() { ["sessions"] = old }, Noon));

        var store = New(folder.Path);
        Assert.DoesNotContain(store.Report(Noon).Sessions, s => s.Running); // one was saved as running; nobody is running it now
        var at = Noon;
        for (int i = 0; i < 3; i++)
        {
            int n = i;
            at = Run(store, at, 125, t => At(t, $"new{n}.exe"), step: 5);
            at = at.AddSeconds(125); // nothing sampled in between
        }
        store.Flush(at);

        var report = store.Report(at);
        Assert.Equal(HistoryStore.SessionsShown, report.Sessions.Count);
        Assert.Equal(["new2.exe", "new1.exe", "new0.exe", "old198.exe"], report.Sessions.Take(4).Select(s => s.Program));

        using var json = JsonDocument.Parse(File.ReadAllText(folder.File("sessions.json")));
        var kept = json.RootElement.GetProperty("data").GetProperty("sessions");
        Assert.Equal(HistoryStore.MaxSessions, kept.GetArrayLength());
        Assert.Equal("new2.exe", kept[0].GetProperty("program").GetString());
        Assert.Equal("old2.exe", kept[199].GetProperty("program").GetString()); // old0 and old1 made way
    }

    [Fact]
    public void Sessions_from_a_newer_build_are_not_written_over()
    {
        using var folder = new TempFolder();
        string path = folder.File("sessions.json");
        new SafeFile<Dictionary<string, string>>(path, HistoryStore.Schema + 1).Save(new() { ["shape"] = "unknown" }, Noon);
        byte[] before = File.ReadAllBytes(path);

        var store = New(folder.Path);
        var at = Run(store, Noon, 300, t => At(t, "Game.exe"));
        store.Flush(at);
        Assert.Single(store.Report(at).Sessions);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void The_sessions_file_can_live_somewhere_else()
    {
        using var folder = new TempFolder();
        string history = folder.File("history"), sessions = folder.File("sessions.json");
        var store = new HistoryStore(history, () => Noon, Zone, sessions);
        var at = Run(store, Noon, 300, t => At(t, "Game.exe"));
        store.Flush(at);

        Assert.True(File.Exists(sessions));
        Assert.Equal(["2026-12-01.jsonl"], Directory.GetFiles(history).Select(Path.GetFileName));
        Assert.Single(new HistoryStore(history, () => Noon, Zone, sessions).Report(at).Sessions);
    }

    [Fact]
    public void A_report_with_gaps_survives_the_wire()
    {
        var store = New();
        Run(store, Noon, 60, t => At(t));
        var report = store.Report(Noon.AddMinutes(1));

        // Minutes nobody watched are NaN, as the contract says. Plain JSON refuses NaN, and a collector that
        // could not write its timeline once died of it; the snapshot's own settings now allow it on both ends.
        var back = SnapshotJson.Parse(JsonSerializer.Serialize(new Snapshot { Timeline = report }, SnapshotJson.Options))!.Timeline!;
        Assert.Equal(report.Cpu, back.Cpu);
        Assert.Equal(1439, back.Cpu.Count(float.IsNaN));
    }
}
