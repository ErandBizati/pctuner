using PcTuner.Core;

namespace PcTuner.App;

/// <summary>
/// A scripted, repeating stream of made-up snapshots (run the app with <c>--demo</c>). Real data cannot be asked
/// to raise a finding, reorder the list and clear again on cue, and those are exactly the transitions the
/// motion work has to get right. The script sets findings directly rather than going through the rule engine,
/// so every beat is deterministic.
/// </summary>
public static class DemoFeed
{
    public const int LoopSeconds = 30;
    private const long Gb = 1L << 30;

    private static readonly Finding GpuLimit = new()
    {
        Id = "gpu-saturated", Severity = Severity.Info, Title = "GPU is the limit",
        Evidence = "The GPU averaged 98% over the last 10 s.",
        Advice = "This is normal for a game running without a frame cap: the GPU sets the frame rate. For more frames, lower the resolution or graphics settings.",
    };

    private static Finding BackgroundGpu(bool warning) => new()
    {
        Id = "background-gpu", Severity = warning ? Severity.Warning : Severity.Info,
        Title = "Background apps are using the GPU",
        Evidence = "While Starfall ran, other apps kept a GPU engine busy: wallpaper64 31%.",
        Advice = "Pause or close them while playing. Apps such as animated wallpapers usually have a pause-while-gaming setting.",
    };

    private static readonly Finding CpuSaturated = new()
    {
        Id = "cpu-saturated", Severity = Severity.Warning, Title = "CPU is saturated",
        Evidence = "All 16 threads averaged 97% over the last 10 s. Biggest users: Starfall 52%, Encoder 24%, Discord 9%.",
        Advice = "Starfall has no CPU headroom, which shows up as stutter and uneven frame pacing. Close background apps, or cap the frame rate so the game leaves some CPU free.",
    };

    private static Finding Commit(bool critical) => new()
    {
        Id = "commit-nearly-full", Severity = critical ? Severity.Critical : Severity.Warning,
        Title = "Memory commit is nearly full",
        Evidence = critical
            ? "41.4 of 42.4 GB committed (98%). Largest: Starfall 14.2 GB, Encoder 3.1 GB, Discord 1.1 GB."
            : "38.9 of 42.4 GB committed (92%). Largest: Starfall 11.8 GB, Encoder 3.1 GB, Discord 1.1 GB.",
        Advice = "At the limit Windows refuses new allocations and apps crash or fail to load. Close memory-heavy apps, or enlarge the page file.",
    };

    /// <summary>
    /// Keeps the sound finding up for every second of the script (<c>--demo-sound</c>), for pictures and for
    /// trying its step-by-step fix at leisure. Without it the finding shows from second 23 to 28 of each loop.
    /// </summary>
    public static bool Sound { get; set; }

    /// <summary>
    /// Plays a quiet desktop for the whole script (<c>--demo-idle</c>): no game, and the graphics card busy all
    /// the same with an animated wallpaper and the desktop compositor, and PcTuner's own window a small third. For pictures of
    /// "what is using it", and for trying the finding and its step-by-step fix.
    /// </summary>
    public static bool Idle { get; set; }

    private const string DemoSpeakers = "Speakers (USB Audio Interface)";

    private static Finding SoundStalled(DateTimeOffset since) => new()
    {
        Id = Core.Devices.DeviceWatch.StalledId, Severity = Severity.Warning, Title = "The sound device has stopped taking audio",
        Evidence = $"\"{DemoSpeakers}\" (sound output) is still listed by Windows, but at {since:HH:mm:ss} sound was playing and then the output read exactly silent for 8 s; "
                   + "a silent test stream was accepted and its position did not move. It is still the case.",
        Advice = "Present but not playing is what a stalled USB audio device looks like from the PC. Unplugging it and plugging it back in usually restarts it; "
                 + "the steps start with less disruptive things. \"Fix this step by step\" walks through it and remembers what helped.",
    };

    private static Core.Devices.SoundInfo SoundBlock(DateTimeOffset now) => new()
    {
        Watching = true, Output = DemoSpeakers, OutputKind = "USB speakers", Input = "Line (USB Audio Interface)", InputKind = "USB line connection",
        Problems =
        [
            new()
            {
                Kind = Core.Devices.DeviceWatch.StalledId, Since = now.AddMinutes(-2), Device = DemoSpeakers, DeviceKey = "3fa2c1", Class = "sound output",
                InUse = true, Confirmed = true, Detail = "sound was playing and then the output read exactly silent for 8 s; a silent test stream was accepted and its position did not move",
            },
        ],
        Recent =
        [
            new() { At = now.AddMinutes(-2), Kind = Core.Devices.DeviceEventKind.OutputStalled, Device = "3fa2c1", Class = "sound output", Playing = true, Name = DemoSpeakers },
            new() { At = now.AddDays(-9), Kind = Core.Devices.DeviceEventKind.UsbReturned, Device = "9c04be", Class = "USB audio device", Seconds = 6, Name = "USB Audio Interface" },
        ],
        Kept = 2,
    };

