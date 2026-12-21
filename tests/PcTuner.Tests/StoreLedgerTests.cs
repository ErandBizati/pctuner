using System.Diagnostics;
using System.IO;
using System.Text.Json;
using PcTuner.Core;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>The record of what programs were caught doing, and what each usually uses.</summary>
public class StoreLedgerTests
{
    // Every ledger here is given its clock and its time zone, so the tests read the same on any PC and in any year.
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.Utc;
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static Ledger New(string? path = null, DateTimeOffset? now = null) => new(path, () => now ?? Noon, Zone);

    private static Offence Seen(string program, OffenceKind kind, DateTimeOffset at, double measure = 0, string detail = "") =>
        new(program, kind, at, measure, "MB/min", detail);

    private static OffenderRecord Only(Ledger ledger, DateTimeOffset now) => Assert.Single(ledger.Report(now).Offenders);

    private static string AsJson(object value) => JsonSerializer.Serialize(value);

    // --- episodes ---

    [Fact]
    public void A_finding_that_stays_for_two_hours_is_one_episode_of_120_minutes()
    {
        var ledger = New();
        for (int minute = 0; minute <= 120; minute++)
            ledger.Note(Seen("Leaky.exe", OffenceKind.MemoryLeak, Noon.AddMinutes(minute), measure: minute == 60 ? 9 : 3));

        var tally = Assert.Single(Only(ledger, Noon.AddHours(2)).Offences);
        Assert.Equal((OffenceKind.MemoryLeak, 1, 120.0, 9.0, "MB/min"), (tally.Kind, tally.Episodes, tally.Minutes, tally.WorstMeasure, tally.Unit));
        Assert.Equal((Noon, Noon.AddHours(2)), (tally.FirstSeen, tally.LastSeen));
    }

    [Theory]
    [InlineData(29, 1, 29)]
    [InlineData(30, 2, 0)]
    [InlineData(600, 2, 0)]
    public void Half_an_hour_of_quiet_starts_a_new_episode(int gapMinutes, int episodes, double minutes)
    {
        var ledger = New();
        ledger.Note(Seen("a.exe", OffenceKind.ConstantWriter, Noon));
        ledger.Note(Seen("a.exe", OffenceKind.ConstantWriter, Noon.AddMinutes(gapMinutes)));
        var tally = Only(ledger, Noon.AddHours(11)).Offences[0];
        Assert.Equal((episodes, minutes), (tally.Episodes, tally.Minutes));
    }

    [Fact]
    public void Kinds_are_counted_apart_and_names_are_one_whatever_their_case_or_path()
    {
        var ledger = New();
        ledger.Note(Seen("Discord.exe", OffenceKind.MemoryLeak, Noon));
        ledger.Note(Seen(@"C:\Users\somebody\AppData\Local\Discord\DISCORD.EXE", OffenceKind.MemoryLeak, Noon.AddMinutes(10)));
        ledger.Note(Seen("discord.exe", OffenceKind.Crash, Noon.AddMinutes(11)));
        ledger.Note(Seen("  ", OffenceKind.Crash, Noon));
        ledger.Note(Seen("", OffenceKind.Crash, Noon));

        var record = Only(ledger, Noon.AddMinutes(12));
        Assert.Equal("Discord.exe", record.Program); // only ever the file name
        Assert.Equal(2, record.Offences.Count);
        Assert.Equal((1, 10.0), (record.Offences.Single(o => o.Kind == OffenceKind.MemoryLeak).Episodes, record.Offences.Single(o => o.Kind == OffenceKind.MemoryLeak).Minutes));
        Assert.True(record.ActiveNow);
        Assert.False(Only(ledger, Noon.AddMinutes(30)).ActiveNow);
    }

