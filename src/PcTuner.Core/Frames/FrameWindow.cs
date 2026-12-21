using System.Diagnostics;

namespace PcTuner.Core.Frames;

/// <summary>
/// The last few seconds of Present calls per process, and the frame pacing figures worked out from them.
/// Pure arithmetic on (process id, timestamp) pairs: no tracing in here, so it can be tested with made-up times.
///
/// What a "frame" is here: the time from one Present call to the next in the same process. Limits that follow:
/// - It is when the app handed a frame over, not when the frame reached the screen.
/// - A process drawing into several swap chains (one per window or monitor) has their presents interleaved.
///   Counted as one stream they read faster and far less even than any one of them: seen live with a
///   wallpaper program presenting nine swap chains at 20 fps each, which read as 180 fps with 300 hitches
///   in five seconds. So presents are kept per swap chain when the caller passes its address, and the figures are for
///   the busiest one. Without the address (0) the limit stands: everything in the process is one stream.
/// - A wait of more than a second between presents (alt-tab, a loading screen, a pause menu that stops
///   drawing) is treated as "not drawing", not as one very long frame.
/// </summary>
public sealed class FrameWindow
{
    /// <summary>Fewer frames than this in the window say too little to publish.</summary>
    public const int MinFrames = 10;
    /// <summary>A longer wait between two presents is a pause, not a frame.</summary>
    public const double MaxFrameSeconds = 1;
    /// <summary>A process that has not presented for this long is forgotten.</summary>
    public const double ForgetSeconds = 10;
    /// <summary>Per swap chain. Five seconds at 800 fps; a faster app keeps a shorter stretch, never more memory.</summary>
    public const int MaxEventsPerProcess = 4096;
    /// <summary>Only reached when capturing from every process; a further process waits for a free place.</summary>
    public const int MaxProcesses = 64;
    /// <summary>
    /// Kept apart per process. Any further swap chains share one last stream, interleaved, until an earlier one
    /// has been idle long enough to be forgotten.
    /// </summary>
    public const int MaxSwapChainsPerProcess = 8;

    private const ulong SharedStream = ulong.MaxValue;
    public const int MaxRecentPoints = 240;

    // Events reach the collector in batches about a second apart, so the newest present is normally up to a
    // second or so old. Older than this and the app has stopped presenting: better no figures than frozen ones.
    private const double StaleSeconds = 2.5;

    private readonly object _gate = new();
    private readonly Dictionary<int, List<Ring>> _processes = [];
    private readonly double _windowSeconds;
    private readonly double _ticksPerSecond;

    /// <param name="ticksPerSecond">The unit of the timestamps; by default QueryPerformanceCounter's.</param>
    public FrameWindow(double windowSeconds = 5, long ticksPerSecond = 0)
    {
        _windowSeconds = windowSeconds;
        _ticksPerSecond = ticksPerSecond > 0 ? ticksPerSecond : Stopwatch.Frequency;
    }

    /// <summary>Total presents recorded, including ones since dropped.</summary>
    public long TotalEvents { get; private set; }

    /// <summary>The processes currently remembered.</summary>
    public int[] Pids
    {
        get
        {
            lock (_gate) return [.. _processes.Keys];
        }
    }

    /// <summary>Records one Present call. Called from the tracing thread, so it does as little as possible.</summary>
    /// <param name="swapChain">The address of the swap chain presented, to keep several apart; 0 when not known.</param>
    public void Add(int pid, long timestamp, ulong swapChain = 0)
    {
        lock (_gate)
        {
            TotalEvents++;
            if (!_processes.TryGetValue(pid, out var chains))
            {
                if (_processes.Count >= MaxProcesses) return;
                _processes[pid] = chains = [];
            }

            var ring = chains.Find(r => r.SwapChain == swapChain);
            if (ring is null && chains.Count >= MaxSwapChainsPerProcess) ring = chains.Find(r => r.SwapChain == SharedStream);
            if (ring is null) chains.Add(ring = new Ring(chains.Count >= MaxSwapChainsPerProcess ? SharedStream : swapChain));
            ring.Add(timestamp);
        }
    }

    /// <summary>Drops every process that has not presented for <see cref="ForgetSeconds"/>.</summary>
    public void Forget(long now)
    {
        long oldest = now - Ticks(ForgetSeconds);
        lock (_gate)
        {
            foreach (var (pid, chains) in _processes)
            {
                chains.RemoveAll(r => r.Newest < oldest);
                if (chains.Count == 0) _processes.Remove(pid);
            }
        }
    }

    public void Clear()
    {
        lock (_gate) _processes.Clear();
    }

