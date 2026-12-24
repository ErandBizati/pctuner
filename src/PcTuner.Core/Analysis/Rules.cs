using static PcTuner.Core.Analysis.RuleContext;

namespace PcTuner.Core.Analysis;

/// <summary>
/// The findings PcTuner can raise. Each rule is a pure function of the recent samples: it returns a finding
/// while its condition holds over the window, and null otherwise. Without frame timing for the app, the CPU-
/// and GPU-limit rules are inferences from load, and their advice says so; with it, they quote the measurement.
/// </summary>
public static class Rules
{
    /// <summary>Evaluated in this order, which is also the display order within one severity.</summary>
    public static readonly (string Id, Func<RuleContext, Finding?> Evaluate)[] All =
    [
        ("commit-nearly-full", CommitNearlyFull),
        ("cpu-saturated", CpuSaturated),
        ("cpu-thread-limited", CpuThreadLimited),
        ("cpu-clock-low", CpuClockLow),
        ("gpu-throttled", GpuThrottled),
        ("vram-nearly-full", VramNearlyFull),
        ("encoder-overloaded", EncoderOverloaded),
        ("power-saver", PowerSaver),
        ("background-cpu", BackgroundCpu),
        ("background-gpu", BackgroundGpu),
        // Busy with nothing demanding running: who is using the part, from the collector's totals by program.
        (IdleRules.GraphicsId, IdleRules.GraphicsBusy),
        (IdleRules.ProcessorId, IdleRules.ProcessorBusy),
        (IdleRules.MemoryId, IdleRules.MemoryHigh),
        ("disk-saturated", DiskSaturated),
        ("gpu-saturated", GpuSaturated),
        ("app-on-hard-disk", AppOnHardDisk),
        ("refresh-rate-low", RefreshRateLow),
        ("health", NotWorkingProperly),
        ("uneven-frame-pacing", Frames.FrameRules.UnevenFramePacing),
        ("driver-time", Machine.MachineRules.DriverTime),
        ("processor-held-back", Machine.MachineRules.ProcessorHeldBack),
        ("processor-queue", Machine.MachineRules.ProcessorQueue),

        // Sound and devices: decided by Devices.DeviceWatch from what Windows reports as it happens.
        (Devices.DeviceWatch.LostId, Devices.DeviceRules.DeviceLost),
        (Devices.DeviceWatch.StalledId, Devices.DeviceRules.OutputStalled),
        (Devices.DeviceWatch.EngineId, Devices.DeviceRules.EngineStopped),
        (Devices.DeviceWatch.FlappingId, Devices.DeviceRules.DeviceFlapping),
        (Devices.DeviceWatch.ReconnectingId, Devices.DeviceRules.Reconnecting),

        // Long-term checks: fed by TrendTracker, which watches every process over minutes.
        ("handle-hog", HandleHog),
        ("memory-growth", MemoryGrowth),
        ("constant-writer", ConstantWriter),
        ("background-cpu-hog", BackgroundCpuHog),
        ("background-gpu-hog", BackgroundGpuHog),
    ];

    // The app cannot know what a process is for, so these report what was measured and suggest what to
    // check. None of them says a process is malicious or broken, and none offers to end it.

    private const string Inferred = " Inferred from load: frame timing is not being captured for this app.";

    /// <summary>The measured frame rate when there is one; otherwise a plain statement that the finding is an inference.</summary>
    private static string Measured(RuleContext c) => Frames.FrameRules.Verdict(c) is { } verdict ? " " + verdict : Inferred;

    private static Finding? CommitNearlyFull(RuleContext c)
    {
        double share = c.Avg(s => Share(s.Memory.CommitBytes, s.Memory.CommitLimitBytes));
        if (share < c.Settings.CommitWarningPercent) return null;

        var memory = c.Latest.Memory;
        string largest = Describe(c.ByProgram(p => p.PrivateBytes, _ => true), v => $"{Gb(v)} GB");
        return new Finding
        {
            // A limit Windows can raise is not the wall a fixed one is, but raising it takes time and stops at a
            // full disk, so it still deserves a warning.
            Severity = share >= c.Settings.CommitCriticalPercent && memory.PageFileManaged != true ? Severity.Critical : Severity.Warning,
            Title = "Memory commit is nearly full",
            Evidence = $"{Gb(memory.CommitBytes)} of {Gb(memory.CommitLimitBytes)} GB committed ({share:0}%). Largest: {largest}.",
            Advice = memory.PageFileManaged == true
                ? "Windows sizes the page file and can raise this limit, but not instantly and not once the disk is full; until it does, apps can fail to load or crash. Close memory-heavy apps. The Memory view shows what is holding it."
                : "At the limit Windows refuses new allocations and apps crash or fail to load. Close memory-heavy apps, or enlarge the page file. The Memory view shows what is holding it.",
        };
    }

