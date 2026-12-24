using PcTuner.Core.Analysis;
using PcTuner.Core.Devices;

namespace PcTuner.Core.Guided;

public enum Verdict
{
    /// <summary>The signal says the problem is gone.</summary>
    Fixed,
    /// <summary>The signal says it is still there.</summary>
    StillHappening,
    /// <summary>The signal cannot say yet: more time is needed, or something has to be played.</summary>
    CannotTellYet,
}

/// <summary>What a check found, in words.</summary>
/// <param name="WaitSeconds">For <see cref="Verdict.CannotTellYet"/>: how long until it is worth looking again; 0 when waiting will not help.</param>
public sealed record CheckResult(Verdict Verdict, string Text, int WaitSeconds = 0);

/// <summary>One live look at sound, taken when someone presses "check again".</summary>
public sealed record SoundCheck
{
    /// <summary>False when Windows' audio service did not answer in time; nothing else is known then.</summary>
    public bool Answered { get; init; } = true;
    public ServiceRun AudioService { get; init; } = ServiceRun.Running;
    public ServiceRun EndpointBuilder { get; init; } = ServiceRun.Running;
    public EndpointRef? Output { get; init; }
    public EndpointRef? Input { get; init; }
    public StreamProbe? Probe { get; init; }
    /// <summary>The highest level seen on the output over about a second; null when it could not be read.</summary>
    public float? Peak { get; init; }
    public bool? Muted { get; init; }
    public float? Volume { get; init; }

    /// <summary>The reading in one line, without the device's name, for the history of what was tried.</summary>
    public string Summary() => !Answered ? "the audio service did not answer"
        : string.Join("; ",
        [
            AudioService == ServiceRun.Stopped || EndpointBuilder == ServiceRun.Stopped ? "audio service stopped" : "audio service running",
            Output is null ? "no output device" : $"output: {Output.Kind}",
            $"test stream: {Probe?.Outcome.ToString() ?? "not run"}{(Probe is { Error: not 0 } p ? $" (0x{p.Error:X8})" : "")}",
            Peak is { } peak ? $"level {peak.ToString("0.0000", System.Globalization.CultureInfo.InvariantCulture)}" : "level unread",
            Muted == true ? "muted" : Volume is 0 ? "volume 0" : "not muted",
        ]);
}

/// <summary>Everything a check may look at. All of it was read; nothing here can change anything.</summary>
public sealed record CheckInput
{
    /// <summary>The finding the walk is about; "" when it was started by hand.</summary>
    public string FindingId { get; init; } = "";
    /// <summary>The findings in the newest sample.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];
    public DateTimeOffset Now { get; init; }
    /// <summary>When the person said they had done the step; null for a look before any step.</summary>
    public DateTimeOffset? StepAt { get; init; }
    public SoundCheck? Sound { get; init; }
    /// <summary>What the device watch flags, from the newest sample that carried it.</summary>
    public IReadOnlyList<SoundProblem> SoundProblems { get; init; } = [];
    public PowerPlan? Plan { get; init; }
    public IReadOnlyList<DisplayMode>? Displays { get; init; }
    public int RefreshRateMinGainHz { get; init; } = 5;
    /// <summary>
    /// False when no reading has arrived from the collector for a while (it is not running, or the dashboard
    /// lost it). The list of findings is then old or empty, and a finding missing from it proves nothing.
    /// </summary>
    public bool Live { get; init; } = true;
    /// <summary>Who is using the processor and the graphics card, from the newest sample; null when it did not say.</summary>
    public Why.UseInfo? Use { get; init; }
    /// <summary>RAM in use, in percent, from the newest sample; null when unknown.</summary>
    public double? MemoryInUsePercent { get; init; }
    // The levels the "busy with nothing demanding running" findings are raised at (the defaults of rules.json).
    public double IdleGpuPercent { get; init; } = 30;
    public double IdleCpuPercent { get; init; } = 25;
    public double IdleMemoryPercent { get; init; } = 85;

    public double SecondsSinceStep => StepAt is { } at ? Math.Max(0, (Now - at).TotalSeconds) : double.MaxValue;
}

