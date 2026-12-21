using System.Runtime.InteropServices;
using System.Text;
using System.Xml.Linq;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PcTuner.Core.Cleanup;

/// <summary>The Uninstall keys: HKLM in the 64- and 32-bit views, and HKCU. Read only.</summary>
public sealed class WindowsInstalledPrograms : IInstalledPrograms
{
    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyList<InstalledProgram> Read(CancellationToken cancel)
    {
        var found = new List<InstalledProgram>();
        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry64, "HKLM", "", found, cancel);
        ReadHive(RegistryHive.LocalMachine, RegistryView.Registry32, "HKLM", " (32-bit view)", found, cancel);
        ReadHive(RegistryHive.CurrentUser, RegistryView.Registry64, "HKCU", "", found, cancel);
        return found;
    }

    private static void ReadHive(RegistryHive hive, RegistryView view, string hiveName, string viewLabel, List<InstalledProgram> found, CancellationToken cancel)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(Uninstall, writable: false);
            if (key is null) return;
            foreach (string sub in key.GetSubKeyNames())
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using var entry = key.OpenSubKey(sub, writable: false);
                    if (entry is null) continue;
                    string name = Text(entry, "DisplayName");
                    bool hidden = name.Length == 0 || entry.GetValue("SystemComponent") is int sc && sc == 1
                                  || Text(entry, "ParentKeyName").Length > 0 || Text(entry, "ReleaseType").Length > 0;
                    found.Add(new InstalledProgram
                    {
                        Key = $@"{hiveName}\{Uninstall}\{sub}{viewLabel}",
                        MachineWide = hive == RegistryHive.LocalMachine,
                        DisplayName = name,
                        Publisher = Text(entry, "Publisher"),
                        InstallLocation = Text(entry, "InstallLocation").Trim().Trim('"'),
                        UninstallString = Text(entry, "UninstallString"),
                        DisplayIcon = Text(entry, "DisplayIcon"),
                        InstallDate = Text(entry, "InstallDate"),
                        Hidden = hidden,
                    });
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private static string Text(RegistryKey key, string name) => key.GetValue(name) as string ?? "";
}

/// <summary>Folders at the top of each program area, and one level under each of those.</summary>
public sealed class WindowsProgramFolders(IKnownFolders known) : IProgramFolders
{
    public IReadOnlyList<CandidateFolder> Read(CancellationToken cancel)
    {
        var found = new List<CandidateFolder>();
        Area(KnownFolder.ProgramFiles, FolderArea.ProgramFiles);
        Area(KnownFolder.ProgramFilesX86, FolderArea.ProgramFilesX86);
        Area(KnownFolder.ProgramData, FolderArea.ProgramData);
        Area(KnownFolder.RoamingAppData, FolderArea.RoamingAppData);
        Area(KnownFolder.LocalAppData, FolderArea.LocalAppData);
        Area(KnownFolder.LocalAppDataLow, FolderArea.LocalAppDataLow);
        Area(KnownFolder.UserProgramFiles, FolderArea.UserProgramFiles);
        Area(KnownFolder.Programs, FolderArea.StartMenu);
        Area(KnownFolder.CommonPrograms, FolderArea.CommonStartMenu);
        return found;

        void Area(KnownFolder folder, FolderArea area)
        {
            if (known.Get(folder) is not { } root) return;
            foreach (var top in Folders(root))
            {
                cancel.ThrowIfCancellationRequested();
                found.Add(new CandidateFolder(top.FullName, area, null, Write(top)));
                foreach (var child in Folders(top.FullName))
                    found.Add(new CandidateFolder(child.FullName, area, top.Name, Write(child)));
            }
        }
    }