    public static async IAsyncEnumerable<Snapshot> RunAsync(
        TimeSpan interval, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken stop)
    {
        for (int second = 0; ; second++)
        {
            yield return At(second);
            await Task.Delay(interval, stop);
        }
    }

    /// <summary>The snapshot for a given second of the script. Pure, so captures are reproducible.</summary>
    public static Snapshot At(int second) => At(second, Sound);

    /// <summary>The sample for a second of the script, with or without the sound finding.</summary>
    public static Snapshot At(int second, bool sound, bool? quiet = null)
    {
        int t = second % LoopSeconds;
        bool idle = quiet ?? Idle;
        bool gaming = !idle && t >= 3 && t < 26;
        bool heavyCpu = !idle && t >= 10 && t < 20;
        double wave = Math.Sin(second * 1.3);

        double cpu = idle ? 17 + 1.5 * wave : !gaming ? 10 + 2 * wave : heavyCpu ? 96 + 2 * wave : 46 + 5 * wave;
        // The driver's own load figure. Windows counts by engine and program, and the two need not agree:
        // on the quiet desktop the engines below add up to more than this, as they did on the PC this was built on.
        double gpu = idle ? 42 + 2 * wave : !gaming ? 6 + 2 * wave : t < 5 ? 55 : 97 + wave;
        double commit = idle ? 24.5 : t is >= 13 and < 15 ? 38.9 : t is >= 15 and < 22 ? 41.4 : 24.5 + (gaming ? 6 : 0);

        var findings = new List<Finding>();
        if (!idle && t is >= 13 and < 22) findings.Add(Commit(critical: t >= 15));
        if (heavyCpu) findings.Add(CpuSaturated);
        if (!idle && t is >= 6 and < 26) findings.Add(GpuLimit);
        // Turning into a warning lifts this card above "GPU is the limit": two existing cards trading places.
        if (!idle && t is >= 8 and < 24) findings.Add(BackgroundGpu(warning: t is >= 17 and < 22));
        var time = new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero).AddSeconds(second);
        // Near the end of the loop, when the other findings have gone, sound stops: the finding that has a fix to follow.
        sound |= !idle && t is >= 23 and < 29;
        if (sound) findings.Add(SoundStalled(time.AddSeconds(-second - 95)));

        // The encoder ramps up while the CPU is busy, so it climbs past Discord in the table: a reorder on cue.
        // Each program's figures stay within the totals above, so that "who is using it" adds up.
        double encoderCpu = heavyCpu ? 24 + wave : gaming ? 4 + wave : 1.1;
        var processes = new List<ProcessInfo>
        {
            Process(11, "Discord.exe", heavyCpu ? 9 : gaming ? 9 + wave : 1.6 + 0.2 * wave, idle ? 0.4 : 0, 1.1, 0.2),
            Process(12, "Encoder.exe", encoderCpu, gaming ? 3 : 0, 3.1, 0.1, encode: heavyCpu ? 22 : 0),
            // On the quiet desktop the wallpaper plays a video: most of its use is on the decode engine, as on a real PC.
            Process(13, "wallpaper64.exe", idle ? 2.9 + 0.2 * wave : 1.8 + 0.3 * wave, idle ? 14 + 0.5 * wave : gaming ? 31 : 3, 0.5, 0.3, decode: idle ? 24 + wave : 0),
            Process(14, "dwm.exe", idle ? 1.4 + 0.1 * wave : gaming ? 2.6 + 0.5 * wave : 0.9, idle ? 16 + 0.5 * wave : gaming ? 3 : 2, 0.3, 0.3),
            Process(15, "System", gaming ? 2.1 + 0.4 * wave : 0.6, 0.4, 0, 0),
            Process(16, "browser.exe", idle ? 4.6 + 0.6 * wave : 1.2 + 0.6 * wave, idle ? 1.2 : 0.5, 2.4, 0.4),
            Process(17, "steamwebhelper.exe", 0.6, 0, 0.7, 0.2),
        };
        // PcTuner's own window as it measures in front at its default pace (Calm): about 3% of the 3D engine.
        if (idle) processes.Add(Process(18, "PcTuner.App.exe", 1.3 + 0.1 * wave, 3.2 + 0.2 * wave, 0.3, 0.25));
        if (gaming) processes.Add(Process(10, "Starfall.exe", heavyCpu ? 52 : 22 + 2 * wave, gpu - 39, 11.8, 5.0));
        var programs = Programs(t, gaming, wave);
        var use = Use(processes, programs, cpu, idle ? "PcTuner.App.exe" : gaming ? "Starfall.exe" : "browser.exe");