/// <summary>
/// The checks a guided fix can name. Each is a pure function of what was read: it never changes anything, and
/// it says "cannot tell yet" rather than guess. A new check is a method here and a line in <see cref="All"/>.
/// </summary>
public static class GuidedChecks
{
    /// <summary>
    /// A finding appears after its condition held for a few samples and clears a few samples after it
    /// stopped, over a ten-second window; this covers both with a little to spare.
    /// </summary>
    public const int FindingSettleSeconds = 20;
    /// <summary>How long a device must stay connected before "it stopped dropping out" can be said.</summary>
    public const int SteadySeconds = 120;
    /// <summary>The totals by program are steadied over a few seconds; a change shows in full after about this long.</summary>
    public const int UseSettleSeconds = 15;

    public static IReadOnlyDictionary<string, Func<CheckInput, CheckResult>> All { get; } = new Dictionary<string, Func<CheckInput, CheckResult>>
    {
        ["finding-cleared"] = FindingCleared,
        ["sound-output"] = SoundOutput,
        ["no-new-drop"] = NoNewDrop,
        ["power-plan"] = PowerPlanCheck,
        ["refresh-rate"] = RefreshRate,
        ["graphics-idle"] = GraphicsIdle,
        ["processor-idle"] = ProcessorIdle,
        ["memory-idle"] = MemoryIdle,
    };

    public static IReadOnlyCollection<string> Ids => (IReadOnlyCollection<string>)All.Keys;

    public static CheckResult Run(string check, CheckInput input) => All.TryGetValue(check, out var run)
        ? run(input)
        : new CheckResult(Verdict.CannotTellYet, "PcTuner has no way to check this one; go by what you see.");

    /// <summary>The finding is no longer in the list. Needs a settle time after a step, because findings are steadied.</summary>
    private static readonly CheckResult NoReadings = new(Verdict.CannotTellYet,
        "PcTuner is not getting readings from its collector right now, so it cannot tell. Go by what you see.");

    public static CheckResult FindingCleared(CheckInput c)
    {
        if (!c.Live) return NoReadings;
        bool present = c.Findings.Any(f => f.Id == c.FindingId);
        if (!present) return new CheckResult(Verdict.Fixed, "PcTuner no longer flags this.");
        int wait = (int)Math.Ceiling(FindingSettleSeconds - c.SecondsSinceStep);
        return c.StepAt is not null && wait > 0
            ? new CheckResult(Verdict.CannotTellYet, $"PcTuner needs about {wait} more seconds of readings to tell.", wait)
            : new CheckResult(Verdict.StillHappening, "PcTuner still measures it.");
    }

    /// <summary>
    /// The graphics card with nothing demanding running: what programs other than the window in front use
    /// now, against the level the finding is raised at. Read from the newest sample, so it answers within
    /// seconds of a step and does not wait for the finding itself to clear.
    /// </summary>
    public static CheckResult GraphicsIdle(CheckInput c)
    {
        if (!c.Live) return NoReadings;
        if (c.Use is not { } use) return FindingCleared(c);
        if (Settling(c) is { } wait) return wait;
        var card = Why.IdleUse.OfGraphics(use);
        if (card.Background < c.IdleGpuPercent * IdleWatch.ClearRatio)
            return new CheckResult(Verdict.Fixed, $"Programs other than the window in front now use {card.Background:0}% of the card's busiest engine. PcTuner flags it from {c.IdleGpuPercent:0}% up.");
        string engine = Why.GpuEngines.Words((Why.GpuEngineKind)card.Kind);
        var top = Why.IdleUse.OnEngine(use, card.Kind).FirstOrDefault(u => !u.Program.Name.Equals(use.Foreground, StringComparison.OrdinalIgnoreCase));
        string most = top.Program is null ? "" : $" The most is {Why.WhyCatalog.Default.ShortLabel(top.Program.Name)} at {top.Percent:0}%.";
        return new CheckResult(Verdict.StillHappening, $"Programs other than the window in front still use {card.Background:0}% of the card's {engine}.{most}");
    }