    // Links and junctions are left out: they are not anyone's program folder.
    private static IEnumerable<DirectoryInfo> Folders(string path)
    {
        try
        {
            return new DirectoryInfo(path).EnumerateDirectories("*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static DateTime? Write(DirectoryInfo folder)
    {
        try
        {
            return folder.LastWriteTimeUtc;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>Win32 services and drivers and the file each starts, via EnumServicesStatusEx and QueryServiceConfig. Read only.</summary>
public sealed class WindowsServiceList : IServiceList
{
    public IReadOnlyList<ServiceEntry> Read(CancellationToken cancel)
    {
        const uint Connect = 0x1, Enumerate = 0x4, Win32 = 0x30, Drivers = 0x0B;
        var found = new List<ServiceEntry>();
        using var manager = OpenSCManagerW(null, null, Connect | Enumerate);
        if (manager.IsInvalid) throw new SourceException($"Windows would not list the services (error {Marshal.GetLastWin32Error()}).");
        List(manager, Win32, false, found, cancel);
        List(manager, Drivers, true, found, cancel);
        return found;
    }

    private static void List(ScHandle manager, uint types, bool drivers, List<ServiceEntry> found, CancellationToken cancel)
    {
        const uint QueryConfig = 0x1, All = 3;
        uint resume = 0;
        EnumServicesStatusExW(manager, 0, types, All, IntPtr.Zero, 0, out uint needed, out _, ref resume, null);
        IntPtr buffer = Marshal.AllocHGlobal((int)needed + 4096);
        try
        {
            resume = 0;
            if (!EnumServicesStatusExW(manager, 0, types, All, buffer, needed + 4096, out _, out uint count, ref resume, null))
                throw new SourceException($"Windows would not list the services (error {Marshal.GetLastWin32Error()}).");
            int size = IntPtr.Size * 2 + 36;
            size = (size + IntPtr.Size - 1) / IntPtr.Size * IntPtr.Size;
            for (int i = 0; i < count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                IntPtr item = buffer + i * size;
                string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                string display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item, IntPtr.Size)) ?? "";
                uint state = (uint)Marshal.ReadInt32(item, IntPtr.Size * 2 + 4);
                using var service = OpenServiceW(manager, name, QueryConfig);
                if (service.IsInvalid) continue;
                QueryServiceConfigW(service, IntPtr.Zero, 0, out uint configSize);
                if (configSize == 0) continue;
                IntPtr config = Marshal.AllocHGlobal((int)configSize);
                try
                {
                    if (!QueryServiceConfigW(service, config, configSize, out _)) continue;
                    uint start = (uint)Marshal.ReadInt32(config, 4);
                    string command = Marshal.PtrToStringUni(Marshal.ReadIntPtr(config, IntPtr.Size == 8 ? 16 : 12)) ?? "";
                    found.Add(new ServiceEntry(name, display, command, state == 4, start switch
                    {
                        0 or 1 => "boot", 2 => "automatic", 3 => "manual", 4 => "disabled", _ => "unknown",
                    }, drivers));
                }
                finally
                {
                    Marshal.FreeHGlobal(config);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private sealed class ScHandle() : SafeHandleZeroOrMinusOneIsInvalid(true)
    {
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ScHandle OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ScHandle OpenServiceW(ScHandle manager, string name, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumServicesStatusExW(ScHandle manager, int infoLevel, uint type, uint state, IntPtr buffer, uint size,
        out uint needed, out uint count, ref uint resume, string? group);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryServiceConfigW(ScHandle service, IntPtr config, uint size, out uint needed);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
}

/// <summary>
/// Scheduled tasks through the Task Scheduler's own API (Schedule.Service), read only: the task files under
/// System32\Tasks cannot even be listed by an ordinary account. Tasks the account may not see are left out.
/// </summary>
public sealed class WindowsTaskList : ITaskList
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public IReadOnlyList<TaskEntry> Read(CancellationToken cancel)
    {
        var found = new List<TaskEntry>();
        Type? type = Type.GetTypeFromProgID("Schedule.Service");
        if (type is null) throw new SourceException("The Task Scheduler is not available.");
        dynamic? service = null;
        try
        {
            service = Activator.CreateInstance(type);
            if (service is null) throw new SourceException("The Task Scheduler could not be opened.");
            service.Connect();
            Walk(service.GetFolder("\\"), found, cancel, 0);
        }
        catch (COMException e)
        {
            throw new SourceException($"The Task Scheduler could not be read (0x{e.HResult:X}).", e);
        }
        finally
        {
            if (service is not null && Marshal.IsComObject(service)) Marshal.FinalReleaseComObject(service);
        }
        return found;
    }

    private static void Walk(dynamic folder, List<TaskEntry> found, CancellationToken cancel, int depth)
    {
        if (depth > 16) return;
        // The folder's own tasks and its sub-folders are read separately: a folder whose tasks this account may
        // not list can still hold sub-folders it may.
        try
        {
            dynamic tasks = folder.GetTasks(1); // TASK_ENUM_HIDDEN
            int count = tasks.Count;
            for (int i = 1; i <= count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    dynamic task = tasks[i];
                    string path = task.Path;
                    bool enabled = task.Enabled;
                    string xml = task.Xml;
                    found.Add(new TaskEntry(path, enabled, Commands(xml)));
                }
                catch (COMException) { }
            }
        }
        catch (COMException) { }

        try
        {
            dynamic folders = folder.GetFolders(0);
            int subCount = folders.Count;
            for (int i = 1; i <= subCount; i++)
            {
                dynamic sub;
                try
                {
                    sub = folders[i];
                }
                catch (COMException)
                {
                    continue;
                }
                Walk(sub, found, cancel, depth + 1);
            }
        }
        catch (COMException) { }
    }

    /// <summary>The command of every program-starting action in a task's XML.</summary>
    public static IReadOnlyList<string> Commands(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            return [.. doc.Descendants(Ns + "Exec").Select(e => ((string?)e.Element(Ns + "Command"))?.Trim() ?? "").Where(c => c.Length > 0)];
        }
        catch (System.Xml.XmlException)
        {
            return [];
        }
    }
}

/// <summary>Run and RunOnce values (HKCU, HKLM in both views) and the Startup folders. Read only.</summary>
public sealed class WindowsStartupList(IKnownFolders known) : IStartupList
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnce = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";

    public IReadOnlyList<StartupEntry> Read(CancellationToken cancel)
    {
        var found = new List<StartupEntry>();
        Values(RegistryHive.CurrentUser, RegistryView.Registry64, Run, StartupPlace.UserRun);
        Values(RegistryHive.CurrentUser, RegistryView.Registry64, RunOnce, StartupPlace.UserRunOnce);
        Values(RegistryHive.LocalMachine, RegistryView.Registry64, Run, StartupPlace.MachineRun);
        Values(RegistryHive.LocalMachine, RegistryView.Registry64, RunOnce, StartupPlace.MachineRunOnce);
        Values(RegistryHive.LocalMachine, RegistryView.Registry32, Run, StartupPlace.MachineRun32);
        Values(RegistryHive.LocalMachine, RegistryView.Registry32, RunOnce, StartupPlace.MachineRunOnce32);
        FolderItems(KnownFolder.Startup, StartupPlace.UserStartupFolder);
        FolderItems(KnownFolder.CommonStartup, StartupPlace.CommonStartupFolder);
        return found;

        void Values(RegistryHive hive, RegistryView view, string path, StartupPlace place)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(path, writable: false);
                if (key is null) return;
                foreach (string name in key.GetValueNames())
                {
                    if (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string data) continue;
                    found.Add(new StartupEntry(place, name, data, key.GetValueKind(name) == RegistryValueKind.ExpandString));
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }

        void FolderItems(KnownFolder folder, StartupPlace place)
        {
            if (known.Get(folder) is not { } path) return;
            try
            {
                foreach (string file in Directory.EnumerateFiles(path))
                {
                    if (Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    string? target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellLinks.TargetOf(file) : null;
                    found.Add(new StartupEntry(place, Path.GetFileNameWithoutExtension(file), file, false, target));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>.lnk files in the Start menu (both) and on the desktop (both), with their targets.</summary>
public sealed class WindowsShortcutList(IKnownFolders known) : IShortcutList
{
    public IReadOnlyList<ShortcutEntry> Read(CancellationToken cancel)
    {
        var found = new List<ShortcutEntry>();
        Links(KnownFolder.Programs, ShortcutPlace.StartMenu, true);
        Links(KnownFolder.CommonPrograms, ShortcutPlace.CommonStartMenu, true);
        Links(KnownFolder.Desktop, ShortcutPlace.Desktop, false);
        Links(KnownFolder.PublicDesktop, ShortcutPlace.PublicDesktop, false);
        return found;

        void Links(KnownFolder folder, ShortcutPlace place, bool deep)
        {
            if (known.Get(folder) is not { } path || !Directory.Exists(path)) return;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = deep, MaxRecursionDepth = 4, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
            };
            try
            {
                foreach (string link in Directory.EnumerateFiles(path, "*.lnk", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    found.Add(new ShortcutEntry(link, place, ShellLinks.TargetOf(link) ?? ""));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public string? TargetOf(string linkPath) => File.Exists(linkPath) ? ShellLinks.TargetOf(linkPath) ?? "" : null;
}

/// <summary>Reads a .lnk file's target through IShellLinkW. Loads read-only and never calls Resolve, which can search, show UI and rewrite the link.</summary>
internal static class ShellLinks
{
    public static string? TargetOf(string linkPath)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!);
            ((IPersistFile)link!).Load(linkPath, 0 /* STGM_READ */);
            var buffer = new StringBuilder(1024);
            ((IShellLinkW)link).GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
            return buffer.ToString();
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
        // The remaining methods are never called; their slots are declared so the table lines up.
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}

/// <summary>
/// Running processes and the file each runs from. Every process is opened with PROCESS_QUERY_LIMITED_INFORMATION
/// only; loaded modules are listed through a Toolhelp snapshot, which reads (never writes) the process. Nothing
/// is ever opened with the right to end a process or write to it.
/// </summary>
public sealed class WindowsProcessList : IProcessList
{
    private const uint QueryLimited = 0x1000;

    public IReadOnlyList<RunningProcess> Read(CancellationToken cancel)
    {
        var found = new List<RunningProcess>();
        foreach (var (pid, name) in Snapshot())
        {
            cancel.ThrowIfCancellationRequested();
            found.Add(new RunningProcess(pid, name, ImageOf(pid)));
        }
        return found;
    }

    /// <remarks>
    /// A file is matched by its text (widened from 8.3) and also by its folder's final path, as Windows
    /// resolves it (GetFinalPathNameByHandle): a module loaded through a junction, a <c>subst</c> drive or a
    /// short name is found under the real folder. A match is reported in <paramref name="path"/>'s own form,
    /// so the guard, which compares text, sees it. The folders' final paths are looked up once per call.
    /// </remarks>
    public (IReadOnlyList<InUseFile> Files, int Uninspected) InUseUnder(string path)
    {
        var found = new List<InUseFile>();
        int uninspected = 0;
        string target = FinalPath(path) ?? path;
        var finals = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

        string? Match(string file)
        {
            string wide = Widen(file);
            if (PathGuard.SameOrUnder(wide, path)) return wide;
            if (Path.GetDirectoryName(file) is not { Length: > 0 } folder) return null;
            if (!finals.TryGetValue(folder, out var final)) finals[folder] = final = FinalPath(folder);
            if (final is null) return null;
            string real = final + "\\" + Path.GetFileName(file);
            if (PathGuard.Same(real, target)) return path;
            return PathGuard.Under(real, target) ? path.TrimEnd('\\') + real[target.TrimEnd('\\').Length..] : null;
        }

        foreach (var (pid, name) in Snapshot())
        {
            if (pid <= 4) continue;
            if (ImageOf(pid) is { } image && Match(image) is { } running) found.Add(new InUseFile(pid, name, running, false));

            using var modules = CreateToolhelp32Snapshot(0x8 | 0x10 /* modules, 32-bit modules */, (uint)pid);
            if (modules.IsInvalid)
            {
                uninspected++;
                continue;
            }
            var entry = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>() };
            for (bool more = Module32FirstW(modules, ref entry); more; more = Module32NextW(modules, ref entry))
            {
                if (entry.ExePath is { Length: > 3 } raw && Match(raw) is { } module)
                    found.Add(new InUseFile(pid, name, module, true));
            }
        }
        return (found, uninspected);
    }

    /// <summary>
    /// The final path Windows resolves a file or folder to (junctions, symbolic links and <c>subst</c> drives
    /// followed), as a plain <c>C:\...</c> path; null when it cannot be opened or is not on a drive letter.
    /// Opens with no access rights (attributes only), so it reads nothing and locks nothing.
    /// </summary>
    public static string? FinalPath(string path)
    {
        if (path.Length < 3 || path[1] != ':' || path[2] != '\\') return null;
        const uint BackupSemantics = 0x02000000, OpenExisting = 3, ShareAll = 0x7;
        using var handle = CreateFileW(path, 0, ShareAll, IntPtr.Zero, OpenExisting, BackupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) return null;
        var buffer = new char[1024];
        uint got = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0 /* FILE_NAME_NORMALIZED | VOLUME_NAME_DOS */);
        if (got == 0 || got >= buffer.Length) return null;
        string final = new(buffer, 0, (int)got);
        if (final.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
        if (final.StartsWith(@"\\?\", StringComparison.Ordinal)) final = final[4..];
        if (final.Length < 3 || final[1] != ':' || final[2] != '\\') return null;
        return final.Length > 3 ? final.TrimEnd('\\') : final;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);

    private static List<(int Pid, string Name)> Snapshot()
    {
        var list = new List<(int, string)>();
        using var snapshot = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snapshot.IsInvalid) throw new SourceException($"Windows would not list the running programs (error {Marshal.GetLastWin32Error()}).");
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
            list.Add(((int)entry.ProcessId, entry.ExeFile));
        return list;
    }

    private static string? ImageOf(int pid)
    {
        if (pid <= 4) return null;
        using var handle = OpenProcess(QueryLimited, false, (uint)pid);
        if (handle.IsInvalid) return null;
        var buffer = new char[1024];
        uint length = (uint)buffer.Length;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref length) && length > 0 ? Widen(new string(buffer, 0, (int)length)) : null;
    }

    // A program started through a short (8.3) path reports it that way; widened, it compares with the guard's paths.
    private static string Widen(string path)
    {
        if (!path.Contains('~')) return path;
        var wide = new char[1024];
        uint got = GetLongPathNameW(path, wide, (uint)wide.Length);
        return got > 0 && got < wide.Length ? new string(wide, 0, (int)got) : path;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ModuleEntry
    {
        public uint Size, ModuleId, ProcessId, GlobalUsage, ProcessUsage;
        public IntPtr BaseAddress;
        public uint BaseSize;
        public IntPtr Module;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string ModuleName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] name, ref uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Module32FirstW(SafeFileHandle snapshot, ref ModuleEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Module32NextW(SafeFileHandle snapshot, ref ModuleEntry entry);
}
