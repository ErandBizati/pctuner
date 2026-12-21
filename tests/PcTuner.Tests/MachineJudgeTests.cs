using System.Text.Json;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Machine;

namespace PcTuner.Tests;

public class MachineJudgeTests
{
    private const long Gb = 1L << 30;

    private static NvmeHealth Nvme(int warning = 0, int spare = 100, int threshold = 10, int used = 5) =>
        new(warning, 41.0, spare, threshold, used, PowerOnHours: 1234, MediaErrors: 0);

    private static MachineFact DriveFact(NvmeHealth? nvme, int bus = 17) =>
        MachineJudge.DriveFact(2, MachineJudge.Drive(2, "C:", "Test SSD 1TB", bus, false, 1000 * Gb, nvme), nvme);

    [Fact]
    public void Windows_11_is_named_from_the_build_number_not_the_registry_name()
    {
        Assert.Equal("Windows 11 Pro 26H2, build 26300.9974", MachineJudge.WindowsName("Windows 10 Pro", "26H2", 26300, 9974));
        Assert.Equal("Windows 10 Home 22H2, build 19045.5", MachineJudge.WindowsName("Windows 10 Home", "22H2", 19045, 5));
    }

    [Fact]
    public void Uptime_says_when_fast_startup_makes_it_not_a_clean_start()
    {
        Assert.Contains("Fast Startup", MachineJudge.Uptime(200, fastStartupInEffect: true).Detail);
        Assert.DoesNotContain("Fast Startup", MachineJudge.Uptime(200, fastStartupInEffect: false).Detail);
        Assert.Equal("8 days", MachineJudge.Uptime(200, false).Value);
        Assert.Equal(FactState.Note, MachineJudge.Uptime(2000, true).State);
    }

