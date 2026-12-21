using System.IO;
using PcTuner.Core.Cleanup;

namespace PcTuner.App;

/// <summary>
/// The demo's pretend PC for the Leftovers section (<c>--demo</c>): an account named Alex (as on the demo's drive
/// map) with a few programs installed and the traces of a few removed ones, in every group. The real finder and
/// the real engine run over it, with a pretend Recycle Bin and pretend Run keys, so the demo shows exactly what
/// the page does and touches nothing on the PC. The engine's removal log goes to a file of its own in the temp
/// folder, never to the data folder's <c>cleanup.json</c>.
/// </summary>
public sealed class DemoLeftovers : ILeftoverSource
{
    private const long Mb = 1L << 20, Kb = 1L << 10;
    private const string Profile = @"C:\Users\Alex";
    private const string Roaming = Profile + @"\AppData\Roaming";
    private const string Local = Profile + @"\AppData\Local";

    private readonly PretendSources _pc = new();
    private readonly PretendRunValues _run = new();
    private readonly CleanupEngine _engine;
    private readonly object _gate = new();
    private readonly TimeSpan _findTime;

    public DemoLeftovers(TimeSpan? findTime = null, string? journalPath = null)
    {
        _findTime = findTime ?? TimeSpan.FromSeconds(1.2);
        Build(DateTime.UtcNow);
        string journal = journalPath ?? Path.Combine(Path.GetTempPath(), "PcTuner-demo", $"cleanup-{Environment.ProcessId}.json");
        _engine = new CleanupEngine(_pc.AsSources(), new PretendRemover(_pc.Files), _run, new CleanupJournal(journal));
        if (journalPath is null)
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { File.Delete(journal); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            };
    }

    public bool Pretend => true;

    /// <summary>The pretend PC itself, for tests.</summary>
    public PretendSources Pc => _pc;

