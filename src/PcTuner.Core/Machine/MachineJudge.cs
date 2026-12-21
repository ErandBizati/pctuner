using System.Text.RegularExpressions;
using PcTuner.Core.Analysis;

namespace PcTuner.Core.Machine;

/// <summary>
/// Turns raw readings into facts worded for a person, and decides which state each gets. Pure: it takes
/// values and returns text, so every threshold and sentence here can be tested without the hardware.
///
/// The rule for states: Attention only where the research found a measured cost or a wear signal, and always
/// with advice. Where the evidence is split, absent or a trade-off (memory integrity, GPU scheduling, the
/// windowed-game switches), the fact is a Note that says what is known. Nothing here advises switching a
/// security feature off.
/// </summary>
public static partial class MachineJudge
{
    // --- thresholds ---

    /// <summary>
    /// NVMe "percentage used" at which wear is worth raising. The research's suggested alert level; the drive's
    /// own figure is an estimate of rated life consumed and reaching 100 does not by itself mean failure.
    /// </summary>
    public const int WearAttentionPercent = 90;

    /// <summary>
    /// Free space below which a volume is flagged. LTT Labs (October 2026) used about 10 GB as "nearly full"
    /// because some applications would not start with less; the same test found no frame-rate effect.
    /// </summary>
    public const long LowFreeBytes = 10L << 30;

    /// <summary>
    /// Fill level above which an SSD's load times were seen to lengthen slightly in that test (a 2 TB drive
    /// above 90%). Only a Note: the effect was small and only four drives were tried.
    /// </summary>
    public const double FullNotePercent = 90;

    /// <summary>
    /// Full-charge capacity, as a share of design capacity, below which a battery is called worn. Windows
    /// Central suggests thinking about replacement around 50%; Dell calls below 40% significantly degraded.
    /// </summary>
    public const double BatteryWornPercent = 50;

    /// <summary>
    /// How far below its rated speed memory must run before it is flagged. Firmware rounds the same speed two
    /// ways (2666 and 2667), and the standard speeds are at least 133 apart, so 50 separates the two cases.
    /// </summary>
    public const int RamSpeedMarginMhz = 50;

    // --- Windows ---

    /// <summary>"Windows 11 Pro 26H2, build 26300.9974". The registry still says "Windows 10" on Windows 11.</summary>
    public static string WindowsName(string? productName, string? displayVersion, int build, int revision)
    {
        string name = (productName ?? "Windows").Trim();
        // Windows 11 starts at build 22000 and never changed the product name in the registry.
        if (build >= 22000) name = name.Replace("Windows 10", "Windows 11");
        string version = string.IsNullOrWhiteSpace(displayVersion) ? "" : " " + displayVersion.Trim();
        return build > 0 ? $"{name}{version}, build {build}.{revision}" : name + version;
    }

    public static MachineFact Windows(string name) => new()
    {
        Id = "windows", Group = "Windows", Name = "Windows", Value = name, State = FactState.Note,
        Source = @"registry: HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion (ProductName, DisplayVersion, CurrentBuild, UBR)",
    };

    public static MachineFact Uptime(double hours, bool fastStartupInEffect) => new()
    {
        Id = "uptime", Group = "Windows", Name = "Running since last restart", Value = Duration(hours), State = FactState.Note,
        Detail = fastStartupInEffect
            ? "Fast Startup is in effect, so Shut down saves Windows' core to disk and resumes it instead of starting it afresh. This is the time since the last Restart, not since the PC was last switched on. It includes time spent asleep."
            : "Time since Windows last started. It includes time spent asleep.",
        Source = @"GetTickCount64; Fast Startup from HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power (HiberbootEnabled), which only counts when hibernation is enabled (...\Control\Power, HibernateEnabled)",
    };

    public static MachineFact PendingRestart(bool windowsUpdate, bool servicing)
    {
        bool pending = windowsUpdate || servicing;
        return new MachineFact
        {
            Id = "pending-restart", Group = "Windows", Name = "Restart pending",
            Value = pending ? "Yes" : "No",
            State = pending ? FactState.Note : FactState.Good,
            Detail = pending
                ? $"{(windowsUpdate ? "Windows Update" : "Windows servicing")} has changes that take effect at the next restart. Until then the PC runs a mix of old and new files."
                : "",
            Source = @"registry: whether HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired or ...\Component Based Servicing\RebootPending exists",
        };
    }