    /// <summary>The same for the processor.</summary>
    public static CheckResult ProcessorIdle(CheckInput c)
    {
        if (!c.Live) return NoReadings;
        if (c.Use is not { } use) return FindingCleared(c);
        if (Settling(c) is { } wait) return wait;
        double background = Why.IdleUse.OfProcessor(use).Background;
        if (background < c.IdleCpuPercent * IdleWatch.ClearRatio)
            return new CheckResult(Verdict.Fixed, $"Programs other than the window in front now use {background:0}% of the processor. PcTuner flags it from {c.IdleCpuPercent:0}% up.");
        var top = Why.IdleUse.OnProcessor(use).FirstOrDefault(p => !p.Name.Equals(use.Foreground, StringComparison.OrdinalIgnoreCase));
        string most = top is null ? "" : $" The most is {Why.WhyCatalog.Default.ShortLabel(top.Name)} at {top.Cpu:0}%.";
        return new CheckResult(Verdict.StillHappening, $"Programs other than the window in front still use {background:0}% of the processor.{most}");
    }

    /// <summary>RAM in use against the level the finding is raised at.</summary>
    public static CheckResult MemoryIdle(CheckInput c)
    {
        if (!c.Live) return NoReadings;
        if (c.MemoryInUsePercent is not { } used) return FindingCleared(c);
        return used < c.IdleMemoryPercent * IdleWatch.ClearRatio
            ? new CheckResult(Verdict.Fixed, $"{used:0}% of RAM is in use now. PcTuner flags it from {c.IdleMemoryPercent:0}% up.")
            : new CheckResult(Verdict.StillHappening, $"{used:0}% of RAM is still in use.");
    }

    private static CheckResult? Settling(CheckInput c)
    {
        int wait = (int)Math.Ceiling(UseSettleSeconds - c.SecondsSinceStep);
        return c.StepAt is not null && wait > 0
            ? new CheckResult(Verdict.CannotTellYet, $"PcTuner needs about {wait} more seconds of readings to tell.", wait)
            : null;
    }

    public static CheckResult PowerPlanCheck(CheckInput c) => c.Plan switch
    {
        null or PowerPlan.Unknown => new CheckResult(Verdict.CannotTellYet, "The active power plan could not be read."),
        PowerPlan.PowerSaver => new CheckResult(Verdict.StillHappening, "Windows is still using the Power saver plan."),
        var plan => new CheckResult(Verdict.Fixed, $"Windows is now using the {Words(plan.Value)} plan."),
    };

    private static string Words(PowerPlan plan) => plan switch
    {
        PowerPlan.HighPerformance => "High performance", PowerPlan.Ultimate => "Ultimate Performance", _ => plan.ToString(),
    };

    public static CheckResult RefreshRate(CheckInput c)
    {
        if (c.Displays is not { Count: > 0 } displays) return new CheckResult(Verdict.CannotTellYet, "The display's mode could not be read.");
        var below = displays.Where(d => d.MaxHz - d.CurrentHz >= c.RefreshRateMinGainHz).ToList();
        if (below.Count == 0)
            return new CheckResult(Verdict.Fixed, displays.Count == 1 ? $"The display now runs at {displays[0].CurrentHz} Hz, its top rate at this resolution." : "Every display now runs at its top rate.");
        var d = below[0];
        return new CheckResult(Verdict.StillHappening, $"{(displays.Count == 1 ? "The display" : $"Display {d.Number}")} still runs at {d.CurrentHz} Hz; {d.MaxHz} Hz is available.");
    }

