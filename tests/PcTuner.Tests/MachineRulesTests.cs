using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Machine;
using PcTuner.Core.Native;
using PcTuner.Core.Samplers;
using static PcTuner.Tests.Scenario;

namespace PcTuner.Tests;

public class MachineRulesTests
{
    /// <summary>A ten-second window in which every sample is the same, like the real analyser's.</summary>
    private static RuleContext Window(Func<int, Snapshot> make, int samples = 10) =>
        new([.. Enumerable.Range(0, samples).Select(make)], new RuleSettings(), new EnvironmentFacts());

    private static Snapshot With(Snapshot snapshot, double? dpc = null, double? interrupt = null, double? limit = null, double? queue = null)
    {
        snapshot.Cpu.DpcPercent = dpc;
        snapshot.Cpu.InterruptPercent = interrupt;
        snapshot.Cpu.PerformanceLimitPercent = limit;
        snapshot.Cpu.QueueLength = queue;
        return snapshot;
    }

    [Fact]
    public void Ordinary_driver_time_raises_nothing()
    {
        // What the development PC read with programs running.
        Assert.Null(MachineRules.DriverTime(Window(_ => With(Snap(), dpc: 1.3, interrupt: 1.2))));
    }

    [Fact]
    public void High_driver_time_is_reported_without_naming_a_driver()
    {
        var finding = MachineRules.DriverTime(Window(_ => With(Snap(), dpc: 4.5, interrupt: 2.5)))!;

        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("7.0%", finding.Evidence);
        Assert.Contains("(4.5%)", finding.Evidence);
        Assert.Contains("(2.5%)", finding.Evidence);
        Assert.Contains("all 16 threads", finding.Evidence);
        Assert.Contains("cannot name one", finding.Advice);
        Assert.Contains("tracelog -dpcisr", finding.Advice);
        Assert.Contains("anti-cheat", finding.Advice); // the caveat that goes with LatencyMon
        Assert.DoesNotContain("bad", finding.Advice, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("faulty", finding.Advice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Driver_time_thresholds_are_exact()
    {
        double half = MachineRules.DriverTimeInfoPercent / 2;
        Assert.NotNull(MachineRules.DriverTime(Window(_ => With(Snap(), dpc: half, interrupt: half))));
        Assert.Null(MachineRules.DriverTime(Window(_ => With(Snap(), dpc: half, interrupt: half - 0.1))));

        var warning = MachineRules.DriverTime(Window(_ => With(Snap(), dpc: MachineRules.DriverTimeWarningPercent, interrupt: 0)))!;
        Assert.Equal(Severity.Warning, warning.Severity);
    }

    [Fact]
    public void A_counter_that_is_missing_is_not_read_as_zero_or_as_high()
    {
        // No readings at all: a PC without the counters.
        Assert.Null(MachineRules.DriverTime(Window(_ => Snap())));
        Assert.Null(MachineRules.ProcessorHeldBack(Window(_ => Snap(cpu: 95))));
        Assert.Null(MachineRules.ProcessorQueue(Window(_ => Snap(cpu: 95))));

        // One high reading in ten is not a window's worth of evidence.
        Assert.Null(MachineRules.DriverTime(Window(i => i == 9 ? With(Snap(), dpc: 40, interrupt: 40) : Snap())));
        // Readings in most samples are averaged over the samples that have them.
        var finding = MachineRules.DriverTime(Window(i => i < 2 ? Snap() : With(Snap(), dpc: 6, interrupt: 2)));
        Assert.Contains("8.0%", finding!.Evidence);
    }

    [Fact]
    public void A_capped_processor_is_reported_only_under_load()
    {
        var finding = MachineRules.ProcessorHeldBack(Window(_ => With(Snap(cpu: 85), limit: 70)))!;
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("70%", finding.Evidence);
        Assert.Contains("85% busy", finding.Evidence);
        Assert.Contains("does not document", finding.Advice);

        Assert.Null(MachineRules.ProcessorHeldBack(Window(_ => With(Snap(cpu: 20), limit: 70))));   // idle: power saving at work
        Assert.Null(MachineRules.ProcessorHeldBack(Window(_ => With(Snap(cpu: 85), limit: 100))));
        Assert.Null(MachineRules.ProcessorHeldBack(Window(_ => With(Snap(cpu: 85), limit: 99.5)))); // a rounding dip
    }

    [Fact]
    public void A_long_processor_queue_is_reported_per_processor()
    {
        // Snap() has 16 threads, so Windows' "10 per processor" is 160 waiting.
        var finding = MachineRules.ProcessorQueue(Window(_ => With(Snap(cpu: 99, processes: [Process(2, "Encoder.exe", cpu: 90)]), queue: 200)))!;
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Contains("200 threads", finding.Evidence);
        Assert.Contains("Encoder 90%", finding.Evidence);

        Assert.Null(MachineRules.ProcessorQueue(Window(_ => With(Snap(cpu: 99), queue: 159))));
        Assert.Null(MachineRules.ProcessorQueue(Window(_ => With(Snap(cpu: 99), queue: 12))));
    }

    private static MachineInfo Audit(params MachineFact[] facts) => new() { Facts = [.. facts] };

    private static MachineFact WornDrive() => MachineJudge.DriveFact(
        1, MachineJudge.Drive(1, "D:", "Old SSD", 17, false, 500L << 30, new NvmeHealth(4, 50, 100, 10, 97, 1, 0)), new NvmeHealth(4, 50, 100, 10, 97, 1, 0));

    [Fact]
    public void Setup_findings_carry_the_fact_and_a_machine_id()
    {
        var findings = MachineRules.FromMachine(Audit(MachineJudge.GameMode(0), MachineJudge.GameMode(null)), new WorkloadInfo { PrimaryPid = GamePid });

        var finding = Assert.Single(findings);
        Assert.Equal("machine:game-mode", finding.Id);
        Assert.Equal(Severity.Info, finding.Severity);
        Assert.Equal("Game Mode is off", finding.Title);
        Assert.Equal(MachineJudge.GameMode(0).Detail, finding.Evidence);
        Assert.Equal(MachineJudge.GameMode(0).Advice, finding.Advice);
    }

    [Fact]
    public void Frame_rate_matters_only_show_while_something_is_playing()
    {
        var audit = Audit(MachineJudge.GameMode(0), MachineJudge.RamSpeed([new MemoryModule("A", 1L << 34, 3200, 2133, "DDR4")]), MachineJudge.PageFile([]));

        var idle = MachineRules.FromMachine(audit, new WorkloadInfo());
        Assert.Equal(["machine:page-file"], idle.Select(f => f.Id));

        var playing = MachineRules.FromMachine(audit, new WorkloadInfo { PrimaryPid = GamePid });
        Assert.Equal(["machine:page-file", "machine:ram-speed", "machine:game-mode"], playing.Select(f => f.Id));
    }

    [Fact]
    public void At_most_three_and_the_drive_at_risk_comes_first()
    {
        var audit = Audit(
            MachineJudge.GameMode(0),
            MachineJudge.RamSpeed([new MemoryModule("A", 1L << 34, 3200, 2133, "DDR4")]),
            MachineJudge.Volume(new VolumeInfo { Letter = "C:", SizeBytes = 500L << 30, FreeBytes = 2L << 30 }, false, true),
            MachineJudge.PageFile([]),
            WornDrive());

        var findings = MachineRules.FromMachine(audit, new WorkloadInfo { PrimaryPid = GamePid });

        Assert.Equal(MachineRules.MaxMachineFindings, findings.Count);
        Assert.Equal(["machine:drive-1", "machine:page-file", "machine:volume-c"], findings.Select(f => f.Id));
        Assert.Equal(Severity.Warning, findings[0].Severity);
        Assert.Equal("A drive needs attention: Disk 1 (D:), Old SSD", findings[0].Title);
        Assert.StartsWith("500 GB NVMe SSD, reports a warning, 97% of rated life used", findings[0].Evidence);
        Assert.Equal("The page file is off", findings[1].Title);
        Assert.Equal("Volume C: is almost out of space", findings[2].Title);
        Assert.StartsWith("2 GB free of 500 GB. Under 10 GB is free.", findings[2].Evidence);
    }

    [Fact]
    public void What_the_existing_rules_cover_and_what_is_not_attention_stay_out()
    {
        var audit = Audit(
            MachineJudge.PowerPlanFact(PowerPlan.PowerSaver, "Power saver"), // "power-saver" already raises this
            MachineJudge.MemoryIntegrity(true, 1, true),                     // a note, never a finding
            MachineJudge.GpuScheduling(1),
            MachineJudge.Startup([]));

        Assert.Empty(MachineRules.FromMachine(audit, new WorkloadInfo { PrimaryPid = GamePid }));
    }

    [Fact]
    public void Sampler_fills_what_this_pc_offers_and_leaves_the_rest_null()
    {
        using var query = new PdhQuery();
        using var sampler = new SystemCountersSampler(query);

        var first = new Snapshot();
        query.Sample(first, 0);
        sampler.Sample(first, 0);
        Assert.Null(first.Cpu.ContextSwitchesPerSec); // a rate needs two readings
        Assert.Null(first.Cpu.QueueLength);           // off unless asked for

        Thread.Sleep(120);
        var second = new Snapshot();
        query.Sample(second, 0.12);
        sampler.Sample(second, 0.12);

        Assert.True(second.Cpu.ContextSwitchesPerSec > 0);
        Assert.True(second.Cpu.DpcPercent is null or (>= 0 and <= 100));
        Assert.True(second.Cpu.InterruptPercent is null or (>= 0 and <= 100));
        Assert.True(second.Cpu.PerformanceLimitPercent is null or (> 0 and <= 100));
        Assert.True(second.Network.ReceiveBytesPerSec >= 0 && second.Network.SendBytesPerSec >= 0);
        Assert.True(second.Network.LinkMbps is null or > 0);
    }

    [Fact]
    public void Probe_reads_this_pc_without_throwing_or_leaking_the_account()
    {
        var info = new MachineProbe().Read();

        Assert.NotEmpty(info.Facts);
        Assert.Equal(info.Facts.Count, info.Facts.Select(f => f.Id).Distinct().Count());
        string json = System.Text.Json.JsonSerializer.Serialize(info, SnapshotJson.Options);
        Assert.DoesNotContain(@"\\Users\\", json, StringComparison.OrdinalIgnoreCase);
        string folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(folder.Replace(@"\", @"\\"), json, StringComparison.OrdinalIgnoreCase);
        Assert.All(info.Facts, f => Assert.Equal(f.State == FactState.Attention, f.Advice.Length > 0));
    }
}