    // --- power ---

    public static MachineFact PowerPlanFact(PowerPlan plan, string name)
    {
        string shown = name.Length > 0 ? name : plan == PowerPlan.Unknown ? "A custom plan" : plan.ToString();
        var fact = new MachineFact
        {
            Id = "power-plan", Group = "Power", Name = "Power plan", Value = shown,
            Source = "PowerGetActiveScheme (the same as: powercfg /getactivescheme)",
        };
        switch (plan)
        {
            case PowerPlan.PowerSaver:
                fact.State = FactState.Attention;
                fact.Detail = "The Power saver plan limits processor speed.";
                fact.Advice = "Switch to Balanced or High performance in Control Panel, Power Options.";
                break;
            case PowerPlan.Balanced:
                fact.State = FactState.Good;
                fact.Detail = "Balanced is the plan Windows ships with.";
                break;
            default:
                fact.State = FactState.Note;
                fact.Detail = "Not the plan Windows ships with (Balanced). That is fine if it was chosen on purpose; no game measurement was found that favours it.";
                break;
        }
        return fact;
    }

    public static MachineFact PowerSource(bool onBattery, int? percent) => new()
    {
        Id = "power-source", Group = "Power", Name = "Power source",
        Value = (onBattery ? "Battery" : "Mains") + (percent is { } p ? $", {p}% charged" : ""),
        State = FactState.Note,
        Detail = onBattery
            ? "On battery most laptops lower their power limits, so the same game runs slower than when plugged in. That is the laptop working as designed, not a fault."
            : "",
        Source = "GetSystemPowerStatus",
    };

    public static MachineFact Battery(BatteryWear battery)
    {
        var fact = new MachineFact
        {
            Id = "battery-wear", Group = "Power", Name = "Battery condition",
            Source = "IOCTL_BATTERY_QUERY_INFORMATION (the same figures as: powercfg /batteryreport)",
        };
        if (battery.DesignedCapacity <= 0 || battery.FullChargedCapacity <= 0)
        {
            fact.State = FactState.Unknown;
            fact.Value = "Not reported";
            return fact;
        }

        double share = 100.0 * battery.FullChargedCapacity / battery.DesignedCapacity;
        string cycles = battery.CycleCount > 0 ? $" It has been through {battery.CycleCount:N0} charge cycles." : "";
        fact.Value = $"Holds {Math.Min(share, 100):0}% of its original charge";
        fact.Detail = $"Full charge is {battery.FullChargedCapacity:N0} of a designed {battery.DesignedCapacity:N0} (the battery's own figures).{cycles}";
        if (share < BatteryWornPercent)
        {
            fact.State = FactState.Attention;
            fact.Advice = "The battery holds less than half of what it did when new, so time away from the mains is short. If that matters, have it replaced; performance while plugged in is not affected.";
        }
        else
        {
            fact.State = FactState.Good;
        }
        return fact;
    }

    // --- gaming switches ---

    /// <param name="autoGameMode">The stored AutoGameModeEnabled value; null when it is absent, which means on.</param>
    public static MachineFact GameMode(int? autoGameMode)
    {
        bool on = autoGameMode != 0;
        return new MachineFact
        {
            Id = "game-mode", Group = "Gaming", Name = "Game Mode",
            Value = on ? "On" : "Off",
            State = on ? FactState.Good : FactState.Attention,
            Detail = on
                ? "On is how Windows ships." + (autoGameMode is null ? " The setting has never been changed, which Windows reads as on." : "")
                : "Windows ships with Game Mode on, and it has been turned off here. Independent tests of whether it is faster are split: two small tests in 2025 and 2026 found it slightly better, one found it worse on a six-core desktop. AMD's two-cluster X3D processors rely on it to keep a game on the right cores.",
            Advice = on ? "" : "Unless it was turned off on purpose for a game that ran worse with it, turn it back on in Settings, Gaming, Game Mode.",
            Source = @"registry: HKCU\Software\Microsoft\GameBar, AutoGameModeEnabled (absent means on)",
        };
    }