    [Fact]
    public void Sightings_that_arrive_late_are_put_where_they_belong()
    {
        var ledger = New();
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon.AddMinutes(-10)));  // the same episode, seen in another log
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon.AddMinutes(-5)));   // inside it: nothing new
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon.AddDays(-3)));      // an earlier episode altogether
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon, double.NaN));      // a measure that is not a number

        var record = Only(ledger, Noon);
        var tally = record.Offences[0];
        Assert.Equal((2, 10.0, 0.0), (tally.Episodes, tally.Minutes, tally.WorstMeasure));
        Assert.Equal((Noon.AddDays(-3), Noon), (tally.FirstSeen, tally.LastSeen));
        Assert.Equal(2, record.DaysSeen);
        Assert.Equal((1, 1), (record.Daily[^1], record.Daily[^4]));
    }

    [Fact]
    public void The_detail_loses_account_names_and_is_kept_short()
    {
        var ledger = New();
        ledger.Note(Seen("a.exe", OffenceKind.Other, Noon, detail: "signed in as someone@example.com " + new string('x', 500)));
        string detail = Only(ledger, Noon).Offences[0].LastDetail;
        Assert.StartsWith("signed in as (account) xxx", detail);
        Assert.Equal(Ledger.MaxDetail, detail.Length);
    }

    // --- days, the chart and the summary ---

    [Fact]
    public void Days_are_counted_and_charted_and_put_into_one_plain_line()
    {
        var ledger = New();
        for (int daysAgo = 6; daysAgo >= 1; daysAgo--)
        {
            ledger.Note(Seen("Leaky.exe", OffenceKind.MemoryLeak, Noon.AddDays(-daysAgo)));
            ledger.Note(Seen("Leaky.exe", OffenceKind.MemoryLeak, Noon.AddDays(-daysAgo).AddMinutes(20)));
        }
        ledger.Note(Seen("Leaky.exe", OffenceKind.MemoryLeak, Noon.AddDays(-1).AddHours(3))); // a second episode yesterday

        var record = Only(ledger, Noon);
        Assert.Equal("Leaked memory on 6 days, last yesterday", record.Summary);
        Assert.Equal(6, record.DaysSeen);
        Assert.Equal(Ledger.ChartDays, record.Daily.Length);
        Assert.Equal([1, 1, 1, 1, 1, 2, 0], record.Daily[^7..]); // oldest first, today last
        Assert.Equal(7, record.Offences[0].Episodes);
        Assert.Equal(120, record.Offences[0].Minutes);
        Assert.Equal(Noon.AddDays(-6), ledger.Report(Noon).Since);
    }

    [Fact]
    public void Two_kinds_share_the_line()
    {
        var ledger = New();
        ledger.Note(Seen("Helper.exe", OffenceKind.RestartLoop, Noon.AddDays(-1)));
        ledger.Note(Seen("Helper.exe", OffenceKind.RestartLoop, Noon));
        for (int hour = 4; hour >= 1; hour--) ledger.Note(Seen("Helper.exe", OffenceKind.Crash, Noon.AddHours(-hour)));
        Assert.Equal("Kept restarting on 2 days and crashed 4 times", Only(ledger, Noon).Summary);

        ledger.Note(Seen("Helper.exe", OffenceKind.Hang, Noon));
        ledger.Note(Seen("Helper.exe", OffenceKind.HandleLeak, Noon));
        Assert.Equal("Kept restarting on 2 days, crashed 4 times and 2 other things", Only(ledger, Noon).Summary);
    }

    [Theory]
    [InlineData(0, "Crashed today")]
    [InlineData(1, "Crashed yesterday")]
    [InlineData(5, "Crashed 5 days ago")]
    [InlineData(30, "Crashed 4 weeks ago")]
    public void A_single_sighting_says_when(int daysAgo, string expected)
    {
        var ledger = New();
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon.AddDays(-daysAgo)));
        Assert.Equal(expected, Only(ledger, Noon).Summary);
    }

    [Fact]
    public void No_summary_passes_judgement_or_tells_anyone_to_end_a_program()
    {
        string[] never = ["malicious", "virus", "bad actor", "suspicious", "malware", "end process", "end task", "end it", "kill", "terminate", "uninstall"];
        var kinds = Enum.GetValues<OffenceKind>();
        var lines = new List<string>();

        foreach (var kind in kinds)
        {
            // Once, several times in a day, over several days, and next to each other kind.
            var once = New();
            once.Note(Seen("a.exe", kind, Noon));
            lines.Add(Only(once, Noon).Summary);

            var often = New();
            for (int hour = 0; hour < 5; hour++) often.Note(Seen("a.exe", kind, Noon.AddHours(-hour)));
            lines.Add(Only(often, Noon).Summary);

            var days = New();
            for (int day = 0; day < 5; day++) days.Note(Seen("a.exe", kind, Noon.AddDays(-day - 2)));
            lines.Add(Only(days, Noon).Summary);

            foreach (var other in kinds.Where(k => k != kind))
            {
                var both = New();
                both.Note(Seen("a.exe", kind, Noon));
                both.Note(Seen("a.exe", other, Noon.AddDays(-1)));
                both.Note(Seen("a.exe", other, Noon));
                lines.Add(Only(both, Noon).Summary);
            }
        }
        var all = New();
        foreach (var kind in kinds) all.Note(Seen("a.exe", kind, Noon));
        lines.Add(Only(all, Noon).Summary);

        Assert.All(lines, line =>
        {
            Assert.False(string.IsNullOrWhiteSpace(line));
            Assert.True(char.IsUpper(line[0]), line);
            Assert.DoesNotContain("  ", line);
            foreach (string word in never) Assert.DoesNotContain(word, line, StringComparison.OrdinalIgnoreCase);
        });
    }

    // --- the score ---

    [Fact]
    public void Coming_back_on_many_days_outranks_one_long_episode()
    {
        // Six short episodes on six days against one episode of ten hours, a whole day, and a whole week.
        double repeat = Ledger.Score(kinds: 1, days: 6, episodes: 6, minutes: 30, daysSinceLast: 0);
        Assert.True(repeat > Ledger.Score(1, 1, 1, 600, 0));
        Assert.True(repeat > Ledger.Score(1, 1, 1, 1440, 0));
        Assert.True(Ledger.Score(1, 3, 3, 3, 0) > Ledger.Score(1, 1, 1, 100_000, 0));
    }

    [Fact]
    public void The_score_rises_with_days_kinds_and_amount_and_stays_in_range()
    {
        for (int days = 1; days < 90; days++) Assert.True(Ledger.Score(1, days + 1, 5, 60, 0) > Ledger.Score(1, days, 5, 60, 0) - 0.05);
        Assert.True(Ledger.Score(1, 10, 5, 60, 0) > Ledger.Score(1, 2, 5, 60, 0));
        Assert.True(Ledger.Score(3, 4, 5, 60, 0) > Ledger.Score(2, 4, 5, 60, 0));
        Assert.True(Ledger.Score(2, 4, 5, 60, 0) > Ledger.Score(1, 4, 5, 60, 0));
        Assert.True(Ledger.Score(1, 4, 9, 600, 0) > Ledger.Score(1, 4, 5, 60, 0));

        Assert.Equal(0, Ledger.Score(0, 0, 0, 0, 0));
        Assert.InRange(Ledger.Score(1, 1, 1, 0, 0), 1, 40);
        Assert.InRange(Ledger.Score(10, 90, 10_000, 1e9, 0), 99, 100);
        Assert.InRange(Ledger.Score(10, 90, 10_000, double.MaxValue, -5), 0, 100);
    }

    [Fact]
    public void An_old_record_fades_below_a_recent_one()
    {
        double fresh = Ledger.Score(2, 6, 8, 200, 0);
        Assert.Equal(fresh / 2, Ledger.Score(2, 6, 8, 200, 7), 1);   // halved in a week
        Assert.Equal(fresh / 4, Ledger.Score(2, 6, 8, 200, 14), 1);
        Assert.True(Ledger.Score(2, 6, 8, 200, 21) < Ledger.Score(1, 1, 1, 0, 0)); // a heavy record three weeks old, under a single sighting today

        var ledger = New();
        for (int day = 40; day > 30; day--) ledger.Note(Seen("WasBusy.exe", OffenceKind.BackgroundCpu, Noon.AddDays(-day)));
        ledger.Note(Seen("Today.exe", OffenceKind.BackgroundCpu, Noon));
        for (int day = 3; day >= 0; day--) ledger.Note(Seen("Repeat.exe", OffenceKind.MemoryLeak, Noon.AddDays(-day)));
        ledger.Note(Seen("Repeat.exe", OffenceKind.Crash, Noon));

        var report = ledger.Report(Noon);
        Assert.Equal(["Repeat.exe", "Today.exe", "WasBusy.exe"], report.Offenders.Select(o => o.Program));
        Assert.All(report.Offenders, o => Assert.InRange(o.Score, 0, 100));
    }

    // --- forgetting ---

    [Fact]
    public void A_program_not_seen_for_90_days_is_forgotten()
    {
        var ledger = New();
        ledger.Note(Seen("Old.exe", OffenceKind.Crash, Noon.AddDays(-91)));
        ledger.Note(Seen("Kept.exe", OffenceKind.Crash, Noon.AddDays(-89)));
        ledger.Note(Seen("Kept.exe", OffenceKind.Hang, Noon.AddDays(-120))); // one old kind of a program still on record

        Assert.Equal("Kept.exe", Only(ledger, Noon).Program);
        Assert.Single(Only(ledger, Noon).Offences);
        ledger.Save(Noon);
        Assert.Equal("Kept.exe", Only(ledger, Noon).Program);
        Assert.Empty(ledger.Report(Noon.AddDays(2)).Offenders);
    }

    [Fact]
    public void At_most_500_programs_are_kept_and_the_least_notable_go_first()
    {
        var ledger = New();
        for (int day = 5; day >= 0; day--) ledger.Note(Seen("Repeat.exe", OffenceKind.MemoryLeak, Noon.AddDays(-day)));
        for (int i = 0; i < 520; i++) ledger.Note(Seen($"once{i}.exe", OffenceKind.Crash, Noon.AddDays(-10)));
        ledger.Note(Seen("Newest.exe", OffenceKind.Crash, Noon));

        var report = ledger.Report(Noon);
        Assert.Equal(Ledger.MaxPrograms, report.Offenders.Count);
        Assert.Equal(["Repeat.exe", "Newest.exe"], report.Offenders.Take(2).Select(o => o.Program));
    }

    // --- the file ---

    [Fact]
    public void A_new_ledger_on_the_same_file_reports_the_same()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        var ledger = New(path);
        for (int day = 4; day >= 0; day--) ledger.Note(Seen("Leaky.exe", OffenceKind.MemoryLeak, Noon.AddDays(-day), 4.5, "grew 300 MB – “steadily”"));
        ledger.Note(Seen("Crashy.exe", OffenceKind.Crash, Noon.AddMinutes(-3), detail: "it's gone"));
        var procs = Procs(("App.exe", 1000, 1, 800));
        var at = Noon.AddDays(-5);
        for (int day = 0; day < 5; day++) at = Watch(ledger, at.Date.AddDays(1).AddHours(9), 40, procs);
        ledger.Save(Noon, force: true);
        Assert.Equal(LoadOutcome.Missing, ledger.LoadOutcome);

        var again = New(path);
        Assert.Equal(LoadOutcome.Read, again.LoadOutcome);
        Assert.Equal(AsJson(ledger.Report(Noon)), AsJson(again.Report(Noon)));
        Assert.Equal(2, again.Report(Noon).Offenders.Count);
        Assert.True(again.Report(Noon).ProgramsKnown > 0);

        // And it carries on from there: the next sighting extends the episode it found in the file.
        again.Note(Seen("Crashy.exe", OffenceKind.Crash, Noon.AddMinutes(7)));
        Assert.Equal((1, 10.0), (again.Report(Noon).Offenders.Single(o => o.Program == "Crashy.exe").Offences[0].Episodes,
            again.Report(Noon).Offenders.Single(o => o.Program == "Crashy.exe").Offences[0].Minutes));
    }

    [Fact]
    public void Saving_is_skipped_when_nothing_changed_and_held_to_once_a_minute()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        var ledger = New(path);
        ledger.Save(Noon);
        Assert.False(File.Exists(path)); // nothing to write yet

        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon);
        byte[] first = File.ReadAllBytes(path);

        ledger.Save(Noon.AddMinutes(5));
        Assert.Equal(first, File.ReadAllBytes(path)); // unchanged: not written again

        ledger.Note(Seen("b.exe", OffenceKind.Crash, Noon.AddSeconds(10)));
        ledger.Save(Noon.AddSeconds(30));
        Assert.Equal(first, File.ReadAllBytes(path)); // changed, but under a minute since the last write
        ledger.Save(Noon.AddMinutes(6).AddSeconds(1));
        byte[] second = File.ReadAllBytes(path);
        Assert.NotEqual(first, second);

        ledger.Note(Seen("c.exe", OffenceKind.Crash, Noon.AddMinutes(6)));
        ledger.Save(Noon.AddMinutes(6).AddSeconds(2), force: true);
        byte[] third = File.ReadAllBytes(path);
        Assert.NotEqual(second, third);

        // Usual ranges move every minute; on their own they are written every ten minutes, not every one.
        var at = Watch(ledger, Noon.AddMinutes(7), 3, Procs(("App.exe", 100, 1, 100)));
        ledger.Save(at.AddMinutes(2));
        Assert.Equal(third, File.ReadAllBytes(path));
        ledger.Save(at.AddMinutes(11));
        Assert.NotEqual(third, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ this is not a ledger")]
    [InlineData("{\"schema\":1,\"sha256\":\"\",\"data\":{\"programs\":[]}}")]
    public void A_damaged_file_is_set_aside_and_the_ledger_starts_afresh(string content)
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        File.WriteAllText(path, content);

        var ledger = New(path);
        Assert.Equal(LoadOutcome.Damaged, ledger.LoadOutcome);
        Assert.Empty(ledger.Report(Noon).Offenders);
        Assert.Single(Directory.GetFiles(folder.Path, "ledger.json.damaged-*"));

        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon, force: true);
        Assert.Equal("a.exe", Only(New(path), Noon).Program);
    }

    [Fact]
    public void A_file_cut_short_costs_only_what_was_added_since_the_save_before()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        var ledger = New(path);
        ledger.Note(Seen("first.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon, force: true);
        ledger.Note(Seen("second.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon, force: true);
        File.WriteAllBytes(path, File.ReadAllBytes(path)[..40]);

        var again = New(path);
        Assert.Equal(LoadOutcome.FromBackup, again.LoadOutcome);
        Assert.Equal("first.exe", Only(again, Noon).Program);
    }

    [Fact]
    public void A_file_that_checks_out_but_holds_nonsense_does_not_stop_the_ledger()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        // Written through the real envelope, so the checksum is right and only the contents are odd.
        var odd = new Dictionary<string, object?>
        {
            ["programs"] = new object?[]
            {
                null,
                new Dictionary<string, object?> { ["name"] = null, ["tallies"] = null },
                new Dictionary<string, object?> { ["name"] = "ok.exe", ["tallies"] = new object?[] { null, new Dictionary<string, object?> { ["kind"] = "crash", ["episodes"] = 2, ["lastSeen"] = Noon, ["firstSeen"] = Noon, ["days"] = null, ["unit"] = null } } },
            },
            ["usage"] = new object?[] { null, new Dictionary<string, object?> { ["name"] = "u.exe", ["days"] = new object?[] { null, new Dictionary<string, object?> { ["d"] = "never", ["low"] = null } }, ["today"] = new object?[] { null }, ["todayMinutes"] = 5 } },
            ["daysWatched"] = new object?[] { "not a day", "2026-11-30" },
            ["today"] = "garbage",
        };
        Assert.True(new SafeFile<Dictionary<string, object?>>(path, Ledger.Schema).Save(odd, Noon));

        var ledger = New(path);
        var record = Only(ledger, Noon);
        Assert.Equal(("ok.exe", 2, "Crashed 2 times, last today"), (record.Program, record.Offences[0].Episodes, record.Summary));
        Watch(ledger, Noon, 3, Procs(("u.exe", 100, 1, 100)));
        ledger.Save(Noon.AddHours(1), force: true);
        Assert.Equal("ok.exe", Only(New(path), Noon).Program);
    }

    [Fact]
    public void A_ledger_from_a_newer_build_is_not_written_over()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        new SafeFile<Dictionary<string, string>>(path, Ledger.Schema + 1).Save(new() { ["shape"] = "unknown" }, Noon);
        byte[] before = File.ReadAllBytes(path);

        var ledger = New(path);
        Assert.Equal(LoadOutcome.Newer, ledger.LoadOutcome);
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon, force: true);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("a.exe", Only(ledger, Noon).Program); // still works, in memory
    }

    [Fact]
    public void Storage_trouble_never_throws()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("blocker"), "a file where a folder is wanted");
        var ledger = New(Path.Combine(folder.File("blocker"), "ledger.json"));
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        ledger.Save(Noon, force: true);
        ledger.Save(Noon.AddMinutes(2));
        Assert.Equal("a.exe", Only(ledger, Noon).Program);

        var memoryOnly = New();
        memoryOnly.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        memoryOnly.Save(Noon, force: true);
        Assert.Empty(Directory.GetFiles(folder.Path, "ledger*"));
    }

    [Fact]
    public void The_version_grows_with_every_change_and_two_threads_can_note_at_once()
    {
        var ledger = New();
        int before = ledger.Version;
        ledger.Note(Seen("a.exe", OffenceKind.Crash, Noon));
        Assert.True(ledger.Version > before);
        before = ledger.Version;
        ledger.Report(Noon);
        ledger.Save(Noon);
        Assert.Equal(before, ledger.Version);

        const int each = 2000;
        var procs = Procs(("App.exe", 100, 1, 100));
        Parallel.Invoke(
            () => { for (int i = 0; i < each; i++) ledger.Note(Seen("one.exe", OffenceKind.Hang, Noon.AddHours(i))); },
            () => { for (int i = 0; i < each; i++) ledger.Note(Seen("two.exe", OffenceKind.Hang, Noon.AddHours(i))); },
            () => { for (int i = 0; i < each; i++) ledger.ObserveUsage(procs, 1, Noon.AddSeconds(i)); },
            () => { for (int i = 0; i < 200; i++) ledger.Report(Noon.AddHours(i)); });

        var report = ledger.Report(Noon.AddHours(each));
        Assert.Equal(each, report.Offenders.Single(o => o.Program == "one.exe").Offences[0].Episodes);
        Assert.Equal(each, report.Offenders.Single(o => o.Program == "two.exe").Offences[0].Episodes);
        Assert.True(ledger.Version >= before + 2 * each);
    }

    // --- usual ranges ---

    private static List<ProcessInfo> Procs(params (string Name, double Mb, double Cpu, int Handles)[] programs) =>
        [.. programs.Select((p, i) => new ProcessInfo { Pid = 100 + i, Name = p.Name, PrivateBytes = (long)(p.Mb * (1 << 20)), CpuPercent = p.Cpu, Handles = p.Handles })];

    /// <summary>Feeds one sample a minute, each standing for a whole minute. Returns the time of the last one.</summary>
    private static DateTimeOffset Watch(Ledger ledger, DateTimeOffset from, int minutes, List<ProcessInfo> processes)
    {
        var at = from;
        for (int i = 0; i < minutes; i++)
        {
            at = from.AddMinutes(i);
            ledger.ObserveUsage(processes, 60, at);
        }
        return at;
    }

    private static readonly DateTimeOffset Day0 = new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    /// <summary>A ledger that has watched the given processes for some minutes on each of several days.</summary>
    private static Ledger Watched(List<ProcessInfo> usual, int days = 3, int minutesADay = 40, string? path = null)
    {
        var ledger = New(path);
        for (int day = 0; day < days; day++) Watch(ledger, Day0.AddDays(day), minutesADay, usual);
        return ledger;
    }

    [Fact]
    public void A_usual_range_needs_three_days_and_an_hour()
    {
        // App.exe runs as two processes; the range is for the program.
        var usual = Procs(("App.exe", 600, 0.5, 400), ("App.exe", 400, 0.5, 600), ("System", 50_000, 90, 900_000));

        Assert.Equal(0, Watched(usual, days: 2, minutesADay: 300).Report(Day0.AddDays(2)).ProgramsKnown);
        Assert.Equal(0, Watched(usual, days: 3, minutesADay: 15).Report(Day0.AddDays(3)).ProgramsKnown);

        var ledger = Watched(usual, days: 3, minutesADay: 40);
        Assert.Equal(0, ledger.Report(Day0.AddDays(2).AddHours(1)).ProgramsKnown); // the third day is not over yet
        var at = Watch(ledger, Day0.AddDays(3), 2, usual);
        var report = ledger.Report(at);
        Assert.Equal(1, report.ProgramsKnown); // App.exe; "System" never gets one
        Assert.Equal(4, report.DaysWatched);
        Assert.Empty(report.Anomalies);
        Assert.Empty(report.Offenders);
        Assert.Equal(Day0.Date, report.Since.Date);
    }

    [Fact]
    public void Far_above_the_usual_range_for_five_minutes_is_reported_while_it_lasts()
    {
        var usual = Procs(("App.exe", 600, 0.5, 400), ("App.exe", 400, 0.5, 600), ("System", 100, 1, 100));
        var high = Procs(("App.exe", 2600, 0.5, 400), ("App.exe", 400, 0.5, 600), ("System", 90_000, 99, 900_000));
        var ledger = Watched(usual);
        var at = Watch(ledger, Day0.AddDays(3), 10, usual);

        at = Watch(ledger, at.AddMinutes(1), 4, high);
        Assert.Empty(ledger.Report(at).Anomalies); // four minutes is not five
        Assert.Empty(ledger.Report(at).Offenders);

        int version = ledger.Version;
        at = Watch(ledger, at.AddMinutes(1), 1, high);
        Assert.True(ledger.Version > version);
        var anomaly = Assert.Single(ledger.Report(at).Anomalies);
        Assert.Equal(("App.exe", "memory", "GB", 3), (anomaly.Program, anomaly.Metric, anomaly.Unit, anomaly.DaysOfHistory));
        Assert.InRange(anomaly.Now, 2.8, 3.05);        // 3,000 MB
        Assert.InRange(anomaly.UsualHigh, 0.92, 1.03); // 1,000 MB, to within the width of a bin
        Assert.InRange(anomaly.UsualLow, 0.92, anomaly.UsualHigh);

        // The ledger noted it itself, in the same plain words as everything else.
        var record = Only(ledger, at);
        Assert.Equal(("App.exe", OffenceKind.UnusualUse, "GB"), (record.Program, record.Offences[0].Kind, record.Offences[0].Unit));
        Assert.Equal("Used far more than usual today", record.Summary);
        Assert.StartsWith("Holding 2.9 GB of memory; it usually holds 1 to 1 GB (from 3 days on this PC).", record.Offences[0].LastDetail);

        // It lasts as long as it lasts: one episode, growing.
        at = Watch(ledger, at.AddMinutes(1), 20, high);
        Assert.Single(ledger.Report(at).Anomalies);
        Assert.Equal((1, 20.0), (Only(ledger, at).Offences[0].Episodes, Only(ledger, at).Offences[0].Minutes));

        version = ledger.Version;
        at = Watch(ledger, at.AddMinutes(1), 1, usual);
        Assert.Empty(ledger.Report(at).Anomalies);
        Assert.True(ledger.Version > version);
        Assert.Equal(1, Only(ledger, at).Offences[0].Episodes); // the record stays
    }

    [Theory]
    // Usual: 1,000 MB, 1% CPU, 1,000 handles. The line is double the usual high, and at least a fixed step above it.
    [InlineData(1900, 1, 1000, null)]      // under double
    [InlineData(2300, 1, 1000, "memory")]
    [InlineData(1000, 9, 1000, null)]      // nine times the usual, but only 8 points more
    [InlineData(1000, 13, 1000, "CPU")]
    [InlineData(1000, 1, 5500, null)]      // 4,500 more handles: under the step of 5,000
    [InlineData(1000, 1, 6800, "handles")]
    public void The_line_is_double_the_usual_and_a_fixed_step_above_it(double mb, double cpu, int handles, string? expected)
    {
        var usual = Procs(("App.exe", 1000, 1, 1000));
        var ledger = Watched(usual);
        var at = Watch(ledger, Day0.AddDays(3), 10, Procs(("App.exe", mb, cpu, handles)));
        Assert.Equal(expected, ledger.Report(at).Anomalies.SingleOrDefault()?.Metric);
    }

    [Fact]
    public void The_line_itself()
    {
        Assert.Equal(2000, Ledger.UnusualAbove(1000, 512)); // large programs: double
        Assert.Equal(612, Ledger.UnusualAbove(100, 512));   // small ones: the fixed step, or noise would trip it
    }

    [Fact]
    public void A_small_program_needs_the_fixed_step_not_just_a_doubling()
    {
        var ledger = Watched(Procs(("Small.exe", 100, 1, 100)));
        var at = Watch(ledger, Day0.AddDays(3), 10, Procs(("Small.exe", 500, 1, 100))); // five times as much, 400 MB more
        Assert.Empty(ledger.Report(at).Anomalies);
        at = Watch(ledger, at.AddMinutes(1), 10, Procs(("Small.exe", 700, 1, 100)));
        Assert.Single(ledger.Report(at).Anomalies);
    }

    [Fact]
    public void Today_does_not_raise_the_bar_it_is_judged_by()
    {
        var usual = Procs(("App.exe", 1000, 1, 1000));
        var high = Procs(("App.exe", 4000, 1, 1000));
        var ledger = Watched(usual);

        // Ten hours of it today: far more of today's minutes than of all the earlier days together.
        var at = Watch(ledger, Day0.AddDays(3), 600, high);
        var anomaly = Assert.Single(ledger.Report(at).Anomalies);
        Assert.InRange(anomaly.UsualHigh, 0.92, 1.03);

        // The day after it is one high day among four: the middle of the days still says about 1 GB.
        at = Watch(ledger, Day0.AddDays(4), 10, high);
        Assert.InRange(Assert.Single(ledger.Report(at).Anomalies).UsualHigh, 0.92, 1.03);
    }

    [Fact]
    public void A_program_that_was_only_there_for_a_moment_gets_no_minute()
    {
        var ledger = New();
        var blip = Procs(("Blip.exe", 9000, 50, 100));
        for (int day = 0; day < 4; day++)
        {
            var at = Day0.AddDays(day);
            for (int second = 0; second < 3600; second++)
                ledger.ObserveUsage(second % 60 < 10 ? blip : [], 1, at.AddSeconds(second)); // ten seconds of every minute
        }
        Assert.Equal(0, ledger.Report(Day0.AddDays(3).AddHours(1)).ProgramsKnown);
    }

    [Fact]
    public void Usual_ranges_survive_a_restart_in_the_middle_of_a_day()
    {
        using var folder = new TempFolder();
        string path = folder.File("ledger.json");
        var usual = Procs(("App.exe", 1000, 1, 1000));

        // Two whole days, then a third in two halves with a restart between them: 20 + 25 minutes.
        var ledger = Watched(usual, days: 2, minutesADay: 10, path: path);
        var at = Watch(ledger, Day0.AddDays(2), 20, usual);
        ledger.Save(at, force: true);

        var again = New(path, at);
        at = Watch(again, at.AddMinutes(1), 25, usual);
        Assert.Equal(0, again.Report(at).ProgramsKnown);
        Assert.Equal(3, again.Report(at).DaysWatched);
        again.Save(at, force: true);

        // Day four: 10 + 10 + 45 minutes on three earlier days is past the hour only if neither half was lost.
        var third = New(path, Day0.AddDays(3));
        Assert.Equal(AsJson(again.Report(at)), AsJson(third.Report(at)));
        at = Watch(third, Day0.AddDays(3), 10, Procs(("App.exe", 3000, 1, 1000)));
        var report = third.Report(at);
        Assert.Equal(1, report.ProgramsKnown);
        Assert.Equal(4, report.DaysWatched);
        Assert.Equal("memory", Assert.Single(report.Anomalies).Metric);
    }

    [Fact]
    public void Days_watched_only_counts_the_last_thirty()
    {
        var ledger = New();
        var procs = Procs(("App.exe", 100, 1, 100));
        for (int day = 0; day < 45; day += 3) Watch(ledger, Day0.AddDays(day), 2, procs); // every third day, 15 days in all
        var last = Day0.AddDays(42).AddMinutes(2);
        Assert.Equal(10, ledger.Report(last).DaysWatched);
        Assert.Equal(0, ledger.Report(last.AddDays(60)).DaysWatched);
    }

    [Fact]
    public void Baselines_are_capped_and_the_least_recently_seen_make_way()
    {
        var crowd = Procs([.. Enumerable.Range(0, 450).Select(i => ($"p{i:000}.exe", 100.0, 0.1, 100))]);
        var ledger = Watched(crowd, days: 3, minutesADay: 25);
        var at = Watch(ledger, Day0.AddDays(3), 2, crowd);
        // All 450 run at once, so the first 400 keep their places and the rest go without.
        Assert.Equal(Ledger.MaxBaselines, ledger.Report(at).ProgramsKnown);

        // Fifty new programs while the others are gone: each takes the place of one not seen for longest.
        var newcomers = Procs([.. Enumerable.Range(0, 50).Select(i => ($"new{i}.exe", 100.0, 0.1, 100))]);
        at = Watch(ledger, at.AddMinutes(1), 3, newcomers);
        Assert.Equal(Ledger.MaxBaselines - 50, ledger.Report(at).ProgramsKnown);
    }

    [Fact]
    public void Watching_300_processes_every_second_for_an_hour_costs_next_to_nothing()
    {
        var names = Enumerable.Range(0, 120).Select(i => $"program{i}.exe").ToArray();
        var processes = new List<ProcessInfo>();
        for (int i = 0; i < 300; i++)
            processes.Add(new ProcessInfo { Pid = 4 * i, Name = i < 5 ? "System" : names[i % names.Length], PrivateBytes = (50L + i) << 20, CpuPercent = 0.1, Handles = 300 + i });

        var ledger = Watched(processes, days: 3, minutesADay: 30); // with usual ranges in place, so every check runs
        var start = Day0.AddDays(3);
        for (int second = 0; second < 120; second++) ledger.ObserveUsage(processes, 1, start.AddSeconds(second));

        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var clock = Stopwatch.StartNew();
        for (int second = 120; second < 3720; second++) ledger.ObserveUsage(processes, 1, start.AddSeconds(second));
        clock.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // 1,080,000 process readings. On the development PC: 56 ms in a debug build and 40 bytes allocated. The bounds are
        // loose because a game may be running beside the tests; one small object per reading would be 26 MB.
        Assert.True(clock.ElapsedMilliseconds < 3000, $"took {clock.ElapsedMilliseconds} ms");
        Assert.True(allocated < 256 * 1024, $"allocated {allocated} bytes");
        Assert.Equal(120, ledger.Report(start.AddHours(1)).ProgramsKnown);
    }
}
