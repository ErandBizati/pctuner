namespace PcTuner.Core.Metrics;

/// <summary>
/// One value a minute for the last week, held in half-day blocks that exist only where something was
/// recorded. A program that ran for two hours on Tuesday costs one block (2.8 KB), not a week of empty
/// minutes (40 KB), which is what lets a few hundred series fit in the collector.
///
/// A block belongs to a fixed half day (minute / 720), so a minute's place never moves and no data is copied
/// as time passes. Sixteen places are reused in turn: a week needs fifteen, and one is spare for a minute
/// that arrives a little ahead of the clock.
/// </summary>
internal sealed class MinuteBlocks
{
    public const int BlockMinutes = 720;
    public const int Places = 16;
    /// <summary>The most one series can hold: every place filled.</summary>
    public const int MaxBytes = Places * BlockMinutes * sizeof(float);

    private readonly float[]?[] _blocks = new float[Places][];
    private readonly long[] _which = new long[Places]; // the half day each place holds

    public int Allocated { get; private set; }

    public float Get(long minute)
    {
        long block = Math.DivRem(minute, BlockMinutes, out long at);
        if (at < 0) { at += BlockMinutes; block--; }
        int place = (int)(((block % Places) + Places) % Places);
        return _blocks[place] is { } values && _which[place] == block ? values[at] : float.NaN;
    }

    public void Set(long minute, float value)
    {
        long block = Math.DivRem(minute, BlockMinutes, out long at);
        if (at < 0) { at += BlockMinutes; block--; }
        int place = (int)(((block % Places) + Places) % Places);
        var values = _blocks[place];
        if (values is null)
        {
            if (float.IsNaN(value)) return; // nothing to record is not worth a block
            values = _blocks[place] = new float[BlockMinutes];
            Allocated++;
            Array.Fill(values, float.NaN);
            _which[place] = block;
        }
        else if (_which[place] != block)
        {
            // The place held a half day from more than a week ago. Its time is up.
            Array.Fill(values, float.NaN);
            _which[place] = block;
        }
        values[at] = value;
    }

    /// <summary>Gives back blocks that hold nothing from <paramref name="oldest"/> on, or that lie more than a block past <paramref name="newest"/>.</summary>
    public void Trim(long oldest, long newest)
    {
        long first = Math.DivRem(oldest, BlockMinutes, out long at);
        if (at < 0) first--;
        long last = newest / BlockMinutes + 1;
        for (int place = 0; place < Places; place++)
        {
            if (_blocks[place] is null || (_which[place] >= first && _which[place] <= last)) continue;
            _blocks[place] = null;
            Allocated--;
        }
    }
}

/// <summary>
/// One metric's recording: the last fifteen minutes second by second, the last week minute by minute, and
/// the minute being added up. Not thread-safe; <see cref="MetricStore"/> holds its lock around every use.
/// </summary>
internal sealed class MetricSeries
{
    public const int SecondsKept = 900;
    /// <summary>The most one series can hold, both tiers full. The store's memory bound is this times its series cap.</summary>
    public const int MaxBytes = SecondsKept * sizeof(float) + MinuteBlocks.MaxBytes;

    public readonly MetricDefinition Definition;
    /// <summary>The program this series belongs to; null for a system metric.</summary>
    public TrackedProgram? Program;
    /// <summary>The second-by-second ring. A second's place is the second number modulo the length.</summary>
    public readonly float[] Seconds = new float[SecondsKept];
    public readonly MinuteBlocks Minutes = new();

    // The minute in progress: value times seconds, and the seconds it was there for.
    public double Sum, Weight;
    // The newest sample's value, and which sample that was, so a sample that lacks this metric records a gap.
    public float Now;
    public long Sample = -1;

    // Where the day file's name table has this series, and which table that was (see MetricFile).
    public int FileIndex = -1, FileTable = -1;

    public MetricSeries(MetricDefinition definition)
    {
        Definition = definition;
        Array.Fill(Seconds, float.NaN);
    }

    public static int Place(long second) => (int)(((second % SecondsKept) + SecondsKept) % SecondsKept);

    /// <summary>
    /// Writes the seconds from <paramref name="first"/> to <paramref name="last"/>: a gap (NaN) before
    /// <paramref name="valueFrom"/>, the value from there on. The caller keeps the span within one turn of the ring.
    /// </summary>
    public void WriteSeconds(long first, long valueFrom, long last, float value)
    {
        if (first == last)
        {
            Seconds[Place(last)] = value; // the usual case: one sample, one second
            return;
        }
        for (long second = first; second <= last; second++) Seconds[Place(second)] = second >= valueFrom ? value : float.NaN;
    }

    public long Bytes => (long)SecondsKept * sizeof(float) + (long)Minutes.Allocated * MinuteBlocks.BlockMinutes * sizeof(float);
}
