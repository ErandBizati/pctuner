using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using PcTuner.Core.Cleanup;

namespace PcTuner.Tests;

/// <summary>
/// Leftovers and removal. Everything runs on pretend sources and a pretend file system, except three tests
/// that touch only what they create themselves: a junction in a temp folder, one tiny file recycled from a
/// temp folder, and a Run value under HKCU\Software\PcTunerTest (removed afterwards).
/// </summary>
public sealed class CleanupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime LongAgo = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const string Pf = @"C:\Program Files";
    private const string Roaming = @"C:\Users\pat\AppData\Roaming";
    private const string Local = @"C:\Users\pat\AppData\Local";

    private static readonly string[] Banned = ["malicious", "virus", "junk", "bloat", "malware"];

    private readonly string _temp = Path.Combine(Path.GetTempPath(), "pctuner-cleanup-tests", Guid.NewGuid().ToString("N"));

    public CleanupTests() => Directory.CreateDirectory(_temp);

    public void Dispose()
    {
        try { Directory.Delete(_temp, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static PretendSources Pc()
    {
        var pc = new PretendSources();
        pc.Files.DefaultWriteUtc = LongAgo;
        foreach (string folder in new[] { @"C:\Windows\System32", Pf, @"C:\Program Files (x86)", @"C:\ProgramData", Roaming, Local, @"C:\Users\pat\AppData\LocalLow",
                     @"C:\Users\pat\Desktop", @"C:\Users\pat\Documents", @"C:\Users\Public\Desktop", @"C:\Program Files\PcTuner", @"D:\Games" })
            pc.Files.Folder(folder);
        return pc;
    }

    private static GuardContext Guard(PretendSources pc, params InUseFile[] inUse) =>
        new() { Folders = pc.Folders, Files = pc.Files, OwnFolders = pc.OwnFolders, InUse = inUse };

    private static LeftoverFinder Finder(PretendSources pc) => new(pc.AsSources(), new LeftoverOptions { UtcNow = () => Now });

    private CleanupEngine Engine(PretendSources pc, out PretendRemover remover, out PretendRunValues values, string? journal = null)
    {
        remover = new PretendRemover(pc.Files);
        values = new PretendRunValues();
        return new CleanupEngine(pc.AsSources(), remover, values, new CleanupJournal(journal ?? Path.Combine(_temp, "cleanup.json")));
    }

    // ---- PathGuard: shape --------------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"relative\folder")]
    [InlineData(@"C:folder")]
    [InlineData(@"C:")]
    [InlineData(@"C:/Program Files/Contoso")]
    [InlineData(@"\\server\share\folder")]
    [InlineData(@"\\localhost\C$\Program Files\Contoso")]
    [InlineData(@"\\?\C:\Program Files\Contoso")]
    [InlineData(@"\\.\C:\Program Files\Contoso")]
    [InlineData(@"\??\C:\Program Files\Contoso")]
    [InlineData(@"C:\Program Files\Contoso\file.txt:hidden")]
    [InlineData(@"C:\Program Files\Contoso:stream:$DATA")]
    [InlineData(@"C:\Program Files\Contoso\..\..\Windows")]
    [InlineData(@"C:\Program Files\Contoso\..")]
    [InlineData(@"C:\Program Files\.\Contoso")]
    [InlineData(@"C:\Program Files\Contoso.")]
    [InlineData(@"C:\Program Files\Contoso ")]
    [InlineData(@"C:\Program Files\\Contoso")]
    [InlineData(@"C:\Program Files\Contoso\CON")]
    [InlineData(@"C:\Program Files\Contoso\nul.txt")]
    [InlineData(@"C:\Program Files\Contoso\COM1")]
    [InlineData(@"C:\Program Files\Cont*so")]
    [InlineData(@"C:\Program Files\Cont?so")]
    [InlineData("C:\\Program Files\\Con\ttoso")]
    [InlineData(@"C:\PROGRA~1")]
    [InlineData(@"C:\PROGRA~1\Contoso")]
    public void Guard_refuses_paths_that_are_not_plain_local_paths(string? path)
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Program Files\Contoso");
        pc.Files.ShortNames[@"C:\PROGRA~1"] = Pf;
        pc.Files.ShortNames[@"C:\PROGRA~1\Contoso"] = @"C:\Program Files\Contoso";
        var verdict = PathGuard.Check(path, Guard(pc));
        Assert.False(verdict.Allowed, $"{path} was allowed");
        Assert.NotEmpty(verdict.Reason);
        if (path is not null && (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal) || path.StartsWith(@"\\.\", StringComparison.Ordinal)))
            Assert.Contains("device path", verdict.Reason);
    }

    [Fact]
    public void Guard_allows_an_ordinary_folder_and_file_and_normalises_them()
    {
        var pc = Pc();
        pc.Files.File(@"C:\Program Files\Contoso\app.exe");
        Assert.True(PathGuard.Check(@"C:\Program Files\Contoso", Guard(pc)).Allowed);
        var verdict = PathGuard.Check(@"c:\program files\contoso\APP.exe", Guard(pc));
        Assert.True(verdict.Allowed, verdict.Reason);
        Assert.Equal(@"C:\program files\contoso\APP.exe", verdict.Path);
        Assert.True(PathGuard.Check(@"C:\Program Files\Contoso\", Guard(pc)).Allowed); // a trailing backslash is the same folder
    }

    [Fact]
    public void Guard_refuses_paths_too_long_for_the_recycle_bin_call()
    {
        var pc = Pc();
        string path = @"C:\Program Files\" + new string('a', 250);
        pc.Files.Folder(path);
        var verdict = PathGuard.Check(path, Guard(pc));
        Assert.False(verdict.Allowed);
        Assert.Contains("longer", verdict.Reason);
    }

    [Fact]
    public void Guard_accepts_a_tilde_name_only_when_it_widens_to_itself()
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Program Files\Contoso~1beta");
        pc.Files.ShortNames[@"C:\Program Files\Contoso~1beta"] = @"C:\Program Files\Contoso~1beta";
        Assert.True(PathGuard.Check(@"C:\Program Files\Contoso~1beta", Guard(pc)).Allowed);
    }

    // ---- PathGuard: protected places ----------------------------------------------------------------------

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"D:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"c:\WINDOWS\system32\drivers\etc")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Program Files\Common Files")]
    [InlineData(@"C:\ProgramData")]
    [InlineData(@"C:\Users")]
    [InlineData(@"C:\Users\pat")]
    [InlineData(@"C:\Users\pat\AppData")]
    [InlineData(@"C:\Users\pat\AppData\Local")]
    [InlineData(@"C:\Users\pat\AppData\Roaming")]
    [InlineData(@"C:\Users\pat\AppData\LocalLow")]
    [InlineData(@"C:\Users\pat\AppData\Local\Programs")]
    [InlineData(@"C:\Users\pat\AppData\Local\Temp")]
    [InlineData(@"C:\Users\pat\Desktop")]
    [InlineData(@"C:\Users\pat\Documents")]
    [InlineData(@"C:\Users\pat\Downloads")]
    [InlineData(@"C:\Users\pat\Pictures")]
    [InlineData(@"C:\Users\pat\Music")]
    [InlineData(@"C:\Users\pat\Videos")]
    [InlineData(@"C:\Users\pat\OneDrive")]
    [InlineData(@"C:\Users\pat\Saved Games")]
    [InlineData(@"C:\Users\pat\AppData\Roaming\Microsoft\Windows\Start Menu")]
    [InlineData(@"C:\Users\pat\AppData\Roaming\Microsoft\Windows\Start Menu\Programs")]
    [InlineData(@"C:\Users\pat\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs")]
    [InlineData(@"C:\Users\Public")]
    [InlineData(@"C:\Users\Public\Desktop")]
    [InlineData(@"C:\Users\Default")]
    [InlineData(@"C:\Users\Default\AppData\Roaming")]
    [InlineData(@"C:\Program Files\PcTuner")]
    [InlineData(@"C:\Program Files\PcTuner\PcTuner.Core.dll")]
    [InlineData(@"C:\Users\pat\AppData\Local\PcTuner")]
    [InlineData(@"C:\Users\pat\AppData\Local\PcTuner\cleanup.json")]
    [InlineData(@"C:\$Recycle.Bin")]
    [InlineData(@"C:\$Recycle.Bin\S-1-5-21\file")]
    [InlineData(@"C:\System Volume Information")]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\Program Files\WindowsApps")]
    [InlineData(@"C:\Program Files\WindowsApps\Contoso.App_1.0")]
    public void Guard_refuses_protected_folders(string path)
    {
        var pc = Pc();
        pc.Files.File(path.TrimEnd('\\') + @"\inside.txt");
        var verdict = PathGuard.Check(path, Guard(pc));
        Assert.False(verdict.Allowed, $"{path} was allowed");
    }

    [Fact]
    public void Guard_refuses_a_redirected_known_folder_and_every_folder_holding_it()
    {
        var pc = Pc();
        pc.Folders.Folders[KnownFolder.Documents] = @"D:\Stuff\Docs";
        pc.Folders.Folders[KnownFolder.OneDrive] = @"D:\Cloud\OneDrive - Contoso";
        pc.Files.File(@"D:\Stuff\Docs\Old\a.txt").File(@"D:\Cloud\OneDrive - Contoso\b.txt").File(@"D:\Stuff\Other\c.txt");
        Assert.False(PathGuard.Check(@"D:\Stuff\Docs", Guard(pc)).Allowed);
        Assert.False(PathGuard.Check(@"D:\Stuff", Guard(pc)).Allowed);
        Assert.False(PathGuard.Check(@"D:\Cloud", Guard(pc)).Allowed);
        Assert.True(PathGuard.Check(@"D:\Stuff\Docs\Old", Guard(pc)).Allowed);
        Assert.True(PathGuard.Check(@"D:\Stuff\Other", Guard(pc)).Allowed);
    }

    [Fact]
    public void Guard_refuses_a_folder_that_holds_pctuner_wherever_it_is_installed()
    {
        var pc = Pc();
        pc.OwnFolders.Add(@"D:\Tools\PcTuner");
        pc.Files.File(@"D:\Tools\PcTuner\PcTuner.exe").File(@"D:\Tools\Other\x.exe");
        Assert.False(PathGuard.Check(@"D:\Tools", Guard(pc)).Allowed);
        Assert.False(PathGuard.Check(@"D:\Tools\PcTuner\PcTuner.exe", Guard(pc)).Allowed);
        Assert.True(PathGuard.Check(@"D:\Tools\Other", Guard(pc)).Allowed);
    }

    [Theory]
    [InlineData(@"C:\Program Files2")]
    [InlineData(@"C:\Program Files2\Contoso")]
    [InlineData(@"C:\Program Files (x86)2")]
    [InlineData(@"C:\Windows2")]
    [InlineData(@"C:\Windowsold\x")]
    [InlineData(@"C:\Users2\pat")]
    [InlineData(@"C:\Users\pat\AppData2")]
    [InlineData(@"C:\Users\pat\Documents Old")]
    [InlineData(@"C:\Program Files\PcTunerOld")]
    [InlineData(@"C:\ProgramData2")]
    public void Guard_compares_whole_folder_names_not_text_prefixes(string path)
    {
        var pc = Pc();
        pc.Files.File(path + @"\a.txt");
        var verdict = PathGuard.Check(path, Guard(pc));
        Assert.True(verdict.Allowed, $"{path}: {verdict.Reason}");
    }

    [Theory]
    [InlineData(@"E:\Old", DriveType.Removable)]
    [InlineData(@"Z:\Share\Old", DriveType.Network)]
    [InlineData(@"R:\Old", DriveType.CDRom)]
    [InlineData(@"Q:\Old", DriveType.NoRootDirectory)]
    public void Guard_refuses_anything_not_on_a_fixed_local_drive(string path, DriveType type)
    {
        var pc = Pc();
        pc.Files.Drives[path[0]] = type;
        pc.Files.Folder(path);
        var verdict = PathGuard.Check(path, Guard(pc));
        Assert.False(verdict.Allowed);
        Assert.Contains("not a fixed local drive", verdict.Reason);
    }

    [Fact]
    public void Guard_refuses_a_substituted_drive()
    {
        var pc = Pc();
        pc.Files.Drives['S'] = DriveType.Fixed;
        pc.Files.Substituted.Add('S');
        pc.Files.Folder(@"S:\Old");
        var verdict = PathGuard.Check(@"S:\Old", Guard(pc));
        Assert.False(verdict.Allowed);
        Assert.Contains("subst", verdict.Reason);
    }

    [Fact]
    public void Guard_refuses_any_path_that_widens_to_a_different_one()
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Program Files\Contoso");
        pc.Files.ShortNames[@"C:\Program Files\CONTOS~2"] = @"C:\Program Files\Contoso Two"; // looks short, widens elsewhere
        pc.Files.Folder(@"C:\Program Files\CONTOS~2");
        Assert.False(PathGuard.Check(@"C:\Program Files\CONTOS~2", Guard(pc)).Allowed);
        Assert.True(PathGuard.Check(@"C:\Program Files\Contoso", Guard(pc)).Allowed);
    }

    [Fact]
    public void Guard_refuses_links_and_anything_reached_through_one()
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Program Files\Linked", link: true);
        pc.Files.File(@"C:\Program Files\Linked\Inner\a.dll");
        pc.Files.Folder(@"D:\Games\Junction", link: true);
        pc.Files.File(@"D:\Games\Junction\save.dat");

        var link = PathGuard.Check(@"C:\Program Files\Linked", Guard(pc));
        Assert.False(link.Allowed);
        Assert.Contains("link or junction", link.Reason);
        var through = PathGuard.Check(@"C:\Program Files\Linked\Inner", Guard(pc));
        Assert.False(through.Allowed);
        Assert.Contains("reached through", through.Reason);
        Assert.False(PathGuard.Check(@"C:\Program Files\Linked\Inner\a.dll", Guard(pc)).Allowed);
        Assert.False(PathGuard.Check(@"D:\Games\Junction\save.dat", Guard(pc)).Allowed);
    }

    [Fact]
    public void Guard_refuses_what_is_not_there_or_cannot_be_examined()
    {
        var pc = Pc();
        pc.Files.File(@"C:\Program Files\Locked\a.exe");
        pc.Files.Refused.Add(@"C:\Program Files\Locked");
        Assert.Contains("nothing at", PathGuard.Check(@"C:\Program Files\Gone", Guard(pc)).Reason);
        Assert.Contains("could not be examined", PathGuard.Check(@"C:\Program Files\Locked", Guard(pc)).Reason);
    }

    [Fact]
    public void Guard_refuses_what_a_running_process_started_from_or_loaded()
    {
        var pc = Pc();
        pc.Files.File(@"C:\Program Files\Contoso\app.exe").File(@"C:\Program Files\Contoso\lib\core.dll").File(@"C:\Program Files\Contoso2\b.exe");
        var image = new InUseFile(42, "app.exe", @"C:\Program Files\Contoso\app.exe", false);
        var module = new InUseFile(43, "host.exe", @"c:\program files\contoso\LIB\core.dll", true);
        var sibling = new InUseFile(44, "b.exe", @"C:\Program Files\Contoso2\b.exe", false);

        var running = PathGuard.Check(@"C:\Program Files\Contoso", Guard(pc, image));
        Assert.False(running.Allowed);
        Assert.Contains("app.exe (process 42) is running from", running.Reason);
        var loaded = PathGuard.Check(@"C:\Program Files\Contoso\lib", Guard(pc, module));
        Assert.False(loaded.Allowed);
        Assert.Contains("loaded", loaded.Reason);
        Assert.False(PathGuard.Check(@"C:\Program Files\Contoso\app.exe", Guard(pc, image)).Allowed);
        Assert.True(PathGuard.Check(@"C:\Program Files\Contoso", Guard(pc, sibling)).Allowed);
    }

    [Fact]
    public void Under_and_Same_compare_by_whole_parts_without_case()
    {
        Assert.True(PathGuard.Under(@"C:\Program Files\Contoso", @"c:\program files"));
        Assert.True(PathGuard.Under(@"C:\Program Files\Contoso", @"C:\Program Files\"));
        Assert.False(PathGuard.Under(@"C:\Program Files2", @"C:\Program Files"));
        Assert.False(PathGuard.Under(@"C:\Program Files", @"C:\Program Files"));
        Assert.True(PathGuard.Under(@"C:\x", @"C:\"));
        Assert.True(PathGuard.Same(@"C:\Program Files\", @"c:\PROGRAM FILES"));
        Assert.False(PathGuard.Same(@"C:\Program Files", @"C:\Program Files2"));
    }

    [Fact]
    public void Guard_refuses_a_real_junction_and_what_is_reached_through_it()
    {
        string target = Path.Combine(_temp, "target");
        string junction = Path.Combine(_temp, "junction");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "a.txt"), "x");
        // mklink /J needs no administrator rights. The process is ours and ends by itself.
        using (var mklink = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{junction}\" \"{target}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
        {
            mklink.WaitForExit(10_000);
        }
        if (!Directory.Exists(junction)) return; // the file system here cannot make one

        var guard = new GuardContext { Folders = new WindowsKnownFolders(), Files = new WindowsFileFacts() };
        Assert.True(PathGuard.Check(Path.Combine(target, "a.txt"), guard).Allowed, PathGuard.Check(Path.Combine(target, "a.txt"), guard).Reason);
        Assert.False(PathGuard.Check(junction, guard).Allowed);
        Assert.Contains("reached through", PathGuard.Check(Path.Combine(junction, "a.txt"), guard).Reason);
        Directory.Delete(junction); // removes the junction only, never what it points to
        Assert.True(File.Exists(Path.Combine(target, "a.txt")));
    }

    // ---- Recycler ---------------------------------------------------------------------------------------

    [Fact]
    public void Recycler_moves_a_file_it_was_given_to_the_recycle_bin_and_checks_it_is_gone()
    {
        // It puts a real file in the real Recycle Bin, so it runs only when asked: PCTUNER_TEST_RECYCLE=1.
        if (Environment.GetEnvironmentVariable("PCTUNER_TEST_RECYCLE") != "1") return;
        string folder = Path.Combine(_temp, "recycle");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "pctuner-test.txt");
        File.WriteAllText(file, "PcTuner test file, safe to delete.");
        string full = Path.GetFullPath(file);
        if (!Recycler.HasRecycleBin(full[..3])) return; // no Recycle Bin on the temp drive: Windows would ask before deleting

        var guard = new GuardContext { Folders = new WindowsKnownFolders(), Files = new WindowsFileFacts() };
        Assert.True(PathGuard.Check(full, guard).Allowed, PathGuard.Check(full, guard).Reason);
        var result = new Recycler().Recycle(full, guard);
        Assert.Equal(RemovalOutcome.Recycled, result.Outcome);
        Assert.False(File.Exists(full));
        Assert.True(Directory.Exists(folder)); // only the file went
    }

    [Fact]
    public void Recycler_rechecks_the_guard_and_refuses_without_asking_windows()
    {
        string folder = Path.Combine(_temp, "inuse");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, "tool.exe");
        File.WriteAllText(file, "not a program");
        var guard = new GuardContext
        {
            Folders = new WindowsKnownFolders(), Files = new WindowsFileFacts(),
            InUse = [new InUseFile(1234, "tool.exe", Path.GetFullPath(file), false)],
        };
        var result = new Recycler().Recycle(Path.GetFullPath(folder), guard);
        Assert.Equal(RemovalOutcome.Refused, result.Outcome);
        Assert.True(File.Exists(file));
    }

    // ---- Matching ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Contoso Studio", "Contoso Studio 2.1 (x64)")]
    [InlineData("ContosoStudio", "Contoso Studio")]
    [InlineData("7-Zip", "7-Zip 23.01 (x64)")]
    [InlineData("Fabrikam", "Fabrikam, Inc.")]
    [InlineData("Fabrikam", "Fabrikam Ltd")]
    [InlineData("Tailspin Toys", "Tailspin Toys Corporation")]
    [InlineData("Northwind Trader", "Northwind Trader v3")]
    [InlineData("Wide World Importers", "Wide World Importers Suite [64-bit]")]
    [InlineData("Proseware", "PROSEWARE")]
    public void Names_match_without_case_punctuation_versions_or_suffixes(string folder, string program) =>
        Assert.True(NameMatch.Same(folder, program));

    [Theory]
    [InlineData("Contoso", "Fabrikam")]
    [InlineData("Proseware", "Adventure Works")]
    [InlineData("", "Contoso")]
    public void Different_names_do_not_match(string folder, string program) => Assert.False(NameMatch.Same(folder, program));

    [Theory]
    [InlineData("Microsoft Office")]
    [InlineData("Microsoft.NET")]
    [InlineData("Windows Defender")]
    [InlineData("WindowsPowerShell")]
    [InlineData("Common Files")]
    [InlineData("WindowsApps")]
    [InlineData("Package Cache")]
    [InlineData("Packages")]
    [InlineData("Temp")]
    [InlineData("NVIDIA Corporation")]
    [InlineData("AMD")]
    [InlineData("Intel")]
    [InlineData("Realtek")]
    [InlineData("dotnet")]
    [InlineData("PcTuner")]
    [InlineData("{0F1E2D3C-1111-2222-3333-444455556666}")]
    [InlineData(".cache")]
    [InlineData("en-US")]
    [InlineData("zh-hans")]
    [InlineData("ShaderCache")]
    [InlineData("CrashDumps")]
    [InlineData("abc")]
    public void Windows_driver_and_shared_folders_are_on_the_allow_list(string name) => Assert.True(NameMatch.Allowed(name));

    [Theory]
    [InlineData("Contoso Studio")]
    [InlineData("Fabrikam")]
    public void Ordinary_program_names_are_not_on_the_allow_list(string name) => Assert.False(NameMatch.Allowed(name));

    [Fact]
    public void A_folder_named_by_an_install_location_or_a_program_name_is_not_reported()
    {
        var pc = Pc();
        pc.AddProgram("Contoso Studio", "Contoso", location: @"C:\Program Files\CStudio");
        pc.AddProgram("Fabrikam Paint 3.2 (x64)", "Fabrikam, Inc.");
        pc.AddFolder(@"C:\Program Files\CStudio", FolderArea.ProgramFiles);
        pc.AddFolder(@"C:\Program Files\Fabrikam Paint", FolderArea.ProgramFiles);
        pc.AddFolder(@"C:\Program Files\Tailspin", FolderArea.ProgramFiles);

        var items = Finder(pc).FindLeftovers().Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        var only = Assert.Single(items);
        Assert.Equal(@"C:\Program Files\Tailspin", only.Path);
        Assert.Equal(Confidence.Strong, only.Confidence);
        Assert.Equal(LeftoverAction.ManualStep, only.Action); // Program Files is machine-wide
        Assert.True(only.NeedsAdministrator);
        Assert.Equal(1000, only.SizeBytes);
        Assert.Contains(only.Evidence, e => e.StartsWith("No uninstall entry names this folder", StringComparison.Ordinal));
    }

    [Fact]
    public void A_folder_under_a_publisher_with_an_installed_program_is_weak_at_most()
    {
        var pc = Pc();
        pc.AddProgram("Studio Pro", "Contoso Ltd", location: @"C:\Program Files\Contoso\Studio");
        var top = pc.AddFolder(@"C:\Program Files\Contoso", FolderArea.ProgramFiles);
        pc.AddFolder(@"C:\Program Files\Contoso\Studio", FolderArea.ProgramFiles, top.Name);
        pc.AddFolder(@"C:\Program Files\Contoso\OldTool", FolderArea.ProgramFiles, top.Name);
        pc.AddFolder(@"C:\ProgramData\Contoso", FolderArea.ProgramData); // a publisher folder by name
        pc.AddFolder(@"C:\ProgramData\Contoso\Cache2", FolderArea.ProgramData, "Contoso");
        pc.AddFolder(@"C:\ProgramData\Contoso\Licences", FolderArea.ProgramData, "Contoso");

        var items = Finder(pc).FindLeftovers().Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        Assert.DoesNotContain(items, i => i.Path == @"C:\Program Files\Contoso" || i.Path == @"C:\Program Files\Contoso\Studio" || i.Path == @"C:\ProgramData\Contoso");
        var old = Assert.Single(items, i => i.Path == @"C:\Program Files\Contoso\OldTool");
        Assert.Equal(Confidence.Weak, old.Confidence);
        Assert.Contains(old.Evidence, e => e.Contains("may be shared", StringComparison.Ordinal));
        Assert.Contains(items, i => i.Path == @"C:\ProgramData\Contoso\Licences" && i.Confidence == Confidence.Weak);
    }

    [Fact]
    public void Allow_listed_folders_are_never_reported()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        foreach (string name in new[] { "Microsoft Office", "Common Files", "NVIDIA Corporation", "Intel", "Realtek", "dotnet", "WindowsApps", "Windows NT", "PcTuner" })
            pc.AddFolder($@"{Pf}\{name}", FolderArea.ProgramFiles);
        pc.AddFolder(@"C:\ProgramData\Package Cache", FolderArea.ProgramData);
        pc.AddFolder(Local + @"\Packages", FolderArea.LocalAppData);
        pc.AddFolder(Local + @"\Temp", FolderArea.LocalAppData);
        pc.AddFolder(Local + @"\Microsoft", FolderArea.LocalAppData);
        pc.AddFolder(Local + @"\Microsoft\Edge", FolderArea.LocalAppData, "Microsoft");
        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.ProgramFolder);
    }

    [Fact]
    public void A_folder_something_points_into_or_that_holds_driver_files_is_not_reported()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(@"C:\Program Files\Agent", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\Agent\agent.exe");
        pc.Services.Add(new ServiceEntry("agent", "Agent", "\"C:\\Program Files\\Agent\\agent.exe\" -run", true, "automatic"));
        pc.AddFolder(@"C:\Program Files\Portable", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\Portable\p.exe");
        pc.Processes.Add(new RunningProcess(77, "p.exe", @"C:\Program Files\Portable\p.exe"));
        pc.AddFolder(@"C:\Program Files\PadDriver", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\PadDriver\pad.sys");
        pc.AddFolder(@"C:\Program Files\Linked", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\Linked\l.exe");
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\L.lnk", ShortcutPlace.Desktop, @"C:\Program Files\Linked\l.exe"));

        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.ProgramFolder);
    }

    [Fact]
    public void Recent_changes_keep_a_folder_off_the_list_and_appdata_needs_half_a_year()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(@"C:\Program Files\FreshTool", FolderArea.ProgramFiles, writeUtc: Now.AddDays(-5));
        pc.AddFolder(@"C:\Program Files\MonthOld", FolderArea.ProgramFiles, writeUtc: Now.AddDays(-60));
        pc.AddFolder(Roaming + @"\RecentGame", FolderArea.RoamingAppData, writeUtc: Now.AddDays(-60));
        pc.AddFolder(Roaming + @"\OldGame", FolderArea.RoamingAppData, writeUtc: Now.AddDays(-400));

        var items = Finder(pc).FindLeftovers().Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        Assert.Equal(new[] { @"C:\Program Files\MonthOld", Roaming + @"\OldGame" }.Order(), items.Select(i => i.Path!).Order());
        Assert.Equal(Confidence.Weak, items.Single(i => i.Path!.StartsWith(@"C:\Program Files", StringComparison.Ordinal)).Confidence); // only two months quiet

        var game = items.Single(i => i.Path == Roaming + @"\OldGame");
        Assert.Equal(Confidence.Weak, game.Confidence);
        Assert.Equal(LeftoverAction.Recycle, game.Action);
        Assert.Contains(LeftoverFinder.AppDataNote, game.Evidence);
        Assert.Contains(game.Evidence, e => e.Contains("Nothing in it has changed for 400 days", StringComparison.Ordinal));
    }

    [Fact]
    public void A_walk_cut_short_says_at_least()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(@"C:\Program Files\Huge", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\Huge\b.bin", 5000);
        pc.Files.MeasureLimit = 1;
        var item = Finder(pc).FindLeftovers().Items.Single(i => i.Kind == LeftoverKind.ProgramFolder);
        Assert.True(item.SizeIsLowerBound);
        Assert.StartsWith("at least", item.SizeText);
        Assert.Contains(item.Evidence, e => e.Contains("at least", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_installed_programs_no_folder_is_reported_and_the_report_says_why()
    {
        var pc = Pc();
        pc.Broken.Add("programs");
        pc.AddFolder(@"C:\Program Files\Tailspin", FolderArea.ProgramFiles);
        var report = Finder(pc).FindLeftovers();
        Assert.DoesNotContain(report.Items, i => i.Kind == LeftoverKind.ProgramFolder);
        Assert.Contains(report.Notes, n => n.Contains("installed programs could not be read", StringComparison.Ordinal));
    }

    [Fact]
    public void A_start_menu_folder_is_reported_only_when_every_shortcut_in_it_is_broken()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        string programs = pc.Folders.Folders[KnownFolder.Programs];
        pc.AddFolder(programs + @"\Gone Suite", FolderArea.StartMenu);
        pc.Shortcuts.Add(new ShortcutEntry(programs + @"\Gone Suite\Gone.lnk", ShortcutPlace.StartMenu, @"C:\Program Files\Gone Suite\gone.exe"));
        pc.AddFolder(programs + @"\Half Suite", FolderArea.StartMenu);
        pc.Files.File(@"C:\Program Files\Half Suite\b.exe");
        pc.Shortcuts.Add(new ShortcutEntry(programs + @"\Half Suite\A.lnk", ShortcutPlace.StartMenu, @"C:\Program Files\Half Suite\a.exe"));
        pc.Shortcuts.Add(new ShortcutEntry(programs + @"\Half Suite\B.lnk", ShortcutPlace.StartMenu, @"C:\Program Files\Half Suite\b.exe"));

        var folders = Finder(pc).FindLeftovers().Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        var gone = Assert.Single(folders);
        Assert.Equal(programs + @"\Gone Suite", gone.Path);
        Assert.Equal(LeftoverAction.Recycle, gone.Action);
    }

    // ---- Broken references -------------------------------------------------------------------------------

    private static PretendSources BrokenPc()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.Services.Add(new ServiceEntry("gonesvc", "Gone Updater", "\"C:\\Program Files\\Gone\\updater.exe\" /service", false, "automatic"));
        pc.Services.Add(new ServiceEntry("hosted", "Hosted", @"C:\Windows\System32\svchost.exe -k netsvcs", true, "automatic"));
        pc.Services.Add(new ServiceEntry("locked", "Locked", @"C:\Program Files\Locked\l.exe", true, "automatic"));
        pc.Services.Add(new ServiceEntry("gonedrv", "Gone Driver", @"\SystemRoot\System32\drivers\gone.sys", false, "boot", IsDriver: true));
        pc.Files.Refused.Add(@"C:\Program Files\Locked");
        pc.Tasks.Add(new TaskEntry(@"\Gone Update Task", true, [@"C:\Program Files\Gone\updater.exe"]));
        pc.Tasks.Add(new TaskEntry(@"\Microsoft\Windows\Something", true, [@"C:\Program Files\Gone\x.exe"]));
        pc.Tasks.Add(new TaskEntry(@"\Bare", true, ["updater.exe"]));
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "GoneTray", "\"C:\\Program Files\\Gone\\tray.exe\" --min"));
        pc.Startup.Add(new StartupEntry(StartupPlace.MachineRun, "GoneAll", @"C:\Program Files\Gone\all.exe"));
        pc.Startup.Add(new StartupEntry(StartupPlace.UserStartupFolder, "Gone", @"C:\Users\pat\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Gone.lnk", Target: @"C:\Program Files\Gone\g.exe"));
        pc.Files.File(@"C:\Users\pat\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\Gone.lnk");
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "Fine", @"C:\Program Files\Fine\fine.exe"));
        pc.Files.File(@"C:\Program Files\Fine\fine.exe");
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Gone.lnk", ShortcutPlace.Desktop, @"C:\Program Files\Gone\gone.exe"));
        pc.Files.File(@"C:\Users\pat\Desktop\Gone.lnk");
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\Public\Desktop\Gone All.lnk", ShortcutPlace.PublicDesktop, @"C:\Program Files\Gone\gone.exe"));
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Advertised.lnk", ShortcutPlace.Desktop, ""));
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Removable.lnk", ShortcutPlace.Desktop, @"E:\Tools\t.exe"));
        pc.AddProgram("Gone Suite", "Gone Ltd", location: @"C:\Program Files\Gone Suite", uninstall: "\"C:\\Program Files\\Gone Suite\\uninstall.exe\"");
        pc.Processes.Add(new RunningProcess(501, "ghost.exe", @"C:\Program Files\Gone\ghost.exe"));
        pc.Processes.Add(new RunningProcess(502, "fine.exe", @"C:\Program Files\Fine\fine.exe"));
        return pc;
    }

    [Fact]
    public void Missing_targets_are_reported_with_the_right_action_and_unknowns_are_left_alone()
    {
        var items = Finder(BrokenPc()).FindLeftovers().Items;

        var service = Assert.Single(items, i => i.Kind == LeftoverKind.Service);
        Assert.Equal("gonesvc", service.Registry);
        Assert.Equal(LeftoverAction.ManualStep, service.Action);
        Assert.True(service.NeedsAdministrator);
        Assert.Contains("sc.exe delete \"gonesvc\"", service.ManualStep);

        var task = Assert.Single(items, i => i.Kind == LeftoverKind.ScheduledTask);
        Assert.Equal(@"\Gone Update Task", task.Registry);
        Assert.Contains("schtasks /Delete /TN \"\\Gone Update Task\" /F", task.ManualStep);

        var startup = items.Where(i => i.Kind == LeftoverKind.StartupEntry).ToList();
        Assert.Equal(3, startup.Count);
        var run = startup.Single(i => i.Title == "GoneTray");
        Assert.Equal(LeftoverAction.RemoveRunValue, run.Action);
        Assert.Equal(RunKey.Run, run.RunKey);
        Assert.Equal("\"C:\\Program Files\\Gone\\tray.exe\" --min", run.ValueData);
        Assert.Equal(LeftoverAction.ManualStep, startup.Single(i => i.Title == "GoneAll").Action);
        Assert.Equal(LeftoverAction.Recycle, startup.Single(i => i.Title == "Gone").Action);

        var shortcuts = items.Where(i => i.Kind == LeftoverKind.Shortcut).ToList();
        Assert.Equal(2, shortcuts.Count); // the advertised one and the one on a removable drive are not judged
        Assert.Equal(LeftoverAction.Recycle, shortcuts.Single(i => i.Path == @"C:\Users\pat\Desktop\Gone.lnk").Action);
        Assert.Equal(LeftoverAction.ManualStep, shortcuts.Single(i => i.Path!.StartsWith(@"C:\Users\Public", StringComparison.Ordinal)).Action);

        var entry = Assert.Single(items, i => i.Kind == LeftoverKind.BrokenUninstallEntry);
        Assert.Equal(Confidence.Strong, entry.Confidence);
        Assert.Contains(CleanupEngine.InstalledAppsUri, entry.ManualStep);

        var process = Assert.Single(items, i => i.Kind == LeftoverKind.Process);
        Assert.Equal(LeftoverAction.Nothing, process.Action);
        Assert.Contains("no longer on the drive", process.Evidence[0]);
    }

    [Fact]
    public void Command_lines_give_a_program_only_when_it_can_be_said_for_certain()
    {
        static string? Of(string c) => CommandLine.ImageOf(c, s => s);
        Assert.Equal(@"C:\Program Files\A B\a.exe", Of("\"C:\\Program Files\\A B\\a.exe\" -x"));
        Assert.Equal(@"C:\Program Files\A B\a.exe", Of(@"C:\Program Files\A B\a.exe -x --y"));
        Assert.Equal(@"C:\Tools\t.exe", Of(@"\??\C:\Tools\t.exe"));
        Assert.Null(Of("a.exe -x"));
        Assert.Null(Of(@"\SystemRoot\System32\drivers\x.sys"));
        Assert.Null(Of(@"C:\Windows\System32\svchost.exe -k netsvcs"));
        Assert.Null(Of(@"C:\Windows\System32\rundll32.exe C:\Gone\x.dll,Run"));
        Assert.Null(Of("\"C:\\Program Files\\A\\a.exe"));
        Assert.Null(Of(@"C:\Tools\..\x.exe"));
        Assert.Null(Of(""));
    }

    // ---- Traces of one program ---------------------------------------------------------------------------

    private static PretendSources ContosoPc(bool installed)
    {
        var pc = Pc();
        pc.AddProgram("Other Program");
        if (installed) pc.AddProgram("Contoso Studio 4 (x64)", "Contoso", location: @"C:\Program Files\Contoso Studio");
        pc.AddFolder(@"C:\Program Files\Contoso Studio", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Program Files\Contoso Studio\studio.exe");
        pc.AddFolder(Roaming + @"\Contoso Studio", FolderArea.RoamingAppData);
        pc.AddFolder(@"C:\Program Files\Unrelated", FolderArea.ProgramFiles);
        pc.Services.Add(new ServiceEntry("ContosoSvc", "Contoso Studio Helper", @"C:\Program Files\Contoso Studio\helper.exe", false, "manual"));
        pc.Tasks.Add(new TaskEntry(@"\ContosoStudioUpdate", true, [@"C:\Program Files\Contoso Studio\update.exe"]));
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "Contoso Studio", @"C:\Program Files\Contoso Studio\tray.exe"));
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Contoso Studio.lnk", ShortcutPlace.Desktop, @"C:\Program Files\Contoso Studio\studio.exe"));
        pc.Processes.Add(new RunningProcess(900, "studio.exe", @"C:\Program Files\Contoso Studio\studio.exe"));
        return pc;
    }

    [Fact]
    public void Traces_of_an_installed_program_are_all_listed_and_nothing_is_offered_until_it_is_uninstalled()
    {
        var report = Finder(ContosoPc(installed: true)).FindTraces("Contoso Studio");
        var kinds = report.Items.Select(i => i.Kind).ToHashSet();
        Assert.Equal(new[] { LeftoverKind.InstalledProgram, LeftoverKind.ProgramFolder, LeftoverKind.Service, LeftoverKind.ScheduledTask,
            LeftoverKind.StartupEntry, LeftoverKind.Shortcut, LeftoverKind.Process }.ToHashSet(), kinds);
        Assert.Equal(2, report.Items.Count(i => i.Kind == LeftoverKind.ProgramFolder));
        Assert.DoesNotContain(report.Items, i => i.Path == @"C:\Program Files\Unrelated");
        Assert.DoesNotContain(report.Items, i => i.Action is LeftoverAction.Recycle or LeftoverAction.RemoveRunValue);
        Assert.Contains(report.Items, i => i.Kind == LeftoverKind.InstalledProgram && i.ManualStep.Contains(CleanupEngine.InstalledAppsUri, StringComparison.Ordinal));
        Assert.Contains(report.Notes, n => n.Contains("does not run uninstallers", StringComparison.Ordinal));
    }

    [Fact]
    public void Traces_of_an_uninstalled_program_offer_what_pctuner_can_do()
    {
        var pc = ContosoPc(installed: false);
        pc.Files.Remove(@"C:\Program Files\Contoso Studio\studio.exe");
        pc.Processes.Clear();
        var report = Finder(pc).FindTraces("contoso studio");
        Assert.Equal(LeftoverAction.ManualStep, report.Items.Single(i => i.Path == @"C:\Program Files\Contoso Studio").Action);
        Assert.Equal(LeftoverAction.Recycle, report.Items.Single(i => i.Path == Roaming + @"\Contoso Studio").Action);
        Assert.Equal(LeftoverAction.RemoveRunValue, report.Items.Single(i => i.Kind == LeftoverKind.StartupEntry).Action);
        Assert.Equal(LeftoverAction.Recycle, report.Items.Single(i => i.Kind == LeftoverKind.Shortcut).Action);
        Assert.Equal(LeftoverAction.ManualStep, report.Items.Single(i => i.Kind == LeftoverKind.Service).Action);
    }

    [Fact]
    public void A_trace_search_offers_a_launcher_folder_after_uninstall_but_never_a_system_one()
    {
        var pc = Pc();
        pc.AddProgram("Other Program");
        pc.AddFolder(Local + @"\Steam", FolderArea.LocalAppData);
        pc.AddFolder(Local + @"\NVIDIA", FolderArea.LocalAppData);
        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.ProgramFolder); // both kept out of the general scan
        Assert.Equal(LeftoverAction.Recycle, Finder(pc).FindTraces("Steam").Items.Single(i => i.Kind == LeftoverKind.ProgramFolder).Action);
        var nvidia = Finder(pc).FindTraces("NVIDIA").Items.Single(i => i.Kind == LeftoverKind.ProgramFolder);
        Assert.Equal(LeftoverAction.Nothing, nvidia.Action);
        Assert.Contains("part of Windows, a driver", nvidia.ManualStep);
    }

    [Fact]
    public void A_trace_search_needs_three_letters_and_says_when_nothing_is_found()
    {
        var finder = Finder(ContosoPc(installed: true));
        Assert.Contains("three letters", Assert.Single(finder.FindTraces("C.").Notes));
        Assert.Contains(finder.FindTraces("Northwind").Notes, n => n.Contains("no trace", StringComparison.Ordinal));
    }

    [Fact]
    public void A_cancelled_scan_stops_and_says_so()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var finder = Finder(BrokenPc());
        Assert.True(finder.FindLeftovers(cancel.Token).Cancelled);
        Assert.True(finder.FindTraces("Contoso", cancel.Token).Cancelled);
    }

    [Fact]
    public void A_source_that_fails_is_named_in_the_notes_and_the_rest_still_runs()
    {
        var pc = BrokenPc();
        pc.Broken.Add("tasks");
        var report = Finder(pc).FindLeftovers();
        Assert.Contains(report.Notes, n => n.Contains("scheduled tasks could not be read", StringComparison.Ordinal));
        Assert.Contains(report.Items, i => i.Kind == LeftoverKind.Service);
    }

    // ---- Wording -----------------------------------------------------------------------------------------

    [Fact]
    public void No_text_the_finder_or_engine_produces_uses_loaded_words()
    {
        var texts = new List<string>();
        void Add(LeftoverReport report)
        {
            texts.AddRange(report.Notes);
            foreach (var i in report.Items) texts.AddRange([i.Title, i.ManualStep, .. i.Evidence]);
        }

        var broken = BrokenPc();
        broken.AddProgram("Something Else");
        broken.AddFolder(Roaming + @"\OldGame", FolderArea.RoamingAppData);
        broken.AddFolder(@"C:\Program Files\Tailspin", FolderArea.ProgramFiles);
        Add(Finder(broken).FindLeftovers());
        Add(Finder(ContosoPc(true)).FindTraces("Contoso Studio"));
        Add(Finder(ContosoPc(false)).FindTraces("Contoso Studio"));
        Add(Finder(ContosoPc(false)).FindTraces("Zz"));

        var engine = Engine(broken, out _, out var values);
        values.Write(new RunValue(RunKey.Run, "GoneTray", "\"C:\\Program Files\\Gone\\tray.exe\" --min", false));
        foreach (var item in Finder(broken).FindLeftovers().Items)
        {
            var preview = engine.Preview(item);
            texts.Add(preview.Message);
            texts.Add(engine.Remove(item).Message);
        }
        foreach (var entry in engine.History)
        {
            texts.Add(entry.Outcome);
            texts.Add(engine.PutBack(entry.Id, dryRun: true).Message);
        }

        Assert.NotEmpty(texts);
        foreach (string text in texts)
        foreach (string word in Banned)
            Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Engine: two presses -----------------------------------------------------------------------------

    private static (PretendSources Pc, Leftover Item) OldFolder()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(Roaming + @"\OldGame", FolderArea.RoamingAppData);
        pc.Files.File(Roaming + @"\OldGame\save1.dat", 500);
        var item = new LeftoverFinder(pc.AsSources(), new LeftoverOptions { UtcNow = () => Now }).FindLeftovers().Items.Single(i => i.Kind == LeftoverKind.ProgramFolder);
        return (pc, item);
    }

    [Fact]
    public void Removal_takes_a_preview_then_a_second_press_and_logs_first()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);

        var early = engine.Remove(item);
        Assert.Equal(CleanupOutcome.NotPreviewed, early.Outcome);
        Assert.Empty(remover.Asked);

        var preview = engine.Preview(item);
        Assert.True(preview.Allowed, preview.Message);
        Assert.Equal(Roaming + @"\OldGame", preview.Path);
        Assert.Equal(1500, preview.SizeBytes);
        Assert.Contains("Recycle Bin", preview.Message);
        Assert.True(pc.Files.Has(Roaming + @"\OldGame")); // the preview touched nothing
        Assert.Empty(remover.Asked);
        Assert.Empty(engine.History);

        var result = engine.Remove(item);
        Assert.True(result.Success, result.Message);
        Assert.Equal(CleanupOutcome.Removed, result.Outcome);
        Assert.False(pc.Files.Has(Roaming + @"\OldGame"));
        var entry = Assert.Single(engine.History);
        Assert.Equal(CleanupState.Done, entry.State);
        Assert.Equal(Roaming + @"\OldGame", entry.Path);
        Assert.Equal(1500, entry.SizeBytes);
        Assert.Contains(LeftoverFinder.AppDataNote, entry.Evidence);

        Assert.Equal(CleanupOutcome.NotPreviewed, engine.Remove(item).Outcome); // one preview, one removal
    }

    [Fact]
    public void The_second_press_refuses_an_item_now_in_use()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.File(Roaming + @"\OldGame\game.exe");
        pc.Processes.Add(new RunningProcess(4242, "game.exe", Roaming + @"\OldGame\game.exe"));

        var result = engine.Remove(item);
        Assert.False(result.Success);
        Assert.Equal(CleanupOutcome.Refused, result.Outcome);
        Assert.Contains("game.exe (process 4242)", result.Message);
        Assert.Empty(remover.Asked);
        Assert.Empty(engine.History);
        Assert.True(pc.Files.Has(Roaming + @"\OldGame"));
    }

    [Fact]
    public void The_second_press_refuses_an_item_with_a_module_loaded_from_it()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.File(Roaming + @"\OldGame\plugin.dll");
        pc.Processes.Add(new RunningProcess(55, "host.exe", @"C:\Program Files\Host\host.exe"));
        pc.Modules[55] = [Roaming + @"\OldGame\plugin.dll"];
        Assert.Equal(CleanupOutcome.Refused, engine.Remove(item).Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_second_press_refuses_an_item_that_became_protected()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Folders.Folders[KnownFolder.SavedGames] = Roaming + @"\OldGame"; // Saved Games moved there in between
        var result = engine.Remove(item);
        Assert.Equal(CleanupOutcome.Refused, result.Outcome);
        Assert.Empty(remover.Asked);
        Assert.True(pc.Files.Has(Roaming + @"\OldGame"));
    }

    [Fact]
    public void The_second_press_refuses_an_item_that_became_a_link()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.Folder(Roaming + @"\OldGame", link: true);
        Assert.Equal(CleanupOutcome.Refused, engine.Remove(item).Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_second_press_refuses_when_a_program_now_names_the_folder_or_it_is_gone()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.AddProgram("OldGame", location: Roaming + @"\OldGame");
        var named = engine.Remove(item);
        Assert.Equal(CleanupOutcome.ChangedSincePreview, named.Outcome);
        Assert.Contains("now names this folder", named.Message);

        pc.Programs.RemoveAt(pc.Programs.Count - 1);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.Remove(Roaming + @"\OldGame");
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.Remove(item).Outcome);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_broken_shortcut_is_recycled_only_while_its_target_is_still_missing()
    {
        var pc = BrokenPc();
        var engine = Engine(pc, out var remover, out _);
        var item = Finder(pc).FindLeftovers().Items.Single(i => i.Path == @"C:\Users\pat\Desktop\Gone.lnk");
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.File(@"C:\Program Files\Gone\gone.exe"); // reinstalled in between
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.Remove(item).Outcome);
        Assert.Empty(remover.Asked);

        pc.Files.Remove(@"C:\Program Files\Gone\gone.exe");
        Assert.True(engine.Preview(item).Allowed);
        Assert.Equal(CleanupOutcome.Removed, engine.Remove(item).Outcome);
        Assert.Equal([@"C:\Users\pat\Desktop\Gone.lnk"], remover.Recycled);
    }

    [Fact]
    public void Machine_wide_items_are_never_acted_on()
    {
        var pc = BrokenPc();
        var engine = Engine(pc, out var remover, out var values);
        foreach (var item in Finder(pc).FindLeftovers().Items.Where(i => i.Action is LeftoverAction.ManualStep or LeftoverAction.Nothing))
        {
            var preview = engine.Preview(item);
            Assert.False(preview.Allowed);
            Assert.Equal(CleanupOutcome.ManualOnly, preview.Outcome);
            Assert.Equal(CleanupOutcome.NotPreviewed, engine.Remove(item).Outcome);
        }
        // Even a hand-made item claiming a removable action for a service is refused.
        var forged = new Leftover { Kind = LeftoverKind.Service, Title = "x", Path = @"C:\Program Files\Fine\fine.exe", Action = LeftoverAction.Recycle };
        Assert.False(engine.Preview(forged).Allowed);
        Assert.Empty(remover.Asked);
        Assert.Empty(engine.History);
    }

    [Fact]
    public void A_forged_item_in_a_machine_wide_folder_is_refused_whatever_its_action_says()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(@"C:\Program Files\Tailspin", FolderArea.ProgramFiles);
        pc.Files.File(@"C:\Users\Public\Desktop\Gone.lnk");
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\Public\Desktop\Gone.lnk", ShortcutPlace.PublicDesktop, @"C:\Program Files\Gone\gone.exe"));
        var engine = Engine(pc, out var remover, out _);
        var folder = new Leftover { Kind = LeftoverKind.ProgramFolder, Title = "Tailspin", Path = @"C:\Program Files\Tailspin", Action = LeftoverAction.Recycle };
        var link = new Leftover { Kind = LeftoverKind.Shortcut, Title = "Gone", Path = @"C:\Users\Public\Desktop\Gone.lnk", Action = LeftoverAction.Recycle };
        foreach (var item in new[] { folder, link })
        {
            var preview = engine.Preview(item);
            Assert.False(preview.Allowed);
            Assert.Equal(CleanupOutcome.ManualOnly, preview.Outcome);
            Assert.Contains("shared by every account", preview.Message);
            Assert.Equal(CleanupOutcome.NotPreviewed, engine.Remove(item).Outcome);
        }
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void Nothing_is_removed_when_the_log_cannot_be_written()
    {
        var (pc, item) = OldFolder();
        string blocker = Path.Combine(_temp, "blocker");
        File.WriteAllText(blocker, "a file where the log's folder should be");
        var engine = Engine(pc, out var remover, out _, Path.Combine(blocker, "cleanup.json"));
        Assert.True(engine.Preview(item).Allowed);
        var result = engine.Remove(item);
        Assert.Equal(CleanupOutcome.JournalUnavailable, result.Outcome);
        Assert.Empty(remover.Asked);
        Assert.True(pc.Files.Has(Roaming + @"\OldGame"));
    }

    [Fact]
    public void A_failed_move_is_logged_as_failed()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        remover.Fail = RemovalOutcome.PartlyMoved;
        Assert.True(engine.Preview(item).Allowed);
        var result = engine.Remove(item);
        Assert.Equal(CleanupOutcome.PartlyRemoved, result.Outcome);
        Assert.Equal(CleanupState.Partly, Assert.Single(engine.History).State);
    }

    // ---- Run values and the journal ----------------------------------------------------------------------

    private static (PretendSources Pc, Leftover Item) GoneRunValue(PretendRunValues values)
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "GoneTray", @"%ProgramFiles%\Gone\tray.exe", Expandable: true));
        values.Write(new RunValue(RunKey.Run, "GoneTray", @"%ProgramFiles%\Gone\tray.exe", true));
        var item = new LeftoverFinder(pc.AsSources(), new LeftoverOptions { UtcNow = () => Now }).FindLeftovers().Items.Single(i => i.Kind == LeftoverKind.StartupEntry);
        return (pc, item);
    }

    [Fact]
    public void A_run_value_is_removed_logged_and_put_back_exactly()
    {
        var values = new PretendRunValues();
        var (pc, item) = GoneRunValue(values);
        string journal = Path.Combine(_temp, "cleanup.json");
        var engine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(journal));

        Assert.Equal(LeftoverAction.RemoveRunValue, item.Action);
        var preview = engine.Preview(item);
        Assert.True(preview.Allowed, preview.Message);
        Assert.NotNull(values.Read(RunKey.Run, "GoneTray"));

        var removed = engine.Remove(item);
        Assert.True(removed.Success, removed.Message);
        Assert.Null(values.Read(RunKey.Run, "GoneTray"));

        // Read back from disk by a new journal: the round trip keeps every field.
        var entry = Assert.Single(new CleanupJournal(journal).Entries);
        Assert.Equal(CleanupState.Done, entry.State);
        Assert.Equal(RunKey.Run, entry.RunKey);
        Assert.Equal("GoneTray", entry.ValueName);
        Assert.Equal(@"%ProgramFiles%\Gone\tray.exe", entry.ValueData);
        Assert.True(entry.ValueExpandable);
        Assert.Equal(removed.Entry!.Time, entry.Time);

        var engine2 = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(journal));
        var dry = engine2.PutBack(entry.Id, dryRun: true);
        Assert.Equal(CleanupOutcome.WouldPutBack, dry.Outcome);
        Assert.Null(values.Read(RunKey.Run, "GoneTray"));

        var back = engine2.PutBack(entry.Id);
        Assert.True(back.Success, back.Message);
        Assert.Equal(new RunValue(RunKey.Run, "GoneTray", @"%ProgramFiles%\Gone\tray.exe", true), values.Read(RunKey.Run, "GoneTray"));
        Assert.Equal(CleanupState.PutBack, new CleanupJournal(journal).Entries.Single().State);
        Assert.Equal(CleanupOutcome.NothingToPutBack, engine2.PutBack(entry.Id).Outcome);
    }

    [Fact]
    public void Put_back_never_overwrites_a_value_that_is_there_again()
    {
        var values = new PretendRunValues();
        var (pc, item) = GoneRunValue(values);
        var engine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(Path.Combine(_temp, "cleanup.json")));
        engine.Preview(item);
        var entry = engine.Remove(item).Entry!;
        values.Write(new RunValue(RunKey.Run, "GoneTray", @"C:\New\tray.exe", false));
        var result = engine.PutBack(entry.Id);
        Assert.Equal(CleanupOutcome.AlreadyThere, result.Outcome);
        Assert.Equal(@"C:\New\tray.exe", values.Read(RunKey.Run, "GoneTray")!.Data);
    }

    [Fact]
    public void A_run_value_whose_target_came_back_or_that_changed_is_not_removed()
    {
        var values = new PretendRunValues();
        var (pc, item) = GoneRunValue(values);
        var engine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(Path.Combine(_temp, "cleanup.json")));
        Assert.True(engine.Preview(item).Allowed);
        values.Write(new RunValue(RunKey.Run, "GoneTray", @"C:\Other\tray.exe", false));
        Assert.Equal(CleanupOutcome.ChangedSincePreview, engine.Remove(item).Outcome);
        Assert.NotNull(values.Read(RunKey.Run, "GoneTray"));
        Assert.Empty(engine.History);
    }

    [Fact]
    public void Put_back_refuses_files_and_damaged_entries()
    {
        var (pc, item) = OldFolder();
        string journal = Path.Combine(_temp, "cleanup.json");
        var engine = Engine(pc, out _, out var values, journal);
        engine.Preview(item);
        var file = engine.Remove(item).Entry!;
        var refused = engine.PutBack(file.Id);
        Assert.Equal(CleanupOutcome.NothingToPutBack, refused.Outcome);
        Assert.Contains("Recycle Bin", refused.Message);
        Assert.Equal(CleanupOutcome.UnknownEntry, engine.PutBack("nope").Outcome);

        // A hand-edited entry with a control character in the name is refused unread.
        var forgedJournal = new CleanupJournal(Path.Combine(_temp, "forged.json"));
        var forged = new CleanupEntry { Id = "f", Action = LeftoverAction.RemoveRunValue, RunKey = RunKey.Run, ValueName = "a\nb", ValueData = "x", State = CleanupState.Done };
        Assert.True(forgedJournal.Add(forged, DateTimeOffset.Now));
        var forgedEngine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, forgedJournal);
        Assert.Equal(CleanupOutcome.NothingToPutBack, forgedEngine.PutBack("f").Outcome);
        Assert.Empty(values.Values);
    }

    [Fact]
    public void A_removal_cut_short_is_found_as_interrupted_at_the_next_start()
    {
        string path = Path.Combine(_temp, "cleanup.json");
        var journal = new CleanupJournal(path);
        Assert.True(journal.Add(new CleanupEntry { Id = "p", Title = "x", Path = @"C:\x", State = CleanupState.Pending, Time = DateTimeOffset.Now }, DateTimeOffset.Now));
        var again = new CleanupJournal(path);
        var entry = Assert.Single(again.Entries);
        Assert.Equal(CleanupState.Interrupted, entry.State);
        Assert.Contains("Recycle Bin", entry.Outcome);
    }

    [Fact]
    public void Log_lines_never_carry_the_account_name()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string scrubbed = CleanupEngine.Scrub(Path.Combine(profile, @"AppData\Roaming\OldGame"));
        Assert.StartsWith("%USERPROFILE%", scrubbed);
        Assert.DoesNotContain(Environment.UserName, scrubbed, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("User")]
    [InlineData("Profile")]
    [InlineData("File")]
    [InlineData("user")]
    [InlineData("USERPROFILE")]
    public void An_account_named_like_part_of_the_marker_leaves_the_marker_whole(string user)
    {
        string profile = $@"C:\Users\{user}";
        Assert.Equal(@"%USERPROFILE%\AppData\Roaming\OldGame", CleanupEngine.Scrub($@"{profile}\AppData\Roaming\OldGame", profile, user));
        // The name is still taken out wherever else it stands, and another account's folder is still covered.
        Assert.Equal(@"%USERPROFILE%\Saved by %USERNAME%\x", CleanupEngine.Scrub($@"{profile}\Saved by {user}\x", profile, user));
        Assert.Equal(@"%USERPROFILE%\x and %USERPROFILE%\y", CleanupEngine.Scrub($@"{profile}\x and D:\Users\Other\y", profile, user));
    }

    [Fact]
    public void Real_run_values_round_trip_under_a_test_key()
    {
        const string Parent = @"Software\PcTunerTest";
        using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            root.CreateSubKey(Parent + @"\Run")!.Dispose();
        try
        {
            var values = new WindowsRunValues(Parent);
            values.Write(new RunValue(RunKey.Run, "GoneTray", @"%SystemDrive%\PcTunerTestMissing\tray.exe", true));
            var pc = Pc();
            pc.AddProgram("Something Else");
            var item = new Leftover
            {
                Kind = LeftoverKind.StartupEntry, Title = "GoneTray", Action = LeftoverAction.RemoveRunValue, RunKey = RunKey.Run,
                ValueName = "GoneTray", ValueData = @"%SystemDrive%\PcTunerTestMissing\tray.exe",
            };
            var engine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(Path.Combine(_temp, "cleanup.json")));
            Assert.True(engine.Preview(item).Allowed);
            var removed = engine.Remove(item);
            Assert.True(removed.Success, removed.Message);
            Assert.Null(values.Read(RunKey.Run, "GoneTray"));
            Assert.True(engine.PutBack(removed.Entry!.Id).Success);
            Assert.Equal(new RunValue(RunKey.Run, "GoneTray", @"%SystemDrive%\PcTunerTestMissing\tray.exe", true), values.Read(RunKey.Run, "GoneTray"));
        }
        finally
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            root.DeleteSubKeyTree(Parent, throwOnMissingSubKey: false);
        }
    }

    // ---- A program's own folder, whatever its shape -----------------------------------------------------

    private static Leftover ForgedFolder(string path) =>
        new() { Kind = LeftoverKind.ProgramFolder, Title = Path.GetFileName(path), Path = path, Action = LeftoverAction.Recycle };

    [Theory]
    [InlineData("Cubes", "Blox Player for pat")] // the structure alone decides: no name in common
    [InlineData("Roblox", "Roblox Player for pat")]
    public void A_program_installed_in_a_version_folder_owns_everything_beside_it(string top, string program)
    {
        // Roblox's shape: a per-user entry whose install location is Roblox\Versions\version-..., and the
        // program's own data (rbx-storage, ClientSettings) beside Versions.
        var pc = Pc();
        string root = $@"{Local}\{top}", version = root + @"\Versions\version-78712d8739f34cb9";
        pc.AddProgram(program, "Blox Corporation", location: version, uninstall: $"\"{version}\\PlayerInstaller.exe\" -uninstall", machineWide: false);
        pc.Files.File(version + @"\PlayerInstaller.exe");
        var parent = pc.AddFolder(root, FolderArea.LocalAppData);
        foreach (string child in new[] { "Versions", "rbx-storage", "ClientSettings", "UniversalApp", "OTAPatchBackups" })
            pc.AddFolder($@"{root}\{child}", FolderArea.LocalAppData, parent.Name, bytes: 5000);

        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.ProgramFolder);

        // A hand-made item for one of them is refused at the first press, as the second would.
        var engine = Engine(pc, out var remover, out _);
        var preview = engine.Preview(ForgedFolder(root + @"\rbx-storage"));
        Assert.False(preview.Allowed);
        Assert.Contains($"inside {root}", preview.Message);
        Assert.Empty(remover.Asked);
    }

    [Theory]
    [InlineData("Talk", "Meet Workplace")]
    [InlineData("Zoom", "Zoom Workplace")]
    public void A_program_installed_in_a_bin_folder_owns_its_other_folders(string top, string program)
    {
        // Zoom's shape: install location Zoom\bin, uninstaller in Zoom\uninstall, downloads in Zoom\ZoomDownload.
        var pc = Pc();
        string root = $@"{Roaming}\{top}";
        pc.AddProgram(program, "Talk Communications, Inc.", location: root + @"\bin", uninstall: $"\"{root}\\uninstall\\Installer.exe\" /uninstall", machineWide: false);
        pc.Files.File(root + @"\uninstall\Installer.exe");
        var parent = pc.AddFolder(root, FolderArea.RoamingAppData);
        foreach (string child in new[] { "bin", "uninstall", top + "Download", "data" })
            pc.AddFolder($@"{root}\{child}", FolderArea.RoamingAppData, parent.Name);

        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.ProgramFolder);
        var engine = Engine(pc, out var remover, out _);
        Assert.False(engine.Preview(ForgedFolder($@"{root}\{top}Download")).Allowed);
        Assert.False(engine.Preview(ForgedFolder(root)).Allowed);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void Ownership_tells_a_publisher_folder_from_a_programs_own()
    {
        var studio = new InstalledProgram { Key = "k1", MachineWide = true, DisplayName = "Studio Pro", Publisher = "Contoso" };
        var paint = new InstalledProgram { Key = "k2", MachineWide = true, DisplayName = "Paint Plus", Publisher = "Contoso" };
        var zoom = new InstalledProgram { Key = "k3", MachineWide = false, DisplayName = "Meet Workplace" };
        Assert.Equal(FolderOwner.Publisher, Ownership.Judge(@"C:\P\Contoso", [new(@"C:\P\Contoso\Studio", studio), new(@"C:\P\Contoso\Paint\bin", paint)], out _));
        Assert.Equal(FolderOwner.Program, Ownership.Judge(@"C:\P\Contoso\Studio\Plugins", [new(@"C:\P\Contoso\Studio", studio)], out _));
        Assert.Equal(FolderOwner.Program, Ownership.Judge(@"C:\P\Talk", [new(@"C:\P\Talk\bin", zoom)], out _));
        Assert.Equal(FolderOwner.Program, Ownership.Judge(@"C:\P\Talk", [new(@"C:\P\Talk\Meet", zoom), new(@"C:\P\Talk\uninstall", zoom)], out _));
        Assert.Equal(FolderOwner.Program, Ownership.Judge(@"C:\P\Studio", [new(@"C:\P\Studio\Studio Pro", studio)], out _)); // named like it
        Assert.Equal(FolderOwner.None, Ownership.Judge(@"C:\P\Other", [new(@"C:\P\Contoso\Studio", studio)], out _));
    }

    // ---- In use, recent, links ---------------------------------------------------------------------------

    [Fact]
    public void A_trace_folder_something_still_starts_or_that_changed_lately_is_not_offered()
    {
        var pc = Pc();
        pc.AddProgram("Other Program");
        pc.AddFolder(Roaming + @"\Contoso Studio", FolderArea.RoamingAppData);
        pc.Files.File(Roaming + @"\Contoso Studio\agent.exe");
        pc.Tasks.Add(new TaskEntry(@"\Contoso Agent", true, [Roaming + @"\Contoso Studio\agent.exe"]));
        pc.AddFolder(Local + @"\Contoso Studio", FolderArea.LocalAppData, writeUtc: Now.AddDays(-5));

        var folders = Finder(pc).FindTraces("Contoso Studio").Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        var used = folders.Single(i => i.Path == Roaming + @"\Contoso Studio");
        Assert.Equal(LeftoverAction.Nothing, used.Action);
        Assert.Contains(@"the scheduled task \Contoso Agent", used.ManualStep);
        Assert.Contains("Remove those first", used.ManualStep);
        var fresh = folders.Single(i => i.Path == Local + @"\Contoso Studio");
        Assert.Equal(LeftoverAction.Nothing, fresh.Action);
        Assert.Contains("changed 5 days ago", fresh.ManualStep);
        Assert.All(folders, f => Assert.Equal(Confidence.Weak, f.Confidence)); // under AppData: weak, even by an exact name
        Assert.All(folders, f => Assert.Equal(LeftoverFinder.AppDataNote, f.Evidence[0]));
    }

    [Fact]
    public void The_second_press_refuses_a_folder_something_now_points_into()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.File(Roaming + @"\OldGame\launcher.exe");
        pc.Shortcuts.Add(new ShortcutEntry(@"C:\Users\pat\Desktop\Old Game.lnk", ShortcutPlace.Desktop, Roaming + @"\OldGame\launcher.exe"));
        var result = engine.Remove(item);
        Assert.Equal(CleanupOutcome.ChangedSincePreview, result.Outcome);
        Assert.Contains("the shortcut \"Old Game\"", result.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_second_press_refuses_a_folder_that_changed_lately_or_a_source_it_cannot_read()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        pc.Files.File(Roaming + @"\OldGame\save2.dat", 10, DateTime.UtcNow.AddDays(-2));
        var recent = engine.Remove(item);
        Assert.Equal(CleanupOutcome.ChangedSincePreview, recent.Outcome);
        Assert.Contains("changed 2 days ago", recent.Message);

        pc.Files.Remove(Roaming + @"\OldGame\save2.dat");
        Assert.True(engine.Preview(item).Allowed);
        pc.Broken.Add("tasks");
        var unread = engine.Remove(item);
        Assert.False(unread.Success);
        Assert.Contains("scheduled tasks could not be read", unread.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_second_press_walks_the_folder_before_listing_what_runs_from_it()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        // A program starts from the folder while it is being walked: the guard, read after the walk, sees it.
        pc.Files.Measuring = _ =>
        {
            pc.Files.File(Roaming + @"\OldGame\game.exe");
            pc.Processes.Add(new RunningProcess(4243, "game.exe", Roaming + @"\OldGame\game.exe"));
        };
        var result = engine.Remove(item);
        Assert.False(result.Success);
        Assert.Contains("game.exe (process 4243)", result.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void The_second_press_reads_the_running_programs_again_after_its_other_checks()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        Assert.True(engine.Preview(item).Allowed);
        // A program loads a file from the folder while the other sources are being read, after the first guard.
        pc.Reading = name =>
        {
            if (name != "processes" || pc.Modules.ContainsKey(56)) return;
            pc.Files.File(Roaming + @"\OldGame\plugin.dll");
            pc.Processes.Add(new RunningProcess(56, "host.exe", @"C:\Program Files\Host\host.exe"));
            pc.Modules[56] = [Roaming + @"\OldGame\plugin.dll"];
        };
        var result = engine.Remove(item);
        Assert.False(result.Success);
        Assert.Contains("host.exe (process 56) has", result.Message);
        Assert.Empty(remover.Asked);
        Assert.Empty(engine.History);
    }

    [Fact]
    public void A_run_value_whose_program_is_found_as_windows_reads_the_command_is_not_removed()
    {
        var values = new PretendRunValues();
        var pc = Pc();
        pc.AddProgram("Something Else");
        const string Command = @"C:\Apps\site.com tools\x.exe --tray";
        pc.Files.File(@"C:\Apps\site.com tools\x.exe");
        values.Write(new RunValue(RunKey.Run, "Site tools", Command, false));
        var item = new Leftover
        {
            Kind = LeftoverKind.StartupEntry, Title = "Site tools", Action = LeftoverAction.RemoveRunValue, RunKey = RunKey.Run,
            ValueName = "Site tools", ValueData = Command,
        };
        var engine = new CleanupEngine(pc.AsSources(), new PretendRemover(pc.Files), values, new CleanupJournal(Path.Combine(_temp, "cleanup.json")));
        var preview = engine.Preview(item);
        Assert.False(preview.Allowed);
        Assert.Equal(CleanupOutcome.ChangedSincePreview, preview.Outcome);
        Assert.NotNull(values.Read(RunKey.Run, "Site tools"));
    }

    [Fact]
    public void A_real_program_running_from_a_folder_is_found_through_a_junction_to_it()
    {
        if (Environment.ProcessPath is not { } exe || Path.GetDirectoryName(exe) is not { } folder) return;
        string junction = Path.Combine(_temp, "to-runner");
        if (!Junction(junction, folder)) return;
        try
        {
            var (files, _) = new WindowsProcessList().InUseUnder(junction);
            var mine = files.Where(f => f.Pid == Environment.ProcessId).ToList();
            Assert.NotEmpty(mine);
            Assert.All(mine, f => Assert.True(PathGuard.SameOrUnder(f.Path, junction), f.Path)); // in the form the guard compares
        }
        finally
        {
            Directory.Delete(junction); // the junction only, never what it points to
        }
        Assert.True(File.Exists(exe));
    }

    [Fact]
    public void A_folder_holding_a_link_is_listed_but_never_offered_and_never_removed()
    {
        var pc = Pc();
        pc.AddProgram("Something Else");
        pc.AddFolder(Roaming + @"\OldGame", FolderArea.RoamingAppData);
        pc.Files.Folder(Roaming + @"\OldGame\Saves", link: true);
        pc.Files.File(Roaming + @"\OldGame\Saves\elsewhere.dat", 9_000_000); // what the link reaches: not counted

        var item = Finder(pc).FindLeftovers().Items.Single(i => i.Kind == LeftoverKind.ProgramFolder);
        Assert.Equal(LeftoverAction.ManualStep, item.Action);
        Assert.Contains("links or junctions", item.ManualStep);
        Assert.Equal(1000, item.SizeBytes);
        Assert.Equal(1, pc.Files.Measure(Roaming + @"\OldGame", DateTime.MaxValue, CancellationToken.None).Links);

        var engine = Engine(pc, out var remover, out _);
        var preview = engine.Preview(ForgedFolder(Roaming + @"\OldGame"));
        Assert.False(preview.Allowed);
        Assert.Contains("link", preview.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_folder_too_large_to_look_through_is_not_removed()
    {
        var (pc, item) = OldFolder();
        pc.Files.MeasureLimit = 1;
        var preview = Engine(pc, out var remover, out _).Preview(item);
        Assert.False(preview.Allowed);
        Assert.Contains("could not look through all of", preview.Message);
        Assert.Empty(remover.Asked);
    }

    [Fact]
    public void A_real_walk_counts_a_junction_inside_and_does_not_enter_it()
    {
        string folder = Path.Combine(_temp, "walked"), target = Path.Combine(_temp, "elsewhere");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(folder, "own.txt"), "12345");
        File.WriteAllText(Path.Combine(target, "theirs.txt"), new string('x', 4000));
        string junction = Path.Combine(folder, "link");
        if (!Junction(junction, target)) return; // the file system here cannot make one
        try
        {
            var m = new WindowsFileFacts().Measure(folder, DateTime.UtcNow.AddSeconds(10), CancellationToken.None);
            Assert.Equal(1, m.Links);
            Assert.Equal(1, m.Files);
            Assert.Equal(5, m.Bytes);
            Assert.True(m.Complete);

            // A file reached through the junction has the real folder as its final path.
            Assert.Equal(Path.GetFullPath(Path.Combine(target, "theirs.txt")), WindowsProcessList.FinalPath(Path.Combine(junction, "theirs.txt")), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(junction); // the junction only, never what it points to
        }
        Assert.True(File.Exists(Path.Combine(target, "theirs.txt")));
    }

    private static bool Junction(string junction, string target)
    {
        // mklink /J needs no administrator rights. The process is ours and ends by itself.
        using (var mklink = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c mklink /J \"{junction}\" \"{target}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
        {
            mklink.WaitForExit(10_000);
        }
        return Directory.Exists(junction);
    }

    // ---- Permanent removal and a removal that waits ------------------------------------------------------

    [Fact]
    public void A_removal_the_bin_did_not_receive_is_reported_as_permanent()
    {
        var before = new BinSize(10, 5000);
        var permanent = Recycler.Judge(@"C:\x", true, stillThere: false, null, false, 0, before, new BinSize(10, 5000));
        Assert.Equal(RemovalOutcome.DeletedPermanently, permanent.Outcome);
        Assert.True(permanent.Gone);
        Assert.Contains("removed permanently (you agreed to Windows' question)", permanent.Message);
        Assert.DoesNotContain("is in the Recycle Bin", permanent.Message);

        Assert.Equal(RemovalOutcome.Recycled, Recycler.Judge(@"C:\x", true, false, null, false, 0, before, new BinSize(11, 9000)).Outcome);
        Assert.Equal(RemovalOutcome.Recycled, Recycler.Judge(@"C:\x", false, false, null, false, 0, before, new BinSize(11, 5000)).Outcome); // a 0-byte file
        Assert.Equal(RemovalOutcome.Recycled, Recycler.Judge(@"C:\x", false, false, null, false, 0, before, null).Outcome);
        Assert.Equal(RemovalOutcome.Declined, Recycler.Judge(@"C:\x", false, true, null, true, 0, before, before).Outcome);
    }

    [Fact]
    public void A_permanent_removal_is_logged_as_such_and_is_not_offered_back_from_the_bin()
    {
        var (pc, item) = OldFolder();
        var engine = Engine(pc, out var remover, out _);
        remover.Fail = RemovalOutcome.DeletedPermanently;
        Assert.True(engine.Preview(item).Allowed);
        var result = engine.Remove(item);
        Assert.True(result.Success);
        Assert.Equal(CleanupOutcome.RemovedPermanently, result.Outcome);
        var entry = Assert.Single(engine.History);
        Assert.Equal(CleanupState.Done, entry.State);
        Assert.True(entry.Permanent);
        Assert.True(new CleanupJournal(Path.Combine(_temp, "cleanup.json")).Entries.Single().Permanent);
        Assert.Contains("removed permanently", engine.PutBack(entry.Id).Message);
    }

    private sealed class WaitingRemover(PretendFileFacts files) : IRemover
    {
        public readonly ManualResetEventSlim Entered = new(), Release = new();

        public RemovalResult Recycle(string path, GuardContext guard)
        {
            Entered.Set();
            Release.Wait(TimeSpan.FromSeconds(30));
            files.Remove(path);
            return new(RemovalOutcome.Recycled, $"{path} is in the Recycle Bin.");
        }
    }

    [Fact]
    public async Task While_windows_moves_an_item_other_calls_answer_at_once()
    {
        var (pc, item) = OldFolder();
        var remover = new WaitingRemover(pc.Files);
        var engine = new CleanupEngine(pc.AsSources(), remover, new PretendRunValues(), new CleanupJournal(Path.Combine(_temp, "cleanup.json")));
        Assert.True(engine.Preview(item).Allowed);
        var removing = Task.Run(() => engine.Remove(item));
        Assert.True(remover.Entered.Wait(TimeSpan.FromSeconds(10)));

        var clock = Stopwatch.StartNew();
        var busy = engine.Preview(item);
        Assert.Equal(CleanupOutcome.Busy, busy.Outcome);
        Assert.Contains("waiting for Windows", busy.Message);
        Assert.Equal(CleanupOutcome.Busy, engine.Remove(item).Outcome);
        Assert.Equal(CleanupOutcome.Busy, engine.PutBack("x").Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));

        remover.Release.Set();
        Assert.Equal(CleanupOutcome.Removed, (await removing.WaitAsync(TimeSpan.FromSeconds(10))).Outcome);
        Assert.Equal(CleanupOutcome.NotPreviewed, engine.Remove(item).Outcome); // no longer busy
    }

    // ---- Command lines read as Windows reads them --------------------------------------------------------

    [Fact]
    public void An_unquoted_command_takes_the_first_prefix_that_is_there()
    {
        var pc = Pc();
        const string Command = @"C:\Apps\site.com tools\x.exe --tray";
        var probe = CommandLine.ProbeWith(pc.Files);
        string? Of() => CommandLine.ImageOf(Command, s => s, probe);

        Assert.Equal(@"C:\Apps\site.com", Of()); // nothing there: the first with a program extension, missing
        pc.Files.File(@"C:\Apps\site.com tools\x.exe");
        Assert.Equal(@"C:\Apps\site.com tools\x.exe", Of());
        pc.Files.File(@"C:\Apps\site.com");
        Assert.Equal(@"C:\Apps\site.com", Of()); // Windows would start this one first
        pc.Files.Remove(@"C:\Apps\site.com");
        pc.Files.Refused.Add(@"C:\Apps\site.com tools");
        Assert.Equal(@"C:\Apps\site.com tools\x.exe", Of()); // cannot be checked: never taken as missing
        Assert.Equal(@"C:\Apps\site.com", CommandLine.ImageOf(Command, s => s)); // without a probe, as before

        // A start-up value with that command is not reported while its program is there.
        pc.Files.Refused.Clear();
        pc.AddProgram("Something Else");
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "Site tools", Command));
        Assert.DoesNotContain(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.StartupEntry);
        pc.Files.Remove(@"C:\Apps\site.com tools\x.exe");
        Assert.Contains(Finder(pc).FindLeftovers().Items, i => i.Kind == LeftoverKind.StartupEntry && i.Path == @"C:\Apps\site.com");
    }

    [Fact]
    public void A_folder_prefix_is_not_a_program()
    {
        var pc = Pc();
        pc.Files.Folder(@"C:\Tools\run.exe"); // a folder, named like a program
        pc.Files.File(@"C:\Tools\run.exe tool\real.exe");
        Assert.Equal(@"C:\Tools\run.exe tool\real.exe", CommandLine.ImageOf(@"C:\Tools\run.exe tool\real.exe -x", s => s, CommandLine.ProbeWith(pc.Files)));
    }

    // ---- Groups and matching -----------------------------------------------------------------------------

    [Fact]
    public void Every_item_has_a_group_and_saved_data_is_weak_and_warns_first()
    {
        var pc = BrokenPc();
        pc.AddFolder(Roaming + @"\OldGame", FolderArea.RoamingAppData);
        pc.AddFolder(Local + @"\Programs\OldTool", FolderArea.UserProgramFiles);
        pc.AddFolder(@"C:\Program Files\Tailspin", FolderArea.ProgramFiles);
        var items = Finder(pc).FindLeftovers().Items.Concat(Finder(ContosoPc(true)).FindTraces("Contoso Studio").Items).ToList();

        Assert.All(items, i => Assert.Contains(i.Group, LeftoverGroup.All));
        Assert.Contains(items, i => i.Kind == LeftoverKind.Process && i.Group == LeftoverGroup.RunningPrograms);
        Assert.Contains(items, i => i.Kind == LeftoverKind.InstalledProgram && i.Group == LeftoverGroup.InstalledPrograms);
        var saved = items.Single(i => i.Path == Roaming + @"\OldGame");
        Assert.Equal(LeftoverGroup.SavedData, saved.Group);
        Assert.Equal(LeftoverFinder.AppDataNote, saved.Evidence[0]);
        Assert.Contains("saved games", saved.Evidence[0]);
        Assert.True(LeftoverGroup.FoldedByDefault(saved.Group));
        var userProgram = items.Single(i => i.Path == Local + @"\Programs\OldTool");
        Assert.Equal(LeftoverGroup.ProgramFolders, userProgram.Group);
        Assert.Equal(Confidence.Weak, userProgram.Confidence); // under AppData, so weak
        Assert.Equal(LeftoverGroup.ProgramFolders, items.Single(i => i.Path == @"C:\Program Files\Tailspin").Group);
        Assert.All(items.Where(i => i.Kind == LeftoverKind.ProgramFolder && i.Path!.Contains(@"\AppData\", StringComparison.Ordinal)),
            i => Assert.Equal(Confidence.Weak, i.Confidence));
    }

    [Theory]
    [InlineData("Endor_AG_Fanatec", "FANATEC driver package", "Corsair Fanatec", true)]
    [InlineData("Endor_AG_Fanatec", "FanatecApp", "Endor AG", true)] // the publisher's word
    [InlineData("Wingtip Saves", "Wingtip Toys Racing", "", true)]
    [InlineData("Contoso Games", "Fabrikam Games", "Fabrikam", false)] // only a common word
    [InlineData("Tool", "Tool Kit Pro", "", true)] // the same name, however short
    [InlineData("Northwind 2", "Adventure 2", "", false)] // numbers mean nothing
    public void A_shared_distinctive_word_ties_a_folder_to_a_program(string folder, string program, string publisher, bool tied) =>
        Assert.Equal(tied, NameMatch.Ties(folder, new InstalledProgram { Key = "k", MachineWide = true, DisplayName = program, Publisher = publisher }));

    [Fact]
    public void The_account_name_ties_nothing()
    {
        string account = Environment.UserName;
        if (account.Length < 4) return;
        Assert.False(NameMatch.SharesWord($"{account} Saves", $"Roblox Player for {account}"));
    }

    [Fact]
    public void A_folder_sharing_a_word_with_an_installed_program_is_not_reported_but_a_common_word_is_not_enough()
    {
        var pc = Pc();
        pc.AddProgram("FANATEC driver package", "Corsair Fanatec");
        pc.AddProgram("Fabrikam Games Launcher", "Fabrikam");
        pc.AddFolder(Local + @"\Endor_AG_Fanatec", FolderArea.LocalAppData);
        pc.AddFolder(Local + @"\Contoso Games", FolderArea.LocalAppData);
        var folders = Finder(pc).FindLeftovers().Items.Where(i => i.Kind == LeftoverKind.ProgramFolder).ToList();
        Assert.Equal([Local + @"\Contoso Games"], folders.Select(i => i.Path!));
        var engine = Engine(pc, out _, out _);
        Assert.Contains("FANATEC driver package", engine.Preview(ForgedFolder(Local + @"\Endor_AG_Fanatec")).Message);
    }
}
