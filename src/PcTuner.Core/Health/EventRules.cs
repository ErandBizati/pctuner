using PcTuner.Core.Store;

namespace PcTuner.Core.Health;

/// <summary>An event as Windows logged it, reduced to what the rules need.</summary>
/// <param name="Level">1 critical, 2 error, 3 warning, 4 information.</param>
/// <param name="Data">The event's values in order; empty strings for those without one.</param>
/// <param name="Names">The name of each value, in the same order, where the event names them; "" where it does not.</param>
public sealed record LoggedEvent(string Log, string Provider, int Id, int Level, DateTimeOffset At, string[] Data, string[]? Names = null)
{
    public string this[int i] => i >= 0 && i < Data.Length ? Data[i].Trim() : "";

    /// <summary>The value with this name, or "" when the event has none by that name.</summary>
    public string Named(string name) => Names is null ? "" : this[Array.FindIndex(Names, n => n.Equals(name, StringComparison.OrdinalIgnoreCase))];

    public bool Has(string name) => Names is not null && Array.Exists(Names, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Turns Windows' own error events into plain language. Known faults have a rule each. An error nobody wrote a
/// rule for is still noted, as "other errors from X", because the odd ones are the point; only events known to
/// be harmless on healthy PCs are dropped.
/// </summary>
public static class EventRules
{
    /// <summary>Events that are logged on PCs with nothing wrong, with why.</summary>
    private static readonly HashSet<(string, int)> Harmless =
    [
        ("Microsoft-Windows-DistributedCOM", 10016), // Microsoft says to ignore it: by design
        ("Microsoft-Windows-DistributedCOM", 10010),
        ("Microsoft-Windows-CertificateServicesClient-AutoEnrollment", 64),
        ("Microsoft-Windows-Windows Firewall With Advanced Security", 2042),
        ("Microsoft-Windows-WMI", 63),
        ("Microsoft-Windows-System-Restore", 8303),
        ("Microsoft-Windows-RestartManager", 10010),
        ("Microsoft-Windows-WLAN-AutoConfig", 10002), // logged on every shutdown
        ("Microsoft-Windows-Security-SPP", 16394),
        ("Microsoft-Windows-Winlogon", 6004),
        ("VSS", 8193), ("VSS", 13),                   // follows almost every Windows update
        ("EventLog", 6008),                           // the same shutdown as Kernel-Power 41
    ];

    /// <param name="deviceName">Gives a device's name for its instance id, when one is wanted and can be had.</param>
    public static Sighting? Classify(LoggedEvent e, Func<string, string?>? deviceName = null)
    {
        if (Harmless.Contains((e.Provider, e.Id))) return null;
        // A Store app was open, so its update waited. Windows calls that a failure; it is ordinary.
        if (e is { Provider: "Microsoft-Windows-WindowsUpdateClient", Id: 20 } && e[0].Equals("0x80073d02", StringComparison.OrdinalIgnoreCase)) return null;
        // "An error nobody wrote a rule for" is for the two main logs only. The operational logs are read for
        // the events named here and nothing else: their other entries carry account names, network names and
        // query texts, and plenty of them are logged as errors on PCs with nothing wrong.
        return Known(e, deviceName) ?? (e.Log is "System" or "Application" ? Unknown(e) : null);
    }

    private static string Source(string log) => log switch
    {
        EventLogReader.Defender => "Defender log",
        EventLogReader.DeviceSetup => "device setup log",
        _ => $"{log} log",
    };

    private static Sighting? Known(LoggedEvent e, Func<string, string?>? deviceName)
    {
        Sighting Make(string id, Severity severity, string title, string detail, string advice,
            string program = "", OffenceKind? offence = null, bool note = false) =>
            new(id, severity, title, detail, advice, Source(e.Log), e.At, IsNote: note, Program: program, Offence: offence);

        switch (e.Provider, e.Id)
        {
            case ("Application Popup", 26):
            {
                // "explorer.exe - System Error" and the message. Blank ones carry nothing to report.
                if (e[0].Length == 0) return null;
                string program = e[0].Split(" - ")[0];
                // The box's caption is usually the program's file name, but can be any window's title.
                bool named = program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
                return Make($"popup:{program}", Severity.Warning, $"{program} showed an error and stopped", e[1],
                    "Once is bad luck; several times means something in or loaded into that program is faulty. Look at what it loads (add-ons, overlays, skins) and update those first.",
                    named ? program : "", named ? OffenceKind.Other : null);
            }
            case ("Application Error", 1000):
            {
                string module = e[3];
                bool own = module.Equals(e[0], StringComparison.OrdinalIgnoreCase);
                return Make($"crash:{e[0]}", Severity.Warning, $"{e[0]} crashed",
                    $"The fault was in {(own ? "the program itself" : module)}, code 0x{Hex(e[6])} ({Code(e[6])}).",
                    own ? "Update or reinstall the program." : $"{module} is where it stopped, which is not always what caused it. If it belongs to an add-on, overlay or driver, update that first.",
                    e[0], OffenceKind.Crash);
            }
            case ("Application Hang", 1002):
                return Make($"hang:{e[0]}", Severity.Info, $"{e[0]} stopped responding", "Windows closed it because it had stopped responding.",
                    "Once is ordinary. If it keeps happening, check whether the PC was short of memory or the disk was busy at the time.",
                    e[0], OffenceKind.Hang);
            case (".NET Runtime", 1026):
            {
                string program = e[0].Split('\n')[0].Replace("Application:", "", StringComparison.Ordinal).Trim();
                return Make($"crash:{program}", Severity.Warning, $"{program} crashed", "It stopped on an error it did not handle.", "Update or reinstall the program.",
                    program, OffenceKind.Crash);
            }
            case ("Microsoft-Windows-Winlogon", 1002):
                return Make("shell-restart", Severity.Warning, "The desktop and taskbar (Explorer) crashed and restarted",
                    "Windows restarted the shell after it stopped unexpectedly.",
                    "The usual causes are things loaded into Explorer: taskbar or Start menu replacements, context-menu add-ons and overlays. Update or remove those one at a time.",
                    "explorer.exe", OffenceKind.Crash);

            case ("Service Control Manager", 7031 or 7034):
                return Make($"service-crash:{e[0]}", Severity.Warning, $"The service \"{e[0]}\" stopped unexpectedly", "It ended without being asked to.",
                    "Update the program it belongs to. If it is a driver helper or an overlay, that also affects games.");
            case ("Service Control Manager", 7000 or 7009 or 7011 or 7022 or 7023 or 7024 or 7038):
            {
                // The two about a service not answering give the time allowed first and the name second.
                string service = e.Id is 7009 or 7011 ? e[1] : e[0];
                return Make($"service-fail:{service}", Severity.Info, $"The service \"{service}\" failed to start or run",
                    e.Id is 7009 or 7011 ? "It did not answer in time." : $"Windows reported: {Words(e[1])}",
                    "If a program has stopped working, this is likely to be why; reinstall or update it.");
            }
            case ("Service Control Manager", 7026):
                return Make("driver-load", Severity.Info, "A driver did not load at startup", e[0], "Update or remove the program the driver belongs to.");

            case ("disk", 7 or 51 or 52 or 11 or 153 or 154):
            case ("stornvme" or "storahci" or "iaStorAC" or "iaStorVD", 11 or 129 or 153):
                // 129 is a request that got no answer in time, after which Windows resets the connection. The
                // source is the driver that noticed, which is not necessarily the part at fault
                // (additional_hidden_faults.md, "Storage" and section 3). The Storport log that has more on it
                // cannot be read unelevated (machine_checks_dev_pc.md), so this event is all there is.
                if (e.Id == 129)
                    return Make($"disk:{e.Provider}:{e[0]}", Severity.Warning, "A drive stopped answering and was reset",
                        $"{e.Provider} event 129: a request to {e[0]} got no answer in time, and Windows reset the connection to it.",
                        $"Everything waiting on that drive freezes for seconds each time. {e.Provider} is the driver that noticed, not necessarily the part at fault: the drive, its cable or slot, and power saving on the link are all candidates. Back up what is on it first.");
                return Make($"disk:{e.Provider}:{e[0]}", e.Id is 7 or 52 ? Severity.Critical : Severity.Warning, "A drive is reporting errors",
                    $"{e.Provider} event {e.Id}: {e[0]}.",
                    "Back up what is on it first. Then check its health and cable. A drive that times out makes games and the whole PC freeze for seconds.");
            case ("Ntfs" or "Microsoft-Windows-Ntfs", 55 or 98 or 137):
                // 98 is also logged to say that a volume is healthy; that one is level 4.
                return e.Level > 3 ? null : Make("ntfs", Severity.Warning, "The file system on a drive has errors", e[0], "Back up, then run chkdsk on that drive.");
            case ("Microsoft-Windows-WHEA-Logger", _):
            {
                // By level, as the provider registers them: errors are fatal, warnings were corrected. The
                // numbers differ between Windows builds and one (29) contradicts itself, so there is no table of
                // meanings here (machine_checks_dev_pc.md, "Provider metadata"). Which part reported it is
                // taken from the event's own fields, and each part is its own entry, so that a stream from one
                // slot is not lost among the odd one from elsewhere (hidden_faults_catalogue.md, section 6).
                if (e.Level > 3) return null; // "a hardware event has occurred": information only
                bool fatal = e.Level <= 2;
                var (part, where, lead) = WheaPart(e);
                return Make($"whea:{(fatal ? "error" : "corrected")}{(part.Length > 0 ? ":" + part : "")}", fatal ? Severity.Critical : Severity.Warning,
                    fatal ? "The hardware reported an error" : "The hardware corrected an error",
                    $"{(where.Length > 0 ? $"Reported by {where}. " : "")}WHEA event {e.Id}.",
                    (fatal ? "" : "Corrected means nothing was lost this time. ") + lead + " Put those back to default and see whether it stops.");
            }
            case ("Microsoft-Windows-Kernel-Processor-Power", 37):
            {
                // The firmware telling Windows to keep a processor below its full speed. Intel and Microsoft
                // both call it part of normal power management, logged on healthy PCs, so it is a note: it is
                // kept to be placed against faults, and not listed as one (additional_hidden_faults.md,
                // sections 1 and 3; gapfill_remaining_faults.md, section 5).
                string seconds = e.Has("CapDurationInSeconds") ? e.Named("CapDurationInSeconds") : e[2];
                return Make("firmware-limit", Severity.Info, "The firmware limited the processor's speed",
                    "The PC's firmware told Windows to hold a processor below its full speed" + (seconds is "" or "0" ? "." : $", for {seconds} seconds since it last said so."),
                    "Ordinary on its own. A power limit set in the BIOS and a board protecting itself from heat both show this way; it matters only if the PC is slow under load at the same times.",
                    note: true);
            }
            case ("Microsoft-Windows-Kernel-Power", 41):
                return Make("dirty-shutdown", Severity.Warning, "The PC stopped without shutting down properly",
                    e[0] is "" or "0" ? "It lost power, was reset, or froze: no crash code was recorded." : $"It crashed with stop code 0x{Hex(e[0])}.",
                    "Expected if you held the power button or lost power. If not, check the power supply, overclock and temperatures.");
            case ("Microsoft-Windows-WER-SystemErrorReporting" or "BugCheck", 1001):
                return Make("bluescreen", Severity.Critical, "Windows crashed (blue screen)", e[0], "Look the stop code up, and undo whatever was last changed: a driver, an overclock, a memory profile.");
            case ("Display", 4101):
                return Make("gpu-reset", Severity.Warning, "The graphics driver stopped responding and was restarted", e[0],
                    "Usually an unstable overclock, a driver fault or the card overheating.");
            case ("nvlddmkm" or "amdkmdag" or "amdwddmg" or "igfxn" or "igfx", _):
                return e.Level > 3 ? null : Make($"gpu-driver:{e.Provider}", Severity.Warning, "The graphics driver reported an error", $"{e.Provider} event {e.Id}.",
                    "A few around a driver update or a crash are ordinary. A steady stream means the driver, the card or an overclock is at fault.");
            case ("Microsoft-Windows-Resource-Exhaustion-Detector", 2004):
                return Make("low-memory", Severity.Warning, "Windows ran low on memory", "Windows recorded which programs were using the most.",
                    "The Memory view shows what is holding it now.");
            case ("Tcpip", 4227 or 4231 or 4266):
                return Make($"ports:{(e.Id == 4266 ? "udp" : "tcp")}", Severity.Info, $"Windows ran out of network ports ({(e.Id == 4266 ? "UDP" : "TCP")})",
                    "A program could not open a new connection because every temporary port was in use.",
                    "A program may be opening connections without closing them, or virtual machines and containers may have reserved ranges of ports. It shows as connections that fail now and then.");
            case ("Microsoft-Windows-WindowsUpdateClient", 20):
                return Make($"update:{Array.Find(e.Data, d => d.Contains("KB", StringComparison.Ordinal)) ?? e[1]}", Severity.Info, "A Windows update failed to install",
                    $"{Array.Find(e.Data, d => d.Contains("KB", StringComparison.Ordinal)) ?? e[1]}, error {e[0]}: {Words(e[0])}", "Windows normally tries again. If the same one keeps failing, run the Windows Update troubleshooter.");
            case ("Microsoft-Windows-Kernel-PnP", 401 or 411):
            {
                // From the device setup log: 411 is "had a problem starting", 401 "failed configuration", both
                // logged as errors (gapfill_remaining_faults.md, section 8, confirmed against this PC's
                // provider in machine_checks_dev_pc.md). The devices list shows what is broken now; this shows
                // what failed and when, including devices that have since recovered or been unplugged.
                string device = e.Has("DeviceInstanceId") ? e.Named("DeviceInstanceId") : e[0];
                if (device.Length == 0) return null;
                string name = deviceName?.Invoke(device) is { Length: > 0 } known ? known : ShortDevice(device);
                string driver = e.Named("DriverName");
                string with = driver.Length > 0 ? $" Its driver is {driver}." : "";
                if (e.Id == 401)
                    return Make($"device-setup:{device}", Severity.Info, $"\"{name}\" could not be set up",
                        $"Windows could not finish installing it{(e.Named("Status").Length > 0 ? $" (status {e.Named("Status")})" : "")}.{with}",
                        "Install the maker's driver for it. If it worked before, the last driver or Windows update is the first thing to look at.");
                int problem = unchecked((int)ParseCode(e.Named("Problem")));
                return Make($"device-start:{device}", Severity.Info, $"\"{name}\" had a problem starting",
                    (problem > 0 ? $"Windows gave problem code {problem}: {SystemChecks.Meaning(problem)}." : "Windows could not start it.") + with,
                    "If it works now, it was a one-off at startup or when it was plugged in. If it keeps coming back, update or reinstall its driver; for something on USB, try another port.");
            }
            case ("Microsoft-Windows-Windows Defender", 1006 or 1015 or 1116 or 1160):
            {
                // Defender's own findings. On a home PC it only records programs it classes as potentially
                // unwanted and does nothing about them, so nobody sees them (gapfill_remaining_faults.md,
                // section 7). PcTuner judges nothing here and does not repeat Defender's name for the thing:
                // only that there is an entry, which file, and where to read it. The account and the folder
                // in the event are not kept, and the process it names is the one that touched the file, which
                // is why no program is put on record for it.
                string file = FileOf(e.Named(e.Id is 1006 or 1015 ? "Path Found" : "Path"));
                string what = e.Id == 1160 ? "a program it classes as potentially unwanted" : e.Id == 1015 ? "behaviour it did not trust" : "a file it did not trust";
                return Make("defender-flagged", Severity.Info, "Microsoft Defender flagged something on this PC",
                    $"Defender recorded {what}{(file.Length > 0 ? $": {file}" : "")}. What it calls it and what it did are under Windows Security, Protection history.",
                    "This is Defender's finding, not PcTuner's, shown because Defender can record these without telling you. Read the entry and decide there; false alarms on tools and game mods are common.");
            }
            case ("Microsoft-Windows-Windows Defender", 1118 or 1119):
            {
                // Defender tried to act on something it had flagged and could not: 1119 is what it calls a
                // critical error, 1118 a non-critical one that it logs as information
                // (gapfill_remaining_faults.md, section 7; levels from this PC's provider). Only the first is
                // a warning: whatever was flagged may still be there.
                string file = FileOf(e.Named("Path"));
                return Make("defender-unfinished", e.Id == 1119 ? Severity.Warning : Severity.Info, "Microsoft Defender could not finish dealing with something it flagged",
                    $"It tried to act on {(file.Length > 0 ? file : "what it had flagged")} and the action failed{(e.Named("Error Description").Length > 0 ? $": {e.Named("Error Description")}" : "")}.",
                    "Open Windows Security, Protection history, and look at the entry. A restart or a Microsoft Defender Offline scan is what Windows itself suggests when an action fails.");
            }
            case ("Microsoft-Windows-Windows Defender", 5001 or 5010 or 5012):
                // Defender recording that its own protection is off (gapfill_remaining_faults.md, section 7,
                // which suggests noting it). It is what a second security program does on purpose, so it is
                // a mention, worded as a fact.
                return Make("defender-off", Severity.Info, e.Id == 5001 ? "Microsoft Defender's real-time protection was switched off" : "Part of Microsoft Defender's scanning is switched off",
                    "Defender recorded the change itself.",
                    "Expected if another security program is installed, or if you switched it off yourself. If neither, open Windows Security and switch it back on.");
            case ("Microsoft-Windows-Kernel-PnP", 219):
                return Make($"driver-fail:{e[4]}", Severity.Info, "A device's driver failed to load", $"{e[1]} {e[4]}".Trim(), "Update or reinstall the driver for that device.");
            case ("Microsoft-Windows-NDIS", 10400):
                return Make("network-reset", Severity.Info, "A network adapter was reset",
                    Array.Find(e.Data, d => d.Length > 3 && !d.All(char.IsAsciiDigit)) ?? "",
                    "Windows reset it because it stopped responding. If it keeps happening, update the network driver.");
            case ("Microsoft-Windows-Perflib", 1008):
                return Make($"perflib:{e[0]}", Severity.Info, "A performance counter provider is broken", $"The \"{e[0]}\" counters could not be opened.",
                    "Harmless unless a monitoring program needs them; \"lodctr /R\" as administrator rebuilds them.");
        }
        return null;
    }

    /// <summary>Which part of the PC a hardware error came from: a key for the entry, the words for it, and what usually causes it.</summary>
    private static (string Part, string Where, string Lead) WheaPart(LoggedEvent e)
    {
        const string cpu = "Usually an unstable overclock or undervolt (Curve Optimizer and the like), or a processor that is failing.";
        const string memory = "Usually a memory profile (XMP or EXPO) the modules cannot quite hold, or a module that is failing.";
        const string pci = "Usually the device in that slot, its seating or riser cable, power saving on the link, or its driver or firmware.";
        const string any = "Usually an unstable overclock, memory profile or undervolt, or a failing part.";

        // The event's own fields say which kind it is. Without them (an event carrying next to nothing) the
        // number is used, from the pairs in gapfill_remaining_faults.md, section 8.
        bool bare = e.Data.Length < 6;
        // Before the processor: these two carry a core's ID as well, and would be taken for it.
        if (e.Id is 20 or 21 && (!bare || e.Has("ApicId"))) return ("northbridge", "the processor's memory controller (AMD northbridge)", any);
        if (e.Has("ApicId") || (!bare && !e.Has("Bus") && e.Id is 18 or 19 or 28 or 29 or 38 or 39 or (>= 4 and <= 15) or (>= 30 and <= 37)))
            return ("processor", "the processor" + (e.Named("ApicId").Length > 0 ? $" (core ID {e.Named("ApicId")})" : ""), cpu);
        if (e.Has("PhysicalAddress") || e.Has("MciStatus") || (!bare && !e.Has("Bus") && e.Id is 22 or 23 or 46 or 47 or 48 or 49))
            return ("memory", "the memory", memory);
        if (e.Has("Bus") && e.Has("Device") && e.Has("Function"))
        {
            string at = $"{e.Named("Bus")}:{e.Named("Device")}:{e.Named("Function")}";
            string name = e.Named("PrimaryDeviceName");
            string ids = e.Named("VendorID").Length > 0 ? $", vendor {e.Named("VendorID")}, device {e.Named("DeviceID")}" : "";
            return ($"pci-{at.Replace(':', '-')}", $"a device on the PCI Express bus ({(name.Length > 0 ? name + ", " : "")}bus:device:function {at}{ids})", pci);
        }
        if (!bare && e.Id is 16 or 17 or (>= 24 and <= 27) or (>= 40 and <= 45)) return ("pci", "a device on the PCI or PCI Express bus", pci);
        return ("", "", any);
    }

    /// <summary>True for entries whose rate says more than their presence, and so get their counts written out.</summary>
    public static bool IsCounted(string id) => id.StartsWith("whea:corrected", StringComparison.Ordinal);

    /// <summary>
    /// Adds how often it has been happening to a sighting, from the per-day counts on record before it. For a
    /// corrected hardware error the rate is the signal: Microsoft gives no number for how many are too many,
    /// some PCs log one at every restart with nothing wrong, and the reports of real trouble are of streams
    /// (hidden_faults_catalogue.md, section 6; windows_detection_apis.md, section 7).
    /// </summary>
    public static Sighting WithTrend(Sighting s, IReadOnlyDictionary<DateOnly, int> before)
    {
        var day = DateOnly.FromDateTime(s.At.Date);
        int Sum(int from, int to) => Enumerable.Range(from, to - from + 1).Sum(ago => before.GetValueOrDefault(day.AddDays(-ago)));
        int thatDay = before.GetValueOrDefault(day) + s.Count;
        int week = thatDay + Sum(1, 6);
        int weekBefore = Sum(7, 13);

        string date = s.At.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        string rate = week == 1 ? "This is the only one in the 7 days up to then."
            : $"{thatDay:N0} on {date}, {week:N0} in the 7 days up to then.";
        if (week >= 10 && weekBefore > 0 && week >= 2 * weekBefore) rate += $" That is up from {weekBefore:N0} in the week before.";

        bool few = week < FewInAWeek;
        string weight = few
            ? "A few of these are commonly harmless, and nobody publishes how many are too many."
            : "This many is a steady stream, and streams are what go with freezes and crashes. Nobody publishes how many are too many.";
        return s with { Severity = few ? Severity.Info : Severity.Warning, Detail = $"{s.Detail} {rate}", Advice = $"{weight} {s.Advice}" };
    }

    /// <summary>Corrected errors in a week below which they are mentioned and no more.</summary>
    public const int FewInAWeek = 5;

    /// <summary>"USB\VID_046D&amp;PID_C52B\5&amp;2a..." to its first two parts: the kind of device, without its serial number.</summary>
    private static string ShortDevice(string instanceId)
    {
        string[] parts = instanceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? $"{parts[0]}\\{parts[1]}" : instanceId;
    }

    /// <summary>
    /// "file:_C:\Users\me\Downloads\x.zip->setup.exe; ..." to "x.zip": the first file's name, never its folder.
    /// Defender lists other kinds of thing in the same field (a process, a registry key, a command line, a web
    /// address). Those are not files and a command line must not be kept, so only entries marked as files count.
    /// </summary>
    private static string FileOf(string paths)
    {
        foreach (string entry in paths.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int kind = entry.IndexOf(":_", StringComparison.Ordinal);
            if (kind < 0 || !entry[..kind].EndsWith("file", StringComparison.OrdinalIgnoreCase)) continue;
            string file = entry[(kind + 2)..];
            foreach (string end in (string[])["->", "|"])
                if (file.IndexOf(end, StringComparison.Ordinal) is >= 0 and int cut) file = file[..cut];
            file = file[(file.LastIndexOfAny(['\\', '/']) + 1)..].Trim();
            // A name, with nothing after it: anything with a space and a switch in it is not just a file.
            if (file.Length is > 0 and <= 80 && !file.Contains(" -", StringComparison.Ordinal) && !file.Contains(" /", StringComparison.Ordinal)) return file;
        }
        return "";
    }

    private static Sighting? Unknown(LoggedEvent e)
    {
        if (e.Level is not (1 or 2)) return null; // unknown warnings are too many and too vague to be worth noting
        string source = e.Provider.Replace("Microsoft-Windows-", "", StringComparison.Ordinal);
        return new Sighting($"other:{e.Provider}:{e.Id}", Severity.Info, $"{source} logged an error (event {e.Id})",
            Shorten(string.Join(" ", e.Data.Where(d => d.Trim().Length > 0))),
            "Not one PcTuner knows. Search for the source and event number together if it keeps repeating.", $"{e.Log} log", e.At);
    }

    /// <summary>"%%50" or "0x80070005" to Windows' own sentence for that error.</summary>
    private static string Words(string value)
    {
        string number = value.Replace("%%", "", StringComparison.Ordinal).Trim();
        int code = number.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? unchecked((int)ParseCode(number))
            : int.TryParse(number, out int n) ? n : -1;
        if (code == -1) return value;
        string text = System.Runtime.InteropServices.Marshal.GetPInvokeErrorMessage(code).Trim();
        return text.Length > 0 && !text.StartsWith("Unknown error", StringComparison.Ordinal) ? text : $"error {number}.";
    }

    private static string Hex(string value) => value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..]
        : long.TryParse(value, out long n) ? n.ToString("x") : value;

    private static string Code(string value) => ParseCode(value) switch
    {
        0xC0000005 => "it touched memory it should not have",
        0xC0000409 or 0xC000041D => "it detected damage to its own memory and stopped itself",
        0xC0000374 => "its memory was corrupted",
        0xC00000FD => "it ran out of stack",
        0xC0000139 => "a function it needs was missing",
        0xC0000135 => "a file it needs was missing",
        0xE0434352 => "a .NET error",
        0xE06D7363 => "an unhandled C++ error",
        0x80000003 => "it stopped itself",
        _ => "no plain meaning known",
    };

    private static uint ParseCode(string value) =>
        value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(value.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out uint hex) ? hex
        : uint.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out uint plain) ? plain : 0;

    private static string Shorten(string text)
    {
        string one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return one.Length <= 240 ? one : one[..240] + "…";
    }
}
