namespace PcTuner.Core.Frames;

/// <summary>
/// Frame pacing of the primary app over the last few seconds, when frame capture is running. Wire type:
/// fields are only ever added. Null on the snapshot when capture is not available or there is no primary app.
/// </summary>
public sealed class FrameInfo
{
    public string Program { get; set; } = "";
    /// <summary>Frames presented per second, averaged over the window.</summary>
    public double Fps { get; set; }
    /// <summary>The "1% low": the frame rate of the slowest hundredth of frames in the window.</summary>
    public double LowFps { get; set; }
    public double FrameMsMedian { get; set; }
    public double FrameMsP95 { get; set; }
    public double FrameMsP99 { get; set; }
    public double FrameMsWorst { get; set; }
    /// <summary>Frames in the window that took more than twice the median plus a millisecond: visible hitches.</summary>
    public int Stutters { get; set; }
    public int FramesInWindow { get; set; }
    public double WindowSeconds { get; set; }
    /// <summary>The last second's frame times in milliseconds, oldest first, at most 240, for a graph.</summary>
    public float[] RecentMs { get; set; } = [];
    /// <summary>How the figures were obtained, e.g. "ETW (DXGI present events)".</summary>
    public string Source { get; set; } = "";
}
