namespace PcTuner.Core.Watch;

/// <summary>
/// Writes the two or three sentences at the top of a watch report from its numbers. It says what was
/// measured and what stood out against the limits below, or that nothing did. It never says why, and never
/// calls a program faulty or harmful: a watch sees figures, not intent.
/// </summary>
public static class WatchSummary
{
    // Every limit here is a judgement about what a person would want pointed out, not a measured fact about
    // any program. They are deliberately round and deliberately high: a summary that remarks on everything
    // tells the reader nothing.

    /// <summary>Private memory that ended this much above where it started is mentioned.</summary>
    public const long MemoryGrowthBytes = 500L << 20;
    /// <summary>
    /// Growth counts as "without dropping back" when memory never fell from its highest point by more than
    /// this share of the growth. The same share the long-term growth check uses for a leak's shape.
    /// </summary>
    public const double MemoryDropShare = 0.2;
    /// <summary>This much written over the watch is mentioned.</summary>
    public const long WrittenBytes = 1L << 30;
    /// <summary>An average this high, of the whole CPU, while it was not the app in front is mentioned...</summary>
    public const double BackgroundCpuPercent = 5;
    /// <summary>...but only when it was in the background for at least this long, so a moment does not count.</summary>
    public const double BackgroundSecondsNeeded = 60;
    /// <summary>An average this high, of the whole CPU, over all the time it ran is mentioned.</summary>
    public const double CpuPercent = 25;
    /// <summary>Closing and coming back this many times is mentioned. Once is an ordinary restart.</summary>
    public const int Relaunches = 2;
    /// <summary>Watched for less than this share of the time asked, the summary says time is missing.</summary>
    public const double FullWatchShare = 0.95;
    /// <summary>Running for at least this share of the watched time reads as "the whole time".</summary>
    public const double WholeTimeShare = 0.99;
    /// <summary>The opening sentence plus at most this many things that stood out: three sentences in all.</summary>
    public const int MostStandouts = 2;

    /// <param name="relaunches">Times it went from no process at all to running again.</param>
    /// <param name="largestFallBytes">The furthest its private memory fell below its highest point so far.</param>
    /// <param name="backgroundSeconds">Seconds it ran while another app was in front.</param>
    /// <param name="backgroundCpuPercent">Its average share of the whole CPU over those seconds.</param>
    internal static string Describe(WatchRecord r, bool seen, int relaunches, long largestFallBytes, double backgroundSeconds, double backgroundCpuPercent)
    {
        string asked = WatchText.Duration(r.Minutes * 60);
        if (!(r.ObservedSeconds > 0))
            return $"None of the {asked} asked for could be observed (the PC was asleep or the monitor was not running), so there is nothing to say about {r.Program}.";

        string watched = WatchText.Duration(r.ObservedSeconds);
        if (!seen)
        {
            return r.State == WatchState.Stopped
                ? $"{r.Program} was watched for {watched} before the watch was stopped, and was not running at any point in that time."
                : $"{r.Program} was not running at any point in the {watched} it was watched, so there is nothing to measure.";
        }

        string opening;
        if (r.State == WatchState.Stopped) opening = $"{r.Program} was watched for {watched} before the watch was stopped";
        else if (r.ObservedSeconds < r.Minutes * 60 * FullWatchShare)
            opening = $"{r.Program} was watched for {watched} of the {asked} asked for (the PC slept or the monitor was not running for the rest)";
        else opening = $"{r.Program} was watched for {asked}";
        opening += r.RunningSeconds >= r.ObservedSeconds * WholeTimeShare
            ? " and was running the whole time."
            : $" and was running for {WatchText.Duration(r.RunningSeconds)} of it.";

        // In the order a person would want to hear them; only the first few are used.
        var standouts = new List<string>();

        long growth = r.PrivateEndBytes - r.PrivateStartBytes;
        if (growth >= MemoryGrowthBytes)
        {
            string shape = largestFallBytes <= growth * MemoryDropShare ? "without dropping back" : "with drops along the way";
            standouts.Add($"Its private memory grew by {WatchText.Bytes(growth)}, from {WatchText.Bytes(r.PrivateStartBytes)} to {WatchText.Bytes(r.PrivateEndBytes)}, {shape}.");
        }

        if (relaunches >= Relaunches) standouts.Add($"It closed and started again {WatchText.Count(relaunches, "time")}.");

        // The figure is everything it wrote through any handle. Calling it disk writing would be a guess.
        if (r.BytesWritten >= WrittenBytes) standouts.Add($"It wrote {WatchText.Bytes(r.BytesWritten)} (files, pipes and network together).");

        if (backgroundSeconds >= BackgroundSecondsNeeded && backgroundCpuPercent >= BackgroundCpuPercent)
            standouts.Add($"It averaged {WatchText.Number(backgroundCpuPercent)}% of the whole CPU while it was not the app in front.");
        else if (r.CpuAvgPercent >= CpuPercent)
            standouts.Add($"It averaged {WatchText.Number(r.CpuAvgPercent)}% of the whole CPU while it ran.");

        if (standouts.Count == 0)
        {
            return $"{opening} Nothing stood out: it averaged {WatchText.Number(r.CpuAvgPercent)}% of the whole CPU and its private memory "
                + $"stayed between {WatchText.Bytes(r.PrivateMinBytes)} and {WatchText.Bytes(r.PrivateMaxBytes)}.";
        }
        return opening + " " + string.Join(" ", standouts.Take(MostStandouts));
    }
}
