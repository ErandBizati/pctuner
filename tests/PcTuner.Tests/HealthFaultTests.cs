using PcTuner.Core;
using PcTuner.Core.Health;
using PcTuner.Core.Store;

namespace PcTuner.Tests;

/// <summary>The faults the research catalogues and the Health view did not yet put into words, and which program each is about.</summary>
public class HealthFaultTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 1, 12, 0, 0, TimeSpan.FromHours(-5));

    private static LoggedEvent Event(string provider, int id, int level, params string[] data) =>
        new("System", provider, id, level, Noon, data);

    /// <summary>An event whose values have names, as newer providers write them: "Name=value" each.</summary>
    private static LoggedEvent Named(string log, string provider, int id, int level, DateTimeOffset at, params string[] pairs) =>
        new(log, provider, id, level, at, [.. pairs.Select(p => p[(p.IndexOf('=') + 1)..])], [.. pairs.Select(p => p[..p.IndexOf('=')])]);

    private static LoggedEvent Named(string log, string provider, int id, int level, params string[] pairs) => Named(log, provider, id, level, Noon, pairs);

    private const string Whea = "Microsoft-Windows-WHEA-Logger";
    private const string Pnp = "Microsoft-Windows-Kernel-PnP";
    private const string Defender = "Microsoft-Windows-Windows Defender";

    // --- reading ---

    // As read from the development PC's device setup log on 13 Dec 2026.
    private const string DeviceXml = """
        <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='Microsoft-Windows-Kernel-PnP' Guid='{9c205a39-1250-487d-abd7-e831c6290539}'/>
        <EventID>411</EventID><Version>0</Version><Level>2</Level><TimeCreated SystemTime='2026-12-13T09:01:03.0314985Z'/><Channel>Microsoft-Windows-Kernel-PnP/Configuration</Channel></System>
        <EventData><Data Name='DeviceInstanceId'>ROOT\VMS_VSMP\0000</Data><Data Name='DriverName'>wvms_mp_windows.inf</Data><Data Name='ClassGuid'>{4d36e972-e325-11ce-bfc1-08002be10318}</Data>
        <Data Name='ServiceName'>VMSMP</Data><Data Name='LowerFilters'></Data><Data Name='UpperFilters'></Data><Data Name='Problem'>0xa</Data><Data Name='Status'>0xc0000001</Data></EventData></Event>
        """;

    [Fact]
    public void Values_can_be_found_by_name()
    {
        var e = EventLogReader.Parse(EventLogReader.DeviceSetup, DeviceXml)!;
        Assert.Equal(("0xa", "wvms_mp_windows.inf", ""), (e.Named("Problem"), e.Named("DriverName"), e.Named("NotThere")));
        Assert.True(e.Has("LowerFilters"));
        Assert.Equal("", e.Named("LowerFilters"));
        Assert.Equal(e.Data.Length, e.Names!.Length);
        // An older event, with places only, still answers by place and has nothing by name.
        Assert.Equal("", Event("x", 1, 2, "a").Named("anything"));
    }

    [Fact]
    public void A_log_that_cannot_be_read_is_left_out_quietly()
    {
        Assert.Contains(EventLogReader.Defender, EventLogReader.Logs);
        Assert.Contains(EventLogReader.DeviceSetup, EventLogReader.Logs);
        for (int i = 0; i < 2; i++) Assert.Empty(EventLogReader.Read("PcTuner-No-Such-Log/Operational", Noon));
    }

    // --- hardware errors, by part and by rate ---

    [Fact]
    public void A_corrected_hardware_error_says_which_part_reported_it()
    {
        var cpu = EventRules.Classify(Named("System", Whea, 19, 3, "ErrorSource=3", "ApicId=4", "MCABank=5", "MciStat=0x9c2", "ErrorType=10", "RawData=435045"));
        Assert.Equal("whea:corrected:processor", cpu?.Id);
        Assert.Contains("the processor (core ID 4)", cpu?.Detail);
        Assert.Contains("undervolt", cpu?.Advice);

        var memory = EventRules.Classify(Named("System", Whea, 47, 3, "ErrorSource=1", "FRUText=", "PhysicalAddress=0x1f00", "Bank=0", "RawData=43"));
        Assert.Equal("whea:corrected:memory", memory?.Id);
        Assert.Contains("memory profile", memory?.Advice);

        // Each slot is its own entry: a stream from a riser cable must not hide among the odd one from elsewhere.
        var slot = EventRules.Classify(Named("System", Whea, 17, 3, "ErrorSource=4", "PortType=4", "Bus=0", "Device=1", "Function=0", "VendorID=0x1022", "DeviceID=0x1483", "PrimaryDeviceName=PCI\\VEN_1022&DEV_1483"));
        Assert.Equal("whea:corrected:pci-0-1-0", slot?.Id);
        Assert.Contains("bus:device:function 0:1:0", slot?.Detail);
        Assert.Contains("riser", slot?.Advice);
        Assert.Equal("", slot?.Program);

        var fatal = EventRules.Classify(Named("System", Whea, 18, 2, "ErrorSource=3", "ApicId=0", "MCABank=0", "MciStat=0xb2", "ErrorType=9", "RawData=43"));
        Assert.Equal(("whea:error:processor", Severity.Critical), (fatal?.Id, fatal?.Severity));

        // The AMD memory-controller events carry a core's ID too; they are not the core's.
        Assert.Equal("whea:corrected:northbridge", EventRules.Classify(Named("System", Whea, 21, 3, "ErrorSource=3", "ApicId=2", "MCABank=4", "MciStat=0x9c", "ErrorType=1", "RawData=43"))?.Id);

        // Values without names: the number says which part. And "a hardware event has occurred" is information only.
        Assert.Equal("whea:corrected:memory", EventRules.Classify(Event(Whea, 47, 3, "1", "", "", "0", "0", "0x1f00", "43"))?.Id);
        Assert.Null(EventRules.Classify(Event(Whea, 3, 4, "1", "2")));
    }

    [Fact]
    public void One_corrected_error_is_mentioned_and_a_stream_is_a_warning()
    {
        var seen = EventRules.Classify(Named("System", Whea, 19, 3, "ApicId=4"))!;
        Assert.True(EventRules.IsCounted(seen.Id));
        Assert.False(EventRules.IsCounted("whea:error:processor")); // a fatal one is shown whatever the count

        var once = EventRules.WithTrend(seen, new Dictionary<DateOnly, int>());
        Assert.Equal(Severity.Info, once.Severity);
        Assert.Contains("the only one in the 7 days", once.Detail);
        Assert.Contains("commonly harmless", once.Advice);

        var day = DateOnly.FromDateTime(Noon.Date);
        var stream = EventRules.WithTrend(seen, new Dictionary<DateOnly, int> { [day] = 40, [day.AddDays(-1)] = 10, [day.AddDays(-9)] = 3, [day.AddDays(-20)] = 500 });
        Assert.Equal(Severity.Warning, stream.Severity);
        Assert.Contains("41 on 1 Dec, 51 in the 7 days up to then. That is up from 3 in the week before.", stream.Detail);
        Assert.Contains("steady stream", stream.Advice);
        Assert.Contains("core ID 4", stream.Detail); // what was there is kept
    }

    [Fact]
    public void The_notebook_counts_by_day_so_that_a_rate_can_be_given()
    {
        var journal = new HealthJournal();
        var seen = EventRules.Classify(Named("System", Whea, 19, 3, "ApicId=4"))!;
        // The way the monitor does it: each sighting is given the counts on record before it.
        for (int i = 0; i < 6; i++)
        {
            var s = seen with { At = Noon.AddDays(i < 2 ? -1 : 0).AddMinutes(i) };
            journal.Add(EventRules.WithTrend(s, journal.Days(s.Id)));
        }

        var day = DateOnly.FromDateTime(Noon.Date);
        Assert.Equal(4, journal.Days(seen.Id)[day]);
        Assert.Equal(2, journal.Days(seen.Id)[day.AddDays(-1)]);
        var issue = Assert.Single(journal.Problems(Noon));
        Assert.Equal(Severity.Warning, issue.Severity);
        Assert.Contains("4 on 1 Dec, 6 in the 7 days up to then.", issue.Detail);
        Assert.Empty(journal.Days("never seen"));

        // No more days are kept than are used.
        for (int i = 0; i < HealthJournal.DaysKept + 10; i++) journal.Add(seen with { Id = "many days", At = Noon.AddDays(-i) });
        Assert.Equal(HealthJournal.DaysKept, journal.Days("many days").Count);
        Assert.Contains(day, journal.Days("many days").Keys);
    }

    // --- firmware, storage, devices ---

    [Fact]
    public void The_firmware_limiting_the_processor_is_a_note_and_not_a_problem()
    {
        var s = EventRules.Classify(Named("System", "Microsoft-Windows-Kernel-Processor-Power", 37, 3, "Group=0", "Number=3", "CapDurationInSeconds=71", "PpcChanges=1", "TpcChanges=0", "PccChanges=0"));
        Assert.Equal("firmware-limit", s?.Id);
        Assert.True(s!.IsNote);
        Assert.Contains("for 71 seconds", s.Detail);
        Assert.Contains("Ordinary on its own", s.Advice);
        Assert.Contains("for 12 seconds", EventRules.Classify(Event("Microsoft-Windows-Kernel-Processor-Power", 37, 3, "0", "3", "12"))?.Detail);

        // Healthy PCs log it, so it is never listed; it is kept to be placed against what follows it.
        var journal = new HealthJournal();
        journal.Add(s);
        journal.Add(EventRules.Classify(Event("Display", 4101, 3, "nvlddmkm")) ! with { At = Noon.AddMinutes(2) });
        var reset = Assert.Single(journal.Problems(Noon));
        Assert.Equal("2 min earlier: the firmware limited the processor's speed", reset.Near);
    }

    [Fact]
    public void A_drive_that_stopped_answering_does_not_blame_the_driver_that_noticed()
    {
        var s = EventRules.Classify(Event("stornvme", 129, 3, @"\Device\RaidPort1"));
        Assert.Equal(@"disk:stornvme:\Device\RaidPort1", s?.Id);
        Assert.Equal("A drive stopped answering and was reset", s?.Title);
        Assert.Equal(Severity.Warning, s?.Severity);
        Assert.Contains(@"\Device\RaidPort1", s?.Detail);
        Assert.Contains("not necessarily the part at fault", s?.Advice);
        // The other storage events keep their wording.
        Assert.Equal("A drive is reporting errors", EventRules.Classify(Event("storahci", 153, 3, @"\Device\RaidPort0"))?.Title);
    }

    [Fact]
    public void A_device_that_failed_to_start_is_named_with_the_reason()
    {
        var e = EventLogReader.Parse(EventLogReader.DeviceSetup, DeviceXml)!;
        var s = EventRules.Classify(e, id => id == @"ROOT\VMS_VSMP\0000" ? "Hyper-V Virtual Switch Extension Adapter" : null);
        Assert.Equal(@"device-start:ROOT\VMS_VSMP\0000", s?.Id);
        Assert.Equal("\"Hyper-V Virtual Switch Extension Adapter\" had a problem starting", s?.Title);
        Assert.Equal("Windows gave problem code 10: it could not start. Its driver is wvms_mp_windows.inf.", s?.Detail);
        Assert.Equal(("device setup log", Severity.Info), (s?.Source, s?.Severity));

        // A device that is no longer there has no name to ask for: its kind is shown, without its serial number.
        var gone = EventRules.Classify(Named(EventLogReader.DeviceSetup, Pnp, 411, 2, @"DeviceInstanceId=USB\VID_046D&PID_C52B\5&2A1B3C4D&0&7", "DriverName=usb.inf", "Problem=0x2b", "Status=0x0"));
        Assert.Equal("\"USB\\VID_046D&PID_C52B\" had a problem starting", gone?.Title);
        Assert.Contains("problem code 43: it reported a fault and was stopped", gone?.Detail);
    }

    [Fact]
    public void A_driver_that_could_not_be_installed_is_reported()
    {
        var s = EventRules.Classify(Named(EventLogReader.DeviceSetup, Pnp, 401, 2, @"DeviceInstanceId=USB\VID_1234&PID_5678\0001", "DriverName=oem42.inf", "Status=0xC0000490"));
        Assert.Equal(@"device-setup:USB\VID_1234&PID_5678\0001", s?.Id);
        Assert.Equal("\"USB\\VID_1234&PID_5678\" could not be set up", s?.Title);
        Assert.Contains("status 0xC0000490", s?.Detail);
        Assert.Contains("oem42.inf", s?.Detail);
        Assert.NotEmpty(s!.Advice);
    }

    private static LoggedEvent Started(string device, double minute) =>
        Named(EventLogReader.DeviceSetup, Pnp, 410, 4, Noon.AddMinutes(minute), $"DeviceInstanceId={device}", "DriverName=input.inf", "Problem=0x0", "Status=0x0");

    [Fact]
    public void A_device_that_keeps_dropping_out_is_noticed()
    {
        const string mouse = @"USB\VID_046D&PID_C52B\5&2A1B3C4D&0&7";
        var churn = new DeviceChurn();
        Assert.Null(churn.Add(Started(mouse, 0)));
        Assert.Null(churn.Add(Started(@"USB\VID_0001&PID_0002\1", 0.5))); // another device, once
        Assert.Null(churn.Add(Started(mouse, 2)));
        Assert.Null(churn.Add(Started(mouse, 4)));
        var s = churn.Add(Started(mouse, 6), _ => "USB Receiver");

        Assert.Equal($"device-reconnect:{mouse}", s?.Id);
        Assert.Equal("\"USB Receiver\" keeps reconnecting", s?.Title);
        Assert.Contains("4 times within 6 minutes", s?.Detail);
        Assert.Contains("Microsoft recommends leaving it on", s?.Advice);
        Assert.Equal(Severity.Info, s?.Severity);

        // Said once; it takes four more starts to say it again.
        Assert.Null(churn.Add(Started(mouse, 7)));
    }

    [Fact]
    public void Devices_coming_and_going_in_the_ordinary_way_are_not_a_fault()
    {
        var churn = new DeviceChurn();
        // Plugged in four times over an afternoon.
        for (int i = 0; i < 4; i++) Assert.Null(churn.Add(Started(@"USB\VID_046D&PID_C52B\1", i * 45)));
        // Software devices are made and removed by programs all day.
        for (int i = 0; i < 12; i++) Assert.Null(churn.Add(Started(@"SWD\VCAMDEVAPI\F3C04B2C", 300 + i)));
        for (int i = 0; i < 12; i++) Assert.Null(churn.Add(Started(@"ROOT\VMS_VSMP\0000", 300 + i)));
        // Every device starting once, as at boot.
        for (int i = 0; i < 400; i++) Assert.Null(churn.Add(Started($@"PCI\VEN_8086&DEV_{i:X4}\3&11583659&0&A0", 600)));
        // And the other events of that log are not its business.
        Assert.Null(churn.Add(Named(EventLogReader.DeviceSetup, Pnp, 420, 4, @"DeviceInstanceId=USB\VID_046D&PID_C52B\1")));
    }

    // --- what Defender recorded ---

    private static LoggedEvent Detection(int id, int level = 3) => Named(EventLogReader.Defender, Defender, id, level,
        "Product Name=Microsoft Defender Antivirus", "Threat Name=Trojan:Win32/Sample!ml", "Severity Name=Severe", "Category Name=Trojan",
        "Process Name=C:\\Program Files\\Browser\\browser.exe", "Detection User=SAM-PC\\sam",
        "Path=file:_C:\\Users\\sam\\Downloads\\tool.zip->setup.exe; file:_C:\\Users\\sam\\Downloads\\other.exe",
        "Error Description=The system cannot find the file specified.");

    [Fact]
    public void What_defender_flagged_is_passed_on_without_a_verdict_of_our_own()
    {
        var s = EventRules.Classify(Detection(1116))!;
        Assert.Equal(("defender-flagged", Severity.Info, "Defender log"), (s.Id, s.Severity, s.Source));
        Assert.Contains("a file it did not trust: tool.zip.", s.Detail);
        Assert.Contains("Protection history", s.Detail);
        Assert.Contains("false alarms", s.Advice);

        // Not the folder, the account, Defender's name for it, or the program that merely touched the file.
        foreach (string kept in new[] { s.Title, s.Detail, s.Advice })
            foreach (string not in new[] { "sam", "Users", "Trojan", "Severe", "browser.exe", "malware", "virus", "malicious" })
                Assert.DoesNotContain(not, kept, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(("", (OffenceKind?)null), (s.Program, s.Offence));

        Assert.Contains("potentially unwanted", EventRules.Classify(Detection(1160))?.Detail);
        Assert.Equal("defender-flagged", EventRules.Classify(Named(EventLogReader.Defender, Defender, 1006, 3, "Path Found=file:_D:\\Games\\mod.dll", "Threat Name=x"))?.Id);
        Assert.Contains("behaviour it did not trust: mod.dll", EventRules.Classify(Named(EventLogReader.Defender, Defender, 1015, 3, "Path Found=file:_D:\\Games\\mod.dll"))?.Detail);

        // Defender also lists things that are not files. A command line is never kept, nor a registry key or an address.
        foreach (string other in new[]
        {
            "CmdLine:_C:\\Windows\\System32\\cmd.exe /c powershell -enc SQBFAFgA --token=secret", "process:_pid:4242,ProcessStart:134090",
            "regkey:_HKCU\\Software\\Run\\\\updater", "webfile:_C:\\Users\\sam\\x.exe|http://example.com/x.exe?user=sam|pid:1", "file:_C:\\Tools\\run.exe -silent /install",
        })
        {
            string detail = EventRules.Classify(Named(EventLogReader.Defender, Defender, 1116, 3, $"Path={other}"))!.Detail;
            foreach (string not in new[] { "secret", "powershell", "4242", "HKCU", "example.com", "sam", "-silent" }) Assert.DoesNotContain(not, detail);
        }
        Assert.Contains("a file it did not trust: x.exe.", EventRules.Classify(Named(EventLogReader.Defender, Defender, 1116, 3, "Path=process:_pid:1; webfile:_C:\\Users\\sam\\x.exe|http://example.com/x.exe|pid:1"))?.Detail);
    }

    [Fact]
    public void An_action_defender_could_not_finish_is_a_warning()
    {
        var s = EventRules.Classify(Detection(1119, 2))!;
        Assert.Equal(("defender-unfinished", Severity.Warning), (s.Id, s.Severity));
        Assert.Contains("tool.zip", s.Detail);
        Assert.Contains("cannot find the file", s.Detail);
        Assert.DoesNotContain("Trojan", s.Detail);
        // What Defender itself calls non-critical, and logs as information, is a mention.
        Assert.Equal(("defender-unfinished", (Severity?)Severity.Info), (EventRules.Classify(Detection(1118, 4))?.Id, EventRules.Classify(Detection(1118, 4))?.Severity));
    }

    [Theory]
    [InlineData(5001, "real-time protection was switched off")]
    [InlineData(5010, "scanning is switched off")]
    [InlineData(5012, "scanning is switched off")]
    public void Protection_being_switched_off_is_said_plainly(int id, string says)
    {
        var s = EventRules.Classify(Named(EventLogReader.Defender, Defender, id, 4, "Product Name=Microsoft Defender Antivirus", "Product Version=4.18"));
        Assert.Equal("defender-off", s?.Id);
        Assert.Contains(says, s?.Title);
        Assert.Equal(Severity.Info, s?.Severity);
        Assert.Contains("another security program", s?.Advice);
    }

    // --- what healthy PCs log stays out ---

    [Theory]
    // Counted on the development PC over 14 days in December 2026, with nothing wrong:
    [InlineData(EventLogReader.Defender, Defender, 1002, 3)]   // 10: a scheduled scan skipped because one ran this week
    [InlineData(EventLogReader.Defender, Defender, 1000, 4)]   // a scan started
    [InlineData(EventLogReader.Defender, Defender, 1001, 4)]   // a scan finished
    [InlineData(EventLogReader.Defender, Defender, 5007, 4)]   // 93: a setting changed, mostly by updates
    [InlineData(EventLogReader.Defender, Defender, 2010, 4)]
    [InlineData(EventLogReader.DeviceSetup, Pnp, 400, 4)]      // a device was set up
    [InlineData(EventLogReader.DeviceSetup, Pnp, 410, 4)]      // a device started
    [InlineData(EventLogReader.DeviceSetup, Pnp, 420, 4)]      // a device was removed: not an error
    [InlineData(EventLogReader.DeviceSetup, Pnp, 430, 4)]
    [InlineData(EventLogReader.DeviceSetup, Pnp, 442, 3)]      // 10: settings not carried over from an older Windows
    [InlineData("Microsoft-Windows-WMI-Activity/Operational", "Microsoft-Windows-WMI-Activity", 5858, 2)]   // 930: a program gave up on a query
    [InlineData("Microsoft-Windows-WLAN-AutoConfig/Operational", "Microsoft-Windows-WLAN-AutoConfig", 8002, 2)] // out of range of the access point
    [InlineData("Microsoft-Windows-WindowsUpdateClient/Operational", "Microsoft-Windows-WindowsUpdateClient", 25, 2)]
    [InlineData("Microsoft-Windows-Kernel-PnP/Driver Watchdog", Pnp, 900, 3)]
    [InlineData("System", Pnp, 225, 3)]                        // a program was still using something when it was unplugged
    [InlineData("System", "Microsoft-Windows-Time-Service", 36, 3)]
    [InlineData("System", "Microsoft-Windows-WLAN-AutoConfig", 4003, 3)]
    [InlineData("System", "Microsoft-Windows-DNS-Client", 1014, 3)]
    [InlineData("System", "Microsoft-Windows-Kernel-Processor-Power", 26, 3)]
    [InlineData("Application", "Microsoft-Windows-Search", 10024, 3)]
    public void Routine_entries_of_the_other_logs_are_never_noted(string log, string provider, int id, int level) =>
        // Their texts carry account names, network names and query texts, so they must not even become
        // "an error nobody wrote a rule for".
        Assert.Null(EventRules.Classify(Named(log, provider, id, level, "User=SAM-PC\\sam", "SSID=HomeNetwork", "Operation=select * from Win32_Process")));

    // --- which program it is about ---

    [Theory]
    [InlineData("Application Error", 1000, 2, @"game.exe|1.0|x|driver.dll|1|y|c0000005|00", "game.exe", OffenceKind.Crash)]
    [InlineData("Application Hang", 1002, 2, @"editor.exe|2.1|1a2b|01d0|4294967295", "editor.exe", OffenceKind.Hang)]
    [InlineData(".NET Runtime", 1026, 2, "Application: tool.exe\nCoreCLR Version: 10.0", "tool.exe", OffenceKind.Crash)]
    [InlineData("Microsoft-Windows-Winlogon", 1002, 4, @"C:\WINDOWS\system32\userinit.exe", "explorer.exe", OffenceKind.Crash)]
    [InlineData("Application Popup", 26, 4, "explorer.exe - System Error|The system detected an overrun.", "explorer.exe", OffenceKind.Other)]
    public void A_fault_in_one_program_names_it(string provider, int id, int level, string data, string program, OffenceKind kind)
    {
        var s = EventRules.Classify(Event(provider, id, level, data.Split('|')));
        Assert.Equal((program, (OffenceKind?)kind), (s?.Program, s?.Offence));
    }

    [Theory]
    [InlineData("Application Popup", 26, 4, "Windows - No Disk|There is no disk in the drive.")] // a window's title, not a program
    [InlineData("Service Control Manager", 7034, 2, "Steam Client Service|1")]                  // a service, not a file
    [InlineData("Display", 4101, 3, "nvlddmkm")]
    [InlineData("Microsoft-Windows-Resource-Exhaustion-Detector", 2004, 3, "chrome.exe|1|2")]   // the programs it names are often the victims
    [InlineData("Microsoft-Windows-Kernel-Power", 41, 1, "0|0")]
    public void A_fault_that_is_not_one_programs_names_none(string provider, int id, int level, string data)
    {
        var s = EventRules.Classify(Event(provider, id, level, data.Split('|')));
        Assert.NotNull(s);
        Assert.Equal(("", (OffenceKind?)null), (s.Program, s.Offence));
    }

    [Fact]
    public void A_hang_is_put_into_words_beside_crashes()
    {
        var s = EventRules.Classify(Event("Application Hang", 1002, 2, "editor.exe", "2.1"));
        Assert.Equal(("hang:editor.exe", "editor.exe stopped responding", Severity.Info), (s?.Id, s?.Title, s?.Severity));
    }

    [Fact]
    public void Leaks_and_restart_loops_name_their_program()
    {
        var leak = new SlowLeak();
        var found = new List<Sighting>();
        for (int minute = 0; minute <= 240; minute++)
            found.AddRange(leak.Observe([new ProcessInfo { Pid = 5, Name = "sensor.exe", CreateTime = 1, Handles = 640 + 53 * minute, PrivateBytes = 150L << 20 }], 60, 0, 0, Noon.AddMinutes(minute)));
        Assert.Contains(found, s => s is { Id: "leak-handles:sensor.exe", Program: "sensor.exe", Offence: OffenceKind.HandleLeak });

        leak = new SlowLeak();
        found.Clear();
        for (int minute = 0; minute <= 240; minute++)
            found.AddRange(leak.Observe([new ProcessInfo { Pid = 5, Name = "sensor.exe", CreateTime = 1, Handles = 640, PrivateBytes = (long)((150 + 0.35 * minute) * (1 << 20)) }], 60, 0, 0, Noon.AddMinutes(minute)));
        Assert.Contains(found, s => s is { Id: "leak-memory:sensor.exe", Program: "sensor.exe", Offence: OffenceKind.MemoryLeak });

        var loop = HealthMonitor.Describe(new LoopFinding("display_helper.exe", "host.exe", @"C:\Users\sam\App\display_helper.exe", 12, 0.11), "", Noon);
        Assert.Equal(("loop:display_helper.exe", "display_helper.exe", (OffenceKind?)OffenceKind.RestartLoop), (loop.Id, loop.Program, loop.Offence));
        Assert.Contains("about 12 times a minute", loop.Detail);
        Assert.Equal(36, loop.Count);
    }

    [Fact]
    public void Nothing_offers_to_end_a_program_or_passes_judgement()
    {
        LoggedEvent[] events =
        [
            Named("System", Whea, 19, 3, "ApicId=4"), Named("System", Whea, 17, 3, "Bus=0", "Device=1", "Function=0"), Event(Whea, 1, 2, "1"),
            Named("System", "Microsoft-Windows-Kernel-Processor-Power", 37, 3, "CapDurationInSeconds=5"), Event("stornvme", 129, 3, @"\Device\RaidPort1"),
            EventLogReader.Parse(EventLogReader.DeviceSetup, DeviceXml)!, Named(EventLogReader.DeviceSetup, Pnp, 401, 2, @"DeviceInstanceId=USB\A\1"),
            Detection(1116), Detection(1160), Detection(1015), Detection(1119, 2), Named(EventLogReader.Defender, Defender, 5001, 4, "Product Name=x"),
        ];
        var sightings = events.Select(e => EventRules.Classify(e)!).ToList();
        sightings.Add(EventRules.WithTrend(sightings[0], new Dictionary<DateOnly, int> { [DateOnly.FromDateTime(Noon.Date)] = 80 }));
        var churn = new DeviceChurn();
        sightings.AddRange(Enumerable.Range(0, 4).Select(i => churn.Add(Started(@"USB\A\1", i))).OfType<Sighting>());
        Assert.Equal(events.Length + 2, sightings.Count);

        foreach (var s in sightings)
        {
            Assert.NotEmpty(s.Advice);
            foreach (string word in new[] { "malicious", "malware", "virus", "bad actor", "infected", "kill", "end task", "end the process", "terminate" })
                Assert.DoesNotContain(word, $"{s.Title} {s.Detail} {s.Advice}", StringComparison.OrdinalIgnoreCase);
        }
    }
}
