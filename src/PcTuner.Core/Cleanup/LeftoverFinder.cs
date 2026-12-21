using System.Diagnostics;
using System.Globalization;

namespace PcTuner.Core.Cleanup;

public sealed class LeftoverOptions
{
    /// <summary>The whole scan stops measuring folders after this long and says so.</summary>
    public TimeSpan TotalBudget { get; init; } = TimeSpan.FromSeconds(12);
    /// <summary>One folder is measured for at most this long; then its size is "at least".</summary>
    public TimeSpan FolderBudget { get; init; } = TimeSpan.FromSeconds(1.5);
    /// <summary>A folder with a change newer than this is still in use by something and is not reported.</summary>
    public int RecentDays { get; init; } = 30;
    /// <summary>A folder unchanged for this long can be strong evidence.</summary>
    public int OldDays { get; init; } = 180;
    public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;
}

/// <summary>
/// Looks for what uninstalled programs leave behind, and for every trace of one named program. Reads only;
/// never changes anything. Runs on the caller's thread (call it from a background thread), stops at its time
/// budget, and honours the cancellation token between items.
///
/// The rule is to report facts and only facts, and to stay quiet when unsure: a folder something still
/// points into, writes to, or that a name or publisher could tie to an installed program, is not reported.
/// </summary>
public sealed class LeftoverFinder(CleanupSources sources, LeftoverOptions? options = null)
{
    public const string AppDataNote =
        "This may hold saved games, settings or sign-ins: programs keep them under AppData and Documents. If you might use this program again, or are not sure what it is, keep this folder.";

    private readonly LeftoverOptions _options = options ?? new LeftoverOptions();

    private sealed class Readings
    {
        public List<InstalledProgram> Programs = [];
        public List<CandidateFolder> Folders = [];
        public List<ServiceEntry> Services = [];
        public List<TaskEntry> Tasks = [];
        public List<StartupEntry> Startup = [];
        public List<ShortcutEntry> Shortcuts = [];
        public List<RunningProcess> Processes = [];
        public List<string> Notes = [];
        /// <summary>Folders named by uninstall entries (install location, uninstaller's folder, icon's folder).</summary>
        public List<Anchor> Anchors = [];
        /// <summary>Files that exist and something points at: service, task, start-up and shortcut targets, running images.</summary>
        public List<(string Path, string What)> References = [];
    }

    /// <summary>Everything that looks left behind, strongest first.</summary>
    public LeftoverReport FindLeftovers(CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        DateTime deadline = DateTime.UtcNow + _options.TotalBudget;
        var items = new List<Leftover>();
        Readings r;
        bool stopped = false, cancelled = false;
        try
        {
            r = Read(cancel);
            items.AddRange(BrokenEntries(r));
            items.AddRange(Services(r));
            items.AddRange(Tasks(r));
            items.AddRange(Startup(r));
            items.AddRange(Shortcuts(r));
            items.AddRange(Processes(r));
            items.AddRange(Folders(r, deadline, cancel, ref stopped));
        }
        catch (OperationCanceledException)
        {
            return new LeftoverReport { Items = items, Elapsed = clock.Elapsed, Cancelled = true, Notes = ["The scan was cancelled; what was found so far is shown."] };
        }

        var notes = new List<string>(r.Notes);
        if (stopped) notes.Add($"The scan reached its time limit ({_options.TotalBudget.TotalSeconds:0} s) and did not measure every folder; sizes marked \"at least\" are partial, and some folders were not examined.");
        return new LeftoverReport
        {
            Items = [.. items.OrderByDescending(i => i.Confidence).ThenBy(i => i.Kind).ThenByDescending(i => i.SizeBytes ?? 0)],
            Elapsed = clock.Elapsed, Notes = notes, Cancelled = cancelled, StoppedAtTimeLimit = stopped,
            ProgramsSeen = r.Programs.Count(p => !p.Hidden), FoldersSeen = r.Folders.Count,
        };
    }