    private static Finding? CpuSaturated(RuleContext c)
    {
        double cpu = c.Avg(s => s.Cpu.TotalPercent);
        if (cpu < c.Settings.CpuSaturatedPercent) return null;

        string users = Describe(c.ByProgram(p => p.CpuPercent, _ => true), v => $"{v:0}%");
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "CPU is saturated",
            Evidence = $"All {c.Latest.Cpu.CorePercent.Length} threads averaged {cpu:0}% over the last {c.Seconds} s. Biggest users: {users}.",
            Advice = c.Primary is { } app
                ? $"{Short(app.Name)} has no CPU headroom, which shows up as stutter and uneven frame pacing. Close background apps, or cap the frame rate so the game leaves some CPU free."
                : "Nothing has CPU headroom right now. Close what you don't need.",
        };
    }

    private static Finding? CpuThreadLimited(RuleContext c)
    {
        if (c.Primary is not { } app) return null;

        double thread = c.AvgProcess(app.Pid, p => p.BusiestThreadPercent ?? 0);
        double cpu = c.Avg(s => s.Cpu.TotalPercent);
        double gpu = c.Avg(s => MainGpu(s)?.UtilPercent ?? 0);
        // With the whole CPU full it is saturation, and with the GPU full the GPU is the limit; neither is this.
        if (thread < c.Settings.ThreadLimitedPercent
            || cpu >= c.Settings.CpuSaturatedPercent
            || gpu >= c.Settings.GpuSaturatedPercent) return null;

        return new Finding
        {
            Severity = Severity.Warning,
            Title = "Limited by one CPU thread",
            Evidence = $"{Short(app.Name)}'s busiest thread used {thread:0}% of a core while the GPU averaged {gpu:0}% and the CPU as a whole {cpu:0}%.",
            Advice = "The game is waiting on a single thread, so the GPU has capacity it cannot use and more cores would not help. Lower CPU-heavy settings such as draw distance, crowd density or physics." + Measured(c),
        };
    }

    private static Finding? CpuClockLow(RuleContext c)
    {
        if (c.Latest.Cpu.BaseMhz <= 0) return null;

        double cpu = c.Avg(s => s.Cpu.TotalPercent);
        double share = c.Avg(s => 100.0 * (s.Cpu.EffectiveMhz ?? s.Cpu.BaseMhz) / s.Cpu.BaseMhz);
        if (cpu < c.Settings.ClockLowOnlyAboveCpuPercent || share >= c.Settings.ClockLowPercentOfNominal) return null;

        double baseGhz = c.Latest.Cpu.BaseMhz / 1000.0;
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "CPU clock is being held down",
            Evidence = $"Running at {baseGhz * share / 100:0.0} GHz, {share:0}% of its nominal {baseGhz:0.0} GHz, while {cpu:0}% loaded.",
            Advice = "A busy CPU should be at or above its nominal clock. This usually means a thermal or power limit: check CPU temperature and cooler, and that the power plan is not Power saver.",
        };
    }

    private static Finding? GpuThrottled(RuleContext c)
    {
        int throttled = c.Window.Count(s => MainGpu(s)?.ThrottleReasons.Count > 0);
        if (throttled * 2 < c.Window.Count) return null;

        var reasons = c.Window.SelectMany(s => MainGpu(s)?.ThrottleReasons ?? []).Distinct().ToList();
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "GPU is being throttled",
            Evidence = $"The driver reports it is holding clocks down: {string.Join(", ", reasons)}.",
            Advice = reasons.Exists(r => r.Contains("thermal"))
                ? "The card is too hot to run at full speed. Check case airflow, the fan curve and dust on the cooler."
                : "A power limit is in effect. Check for a power cap set in the driver or a tuning tool, and the power supply cabling.",
        };
    }

    private static Finding? VramNearlyFull(RuleContext c)
    {
        double share = c.Avg(s => MainGpu(s) is { } g ? Share(g.VramUsedBytes, g.VramTotalBytes) : 0);
        if (share < c.Settings.VramFullPercent || MainGpu(c.Latest) is not { } gpu) return null;

        string holders = Describe(c.ByProgram(p => p.VramBytes, p => p.VramBytes > 0), v => $"{Gb(v)} GB");
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "VRAM is nearly full",
            Evidence = $"{Gb(gpu.VramUsedBytes)} of {Gb(gpu.VramTotalBytes)} GB in use ({share:0}%). Largest: {holders}.",
            Advice = "Once VRAM runs out, textures spill into system memory and frames hitch. Lower texture quality, or close other apps holding VRAM.",
        };
    }

    private static Finding? EncoderOverloaded(RuleContext c)
    {
        double encoder = c.Avg(s => MainGpu(s)?.EncoderPercent ?? 0);
        if (encoder < c.Settings.EncoderOverloadedPercent) return null;

        string by = c.Workload.CaptureName.Length > 0 ? $", used by {Short(c.Workload.CaptureName)}" : "";
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "Video encoder is overloaded",
            Evidence = $"The hardware encoder averaged {encoder:0}%{by}.",
            Advice = "The stream or recording will drop frames. Lower its resolution or frame rate, or pick a faster encoder preset.",
        };
    }

    private static Finding? PowerSaver(RuleContext c) => c.Facts.PowerPlan != PowerPlan.PowerSaver
        ? null
        : new Finding
        {
            Severity = Severity.Warning,
            Title = "Power saver plan is active",
            Evidence = "Windows is using the Power saver plan.",
            Advice = "It limits CPU speed. Switch to Balanced or High performance in Control Panel, Power Options.",
        };

    private static Finding? BackgroundCpu(RuleContext c)
    {
        if (c.Primary is not { } app) return null;

        double cpu = c.Avg(s => s.Cpu.TotalPercent);
        double others = cpu - c.AvgProcess(app.Pid, p => p.CpuPercent);
        // Other apps using CPU only matters when the CPU is actually tight.
        if (cpu < c.Settings.BackgroundCpuOnlyAboveCpuPercent || others < c.Settings.BackgroundCpuPercent) return null;

        string users = Describe(c.ByProgram(p => p.CpuPercent, p => p.Pid != app.Pid), v => $"{v:0}%");
        return new Finding
        {
            Severity = cpu >= c.Settings.CpuSaturatedPercent ? Severity.Warning : Severity.Info,
            Title = "Background apps are using the CPU",
            Evidence = $"Everything other than {Short(app.Name)} used {others:0}% of the CPU. Biggest: {users}.",
            Advice = "Close the ones you don't need while playing.",
        };
    }

    private static Finding? BackgroundGpu(RuleContext c)
    {
        if (c.Primary is not { } app) return null;

        var users = c.ByProgram(p => p.GpuPercent, p =>
                p.Pid != app.Pid && !c.Settings.NeverBackground.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
            .Where(u => u.Value >= c.Settings.BackgroundGpuPercent)
            .ToList();
        if (users.Count == 0) return null;

        double gpu = c.Avg(s => MainGpu(s)?.UtilPercent ?? 0);
        return new Finding
        {
            Severity = gpu >= c.Settings.BackgroundGpuWarningAboveGpuPercent ? Severity.Warning : Severity.Info,
            Title = "Background apps are using the GPU",
            Evidence = $"While {Short(app.Name)} ran, other apps kept a GPU engine busy: {Describe(users, v => $"{v:0}%")}.",
            Advice = "Pause or close them while playing. Apps such as animated wallpapers usually have a pause-while-gaming setting.",
        };
    }

    private static Finding? DiskSaturated(RuleContext c)
    {
        var worst = c.Latest.Disks
            .Select(d => (Disk: d, Active: c.Avg(s => s.Disks.Find(x => x.Name == d.Name)?.ActivePercent ?? 0)))
            .OrderByDescending(d => d.Active)
            .FirstOrDefault();
        if (worst.Disk is null || worst.Active < c.Settings.DiskSaturatedPercent) return null;

        return new Finding
        {
            Severity = Severity.Info,
            // "Busy", not "saturated": this is the share of time the disk had work in progress. A hard disk or
            // SATA drive does one thing at a time, so that is its limit; an NVMe drive or an array serves many
            // requests at once and can be busy all the time with room to spare.
            Title = $"Disk {worst.Disk.Name} is busy almost constantly",
            Evidence = $"It had work in progress {worst.Active:0}% of the last {c.Seconds} s.",
            Advice = "On a hard disk or SATA drive this means anything else loading from it has to wait: expect long loads and late textures if a game is installed there. A fast NVMe drive can be this busy and still keep up, so judge it by whether loads feel slow.",
        };
    }

    private static Finding? GpuSaturated(RuleContext c)
    {
        double gpu = c.Avg(s => MainGpu(s)?.UtilPercent ?? 0);
        if (gpu < c.Settings.GpuSaturatedPercent) return null;

        return new Finding
        {
            Severity = Severity.Info,
            Title = "GPU is the limit",
            Evidence = $"The GPU averaged {gpu:0}% over the last {c.Seconds} s.",
            Advice = "This is normal for a game running without a frame cap: the GPU sets the frame rate. For more frames, lower the resolution or graphics settings." + Measured(c),
        };
    }

    private static Finding? AppOnHardDisk(RuleContext c) => c.Facts.PrimaryOnHardDisk != true || c.Primary is not { } app
        ? null
        : new Finding
        {
            Severity = Severity.Info,
            Title = $"{Short(app.Name)} runs from a hard disk",
            Evidence = "Its program file is on a spinning disk rather than an SSD.",
            Advice = "Loading and texture streaming are much slower from a hard disk. Move the game to an SSD if there is room.",
        };

    private static Finding? RefreshRateLow(RuleContext c)
    {
        // The margin keeps TV-style timings quiet: a display at 59 Hz with 60 Hz on offer is not misconfigured.
        var below = c.Facts.Displays.Where(d => d.MaxHz - d.CurrentHz >= c.Settings.RefreshRateMinGainHz).ToList();
        if (below.Count == 0) return null;

        string which = c.Facts.Displays.Count == 1 ? "Display" : $"Display {string.Join(" and ", below.Select(d => d.Number))}";
        return new Finding
        {
            Severity = Severity.Info,
            Title = $"{which} is below its top refresh rate",
            Evidence = string.Join(" ", below.Select(d =>
                $"{(c.Facts.Displays.Count == 1 ? "It" : $"Display {d.Number}")} runs {d.Width}×{d.Height} at {d.CurrentHz} Hz; {d.MaxHz} Hz is available at that resolution.")),
            Advice = "Raise it in Settings, System, Display, Advanced display.",
        };
    }

    private static Finding? NotWorkingProperly(RuleContext c)
    {
        var problems = c.Facts.Problems;
        if (problems.Count == 0) return null;
        string more = problems.Count > 3 ? $" And {problems.Count - 3} more." : "";
        return new Finding
        {
            Severity = problems.Exists(p => p.Severity == Severity.Critical) ? Severity.Critical : Severity.Info,
            Title = problems.Count == 1 ? "Something is not working properly" : $"{problems.Count} things are not working properly",
            Evidence = string.Join(" ", problems.Take(3).Select(p => p.Title + ".")) + more,
            Advice = "Seen in the last 24 hours. The Health view has what happened, how often and what to try.",
        };
    }

    private static Finding? ConstantWriter(RuleContext c)
    {
        if (c.Trends.Writers is not [var top, ..]) return null;

        double mbPerSec = top.Bytes / (1 << 20) / (top.Minutes * 60.0);
        string others = c.Trends.Writers.Count > 1
            ? $" Also: {Describe([.. c.Trends.Writers.Skip(1).Select(w => (w.Name, w.Bytes))], v => $"{Gb(v)} GB")}."
            : "";
        return new Finding
        {
            Severity = Severity.Info,
            // Without administrator tracing, Windows does not say how much of a process's output reached a
            // disk rather than a pipe or the network. The finding says what was measured and where to confirm it.
            Title = $"{Short(top.Name)} has been writing constantly",
            Subject = top.Name,
            Evidence = $"It wrote {Gb(top.Bytes)} GB in the last {top.Minutes} minutes ({mbPerSec:0.0} MB/s), in {top.ActiveMinutes} of those minutes. "
                       + $"That count covers files, pipes and network together; over the same time the disks recorded {Gb(top.DiskBytes)} GB written by everything on the PC. "
                       + $"Kept up, that is about {top.Bytes / (1L << 30) * 1440 / top.Minutes:0} GB a day.{others}",
            Advice = "If this is going to disk, it wears an SSD and competes with games for it. Resource Monitor's Disk tab shows which files each process is really writing; check there first, "
                     + "then look in the app for logging, caching, recording or sync settings."
                     + (c.Settings.WriterNotes.TryGetValue(top.Name, out string? note) ? " " + note : ""),
        };
    }

    private static Finding? BackgroundCpuHog(RuleContext c)
    {
        if (c.Trends.CpuHogs is not [var top, ..]) return null;

        return new Finding
        {
            Severity = Severity.Info,
            Title = $"{Short(top.Name)} has been busy in the background",
            Subject = top.Name,
            Evidence = $"It averaged {top.PercentOfOneCore:0}% of a CPU core for the last {top.Minutes} minutes without being the window in front. "
                       + (c.Trends.CpuHogs.Count > 1 ? $"Also: {Describe([.. c.Trends.CpuHogs.Skip(1).Select(h => (h.Name, h.PercentOfOneCore))], v => $"{v:0}%")}." : ""),
            Advice = "If it is doing something you asked for, this is expected. If you are not expecting it to be working, find out what it is doing; restarting the app usually clears a process that stays busy with nothing to do.",
        };
    }

    private static Finding? BackgroundGpuHog(RuleContext c)
    {
        if (c.Trends.GpuHogs is not [var top, ..]) return null;

        return new Finding
        {
            Severity = Severity.Info,
            Title = $"{Short(top.Name)} is keeping the GPU busy in the background",
            Subject = top.Name,
            Evidence = $"It averaged {top.Percent:0}% of a GPU engine for the last {top.Minutes} minutes, with no game running and without being the window in front.",
            Advice = "If you recognise it (a wallpaper, a renderer, a video app), this may be expected. If you do not, find out what it is: unexplained background GPU load is also how unwanted mining software shows up.",
        };
    }

    private static Finding? MemoryGrowth(RuleContext c)
    {
        if (c.Trends.MemoryGrowers is not [var top, ..]) return null;

        return new Finding
        {
            Severity = Severity.Info,
            Title = $"{Short(top.Name)}'s memory keeps growing",
            Subject = top.Name,
            Evidence = $"Its private memory rose from {Gb(top.FromBytes)} to {Gb(top.ToBytes)} GB over {top.Minutes} minutes without levelling off or giving any back.",
            Advice = "Steady growth with no plateau is the pattern of a memory leak. Restarting the app releases it; if it keeps happening, look for an update.",
        };
    }

    private static Finding? HandleHog(RuleContext c)
    {
        if (c.Trends.HandleHogs is not [var top, ..]) return null;

        string growth = top.Growth > 0 ? $", {top.Growth:N0} more than {top.Minutes} minutes ago" : "";
        return new Finding
        {
            Severity = Severity.Info,
            Title = $"{Short(top.Name)} is holding an unusual number of handles",
            Subject = top.Name,
            Evidence = $"It holds {top.Handles:N0} handles{growth}. Most apps hold a few thousand.",
            Advice = "This usually means it opens files, registry keys or other resources without releasing them. It wastes kernel memory and can eventually make the app unstable. Restarting the app or its service resets it; an update may fix it.",
        };
    }

    private static double Share(long part, long whole) => whole > 0 ? 100.0 * part / whole : 0;

    private static string Gb(double bytes) => (bytes / (1L << 30)).ToString("0.0");

    /// <summary>"Discord 16%, WmiPrvSE 5%, dwm 3%": the top three, skipping anything negligible.</summary>
    private static string Describe(List<(string Name, double Value)> ranked, Func<double, string> format)
    {
        var top = ranked.Take(3).Where(r => r.Value > 0).Select(r => $"{Short(r.Name)} {format(r.Value)}").ToList();
        return top.Count > 0 ? string.Join(", ", top) : "nothing notable";
    }
}
