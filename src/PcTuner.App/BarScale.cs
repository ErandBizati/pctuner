namespace PcTuner.App;

/// <summary>
/// Decides what a full bar means in the process table. Scaling the bars to the busiest process every sample
/// made every bar change length whenever the leader's load changed, even for a process whose own load had
/// not: the bars showed the leader's noise. A fixed 0-100 scale would be honest but useless, since most
/// processes use a few percent and their bars would be a pixel wide. So the scale moves in a few fixed
/// steps, rises as soon as a bar would not fit, and falls only after a smaller step would have been
/// comfortably enough for a good while. Between those rare moments a bar changes only when its process does.
/// </summary>
public sealed class BarScale
{
    private static readonly double[] Steps = [2, 5, 10, 25, 50, 100];
    private const int HoldSamples = 30;  // how long a smaller step must have been enough before falling to it
    private const double Headroom = 1.25; // ...with this much room to spare, so a value near a step does not flap

    private int _quiet;
    private double _quietPeak;

    /// <summary>The value that fills a bar completely.</summary>
    public double Full { get; private set; }

    /// <summary>Takes the largest value now on show and returns the scale to draw this sample with.</summary>
    public double Next(double largest)
    {
        if (!double.IsFinite(largest)) largest = 0; // a bad reading must not poison the scale
        largest = Math.Clamp(largest, 0, Steps[^1]);

        double needed = StepFor(largest);
        if (needed > Full)
        {
            Full = needed;
            _quiet = 0;
            _quietPeak = 0;
            return Full;
        }

        if (StepFor(largest * Headroom) < Full)
        {
            _quietPeak = Math.Max(_quietPeak, largest);
            if (++_quiet >= HoldSamples)
            {
                Full = StepFor(_quietPeak * Headroom);
                _quiet = 0;
                _quietPeak = 0;
            }
        }
        else
        {
            _quiet = 0;
            _quietPeak = 0;
        }
        return Full;
    }

    private static double StepFor(double value)
    {
        foreach (double step in Steps)
            if (value <= step) return step;
        return Steps[^1];
    }
}
