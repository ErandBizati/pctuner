using System.Runtime.Intrinsics.X86;
using Microsoft.Win32;
using PcTuner.Core.Analysis;
using PcTuner.Core.Native;

namespace PcTuner.Core.Machine;

/// <summary>
/// Reads how the PC is set up. Everything is a read a standard user may make: registry values, property
/// queries, the firmware's tables. Nothing is written, no driver is loaded and no other program is started.
///
/// Meant to be called every ten minutes from a low-priority thread. Each fact is read on its own, so one that
/// throws or stalls becomes "could not be read" without costing the others; a read that stalls is abandoned
/// after a few seconds and not started again while the stalled one is still out.
/// </summary>
public sealed class MachineProbe
{
    /// <summary>How long one group of facts may take. A healthy read takes milliseconds.</summary>
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(4);
    private const int MaxDrives = 16;

    private readonly string _userName = Environment.UserName;
    private readonly string _userFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly HashSet<string> _logged = [];
    private readonly Dictionary<string, Task> _stalled = [];

    /// <summary>What a step produced. Built off to the side and merged only if the step finished in time.</summary>
    private sealed class Part
    {
        public List<MachineFact> Facts { get; } = [];
        public List<DriveHealth> Drives { get; } = [];
        public List<VolumeInfo> Volumes { get; } = [];
        public List<StartupItem> Startup { get; } = [];
        public string? Windows { get; set; }
        public double? UptimeHours { get; set; }
        public List<MemorySlot>? Slots { get; set; }
    }

    public MachineInfo Read()
    {
        var info = new MachineInfo { ReadAt = DateTimeOffset.Now };
        Step(info, "windows", "Windows", "Windows", ReadWindows);
        Step(info, "power-plan", "Power", "Power plan", ReadPower);
        Step(info, "game-mode", "Gaming", "Game settings", ReadGaming);
        Step(info, "memory-integrity", "Security", "Memory integrity", ReadSecurity);
        Step(info, "gpu-driver", "Graphics", "Graphics driver", ReadGraphics);
        Step(info, "cpu", "Processor", "Processor", ReadProcessor);
        Step(info, "ram", "Memory", "Memory modules", ReadMemory);
        Step(info, "page-file", "Memory", "Page file", ReadPageFile);
        Step(info, "drives", "Storage", "Drives", ReadDrives);
        Step(info, "volumes", "Storage", "Volumes", ReadVolumes);
        Step(info, "startup", "Start-up", "Programs that start with Windows", ReadStartup);

        // Names that come from the machine were cleaned where they were read. This last pass is for paths
        // only, so none can leave through a field nobody thought of; it does not look for the bare account
        // name, which in PcTuner's own sentences would match ordinary words on an account called "User".
        foreach (var fact in info.Facts)
        {
            fact.Name = MachineJudge.ScrubPaths(fact.Name, _userFolder);
            fact.Value = MachineJudge.ScrubPaths(fact.Value, _userFolder);
            fact.Detail = MachineJudge.ScrubPaths(fact.Detail, _userFolder);
        }
        return info;
    }

    /// <summary>For text the machine supplied: labels, device and plan names, error messages.</summary>
    private string Clean(string text) => MachineJudge.Scrub(text, _userName, _userFolder);

    private void Step(MachineInfo info, string id, string group, string name, Action<Part> read)
    {
        string? failure = null;
        if (_stalled.TryGetValue(id, out var earlier) && !earlier.IsCompleted)
        {
            failure = "an earlier read has still not returned";
        }
        else
        {
            _stalled.Remove(id);
            var part = new Part();
            var task = Task.Run(() => read(part));
            try
            {
                if (task.Wait(StepTimeout))
                {
                    info.Facts.AddRange(part.Facts);
                    info.Drives.AddRange(part.Drives);
                    info.Volumes.AddRange(part.Volumes);
                    info.Startup.AddRange(part.Startup);
                    info.Windows = part.Windows ?? info.Windows;
                    info.UptimeHours = part.UptimeHours ?? info.UptimeHours;
                    if (part.Slots is { } slots) (info.MemoryModules, info.MemorySlots, info.Slots) = (slots.Count(s => s.SizeBytes > 0), slots.Count, slots);
                    return;
                }
                _stalled[id] = task;
                failure = $"the read did not return within {StepTimeout.TotalSeconds:0} seconds";
            }
            catch (AggregateException e)
            {
                failure = e.InnerException?.GetType().Name ?? e.GetType().Name;
                LogOnce(id, $"machine audit: {name} could not be read: {Clean(e.InnerException?.Message ?? e.Message)}");
            }
        }

        LogOnce(id + ":stall", $"machine audit: {name}: {failure}");
        info.Facts.Add(new MachineFact
        {
            Id = id, Group = group, Name = name, Value = "Could not be read", State = FactState.Unknown,
            Detail = $"Windows did not answer ({failure}).",
        });
    }

    /// <summary>A fact that keeps failing would otherwise be logged every ten minutes for as long as the PC is on.</summary>
    private void LogOnce(string id, string message)
    {
        // A read that stalled earlier may still be running and reach this from its own thread.
        lock (_logged)
        {
            if (_logged.Add(id)) Log.Warn(message);
        }
    }