    /// <summary>
    /// Every trace PcTuner can find of one program: its uninstall entry, folders, services, scheduled tasks,
    /// start-up entries, shortcuts and running processes. While the program is still installed nothing is
    /// offered for removal: uninstall it from Windows' Installed apps first.
    /// </summary>
    public LeftoverReport FindTraces(string programName, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        string query = NameMatch.Compact(programName);
        if (query.Length < 3)
            return new LeftoverReport { Elapsed = clock.Elapsed, Notes = ["Type at least three letters or digits of the program's name."] };

        DateTime deadline = DateTime.UtcNow + _options.TotalBudget;
        var items = new List<Leftover>();
        bool stopped = false;
        Readings r;
        try
        {
            r = Read(cancel);
            bool Named(string? text) => NameMatch.Same(text, programName) || (NameMatch.Compact(text) is { Length: > 0 } c && c.Contains(query, StringComparison.Ordinal));

            var programs = r.Programs.Where(p => Named(p.DisplayName) || (p.DisplayName.Length == 0 && Named(KeyName(p.Key)))).ToList();
            bool installed = programs.Any(p => !p.Hidden);
            var names = programs.Select(p => p.DisplayName).Where(n => n.Length > 0).Append(programName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var anchors = r.Anchors.Where(a => programs.Contains(a.Program)).Select(a => a.Folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string notYet = $"Uninstall {programName} from Windows' Installed apps first; its own uninstaller removes most of this. PcTuner does not run uninstallers.";

            foreach (var p in programs.Where(p => !p.Hidden))
            {
                var evidence = new List<string> { $"Installed apps lists \"{p.DisplayName}\"{(p.Publisher.Length > 0 ? $" by {p.Publisher}" : "")}." };
                if (p.InstallLocation.Length > 0) evidence.Add($"Its install location is {p.InstallLocation}.");
                evidence.Add($"Its uninstall entry is {p.Key}.");
                items.Add(new Leftover
                {
                    Kind = LeftoverKind.InstalledProgram, Group = LeftoverGroup.InstalledPrograms, Title =p.DisplayName, Registry = p.Key, Path = NullIfEmpty(p.InstallLocation),
                    Evidence = evidence, Confidence = Confidence.Strong, Action = LeftoverAction.ManualStep,
                    ManualStep = $"Open Windows' Installed apps ({CleanupEngine.InstalledAppsUri}), find \"{p.DisplayName}\" and choose Uninstall.",
                });
            }

            var others = r.Programs.Where(p => !programs.Contains(p)).ToList();
            var otherAnchors = r.Anchors.Where(a => !programs.Contains(a.Program)).ToList();
            var isRoot = Ownership.RootsOf(sources.Folders);

            // Folders: named like it, or named by its uninstall entry. A folder inside one already listed is not listed again.
            var folders = new List<CandidateFolder>();
            foreach (var f in r.Folders)
            {
                cancel.ThrowIfCancellationRequested();
                bool byName = names.Any(n => NameMatch.Same(f.Name, n));
                bool byEntry = anchors.Any(a => PathGuard.SameOrUnder(f.Path, a) || PathGuard.Under(a, f.Path) && f.Parent is not null);
                if (!byName && !byEntry) continue;
                if (folders.Any(g => PathGuard.Under(f.Path, g.Path))) continue;
                folders.Add(f);
            }
            foreach (var f in folders)
            {
                var m = Measure(f.Path, deadline, cancel, ref stopped);
                bool shared = NameMatch.IsSystem(f.Name) || (f.Parent is not null && NameMatch.IsSystem(f.Parent) && !names.Any(n => NameMatch.Same(f.Name, n)));
                var evidence = new List<string>();
                if (anchors.Any(a => PathGuard.SameOrUnder(f.Path, a) || PathGuard.SameOrUnder(a, f.Path))) evidence.Add("Its uninstall entry names this folder.");
                else evidence.Add($"Its name matches \"{programName}\".");
                evidence.AddRange(SizeEvidence(m));
                var users = Ownership.UsersOf(f.Path, r.References);
                if (users.Count > 0) evidence.Add($"Still in use by: {string.Join("; ", users)}.");
                int? changedDays = m.NewestChangeUtc is { } newest ? (int)Math.Max(0, (_options.UtcNow() - newest).TotalDays) : null;
                bool recent = changedDays is null || changedDays < _options.RecentDays;
                // What the engine checks again at the second press, against every other program: offered only if it passes.
                string? problem = installed || shared ? null : Ownership.Problem(f.Path, others, otherAnchors, r.References, isRoot);
                if (IsUserData(f.Area)) evidence.Add(AppDataNote);
                var (action, step, admin) = shared
                    ? (LeftoverAction.Nothing, "By its name this folder is part of Windows, a driver, a runtime or a cache, so PcTuner does not offer to remove it.", false)
                    : installed ? (LeftoverAction.Nothing, notYet, false)
                    : users.Count > 0 ? (LeftoverAction.Nothing, $"Still used or started by {string.Join("; ", users)}. Remove those first (see their entries in this list), then search again.", false)
                    : problem is not null ? (LeftoverAction.Nothing, problem, false)
                    : recent ? (LeftoverAction.Nothing, changedDays is null
                        ? "PcTuner could not tell when anything in it last changed, so something may still use it; it is not offered for removal."
                        : $"Something in it changed {changedDays} day{(changedDays == 1 ? "" : "s")} ago, so a program may still use it. PcTuner only offers folders unchanged for {_options.RecentDays} days.", false)
                    : FolderAction(f.Area);
                items.Add(FolderItem(f, m, evidence, anchors.Count > 0 || NameMatch.Compact(f.Name) == query ? Confidence.Strong : Confidence.Weak, action, step, admin));
            }
            var traceFolders = folders.Select(f => f.Path).Concat(anchors).ToList();
            bool Inside(string? path) => path is not null && traceFolders.Any(t => PathGuard.SameOrUnder(path, t));

            foreach (var s in r.Services)
            {
                if (s.IsDriver) continue;
                string? image = Image(s.CommandLine);
                if (!Named(s.Name) && !Named(s.DisplayName) && !Inside(image)) continue;
                bool missing = image is not null && Probe(image) == PathState.Missing;
                items.Add(ServiceItem(s, image, missing, installed ? notYet : null));
            }
            foreach (var t in r.Tasks)
            {
                var images = t.Commands.Select(c => Image(c)).ToList();
                if (!Named(LastPart(t.Path)) && !images.Any(Inside)) continue;
                string? missing = images.FirstOrDefault(i => i is not null && Probe(i) == PathState.Missing);
                items.Add(TaskItem(t, missing, installed ? notYet : null));
            }
            foreach (var e in r.Startup)
            {
                string? image = e.IsRunValue ? Image(e.Data) : NullIfEmpty(e.Target);
                if (!Named(e.Name) && !Inside(image)) continue;
                bool missing = image is not null && Probe(image) == PathState.Missing;
                items.Add(StartupItem(e, image, missing, installed ? notYet : null));
            }
            foreach (var s in r.Shortcuts)
            {
                if (!Named(Path.GetFileNameWithoutExtension(s.LinkPath)) && !Inside(NullIfEmpty(s.Target))) continue;
                bool missing = s.Target.Length > 0 && Probe(s.Target) == PathState.Missing;
                items.Add(ShortcutItem(s, missing, installed ? notYet : null));
            }
            foreach (var p in r.Processes)
            {
                if (!Named(Path.GetFileNameWithoutExtension(p.Name)) && !Inside(p.ImagePath)) continue;
                bool gone = p.ImagePath is not null && Probe(p.ImagePath) == PathState.Missing;
                items.Add(ProcessItem(p, gone));
            }

            var notes = new List<string>(r.Notes);
            if (installed) notes.Add(notYet);
            if (items.Count == 0) notes.Add($"PcTuner found no trace of \"{programName}\".");
            if (stopped) notes.Add("The search reached its time limit; some folder sizes are partial.");
            return new LeftoverReport
            {
                Items = items, Elapsed = clock.Elapsed, Notes = notes, StoppedAtTimeLimit = stopped,
                ProgramsSeen = r.Programs.Count(p => !p.Hidden), FoldersSeen = r.Folders.Count,
            };
        }
        catch (OperationCanceledException)
        {
            return new LeftoverReport { Items = items, Elapsed = clock.Elapsed, Cancelled = true, Notes = ["The search was cancelled."] };
        }
    }

    // ---- Reading -----------------------------------------------------------------------------------------

    private Readings Read(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        var r = new Readings();
        r.Programs = Try("installed programs", () => sources.Programs.Read(cancel), r.Notes);
        r.Folders = Try("program folders", () => sources.ProgramFolders.Read(cancel), r.Notes);
        r.Services = Try("services", () => sources.Services.Read(cancel), r.Notes);
        r.Tasks = Try("scheduled tasks", () => sources.Tasks.Read(cancel), r.Notes);
        r.Startup = Try("start-up entries", () => sources.Startup.Read(cancel), r.Notes);
        r.Shortcuts = Try("shortcuts", () => sources.Shortcuts.Read(cancel), r.Notes);
        r.Processes = Try("running programs", () => sources.Processes.Read(cancel), r.Notes);
        cancel.ThrowIfCancellationRequested();
        if (r.Programs.Count == 0)
            r.Notes.Add("No installed programs could be read, so no folder is reported: without them PcTuner cannot tell what is left behind.");

        var probe = CommandLine.ProbeWith(sources.Files);
        foreach (var p in r.Programs) r.Anchors.AddRange(Ownership.AnchorsOf(p, probe));
        r.References = Ownership.References(sources.Files, r.Services, r.Tasks, r.Startup, r.Shortcuts, r.Processes);
        return r;
    }

    /// <summary>The program a command starts, read as CreateProcess would, checking which prefix is there.</summary>
    private string? Image(string? command) => CommandLine.ImageOf(command, null, CommandLine.ProbeWith(sources.Files));

    private static List<T> Try<T>(string what, Func<IReadOnlyList<T>> read, List<string> notes)
    {
        try
        {
            return [.. read()];
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            notes.Add($"The {what} could not be read ({(e is SourceException ? e.Message : e.GetType().Name)}); nothing from them is shown.");
            return [];
        }
    }

    private PathState Probe(string path) => sources.Files.Probe(path, out _);

    // ---- Broken references -------------------------------------------------------------------------------

    private IEnumerable<Leftover> BrokenEntries(Readings r)
    {
        foreach (var p in r.Programs.Where(p => !p.Hidden))
        {
            string? uninstaller = Image(p.UninstallString);
            var uState = uninstaller is null ? PathState.Unknown : Probe(uninstaller);
            var lState = CleanFolder(p.InstallLocation) is { } location ? Probe(location) : PathState.Unknown;
            if (uState != PathState.Missing && lState != PathState.Missing) continue;
            if (uState != PathState.Missing && uninstaller is null && lState == PathState.Missing && p.UninstallString.Contains("msiexec", StringComparison.OrdinalIgnoreCase))
                continue; // Windows Installer keeps its own copy; a moved folder alone says little

            var evidence = new List<string>();
            if (uState == PathState.Missing) evidence.Add($"Its uninstaller {uninstaller} does not exist, so uninstalling it from Installed apps will probably fail.");
            if (lState == PathState.Missing) evidence.Add($"Its install location {p.InstallLocation} does not exist.");
            evidence.Add($"The entry is {p.Key}.");
            yield return new Leftover
            {
                Kind = LeftoverKind.BrokenUninstallEntry, Group = LeftoverGroup.BrokenEntries, Title = p.DisplayName, Registry = p.Key, Evidence = evidence,
                Confidence = uState == PathState.Missing ? Confidence.Strong : Confidence.Weak,
                Action = LeftoverAction.ManualStep, NeedsAdministrator = p.MachineWide,
                ManualStep = $"Open Windows' Installed apps ({CleanupEngine.InstalledAppsUri}) and uninstall \"{p.DisplayName}\" there; for an entry whose uninstaller is gone Windows usually offers to remove the entry. "
                             + $"If it does not, delete the key {p.Key} in Registry Editor{(p.MachineWide ? " (this needs administrator rights)" : "")}. PcTuner does not change uninstall entries.",
            };
        }
    }

    private IEnumerable<Leftover> Services(Readings r)
    {
        foreach (var s in r.Services)
        {
            if (s.IsDriver) continue; // drivers are Windows' business; their paths are used only to see what is in use
            string? image = Image(s.CommandLine);
            if (image is not null && Probe(image) == PathState.Missing) yield return ServiceItem(s, image, true, null);
        }
    }

    private IEnumerable<Leftover> Tasks(Readings r)
    {
        foreach (var t in r.Tasks)
        {
            if (t.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue; // Windows' own
            string? missing = t.Commands.Select(c => Image(c)).FirstOrDefault(i => i is not null && Probe(i) == PathState.Missing);
            if (missing is not null) yield return TaskItem(t, missing, null);
        }
    }

    private IEnumerable<Leftover> Startup(Readings r)
    {
        foreach (var e in r.Startup)
        {
            string? image = e.IsRunValue ? Image(e.Data) : NullIfEmpty(e.Target);
            if (image is not null && Probe(image) == PathState.Missing) yield return StartupItem(e, image, true, null);
        }
    }

    private IEnumerable<Leftover> Shortcuts(Readings r)
    {
        foreach (var s in r.Shortcuts)
        {
            if (s.Target.Length > 0 && Probe(s.Target) == PathState.Missing) yield return ShortcutItem(s, true, null);
        }
    }

    private IEnumerable<Leftover> Processes(Readings r)
    {
        foreach (var p in r.Processes)
        {
            if (p.ImagePath is not null && Probe(p.ImagePath) == PathState.Missing) yield return ProcessItem(p, true);
        }
    }

    private Leftover ServiceItem(ServiceEntry s, string? image, bool missing, string? notYet)
    {
        var evidence = new List<string>
        {
            missing ? $"The service \"{s.DisplayName}\" ({s.Name}) starts {image}, and that file does not exist."
                    : $"The service \"{s.DisplayName}\" ({s.Name}) starts {image ?? s.CommandLine}.",
            $"It is set to start: {s.StartType}; it is {(s.Running ? "running" : "not running")}.",
        };
        return new Leftover
        {
            Kind = LeftoverKind.Service, Group = LeftoverGroup.ServicesAndTasks, Title =s.DisplayName.Length > 0 ? s.DisplayName : s.Name, Registry = s.Name, Path = image,
            Evidence = evidence, Confidence = missing ? Confidence.Strong : Confidence.Weak,
            Action = notYet is null ? LeftoverAction.ManualStep : LeftoverAction.Nothing, NeedsAdministrator = notYet is null,
            ManualStep = notYet ?? $"Services are machine-wide, so only an administrator can remove one. Check the name in Services (services.msc), then in a terminal opened as administrator run: sc.exe delete \"{s.Name}\"",
        };
    }

    private Leftover TaskItem(TaskEntry t, string? missing, string? notYet)
    {
        var evidence = new List<string>
        {
            missing is not null ? $"The scheduled task {t.Path} starts {missing}, and that file does not exist." : $"The scheduled task {t.Path} starts {string.Join(", ", t.Commands)}.",
            t.Enabled ? "The task is enabled." : "The task is disabled.",
        };
        return new Leftover
        {
            Kind = LeftoverKind.ScheduledTask, Group = LeftoverGroup.ServicesAndTasks, Title =LastPart(t.Path), Registry = t.Path, Path = missing,
            Evidence = evidence, Confidence = missing is not null ? Confidence.Strong : Confidence.Weak,
            Action = notYet is null ? LeftoverAction.ManualStep : LeftoverAction.Nothing, NeedsAdministrator = notYet is null,
            ManualStep = notYet ?? $"Open Task Scheduler (taskschd.msc), go to {t.Path} in the Task Scheduler Library and delete it; this usually needs administrator rights. Or, in a terminal opened as administrator: schtasks /Delete /TN \"{t.Path}\" /F",
        };
    }

    private Leftover StartupItem(StartupEntry e, string? image, bool missing, string? notYet)
    {
        string where = Where(e.Place);
        var evidence = new List<string>
        {
            missing ? $"\"{e.Name}\" in {where} starts {image}, and that file does not exist." : $"\"{e.Name}\" in {where} starts {image ?? e.Data}.",
        };
        if (!missing && notYet is null) evidence.Add("Its target is still there.");

        LeftoverAction action;
        string step = "";
        bool admin = false;
        RunKey? runKey = e.Place switch { StartupPlace.UserRun => RunKey.Run, StartupPlace.UserRunOnce => RunKey.RunOnce, _ => null };
        if (notYet is not null)
        {
            action = LeftoverAction.Nothing;
            step = notYet;
        }
        else if (!missing)
        {
            action = LeftoverAction.Nothing;
            step = "Its target exists. To stop it starting with Windows, switch it off in Task Manager, Startup apps.";
        }
        else if (runKey is not null)
        {
            action = LeftoverAction.RemoveRunValue;
            evidence.Add("PcTuner can remove this value; the removal log keeps its name and command so it can be put back.");
        }
        else if (e.Place == StartupPlace.UserStartupFolder)
        {
            action = LeftoverAction.Recycle;
        }
        else
        {
            action = LeftoverAction.ManualStep;
            admin = true;
            step = e.IsRunValue
                ? $"This entry is machine-wide. In Registry Editor, opened as administrator, delete the value \"{e.Name}\" under {MachineKey(e.Place)}. Or switch it off in Task Manager, Startup apps."
                : $"This shortcut is in the Startup folder for all users. Delete {e.Data} in Explorer; Windows will ask for administrator approval.";
        }

        return new Leftover
        {
            Kind = LeftoverKind.StartupEntry, Group = LeftoverGroup.StartupAndShortcuts, Title = e.Name,
            Path = e.IsRunValue ? image : e.Data,
            Registry = e.IsRunValue ? (runKey is { } k ? $@"HKCU\Software\Microsoft\Windows\CurrentVersion\{k}" : MachineKey(e.Place)) : null,
            ValueName = e.IsRunValue ? e.Name : null, ValueData = e.IsRunValue ? e.Data : null, RunKey = runKey,
            Evidence = evidence, Confidence = missing ? Confidence.Strong : Confidence.Weak,
            Action = action, ManualStep = step, NeedsAdministrator = admin,
        };
    }

    private Leftover ShortcutItem(ShortcutEntry s, bool missing, string? notYet)
    {
        bool common = s.Place is ShortcutPlace.CommonStartMenu or ShortcutPlace.PublicDesktop;
        var evidence = new List<string>
        {
            missing ? $"The shortcut points to {s.Target}, and that file does not exist." : $"The shortcut points to {(s.Target.Length > 0 ? s.Target : "a program Windows manages")}.",
            $"It is {Where(s.Place)}.",
        };
        var (action, step, admin) = notYet is not null ? (LeftoverAction.Nothing, notYet, false)
            : !missing ? (LeftoverAction.Nothing, "Its target exists.", false)
            : common ? (LeftoverAction.ManualStep, $"This shortcut is shared by all users. Delete {s.LinkPath} in Explorer; Windows will ask for administrator approval.", true)
            : (LeftoverAction.Recycle, "", false);
        return new Leftover
        {
            Kind = LeftoverKind.Shortcut, Group = LeftoverGroup.StartupAndShortcuts, Title =Path.GetFileNameWithoutExtension(s.LinkPath), Path = s.LinkPath,
            Evidence = evidence, Confidence = missing ? Confidence.Strong : Confidence.Weak, Action = action, ManualStep = step, NeedsAdministrator = admin,
        };
    }

    private static Leftover ProcessItem(RunningProcess p, bool gone) => new()
    {
        Kind = LeftoverKind.Process, Group = LeftoverGroup.RunningPrograms, Title =p.Name, Path = p.ImagePath, Registry = p.Pid.ToString(CultureInfo.InvariantCulture),
        Evidence = gone
            ? [$"{p.Name} (process {p.Pid}) is running from {p.ImagePath}, and that file is no longer on the drive."]
            : [$"{p.Name} (process {p.Pid}) is running{(p.ImagePath is null ? "" : $" from {p.ImagePath}")}."],
        Confidence = gone ? Confidence.Strong : Confidence.Weak, Action = LeftoverAction.Nothing,
        ManualStep = "PcTuner does not end programs. Close it from its own window, or in Task Manager, before removing its folder.",
    };

    // ---- Folders -----------------------------------------------------------------------------------------

    private enum TopState
    {
        Reported,
        /// <summary>The folder is a program's (by name or uninstall entry): what is inside is that program's.</summary>
        Program,
        /// <summary>The folder is named like a publisher with an installed program, or holds one: its sub-folders are looked at, weak at most.</summary>
        Publisher,
        /// <summary>Not reported and not looked into (shared name, in use, driver files, recent change, not measured).</summary>
        Skipped,
    }

    private IEnumerable<Leftover> Folders(Readings r, DateTime deadline, CancellationToken cancel, ref bool stopped)
    {
        var found = new List<Leftover>();
        if (r.Programs.Count == 0) return found;
        var tops = new Dictionary<string, TopState>(StringComparer.OrdinalIgnoreCase);
        var visible = r.Programs.Where(p => p.DisplayName.Length > 0).ToList();

        foreach (var f in r.Folders.OrderBy(f => f.Parent is null ? 0 : 1))
        {
            cancel.ThrowIfCancellationRequested();
            string? parentPath = f.Parent is null ? null : Path.GetDirectoryName(f.Path);
            bool underPublisher = false;
            if (parentPath is not null)
            {
                if (!tops.TryGetValue(parentPath, out var parentState) || parentState != TopState.Publisher) continue;
                underPublisher = true;
            }

            TopState state = Judge(f, r, out var publisherProgram);
            if (state != TopState.Reported)
            {
                if (f.Parent is null) tops[f.Path] = state;
                continue;
            }
            if (DateTime.UtcNow >= deadline)
            {
                stopped = true;
                if (f.Parent is null) tops[f.Path] = TopState.Skipped;
                continue;
            }

            var m = Measure(f.Path, deadline, cancel, ref stopped);
            DateTime now = _options.UtcNow();
            // Saved games and settings under AppData, and folders beside a publisher's installed program, are
            // only reported after half a year without a change; anything else after a month.
            int quiet = IsUserData(f.Area) || underPublisher ? _options.OldDays : _options.RecentDays;
            if (m.DriverFiles > 0 || m.NewestChangeUtc is null || (now - m.NewestChangeUtc.Value).TotalDays < quiet)
            {
                if (f.Parent is null) tops[f.Path] = TopState.Skipped; // driver files, or something still writes here
                continue;
            }
            if (f.Parent is null) tops[f.Path] = TopState.Reported;

            var evidence = new List<string>
            {
                $"No uninstall entry names this folder: none of the {r.Programs.Count(p => !p.Hidden)} programs in Installed apps (nor any hidden entry) has it as its install location, none has a matching name, and none shares a distinctive word with it.",
                "No service, scheduled task, start-up entry, shortcut or running program points into it.",
            };
            evidence.AddRange(SizeEvidence(m));
            var resembling = visible.FirstOrDefault(p => NameMatch.Resembles(f.Name, p.DisplayName) || NameMatch.Resembles(f.Name, p.Publisher));
            if (underPublisher)
            {
                string owner = publisherProgram?.DisplayName ?? "another program";
                evidence.Add($"It is inside the {f.Parent} folder, and {f.Parent} still has an installed program ({owner}) or a program in use there, so it may be shared.");
            }
            else if (resembling is not null)
                evidence.Add($"Its name shares a word with the installed program \"{resembling.DisplayName}\", so it may belong to it.");
            if (f.Area is FolderArea.StartMenu or FolderArea.CommonStartMenu)
                evidence.Add("Every shortcut in it points to a file that does not exist, or it holds none.");
            if (IsUserData(f.Area)) evidence.Add(AppDataNote);

            bool old = m.NewestChangeUtc is { } n && (now - n).TotalDays >= _options.OldDays;
            bool strongPlace = f.Area is FolderArea.ProgramFiles or FolderArea.ProgramFilesX86 or FolderArea.ProgramData or FolderArea.UserProgramFiles
                || (f.Area is FolderArea.StartMenu or FolderArea.CommonStartMenu && r.Shortcuts.Any(s => PathGuard.Under(s.LinkPath, f.Path)));
            var confidence = strongPlace && old && !underPublisher && resembling is null ? Confidence.Strong : Confidence.Weak;
            var (action, step, admin) = FolderAction(f.Area);
            found.Add(FolderItem(f, m, evidence, confidence, action, step, admin));
        }
        return found;
    }

    /// <summary>Whether a folder is reported (subject to its size and age), or why not.</summary>
    private TopState Judge(CandidateFolder f, Readings r, out InstalledProgram? publisherProgram)
    {
        publisherProgram = null;
        if (NameMatch.Allowed(f.Name)) return TopState.Skipped;

        // Named by an uninstall entry: the folder is the program's (it is in the program's folder, or the
        // program's folder is anywhere inside it), or a publisher's that holds programs each in its own folder.
        switch (Ownership.Judge(f.Path, r.Anchors, out var owner))
        {
            case FolderOwner.Program:
                return TopState.Program;
            case FolderOwner.Publisher:
                publisherProgram = owner;
                return TopState.Publisher;
        }

        // Something that exists points into it: in use.
        if (r.References.Any(x => PathGuard.SameOrUnder(x.Path, f.Path))) return TopState.Skipped;

        // Named like an installed program (any entry, shown or not); at the top, named like a publisher that
        // still has something installed; or sharing a distinctive word with a program's name or publisher
        // ("Endor_AG_Fanatec" and "FANATEC driver package"), which is taken as that program's.
        switch (Ownership.ByName(f.Name, f.Parent is null, r.Programs, out var named))
        {
            case FolderOwner.Program:
                return TopState.Program;
            case FolderOwner.Publisher:
                publisherProgram = named;
                return TopState.Publisher;
        }

        if (f.Area is FolderArea.StartMenu or FolderArea.CommonStartMenu)
        {
            // Reported only when it holds no shortcut to anything that exists.
            var inside = r.Shortcuts.Where(s => PathGuard.Under(s.LinkPath, f.Path)).ToList();
            if (inside.Any(s => s.Target.Length == 0 || Probe(s.Target) != PathState.Missing)) return TopState.Skipped;
        }

        return TopState.Reported;
    }

    private FolderMeasure Measure(string path, DateTime deadline, CancellationToken cancel, ref bool stopped)
    {
        DateTime own = DateTime.UtcNow + _options.FolderBudget;
        var m = sources.Files.Measure(path, own < deadline ? own : deadline, cancel);
        cancel.ThrowIfCancellationRequested();
        if (!m.Complete && DateTime.UtcNow >= deadline) stopped = true;
        return m;
    }

    private IEnumerable<string> SizeEvidence(FolderMeasure m)
    {
        string size = (m.Complete ? "" : "at least ") + Leftover.Bytes(m.Bytes);
        yield return $"It holds {(m.Complete ? "" : "at least ")}{m.Files} file{(m.Files == 1 ? "" : "s")}, {size}.";
        if (m.NewestChangeUtc is { } newest)
        {
            int days = (int)Math.Max(0, (_options.UtcNow() - newest).TotalDays);
            yield return $"Nothing in it has changed for {days} day{(days == 1 ? "" : "s")} (newest change {newest.ToLocalTime():yyyy-MM-dd}){(m.Complete ? "" : ", as far as the walk got")}.";
        }
    }

    /// <summary>
    /// A folder item. Under AppData (Local\Programs included) it is weak whatever else is known, and folders of
    /// saved data lead with the warning that saved games and settings live there. A folder holding links or
    /// junctions is never offered: PcTuner refuses links.
    /// </summary>
    private static Leftover FolderItem(CandidateFolder f, FolderMeasure m, List<string> evidence, Confidence confidence, LeftoverAction action, string step, bool admin)
    {
        if (IsUserData(f.Area))
        {
            evidence.Remove(AppDataNote);
            evidence.Insert(0, AppDataNote);
        }
        if (m.Links > 0)
        {
            evidence.Add($"It holds {m.Links} link{(m.Links == 1 ? "" : "s")} or junction{(m.Links == 1 ? "" : "s")} to other places.");
            if (action == LeftoverAction.Recycle)
            {
                action = LeftoverAction.ManualStep;
                step = LinksStep;
            }
        }
        return new Leftover
        {
            Kind = LeftoverKind.ProgramFolder, Group = FolderGroup(f.Area), Title = f.Parent is null ? f.Name : $@"{f.Parent}\{f.Name}", Path = f.Path,
            SizeBytes = m.Bytes, FileCount = m.Files, SizeIsLowerBound = !m.Complete, LastChangeUtc = m.NewestChangeUtc,
            Evidence = evidence, Confidence = UnderAppData(f.Area) ? Confidence.Weak : confidence, Action = action, ManualStep = step, NeedsAdministrator = admin,
        };
    }

    internal const string LinksStep =
        "This folder holds links or junctions to other places, and PcTuner does not remove anything that holds a link. Open it in Explorer, check what the links point to, and delete it there if you are sure.";

    private static string FolderGroup(FolderArea area) => area switch
    {
        FolderArea.RoamingAppData or FolderArea.LocalAppData or FolderArea.LocalAppDataLow => LeftoverGroup.SavedData,
        FolderArea.StartMenu or FolderArea.CommonStartMenu => LeftoverGroup.StartupAndShortcuts,
        _ => LeftoverGroup.ProgramFolders,
    };

    private static bool UnderAppData(FolderArea area) => IsUserData(area) || area == FolderArea.UserProgramFiles;

    /// <summary>What can be done with a folder in this area: per-user folders go to the Recycle Bin; machine-wide ones need an administrator.</summary>
    private static (LeftoverAction, string, bool) FolderAction(FolderArea area) => area switch
    {
        FolderArea.RoamingAppData or FolderArea.LocalAppData or FolderArea.LocalAppDataLow or FolderArea.UserProgramFiles or FolderArea.StartMenu
            => (LeftoverAction.Recycle, "", false),
        _ => (LeftoverAction.ManualStep,
            "This folder is shared by every account on the PC, so removing it needs administrator rights, which PcTuner never uses. Open it in Explorer, check what is in it, and delete it there; Windows will ask for administrator approval and moves it to the Recycle Bin.",
            true),
    };

    private static bool IsUserData(FolderArea area) => area is FolderArea.RoamingAppData or FolderArea.LocalAppData or FolderArea.LocalAppDataLow;

    private static string Where(StartupPlace place) => place switch
    {
        StartupPlace.UserRun => "your Run key",
        StartupPlace.UserRunOnce => "your RunOnce key",
        StartupPlace.MachineRun or StartupPlace.MachineRun32 => "the all-users Run key",
        StartupPlace.MachineRunOnce or StartupPlace.MachineRunOnce32 => "the all-users RunOnce key",
        StartupPlace.UserStartupFolder => "your Startup folder",
        _ => "the all-users Startup folder",
    };

    private static string Where(ShortcutPlace place) => place switch
    {
        ShortcutPlace.StartMenu => "in your Start menu",
        ShortcutPlace.CommonStartMenu => "in the Start menu for all users",
        ShortcutPlace.Desktop => "on your desktop",
        _ => "on the desktop for all users",
    };

    private static string MachineKey(StartupPlace place) => place switch
    {
        StartupPlace.MachineRun => @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        StartupPlace.MachineRunOnce => @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
        StartupPlace.MachineRun32 => @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        _ => @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce",
    };

    private static string? CleanFolder(string? path) => Ownership.CleanFolder(path);

    private static string? NullIfEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static string LastPart(string path) => path.TrimEnd('\\').Split('\\')[^1];

    private static string KeyName(string key) => Ownership.KeyName(key);
}