        var cores = new double[16];
        for (int i = 0; i < cores.Length; i++)
            cores[i] = Math.Clamp(cpu + 14 * Math.Sin(second * 0.9 + i * 1.7) * (heavyCpu ? 0.2 : 1), 1, 100);

        var snapshot = new Snapshot
        {
            Time = time,
            Use = use,
            Sound = sound && t % 5 == 0 ? SoundBlock(time) : null,
            Cpu = new CpuInfo
            {
                Name = "Demo CPU 8-Core", TotalPercent = cpu, CorePercent = cores, BaseMhz = 4200,
                EffectiveMhz = 4200 + 150 * wave,
                DpcPercent = 0.4 + 0.1 * wave, InterruptPercent = 0.3, PerformanceLimitPercent = 100, QueueLength = heavyCpu ? 6 : 0,
            },
            Network = new NetworkInfo { Adapter = "Ethernet", ReceiveBytesPerSec = gaming ? 2.4e5 + 4e4 * wave : 3e4, SendBytesPerSec = heavyCpu ? 7.8e5 : 2e4, LinkMbps = 1000 },
            Frames = gaming && t >= 5 ? Frames(heavyCpu, wave) : null,
            Ledger = t % 5 == 0 ? Ledger(second) : null,
            Timeline = t % 5 == 0 ? Timeline(second) : null,
            Spikes = t % 5 == 0 ? Spikes() : null,
            Machine = t % 5 == 0 ? Machine(second) : null,
            Programs = programs,
            Health = t % 5 == 0 ? Health(second) : null,
            Memory = new MemoryInfo
            {
                TotalBytes = 32 * Gb, AvailableBytes = (long)((32 - (gaming ? 24 : 13)) * Gb),
                FreeBytes = (long)((gaming ? 1.9 : 6.2) * Gb), ModifiedBytes = (long)(0.2 * Gb), CompressedBytes = (long)((gaming ? 1.6 : 0.9) * Gb),
                CommitBytes = (long)(commit * Gb), CommitLimitBytes = (long)(42.4 * Gb),
                CommitPeakBytes = (long)(41.4 * Gb), KernelBytes = (long)(2.6 * Gb), PageFileManaged = t < 20,
                PageFileBytes = (long)(10.4 * Gb), PageFileUsedBytes = (long)(1.3 * Gb),
                PrivateBytes = (long)((commit - 2.6 - 4.2) * Gb),
                HardFaultsPerSec = gaming ? 140 + 60 * wave : 4,
            },
            Gpus =
            [
                new GpuInfo
                {
                    Name = "Demo GPU", UtilPercent = gpu, VramTotalBytes = 8 * Gb,
                    VramUsedBytes = (long)((gaming ? 6.6 : 1.9) * Gb), TemperatureC = gaming ? 66 : 41,
                    PowerWatts = gaming ? 182 : 24, CoreClockMhz = 1965, FanPercent = gaming ? 48 : 30,
                    EncoderPercent = heavyCpu ? 22 : 0, DecoderPercent = 3,
                },
            ],
            Disks =
            [
                new DiskInfo { Name = "0 C:", ActivePercent = gaming ? 14 + 8 * wave : 2, ReadBytesPerSec = gaming ? 9e6 : 2e5, WriteBytesPerSec = 6e5 },
                new DiskInfo { Name = "1 D:", ActivePercent = 1, ReadBytesPerSec = 0, WriteBytesPerSec = 4e4 },
            ],
            Processes = [.. processes.OrderByDescending(p => p.CpuPercent)],
            Workload = new WorkloadInfo
            {
                PrimaryPid = gaming ? 10 : 0, PrimaryName = gaming ? "Starfall.exe" : "",
                Capturing = heavyCpu, CaptureName = heavyCpu ? "Encoder.exe" : "",
            },
            Self = new SelfInfo { CpuPercent = 0.2, WorkingSetBytes = 70 << 20, SampleMilliseconds = 12 },
        };
        // The quiet desktop's finding is worded by the real rule from the figures above, so the two cannot disagree.
        if (idle && IdleFinding(snapshot, second) is { } busy) findings.Add(busy);
        snapshot.Findings = [.. findings.OrderByDescending(f => f.Severity)];
        return snapshot;
    }

    private static Finding? IdleFinding(Snapshot snapshot, int second)
    {
        var held = new Core.Analysis.IdleReport(GraphicsSeconds: 240 + second, 0, 0);
        var finding = Core.Analysis.IdleRules.GraphicsBusy(new Core.Analysis.RuleContext([snapshot], new Core.Analysis.RuleSettings(), new Core.Analysis.EnvironmentFacts(), idle: held));
        if (finding is not null) finding.Id = Core.Analysis.IdleRules.GraphicsId;
        return finding;
    }

    /// <summary>Who is using the processor and the card, added up from the script's own processes as the collector would.</summary>
    private static Core.Why.UseInfo Use(List<ProcessInfo> processes, List<ProgramUse> programs, double cpu, string foreground)
    {
        var engines = new double[Core.Why.GpuEngines.Kinds];
        var info = new Core.Why.UseInfo { Foreground = foreground, MinuteSeconds = 60, CpuMinute = Math.Round(cpu * 0.96, 2) };
        foreach (var p in processes)
        {
            if (p.GpuEngines is { } mine)
                for (int k = 0; k < mine.Length; k++) engines[k] += mine[k];
            info.CpuPrograms += p.CpuPercent;
            info.Programs.Add(new Core.Why.ProgramShare
            {
                Name = p.Name, Processes = programs.Find(u => u.Name == p.Name)?.Processes ?? 1,
                Cpu = Math.Round(p.CpuPercent, 2), CpuMinute = Math.Round(p.CpuPercent * 0.94, 2),
                Engines = p.GpuEngines, GpuMinute = p.GpuEngines is null ? 0 : Math.Round(p.GpuEngines.Max() * 0.97, 2), VramBytes = p.VramBytes,
            });
        }
        info.CpuPrograms = Math.Round(info.CpuPrograms, 2);
        info.CpuProgramsMinute = Math.Round(info.CpuPrograms * 0.95, 2);
        if (engines.Any(e => e > 0)) (info.GpuEngines, info.GpuEnginesMinute) = (engines, [.. engines.Select(e => Math.Round(e * 0.97, 2))]);
        return info;
    }

    private static readonly DateTimeOffset Epoch = new(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);

    private static Core.Frames.FrameInfo Frames(bool heavyCpu, double wave)
    {
        // While the CPU is saturated the pace turns uneven: the same average, with long frames mixed in.
        double fps = heavyCpu ? 96 + 4 * wave : 141 + 2 * wave;
        var recent = new float[120];
        for (int i = 0; i < recent.Length; i++)
            recent[i] = (float)(1000 / fps * (heavyCpu && i % 17 == 0 ? 2.8 : 1 + 0.06 * Math.Sin(i * 0.9)));
        return new Core.Frames.FrameInfo
        {
            Program = "Starfall.exe", Fps = fps, LowFps = heavyCpu ? 41 : 118, FrameMsMedian = 1000 / fps,
            FrameMsP95 = 1000 / fps * (heavyCpu ? 1.9 : 1.1), FrameMsP99 = 1000 / fps * (heavyCpu ? 2.8 : 1.2),
            FrameMsWorst = 1000 / fps * (heavyCpu ? 3.4 : 1.4), Stutters = heavyCpu ? 9 : 0,
            FramesInWindow = (int)(fps * 5), WindowSeconds = 5, RecentMs = recent, Source = "demo data",
        };
    }

    private static Core.Store.LedgerInfo Ledger(int second)
    {
        var now = Epoch.AddSeconds(second);
        Core.Store.OffenderRecord Record(string program, double score, int days, double lastHours, bool active, string summary, int[] daily,
            params (Core.Store.OffenceKind Kind, int Episodes, double Minutes, double Worst, string Unit)[] offences) => new()
        {
            Program = program, Score = score, DaysSeen = days, ActiveNow = active, Summary = summary, Daily = daily,
            FirstSeen = now.AddDays(-daily.Length + Array.FindIndex(daily, d => d > 0)), LastSeen = now.AddHours(-lastHours),
            Offences = [.. offences.Select(o => new Core.Store.OffenceTally
            {
                Kind = o.Kind, Episodes = o.Episodes, Minutes = o.Minutes, WorstMeasure = o.Worst, Unit = o.Unit,
                FirstSeen = now.AddDays(-20), LastSeen = now.AddHours(-lastHours),
            })],
        };
        // Thirty days each, today last. Written out so the skyline shows the three shapes worth telling apart:
        // every day, in bursts, and once.
        int[] Days(Func<int, int> at) => [.. Enumerable.Range(0, 30).Select(at)];
        return new Core.Store.LedgerInfo
        {
            Since = now.AddDays(-29), ProgramsKnown = 148, DaysWatched = 27,
            Offenders =
            [
                Record("leaky.exe", 86, 19, 0.01, true, "Memory kept growing on 19 days, and is growing now.", Days(d => d % 3 == 1 ? 0 : 1 + d % 2),
                    (Core.Store.OffenceKind.MemoryLeak, 31, 2_840, 21, "MB/min"), (Core.Store.OffenceKind.HandleLeak, 12, 960, 53, "handles/min")),
                Record("StreamHelper.exe", 71, 9, 0.02, true, "Kept starting and stopping on 9 days; about 12 times a minute while it lasts.", Days(d => d >= 21 ? 4 + d % 3 : 0),
                    (Core.Store.OffenceKind.RestartLoop, 14, 1_900, 12, "starts/min")),
                Record("wallpaper64.exe", 52, 11, 3, false, "Kept the GPU busy in the background on 11 days.", Days(d => d % 5 < 2 ? 1 : 0),
                    (Core.Store.OffenceKind.BackgroundGpu, 16, 1_120, 31, "% of the GPU"), (Core.Store.OffenceKind.BackgroundBursts, 2, 0, 3, "spikes in an hour")),
                Record("nvcontainer.exe", 38, 6, 26, false, "Wrote constantly on 6 days, up to 2.1 MB a second.", Days(d => d is 4 or 5 or 12 or 13 or 20 or 28 ? 1 : 0),
                    (Core.Store.OffenceKind.ConstantWriter, 6, 1_580, 2.1, "MB/s")),
                Record("explorer.exe", 24, 2, 31, false, "Crashed 4 times on 2 days.", Days(d => d == 27 ? 3 : d == 28 ? 1 : 0),
                    (Core.Store.OffenceKind.Crash, 4, 0, 0, "")),
                Record("updater.exe", 9, 1, 400, false, "Busy in the background once, 17 days ago.", Days(d => d == 12 ? 1 : 0),
                    (Core.Store.OffenceKind.BackgroundCpu, 1, 44, 96, "% of a core")),
            ],
            Anomalies =
            [
                new Core.Store.UsageAnomaly { Program = "leaky.exe", Metric = "memory", Now = 2.1, UsualLow = 0.3, UsualHigh = 0.7, Unit = "GB", DaysOfHistory = 19 },
            ],
        };
    }

    private static Core.Store.TimelineInfo Timeline(int second)
    {
        var now = Epoch.AddSeconds(second);
        const int Points = 1440;
        float[] cpu = new float[Points], gpu = new float[Points], memory = new float[Points], commit = new float[Points], temperature = new float[Points], core = new float[Points];
        for (int i = 0; i < Points; i++)
        {
            // Asleep overnight (a gap), a long session in the evening and a short one after lunch.
            bool asleep = i is >= 260 and < 700;
            bool playing = i is >= 1150 and < 1380 || i is >= 930 and < 985;
            double ripple = Math.Sin(i * 0.21) + 0.5 * Math.Sin(i * 0.047);
            cpu[i] = asleep ? float.NaN : (float)(playing ? 52 + 14 * ripple : 9 + 4 * ripple);
            gpu[i] = asleep ? float.NaN : (float)(playing ? 93 + 3 * ripple : 5 + 2 * ripple);
            memory[i] = asleep ? float.NaN : (float)(playing ? 71 + 2 * ripple : 44 + 0.01 * i);
            commit[i] = asleep ? float.NaN : memory[i] + 6;
            temperature[i] = asleep ? float.NaN : playing ? 68 : 42;
            core[i] = asleep ? float.NaN : Math.Min(100, cpu[i] + 30);
        }
        var start = now.AddMinutes(-Points);
        Core.Store.SessionRecord Session(string program, int from, int to, double fps, double low, bool running, params (string Title, Severity Severity, double Minutes)[] findings) => new()
        {
            Program = program, Start = start.AddMinutes(from), End = start.AddMinutes(to), Minutes = to - from, Running = running,
            AvgCpu = 52, MaxCpu = 97, AvgGpu = 93, MaxGpuTemperature = 71, PeakVramBytes = (long)(6.6 * Gb), PeakPrivateBytes = (long)(11.8 * Gb),
            AvgFps = fps > 0 ? fps : null, LowFps = fps > 0 ? low : null,
            Findings = [.. findings.Select(f => new Core.Store.SessionFinding { Id = f.Title, Title = f.Title, Severity = f.Severity, Minutes = f.Minutes })],
        };
        return new Core.Store.TimelineInfo
        {
            Start = start, StepSeconds = 60, DaysKept = 27,
            Cpu = cpu, Gpu = gpu, Memory = memory, Commit = commit, GpuTemperature = temperature, BusiestCore = core,
            Marks =
            [
                new() { At = start.AddMinutes(948), Id = "background-gpu", Title = "Background apps are using the GPU", Severity = Severity.Info, Raised = true },
                new() { At = start.AddMinutes(1204), Id = "cpu-saturated", Title = "CPU is saturated", Severity = Severity.Warning, Raised = true },
                new() { At = start.AddMinutes(1262), Id = "commit-nearly-full", Title = "Memory commit is nearly full", Severity = Severity.Critical, Raised = true },
            ],
            Sessions =
            [
                Session("Starfall.exe", 1150, 1380, 132, 88, false, ("CPU is saturated", Severity.Warning, 38), ("Memory commit is nearly full", Severity.Critical, 9), ("GPU is the limit", Severity.Info, 171)),
                Session("Starfall.exe", 930, 985, 141, 117, false, ("Background apps are using the GPU", Severity.Info, 31)),
                Session("Editor.exe", 120, 250, 0, 0, false),
            ],
        };
    }

    /// <summary>
    /// Four entries placed on the demo's day: a processor spike while Starfall was in front (at the "CPU is
    /// saturated" mark), one logical processor with drivers rising and no program accounting for it, the
    /// wallpaper app taking the graphics card up three times in the background (as on its record), and an updater
    /// that had just started. Anchored to the demo's first moment, so every resend is the same journal.
    /// </summary>
    private static Core.Spikes.SpikeInfo Spikes()
    {
        var start = Epoch.AddMinutes(-1440); // the first minute of the demo's day
        static Core.Spikes.SpikeProgram Program(string name, double rise, double share, bool focus = false, bool started = false) => new()
        {
            Name = name, Rise = rise, Share = share, InFocus = focus, NewlyStarted = started, Background = !focus && !started,
        };
        Core.Spikes.SpikeEntry Entry(Core.Spikes.SpikeSignal signal, double minute, double seconds, double baseline, double peak,
            double driversBefore, double driversPeak, params Core.Spikes.SpikeProgram[] programs) => new()
        {
            At = start.AddMinutes(minute), LastAt = start.AddMinutes(minute), Seconds = seconds, Signal = signal, Index = signal == Core.Spikes.SpikeSignal.Cpu ? -1 : 0,
            Indexes = signal == Core.Spikes.SpikeSignal.Cpu ? [] : [0], Units = signal == Core.Spikes.SpikeSignal.Core ? 16 : signal == Core.Spikes.SpikeSignal.Gpu ? 1 : 0,
            Baseline = baseline, Peak = peak, Programs = [.. programs], Explained = programs.Length > 0 && programs[0].Share >= 0.5,
            DriversBaseline = driversBefore, DriversPeak = driversPeak, DriversRose = driversPeak - driversBefore >= 3,
        };

        var core = Entry(Core.Spikes.SpikeSignal.Core, 1300.4, 4, 21, 98, 0.7, 6.4,
            Program("Discord.exe", 1.5, 0.31), Program("browser.exe", 0.9, 0.19));
        (core.Index, core.Indexes) = (7, [7, 12]);
        var game = Entry(Core.Spikes.SpikeSignal.Cpu, 1204.2, 9, 48, 100, 0.6, 0.9,
            Program("Starfall.exe", 41, 0.79, focus: true), Program("Encoder.exe", 6, 0.12), Program("Discord.exe", 2, 0.04));
        var wallpaper = Entry(Core.Spikes.SpikeSignal.Gpu, 1080.5, 6, 6, 71, 0.5, 0.6,
            Program("wallpaper64.exe", 58, 0.89), Program("dwm.exe", 5, 0.08));
        (wallpaper.Times, wallpaper.LastAt) = (3, wallpaper.At.AddSeconds(95));
        var updater = Entry(Core.Spikes.SpikeSignal.Cpu, 760.7, 12, 8, 63, 0.4, 0.5,
            Program("updater.exe", 49, 0.89, started: true), Program("svchost.exe", 3, 0.05));

        var info = new Core.Spikes.SpikeInfo { Spikes = [core, game, wallpaper, updater], Kept = 4, Since = updater.At };
        foreach (var e in info.Spikes) e.Explanation = Core.Spikes.SpikeJournal.Explain(e);
        return info;
    }

    private static Core.Machine.MachineInfo Machine(int second)
    {
        Core.Machine.MachineFact Fact(string id, string group, string name, string value, Core.Machine.FactState state, string detail = "", string advice = "") => new()
        {
            Id = id, Group = group, Name = name, Value = value, State = state, Detail = detail, Advice = advice, Source = "demo data",
        };
        return new Core.Machine.MachineInfo
        {
            ReadAt = Epoch.AddSeconds(second), Windows = "Windows 11 Pro 25H2", UptimeHours = 51.5, MemoryModules = 2, MemorySlots = 4,
            Slots = [.. new[] { 0L, 16, 0, 16 }.Select((gb, i) => new Core.Machine.MemorySlot { Name = $"CHANNEL {"AB"[i / 2]} DIMM {i % 2}", SizeBytes = gb << 30, Type = "DDR4", Form = "DIMM" })],
            Facts =
            [
                Fact("ram-speed", "Memory", "Memory speed", "2133 MHz of a rated 3600 MHz", Core.Machine.FactState.Attention,
                    "The modules are rated for 3600 MHz and are running at the default speed.",
                    "Turn on the memory profile (XMP or EXPO) in the firmware setup. Tests on similar hardware measured about a tenth more frames on average."),
                Fact("drive-wear", "Storage", "Drive 1 wear", "91% of its rated life used", Core.Machine.FactState.Attention,
                    "The drive reports this itself. It may keep working well past its rating, and may not.", "Back up what is on it, and plan to replace it."),
                Fact("power-plan", "Power", "Power plan", "Balanced", Core.Machine.FactState.Good),
                Fact("game-mode", "Windows", "Game Mode", "On", Core.Machine.FactState.Good),
                Fact("hags", "Graphics", "Hardware-accelerated GPU scheduling", "On", Core.Machine.FactState.Note, "The setting is on; that does not prove the driver is using it."),
                Fact("memory-integrity", "Windows", "Memory integrity", "On", Core.Machine.FactState.Note, "A security feature with a small, measured cost in some games. Some anti-cheat systems require it."),
                Fact("gpu-driver", "Graphics", "Graphics driver", "621.35, 6 weeks old", Core.Machine.FactState.Good),
                Fact("cpu-layout", "Processor", "Processor", "8 cores, 16 threads, one cache group", Core.Machine.FactState.Note),
                Fact("background-recording", "Windows", "Background recording", "Off", Core.Machine.FactState.Good),
                Fact("page-file", "Memory", "Page file", "Sized by Windows", Core.Machine.FactState.Good),
                Fact("pcie-link", "Graphics", "Graphics card link", "Could not be read reliably", Core.Machine.FactState.Unknown, "Windows and the driver disagreed about this on the PC it was tested on."),
            ],
            Drives =
            [
                new() { Name = "0", Model = "Demo NVMe 1TB", Bus = "NVMe", Media = "SSD", SizeBytes = 1000 * Gb, WearPercent = 12, TemperatureC = 44, Health = "Healthy" },
                new() { Name = "1", Model = "Demo HDD 500GB", Bus = "SATA", Media = "HDD", SizeBytes = 500 * Gb, WearPercent = 91, TemperatureC = 38, Health = "Warning" },
            ],
            Volumes = [new() { Letter = "C:", SizeBytes = 1000 * Gb, FreeBytes = 212 * Gb }, new() { Letter = "D:", SizeBytes = 500 * Gb, FreeBytes = 31 * Gb }],
            Startup = [new() { Name = "Discord", Where = "Run (user)" }, new() { Name = "Steam", Where = "Run (user)" }, new() { Name = "Updater", Where = "Scheduled task", Enabled = false }],
        };
    }

    private static HealthInfo Health(int second)
    {
        var now = new DateTimeOffset(2026, 1, 1, 20, 0, 0, TimeSpan.Zero).AddSeconds(second);
        Core.Health.HealthIssue Issue(string id, Severity severity, string title, string detail, string near, string advice, int count, double hoursAgo, double firstDaysAgo, string source) => new()
        {
            Id = id, Severity = severity, Title = title, Detail = detail, Near = near, Advice = advice, Count = count, Source = source,
            LastSeen = now.AddHours(-hoursAgo), FirstSeen = now.AddDays(-firstDaysAgo),
        };
        return new HealthInfo
        {
            WatchingSince = now.AddHours(-6),
            Issues =
            [
                Issue("loop", Severity.Warning, "StreamHelper.exe keeps starting and stopping",
                    "Streamer.exe starts it about 12 times a minute and each time it ends within a moment. codec.dll needs 2 functions that the copy of runtime.dll in C:\\oldtools does not have. The copy in C:\\Program Files\\Streamer does, but the PATH lists C:\\oldtools first. Moving C:\\Program Files\\Streamer above it would fix this.",
                    "", "The cause above was worked out from the files, without running the program.", 1_440, 0.02, 0.1, "watching processes"),
                Issue("popup", Severity.Warning, "explorer.exe showed an error and stopped", "The system detected an overrun of a stack-based buffer in this application.",
                    "3 min earlier: the displays were rearranged",
                    "Once is bad luck; several times means something in or loaded into that program is faulty. Look at what it loads (add-ons, overlays, skins) and update those first.", 4, 1.4, 1.9, "System log"),
                Issue("ports", Severity.Info, "Windows ran out of network ports (UDP)", "A program could not open a new connection because every temporary port was in use.", "",
                    "A program may be opening connections without closing them, or virtual machines and containers may have reserved ranges of ports.", 10, 14, 14, "System log"),
                Issue("shutdown", Severity.Warning, "The PC stopped without shutting down properly", "It lost power, was reset, or froze: no crash code was recorded.", "",
                    "Expected if you held the power button or lost power. If not, check the power supply, overclock and temperatures.", 1, 170, 7.1, "System log"),
            ],
        };
    }

    private static List<ProgramUse> Programs(int t, bool gaming, double wave)
    {
        ProgramUse Use(string name, int processes, double gb, double ram, double cpu, double write, double change, int handles) => new()
        {
            Name = name, Processes = processes, PrivateBytes = (long)(gb * Gb), WorkingSetBytes = (long)(ram * Gb),
            CpuPercent = cpu, WriteBytesPerSec = write, ChangeMinutes = 10, ChangeBytes = (long)(change * Gb), Handles = handles,
            Largest = [.. Enumerable.Range(0, Math.Min(processes, 6)).Select(i => new ProcessPart
            {
                Pid = 9_900_000 + i, PrivateBytes = (long)(gb * Gb / (processes * 0.6) / (1 + i * 0.4)),
                WorkingSetBytes = (long)(ram * Gb / processes), CpuPercent = i == 0 ? cpu : 0, Handles = handles / processes,
            })],
        };
        var list = new List<ProgramUse>
        {
            Use("browser.exe", 34, 7.2 + 0.1 * wave, 5.1, 3.1, 2e6, 0.4, 21_400),
            Use("Encoder.exe", 1, 3.1, 1.2, 0.2, 0, 0, 900),
            Use("Discord.exe", 6, 1.1, 0.9, 0.6, 0, 0, 4_100),
            Use("leaky.exe", 1, 0.6 + t * 0.05, 0.5, 0.3, 0, 0.6, 12_000 + t * 400),
            Use("svchost.exe", 88, 0.8, 1.6, 1.3, 3e5, 0, 38_000),
            Use("steamwebhelper.exe", 8, 1.3, 0.8, 0, 0, -0.3, 4_900),
        };
        if (gaming) list.Add(Use("Starfall.exe", 1, 11.8, 9.4, 46, 1e6, 2.1, 3_200));
        return [.. list.OrderByDescending(u => u.PrivateBytes)];
    }

    private static ProcessInfo Process(int pid, string name, double cpu, double gpu, double memoryGb, double vramGb, double encode = 0, double decode = 0) => new()
    {
        Pid = pid, Name = name, CpuPercent = Math.Max(0, cpu), GpuPercent = Math.Max(0, Math.Max(gpu, decode)), GpuEncodePercent = encode,
        PrivateBytes = (long)(memoryGb * Gb), WorkingSetBytes = (long)(memoryGb * 0.8 * Gb), VramBytes = (long)(vramGb * Gb),
        // Drawing is on the 3D engine; playing video on the decode engine; a recording's compression on the encode engine.
        GpuEngines = gpu > 0 || encode > 0 || decode > 0 ? [Math.Round(Math.Max(0, gpu), 2), 0, 0, Math.Round(decode, 2), encode, 0] : null,
    };
}