    public static MachineFact GameCapture(int? gameDvrEnabled, int? appCapture, int? backgroundRecording)
    {
        bool capture = gameDvrEnabled != 0 && appCapture != 0;
        bool background = capture && backgroundRecording == 1;
        return new MachineFact
        {
            Id = "game-capture", Group = "Gaming", Name = "Game Bar recording",
            Value = background ? "Records in the background" : capture ? "Available, not recording in the background" : "Off",
            State = FactState.Note,
            Detail = background
                ? "Windows keeps the last stretch of play recorded so it can be saved after the fact. That uses the video encoder and writes to disk the whole time a game runs; one relayed 2026 test put Game Bar's cost at about 1 frame a second. Settings, Gaming, Captures has the switch."
                : capture
                    ? "Game Bar can record when asked, and is not recording all the time."
                    : "",
            Source = @"registry: HKCU\System\GameConfigStore (GameDVR_Enabled); HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR (AppCaptureEnabled, HistoricalCaptureEnabled)",
        };
    }

    /// <param name="mode">HwSchMode: 2 is on, 1 is off; null when the value is absent.</param>
    public static MachineFact GpuScheduling(int? mode) => new()
    {
        Id = "gpu-scheduling", Group = "Graphics", Name = "Hardware-accelerated GPU scheduling",
        Value = mode switch { 2 => "On", 1 => "Off", null => "Not set", _ => $"Unrecognised ({mode})" },
        State = mode is null or 1 or 2 ? FactState.Note : FactState.Unknown,
        Detail = "Neither setting is the faster one: lab tests in 2020 found the difference within run-to-run variation, and none was found for current Windows. "
                 + "It has to be on for DLSS frame generation. For streaming, OBS suggests trying off and NVIDIA suggests on, with no measurement either way."
                 + (mode is null ? " The value is absent here, which usually means off or not supported by the graphics driver." : ""),
        Source = @"registry: HKLM\SYSTEM\CurrentControlSet\Control\GraphicsDrivers, HwSchMode (2 on, 1 off)",
    };

    /// <param name="settings">The DirectXUserGlobalSettings string, e.g. "SwapEffectUpgradeEnable=1;VRROptimizeEnable=0;".</param>
    public static MachineFact WindowedGames(string? settings)
    {
        int? windowed = Setting(settings, "SwapEffectUpgradeEnable"), vrr = Setting(settings, "VRROptimizeEnable");
        static string Say(int? value) => value switch { 1 => "on", 0 => "off", _ => "not set" };
        return new MachineFact
        {
            Id = "windowed-games", Group = "Graphics", Name = "Windowed-game optimisations",
            Value = $"Optimisations {Say(windowed)}; variable refresh rate {Say(vrr)}",
            State = FactState.Note,
            Detail = "Two switches in Settings, System, Display, Graphics. Microsoft says the first lowers latency for windowed and borderless games; no independent measurement of either was found. "
                     + "\"Not set\" means the switch has never been touched, and Windows then uses its default. The stored form of these settings comes from community documentation, not Microsoft.",
            Source = @"registry: HKCU\Software\Microsoft\DirectX\UserGpuPreferences, DirectXUserGlobalSettings",
        };
    }

