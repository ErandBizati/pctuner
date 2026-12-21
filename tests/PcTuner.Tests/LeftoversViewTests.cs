using System.IO;
using System.Reflection;
using PcTuner.App;
using PcTuner.Core.Cleanup;

namespace PcTuner.Tests;

/// <summary>
/// The Leftovers section's separable logic: grouping and order, the words, the two-press state machine, the drive
/// map's PreviewPath/RemovePath on pretend sources, and the demo's pretend PC. Nothing real is removed; the one
/// test that uses the real Recycle Bin runs only with PCTUNER_TEST_RECYCLE=1, on a file it made itself.
/// </summary>
public sealed class LeftoversViewTests : IDisposable
{
    private static readonly string[] Banned = ["malicious", "virus", "junk", "bloat", "threat", "malware"];
    private static readonly DateTime LongAgo = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "pctuner-leftovers-view-tests", Guid.NewGuid().ToString("N"));

    public LeftoversViewTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Leftover Item(string title, string group, long? bytes = null, Confidence confidence = Confidence.Weak, bool lower = false) => new()
    {
        Kind = LeftoverKind.ProgramFolder, Title = title, Group = group, Path = @"C:\x\" + title, SizeBytes = bytes, SizeIsLowerBound = lower, Confidence = confidence,
    };

    // ---- grouping ---------------------------------------------------------------------------------------

    [Fact]
    public void Groups_follow_the_engines_order_and_leave_out_empty_ones()
    {
        var groups = LeftoverList.Group(
        [
            Item("a", LeftoverGroup.SavedData), Item("b", LeftoverGroup.ServicesAndTasks), Item("c", LeftoverGroup.ProgramFolders), Item("d", "Something new"),
        ]);
        Assert.Equal([LeftoverGroup.ProgramFolders, LeftoverGroup.ServicesAndTasks, LeftoverGroup.SavedData, "Something new"], groups.Select(g => g.Name));
    }

    [Fact]
    public void Within_a_group_clear_signs_come_first_then_the_largest_then_by_title()
    {
        var g = Assert.Single(LeftoverList.Group(
        [
            Item("small weak", LeftoverGroup.ProgramFolders, 10),
            Item("big weak", LeftoverGroup.ProgramFolders, 1000),
            Item("b strong", LeftoverGroup.ProgramFolders, null, Confidence.Strong),
            Item("a strong", LeftoverGroup.ProgramFolders, null, Confidence.Strong),
            Item("unsized weak", LeftoverGroup.ProgramFolders),
        ]));
        Assert.Equal(["a strong", "b strong", "big weak", "small weak", "unsized weak"], g.Items.Select(i => i.Title));
    }

    [Fact]
    public void A_group_adds_up_its_sizes_and_says_at_least_when_any_is_partial()
    {
        var g = Assert.Single(LeftoverList.Group([Item("a", LeftoverGroup.SavedData, 1 << 20), Item("b", LeftoverGroup.SavedData, 1 << 20, lower: true)]));
        Assert.Equal(2L << 20, g.Bytes);
        Assert.True(g.AnyLowerBound);
        Assert.True(g.FoldedByDefault);
        Assert.Equal("2 items  ·  at least 2.0 MB", LeftoverText.GroupSummary(g));
        var one = Assert.Single(LeftoverList.Group([Item("a", LeftoverGroup.BrokenEntries)]));
        Assert.False(one.FoldedByDefault);
        Assert.Equal("1 item", LeftoverText.GroupSummary(one));
    }

    [Fact]
    public void Only_saved_data_starts_folded()
    {
        foreach (string group in LeftoverGroup.All) Assert.Equal(group == LeftoverGroup.SavedData, LeftoverGroup.FoldedByDefault(group));
    }

    // ---- words ------------------------------------------------------------------------------------------

    [Fact]
    public void Every_outcome_has_its_own_heading()
    {
        var titles = Enum.GetValues<CleanupOutcome>().Select(o => LeftoverText.OutcomeTitle(o)).ToList();
        Assert.All(titles, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        Assert.Equal(titles.Count, titles.Distinct().Count());
        Assert.All(Enum.GetValues<CleanupOutcome>(), o => Assert.False(Enum.IsDefined(o) && LeftoverText.OutcomeTitle(o) == o.ToString(), $"{o} has no words"));
    }

    [Fact]
    public void Removed_permanently_says_why_and_never_says_recycle_bin_as_a_place_it_went()
    {
        string detail = LeftoverText.OutcomeDetail(CleanupOutcome.RemovedPermanently, "X was removed permanently.");
        Assert.StartsWith("Windows removed it permanently because you agreed to its question", detail);
        Assert.Contains("not in the Recycle Bin", detail);
        Assert.False(LeftoverText.Good(CleanupOutcome.RemovedPermanently));
        Assert.True(LeftoverText.Gone(CleanupOutcome.RemovedPermanently));
        Assert.True(LeftoverText.Gone(CleanupOutcome.Removed));
        Assert.False(LeftoverText.Gone(CleanupOutcome.PartlyRemoved));
        Assert.False(LeftoverText.Gone(CleanupOutcome.Busy));
        Assert.Contains("question", LeftoverText.OutcomeDetail(CleanupOutcome.Busy, "waiting"));
    }

    [Fact]
    public void Kinds_confidence_and_actions_are_said_in_words()
    {
        var kinds = Enum.GetValues<LeftoverKind>().Select(LeftoverText.Kind).ToList();
        Assert.All(kinds, k => Assert.False(string.IsNullOrWhiteSpace(k)));
        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        Assert.Equal("Running program", LeftoverText.Kind(LeftoverKind.Process));
        Assert.Equal("Clear signs", LeftoverText.Confidence(Confidence.Strong));
        Assert.Equal("Possible", LeftoverText.Confidence(Confidence.Weak));
        var admin = new Leftover { Kind = LeftoverKind.Service, Title = "s", Action = LeftoverAction.ManualStep, NeedsAdministrator = true, ManualStep = "sc.exe delete" };
        Assert.Equal("Administrator", LeftoverText.ActionShort(admin));
        Assert.Contains("administrator", LeftoverText.ActionLong(admin));
        Assert.Equal("", LeftoverText.FirstPress(admin));
        Assert.Equal("Move to Recycle Bin…", LeftoverText.FirstPress(admin with { Action = LeftoverAction.Recycle }));
        Assert.Equal("Remove this start-up entry…", LeftoverText.FirstPress(admin with { Action = LeftoverAction.RemoveRunValue }));
        Assert.Equal("at least 1.0 MB", LeftoverText.Size(Item("x", "", 1 << 20, lower: true)));
        Assert.Equal("", LeftoverText.Size(Item("x", "")));
    }

    [Fact]
    public void Installed_apps_is_offered_for_entries_and_for_steps_that_name_it()
    {
        Assert.True(LeftoverText.OffersInstalledApps(new Leftover { Kind = LeftoverKind.BrokenUninstallEntry, Title = "x" }));
        Assert.True(LeftoverText.OffersInstalledApps(new Leftover { Kind = LeftoverKind.ProgramFolder, Title = "x", ManualStep = "Uninstall it from Windows' Installed apps first." }));
        Assert.False(LeftoverText.OffersInstalledApps(new Leftover { Kind = LeftoverKind.Service, Title = "x", ManualStep = "sc.exe delete x" }));
    }

    [Fact]
    public void No_word_of_the_section_is_one_the_app_never_uses()
    {
        var texts = new List<string>();
        foreach (var field in typeof(LeftoverText).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.FieldType == typeof(string)))
            texts.Add((string)field.GetValue(null)!);
        foreach (var o in Enum.GetValues<CleanupOutcome>())
        {
            texts.Add(LeftoverText.OutcomeTitle(o));
            texts.Add(LeftoverText.OutcomeTitle(o, true));
            texts.Add(LeftoverText.OutcomeDetail(o, ""));
        }
        foreach (var k in Enum.GetValues<LeftoverKind>()) texts.Add(LeftoverText.Kind(k));
        foreach (var a in Enum.GetValues<LeftoverAction>())
            foreach (bool admin in new[] { true, false })
            {
                var x = new Leftover { Kind = LeftoverKind.ProgramFolder, Title = "x", Action = a, NeedsAdministrator = admin };
                texts.AddRange([LeftoverText.ActionShort(x), LeftoverText.ActionLong(x), LeftoverText.FirstPress(x)]);
            }
        foreach (var s in Enum.GetValues<CleanupState>()) texts.Add(LeftoverText.HistoryState(new CleanupEntry { State = s }));
        texts.Add(CleanupEngine.MapEvidence);

        // The demo's pretend PC, as the finder reads it.
        var demo = new DemoLeftovers(TimeSpan.Zero, Path.Combine(_temp, "demo.json"));
        var report = demo.FindLeftovers(CancellationToken.None);
        foreach (var item in report.Items) texts.AddRange([item.Title, item.ManualStep, .. item.Evidence]);
        texts.AddRange(report.Notes);

        foreach (string text in texts)
            foreach (string word in Banned)
                Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"\"{word}\" in: {text}");
    }

    [Fact]
    public void The_log_line_has_counts_and_no_paths_or_titles()
    {
        var demo = new DemoLeftovers(TimeSpan.Zero, Path.Combine(_temp, "demo.json"));
        var report = demo.FindLeftovers(CancellationToken.None);
        string line = LeftoverText.ForLog(LeftoverList.Group(report.Items), report);
        Assert.DoesNotContain("\\", line);
        Assert.DoesNotContain("Alex", line);
        foreach (var item in report.Items) Assert.DoesNotContain(item.Title, line);
        Assert.Contains($"{report.Items.Count} items", line);
    }

    // ---- the two presses --------------------------------------------------------------------------------

    private static CleanupPreview Allowed(string id) => new() { Allowed = true, ItemId = id, Title = id, Message = "ok", Outcome = CleanupOutcome.WouldRemove };

    [Fact]
    public void The_second_press_needs_an_allowed_preview_of_the_same_item()
    {
        var press = new TwoPress();
        Assert.False(press.BeginRemove());
        press.Show("a");
        Assert.True(press.BeginPreview("a"));
        Assert.False(press.BeginRemove()); // still looking
        Assert.False(press.Previewed("b", Allowed("b"))); // another item's answer
        Assert.True(press.Previewed("a", Allowed("a") with { Allowed = false, Outcome = CleanupOutcome.Refused }));
        Assert.False(press.CanRemove);
        Assert.False(press.BeginRemove());

        Assert.True(press.BeginPreview("a"));
        Assert.True(press.Previewed("a", Allowed("a")));
        Assert.True(press.CanRemove);
        Assert.True(press.BeginRemove());
        Assert.Equal(PressState.Removing, press.State);
        Assert.False(press.BeginRemove()); // no double press
    }

    [Fact]
    public void Nothing_else_starts_while_the_second_press_runs_and_its_answer_is_always_kept()
    {
        var press = new TwoPress();
        press.BeginPreview("a");
        press.Previewed("a", Allowed("a"));
        press.BeginRemove();
        Assert.True(press.Locked);
        Assert.False(press.Show("b"));
        Assert.False(press.BeginPreview("b"));
        press.Keep();
        Assert.Equal(PressState.Removing, press.State);
        press.Finished(new CleanupResult { Success = true, Outcome = CleanupOutcome.Removed, Message = "done" });
        Assert.Equal(PressState.Done, press.State);
        Assert.Equal("a", press.Key);
        Assert.True(press.Show("b"));
        Assert.Equal(PressState.Idle, press.State);
        Assert.Null(press.Result);
    }

    [Fact]
    public void Keep_it_or_picking_another_item_drops_a_preview_and_a_late_answer()
    {
        var press = new TwoPress();
        press.BeginPreview("a");
        press.Keep();
        Assert.Equal(PressState.Idle, press.State);
        Assert.False(press.Previewed("a", Allowed("a"))); // came back after "Keep it"
        Assert.False(press.CanRemove);

        press.BeginPreview("a");
        press.Previewed("a", Allowed("a"));
        Assert.True(press.Show("a")); // the same item again: kept
        Assert.True(press.CanRemove);
        Assert.True(press.Show("b"));
        Assert.False(press.CanRemove);
        Assert.Null(press.Preview);
    }

    // ---- PreviewPath / RemovePath ------------------------------------------------------------------------

    private static PretendSources Pc()
    {
        var pc = new PretendSources();
        pc.Files.DefaultWriteUtc = LongAgo;
        foreach (string folder in new[] { @"C:\Windows\System32", @"C:\Program Files", @"C:\ProgramData", @"C:\Users\pat\AppData\Local", @"C:\Users\pat\Documents", @"D:\Games", @"D:\Backups" })
            pc.Files.Folder(folder);
        return pc;
    }

    private CleanupEngine Engine(PretendSources pc, out PretendRemover remover, string? journal = null)
    {
        remover = new PretendRemover(pc.Files);
        return new CleanupEngine(pc.AsSources(), remover, new PretendRunValues(), new CleanupJournal(journal ?? Path.Combine(_temp, "cleanup.json")));
    }

    [Fact]
    public void A_file_from_the_map_is_moved_after_two_presses_and_logged_as_a_map_item()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Backups\photos-2024.zip", 20L << 30, LongAgo);
        string journal = Path.Combine(_temp, "map.json");
        var engine = Engine(pc, out var remover, journal);

        var preview = engine.PreviewPath(@"D:\Backups\photos-2024.zip");
        Assert.True(preview.Allowed, preview.Message);
        Assert.Equal(CleanupOutcome.WouldRemove, preview.Outcome);
        Assert.Contains("Recycle Bin", preview.Message);
        Assert.Equal(LongAgo, preview.LastChangeUtc);
        Assert.Empty(remover.Asked); // the first press writes nothing

        var result = engine.RemovePath(@"D:\Backups\photos-2024.zip");
        Assert.True(result.Success, result.Message);
        Assert.Equal(CleanupOutcome.Removed, result.Outcome);
        Assert.Equal([@"D:\Backups\photos-2024.zip"], remover.Recycled);
        var entry = Assert.Single(new CleanupJournal(journal).Entries);
        Assert.Equal(LeftoverKind.DriveMapItem, entry.Kind);
        Assert.Equal(CleanupState.Done, entry.State);
        Assert.Equal(@"D:\Backups\photos-2024.zip", entry.Path);
        Assert.Equal([CleanupEngine.MapEvidence], entry.Evidence);

        // Once moved, a second press needs a new preview.
        Assert.Equal(CleanupOutcome.NotPreviewed, engine.RemovePath(@"D:\Backups\photos-2024.zip").Outcome);
    }

    [Fact]
    public void A_folder_from_the_map_is_walked_and_sized_at_the_first_press()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Old mods").File(@"D:\Games\Old mods\a.pak", 3000).File(@"D:\Games\Old mods\b.pak", 4000);
        var engine = Engine(pc, out _);
        var preview = engine.PreviewPath(@"D:\Games\Old mods");
        Assert.True(preview.Allowed, preview.Message);
        Assert.Equal(2, preview.FileCount);
        Assert.Equal(7000, preview.SizeBytes);
        Assert.Equal(CleanupOutcome.Removed, engine.RemovePath(@"D:\Games\Old mods").Outcome);
    }

    [Fact]
    public void The_second_press_needs_a_preview_of_that_path()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Backups\a.bin", 10).File(@"D:\Backups\b.bin", 10);
        var engine = Engine(pc, out var remover);
        Assert.Equal(CleanupOutcome.NotPreviewed, engine.RemovePath(@"D:\Backups\a.bin").Outcome);
        engine.PreviewPath(@"D:\Backups\a.bin");
        Assert.Equal(CleanupOutcome.NotPreviewed, engine.RemovePath(@"D:\Backups\b.bin").Outcome);
        Assert.Empty(remover.Asked);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32", "part of Windows")]
    [InlineData(@"D:\", "root of a drive")]
    [InlineData(@"C:\Users\pat\Documents", "never the folder itself")]
    [InlineData(@"C:\Program Files\PcTuner", "PcTuner's own folder")]
    public void The_guard_refuses_at_the_first_press_and_nothing_is_offered(string path, string reason)
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Program Files\PcTuner");
        var preview = Engine(pc, out var remover).PreviewPath(path);
        Assert.False(preview.Allowed);
        Assert.Contains(reason, preview.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void Folders_shared_by_every_account_are_left_to_an_administrator()
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\ProgramData\Contoso").File(@"C:\ProgramData\Contoso\cache.bin", 100);
        var preview = Engine(pc, out _).PreviewPath(@"C:\ProgramData\Contoso");
        Assert.False(preview.Allowed);
        Assert.Equal(CleanupOutcome.ManualOnly, preview.Outcome);
        Assert.Contains("administrator", preview.Message);
    }

    [Fact]
    public void An_installed_programs_folder_or_one_holding_it_is_refused()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Contoso\Studio").File(@"D:\Games\Contoso\Studio\studio.exe", 100).File(@"D:\Games\Contoso\Studio\unins000.exe", 100);
        pc.AddProgram("Contoso Studio", "Contoso", @"D:\Games\Contoso\Studio", @"D:\Games\Contoso\Studio\unins000.exe");
        var engine = Engine(pc, out _);
        var inside = engine.PreviewPath(@"D:\Games\Contoso\Studio\studio.exe");
        Assert.False(inside.Allowed);
        Assert.Contains("Contoso Studio", inside.Message);
        Assert.False(engine.PreviewPath(@"D:\Games\Contoso").Allowed);
    }

    [Fact]
    public void A_folder_holding_a_link_or_too_large_to_walk_is_refused()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Linked").File(@"D:\Games\Linked\a.bin", 10).Folder(@"D:\Games\Linked\elsewhere", link: true);
        var engine = Engine(pc, out _);
        var linked = engine.PreviewPath(@"D:\Games\Linked");
        Assert.False(linked.Allowed);
        Assert.Contains("link", linked.Message);

        pc.Files.Folder(@"D:\Games\Huge").File(@"D:\Games\Huge\a.bin", 10).File(@"D:\Games\Huge\b.bin", 10);
        pc.Files.MeasureLimit = 1;
        Assert.Contains("could not look through", engine.PreviewPath(@"D:\Games\Huge").Message);
    }

    [Fact]
    public void A_program_that_starts_from_it_after_the_first_press_stops_the_second()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Tool").File(@"D:\Games\Tool\tool.exe", 10);
        var engine = Engine(pc, out var remover);
        Assert.True(engine.PreviewPath(@"D:\Games\Tool").Allowed);
        pc.Processes.Add(new RunningProcess(4242, "tool.exe", @"D:\Games\Tool\tool.exe"));
        var result = engine.RemovePath(@"D:\Games\Tool");
        Assert.Equal(CleanupOutcome.Refused, result.Outcome);
        Assert.Contains("process 4242", result.Message);
        Assert.Empty(remover.Asked);
    }

    // ---- what the map must never offer, on any drive ----------------------------------------------------

    [Theory]
    [InlineData(@"D:\WindowsApps", "Store or Xbox", false)]
    [InlineData(@"D:\WindowsApps\Contoso.Game_1.0.0.0_x64__abc", "Store or Xbox", false)]
    [InlineData(@"D:\WpSystem", "Store or Xbox", false)]
    [InlineData(@"D:\WpSystem\S-1-5-21\AppData\save.dat", "Store or Xbox", true)]
    [InlineData(@"D:\XboxGames", "Store or Xbox", false)]
    [InlineData(@"D:\XboxGames\Golf Game\Content\game.exe", "Store or Xbox", true)]
    [InlineData(@"D:\.GamingRoot", "Xbox", true)]
    [InlineData(@"D:\Program Files", "where programs are installed", false)]
    [InlineData(@"D:\Program Files\ModifiableWindowsApps", "where programs are installed", false)]
    [InlineData(@"D:\Program Files (x86)\Old Tool", "where programs are installed", false)]
    [InlineData(@"D:\ProgramData\Vendor", "shared by every account", false)]
    [InlineData(@"D:\Windows\System32", "Windows installation", false)]
    [InlineData(@"D:\Hyper-V", "Hyper-V", false)]
    [InlineData(@"D:\Hyper-V\Virtual Hard Disks\vm.vhdx", "Hyper-V", true)]
    [InlineData(@"D:\$Recycle.Bin\S-1-5-21", "Windows' own items", false)]
    [InlineData(@"D:\System Volume Information\x", "Windows' own items", false)]
    public void Store_games_programs_and_virtual_machines_at_the_top_of_any_drive_are_refused(string path, string reason, bool isFile)
    {
        var pc = Pc();
        pc.Files.File(isFile ? path : path + @"\a.bin", 10);
        var engine = Engine(pc, out var remover);
        var preview = engine.PreviewPath(path);
        Assert.False(preview.Allowed, preview.Message);
        Assert.Equal(CleanupOutcome.Refused, preview.Outcome);
        Assert.Contains(reason, preview.Message);
        Assert.Equal(CleanupOutcome.NotPreviewed, engine.RemovePath(path).Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void On_the_windows_drive_program_files_and_programdata_are_still_left_to_an_administrator()
    {
        var pc = Pc();
        pc.Files.File(@"C:\Program Files (x86)\Old Tool\tool.dll", 10).File(@"C:\ProgramData\Vendor\cache.bin", 10);
        var engine = Engine(pc, out _);
        Assert.Equal(CleanupOutcome.ManualOnly, engine.PreviewPath(@"C:\Program Files (x86)\Old Tool").Outcome);
        Assert.Equal(CleanupOutcome.ManualOnly, engine.PreviewPath(@"C:\ProgramData\Vendor").Outcome);
    }

    private static byte[] GamingRoot(params string[] folders)
    {
        var bytes = new List<byte>("RGBX"u8.ToArray()) { (byte)folders.Length, 0, 0, 0 };
        foreach (string f in folders) bytes.AddRange(System.Text.Encoding.Unicode.GetBytes(f + "\0"));
        return [.. bytes];
    }

    [Fact]
    public void The_games_folder_a_drives_GamingRoot_names_is_refused_and_the_rest_of_the_drive_is_not()
    {
        var pc = Pc();
        pc.Files.File(@"D:\.GamingRoot", 28).Contents[@"D:\.GamingRoot"] = GamingRoot("My Xbox Games");
        pc.Files.File(@"D:\My Xbox Games\Racer\Content\racer.exe", 10);
        pc.Files.Folder(@"D:\Games\Old mods").File(@"D:\Games\Old mods\a.pak", 10);
        var engine = Engine(pc, out _);
        var games = engine.PreviewPath(@"D:\My Xbox Games");
        Assert.False(games.Allowed);
        Assert.Contains("Xbox installs games in", games.Message);
        Assert.False(engine.PreviewPath(@"D:\My Xbox Games\Racer\Content\racer.exe").Allowed);
        // A .GamingRoot at the top of the drive does not make the whole drive a games folder.
        var other = engine.PreviewPath(@"D:\Games\Old mods");
        Assert.True(other.Allowed, other.Message);
    }

    [Theory]
    [InlineData("RGBX")]
    [InlineData("")]
    [InlineData("XXXX\u0001\0\0\0X\0b\0")]
    public void A_short_or_odd_GamingRoot_names_nothing(string text) =>
        Assert.Empty(PathGuard.GamingFolders(System.Text.Encoding.Latin1.GetBytes(text)));

    [Fact]
    public void A_GamingRoot_names_only_plain_folders_at_the_top()
    {
        Assert.Equal(["XboxGames", @"Games\Xbox"], PathGuard.GamingFolders(GamingRoot("XboxGames", @"Games\Xbox", @"..\Up", @"C:\Elsewhere", "")));
        Assert.Empty(PathGuard.GamingFolders(null));
    }

    [Fact]
    public void A_folder_holding_a_GamingRoot_below_the_top_and_everything_in_it_are_refused()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Games\Xbox\.GamingRoot", 28).File(@"D:\Games\Xbox\Racer\racer.exe", 10);
        var engine = Engine(pc, out _);
        Assert.Contains(".GamingRoot", engine.PreviewPath(@"D:\Games\Xbox").Message);
        Assert.Contains(".GamingRoot", engine.PreviewPath(@"D:\Games\Xbox\Racer").Message);
        var holder = engine.PreviewPath(@"D:\Games");
        Assert.False(holder.Allowed); // found by the walk
        Assert.Contains("Store or Xbox", holder.Message);
    }

    [Theory]
    [InlineData("AppxManifest.xml")]
    [InlineData("appxmanifest.xml")]
    [InlineData("MicrosoftGame.config")]
    public void A_folder_holding_a_store_or_xbox_install_anywhere_inside_is_refused(string marker)
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Store Racer\Content").File($@"D:\Games\Store Racer\Content\{marker}", 10).File(@"D:\Games\Store Racer\Content\Data\level.pak", 1000);
        var engine = Engine(pc, out var remover);
        var whole = engine.PreviewPath(@"D:\Games\Store Racer");
        Assert.False(whole.Allowed);
        Assert.Contains("installed Store or Xbox game", whole.Message);
        // Below the folder that holds it, the guard finds it on the way down.
        var part = engine.PreviewPath(@"D:\Games\Store Racer\Content\Data");
        Assert.False(part.Allowed);
        Assert.Contains(marker, part.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(engine.PreviewPath(@"D:\Games\Store Racer\Content\Data\level.pak").Allowed);
        Assert.Empty(remover.Asked);
    }

    [Theory]
    [InlineData("disk.vhd")]
    [InlineData("disk.vhdx")]
    [InlineData("disk_1234.avhdx")]
    [InlineData("1234.vmcx")]
    [InlineData("1234.vmrs")]
    [InlineData("1234.vmgs")]
    public void A_virtual_machines_disk_or_a_folder_holding_one_is_refused(string name)
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\VMs\Test VM\Virtual Hard Disks").File($@"D:\VMs\Test VM\Virtual Hard Disks\{name}", 40L << 30).File(@"D:\VMs\Test VM\notes.txt", 10);
        var engine = Engine(pc, out var remover);
        var folder = engine.PreviewPath(@"D:\VMs\Test VM");
        Assert.False(folder.Allowed);
        Assert.Contains("virtual machine's disk", folder.Message);
        var file = engine.PreviewPath($@"D:\VMs\Test VM\Virtual Hard Disks\{name}");
        Assert.False(file.Allowed);
        Assert.Contains("virtual machine's disk", file.Message);
        var notes = engine.PreviewPath(@"D:\VMs\Test VM\notes.txt"); // another file in the folder is a file like any other
        Assert.True(notes.Allowed, notes.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_folder_with_a_part_that_cannot_be_read_is_refused_not_measured_as_empty()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Mixed").File(@"D:\Games\Mixed\a.bin", 10).File(@"D:\Games\Mixed\Locked\b.bin", 10);
        pc.Files.Refused.Add(@"D:\Games\Mixed\Locked");
        var m = pc.Files.Measure(@"D:\Games\Mixed", DateTime.UtcNow.AddSeconds(5), CancellationToken.None);
        Assert.False(m.Complete);
        Assert.Equal(1, m.Refused);
        Assert.Equal(1, m.Files);
        var preview = Engine(pc, out _).PreviewPath(@"D:\Games\Mixed");
        Assert.False(preview.Allowed);
        Assert.Contains("would not let PcTuner read a folder", preview.Message);
    }

    [Fact]
    public void The_real_walk_counts_a_folder_it_may_not_read_and_says_it_is_incomplete()
    {
        // Only what the test makes: a folder, and one inside it whose listing is denied to this account.
        string root = Path.Combine(_temp, "walk");
        string locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(root, "a.txt"), "a");
        File.WriteAllText(Path.Combine(locked, "b.txt"), "b");
        File.WriteAllText(Path.Combine(root, "AppxManifest.xml"), "<x/>");
        File.WriteAllText(Path.Combine(locked, "..", "disk.vhdx"), "");
        var full = new WindowsFileFacts().Measure(root, DateTime.UtcNow.AddSeconds(10), CancellationToken.None);
        Assert.True(full.Complete);
        Assert.Equal(4, full.Files);
        Assert.Equal(1, full.StoreApps);
        Assert.Equal(1, full.VmFiles);

        var dir = new DirectoryInfo(locked);
        var security = dir.GetAccessControl();
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(me, System.Security.AccessControl.FileSystemRights.ListDirectory,
            System.Security.AccessControl.AccessControlType.Deny);
        security.AddAccessRule(deny);
        dir.SetAccessControl(security);
        try
        {
            var part = new WindowsFileFacts().Measure(root, DateTime.UtcNow.AddSeconds(10), CancellationToken.None);
            Assert.False(part.Complete);
            Assert.Equal(1, part.Refused);
            Assert.Equal(3, part.Files);
        }
        finally
        {
            security.RemoveAccessRule(deny);
            dir.SetAccessControl(security);
        }
    }

    [Fact]
    public void A_leftover_with_a_part_that_cannot_be_read_is_refused_too()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        string folder = @"C:\Users\pat\AppData\Local\Gone App";
        pc.AddFolder(folder, FolderArea.LocalAppData, bytes: 500, writeUtc: LongAgo);
        pc.Files.File(folder + @"\Locked\x.bin", 10, LongAgo);
        pc.Files.Refused.Add(folder + @"\Locked");
        var item = new Leftover { Kind = LeftoverKind.ProgramFolder, Title = "Gone App", Path = folder, Action = LeftoverAction.Recycle, Group = LeftoverGroup.SavedData };
        var preview = Engine(pc, out _).Preview(item);
        Assert.False(preview.Allowed);
        Assert.Contains("would not let PcTuner read", preview.Message);
    }

    [Fact]
    public void Something_that_points_into_a_map_item_stops_it_at_the_first_press()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Tools\Sync").File(@"D:\Tools\Sync\sync.exe", 10).File(@"D:\Tools\Other\other.exe", 10).File(@"D:\Tools\Tasks\job.exe", 10);
        pc.Services.Add(new ServiceEntry("SyncSvc", "Contoso Sync", @"""D:\Tools\Sync\sync.exe"" --service", true, "Automatic"));
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Other.lnk", ShortcutPlace.Desktop, @"D:\Tools\Other\other.exe"));
        pc.Tasks.Add(new TaskEntry(@"\Contoso\Nightly", true, [@"D:\Tools\Tasks\job.exe /run"]));
        var engine = Engine(pc, out var remover);
        var service = engine.PreviewPath(@"D:\Tools\Sync");
        Assert.False(service.Allowed);
        Assert.Contains("the service \"Contoso Sync\"", service.Message);
        Assert.Contains("the shortcut \"Other\"", engine.PreviewPath(@"D:\Tools\Other\other.exe").Message);
        Assert.Contains(@"the scheduled task \Contoso\Nightly", engine.PreviewPath(@"D:\Tools\Tasks").Message);
        Assert.Contains("Contoso Sync", engine.PreviewPath(@"D:\Tools").Message);

        // A reference that appears after the first press stops the second.
        pc.Files.Folder(@"D:\Games\Later").File(@"D:\Games\Later\later.exe", 10);
        var later = engine.PreviewPath(@"D:\Games\Later");
        Assert.True(later.Allowed, later.Message);
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "Later", @"D:\Games\Later\later.exe"));
        var result = engine.RemovePath(@"D:\Games\Later");
        Assert.Equal(CleanupOutcome.Refused, result.Outcome);
        Assert.Contains("the start-up entry \"Later\"", result.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_map_item_is_not_moved_when_the_references_cannot_be_read()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Tool").File(@"D:\Games\Tool\tool.exe", 10);
        pc.Broken.Add("tasks");
        var preview = Engine(pc, out _).PreviewPath(@"D:\Games\Tool");
        Assert.False(preview.Allowed);
        Assert.Contains("scheduled tasks could not be read", preview.Message);
    }

    [Fact]
    public void A_folder_that_grew_or_changed_after_the_first_press_is_not_moved()
    {
        var pc = Pc();
        pc.Files.Folder(@"D:\Games\Saves", LongAgo).File(@"D:\Games\Saves\a.sav", 100, LongAgo);
        var engine = Engine(pc, out var remover);

        Assert.True(engine.PreviewPath(@"D:\Games\Saves").Allowed);
        pc.Files.File(@"D:\Games\Saves\b.sav", 100, LongAgo); // a new file
        var grew = engine.RemovePath(@"D:\Games\Saves");
        Assert.Equal(CleanupOutcome.ChangedSincePreview, grew.Outcome);
        Assert.Contains("2 files, not 1", grew.Message);

        Assert.True(engine.PreviewPath(@"D:\Games\Saves").Allowed);
        pc.Files.File(@"D:\Games\Saves\b.sav", 5000, LongAgo); // a file grew
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Games\Saves").Outcome);

        Assert.True(engine.PreviewPath(@"D:\Games\Saves").Allowed);
        pc.Files.File(@"D:\Games\Saves\b.sav", 5000, LongAgo.AddDays(1)); // same size, written again
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Games\Saves").Outcome);

        Assert.True(engine.PreviewPath(@"D:\Games\Saves").Allowed);
        Assert.Equal(CleanupOutcome.Removed, engine.RemovePath(@"D:\Games\Saves").Outcome); // unchanged: moved
        Assert.Single(remover.Recycled);
    }

    [Fact]
    public void A_file_that_changed_after_the_first_press_is_not_moved()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Backups\a.bin", 10, LongAgo);
        var engine = Engine(pc, out var remover);
        Assert.True(engine.PreviewPath(@"D:\Backups\a.bin").Allowed);
        pc.Files.File(@"D:\Backups\a.bin", 20, LongAgo);
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Backups\a.bin").Outcome);

        Assert.True(engine.PreviewPath(@"D:\Backups\a.bin").Allowed);
        pc.Files.File(@"D:\Backups\a.bin", 20, LongAgo.AddHours(1));
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Backups\a.bin").Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_log_line_of_a_removal_holds_no_full_path_and_no_account_name()
    {
        string folder = CleanupEngine.LogLine(@"D:\Users\pat\Documents\Taxes\2019", LeftoverKind.DriveMapItem, true, 2048);
        Assert.StartsWith("D: DriveMapItem folder ", folder);
        Assert.Contains("\"2019\"", folder);
        Assert.DoesNotContain("Taxes", folder);
        Assert.DoesNotContain(@"\", folder);

        string file = CleanupEngine.LogLine(@"D:\Backups\Old\photos-2024.zip", LeftoverKind.DriveMapItem, false, null);
        Assert.Contains("file size unknown in \"Old\"", file);
        Assert.DoesNotContain("photos", file);

        Assert.Equal(@"%USERPROFILE%\x and %USERPROFILE%\y and %USERNAME%",
            CleanupEngine.Scrub(@"C:\Users\pat\x and D:\Users\someone\y and pat", @"C:\Users\pat", "pat"));
    }

    [Fact]
    public void Something_gone_or_changed_since_the_first_press_is_not_acted_on()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Backups\a.bin", 10);
        var engine = Engine(pc, out var remover);
        Assert.True(engine.PreviewPath(@"D:\Backups\a.bin").Allowed);
        pc.Files.Remove(@"D:\Backups\a.bin");
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Backups\a.bin").Outcome);

        pc.Files.File(@"D:\Backups\b", 10);
        Assert.True(engine.PreviewPath(@"D:\Backups\b").Allowed);
        pc.Files.Remove(@"D:\Backups\b");
        pc.Files.Folder(@"D:\Backups\b").File(@"D:\Backups\b\x", 1); // a file became a folder
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.RemovePath(@"D:\Backups\b").Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_map_removal_is_not_done_when_the_log_cannot_be_written()
    {
        var pc = Pc();
        pc.Files.File(@"D:\Backups\a.bin", 10);
        string journal = Path.Combine(_temp, "newer.json");
        File.WriteAllText(journal, "{\"schema\":99,\"data\":{\"entries\":[]}}");
        var engine = Engine(pc, out var remover, journal);
        Assert.True(engine.PreviewPath(@"D:\Backups\a.bin").Allowed);
        var result = engine.RemovePath(@"D:\Backups\a.bin");
        Assert.Equal(CleanupOutcome.JournalUnavailable, result.Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void Leftover_removal_still_works_as_before_beside_map_removal()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        string folder = @"C:\Users\pat\AppData\Local\Gone App";
        pc.AddFolder(folder, FolderArea.LocalAppData, bytes: 500, writeUtc: LongAgo);
        var engine = Engine(pc, out var remover);
        var item = new Leftover { Kind = LeftoverKind.ProgramFolder, Title = "Gone App", Path = folder, Action = LeftoverAction.Recycle, Group = LeftoverGroup.SavedData };
        Assert.True(engine.Preview(item).Allowed, engine.Preview(item).Message);
        Assert.Equal(CleanupOutcome.Removed, engine.Remove(item).Outcome);
        Assert.Equal([folder], remover.Recycled);
    }

    // ---- the demo ---------------------------------------------------------------------------------------

    [Fact]
    public void The_demo_has_items_in_every_group_of_the_general_look()
    {
        var demo = new DemoLeftovers(TimeSpan.Zero, Path.Combine(_temp, "demo.json"));
        var report = demo.FindLeftovers(CancellationToken.None);
        var groups = LeftoverList.Group(report.Items).Select(g => g.Name).ToList();
        foreach (string group in LeftoverGroup.All.Where(g => g != LeftoverGroup.InstalledPrograms))
            Assert.Contains(group, groups);
        Assert.Contains(report.Items, i => i.Action == LeftoverAction.Recycle);
        Assert.Contains(report.Items, i => i.Action == LeftoverAction.RemoveRunValue);
        Assert.Contains(report.Items, i => i.Action == LeftoverAction.ManualStep && i.NeedsAdministrator);
        Assert.Contains(report.Items, i => i.Confidence == Confidence.Strong);
        Assert.Empty(report.Notes);
        Assert.DoesNotContain(report.Items, i => i.Title.Contains("Fabrikam") || i.Title.Contains("Wingtip")); // installed and in use
    }

    [Fact]
    public void The_demo_removes_with_the_real_engine_on_its_pretend_pc()
    {
        var demo = new DemoLeftovers(TimeSpan.Zero, Path.Combine(_temp, "demo.json"));
        var report = demo.FindLeftovers(CancellationToken.None);

        var notes = report.Items.Single(i => i.Title == "Proseware Notes" && i.Kind == LeftoverKind.ProgramFolder);
        Assert.Equal(LeftoverGroup.ProgramFolders, notes.Group);
        var preview = demo.Preview(notes);
        Assert.True(preview.Allowed, preview.Message);
        Assert.Equal(CleanupOutcome.Removed, demo.Remove(notes).Outcome);

        var run = report.Items.Single(i => i.Action == LeftoverAction.RemoveRunValue);
        Assert.True(demo.Preview(run).Allowed);
        var removed = demo.Remove(run);
        Assert.Equal(CleanupOutcome.Removed, removed.Outcome);
        Assert.Equal(CleanupOutcome.PutBack, demo.PutBack(removed.Entry!.Id).Outcome);
        Assert.Equal(2, demo.History.Count);

        var traces = demo.FindTraces("OldLauncher", CancellationToken.None);
        Assert.Contains(traces.Items, i => i.Kind == LeftoverKind.InstalledProgram);
    }

    [Fact]
    public void The_demo_map_offers_a_backup_file_and_refuses_windows()
    {
        var demo = new DemoLeftovers(TimeSpan.Zero, Path.Combine(_temp, "demo.json"));
        var ok = demo.PreviewPath(@"D:\Backups\backup-2026-01.zip", false, 20L << 30);
        Assert.True(ok.Allowed, ok.Message);
        Assert.Equal(CleanupOutcome.Removed, demo.RemovePath(@"D:\Backups\backup-2026-01.zip").Outcome);
        Assert.False(demo.PreviewPath(@"C:\Windows\Fonts", true, 1000).Allowed);
        Assert.Equal(CleanupOutcome.ManualOnly, demo.PreviewPath(@"C:\Program Files (x86)\Steam", true, 1000).Outcome);
    }

    // ---- the real Recycle Bin, only when asked ----------------------------------------------------------

    [Fact]
    public void RemovePath_moves_a_file_the_test_made_to_the_real_recycle_bin()
    {
        // It puts a real file in the real Recycle Bin, so it runs only when asked: PCTUNER_TEST_RECYCLE=1.
        // PCTUNER_TEST_RECYCLE_DIR picks the folder the file is made in (default: a new folder under the temp folder).
        if (Environment.GetEnvironmentVariable("PCTUNER_TEST_RECYCLE") != "1") return;
        string folder = Environment.GetEnvironmentVariable("PCTUNER_TEST_RECYCLE_DIR") is { Length: > 0 } dir ? Path.Combine(dir, Guid.NewGuid().ToString("N")) : Path.Combine(_temp, "map");
        Directory.CreateDirectory(folder);
        string file = Path.GetFullPath(Path.Combine(folder, "pctuner-map-test.txt"));
        File.WriteAllText(file, "PcTuner test file, safe to delete.");
        if (!Recycler.HasRecycleBin(file[..3])) return;

        var sources = CleanupSources.Windows();
        var engine = new CleanupEngine(sources, new Recycler(), new PretendRunValues(), new CleanupJournal(Path.Combine(_temp, "real.json")));
        var preview = engine.PreviewPath(file);
        Assert.True(preview.Allowed, preview.Message);
        var result = engine.RemovePath(file);
        Assert.Equal(CleanupOutcome.Removed, result.Outcome);
        Assert.False(File.Exists(file));
        Assert.True(Directory.Exists(folder)); // only the file went
    }
}