    /// <summary>
    /// Sound, from one live look: is there an output device, do the services run, does the device take a
    /// silent test stream, and is anything coming out. "Fixed" means the signals are right; only ears can
    /// tell whether it is heard, and the wording says so.
    /// </summary>
    public static CheckResult SoundOutput(CheckInput c)
    {
        if (c.Sound is not { } s) return new CheckResult(Verdict.CannotTellYet, "Sound could not be looked at on this PC.");
        if (!s.Answered) return new CheckResult(Verdict.StillHappening, "Windows' audio service did not answer within a few seconds.");
        if (s.AudioService == ServiceRun.Stopped) return new CheckResult(Verdict.StillHappening, "The Windows Audio service is not running.");
        if (s.EndpointBuilder == ServiceRun.Stopped) return new CheckResult(Verdict.StillHappening, "The Windows Audio Endpoint Builder service is not running.");

        // A walk that is about the microphone is settled by the microphone being there again.
        bool microphone = c.SoundProblems.Any(p => p.Kind == c.FindingId && p.Class == "microphone");
        if (microphone)
            return s.Input is null
                ? new CheckResult(Verdict.StillHappening, "Windows has no microphone or other sound input right now.")
                : new CheckResult(Verdict.Fixed, $"Windows has a sound input again: \"{s.Input.Name}\". If the app you use still does not hear you, choose it there.");

        if (s.Output is null) return new CheckResult(Verdict.StillHappening, "Windows has no sound output device right now.");
        string device = $"\"{s.Output.Name}\"";
        switch (s.Probe?.Outcome)
        {
            case ProbeOutcome.Stalled:
                return new CheckResult(Verdict.StillHappening, $"{device} accepted a silent test stream, but its position did not move: it is listed and not playing.");
            case ProbeOutcome.Failed:
                return new CheckResult(Verdict.StillHappening, $"A silent test stream could not be opened on {device} (Windows code 0x{s.Probe.Error:X8}).");
            case ProbeOutcome.NoAnswer:
                return new CheckResult(Verdict.StillHappening, "Windows' audio service did not answer the test stream.");
            case ProbeOutcome.Busy:
                return new CheckResult(Verdict.CannotTellYet, $"Another program holds {device} for itself (exclusive mode), so PcTuner cannot test it. If you hear sound, it works.");
            case null or ProbeOutcome.NoDevice or ProbeOutcome.NotInUse:
                return new CheckResult(Verdict.CannotTellYet, $"{device} is there, but it could not be tested.");
        }
        if (s.Muted == true) return new CheckResult(Verdict.StillHappening, $"{device} takes audio, but it is muted in Windows.");
        if (s.Volume is 0) return new CheckResult(Verdict.StillHappening, $"{device} takes audio, but its volume in Windows is at zero.");
        return s.Peak > 0
            ? new CheckResult(Verdict.Fixed, $"{device} is taking audio and sound is going out to it right now. If you can hear it, this is fixed.")
            : new CheckResult(Verdict.CannotTellYet, $"{device} is taking audio, but nothing is playing at this moment. Play something and check again.");
    }

    /// <summary>A device that kept dropping out: has it stayed connected since the step?</summary>
    public static CheckResult NoNewDrop(CheckInput c)
    {
        if (!c.Live) return NoReadings;
        var problem = c.SoundProblems.Where(p => p.Kind == c.FindingId).OrderByDescending(p => p.Until ?? DateTimeOffset.MaxValue).FirstOrDefault();
        if (problem is null) return new CheckResult(Verdict.Fixed, "PcTuner no longer flags this.");
        if (c.StepAt is not { } step) return new CheckResult(Verdict.StillHappening, $"It dropped out {problem.Count} times; the last time at {(problem.Until ?? problem.Since).ToLocalTime():HH:mm:ss}.");
        // For these the watch sets the end to the time of the latest drop.
        if (problem.Until is null || problem.Until > step)
            return new CheckResult(Verdict.StillHappening, problem.Until is { } again ? $"It dropped out again at {again.ToLocalTime():HH:mm:ss}." : "It is away right now.");
        int wait = (int)Math.Ceiling(SteadySeconds - c.SecondsSinceStep);
        return wait > 0
            ? new CheckResult(Verdict.CannotTellYet, $"No drop since. PcTuner waits {SteadySeconds / 60} minutes before it calls that steady: about {wait} s to go. Use the device as usual meanwhile.", wait)
            : new CheckResult(Verdict.Fixed, $"It has stayed connected for the {SteadySeconds / 60} minutes since. If it drops again later, this walk will be offered again and remembers what was tried.");
    }
}