    public LeftoverReport FindLeftovers(CancellationToken cancel)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Pause(cancel);
        lock (_gate) return new LeftoverFinder(_pc.AsSources()).FindLeftovers(cancel) with { Elapsed = clock.Elapsed };
    }

    public LeftoverReport FindTraces(string programName, CancellationToken cancel)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Pause(cancel);
        lock (_gate) return new LeftoverFinder(_pc.AsSources()).FindTraces(programName, cancel) with { Elapsed = clock.Elapsed };
    }

    public CleanupPreview Preview(Leftover item)
    {
        Thread.Sleep(250);
        lock (_gate) return _engine.Preview(item);
    }

    public CleanupResult Remove(Leftover item)
    {
        Thread.Sleep(700);
        lock (_gate) return _engine.Remove(item);
    }

    public CleanupPreview PreviewPath(string path, bool isFolder, long bytes)
    {
        Thread.Sleep(250);
        lock (_gate)
        {
            // The demo's drive map is made up apart from this pretend PC: what it shows is put there, as it shows it.
            if (path.Length > 3 && !_pc.Files.Has(path) && (path[0] is 'C' or 'D' or 'c' or 'd'))
            {
                var when = DateTime.UtcNow.AddDays(-90);
                if (isFolder)
                {
                    _pc.Files.Folder(path, when);
                    _pc.Files.File(path + @"\data.bin", Math.Max(1, bytes), when);
                }
                else _pc.Files.File(path, Math.Max(1, bytes), when);
            }
            return _engine.PreviewPath(path);
        }
    }

    public CleanupResult RemovePath(string path)
    {
        Thread.Sleep(700);
        lock (_gate) return _engine.RemovePath(path);
    }

    public CleanupResult PutBack(string entryId)
    {
        lock (_gate) return _engine.PutBack(entryId);
    }

    public IReadOnlyList<CleanupEntry> History => _engine.History;

    private void Pause(CancellationToken cancel)
    {
        // As long as a short scan, so the progress and Cancel can be seen.
        if (_findTime > TimeSpan.Zero) cancel.WaitHandle.WaitOne(_findTime);
        cancel.ThrowIfCancellationRequested();
    }

    private void Build(DateTime now)
    {
        var pc = _pc;
        var folders = PretendKnownFolders.Typical("Alex");
        pc.Folders.Folders.Clear();
        foreach (var (k, v) in folders.Folders) pc.Folders.Folders[k] = v;
        pc.Folders.Profiles.Clear();
        pc.Folders.Profiles.AddRange(folders.Profiles);
        pc.OwnFolders.Clear();
        pc.OwnFolders.AddRange([@"C:\Program Files\PcTuner", Local + @"\PcTuner"]);

        DateTime old = now.AddDays(-420), older = now.AddDays(-900), recent = now.AddDays(-3);
        pc.Files.DefaultWriteUtc = old;
        foreach (string f in new[] { @"C:\Windows\System32", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData", Roaming, Local, Profile + @"\AppData\LocalLow",
                     Local + @"\Programs", Profile + @"\Desktop", Profile + @"\Documents", @"C:\Users\Public\Desktop", @"C:\Program Files\PcTuner", @"D:\SteamLibrary",
                     Roaming + @"\Microsoft\Windows\Start Menu\Programs", @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs" })
            pc.Files.Folder(f, recent);

        // Installed and in use: these are never listed, and their folders show the finder is careful.
        pc.Files.Folder(@"C:\Program Files\Fabrikam Mail", recent).File(@"C:\Program Files\Fabrikam Mail\fmail.exe", 48 * Mb, recent).File(@"C:\Program Files\Fabrikam Mail\uninstall.exe", 2 * Mb, recent);
        pc.AddProgram("Fabrikam Mail", "Fabrikam", @"C:\Program Files\Fabrikam Mail", @"""C:\Program Files\Fabrikam Mail\uninstall.exe""");
        pc.Files.Folder(Local + @"\Programs\Wingtip Chat", recent).File(Local + @"\Programs\Wingtip Chat\wingtip.exe", 96 * Mb, recent).File(Local + @"\Programs\Wingtip Chat\Uninstall Wingtip Chat.exe", 1 * Mb, recent);
        pc.AddProgram("Wingtip Chat", "Wingtip", Local + @"\Programs\Wingtip Chat", $@"""{Local}\Programs\Wingtip Chat\Uninstall Wingtip Chat.exe""", machineWide: false);
        pc.Processes.Add(new RunningProcess(5120, "wingtip.exe", Local + @"\Programs\Wingtip Chat\wingtip.exe"));

        // OldLauncher: uninstalled by deleting its folder, so its entry, shortcut, start-up value and helper are left.
        pc.AddProgram("OldLauncher", "Northwind Games", @"C:\Program Files (x86)\OldLauncher", @"""C:\Program Files (x86)\OldLauncher\uninst.exe""");
        string desktopLink = Profile + @"\Desktop\OldLauncher.lnk";
        pc.Files.File(desktopLink, 2 * Kb, old);
        pc.Shortcuts.Add(new ShortcutEntry(desktopLink, ShortcutPlace.Desktop, @"C:\Program Files (x86)\OldLauncher\launcher.exe"));
        pc.Startup.Add(new StartupEntry(StartupPlace.UserRun, "OldLauncherUpdate", @"""C:\Program Files (x86)\OldLauncher\updater.exe"" --background"));
        _run.Write(new RunValue(RunKey.Run, "OldLauncherUpdate", @"""C:\Program Files (x86)\OldLauncher\updater.exe"" --background", false));
        pc.Processes.Add(new RunningProcess(7344, "launcherhelper.exe", @"C:\Program Files (x86)\OldLauncher\launcherhelper.exe"));

        // Tailspin Toolbar: an entry whose install folder went away.
        pc.AddProgram("Tailspin Toolbar", "Tailspin Toys", @"C:\Program Files\Tailspin Toolbar", @"""C:\ProgramData\Tailspin\setup.exe"" /uninstall");
        pc.Files.Folder(@"C:\ProgramData\Tailspin", old).File(@"C:\ProgramData\Tailspin\setup.exe", 3 * Mb, old);

        // Contoso VPN: removed, but its folder, service, task and an all-users shortcut stay.
        Folder(pc, @"C:\Program Files\Contoso VPN", FolderArea.ProgramFiles, older, ("drivers\\readme.txt", 4 * Kb), ("config\\profiles.xml", 22 * Kb), ("logs\\vpn-2024-08.log", 3 * Mb), ("ui\\resources.pak", 61 * Mb));
        pc.Services.Add(new ServiceEntry("ContosoVpnSvc", "Contoso VPN Service", @"""C:\Program Files\Contoso VPN\vpnsvc.exe""", false, "Automatic"));
        pc.Tasks.Add(new TaskEntry(@"\Contoso\VPN update check", true, [@"""C:\Program Files\Contoso VPN\vpnupdate.exe"" /check"]));
        string commonLink = @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Contoso VPN.lnk";
        pc.Files.File(commonLink, 2 * Kb, older);
        pc.Shortcuts.Add(new ShortcutEntry(commonLink, ShortcutPlace.CommonStartMenu, @"C:\Program Files\Contoso VPN\vpnui.exe"));

        // Litware Sync: a machine-wide data folder.
        Folder(pc, @"C:\ProgramData\Litware Sync", FolderArea.ProgramData, old, ("state.db", 140 * Mb), ("cache\\blocks.bin", 380 * Mb));

        // Proseware Notes: a per-user program folder, unchanged for over a year: PcTuner can move this one.
        Folder(pc, Local + @"\Programs\Proseware Notes", FolderArea.UserProgramFiles, old, ("Proseware Notes.exe", 112 * Mb), ("resources\\app.asar", 74 * Mb), ("locales\\en-US.pak", 600 * Kb));
        string notesLink = Roaming + @"\Microsoft\Windows\Start Menu\Programs\Proseware Notes.lnk";
        pc.Files.File(notesLink, 2 * Kb, old);
        pc.Shortcuts.Add(new ShortcutEntry(notesLink, ShortcutPlace.StartMenu, Local + @"\Programs\Proseware Notes\Proseware Notes.exe.old"));

        // Saved data of games and programs no longer installed.
        Folder(pc, Roaming + @"\Starfall Demo", FolderArea.RoamingAppData, old, ("saves\\slot1.sav", 4 * Mb), ("saves\\slot2.sav", 4 * Mb), ("settings.ini", 3 * Kb));
        Folder(pc, Profile + @"\AppData\LocalLow\Blue Yonder Racing", FolderArea.LocalAppDataLow, older, ("Player.log", 180 * Kb), ("replays\\best-lap.rpl", 26 * Mb));
        Folder(pc, Local + @"\Adatum Paint", FolderArea.LocalAppData, older, ("brushes.dat", 9 * Mb), ("thumbnails.db", 41 * Mb));
        Folder(pc, Roaming + @"\Humongous Insurance Planner", FolderArea.RoamingAppData, now.AddDays(-260), ("profile.json", 12 * Kb));
    }

    private static void Folder(PretendSources pc, string path, FolderArea area, DateTime when, params (string Name, long Bytes)[] files)
    {
        pc.Files.Folder(path, when);
        foreach (var (name, bytes) in files)
        {
            string full = path + "\\" + name;
            if (Path.GetDirectoryName(full) is { } dir && dir.Length > path.Length) pc.Files.Folder(dir, when);
            pc.Files.File(full, bytes, when);
        }
        pc.CandidateFolders.Add(new CandidateFolder(path, area, null, when));
    }
}