    /// <summary>Reads one "Name=number;" entry. Tolerates stray text: the format is not documented.</summary>
    public static int? Setting(string? settings, string name)
    {
        foreach (string part in (settings ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = part.IndexOf('=');
            if (equals > 0 && part[..equals].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(part[(equals + 1)..].Trim(), out int value)) return value;
        }
        return null;
    }

    // --- security ---

    /// <param name="running">Whether the kernel is enforcing it now; null when that could not be read.</param>
    /// <param name="configured">The registry's Enabled value for the next start; null when absent.</param>
    public static MachineFact MemoryIntegrity(bool? running, int? configured, bool? hypervisor)
    {
        bool? on = running ?? (configured is { } c ? c == 1 : null);
        var fact = new MachineFact
        {
            Id = "memory-integrity", Group = "Security", Name = "Memory integrity",
            Value = on switch { true => "On", false => "Off", null => "Could not be read" },
            State = on is null ? FactState.Unknown : FactState.Note,
            Source = @"NtQuerySystemInformation (code integrity options) for the running state; registry HKLM\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity (Enabled) for the configured one. Windows Security, Device security, Core isolation shows the same.",
        };
        string hyper = hypervisor == true ? " The Windows hypervisor is running, which is normal and does not mean this is a virtual machine." : "";
        string pendingChange = running is { } r && configured is { } set && r != (set == 1)
            ? $" It is set to be {(set == 1 ? "on" : "off")} after the next restart."
            : "";
        fact.Detail = on switch
        {
            // A trade-off, stated with its cost on both sides. Deliberately no advice either way.
            true => "A Windows protection that stops tampered or vulnerable drivers running in the kernel; some anti-cheat (Riot's Vanguard) requires it. "
                    + "It has a measured cost: about 4 to 5% of average frame rate on one test bench (ComputerBase, September 2024, Ryzen 7 9700X with an RTX 4090 at 720p; from none to 13% depending on the game). No test on current Windows or processors was found. "
                    + "This is a choice between protection and that cost, and PcTuner does not recommend changing it." + pendingChange + hyper,
            false => "A Windows protection that stops tampered or vulnerable drivers running in the kernel. With it off, Windows does not enforce its list of known-vulnerable drivers, and games whose anti-cheat requires it (Riot's Vanguard) will not start. "
                     + "Microsoft is switching it on for existing Windows 11 PCs, so this may change after an update." + pendingChange + hyper,
            null => "",
        };
        return fact;
    }

    // --- graphics ---

    public static MachineFact GpuDriver(string id, DisplayAdapter adapter, DateTimeOffset now)
    {
        string version = adapter.Provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            ? $"{NvidiaVersion(adapter.DriverVersion)} ({adapter.DriverVersion})"
            : adapter.DriverVersion;
        string dated = adapter.DriverDate is { } date ? $", dated {date:yyyy-MM-dd}" : "";
        string age = adapter.DriverDate is { } d && now.Date > d
            ? $"The driver is dated {Age((now.Date - d).TotalDays)} ago. "
            : "";
        return new MachineFact
        {
            Id = id, Group = "Graphics", Name = $"Graphics driver ({adapter.Name})",
            Value = version.Length > 0 ? version + dated : "Not reported",
            State = version.Length > 0 ? FactState.Note : FactState.Unknown,
            Detail = age + "Newer is not always better: both an old driver and a new one have caused measured problems, so an age alone is not a fault. Worth knowing when something starts to stutter after an update, or when a game asks for a newer driver.",
            Source = @"device tree (present display adapters) and registry: HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\<n> (DriverVersion, DriverDate)",
        };
    }

    /// <summary>NVIDIA's own number is the last five digits of Windows' one: 32.0.16.1088 is 610.88.</summary>
    public static string NvidiaVersion(string windowsVersion)
    {
        string digits = string.Concat(windowsVersion.Split('.').TakeLast(2));
        return digits.Length >= 5 && digits.All(char.IsAsciiDigit) ? $"{digits[^5..^2]}.{digits[^2..]}" : windowsVersion;
    }

    /// <summary>Null when Windows gave no link figures for this adapter.</summary>
    public static MachineFact? GpuLink(string id, DisplayAdapter adapter)
    {
        if (adapter.LinkWidth is not { } width || adapter.LinkWidthMax is not { } widthMax) return null;
        string speed = adapter.LinkSpeed is { } s && adapter.LinkSpeedMax is { } sMax ? $" Windows also gives a speed of generation {s} of {sMax}." : "";
        return new MachineFact
        {
            Id = id, Group = "Graphics", Name = $"Graphics card slot link ({adapter.Name})",
            Value = $"{width} of {widthMax} lanes",
            // Never Attention: on the development PC Windows' speed figure disagreed with the driver's own.
            State = FactState.Note,
            Detail = (width < widthMax
                         ? "The card is using fewer lanes than it supports. That can be the slot it is in (some long slots are wired for fewer lanes) or a card not fully seated; whether it matters depends on the card."
                         : "The card is using every lane it supports.")
                     + speed + " The speed is not to be trusted on its own: on the PC this was developed on, Windows reported the slowest speed while the graphics driver reported full speed at the same moment. The lane count agreed. Where the card's own software shows the link, believe that.",
            Source = "device properties DEVPKEY_PciDevice_CurrentLinkWidth, MaxLinkWidth, CurrentLinkSpeed, MaxLinkSpeed",
        };
    }

    // --- memory ---

    public static MachineFact Ram(IReadOnlyList<MemoryModule> modules, int slots)
    {
        long total = modules.Sum(m => m.SizeBytes);
        string type = modules.Select(m => m.Type).FirstOrDefault(t => t.Length > 0) ?? "";
        var fact = new MachineFact
        {
            Id = "ram", Group = "Memory", Name = "Memory modules",
            Value = modules.Count == 0 ? "Not reported" : $"{Size(total)} {type}".TrimEnd() + $" in {modules.Count} of {slots} slots",
            State = modules.Count == 0 ? FactState.Unknown : FactState.Note,
            Source = "firmware memory records (SMBIOS type 17) through GetSystemFirmwareTable; the same data as Win32_PhysicalMemory",
        };
        if (modules.Count == 0) return fact;

        fact.Detail = string.Join("; ", modules.Select(m => $"{(m.Slot.Length > 0 ? m.Slot : "slot")}: {Size(m.SizeBytes)}")) + ".";
        // One module is certainly single-channel. More than one may or may not be paired: the firmware's slot
        // names are free text, so nothing is claimed about them.
        if (modules.Count == 1 && slots > 1)
            fact.Detail += " A single module runs in single-channel mode. One test measured that at about 8% slower in games on a Core i5-14600K and under 3% on AMD X3D processors; a second matching module removes it.";
        return fact;
    }

    public static MachineFact RamSpeed(IReadOnlyList<MemoryModule> modules)
    {
        var fact = new MachineFact
        {
            Id = "ram-speed", Group = "Memory", Name = "Memory speed",
            Source = "firmware memory records (SMBIOS type 17): Speed and Configured Memory Speed",
        };
        var known = modules.Where(m => m.ConfiguredMhz > 0).ToList();
        if (known.Count == 0)
        {
            fact.State = FactState.Unknown;
            fact.Value = "Not reported by the firmware";
            return fact;
        }

        int configured = known.Min(m => m.ConfiguredMhz), rated = known.Max(m => m.RatedMhz);
        const string Hedge = " Windows cannot read the module's faster profiles (XMP or EXPO) without a driver, and some firmware writes the same number into both fields, so this cannot be confirmed from here.";
        if (rated - configured > RamSpeedMarginMhz)
        {
            fact.State = FactState.Attention;
            fact.Value = $"Running at {configured}, rated for {rated}";
            fact.Detail = $"The firmware reports modules rated for {rated} MHz running at {configured} MHz. That is what it looks like when the memory profile (XMP or EXPO) is off, which also happens by itself after a BIOS update. "
                          + "One test measured about 10% in average frame rate and 21% in the slowest moments in one game, and about 3% in another, between stock and profile speeds." + Hedge;
            fact.Advice = "Possible, not certain: check in the BIOS setup that the memory profile (XMP, EXPO or DOCP) is enabled. It is a BIOS setting, not a Windows one.";
        }
        else
        {
            fact.State = FactState.Note;
            fact.Value = $"Running at {configured}";
            fact.Detail = (rated > 0 ? "The firmware reports the modules running at the speed it lists for them." : "The firmware gives no rated speed to compare with.") + Hedge;
        }
        return fact;
    }

    public static MachineFact PageFile(string[]? entries)
    {
        var fact = new MachineFact
        {
            Id = "page-file", Group = "Memory", Name = "Page file",
            Source = @"registry: HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management, PagingFiles",
        };
        var set = entries?.Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
        if (set is null)
        {
            fact.State = FactState.Unknown;
            fact.Value = "Could not be read";
        }
        else if (set.Count == 0)
        {
            fact.State = FactState.Attention;
            fact.Value = "Off";
            fact.Detail = "With no page file, the most Windows can promise to programs is slightly less than the installed memory. Games commit more than they use (one 32 GB gaming PC was seen with 39 GB committed), and at the limit they crash or fail to load however much memory looks free.";
            fact.Advice = "Set it back to \"System managed size\" in System Properties, Advanced, Performance, Virtual memory. It needs an administrator and a restart.";
        }
        else if (Samplers.MemorySampler.IsManaged([.. set]) == true)
        {
            fact.State = FactState.Good;
            fact.Value = "Sized by Windows";
            fact.Detail = "Windows grows the page file when programs need more than the installed memory, as long as the disk has room.";
        }
        else
        {
            fact.State = FactState.Note;
            fact.Value = "Fixed size";
            fact.Detail = "The page file has a fixed size, so the commit limit cannot grow. That is fine while the limit is not reached; PcTuner warns when commit gets close to it.";
        }
        return fact;
    }

    // --- processor ---

    public static MachineFact Cpu(string name, CpuLayout? layout)
    {
        var fact = new MachineFact
        {
            Id = "cpu", Group = "Processor", Name = "Processor", Value = name, State = FactState.Note,
            Source = @"registry: HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0; GetLogicalProcessorInformationEx; GetSystemCpuSetInformation",
        };
        if (layout is null) return fact;

        var classes = layout.CoresPerEfficiencyClass;
        string cores = classes.Count == 2
            ? $"{classes[0]} performance and {classes[1]} efficiency cores"
            : classes.Count > 2 ? $"{layout.Cores} cores in {classes.Count} classes" : $"{layout.Cores} cores";
        string smt = layout.Smt ? "two threads per core on at least some cores" : "one thread per core";
        fact.Detail = $"{cores}, {layout.Threads} threads ({smt})."
                      + (layout.CacheGroups > 1
                          ? $" The cores form {layout.CacheGroups} groups that each share their own cache; a game runs best when its threads stay inside one group."
                          : "")
                      + (layout.ParkedThreads > 0
                          ? $" {layout.ParkedThreads} of {layout.Threads} threads are parked right now: Windows is keeping work off them, which is intended on some processors while a game runs and otherwise comes and goes with load."
                          : "");
        return fact;
    }

    // --- storage ---

    public static string BusName(int busType) => busType switch
    {
        17 => "NVMe", 11 => "SATA", 3 => "ATA", 7 => "USB", 8 => "RAID", 10 => "SAS", 12 => "SD", 13 => "MMC",
        14 => "Virtual", 15 => "Virtual", 16 => "Storage Spaces", 1 => "SCSI", _ => "",
    };

    /// <summary>The wire type for a drive: what was read, with a verdict only where the drive gave one.</summary>
    public static DriveHealth Drive(int number, string letters, string model, int busType, bool? seekPenalty, long sizeBytes, NvmeHealth? nvme) => new()
    {
        Name = letters.Length > 0 ? $"Disk {number} ({letters})" : $"Disk {number}",
        Model = model,
        Bus = BusName(busType),
        Media = seekPenalty switch { true => "HDD", false => "SSD", null => "" },
        SizeBytes = sizeBytes,
        WearPercent = nvme?.PercentUsed,
        TemperatureC = nvme is null ? null : Math.Round(nvme.TemperatureC, 1),
        Health = nvme is null ? "" : nvme.CriticalWarning == 0 ? "Healthy" : "Warning",
        ReadErrors = nvme?.MediaErrors,
        PowerOnHours = nvme?.PowerOnHours,
    };

    public static MachineFact DriveFact(int number, DriveHealth drive, NvmeHealth? nvme)
    {
        string kind = $"{drive.Bus} {drive.Media}".Trim();
        var fact = new MachineFact
        {
            Id = $"drive-{number}", Group = "Storage",
            Name = drive.Model.Length > 0 ? $"{drive.Name}, {drive.Model}" : drive.Name,
            Source = "storage property queries through a handle opened with no access rights (IOCTL_STORAGE_QUERY_PROPERTY); NVMe health log page 2, the method smartmontools uses",
        };
        string what = $"{Size(drive.SizeBytes)} {kind}".Trim();
        if (nvme is null)
        {
            fact.State = FactState.Note;
            fact.Value = what + ", health not readable";
            fact.Detail = drive.Bus == "NVMe"
                ? "This drive did not answer the health query. That is known to happen behind Intel's RAID and VMD storage driver."
                : "Wear and health figures for drives that are not NVMe need administrator rights, which PcTuner does not use.";
            return fact;
        }

        var problems = new List<string>();
        if ((nvme.CriticalWarning & 1) != 0) problems.Add("its spare space has fallen below the drive's own threshold");
        if ((nvme.CriticalWarning & 2) != 0) problems.Add("its temperature is outside the drive's own limits");
        if ((nvme.CriticalWarning & 4) != 0) problems.Add("it reports its reliability as degraded");
        if ((nvme.CriticalWarning & 8) != 0) problems.Add("it has put itself in read-only mode");
        if ((nvme.CriticalWarning & 16) != 0) problems.Add("its backup power for cached data has failed");
        if (nvme.CriticalWarning == 0 && nvme.SparePercent <= nvme.SpareThresholdPercent)
            problems.Add($"its spare space ({nvme.SparePercent}%) is at the drive's threshold ({nvme.SpareThresholdPercent}%)");
        bool worn = nvme.PercentUsed >= WearAttentionPercent;

        fact.Value = $"{what}, {(problems.Count > 0 ? "reports a warning" : "healthy")}, {nvme.PercentUsed}% of rated life used, {nvme.TemperatureC:0} °C";
        fact.Detail = $"The drive's own health log: {nvme.PercentUsed}% of rated life used, {nvme.SparePercent}% spare space (threshold {nvme.SpareThresholdPercent}%), "
                      + $"{nvme.MediaErrors:N0} media errors, {nvme.PowerOnHours:N0} hours powered on."
                      + (problems.Count > 0 ? $" Warning: {string.Join("; ", problems)}." : "")
                      + (worn ? " \"Rated life used\" is the maker's estimate; reaching 100% means the rated endurance is spent, not that the drive has failed." : "");
        if (problems.Count > 0 || worn)
        {
            fact.State = FactState.Attention;
            fact.Advice = problems.Count > 0
                ? "Back up what is on this drive now, then check it with the maker's own tool. A drive that raises this warning can stop working with little further notice."
                : "Keep a current backup of what is on this drive and plan to replace it. It is past most of the writing it was built for.";
        }
        else
        {
            fact.State = FactState.Good;
        }
        return fact;
    }

    /// <param name="hardDisk">Whether the volume is on a spinning disk; null when unknown.</param>
    public static MachineFact Volume(VolumeInfo volume, bool? hardDisk, bool isSystem)
    {
        double usedPercent = volume.SizeBytes > 0 ? 100.0 * (volume.SizeBytes - volume.FreeBytes) / volume.SizeBytes : 0;
        var fact = new MachineFact
        {
            Id = $"volume-{volume.Letter.TrimEnd(':').ToLowerInvariant()}", Group = "Storage",
            Name = $"Volume {volume.Letter}" + (volume.Label.Length > 0 ? $" ({volume.Label})" : ""),
            Value = $"{Size(volume.FreeBytes)} free of {Size(volume.SizeBytes)}",
            Source = "GetDiskFreeSpaceEx for each fixed volume",
        };
        if (volume.FreeBytes < LowFreeBytes && volume.SizeBytes > LowFreeBytes)
        {
            fact.State = FactState.Attention;
            fact.Detail = $"Under {Size(LowFreeBytes)} is free. In a 2026 test some programs would not start with less than about that. A full drive did not lower frame rates in that test; the risk is programs failing, updates not installing"
                          + (isSystem ? ", and Windows being unable to grow the page file when memory runs short." : ".");
            fact.Advice = "Free some space: Settings, System, Storage shows what is using it. Moving or removing a game you no longer play is usually the quickest gain.";
        }
        else if (usedPercent >= FullNotePercent && hardDisk == false)
        {
            fact.State = FactState.Note;
            fact.Detail = $"{usedPercent:0}% full. One 2026 test of four SSDs found games loading slightly slower from a nearly full drive (about 10% between under half full and full on 1 TB drives) and no change in frame rate. Load times only; nothing needs doing.";
        }
        else
        {
            fact.State = FactState.Good;
        }
        return fact;
    }

    // --- start-up ---

    /// <summary>
    /// Whether Task Manager's Start-up page has an entry switched on. Windows keeps a small binary record per
    /// entry; its first byte is even when enabled (02, 06) and odd when disabled (03). No record means enabled.
    /// </summary>
    public static bool StartupEnabled(byte[]? approved) => approved is not { Length: > 0 } || (approved[0] & 1) == 0;

    public static MachineFact Startup(IReadOnlyList<StartupItem> items)
    {
        int enabled = items.Count(i => i.Enabled);
        return new MachineFact
        {
            Id = "startup", Group = "Start-up", Name = "Programs that start with Windows",
            Value = $"{enabled} on, {items.Count - enabled} switched off",
            State = FactState.Note,
            Detail = "Counted from the Run keys and the Startup folders, for this user and for all users. Store apps and scheduled tasks that start at sign-in are not counted. "
                     + "No measurement of what start-up programs cost in games was found, so the number alone is not a fault; what matters is what each one does while a game runs, and the findings report that when it is measured.",
            Source = @"registry value names under ...\CurrentVersion\Run (HKCU, HKLM and the 32-bit view) and the two Startup folders; on or off from ...\Explorer\StartupApproved. Names only: the commands are not read.",
        };
    }

    // --- privacy ---

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\/:*?""<>|\r\n]+", RegexOptions.IgnoreCase)]
    private static partial Regex UserFolderPattern();