    [Fact]
    public void Game_mode_absent_is_on_and_only_an_explicit_zero_is_off()
    {
        Assert.Equal(FactState.Good, MachineJudge.GameMode(null).State);
        Assert.Equal(FactState.Good, MachineJudge.GameMode(1).State);

        var off = MachineJudge.GameMode(0);
        Assert.Equal(FactState.Attention, off.State);
        Assert.Equal("Off", off.Value);
        Assert.Contains("split", off.Detail); // the evidence is not that on is faster
        Assert.NotEmpty(off.Advice);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Memory_integrity_is_a_trade_off_never_advice(bool running)
    {
        var fact = MachineJudge.MemoryIntegrity(running, configured: running ? 1 : 0, hypervisor: true);

        Assert.Equal(FactState.Note, fact.State);
        Assert.Empty(fact.Advice);
        string text = (fact.Value + " " + fact.Detail).ToLowerInvariant();
        foreach (string phrase in (string[])["turn it off", "turn off", "switch it off", "disable", "should"])
            Assert.DoesNotContain(phrase, text);
        if (running)
        {
            Assert.Contains("4 to 5%", fact.Detail);
            Assert.Contains("does not recommend changing it", fact.Detail);
        }
    }

    [Fact]
    public void Memory_integrity_uses_the_running_state_and_mentions_a_pending_change()
    {
        var fact = MachineJudge.MemoryIntegrity(running: false, configured: 1, hypervisor: null);
        Assert.Equal("Off", fact.Value);
        Assert.Contains("on after the next restart", fact.Detail);

        Assert.Equal("On", MachineJudge.MemoryIntegrity(null, 1, null).Value);
        Assert.Equal(FactState.Unknown, MachineJudge.MemoryIntegrity(null, null, null).State);
    }

    [Theory]
    [InlineData(2, "On")]
    [InlineData(1, "Off")]
    [InlineData(null, "Not set")]
    public void Gpu_scheduling_is_a_note_either_way(int? mode, string value)
    {
        var fact = MachineJudge.GpuScheduling(mode);
        Assert.Equal(value, fact.Value);
        Assert.Equal(FactState.Note, fact.State);
        Assert.Empty(fact.Advice);
    }

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=1;", 1, null)]
    [InlineData("VRROptimizeEnable=0;SwapEffectUpgradeEnable=1;", 1, 0)]
    [InlineData("SwapEffectUpgradeEnable=1;junk", 1, null)]
    [InlineData("1", null, null)]
    [InlineData(null, null, null)]
    public void Windowed_game_settings_tolerate_every_stored_shape(string? stored, int? windowed, int? vrr)
    {
        Assert.Equal(windowed, MachineJudge.Setting(stored, "SwapEffectUpgradeEnable"));
        Assert.Equal(vrr, MachineJudge.Setting(stored, "VRROptimizeEnable"));
        Assert.Equal(FactState.Note, MachineJudge.WindowedGames(stored).State);
    }

    [Fact]
    public void Nvidia_version_is_the_last_five_digits()
    {
        Assert.Equal("610.88", MachineJudge.NvidiaVersion("32.0.16.1088"));
        Assert.Equal("536.67", MachineJudge.NvidiaVersion("31.0.15.3667"));
        Assert.Equal("odd", MachineJudge.NvidiaVersion("odd"));
    }

    [Fact]
    public void Graphics_driver_reports_version_and_age_without_judging_it()
    {
        var adapter = new DisplayAdapter("NVIDIA GeForce RTX 2070 SUPER", "NVIDIA", "32.0.16.1088", new DateTime(2026, 7, 22), true, 1, 3, 16, 16);
        var fact = MachineJudge.GpuDriver("gpu-driver", adapter, new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal("610.88 (32.0.16.1088), dated 2026-07-22", fact.Value);
        Assert.Equal(FactState.Note, fact.State);
        Assert.Contains("5 months ago", fact.Detail);
        Assert.Empty(fact.Advice);
    }

    [Fact]
    public void Pcie_link_is_only_ever_a_note_and_carries_the_caveat()
    {
        var slow = new DisplayAdapter("GPU", "NVIDIA", "1.0.0.0", null, true, LinkSpeed: 1, LinkSpeedMax: 3, LinkWidth: 8, LinkWidthMax: 16);
        var fact = MachineJudge.GpuLink("gpu-link", slow)!;

        Assert.Equal(FactState.Note, fact.State);
        Assert.Equal("8 of 16 lanes", fact.Value);
        Assert.Contains("not to be trusted", fact.Detail);
        Assert.Null(MachineJudge.GpuLink("gpu-link", slow with { LinkWidth = null }));
    }

    [Fact]
    public void Memory_below_its_rated_speed_is_a_possible_profile_problem()
    {
        MemoryModule[] modules = [new("A1", 16 * Gb, 3200, 2133, "DDR4"), new("B1", 16 * Gb, 3200, 2133, "DDR4")];
        var fact = MachineJudge.RamSpeed(modules);

        Assert.Equal(FactState.Attention, fact.State);
        Assert.Equal("Running at 2133, rated for 3200", fact.Value);
        Assert.StartsWith("Possible, not certain", fact.Advice);
        Assert.Contains("cannot be confirmed", fact.Detail);
    }

    [Fact]
    public void Memory_at_its_rated_speed_is_a_note_and_unknown_speed_is_unknown()
    {
        var same = MachineJudge.RamSpeed([new MemoryModule("A1", 8 * Gb, 3200, 3200, "DDR4")]);
        Assert.Equal(FactState.Note, same.State);
        Assert.Empty(same.Advice);

        Assert.Equal(FactState.Unknown, MachineJudge.RamSpeed([new MemoryModule("A1", 8 * Gb, 0, 0, "")]).State);
        Assert.Equal(FactState.Unknown, MachineJudge.RamSpeed([]).State);
    }

    [Fact]
    public void A_single_module_is_described_as_single_channel()
    {
        var one = MachineJudge.Ram([new MemoryModule("DIMM 1", 16 * Gb, 5600, 5600, "DDR5")], slots: 2);
        Assert.Equal("16 GB DDR5 in 1 of 2 slots", one.Value);
        Assert.Contains("single-channel", one.Detail);

        var two = MachineJudge.Ram([new MemoryModule("A", 8 * Gb, 0, 0, "DDR4"), new MemoryModule("B", 8 * Gb, 0, 0, "DDR4")], slots: 4);
        Assert.DoesNotContain("single-channel", two.Detail);
    }

    [Fact]
    public void Page_file_states()
    {
        Assert.Equal(FactState.Good, MachineJudge.PageFile([@"c:\pagefile.sys 0 0"]).State);
        Assert.Equal(FactState.Good, MachineJudge.PageFile([@"?:\pagefile.sys"]).State);
        Assert.Equal(FactState.Note, MachineJudge.PageFile([@"c:\pagefile.sys 4096 4096"]).State);
        Assert.Equal(FactState.Unknown, MachineJudge.PageFile(null).State);

        var off = MachineJudge.PageFile([]);
        Assert.Equal(FactState.Attention, off.State);
        Assert.Contains("System managed size", off.Advice);
    }

    [Fact]
    public void A_healthy_nvme_drive_is_good_and_fills_the_wire_type()
    {
        var drive = MachineJudge.Drive(2, "C:", "Test SSD 1TB", 17, false, 1000 * Gb, Nvme(used: 11));
        Assert.Equal("Disk 2 (C:)", drive.Name);
        Assert.Equal(("NVMe", "SSD", "Healthy"), (drive.Bus, drive.Media, drive.Health));
        Assert.Equal(11, drive.WearPercent);
        Assert.Equal(41.0, drive.TemperatureC);

        var fact = DriveFact(Nvme(used: 11));
        Assert.Equal(FactState.Good, fact.State);
        Assert.Equal("drive-2", fact.Id);
        Assert.Contains("11% of rated life used", fact.Value);
    }

    [Theory]
    [InlineData(1, 100, 10, 5, "spare space")]      // the drive's own warning bit
    [InlineData(4, 100, 10, 5, "reliability")]
    [InlineData(0, 10, 10, 5, "threshold")]         // spare at its threshold without the bit
    [InlineData(0, 100, 10, 90, "rated endurance")] // worn: at the threshold exactly
    public void A_drive_that_warns_or_is_worn_needs_attention(int warning, int spare, int threshold, int used, string says)
    {
        var fact = DriveFact(Nvme(warning, spare, threshold, used));
        Assert.Equal(FactState.Attention, fact.State);
        Assert.Contains(says, fact.Detail);
        Assert.Contains("back", fact.Advice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Wear_just_under_the_threshold_is_still_good()
    {
        Assert.Equal(FactState.Good, DriveFact(Nvme(used: MachineJudge.WearAttentionPercent - 1)).State);
    }

    [Fact]
    public void A_sata_drive_says_its_health_cannot_be_read_rather_than_calling_it_healthy()
    {
        var fact = DriveFact(null, bus: 11);
        Assert.Equal(FactState.Note, fact.State);
        Assert.Contains("health not readable", fact.Value);
        Assert.Contains("administrator", fact.Detail);
        Assert.Equal("", MachineJudge.Drive(0, "", "Disk", 11, true, Gb, null).Health);
    }

    [Fact]
    public void Volume_thresholds()
    {
        static VolumeInfo V(long freeGb, long sizeGb = 1000) => new() { Letter = "D:", SizeBytes = sizeGb * Gb, FreeBytes = freeGb * Gb };

        var low = MachineJudge.Volume(V(9), hardDisk: false, isSystem: true);
        Assert.Equal(FactState.Attention, low.State);
        Assert.Equal("volume-d", low.Id);
        Assert.Contains("page file", low.Detail);
        Assert.Contains("did not lower frame rates", low.Detail);

        Assert.Equal(FactState.Good, MachineJudge.Volume(V(10, sizeGb: 2000), hardDisk: true, isSystem: false).State); // exactly at the threshold
        var full = MachineJudge.Volume(V(50), hardDisk: false, isSystem: false);
        Assert.Equal(FactState.Note, full.State); // 95% full SSD: load times only
        Assert.Contains("Load times only", full.Detail);
        Assert.Equal(FactState.Good, MachineJudge.Volume(V(50), hardDisk: true, isSystem: false).State);
        Assert.Equal(FactState.Good, MachineJudge.Volume(V(500), false, false).State);
        // A volume smaller than the threshold itself (a recovery partition with a letter) is not "low".
        Assert.Equal(FactState.Good, MachineJudge.Volume(V(1, sizeGb: 2), null, false).State);
    }

    [Fact]
    public void Battery_wear_thresholds()
    {
        Assert.Equal(FactState.Good, MachineJudge.Battery(new BatteryWear(50000, 25000, 300)).State); // exactly half
        var worn = MachineJudge.Battery(new BatteryWear(50000, 24000, 800));
        Assert.Equal(FactState.Attention, worn.State);
        Assert.Contains("48%", worn.Value);
        Assert.Contains("800 charge cycles", worn.Detail);
        Assert.Equal(FactState.Unknown, MachineJudge.Battery(new BatteryWear(0, 0, 0)).State);
    }

    [Fact]
    public void Power_plan_states()
    {
        Assert.Equal(FactState.Attention, MachineJudge.PowerPlanFact(PowerPlan.PowerSaver, "Power saver").State);
        Assert.Equal(FactState.Good, MachineJudge.PowerPlanFact(PowerPlan.Balanced, "Balanced").State);
        var high = MachineJudge.PowerPlanFact(PowerPlan.HighPerformance, "High performance");
        Assert.Equal((FactState.Note, "High performance"), (high.State, high.Value));
        Assert.Equal("A custom plan", MachineJudge.PowerPlanFact(PowerPlan.Unknown, "").Value);
    }

    [Fact]
    public void Processor_layout_is_worded_for_hybrid_and_two_cluster_parts()
    {
        var ryzen = MachineJudge.Cpu("AMD Ryzen 7 3700X", new CpuLayout(8, 16, true, [8], CacheGroups: 2, ParkedThreads: 0));
        Assert.Contains("8 cores, 16 threads", ryzen.Detail);
        Assert.Contains("2 groups", ryzen.Detail);
        Assert.DoesNotContain("parked", ryzen.Detail);

        var hybrid = MachineJudge.Cpu("Intel Core i7", new CpuLayout(16, 24, true, [8, 8], 1, ParkedThreads: 4));
        Assert.Contains("8 performance and 8 efficiency cores", hybrid.Detail);
        Assert.Contains("4 of 24 threads are parked", hybrid.Detail);
    }

    [Fact]
    public void Startup_enabled_follows_the_first_byte()
    {
        Assert.True(MachineJudge.StartupEnabled(null));               // never touched in Task Manager
        Assert.True(MachineJudge.StartupEnabled([2, 0, 0, 0]));
        Assert.True(MachineJudge.StartupEnabled([6, 0, 0, 0]));       // seen on the development PC
        Assert.False(MachineJudge.StartupEnabled([3, 0, 0, 0]));
        Assert.True(MachineJudge.StartupEnabled([]));

        var fact = MachineJudge.Startup([new StartupItem { Name = "A" }, new StartupItem { Name = "B", Enabled = false }]);
        Assert.Equal("1 on, 1 switched off", fact.Value);
        Assert.Equal(FactState.Note, fact.State);
    }

    [Theory]
    [InlineData(@"C:\Users\Erika\AppData\Local\App\app.exe", @"(user folder)\AppData\Local\App\app.exe")]
    [InlineData(@"c:\users\erika\tool.exe --token abc", @"(user folder)\tool.exe --token abc")]
    [InlineData(@"D:\Users\SomeoneElse\x.exe", @"(user folder)\x.exe")] // another account's folder is scrubbed too
    [InlineData("Erika's Launcher", "(user)'s Launcher")]
    [InlineData("OneDrive", "OneDrive")]
    [InlineData("Amerika Online", "Amerika Online")]                   // the name inside another word stays
    public void Scrub_removes_the_account_from_text(string text, string expected)
    {
        Assert.Equal(expected, MachineJudge.Scrub(text, "Erika", @"C:\Users\Erika"));
    }

    [Fact]
    public void An_account_called_User_does_not_damage_the_placeholder_or_ordinary_sentences()
    {
        Assert.Equal(@"(user folder)\Docs", MachineJudge.Scrub(@"C:\Users\User\Docs", "User", @"C:\Users\User"));
        Assert.Equal("(user)'s Sync", MachineJudge.Scrub("User's Sync", "User", @"C:\Users\User"));
        // PcTuner's own sentences only get the path pass, so "for this user" stays as written.
        string sentence = MachineJudge.Startup([]).Detail;
        Assert.Equal(sentence, MachineJudge.ScrubPaths(sentence, @"C:\Users\User"));
        Assert.Equal(@"Read (user folder)\x", MachineJudge.ScrubPaths(@"Read C:\Users\User\x", @"C:\Users\User"));
    }

    [Fact]
    public void Memory_speed_rounding_is_not_a_profile_problem()
    {
        Assert.Equal(FactState.Note, MachineJudge.RamSpeed([new MemoryModule("A1", 8 * Gb, 2667, 2666, "DDR4")]).State);
        Assert.Equal(FactState.Note, MachineJudge.RamSpeed([new MemoryModule("A1", 8 * Gb, 3200, 3200 - MachineJudge.RamSpeedMarginMhz, "DDR4")]).State);
        Assert.Equal(FactState.Attention, MachineJudge.RamSpeed([new MemoryModule("A1", 8 * Gb, 3200, 3066, "DDR4")]).State);
    }

    [Fact]
    public void A_startup_entry_carries_a_name_and_a_place_and_nothing_else()
    {
        var item = MachineJudge.StartupEntry(@"Sync for C:\Users\Erika\Docs", "Run (user)", [3, 0], "Erika", @"C:\Users\Erika");

        Assert.Equal(@"Sync for (user folder)\Docs", item.Name);
        Assert.Equal("Run (user)", item.Where);
        Assert.False(item.Enabled);
        // The wire type has no field a command line could travel in.
        Assert.Equal(["Enabled", "Name", "Where"], typeof(StartupItem).GetProperties().Select(p => p.Name).Order());
    }

    [Fact]
    public void Every_attention_fact_has_advice_and_no_other_fact_does()
    {
        MachineFact[] facts =
        [
            MachineJudge.GameMode(0), MachineJudge.GameMode(null), MachineJudge.PageFile([]), MachineJudge.PageFile(["c:\\pagefile.sys 0 0"]),
            MachineJudge.RamSpeed([new MemoryModule("A", Gb, 3200, 2133, "DDR4")]), MachineJudge.MemoryIntegrity(true, 1, true),
            MachineJudge.GpuScheduling(1), MachineJudge.WindowedGames(null), MachineJudge.GameCapture(1, 1, 1), MachineJudge.PendingRestart(true, false),
            DriveFact(Nvme(warning: 1)), DriveFact(Nvme()), DriveFact(null, 11), MachineJudge.Startup([]), MachineJudge.Uptime(5, true),
            MachineJudge.PowerPlanFact(PowerPlan.PowerSaver, "Power saver"), MachineJudge.PowerSource(true, 40),
            MachineJudge.Battery(new BatteryWear(100, 30, 0)), MachineJudge.Windows("Windows 11"),
        ];

        foreach (var fact in facts)
        {
            Assert.NotEmpty(fact.Id);
            Assert.NotEmpty(fact.Group);
            Assert.NotEmpty(fact.Source);
            Assert.Equal(fact.State == FactState.Attention, fact.Advice.Length > 0);
        }
    }

    [Fact]
    public void Smbios_memory_records_are_parsed_with_bank_and_locator()
    {
        var (modules, slots) = SmbiosMemory.Parse(SmbiosWith(
            Type17(sizeMb: 8192, speed: 3200, configured: 2133, type: 0x1A, "DIMM 0", "P0 CHANNEL A"),
            Type17(sizeMb: 0, speed: 0, configured: 0, type: 0x02, "DIMM 1", "P0 CHANNEL A"),
            Type17(sizeMb: 0x7FFF, speed: 0xFFFF, configured: 0xFFFF, type: 0x22, "DIMM 0", "P0 CHANNEL B", extendedMb: 65536, extendedSpeed: 70000)));

        Assert.Equal(3, slots);
        Assert.Equal(2, modules.Count);
        Assert.Equal(new MemoryModule("P0 CHANNEL A DIMM 0", 8 * Gb, 3200, 2133, "DDR4"), modules[0]);
        Assert.Equal(new MemoryModule("P0 CHANNEL B DIMM 0", 64 * Gb, 70000, 70000, "DDR5"), modules[1]);
        Assert.Empty(SmbiosMemory.Parse([1, 2, 3]).Modules); // too short to be a table
    }

    [Fact]
    public void Machine_info_survives_the_wire_format()
    {
        var info = new MachineInfo
        {
            ReadAt = new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.FromHours(-5)),
            Windows = "Windows 11 Pro 26H2, build 26300.9974",
            UptimeHours = 37.5,
            Facts = [MachineJudge.GameMode(0), DriveFact(Nvme(used: 95))],
            Drives = [MachineJudge.Drive(2, "C:", "Test SSD 1TB", 17, false, 1000 * Gb, Nvme(used: 95)), MachineJudge.Drive(0, "", "Disk", 11, true, Gb, null)],
            Volumes = [new VolumeInfo { Letter = "C:", Label = "System", SizeBytes = 1000 * Gb, FreeBytes = 100 * Gb }],
            Startup = [new StartupItem { Name = "Discord", Where = "Run (user)", Enabled = false }],
        };
        var snapshot = new Snapshot { Machine = info };

        string json = JsonSerializer.Serialize(snapshot, SnapshotJson.Options);
        var back = SnapshotJson.Parse(json)!.Machine!;

        Assert.Equal(JsonSerializer.Serialize(info, SnapshotJson.Options), JsonSerializer.Serialize(back, SnapshotJson.Options));
        Assert.Equal(FactState.Attention, back.Facts[0].State);
        Assert.Equal(95, back.Drives[0].WearPercent);
        Assert.Null(back.Drives[1].WearPercent);
        Assert.False(back.Startup[0].Enabled);
        Assert.Equal(info.ReadAt, back.ReadAt);
        // A snapshot that carries no audit says so with null, not an empty one.
        Assert.Null(SnapshotJson.Parse(JsonSerializer.Serialize(new Snapshot(), SnapshotJson.Options))!.Machine);
    }

    // --- a made-up SMBIOS table ---

    private static byte[] SmbiosWith(params byte[][] records)
    {
        byte[] body = [.. records.SelectMany(r => r), 127, 4, 0, 0, 0, 0]; // end-of-table record
        return [0, 3, 3, 0, .. BitConverter.GetBytes(body.Length), .. body];
    }

    private static byte[] Type17(int sizeMb, int speed, int configured, byte type, string locator, string bank, int extendedMb = 0, int extendedSpeed = 0)
    {
        byte[] fixedPart = new byte[0x5C];
        fixedPart[0] = 17;
        fixedPart[1] = (byte)fixedPart.Length;
        BitConverter.GetBytes((ushort)sizeMb).CopyTo(fixedPart, 0x0C);
        fixedPart[0x10] = 1; // device locator: first string
        fixedPart[0x11] = 2; // bank locator: second string
        fixedPart[0x12] = type;
        BitConverter.GetBytes((ushort)speed).CopyTo(fixedPart, 0x15);
        BitConverter.GetBytes(extendedMb).CopyTo(fixedPart, 0x1C);
        BitConverter.GetBytes((ushort)configured).CopyTo(fixedPart, 0x20);
        BitConverter.GetBytes(extendedSpeed).CopyTo(fixedPart, 0x54);
        BitConverter.GetBytes(extendedSpeed).CopyTo(fixedPart, 0x58);
        return [.. fixedPart, .. System.Text.Encoding.ASCII.GetBytes(locator), 0, .. System.Text.Encoding.ASCII.GetBytes(bank), 0, 0];
    }
}
