using System.IO;
using PcTuner.Core.Fixes;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

public sealed class FixJournalTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "pctuner-fix-tests", Guid.NewGuid().ToString("N"));
    private string JournalPath => Path.Combine(_folder, "fixes.json");

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static JournalEntry Entry(int number, JournalState state = JournalState.Applied) => new()
    {
        Id = $"e{number}", FixId = "game-mode-on", Title = $"Entry {number}", Time = Now.AddMinutes(number), State = state,
        Steps =
        [
            new JournalStep
            {
                Kind = FixStepKind.UserRegistryValue, Key = @"Software\Microsoft\GameBar", Name = "AutoGameModeEnabled",
                Before = SettingValue.Missing, After = SettingValue.Dword(1), Outcome = StepOutcome.Written,
            },
            new JournalStep
            {
                Kind = FixStepKind.PowerScheme, Before = SettingValue.Scheme(PowerSchemes.PowerSaver),
                After = SettingValue.Scheme(PowerSchemes.Balanced), Outcome = StepOutcome.Written,
            },
        ],
    };

    [Fact]
    public void An_entry_survives_a_restart_with_every_field_and_typed_values()
    {
        var first = new FixJournal(JournalPath);
        var entry = Entry(1);
        entry.UndoneAt = Now.AddHours(1);
        entry.Note = "a note";
        Assert.True(first.Add(entry, Now));

        var read = Assert.Single(new FixJournal(JournalPath).Entries);

        Assert.Equal("e1", read.Id);
        Assert.Equal("game-mode-on", read.FixId);
        Assert.Equal("Entry 1", read.Title);
        Assert.Equal(Now.AddMinutes(1), read.Time);
        Assert.Equal(JournalState.Applied, read.State);
        Assert.Equal(Now.AddHours(1), read.UndoneAt);
        Assert.Equal("a note", read.Note);
        Assert.Equal(2, read.Steps.Count);
        Assert.Equal(SettingValue.Missing, read.Steps[0].Before); // "did not exist" is kept as such
        Assert.Equal(SettingValue.Dword(1), read.Steps[0].After);
        Assert.Equal(1u, read.Steps[0].After.AsDword);
        Assert.Equal(PowerSchemes.PowerSaver, read.Steps[1].Before.AsScheme);
        Assert.Equal(StepOutcome.Written, read.Steps[1].Outcome);
        Assert.Equal(@"HKCU\Software\Microsoft\GameBar\AutoGameModeEnabled", read.Steps[0].Location);
    }

    [Theory]
    [InlineData(5.5)]  // east of Greenwich: the "+" in the offset must not cost the journal
    [InlineData(0)]
    [InlineData(-5)]
    public void Times_in_any_time_zone_survive_a_restart(double offsetHours)
    {
        var time = new DateTimeOffset(2026, 12, 14, 9, 30, 15, 123, TimeSpan.FromHours(offsetHours));
        var entry = Entry(1);
        entry.Time = time;
        entry.UndoneAt = time.AddMinutes(5);
        entry.Note = "reads back as \"on\" instead of 1 -> it's <odd> & caf\u00e9";
        new FixJournal(JournalPath).Add(entry, time);

        var journal = new FixJournal(JournalPath);

        var read = Assert.Single(journal.Entries);
        Assert.Equal(time, read.Time);
        Assert.Equal(time.Offset, read.Time.Offset);
        Assert.Equal(time.AddMinutes(5), read.UndoneAt);
        Assert.Equal(entry.Note, read.Note);
        Assert.Empty(Directory.GetFiles(_folder, "*.damaged-*"));
    }

    [Fact]
    public void The_file_is_written_at_the_given_path_with_schema_one_and_newest_first()
    {
        var journal = new FixJournal(JournalPath);
        journal.Add(Entry(1), Now);
        journal.Add(Entry(2), Now);

        Assert.Equal(JournalPath, journal.Path);
        Assert.Contains("\"schema\":1", File.ReadAllText(JournalPath));
        Assert.Equal(["e2", "e1"], journal.Entries.Select(e => e.Id));
        Assert.Equal("e1", journal.Find("e1")?.Id);
        Assert.Null(journal.Find("nope"));
    }

    [Fact]
    public void A_pending_entry_found_at_start_becomes_interrupted_and_keeps_its_before_values()
    {
        var first = new FixJournal(JournalPath);
        first.Add(Entry(1), Now);
        first.Add(Entry(2, JournalState.Pending), Now); // as if the program died right after this save

        var second = new FixJournal(JournalPath, () => Now);

        var interrupted = Assert.Single(second.Interrupted);
        Assert.Equal("e2", interrupted.Id);
        Assert.Equal(SettingValue.Scheme(PowerSchemes.PowerSaver), interrupted.Steps[1].Before);
        Assert.NotEmpty(interrupted.Note);
        Assert.Equal(JournalState.Applied, second.Find("e1")!.State);
    }

    [Fact]
    public void Only_the_newest_200_are_kept_but_an_interrupted_entry_is_never_dropped()
    {
        var journal = new FixJournal(JournalPath);
        journal.Add(Entry(0, JournalState.Interrupted), Now);
        for (int i = 1; i <= FixJournal.Keep + 20; i++) journal.Add(Entry(i), Now);

        var kept = new FixJournal(JournalPath).Entries;

        Assert.Equal(FixJournal.Keep, kept.Count);
        Assert.Equal($"e{FixJournal.Keep + 20}", kept[0].Id);
        Assert.Contains(kept, e => e.Id == "e0");
        Assert.DoesNotContain(kept, e => e.Id == "e1");
    }

    [Fact]
    public void A_damaged_file_does_not_throw_and_is_set_aside_not_deleted()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(JournalPath, "{ this is not a journal");

        var journal = new FixJournal(JournalPath);

        Assert.Empty(journal.Entries);
        Assert.True(journal.CanSave);
        Assert.Single(Directory.GetFiles(_folder, "fixes.json.damaged-*"));
        Assert.True(journal.Add(Entry(1), Now));
    }

    [Fact]
    public void A_newer_builds_file_is_left_alone_and_nothing_is_saved()
    {
        Directory.CreateDirectory(_folder);
        new SafeFile<Dictionary<string, string>>(JournalPath, schema: FixJournal.Schema + 1).Save(new() { ["k"] = "v" }, Now);
        byte[] before = File.ReadAllBytes(JournalPath);

        var journal = new FixJournal(JournalPath);

        Assert.True(journal.Newer);
        Assert.False(journal.CanSave);
        Assert.False(journal.Add(Entry(1), Now));
        Assert.Empty(journal.Entries);
        Assert.Equal(before, File.ReadAllBytes(JournalPath));
    }

    [Fact]
    public void An_entry_that_could_not_be_saved_is_not_kept_in_memory_either()
    {
        Directory.CreateDirectory(_folder);
        string blocker = Path.Combine(_folder, "in-the-way");
        File.WriteAllText(blocker, "not a folder");
        var journal = new FixJournal(Path.Combine(blocker, "fixes.json"));

        Assert.False(journal.Add(Entry(1), Now));
        Assert.Empty(journal.Entries);
    }
}