    /// <summary>Runs one read inside a step, so a single failing value does not take the step's other facts with it.</summary>
    private void Try(string id, Action read)
    {
        try
        {
            read();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LogOnce(id, $"machine audit: {id} could not be read: {e.GetType().Name}: {Clean(e.Message)}");
        }
    }

    // --- the steps ---

    private void ReadWindows(Part part)
    {
        Try("windows", () =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            int.TryParse(key?.GetValue("CurrentBuild") as string, out int build);
            part.Windows = MachineJudge.WindowsName(
                key?.GetValue("ProductName") as string, key?.GetValue("DisplayVersion") as string, build, key?.GetValue("UBR") as int? ?? 0);
            part.Facts.Add(MachineJudge.Windows(part.Windows));
        });
        Try("uptime", () =>
        {
            part.UptimeHours = Environment.TickCount64 / 3_600_000.0;
            // The Fast Startup flag is set on most PCs, but it does nothing unless hibernation is available.
            bool fastStartup = Dword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") == 1
                               && Dword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled") == 1;
            part.Facts.Add(MachineJudge.Uptime(part.UptimeHours.Value, fastStartup));
        });
        Try("pending-restart", () => part.Facts.Add(MachineJudge.PendingRestart(
            Exists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"),
            Exists(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))));
    }

    private void ReadPower(Part part)
    {
        Try("power-plan", () =>
        {
            if (MachineNative.ActivePowerPlan() is not { } plan) return;
            var kind = plan.Id.ToString() switch
            {
                "a1841308-3541-4fab-bc81-f71556f20b4a" => PowerPlan.PowerSaver,
                "381b4222-f694-41f0-9685-ff5bb260df2e" => PowerPlan.Balanced,
                "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => PowerPlan.HighPerformance,
                "e9a42b02-d5df-448d-aa00-03f14749eb61" => PowerPlan.Ultimate,
                _ => PowerPlan.Unknown,
            };
            part.Facts.Add(MachineJudge.PowerPlanFact(kind, Clean(plan.Name)));
        });
        Try("power-source", () =>
        {
            // A desktop has no battery and gets neither fact: "Mains" would be noise there.
            if (MachineNative.PowerStatus() is not { HasBattery: true } status) return;
            part.Facts.Add(MachineJudge.PowerSource(status.OnBattery, status.Percent));
            if (MachineNative.Battery() is { } battery) part.Facts.Add(MachineJudge.Battery(battery));
        });
    }

    private void ReadGaming(Part part)
    {
        Try("game-mode", () => part.Facts.Add(MachineJudge.GameMode(
            Dword(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled"))));
        Try("game-capture", () => part.Facts.Add(MachineJudge.GameCapture(
            Dword(Registry.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled"),
            Dword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled"),
            Dword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled"))));
        Try("gpu-scheduling", () => part.Facts.Add(MachineJudge.GpuScheduling(
            Dword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode"))));
        Try("windowed-games", () =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            part.Facts.Add(MachineJudge.WindowedGames(key?.GetValue("DirectXUserGlobalSettings") as string));
        });
    }

    private void ReadSecurity(Part part) => Try("memory-integrity", () => part.Facts.Add(MachineJudge.MemoryIntegrity(
        MachineNative.MemoryIntegrityRunning(),
        Dword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"),
        // CPUID leaf 1, ECX bit 31: a hypervisor is present. True on an ordinary PC with virtualisation-based security.
        X86Base.IsSupported ? (X86Base.CpuId(1, 0).Ecx & (1 << 31)) != 0 : null)));

    private void ReadGraphics(Part part) => Try("gpu-driver", () =>
    {
        // Software and virtual display drivers are present devices too; only cards on the PCI bus are reported.
        var cards = MachineNative.DisplayAdapters().Where(a => a.IsPci).Select(a => a with { Name = Clean(a.Name) }).ToList();
        for (int i = 0; i < cards.Count; i++)
        {
            string suffix = i == 0 ? "" : $"-{i + 1}";
            part.Facts.Add(MachineJudge.GpuDriver("gpu-driver" + suffix, cards[i], DateTimeOffset.Now));
            if (MachineJudge.GpuLink("gpu-link" + suffix, cards[i]) is { } link) part.Facts.Add(link);
        }
    });

    private void ReadProcessor(Part part) => Try("cpu", () =>
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        string name = Clean((key?.GetValue("ProcessorNameString") as string ?? "Processor").Trim());
        part.Facts.Add(MachineJudge.Cpu(name, MachineNative.ReadCpuLayout()));
    });

    private void ReadMemory(Part part) => Try("ram", () =>
    {
        var slots = MachineNative.SmbiosTables() is { } tables ? SmbiosMemory.ParseSlots(tables) : [];
        slots = [.. SmbiosMemory.Outwards([.. slots.Select(m => m with { Slot = Clean(m.Slot) })])];
        var modules = slots.Where(s => s.SizeBytes > 0).ToList();
        part.Slots = [.. slots.Select(s => new MemorySlot { Name = s.Slot, SizeBytes = s.SizeBytes, Type = s.Type, Form = s.Form })];
        part.Facts.Add(MachineJudge.Ram(modules, slots.Count));
        part.Facts.Add(MachineJudge.RamSpeed(modules));
    });

    private void ReadPageFile(Part part) => Try("page-file", () =>
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
        part.Facts.Add(MachineJudge.PageFile(key?.GetValue("PagingFiles") as string[]));
    });

    private void ReadDrives(Part part)
    {
        // Which volumes sit on which drive, so a drive can be shown as "Disk 0 (C:)".
        var letters = new Dictionary<int, List<string>>();
        Try("drive-letters", () =>
        {
            foreach (string letter in FixedVolumes().Select(d => d.Name[..2]))
            {
                if (StorageQuery.DriveNumberOf(letter) is not { } number) continue;
                if (!letters.TryGetValue(number, out var list)) letters[number] = list = [];
                list.Add(letter);
            }
        });

        // Drive numbers can have gaps (a card reader, a drive removed), so every number is tried.
        for (int number = 0; number < MaxDrives; number++)
        {
            int n = number;
            Try($"drive-{n}", () =>
            {
                if (StorageQuery.Read(n) is not { } raw) return;
                var drive = MachineJudge.Drive(
                    n, string.Join(" ", letters.GetValueOrDefault(n) ?? []), Clean(raw.Model), raw.BusType, raw.SeekPenalty, raw.SizeBytes, raw.Nvme);
                part.Drives.Add(drive);
                part.Facts.Add(MachineJudge.DriveFact(n, drive, raw.Nvme));
            });
        }
    }

    private void ReadVolumes(Part part)
    {
        string system = Path.GetPathRoot(Environment.SystemDirectory) ?? "";
        foreach (var drive in FixedVolumes())
        {
            Try($"volume-{drive.Name}", () =>
            {
                string letter = drive.Name[..2];
                var volume = new VolumeInfo
                {
                    Letter = letter,
                    Label = Clean(drive.VolumeLabel),
                    SizeBytes = drive.TotalSize,
                    FreeBytes = drive.TotalFreeSpace,
                };
                part.Volumes.Add(volume);
                part.Facts.Add(MachineJudge.Volume(volume, Win32EnvironmentProbe.DriveIsHardDisk(letter),
                    isSystem: drive.Name.Equals(system, StringComparison.OrdinalIgnoreCase)));
            });
        }
    }

    /// <summary>Only drives fixed in the PC: a network share or an empty card reader can take a long time to answer.</summary>
    private static List<DriveInfo> FixedVolumes() =>
        [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.Name.Length >= 2)];

    private void ReadStartup(Part part)
    {
        const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Run32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        FromRunKey(Registry.CurrentUser, Run, Approved + "Run", "Run (user)");
        FromRunKey(Registry.CurrentUser, Run32, Approved + "Run32", "Run (user)");
        FromRunKey(Registry.LocalMachine, Run, Approved + "Run", "Run (all users)");
        FromRunKey(Registry.LocalMachine, Run32, Approved + "Run32", "Run (all users)");
        FromFolder(Environment.SpecialFolder.Startup, Registry.CurrentUser);
        FromFolder(Environment.SpecialFolder.CommonStartup, Registry.LocalMachine);
        part.Facts.Add(MachineJudge.Startup(part.Startup));

        // Only the names of the values are read. The values are command lines, which can carry paths inside
        // the user's folder, account names and arguments; none of that is needed to say what starts.
        void FromRunKey(RegistryKey hive, string runPath, string approvedPath, string where) => Try($"startup:{where}:{runPath.Length}", () =>
        {
            using var run = hive.OpenSubKey(runPath);
            if (run is null) return;
            using var approved = hive.OpenSubKey(approvedPath);
            foreach (string name in run.GetValueNames())
            {
                if (name.Length == 0) continue; // the key's unnamed default value is not an entry
                part.Startup.Add(MachineJudge.StartupEntry(name, where, approved?.GetValue(name) as byte[], _userName, _userFolder));
            }
        });

        void FromFolder(Environment.SpecialFolder folder, RegistryKey hive) => Try($"startup:{folder}", () =>
        {
            string path = Environment.GetFolderPath(folder);
            if (path.Length == 0 || !Directory.Exists(path)) return;
            using var approved = hive.OpenSubKey(Approved + "StartupFolder");
            foreach (string file in Directory.EnumerateFiles(path))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                part.Startup.Add(MachineJudge.StartupEntry(
                    Path.GetFileNameWithoutExtension(fileName), "Startup folder", approved?.GetValue(fileName) as byte[], _userName, _userFolder));
            }
        });
    }

    // --- registry helpers ---

    private static int? Dword(RegistryKey hive, string path, string name)
    {
        using var key = hive.OpenSubKey(path);
        return key?.GetValue(name) as int?;
    }

    private static bool Exists(RegistryKey hive, string path)
    {
        using var key = hive.OpenSubKey(path);
        return key is not null;
    }
}
