using PcTuner.Core.Why;

namespace PcTuner.Core.Analysis;

/// <summary>What the idle watch holds true right now, for the rules to put into words.</summary>
public sealed record IdleReport(double GraphicsSeconds, double ProcessorSeconds, double MemorySeconds)
{
    public static IdleReport Nothing { get; } = new(0, 0, 0);

    public bool Graphics => GraphicsSeconds > 0;
    public bool Processor => ProcessorSeconds > 0;
    public bool Memory => MemorySeconds > 0;
}

/// <summary>
/// Notices a part being busy while nothing demanding is running: no game or other heavy graphics program,
/// and the use is not the window in front. A level has to hold for a while before it counts, and once it
/// counts it has to stay clearly below for a while before it stops, so a reading that hovers at the
/// threshold does not make a finding come and go.
/// </summary>
public sealed class IdleWatch(RuleSettings settings)
{
    /// <summary>Once raised, the level must fall below this share of the threshold to count as gone.</summary>
    public const double ClearRatio = 0.8;

    private sealed class Held
    {
        private double _above, _below, _since;
        public double Seconds => _since;

        public void Observe(bool applies, double value, double threshold, double elapsed, RuleSettings settings)
        {
            if (!applies)
            {
                // A game started, or the readings are missing: there is nothing idle about the PC any more.
                _above = _below = _since = 0;
                return;
            }
            if (_since > 0)
            {
                _since += elapsed;
                _below = value < threshold * ClearRatio ? _below + elapsed : 0;
                if (_below >= settings.IdleClearSeconds) _above = _below = _since = 0;
                return;
            }
            _above = value >= threshold ? _above + elapsed : 0;
            if (_above >= settings.IdleHoldSeconds) _since = _above;
        }
    }

    private readonly Held _graphics = new(), _processor = new(), _memory = new();
    private DateTimeOffset _last;

    public IdleReport Report { get; private set; } = IdleReport.Nothing;

    public void Observe(Snapshot snapshot)
    {
        // Samples are a second apart; a longer gap (sleep, a stall) counts as one, not as minutes of evidence.
        double elapsed = (snapshot.Time - _last).TotalSeconds;
        if (_last == default || elapsed <= 0 || elapsed > 10) elapsed = 1;
        _last = snapshot.Time;

        bool quiet = snapshot.Workload.PrimaryPid == 0;
        var use = snapshot.Use;
        _graphics.Observe(quiet && use is not null, use is null ? 0 : IdleUse.OfGraphics(use).Background, settings.IdleGpuPercent, elapsed, settings);
        _processor.Observe(quiet && use is not null, use is null ? 0 : IdleUse.OfProcessor(use).Background, settings.IdleCpuPercent, elapsed, settings);
        var memory = snapshot.Memory;
        double inUse = memory.TotalBytes > 0 ? 100.0 * (memory.TotalBytes - memory.AvailableBytes) / memory.TotalBytes : 0;
        _memory.Observe(quiet && memory.TotalBytes > 0, inUse, settings.IdleMemoryPercent, elapsed, settings);

        Report = new IdleReport(_graphics.Seconds, _processor.Seconds, _memory.Seconds);
    }
}
