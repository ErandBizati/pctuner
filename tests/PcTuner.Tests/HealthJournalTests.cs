using System.IO;
using PcTuner.Core;
using PcTuner.Core.Health;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>The notebook's file, what it hands on, what it will not keep, and what it says was seen together.</summary>
public class HealthJournalTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-5));

    private readonly string _folder = Directory.CreateTempSubdirectory("pctuner-journal").FullName;
    private string File_ => Path.Combine(_folder, "health.json");

    public void Dispose() => Directory.Delete(_folder, true);

    private static Sighting Saw(string id, DateTimeOffset at, string detail = "d", int count = 1, bool note = false, string program = "", OffenceKind? offence = null) =>
        new(id, Severity.Warning, $"The {id} thing", detail, "advice", "test", at, count, note, program, offence);

    // --- which program ---

    [Fact]
    public void The_program_and_what_it_did_are_kept_through_the_notebook_and_its_file()
    {
        var first = new HealthJournal(File_);
        first.Add(Saw("crash:game.exe", Noon, program: @"C:\Users\sam\Games\game.exe", offence: OffenceKind.Crash));
        first.Add(Saw("gpu-reset", Noon));
        first.Save(Noon);

        foreach (var journal in new[] { first, new HealthJournal(File_) })
        {
            var crash = journal.Problems(Noon).Single(i => i.Id == "crash:game.exe");
            Assert.Equal(("game.exe", (OffenceKind?)OffenceKind.Crash), (crash.Program, crash.Offence)); // a file name, never a path
            var reset = journal.Problems(Noon).Single(i => i.Id == "gpu-reset");
            Assert.Equal(("", (OffenceKind?)null), (reset.Program, reset.Offence));
        }
    }

    // --- the file ---

    // What the build before this one wrote: no envelope, numbers for severities, and none of the newer values.
    private const string OldFile = """
        {
          "readUntil": { "System": "2026-12-01T11:59:58.1234567-05:00" },
          "issues": [
            { "id": "crash:game.exe", "severity": 1, "title": "game.exe crashed", "detail": "The fault was in driver.dll.", "advice": "Update it.",
              "source": "Application log", "firstSeen": "2026-11-28T09:00:00-05:00", "lastSeen": "2026-12-01T10:00:00-05:00", "count": 7,
              "recent": [ "2026-12-01T10:00:00-05:00", "2026-12-01T09:50:00-05:00", "2026-11-28T09:00:00-05:00" ], "near": "", "isNote": false },
            { "id": "displays", "severity": 0, "title": "The displays were rearranged", "detail": "x", "advice": "", "source": "displays",
              "firstSeen": "2026-12-01T09:57:00-05:00", "lastSeen": "2026-12-01T09:57:00-05:00", "count": 1, "recent": [ "2026-12-01T09:57:00-05:00" ], "near": "", "isNote": true }
          ]
        }
        """;

    [Fact]
    public void A_file_from_before_is_read_once_and_kept_as_the_backup()
    {
        File.WriteAllText(File_, OldFile);

        var journal = new HealthJournal(File_);
        var crash = Assert.Single(journal.Problems(Noon)); // the note is still a note
        Assert.Equal(("crash:game.exe", Severity.Warning, 7, "", (OffenceKind?)null), (crash.Id, crash.Severity, crash.Count, crash.Program, crash.Offence));
        Assert.Equal(2, crash.Occasions); // worked out from the times on record: two of the three were within the hour
        Assert.Equal(DateTimeOffset.Parse("2026-12-01T11:59:58.1234567-05:00"), journal.ReadUntil("System"));
        Assert.Equal(OldFile, File.ReadAllText(File_)); // reading changes nothing

        journal.Save(Noon); // with nothing new seen: the change of layout is itself worth saving
        Assert.Contains("\"sha256\"", File.ReadAllText(File_));
        Assert.Equal(OldFile, File.ReadAllText(File_ + ".bak")); // not deleted
        Assert.Empty(Directory.GetFiles(_folder, "*.damaged-*")); // and not mistaken for a damaged file

        var again = new HealthJournal(File_);
        Assert.Equal(7, Assert.Single(again.Problems(Noon)).Count);
        Assert.Equal(journal.ReadUntil("System"), again.ReadUntil("System"));
        // Nothing was lost on the way: the note from the old file is still there to place a new fault against.
        again.Add(Saw("popup", DateTimeOffset.Parse("2026-12-01T09:59:00-05:00")));
        Assert.Equal("2 min earlier: the displays were rearranged", again.Problems(Noon).Single(i => i.Id == "popup").Near);
    }

    [Fact]
    public void An_old_backup_is_still_read_if_the_new_file_is_lost_straight_after()
    {
        File.WriteAllText(File_, OldFile);
        new HealthJournal(File_).Save(Noon);
        File.WriteAllText(File_, "{ cut off");

        Assert.Equal(7, Assert.Single(new HealthJournal(File_).Problems(Noon)).Count);
    }

    [Fact]
    public void The_notebook_is_saved_with_a_checksum_and_comes_back_whole()
    {
        var first = new HealthJournal(File_);
        var mark = Noon.AddTicks(1234567);
        first.Add(Saw("a", Noon, count: 3));
        first.MarkRead("System", mark);
        first.MarkRead(EventLogReader.Defender, mark.AddSeconds(1));
        first.Save(Noon);

        string text = File.ReadAllText(File_);
        Assert.Contains("\"schema\":1", text);
        Assert.Contains("\"sha256\"", text);

        var second = new HealthJournal(File_);
        var a = Assert.Single(second.Problems(Noon));
        Assert.Equal(("a", 3, Severity.Warning, 1), (a.Id, a.Count, a.Severity, a.Occasions));
        Assert.Equal(3, second.Days("a")[DateOnly.FromDateTime(Noon.Date)]);
        Assert.Equal(mark, second.ReadUntil("System")); // to the tick, or the last event would be counted again
        Assert.Equal(mark.AddSeconds(1), second.ReadUntil(EventLogReader.Defender));

        // Nothing changed, nothing written.
        var stamp = File.GetLastWriteTimeUtc(File_);
        second.Save(Noon.AddMinutes(1));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(File_));
    }

    [Fact]
    public void A_damaged_file_falls_back_to_the_copy_before_it_and_is_set_aside()
    {
        var journal = new HealthJournal(File_);
        journal.Add(Saw("a", Noon));
        journal.Save(Noon);
        journal.Add(Saw("b", Noon.AddMinutes(1)));
        journal.Save(Noon.AddMinutes(1)); // the first save is now health.json.bak

        // A hand edit: still JSON, but no longer what the checksum was taken of.
        File.WriteAllText(File_, File.ReadAllText(File_).Replace("The b thing", "The c thing"));
        var back = new HealthJournal(File_);
        Assert.Equal("a", Assert.Single(back.Problems(Noon)).Id);
        Assert.Single(Directory.GetFiles(_folder, "health.json.damaged-*")); // moved aside, not deleted

        // With no copy to fall back to, it starts afresh and carries on saving.
        string alone = Path.Combine(_folder, "alone.json");
        File.WriteAllText(alone, "{ not json");
        var fresh = new HealthJournal(alone);
        Assert.Empty(fresh.Problems(Noon));
        fresh.Add(Saw("x", Noon));
        fresh.Save(Noon);
        Assert.Equal("x", Assert.Single(new HealthJournal(alone).Problems(Noon)).Id);
    }

    [Fact]
    public void A_file_from_a_newer_build_is_left_exactly_as_it_is()
    {
        const string newer = """{"schema":99,"savedAt":"2027-01-01T00:00:00+00:00","sha256":"00","data":{"somethingNew":true}}""";
        File.WriteAllText(File_, newer);
        var journal = new HealthJournal(File_);
        journal.Add(Saw("a", Noon));
        journal.Save(Noon);
        Assert.Equal(newer, File.ReadAllText(File_));
        Assert.Equal("a", Assert.Single(journal.Problems(Noon)).Id); // it still works, in memory
    }

    // --- telling the ledger ---

    [Fact]
    public void Every_real_sighting_is_announced_and_changes_and_standing_conditions_are_not()
    {
        var journal = new HealthJournal();
        var told = new List<Sighting>();
        journal.Added += told.Add;

        journal.Add(Saw("crash:game.exe", Noon, detail: "Reported by sam@example.com in C:\\Users\\sam\\Games", program: "\"D:\\Games\\game.exe\"", offence: OffenceKind.Crash));
        journal.Add(Saw("displays", Noon, note: true));               // a change, not a fault
        journal.Add(Saw("service-stopped:x", Noon, count: 0));        // still stopped: not stopping again
        journal.Add(Saw("crash:game.exe", Noon.AddMinutes(-30)));     // an older one read later still happened

        Assert.Equal(["crash:game.exe", "crash:game.exe"], told.Select(s => s.Id));
        Assert.Equal(("game.exe", (OffenceKind?)OffenceKind.Crash, Noon), (told[0].Program, told[0].Offence, told[0].At));
        Assert.Equal("Reported by (account) in (user folder)\\Games", told[0].Detail); // already clean when handed over
    }

    [Fact]
    public void A_listener_that_fails_breaks_neither_the_notebook_nor_the_other_listeners()
    {
        var journal = new HealthJournal(File_);
        int heard = 0;
        journal.Added += _ => throw new InvalidOperationException("the ledger is broken");
        journal.Added += _ => heard++;

        journal.Add(Saw("a", Noon));
        journal.Add(Saw("a", Noon.AddHours(2)));
        journal.Save(Noon.AddHours(2));

        Assert.Equal(2, heard);
        Assert.Equal(2, Assert.Single(new HealthJournal(File_).Problems(Noon)).Count);
    }

    [Fact]
    public void Listeners_are_told_outside_the_lock()
    {
        var journal = new HealthJournal();
        bool free = false;
        // Another thread can use the notebook while the listener is still running. Told inside the lock, it could not.
        journal.Added += s => free = Task.Run(() => journal.Has(s.Id)).Wait(TimeSpan.FromSeconds(5));
        journal.Add(Saw("a", Noon));
        Assert.True(free);
    }

    // --- what is not kept ---

    [Theory]
    [InlineData(@"C:\Users\Sam Lee\AppData\Local\App\x.dll could not be loaded", @"(user folder)\AppData\Local\App\x.dll could not be loaded")]
    [InlineData(@"saved to D:\users\sam and closed", "saved to (user folder) and closed")]
    [InlineData(@"User: SAM-3700X\sam started it", "User: (account) started it")]
    [InlineData("the computer SAM-3700X restarted", "the computer (this PC) restarted")]
    [InlineData("requested by sam.", "requested by (account).")]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001 was denied", "(account) was denied")]
    [InlineData("sam@example.com/session", "(account)/session")]
    // Shapes that look like an account and are not, and words that only contain the name:
    [InlineData(@"\Device\Harddisk1\DR1", @"\Device\Harddisk1\DR1")]
    [InlineData(@"USB\VID_046D&PID_C52B", @"USB\VID_046D&PID_C52B")]
    [InlineData(@"NT AUTHORITY\SYSTEM", @"NT AUTHORITY\SYSTEM")]
    [InlineData("the same samples, S-1-5-18", "the same samples, S-1-5-18")]
    [InlineData("sam.exe crashed in Sam.dll", "sam.exe crashed in Sam.dll")]
    [InlineData("", "")]
    public void Account_and_pc_names_are_taken_out(string text, string expected) =>
        Assert.Equal(expected, HealthJournal.Scrub(text, "sam", "SAM-3700X"));

    [Fact]
    public void This_pcs_own_names_are_taken_out_of_what_is_kept()
    {
        string user = Environment.UserName, pc = Environment.MachineName;
        var journal = new HealthJournal();
        journal.Add(Saw("a", Noon, detail: $@"User: {pc}\{user} at C:\Users\{user}\Desktop"));
        string kept = journal.Problems(Noon)[0].Detail;
        Assert.Equal(@"User: (account) at (user folder)\Desktop", kept);
        // Very short names are left alone: taking "pc" or "me" out of every sentence would wreck it.
        Assert.Equal("me and pc", HealthJournal.Scrub("me and pc", "me", "pc"));
    }

    // --- seen together ---

    private static void Rearranged(HealthJournal journal, DateTimeOffset at) =>
        journal.Add(new Sighting("displays", Severity.Info, "The displays were rearranged", "x", "", "displays", at, IsNote: true));

    [Fact]
    public void Two_things_seen_close_together_three_times_or_more_are_said_to_have_been()
    {
        var journal = new HealthJournal();
        for (int day = 0; day < 4; day++)
        {
            Rearranged(journal, Noon.AddDays(day).AddMinutes(-3));
            journal.Add(Saw("popup", Noon.AddDays(day)));
            string near = journal.Problems(Noon.AddDays(day))[0].Near;
            // Twice could be chance. And it is still worded as order in time, not as a cause.
            Assert.Equal(day < 2 ? "3 min earlier: the displays were rearranged" : $"3 min earlier: the displays were rearranged (seen together {day + 1} times)", near);
        }
    }

    [Fact]
    public void It_does_not_matter_which_log_was_read_first()
    {
        // The System log is read to its end before the Application log is begun.
        var journal = new HealthJournal();
        for (int day = 0; day < 3; day++) journal.Add(Saw("gpu-reset", Noon.AddDays(day).AddMinutes(-2)));
        for (int day = 0; day < 3; day++) journal.Add(Saw("crash:game.exe", Noon.AddDays(day)));
        Assert.EndsWith("(seen together 3 times)", journal.Problems(Noon.AddDays(2)).Single(i => i.Id == "crash:game.exe").Near);
    }

    [Fact]
    public void A_burst_is_one_occasion()
    {
        var journal = new HealthJournal();
        journal.Add(Saw("gpu-reset", Noon));
        for (int i = 1; i <= 20; i++) journal.Add(Saw("crash:game.exe", Noon.AddSeconds(i * 10)));
        var crash = journal.Problems(Noon).Single(i => i.Id == "crash:game.exe");
        Assert.Equal((20, 1), (crash.Count, crash.Occasions));
        Assert.Equal("3 min earlier: the gpu-reset thing", crash.Near);
    }

    [Fact]
    public void Something_that_is_there_all_the_time_is_not_seen_together_with_everything()
    {
        var journal = new HealthJournal();
        // A leak reported every quarter of an hour for four days, a service that stays stopped, and a crash a day.
        for (int quarter = 0; quarter < 4 * 96; quarter++)
        {
            var at = Noon.AddMinutes(15 * quarter);
            journal.Add(Saw("leak-memory:sensor.exe", at));
            journal.Add(Saw("service-stopped:x", at, count: quarter == 0 ? 1 : 0));
            if (quarter % 96 == 50) journal.Add(Saw("crash:game.exe", at.AddMinutes(2)));
        }
        var crash = journal.Problems(Noon.AddDays(4)).Single(i => i.Id == "crash:game.exe");
        Assert.Equal(4, crash.Occasions);
        Assert.Contains("earlier", crash.Near);
        Assert.DoesNotContain("seen together", crash.Near);

        // Nor is something common said to go with something it meets only now and then.
        var other = new HealthJournal();
        for (int day = 0; day < 12; day++)
        {
            other.Add(Saw("crash:game.exe", Noon.AddDays(day)));
            if (day % 4 == 0) Rearranged(other, Noon.AddDays(day).AddMinutes(-1));
        }
        other.Add(Saw("crash:game.exe", Noon.AddDays(12)));
        Rearranged(other, Noon.AddDays(12).AddMinutes(-1));
        other.Add(Saw("crash:game.exe", Noon.AddDays(12).AddMinutes(1)));
        // The displays were rearranged four times and a crash followed each time: that is worth saying,
        // even though the game also crashes without it.
        Assert.EndsWith("(seen together 4 times)", other.Problems(Noon.AddDays(12))[0].Near);
    }

    [Fact]
    public void What_was_seen_together_survives_a_restart_and_is_forgotten_with_its_issues()
    {
        var first = new HealthJournal(File_);
        for (int day = 0; day < 3; day++)
        {
            Rearranged(first, Noon.AddDays(day).AddMinutes(-3));
            first.Add(Saw("popup", Noon.AddDays(day)));
        }
        first.Save(Noon.AddDays(2));

        var second = new HealthJournal(File_);
        Assert.Equal(1, second.PairsFollowed);
        Rearranged(second, Noon.AddDays(3).AddMinutes(-3));
        second.Add(Saw("popup", Noon.AddDays(3)));
        Assert.EndsWith("(seen together 4 times)", second.Problems(Noon.AddDays(3))[0].Near);

        second.Save(Noon.AddDays(3) + HealthJournal.Keep + TimeSpan.FromDays(1));
        Assert.Equal(0, second.PairsFollowed);
    }

    [Fact]
    public void The_bookkeeping_for_seen_together_has_a_ceiling()
    {
        var journal = new HealthJournal();
        for (int i = 0; i < HealthJournal.MaxPairs + 60; i++)
        {
            var at = Noon.AddMinutes(20 * i);
            journal.Add(Saw($"first {i}", at));
            journal.Add(Saw($"second {i}", at.AddMinutes(1)));
        }
        Assert.Equal(HealthJournal.MaxPairs, journal.PairsFollowed);

        // The newest are the ones kept.
        int last = HealthJournal.MaxPairs + 59;
        for (int again = 1; again <= 2; again++)
        {
            journal.Add(Saw($"first {last}", Noon.AddMinutes(20 * last).AddHours(3 * again)));
            journal.Add(Saw($"second {last}", Noon.AddMinutes(20 * last).AddHours(3 * again).AddMinutes(1)));
        }
        Assert.Equal(HealthJournal.MaxPairs, journal.PairsFollowed);
        Assert.EndsWith("(seen together 3 times)", journal.Problems(Noon).Single(i => i.Id == $"second {last}").Near);
    }
}
