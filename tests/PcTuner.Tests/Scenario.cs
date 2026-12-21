using PcTuner.Core;
using PcTuner.Core.Analysis;

namespace PcTuner.Tests;

internal sealed class FakeProbe : IEnvironmentProbe
{
    public int ForegroundPid { get; set; }
    public List<DisplayMode> Displays { get; set; } = [new DisplayMode(1, 1920, 1080, 144, 144)];
    public PowerPlan Plan { get; set; } = PowerPlan.Balanced;
    public bool? OnHardDisk { get; set; } = false;

    public IReadOnlyList<DisplayMode> GetDisplayModes() => Displays;
    public PowerPlan GetPowerPlan() => Plan;
    public bool? IsOnHardDisk(int pid) => OnHardDisk;
}

/// <summary>Builds synthetic snapshots and runs them through the real analyzer, one per simulated second.</summary>
internal static class Scenario
{
    public const int GamePid = 100;
    private const long Gb = 1L << 30;

    public static Snapshot Snap(
        double cpu = 20, double gpu = 30, double vramPercent = 50, double commitPercent = 50,
        double encoder = 0, double clockPercent = 100, params ProcessInfo[] processes) => new()
    {
        Cpu = new CpuInfo
        {
            TotalPercent = cpu,
            CorePercent = [.. Enumerable.Repeat(cpu, 16)],
            BaseMhz = 4000,
            EffectiveMhz = 4000 * clockPercent / 100,
        },
        Memory = new MemoryInfo
        {
            TotalBytes = 32 * Gb,
            AvailableBytes = 16 * Gb,
            CommitLimitBytes = 40 * Gb,
            CommitBytes = (long)(40 * Gb * commitPercent / 100),
        },
        Gpus =
        [
            new GpuInfo
            {
                Name = "Test GPU",
                UtilPercent = gpu,
                VramTotalBytes = 8 * Gb,
                VramUsedBytes = (long)(8 * Gb * vramPercent / 100),
                EncoderPercent = encoder,
            },
        ],
        Disks = [new DiskInfo { Name = "0 C:", ActivePercent = 5 }],
        Processes = [.. processes],
    };

    public static ProcessInfo Game(double cpu = 20, double gpu = 60, double thread = 40, double vramGb = 4) =>
        Process(GamePid, "Game.exe", cpu, gpu, vramGb, thread);

    public static ProcessInfo Process(
        int pid, string name, double cpu = 0, double gpu = 0, double vramGb = 0, double? thread = null, double encode = 0) => new()
    {
        Pid = pid,
        Name = name,
        CpuPercent = cpu,
        GpuPercent = gpu,
        GpuEncodePercent = encode,
        VramBytes = (long)(vramGb * Gb),
        PrivateBytes = Gb,
        BusiestThreadPercent = thread,
    };

    /// <summary>Feeds the same conditions for a number of seconds and returns the last analysed snapshot.</summary>
    public static Snapshot Run(Func<Snapshot> make, int samples = 12, FakeProbe? probe = null, RuleSettings? settings = null) =>
        Run(new Analyzer(settings ?? new RuleSettings(), probe ?? new FakeProbe()), make, samples);

    public static Snapshot Run(Analyzer analyzer, Func<Snapshot> make, int samples)
    {
        Snapshot last = make();
        for (int i = 0; i < samples; i++)
        {
            last = make();
            analyzer.Analyze(last);
        }
        return last;
    }

    public static Finding? Find(this Snapshot snapshot, string id) => snapshot.Findings.Find(f => f.Id == id);

    /// <summary>A background process for the long-term checks, identified by pid and start time like a real one.</summary>
    public static ProcessInfo Background(
        int pid, string name, double writeMb = 0, double cores = 0, double gpu = 0, double privateGb = 1, int handles = 500) => new()
    {
        Pid = pid,
        Name = name,
        CreateTime = 1000 + pid,
        WriteBytesPerSec = writeMb * (1 << 20),
        CpuPercent = cores * 100 / Environment.ProcessorCount,
        GpuPercent = gpu,
        PrivateBytes = (long)(privateGb * Gb),
        Handles = handles,
    };

    /// <summary>
    /// Runs a scenario through both stages the collector uses. Each step stands for one minute in which the
    /// rates held steady, so a 30-minute window is 30 steps rather than 1,800 samples.
    /// </summary>
    /// <param name="at">Builds the processes present during a given minute.</param>
    /// <param name="diskWriteMb">What the physical disks report writing, in MB/s.</param>
    public static Snapshot Watch(
        int minutes, Func<int, ProcessInfo[]> at, double diskWriteMb = 0, FakeProbe? probe = null, RuleSettings? settings = null)
    {
        var analyzer = new Analyzer(settings ?? new RuleSettings(), probe ?? new FakeProbe());
        Snapshot last = Snap();
        for (int minute = 0; minute < minutes; minute++)
        {
            last = Snap(processes: at(minute));
            last.Disks[0].WriteBytesPerSec = diskWriteMb * (1 << 20);
            analyzer.ObserveAll(last, elapsedSeconds: 60);
            analyzer.Analyze(last);
        }
        // Findings need a few consecutive samples to appear; hold the final state for that long.
        for (int i = 0; i < 4; i++)
        {
            last = Snap(processes: at(minutes - 1));
            analyzer.Analyze(last);
        }
        return last;
    }
}
