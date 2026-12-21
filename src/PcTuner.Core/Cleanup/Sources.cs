namespace PcTuner.Core.Cleanup;

/// <summary>One entry under an Uninstall key: what Windows' Installed apps lists.</summary>
public sealed record InstalledProgram
{
    /// <summary>Where the entry is, e.g. <c>HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{id}</c> (with "(32-bit view)" when from that view).</summary>
    public required string Key { get; init; }
    public required bool MachineWide { get; init; }
    public string DisplayName { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public string UninstallString { get; init; } = "";
    public string DisplayIcon { get; init; } = "";
    public string InstallDate { get; init; } = "";
    /// <summary>Not shown in Installed apps (no name, a system component, or an update of another entry). Used for matching only.</summary>
    public bool Hidden { get; init; }
}

/// <summary>Where a candidate folder was found.</summary>
public enum FolderArea
{
    ProgramFiles,
    ProgramFilesX86,
    ProgramData,
    RoamingAppData,
    LocalAppData,
    LocalAppDataLow,
    UserProgramFiles,
    StartMenu,
    CommonStartMenu,
}

/// <summary>A folder that might belong to a program: at the top of an area, or one level under a publisher folder.</summary>
public sealed record CandidateFolder(string Path, FolderArea Area, string? Parent, DateTime? LastWriteUtc)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>A service or, with <see cref="IsDriver"/>, a driver. Drivers are only used to see which folders are in use.</summary>
public sealed record ServiceEntry(string Name, string DisplayName, string CommandLine, bool Running, string StartType, bool IsDriver = false);

public sealed record TaskEntry(string Path, bool Enabled, IReadOnlyList<string> Commands);

public enum StartupPlace
{
    UserRun,
    UserRunOnce,
    MachineRun,
    MachineRunOnce,
    MachineRun32,
    MachineRunOnce32,
    UserStartupFolder,
    CommonStartupFolder,
}

/// <summary>
/// A program set to start with Windows. For a Run value <see cref="Data"/> is the command; for a Startup
/// folder item it is the item's full path and <see cref="Target"/> is what a shortcut points to.
/// </summary>
public sealed record StartupEntry(StartupPlace Place, string Name, string Data, bool Expandable = false, string? Target = null)
{
    public bool IsRunValue => Place is not (StartupPlace.UserStartupFolder or StartupPlace.CommonStartupFolder);
    public bool PerUser => Place is StartupPlace.UserRun or StartupPlace.UserRunOnce or StartupPlace.UserStartupFolder;
}

public enum ShortcutPlace
{
    StartMenu,
    CommonStartMenu,
    Desktop,
    PublicDesktop,
}

/// <summary>A .lnk file and what it points to. An empty target (an installer-advertised or app shortcut) is never judged.</summary>
public sealed record ShortcutEntry(string LinkPath, ShortcutPlace Place, string Target);

public sealed record RunningProcess(int Pid, string Name, string? ImagePath);

public interface IInstalledPrograms { IReadOnlyList<InstalledProgram> Read(CancellationToken cancel); }

public interface IProgramFolders { IReadOnlyList<CandidateFolder> Read(CancellationToken cancel); }

public interface IServiceList { IReadOnlyList<ServiceEntry> Read(CancellationToken cancel); }

public interface ITaskList { IReadOnlyList<TaskEntry> Read(CancellationToken cancel); }

public interface IStartupList { IReadOnlyList<StartupEntry> Read(CancellationToken cancel); }

public interface IShortcutList
{
    IReadOnlyList<ShortcutEntry> Read(CancellationToken cancel);
    /// <summary>The target of one .lnk file, read again; empty when it has none, null when it cannot be read.</summary>
    string? TargetOf(string linkPath);
}

public interface IProcessList
{
    /// <summary>Every process with the file it runs from, where Windows says.</summary>
    IReadOnlyList<RunningProcess> Read(CancellationToken cancel);

    /// <summary>
    /// Every image and loaded module of a running process at or under <paramref name="path"/>, and how many
    /// processes could not be looked into. Read fresh at each call.
    /// </summary>
    (IReadOnlyList<InUseFile> Files, int Uninspected) InUseUnder(string path);
}

/// <summary>A source that could not be read, said in a sentence, for the report.</summary>
public sealed class SourceException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Everything the finder and the engine read, in one place. <see cref="Windows"/> for the real PC.</summary>
public sealed class CleanupSources
{
    public required IKnownFolders Folders { get; init; }
    public required IFileFacts Files { get; init; }
    public required IInstalledPrograms Programs { get; init; }
    public required IProgramFolders ProgramFolders { get; init; }
    public required IServiceList Services { get; init; }
    public required ITaskList Tasks { get; init; }
    public required IStartupList Startup { get; init; }
    public required IShortcutList Shortcuts { get; init; }
    public required IProcessList Processes { get; init; }

    /// <summary>PcTuner's own install and data folders.</summary>
    public IReadOnlyList<string> OwnFolders { get; init; } = [];

