namespace PcTuner.Core.Metrics;

/// <summary>
/// What <see cref="SeriesMath.BestLag"/> found. <see cref="Lag"/> is in points of the series: above zero, the
/// first series moves first and the second follows that many points later; below zero, the other way round;
/// zero, neither leads (or it cannot be told).
/// </summary>
public readonly record struct LagResult(int Lag, double Correlation, double AtZero);

/// <summary>
/// The arithmetic behind "compare these two". Pure functions over two series on the same time axis, as a
/// <see cref="SeriesSet"/> gives them. Points where either series has nothing (NaN) are left out, never
/// treated as zero.
///
/// Read the results for what they are. A correlation says two figures moved together over this stretch; it
/// does not say one causes the other, and two figures that both simply rose all evening correlate strongly
/// for no reason at all. The lag is weaker still, see <see cref="BestLag"/>.
/// </summary>
public static class SeriesMath
{
    /// <summary>Fewer common points than this and no correlation is given: a handful of points line up by chance.</summary>
    public const int MinPoints = 10;
    public const int MaxLag = 60;
    /// <summary>A lag is only compared when at least this many points still overlap after shifting.</summary>
    public const int MinLagPoints = 30;
    /// <summary>A shifted fit weaker than this is not worth calling a lead.</summary>
    public const double MinLagCorrelation = 0.5;
    /// <summary>How much better than the unshifted fit a shifted one must be before it is believed.</summary>
    public const double MinLagGain = 0.05;

    /// <summary>
    /// Pearson correlation over the points both series have, from -1 to 1. Null when there are fewer than
    /// <see cref="MinPoints"/> of them, or when either series did not move at all (a flat line has no
    /// correlation with anything).
    /// </summary>
    public static double? Correlation(ReadOnlySpan<float> a, ReadOnlySpan<float> b) => Shifted(a, b, 0, MinPoints);

    /// <summary>
    /// Tries the second series shifted by up to <paramref name="maxLag"/> points each way and reports the
    /// shift that fits best. It is a hint, not a finding:
    ///
    /// - It picks the best of up to 121 tries, which flatters it. So a shift is reported only when its fit is
    ///   at least <see cref="MinLagCorrelation"/> strong and beats the unshifted fit by
    ///   <see cref="MinLagGain"/>; otherwise the answer is lag 0 with the unshifted correlation.
    /// - Smooth, slow-moving series fit almost as well at every shift, and then the "best" one means nothing.
    ///   The margin above removes most of these, not all.
    /// - "Moves first" is not "causes".
    ///
    /// Null when the series cannot be compared at all (see <see cref="Correlation"/>).
    /// </summary>
    public static LagResult? BestLag(ReadOnlySpan<float> a, ReadOnlySpan<float> b, int maxLag = MaxLag)
    {
        if (Correlation(a, b) is not { } atZero) return null;
        maxLag = Math.Clamp(maxLag, 0, MaxLag);

        int bestLag = 0;
        double best = atZero;
        for (int reach = 1; reach <= maxLag; reach++)
        {
            // Nearest shifts first, and a later one must be strictly better, so ties go to the smaller shift.
            for (int sign = 1; sign >= -1; sign -= 2)
            {
                if (Shifted(a, b, reach * sign, MinLagPoints) is not { } r || Math.Abs(r) <= Math.Abs(best)) continue;
                best = r;
                bestLag = reach * sign;
            }
        }

        bool believed = bestLag != 0 && Math.Abs(best) >= MinLagCorrelation && Math.Abs(best) - Math.Abs(atZero) >= MinLagGain;
        return believed ? new LagResult(bestLag, best, atZero) : new LagResult(0, atZero, atZero);
    }

    /// <summary>Correlation of a[i] with b[i + lag], over the pairs where both exist.</summary>
    private static double? Shifted(ReadOnlySpan<float> a, ReadOnlySpan<float> b, int lag, int minPoints)
    {
        int first = Math.Max(0, -lag), last = Math.Min(a.Length, b.Length - lag); // i in [first, last)

        // Means first, then the spread about them: summing raw squares of figures like 16,000,000,000 bytes
        // and subtracting loses the very digits the answer is made of.
        double meanA = 0, meanB = 0;
        int n = 0;
        for (int i = first; i < last; i++)
        {
            float x = a[i], y = b[i + lag];
            if (!float.IsFinite(x) || !float.IsFinite(y)) continue;
            meanA += x;
            meanB += y;
            n++;
        }
        if (n < minPoints) return null;
        meanA /= n;
        meanB /= n;

        double both = 0, spreadA = 0, spreadB = 0;
        for (int i = first; i < last; i++)
        {
            float x = a[i], y = b[i + lag];
            if (!float.IsFinite(x) || !float.IsFinite(y)) continue;
            double dx = x - meanA, dy = y - meanB;
            both += dx * dy;
            spreadA += dx * dx;
            spreadB += dy * dy;
        }
        if (!(spreadA > 0) || !(spreadB > 0)) return null;
        double r = both / Math.Sqrt(spreadA * spreadB);
        return double.IsFinite(r) ? Math.Clamp(r, -1, 1) : null;
    }
}
