namespace PcTuner.Core.Analysis;

/// <param name="Number">1 for the first attached display, 2 for the second, and so on.</param>
/// <param name="MaxHz">Highest refresh rate offered at the resolution currently in use.</param>
public readonly record struct DisplayMode(int Number, int Width, int Height, int CurrentHz, int MaxHz);

public enum PowerPlan
{
    Unknown,
    PowerSaver,
    Balanced,
    HighPerformance,
    Ultimate,
}

/// <summary>
/// Facts that come from the logged-in user's desktop session rather than from counters. They sit behind an
/// interface because a real Windows service runs in session 0 and cannot see the foreground window or the
/// display; when the collector becomes one, the UI will have to supply these instead.
/// </summary>
public interface IEnvironmentProbe
{
    /// <summary>Process that owns the foreground window, or 0.</summary>
    int ForegroundPid { get; }

    /// <summary>Every attached display's mode and the highest refresh rate it offers at that resolution.</summary>
    IReadOnlyList<DisplayMode> GetDisplayModes();

    PowerPlan GetPowerPlan();

    /// <summary>Whether the process's program file is on a spinning disk. Null when it cannot be determined.</summary>
    bool? IsOnHardDisk(int pid);
}

/// <summary>The slow-changing facts, cached by the analyzer between refreshes.</summary>
public sealed class EnvironmentFacts
{
    public IReadOnlyList<DisplayMode> Displays { get; set; } = [];
    public PowerPlan PowerPlan { get; set; }
    /// <summary>Faults seen in the last day, most serious first.</summary>
    public List<Health.HealthIssue> Problems { get; set; } = [];
    public bool? PrimaryOnHardDisk { get; set; }
    /// <summary>What the device watch flags right now. Empty when there is nothing, or no watch.</summary>
    public IReadOnlyList<Devices.SoundProblem> Sound { get; set; } = [];
}
