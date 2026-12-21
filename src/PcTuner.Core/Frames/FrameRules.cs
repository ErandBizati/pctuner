using PcTuner.Core.Analysis;
using static PcTuner.Core.Analysis.RuleContext;

namespace PcTuner.Core.Frames;

/// <summary>
/// What measured frame pacing adds to the findings: one finding of its own, and a clause for the CPU-limited
/// and GPU-limited findings to carry instead of "inferred from load". Both stay silent without frame data.
/// </summary>
public static class FrameRules
{
    // These three are judgement, chosen for this project and not taken from any source. No published number
    // says how many hitches make pacing "uneven"; they are set so that a steady game with the odd long frame
    // stays quiet and one that hitches every second or two does not.

    /// <summary>Hitches (frames over twice the median plus 1 ms) in one sample's 5-second window for it to count as uneven.</summary>
    public const int MinStuttersPerSample = 3;
    /// <summary>And its 99th-percentile frame must be more than this many times the median: hitches as a habit, not a one-off.</summary>
    public const double MinP99OverMedian = 2;
    /// <summary>The share of the rule window's samples that must be uneven. "Most of them".</summary>
    public const double MinShareOfSamples = 0.6;

    /// <summary>The primary app's frames keep hitching. Suggested id: "uneven-frame-pacing".</summary>
    public static Finding? UnevenFramePacing(RuleContext c)
    {
        if (Current(c) is not { } frames) return null;

        // Each sample carries figures for its own last five seconds, so neighbouring samples overlap. They are
        // counted ("how many samples looked uneven"), never added up, or one hitch would be counted five times.
        int uneven = c.Window.Count(s => s.Frames is { } f && f.Program == frames.Program && IsUneven(f));
        if (!IsUneven(frames) || uneven < MinShareOfSamples * c.Window.Count) return null;

        return new Finding
        {
            Severity = Severity.Warning,
            Title = $"{Short(frames.Program)}'s frames are uneven",
            Subject = frames.Program,
            Evidence =
                $"{frames.Fps:0} fps, 1% low {frames.LowFps:0}. A usual frame takes {frames.FrameMsMedian:0.0} ms; the slowest hundredth take " +
                $"{frames.FrameMsP99:0.0} ms or more, the worst {frames.FrameMsWorst:0} ms. {frames.Stutters} of the last " +
                $"{frames.FramesInWindow} frames took over twice the usual time. Uneven in {uneven} of the last {c.Seconds} samples.",
            Advice =
                "This is felt as stutter even when the frame rate looks fine. It says that frames arrive unevenly, not why: " +
                "the findings beside this one say what is short. If there are none, the cause is one this app does not measure " +
                "(the game compiling shaders or loading, the network, a driver). What the figure cannot tell: it is the time " +
                "between the game's Present calls, not what reached the screen. With frame generation on, generated frames " +
                "may or may not be among those calls depending on the kind, so the rate can differ from what is shown; " +
                "and a variable refresh rate display hides some unevenness.",
        };
    }

    /// <summary>
    /// A short clause with the measured frame rate, for the CPU-limited and GPU-limited findings to end with in
    /// place of "Inferred from load". Null when there is no frame data. It gives the measurement and nothing
    /// more: frame times alone do not say whether the CPU or the GPU is the limit, so it does not claim to
    /// confirm either.
    /// </summary>
    public static string? Verdict(RuleContext c) => Current(c) is { } frames
        ? $"Measured frame rate: {frames.Fps:0} fps, 1% low {frames.LowFps:0}{(IsUneven(frames) ? ", uneven" : "")}."
        : null;

    /// <summary>The latest sample's frame figures, if they are for the app the analysis is centred on.</summary>
    private static FrameInfo? Current(RuleContext c) =>
        c.Latest.Frames is { FramesInWindow: > 0 } frames && c.Workload.PrimaryPid != 0
        && (c.Primary is not { } primary || primary.Name == frames.Program)
            ? frames
            : null;

    private static bool IsUneven(FrameInfo f) =>
        f.Stutters >= MinStuttersPerSample && f.FrameMsP99 > MinP99OverMedian * f.FrameMsMedian;
}
