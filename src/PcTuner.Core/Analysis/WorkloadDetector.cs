namespace PcTuner.Core.Analysis;

/// <summary>
/// Works out which app the analysis should centre on. The foreground window is not enough: people alt-tab to
/// chat, a browser or this dashboard while the game keeps running, and the game is still what matters.
/// So the primary app is the one holding real VRAM and doing real rendering, wherever the focus is.
/// </summary>
public sealed class WorkloadDetector(RuleSettings settings)
{
    private int _primaryPid;

    public WorkloadInfo Detect(IReadOnlyList<Snapshot> window, int foregroundPid)
    {
        var latest = window[^1];
        long minVram = (long)(settings.PrimaryMinVramGb * (1L << 30));

        double Rendering(ProcessInfo p) => Average(window, p.Pid, x => x.GpuPercent);
        bool Eligible(ProcessInfo p) => !settings.NeverPrimary.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
                                        && Rendering(p) >= settings.PrimaryMinGpuPercent;
        // "Heavy" is the strong signal: rendering while holding real VRAM, which is what a loaded game looks like.
        bool Heavy(ProcessInfo p) => p.VramBytes >= minVram && Eligible(p);

        // Stay with the current primary while it is still running and either holds real VRAM or is still
        // rendering: a paused game must not make the analysis lose track of it, and neither must alt-tabbing.
        var primary = latest.Processes.Find(p => p.Pid == _primaryPid
            && (p.VramBytes >= minVram / 2 || Rendering(p) >= settings.PrimaryMinGpuPercent / 2));

        if (primary is null)
        {
            // A new primary must be rendering, and must either be heavy or be the app in front. The second
            // case covers a game sitting at its menu, which renders but has loaded almost nothing yet.
            var candidates = latest.Processes.Where(p => Heavy(p) || (p.Pid == foregroundPid && Eligible(p))).ToList();
            primary = candidates.Find(p => p.Pid == foregroundPid) ?? candidates.MaxBy(Rendering);
        }
        else if (primary.VramBytes < minVram)
        {
            // A light primary got the role only by being in front (a launcher, a capture tool's preview).
            // It gives way to a heavy app that appears later; otherwise a game started afterwards would be
            // reported as a background app. Rendering is a window average, so the newcomer has to have been
            // at it for several seconds, and a heavy primary never yields this way, so the role cannot flap.
            primary = latest.Processes.Where(p => p.Pid != primary.Pid && Heavy(p)).MaxBy(Rendering) ?? primary;
        }

        _primaryPid = primary?.Pid ?? 0;
        var workload = new WorkloadInfo { PrimaryPid = _primaryPid, PrimaryName = primary?.Name ?? "" };

        double encoder = window.Average(s => RuleContext.MainGpu(s)?.EncoderPercent ?? 0);
        if (encoder >= settings.CaptureMinEncoderPercent)
        {
            workload.Capturing = true;
            workload.CaptureName = latest.Processes
                .Where(p => p.GpuEncodePercent > 0)
                .MaxBy(p => Average(window, p.Pid, x => x.GpuEncodePercent))?.Name ?? "";
        }

        return workload;
    }

    private static double Average(IReadOnlyList<Snapshot> window, int pid, Func<ProcessInfo, double> value) =>
        window.Average(s => s.Processes.Find(p => p.Pid == pid) is { } process ? value(process) : 0);
}