    /// <summary>The real PC, read only.</summary>
    public static CleanupSources Windows()
    {
        var folders = new WindowsKnownFolders();
        var files = new WindowsFileFacts();
        return new CleanupSources
        {
            Folders = folders,
            Files = files,
            Programs = new WindowsInstalledPrograms(),
            ProgramFolders = new WindowsProgramFolders(folders),
            Services = new WindowsServiceList(),
            Tasks = new WindowsTaskList(),
            Startup = new WindowsStartupList(folders),
            Shortcuts = new WindowsShortcutList(folders),
            Processes = new WindowsProcessList(),
            OwnFolders = [AppContext.BaseDirectory, Store.DataFolder.Root],
        };
    }

    /// <summary>A guard context with a fresh list of what running processes use at or under <paramref name="path"/>.</summary>
    public GuardContext GuardFor(string path)
    {
        var (inUse, uninspected) = Processes.InUseUnder(path);
        return new GuardContext { Folders = Folders, Files = Files, OwnFolders = OwnFolders, InUse = inUse, UninspectedProcesses = uninspected };
    }
}

/// <summary>Every source as a list a test fills in.</summary>
public sealed class PretendSources : IInstalledPrograms, IProgramFolders, IServiceList, ITaskList, IStartupList, IShortcutList, IProcessList
{
    public PretendKnownFolders Folders { get; } = PretendKnownFolders.Typical();
    public PretendFileFacts Files { get; } = new();
    public List<InstalledProgram> Programs { get; } = [];
    public List<CandidateFolder> CandidateFolders { get; } = [];
    public List<ServiceEntry> Services { get; } = [];
    public List<TaskEntry> Tasks { get; } = [];
    public List<StartupEntry> Startup { get; } = [];
    public List<ShortcutEntry> Shortcuts { get; } = [];
    public List<RunningProcess> Processes { get; } = [];
    /// <summary>Loaded modules by process id.</summary>
    public Dictionary<int, List<string>> Modules { get; } = [];
    public List<string> OwnFolders { get; } = [@"C:\Program Files\PcTuner", @"C:\Users\pat\AppData\Local\PcTuner"];
    /// <summary>Sources that throw, to test a report with a gap.</summary>
    public HashSet<string> Broken { get; } = [];

    public CleanupSources AsSources() => new()
    {
        Folders = Folders, Files = Files, Programs = this, ProgramFolders = this, Services = this, Tasks = this, Startup = this,
        Shortcuts = this, Processes = this, OwnFolders = OwnFolders,
    };

    IReadOnlyList<InstalledProgram> IInstalledPrograms.Read(CancellationToken cancel) => Check("programs", Programs);
    IReadOnlyList<CandidateFolder> IProgramFolders.Read(CancellationToken cancel) => Check("folders", CandidateFolders);
    IReadOnlyList<ServiceEntry> IServiceList.Read(CancellationToken cancel) => Check("services", Services);
    IReadOnlyList<TaskEntry> ITaskList.Read(CancellationToken cancel) => Check("tasks", Tasks);
    IReadOnlyList<StartupEntry> IStartupList.Read(CancellationToken cancel) => Check("startup", Startup);
    IReadOnlyList<ShortcutEntry> IShortcutList.Read(CancellationToken cancel) => Check("shortcuts", Shortcuts);
    IReadOnlyList<RunningProcess> IProcessList.Read(CancellationToken cancel) => Check("processes", Processes);

    public string? TargetOf(string linkPath) =>
        Files.Has(linkPath) ? Shortcuts.Find(s => PathGuard.Same(s.LinkPath, linkPath))?.Target ?? "" : null;

    public (IReadOnlyList<InUseFile> Files, int Uninspected) InUseUnder(string path)
    {
        var found = new List<InUseFile>();
        foreach (var p in Processes)
        {
            if (p.ImagePath is { } image && PathGuard.SameOrUnder(image, path)) found.Add(new InUseFile(p.Pid, p.Name, image, false));
            if (Modules.TryGetValue(p.Pid, out var modules))
                found.AddRange(modules.Where(m => PathGuard.SameOrUnder(m, path)).Select(m => new InUseFile(p.Pid, p.Name, m, true)));
        }
        return (found, 0);
    }

    /// <summary>Called as each source is read ("programs", "tasks", "processes"...), so a test can change the PC between reads.</summary>
    public Action<string>? Reading { get; set; }

    private List<T> Check<T>(string name, List<T> list)
    {
        Reading?.Invoke(name);
        return Broken.Contains(name) ? throw new SourceException($"The {name} could not be read (pretend).") : list;
    }

    // ---- Helpers for tests ----------------------------------------------------------------------------

    public InstalledProgram AddProgram(string name, string publisher = "", string location = "", string uninstall = "", bool machineWide = true)
    {
        var program = new InstalledProgram
        {
            Key = $@"{(machineWide ? "HKLM" : "HKCU")}\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{name}",
            MachineWide = machineWide, DisplayName = name, Publisher = publisher, InstallLocation = location, UninstallString = uninstall,
        };
        Programs.Add(program);
        return program;
    }

    /// <summary>Adds a candidate folder that exists, holding one file of <paramref name="bytes"/>.</summary>
    public CandidateFolder AddFolder(string path, FolderArea area, string? parent = null, long bytes = 1000, DateTime? writeUtc = null)
    {
        Files.Folder(path, writeUtc);
        Files.File(path + @"\data.bin", bytes, writeUtc);
        var folder = new CandidateFolder(path, area, parent, writeUtc ?? Files.DefaultWriteUtc);
        CandidateFolders.Add(folder);
        return folder;
    }
}