    /// <summary>
    /// Takes the account out of text that came from the machine (a start-up entry's name, a volume label, a
    /// device name) before it leaves the collector: the user's folder becomes "(user folder)" and the bare
    /// account name "(user)". Anything after the folder is kept, since "(user folder)\AppData\..." is what
    /// makes a location useful. Not for PcTuner's own sentences: an account called "User" would be found in them.
    /// </summary>
    public static string Scrub(string text, string userName, string userFolder)
    {
        if (text.Length == 0) return text;
        // A one- or two-letter account name would match inside ordinary words; such a name is left alone.
        // Done before the folder is replaced, so the placeholder itself is never mistaken for the account.
        string folderless = ScrubPaths(text, userFolder);
        if (userName.Length < 3) return folderless;

        var result = new System.Text.StringBuilder();
        string[] pieces = folderless.Split("(user folder)");
        for (int i = 0; i < pieces.Length; i++)
        {
            if (i > 0) result.Append("(user folder)");
            result.Append(Regex.Replace(pieces[i], $@"(?<![A-Za-z0-9]){Regex.Escape(userName)}(?![A-Za-z0-9])", "(user)", RegexOptions.IgnoreCase));
        }
        return result.ToString();
    }

    /// <summary>Replaces any user's folder with "(user folder)". Safe on any text, PcTuner's own sentences included.</summary>
    public static string ScrubPaths(string text, string userFolder)
    {
        if (text.Length == 0) return text;
        if (userFolder.Length > 3) text = text.Replace(userFolder, "(user folder)", StringComparison.OrdinalIgnoreCase);
        return UserFolderPattern().Replace(text, "(user folder)");
    }

    /// <summary>A start-up entry as it may be shown: a name and where it is registered, and nothing else.</summary>
    public static StartupItem StartupEntry(string name, string where, byte[]? approved, string userName, string userFolder) => new()
    {
        Name = Scrub(name.Trim(), userName, userFolder),
        Where = where,
        Enabled = StartupEnabled(approved),
    };

    // --- wording helpers ---

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.#} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GB",
        _ => $"{bytes / (double)(1L << 20):0} MB",
    };

    public static string Duration(double hours) => hours switch
    {
        < 1 => $"{Math.Max(1, hours * 60):0} minutes",
        < 48 => $"{hours:0} hours",
        _ => $"{hours / 24:0} days",
    };

    private static string Age(double days) => days switch
    {
        < 60 => $"{days:0} days",
        < 730 => $"{days / 30.44:0} months",
        _ => $"{days / 365.25:0.#} years",
    };
}