    /// <summary>
    /// The pacing figures for one process, or null when it has presented too little, or not recently enough,
    /// to say anything. <see cref="FrameInfo.Program"/> and <see cref="FrameInfo.Source"/> are left to the caller.
    /// </summary>
    /// <param name="now">The current time in the same ticks as the events.</param>
    public FrameInfo? Measure(int pid, long now)
    {
        long[] times = [];
        lock (_gate)
        {
            if (!_processes.TryGetValue(pid, out var chains)) return null;
            foreach (var ring in chains)
            {
                if (now - ring.Newest > Ticks(StaleSeconds)) continue;
                // The window ends at the newest present, not at "now": events arrive late and in batches, and
                // measuring back from now would cut a varying piece off the window every sample.
                long from = ring.Newest - Ticks(_windowSeconds);
                if (ring.CountSince(from) > times.Length) times = ring.Since(from);
            }
        }
        if (times.Length == 0) return null;
        // The lock is not held past here: the tracing thread should never wait for a sort.

        long maxFrame = Ticks(MaxFrameSeconds);
        long recentFrom = times[^1] - Ticks(1);
        var frames = new List<double>(times.Length);
        var recent = new List<float>();
        for (int i = 1; i < times.Length; i++)
        {
            long ticks = times[i] - times[i - 1];
            if (ticks > maxFrame) continue;

            double ms = ticks * 1000 / _ticksPerSecond;
            frames.Add(ms);
            if (times[i] > recentFrom) recent.Add((float)ms);
        }
        if (frames.Count < MinFrames) return null;

        double total = frames.Sum();
        frames.Sort();
        double median = Percentile(frames, 0.50);

        // The limit for a hitch: twice the usual frame, plus a millisecond so that the ordinary jitter of a very
        // fast app (2 ms frames that are sometimes 4) does not count.
        double stutterAbove = 2 * median + 1;

        // "1% low" differs between tools, so the formula has to be stated. This is the average of the slowest
        // 1% of frames, as Gamers Nexus defined it: the frame rate over the slowest hundredth of the frames
        // (their count divided by the time they took), and at least one frame. It is not Afterburner's
        // time-based "integral" figure, and not the 99th-percentile frame time as a rate (1000 / FrameMsP99).
        int slowest = Math.Max(1, frames.Count / 100);
        double slowestMs = 0;
        for (int i = frames.Count - slowest; i < frames.Count; i++) slowestMs += frames[i];

        return new FrameInfo
        {
            Fps = total > 0 ? frames.Count * 1000 / total : 0,
            LowFps = slowestMs > 0 ? slowest * 1000 / slowestMs : 0,
            FrameMsMedian = median,
            FrameMsP95 = Percentile(frames, 0.95),
            FrameMsP99 = Percentile(frames, 0.99),
            FrameMsWorst = frames[^1],
            Stutters = frames.Count(ms => ms > stutterAbove),
            FramesInWindow = frames.Count,
            // The time the counted frames took, so pauses are not in it and Fps is exactly frames over seconds.
            WindowSeconds = total / 1000,
            RecentMs = [.. recent.Skip(Math.Max(0, recent.Count - MaxRecentPoints))],
        };
    }

    /// <summary>Nearest rank: the smallest value with at least that share of the values at or below it.</summary>
    private static double Percentile(List<double> sorted, double share) =>
        sorted[Math.Clamp((int)Math.Ceiling(share * sorted.Count) - 1, 0, sorted.Count - 1)];

    private long Ticks(double seconds) => (long)(seconds * _ticksPerSecond);

    /// <summary>The newest <see cref="MaxEventsPerProcess"/> timestamps of one swap chain, in a fixed block.</summary>
    private sealed class Ring(ulong swapChain)
    {
        public ulong SwapChain { get; } = swapChain;

        private readonly long[] _times = new long[MaxEventsPerProcess];
        private int _next;
        private int _count;

        public long Newest { get; private set; } = long.MinValue;

        public void Add(long timestamp)
        {
            // Windows hands events over in time order; one that is not (two processors' buffers crossing) would
            // make a negative frame time, so it is dropped.
            if (timestamp < Newest) return;
            Newest = timestamp;
            _times[_next] = timestamp;
            _next = (_next + 1) % _times.Length;
            if (_count < _times.Length) _count++;
        }

        /// <summary>The timestamps at or after a moment, oldest first. Never empty once something was added.</summary>
        public long[] Since(long from)
        {
            int kept = CountSince(from);
            var result = new long[kept];
            for (int i = 0; i < kept; i++) result[kept - 1 - i] = At(i);
            return result;
        }

        public int CountSince(long from)
        {
            int kept = 0;
            while (kept < _count && At(kept) >= from) kept++;
            return kept;
        }

        /// <summary>The timestamp <paramref name="back"/> places before the newest.</summary>
        private long At(int back) => _times[((_next - 1 - back) % _times.Length + _times.Length) % _times.Length];
    }
}
