using System.IO;
using System.Text.Json;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>A folder of its own under the temp folder, gone when the test ends. The real data folder is never touched.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pctuner-tests-" + Guid.NewGuid().ToString("N"));

    public TempFolder() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>The file that must survive crashes, hand edits and builds that do not know its layout.</summary>
public class StoreTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class Doc
    {
        public string Name { get; set; } = "";
        public int Count { get; set; }
        public OffenceKind Kind { get; set; }
        public List<string> Items { get; set; } = [];
        public double Value { get; set; }
        public DateTimeOffset When { get; set; }
    }

    private sealed class OldDoc
    {
        public string Title { get; set; } = "";
    }

    private static string[] Aside(TempFolder folder, string name = "doc.json") => Directory.GetFiles(folder.Path, name + ".damaged-*");

    [Fact]
    public void What_is_saved_comes_back_whatever_characters_it_holds()
    {
        using var folder = new TempFolder();
        var doc = new Doc
        {
            Name = "Café \"quoted\" 'apostrophe' “curly” 日本語 \\back <tag> & 😀 \u0001 line\nbreak",
            Count = 7, Kind = OffenceKind.HandleLeak, Items = ["a'b", "c\"d", "é"], Value = 0.1 + 0.2,
        };

        var file = new SafeFile<Doc>(folder.File("doc.json"), 1);
        Assert.Null(file.Load());
        Assert.Equal(LoadOutcome.Missing, file.LastLoad);
        Assert.True(file.Save(doc, Noon));

        // The checksum is of the data's own text, which is written a second time inside the envelope. If the
        // second writing escaped a character differently, every such file would read as damaged.
        var back = new SafeFile<Doc>(folder.File("doc.json"), 1);
        var read = back.Load();
        Assert.Equal(LoadOutcome.Read, back.LastLoad);
        Assert.Equal(JsonSerializer.Serialize(doc), JsonSerializer.Serialize(read));
        Assert.Empty(Aside(folder));

        // And again through a second save, which is when the previous copy appears.
        Assert.True(back.Save(read!, Noon));
        Assert.True(File.Exists(folder.File("doc.json.bak")));
        Assert.Equal(JsonSerializer.Serialize(doc), JsonSerializer.Serialize(new SafeFile<Doc>(folder.File("doc.json"), 1).Load()));
    }

    [Theory]
    [InlineData("", FileShare.Read)]
    [InlineData(".bak", FileShare.Read)]
    [InlineData(".bak", FileShare.ReadWrite | FileShare.Delete)]
    public void A_save_waits_out_a_program_that_has_the_file_open_for_a_moment(string which, FileShare share)
    {
        // A virus scanner or the search indexer opens a file just after it is written. Windows then refuses the
        // swap, and a save that gave up at once was lost: seen as a history test that failed now and then on a
        // busy PC (205 saves in a row, each leaving a fresh backup for a scanner to pick up).
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        var file = new SafeFile<Doc>(path, 1);
        Assert.True(file.Save(new Doc { Count = 1 }, Noon));
        Assert.True(file.Save(new Doc { Count = 2 }, Noon));

        var held = new FileStream(path + which, FileMode.Open, FileAccess.Read, share);
        var waits = new List<int>();
        file.Wait = milliseconds =>
        {
            waits.Add(milliseconds);
            if (waits.Count == 2) held.Dispose(); // the other program lets go
        };
        try
        {
            Assert.True(file.Save(new Doc { Count = 3 }, Noon));
        }
        finally
        {
            held.Dispose();
        }
        Assert.Equal([10, 20], waits);
        Assert.Equal(3, new SafeFile<Doc>(path, 1).Load()!.Count);
        Assert.False(File.Exists(path + ".new"));
    }

    [Fact]
    public void A_save_does_not_wait_for_what_will_not_pass()
    {
        // A file marked read-only stays so: waiting a third of a second on every save, for stores that save
        // once a second, would cost far more than the save that fails.
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        var file = new SafeFile<Doc>(path, 1);
        Assert.True(file.Save(new Doc { Count = 1 }, Noon));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        int waits = 0;
        file.Wait = _ => waits++;
        try
        {
            Assert.False(file.Save(new Doc { Count = 2 }, Noon));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
        Assert.Equal(0, waits);
        Assert.Equal(1, new SafeFile<Doc>(path, 1).Load()!.Count);
    }

    [Fact]
    public void A_save_gives_up_on_a_file_that_stays_held_and_the_old_copy_is_still_there()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        var file = new SafeFile<Doc>(path, 1);
        Assert.True(file.Save(new Doc { Count = 1 }, Noon));

        int waited = 0;
        file.Wait = milliseconds => waited += milliseconds;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.False(file.Save(new Doc { Count = 2 }, Noon));
        Assert.Equal(310, waited); // 10 + 20 + 40 + 80 + 160: about a third of a second, then it is reported
        Assert.Equal(1, new SafeFile<Doc>(path, 1).Load()!.Count);
        Assert.True(file.Save(new Doc { Count = 3 }, Noon)); // and the next save is not in the way of itself
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-5)]
    [InlineData(5.5)]
    public void A_time_in_any_time_zone_comes_back(double offsetHours)
    {
        // East of Greenwich the offset is written with a plus sign, which JSON writers disagree about escaping.
        // Every file holding such a time used to fail its own checksum and be set aside as damaged.
        using var folder = new TempFolder();
        var when = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(offsetHours));
        Assert.True(new SafeFile<Doc>(folder.File("doc.json"), 1).Save(new Doc { Name = "1+1", When = when, Items = ["a+b"] }, when));

        var file = new SafeFile<Doc>(folder.File("doc.json"), 1);
        var doc = file.Load();
        Assert.Equal(LoadOutcome.Read, file.LastLoad);
        Assert.Equal((when, when.Offset, "1+1", "a+b"), (doc!.When, doc.When.Offset, doc.Name, doc.Items[0]));
        Assert.Empty(Aside(folder));
    }

    [Fact]
    public void Enum_values_are_stored_as_words()
    {
        using var folder = new TempFolder();
        new SafeFile<Doc>(folder.File("doc.json"), 1).Save(new Doc { Kind = OffenceKind.MemoryLeak }, Noon);
        string text = File.ReadAllText(folder.File("doc.json"));
        Assert.Contains("\"kind\":\"memoryLeak\"", text);
        Assert.Contains("\"schema\":1", text);
    }

    [Fact]
    public void A_file_cut_short_falls_back_to_the_previous_copy()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        var file = new SafeFile<Doc>(path, 1);
        file.Save(new Doc { Name = "first" }, Noon);
        file.Save(new Doc { Name = "second" }, Noon);

        byte[] whole = File.ReadAllBytes(path);
        File.WriteAllBytes(path, whole[..(whole.Length / 2)]); // the power went part-way through a write

        var again = new SafeFile<Doc>(path, 1);
        Assert.Equal("first", again.Load()?.Name);
        Assert.Equal(LoadOutcome.FromBackup, again.LastLoad);
        Assert.False(File.Exists(path));
        Assert.Equal(whole.Length / 2, new FileInfo(Assert.Single(Aside(folder))).Length); // set aside, not deleted

        // Saving afterwards puts a good file back.
        Assert.True(again.Save(new Doc { Name = "third" }, Noon));
        Assert.Equal("third", new SafeFile<Doc>(path, 1).Load()?.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"schema\":1,\"sha256\":\"00\",\"data\":null}")]
    [InlineData("{\"schema\":\"one\",\"data\":{}}")]
    [InlineData("\0\0\0\0\0\0\0\0")]
    public void Rubbish_is_set_aside_and_nothing_is_loaded(string content)
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        File.WriteAllText(path, content);

        var file = new SafeFile<Doc>(path, 1);
        Assert.Null(file.Load());
        Assert.Equal(LoadOutcome.Damaged, file.LastLoad);
        Assert.False(File.Exists(path));
        Assert.Single(Aside(folder));
        Assert.True(file.Save(new Doc { Name = "fresh" }, Noon));
        Assert.Equal("fresh", new SafeFile<Doc>(path, 1).Load()?.Name);
    }

    [Fact]
    public void One_changed_character_in_the_data_is_caught()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<Doc>(path, 1).Save(new Doc { Name = "x", Count = 5 }, Noon);

        string text = File.ReadAllText(path);
        Assert.Contains("\"count\":5", text);
        File.WriteAllText(path, text.Replace("\"count\":5", "\"count\":6")); // still perfectly good JSON

        var file = new SafeFile<Doc>(path, 1);
        Assert.Null(file.Load());
        Assert.Equal(LoadOutcome.Damaged, file.LastLoad);
        Assert.Single(Aside(folder));
    }

    [Fact]
    public void When_the_previous_copy_is_damaged_too_both_are_set_aside()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        File.WriteAllText(path, "broken");
        File.WriteAllText(path + ".bak", "also broken");

        var file = new SafeFile<Doc>(path, 1);
        Assert.Null(file.Load());
        Assert.Single(Aside(folder));
        Assert.Single(Aside(folder, "doc.json.bak"));
    }

    [Fact]
    public void A_file_from_a_newer_build_is_left_exactly_as_it_is()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<Doc>(path, 2).Save(new Doc { Name = "from the future" }, Noon);
        byte[] before = File.ReadAllBytes(path);

        var file = new SafeFile<Doc>(path, 1);
        Assert.Null(file.Load());
        Assert.True(file.Newer);
        Assert.Equal(LoadOutcome.Newer, file.LastLoad);
        Assert.False(file.Save(new Doc { Name = "from the past" }, Noon));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Empty(Aside(folder));
        Assert.False(File.Exists(path + ".new"));

        // Even a caller that never loads cannot write over it.
        var careless = new SafeFile<Doc>(path, 1);
        Assert.False(careless.Save(new Doc { Name = "careless" }, Noon));
        Assert.True(careless.Newer);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void An_older_layout_is_brought_up_to_date_when_there_is_a_way()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<OldDoc>(path, 1).Save(new OldDoc { Title = "kept" }, Noon);

        int seenLayout = 0;
        var file = new SafeFile<Doc>(path, 2, (layout, data) =>
        {
            seenLayout = layout;
            return new Doc { Name = data.GetProperty("title").GetString()!, Count = 1 };
        });
        var doc = file.Load();
        Assert.Equal(("kept", 1, 1), (doc?.Name, doc?.Count, seenLayout));
        Assert.Equal(LoadOutcome.Migrated, file.LastLoad);
        Assert.Empty(Aside(folder));

        // Once saved it is the current layout and needs no more help.
        Assert.True(file.Save(doc!, Noon));
        var plain = new SafeFile<Doc>(path, 2);
        Assert.Equal("kept", plain.Load()?.Name);
        Assert.Equal(LoadOutcome.Read, plain.LastLoad);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void An_older_layout_with_no_way_forward_is_set_aside(int way)
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<OldDoc>(path, 1).Save(new OldDoc { Title = "old" }, Noon);

        // No migrate function, one that gives up, and one that trips over data it did not expect.
        var file = way switch
        {
            0 => new SafeFile<Doc>(path, 2),
            1 => new SafeFile<Doc>(path, 2, (_, _) => null),
            _ => new SafeFile<Doc>(path, 2, (_, data) => new Doc { Name = data.GetProperty("noSuchField").GetString()! }),
        };
        Assert.Null(file.Load());
        Assert.Equal(LoadOutcome.Damaged, file.LastLoad);
        Assert.Single(Aside(folder)); // still there to be looked at
        Assert.True(file.Save(new Doc { Name = "new" }, Noon));
    }

    [Fact]
    public void Only_the_newest_few_damaged_files_are_kept()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        for (int day = 1; day <= 6; day++) File.WriteAllText($"{path}.damaged-2020010{day}-000000", "old");
        File.WriteAllText(folder.File("other.json.damaged-20200101-000000"), "someone else's");
        File.WriteAllText(path, "broken today");

        Assert.Null(new SafeFile<Doc>(path, 1).Load());

        string[] kept = [.. Aside(folder).Select(p => Path.GetFileName(p)!).Order()];
        Assert.Equal(SafeFile<Doc>.KeepDamaged, kept.Length);
        Assert.Equal(["doc.json.damaged-20200105-000000", "doc.json.damaged-20200106-000000"], kept[..2]);
        Assert.Equal("broken today", File.ReadAllText(folder.File(kept[2])));
        Assert.True(File.Exists(folder.File("other.json.damaged-20200101-000000")));
    }

    [Fact]
    public void A_save_that_cannot_be_written_says_so_without_throwing()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.File("blocker"), "a file where a folder is wanted");

        var nowhere = new SafeFile<Doc>(Path.Combine(folder.File("blocker"), "doc.json"), 1);
        Assert.Null(nowhere.Load());
        Assert.False(nowhere.Save(new Doc(), Noon));

        Assert.False(new SafeFile<Doc>(folder.File("bad|name?.json"), 1).Save(new Doc(), Noon));

        // A number JSON has no way to write must not take the collector down either, nor harm the good file.
        var file = new SafeFile<Doc>(folder.File("doc.json"), 1);
        Assert.True(file.Save(new Doc { Name = "good" }, Noon));
        Assert.False(file.Save(new Doc { Name = "bad", Value = double.NaN }, Noon));
        Assert.Equal("good", new SafeFile<Doc>(folder.File("doc.json"), 1).Load()?.Name);
    }

    [Fact]
    public void A_locked_file_is_not_mistaken_for_a_damaged_one()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<Doc>(path, 1).Save(new Doc { Name = "busy" }, Noon);

        var file = new SafeFile<Doc>(path, 1);
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Null(file.Load());
            Assert.Equal(LoadOutcome.Unreadable, file.LastLoad);
        }
        Assert.Empty(Aside(folder));
        Assert.Equal("busy", file.Load()?.Name);
    }

    [Fact]
    public void A_file_too_large_to_be_ours_is_not_read_into_memory()
    {
        using var folder = new TempFolder();
        string path = folder.File("doc.json");
        new SafeFile<Doc>(path, 1).Save(new Doc { Name = new string('x', 5000) }, Noon);

        var file = new SafeFile<Doc>(path, 1, maxBytes: 1000);
        Assert.Null(file.Load());
        Assert.Equal(LoadOutcome.Damaged, file.LastLoad);
    }

    [Fact]
    public void The_data_folder_can_be_pointed_elsewhere_and_names_files_inside_it()
    {
        // Read only: the variable is never set here, because every test in the process would see it.
        string root = DataFolder.Root;
        Assert.True(Path.IsPathRooted(root));
        Assert.Equal(Path.Combine(root, "history", "x.jsonl"), DataFolder.PathOf("history", "x.jsonl"));
        Assert.Equal(Path.Combine(root, "ledger.json"), Ledger.DefaultPath);
    }

    // ---- the data folder override is input, and is checked ---------------------------------------------------

    [Theory]
    [InlineData(@"relative\folder")]
    [InlineData(@"folder")]
    [InlineData(@".\folder")]
    [InlineData(@"C:folder")]                       // relative to the current folder of drive C
    [InlineData(@"\folder")]                        // relative to the current drive
    [InlineData(@"\\server\share\pctuner")]         // a network share
    [InlineData(@"\\127.0.0.1\c$\pctuner")]
    [InlineData(@"\\?\C:\pctuner")]                 // device paths
    [InlineData(@"\\.\C:\pctuner")]
    [InlineData(@"\\?\UNC\server\share\pctuner")]
    [InlineData(@"//server/share/pctuner")]
    [InlineData(@"C:\data\..\Windows")]
    [InlineData(@"C:\data\.\pctuner")]
    [InlineData(@"C:\data\\pctuner")]
    [InlineData(@"C:\data\pctuner.")]
    [InlineData(@"C:\data\pctuner ")]
    [InlineData(@"C:\data\nul")]
    [InlineData(@"C:\data\COM1.txt\x")]
    [InlineData(@"C:\data\pctuner:stream")]
    [InlineData(@"C:\data\pc*tuner")]
    [InlineData("C:\\data\\pc\0tuner")]
    [InlineData(@"file:///C:/data")]
    public void A_data_folder_override_that_is_not_a_plain_local_path_is_refused(string chosen)
    {
        string root = DataFolder.Resolve(chosen, out string? problem);

        Assert.NotNull(problem);
        Assert.Equal(DataFolder.Default, root);
    }

    [Fact]
    public void A_data_folder_override_is_accepted_when_it_is_a_real_local_folder_of_this_account_or_not_there_yet()
    {
        using var temp = new TempFolder();
        string notYet = Path.Combine(temp.Path, "not", "yet");

        Assert.Equal(temp.Path, DataFolder.Resolve(temp.Path, out string? existing));
        Assert.Null(existing);
        Assert.Equal(temp.Path, DataFolder.Resolve(temp.Path + @"\", out _));           // a trailing separator is fine
        Assert.Equal(temp.Path, DataFolder.Resolve(temp.Path.Replace('\\', '/'), out _), ignoreCase: true);
        Assert.Equal(notYet, DataFolder.Resolve(notYet, out string? missing));
        Assert.Null(missing);
        Assert.False(Directory.Exists(notYet)); // looking creates nothing
    }

    [Fact]
    public void A_data_folder_override_that_is_a_file_a_junction_or_someone_elses_folder_is_refused()
    {
        using var temp = new TempFolder();
        string real = Path.Combine(temp.Path, "real");
        Directory.CreateDirectory(real);
        string link = Path.Combine(temp.Path, "link");
        Junction(link, real);
        File.WriteAllText(temp.File("a-file"), "x");

        Assert.Equal(DataFolder.Default, DataFolder.Resolve(temp.File("a-file"), out string? file));
        Assert.Contains("file", file);
        Assert.Equal(DataFolder.Default, DataFolder.Resolve(link, out string? junction));
        Assert.Contains("link", junction);
        Assert.Equal(DataFolder.Default, DataFolder.Resolve(Path.Combine(link, "inside"), out string? under)); // would be created through the link
        Assert.Contains("link", under);

        // The Windows folder belongs to Windows, not to whoever runs the tests.
        Assert.Equal(DataFolder.Default, DataFolder.Resolve(Environment.GetFolderPath(Environment.SpecialFolder.Windows), out string? windows));
        Assert.Contains("another account", windows);
    }

    [Fact]
    public void Resolving_the_data_folder_never_throws()
    {
        foreach (string odd in new[] { "", " ", ":", "C:", @"C:\", "\0", new string('a', 40_000), @"C:\" + new string('b', 40_000), "\uD800" })
        {
            string root = DataFolder.Resolve(odd, out _);
            Assert.True(Path.IsPathFullyQualified(root), odd.Length > 20 ? "a long one" : odd);
        }
    }

    // ---- links are never read through or written through -------------------------------------------------------

    /// <summary>A junction needs no special rights to create, which is also why it is the easy one to plant.</summary>
    private static void Junction(string link, string target)
    {
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        made.WaitForExit();
        Assert.True(made.ExitCode == 0 && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), "the junction could not be created");
    }

    /// <summary>False where Windows will not let this account create symbolic links (it needs Developer Mode or a privilege).</summary>
    private static bool TrySymlink(string link, string target)
    {
        try
        {
            File.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    [Fact]
    public void A_document_in_a_folder_that_is_really_a_junction_is_neither_read_nor_written()
    {
        using var temp = new TempFolder();
        string real = Path.Combine(temp.Path, "real");
        Directory.CreateDirectory(real);
        string link = Path.Combine(temp.Path, "link");
        Junction(link, real);

        // Nothing is created through the link.
        var through = new SafeFile<Doc>(Path.Combine(link, "doc.json"), 1);
        Assert.False(through.Save(new Doc { Name = "planted" }, Noon));
        Assert.Empty(Directory.GetFileSystemEntries(real));

        // And a good document on the other side is not read through it, nor moved, nor replaced.
        Assert.True(new SafeFile<Doc>(Path.Combine(real, "doc.json"), 1).Save(new Doc { Name = "theirs" }, Noon));
        byte[] before = File.ReadAllBytes(Path.Combine(real, "doc.json"));
        Assert.Null(through.Load());
        Assert.Equal(LoadOutcome.Unreadable, through.LastLoad);
        Assert.False(through.Save(new Doc { Name = "planted" }, Noon));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(real, "doc.json")));
        Assert.Equal(["doc.json"], Directory.GetFileSystemEntries(real).Select(Path.GetFileName));
    }

    [Fact]
    public void A_junction_where_the_document_or_its_working_copies_belong_stops_the_save()
    {
        using var temp = new TempFolder();
        string elsewhere = Path.Combine(temp.Path, "elsewhere");
        Directory.CreateDirectory(elsewhere);

        foreach (string suffix in new[] { "", ".new", ".bak" })
        {
            string path = temp.File("doc" + suffix + ".json");
            var file = new SafeFile<Doc>(path, 1);
            if (suffix != "") Assert.True(file.Save(new Doc { Name = "first" }, Noon));
            Junction(path + suffix, elsewhere);

            Assert.False(file.Save(new Doc { Name = "second" }, Noon));
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
            if (suffix != "") Assert.Equal("first", new SafeFile<Doc>(path, 1).Load()!.Name);
            else
            {
                Assert.Null(file.Load());
                Assert.Equal(LoadOutcome.Unreadable, file.LastLoad);
            }
            Assert.True(File.GetAttributes(path + suffix).HasFlag(FileAttributes.ReparsePoint)); // the link is left as found
        }
    }

    [Fact]
    public void A_symbolic_link_where_the_document_or_its_working_copies_belong_is_never_written_through()
    {
        using var temp = new TempFolder();
        string victim = temp.File("victim.txt");
        File.WriteAllText(victim, "do not touch");
        if (!TrySymlink(temp.File("probe.link"), victim)) return; // this account may not create symbolic links; see the junction tests

        foreach (string suffix in new[] { "", ".new", ".bak" })
        {
            string path = temp.File("doc" + suffix + ".json");
            var file = new SafeFile<Doc>(path, 1);
            if (suffix != "") Assert.True(file.Save(new Doc { Name = "first" }, Noon));
            File.CreateSymbolicLink(path + suffix, victim);

            Assert.False(file.Save(new Doc { Name = "second" }, Noon));
            Assert.Equal("do not touch", File.ReadAllText(victim));
            if (suffix != "") Assert.Equal("first", new SafeFile<Doc>(path, 1).Load()!.Name);
            else
            {
                // The link points at something that is not a document. It is not read, and not "set aside" either.
                Assert.Null(file.Load());
                Assert.Equal(LoadOutcome.Unreadable, file.LastLoad);
                Assert.Empty(Directory.GetFiles(temp.Path, "*.damaged-*"));
            }
            Assert.NotNull(new FileInfo(path + suffix).LinkTarget);
        }
        Assert.Equal("do not touch", File.ReadAllText(victim));
    }

    [Fact]
    public void A_backup_that_is_a_link_is_not_read_when_the_document_is_damaged()
    {
        using var temp = new TempFolder();
        string other = temp.File("other.json");
        Assert.True(new SafeFile<Doc>(other, 1).Save(new Doc { Name = "from another file" }, Noon));
        string path = temp.File("doc.json");
        File.WriteAllText(path, "{ broken");
        if (!TrySymlink(path + ".bak", other)) return;

        var file = new SafeFile<Doc>(path, 1);

        Assert.Null(file.Load()); // without the check this would be "from another file"
        Assert.Equal("from another file", new SafeFile<Doc>(other, 1).Load()!.Name);
    }

    [Fact]
    public void A_leftover_working_copy_from_a_save_that_was_cut_short_does_not_stop_the_next_save()
    {
        using var temp = new TempFolder();
        string path = temp.File("doc.json");
        File.WriteAllText(path + ".new", "half a docum");

        var file = new SafeFile<Doc>(path, 1);

        Assert.True(file.Save(new Doc { Name = "whole" }, Noon));
        Assert.Equal("whole", new SafeFile<Doc>(path, 1).Load()!.Name);
        Assert.False(File.Exists(path + ".new"));
    }

    [Fact]
    public void A_file_is_never_read_past_the_size_limit()
    {
        using var temp = new TempFolder();
        string path = temp.File("doc.json");
        Assert.True(new SafeFile<Doc>(path, 1).Save(new Doc { Name = new string('n', 5000) }, Noon));
        long size = new FileInfo(path).Length;

        Assert.NotNull(new SafeFile<Doc>(path, 1, maxBytes: size).Load());           // exactly at the limit: read
        var small = new SafeFile<Doc>(path, 1, maxBytes: size - 1);
        Assert.Null(small.Load());                                                    // one byte over: not read
        Assert.Equal(LoadOutcome.Damaged, small.LastLoad);
    }
}
