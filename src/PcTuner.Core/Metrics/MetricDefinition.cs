namespace PcTuner.Core.Metrics;

/// <summary>What can be recorded about a program. The text after the last colon of "app:chrome.exe:private".</summary>
public enum ProgramMeasure
{
    Cpu,
    Gpu,
    Private,
    WorkingSet,
    Vram,
    Handles,
    Read,
    Write,
    Faults,
    Processes,
}

/// <summary>
/// One metric: how it is described on screen, and how to read it out of a snapshot. Made only by
/// <see cref="MetricCatalog"/>, so an id that reached here has already been checked.
/// </summary>
public sealed class MetricDefinition
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Unit { get; init; }
    public required string Group { get; init; }
    public required string About { get; init; }
    public required string Keywords { get; init; }

    /// <summary>The value in a snapshot, or null when the snapshot does not have it (no sensor, program not running).</summary>
    public required Func<Snapshot, double?> Read { get; init; }

    /// <summary>The file name ("chrome.exe") for a program metric; null for a system metric.</summary>
    public string? Program { get; init; }
    public ProgramMeasure Measure { get; init; }

    /// <summary>The wire form, with the newest value. A value that is not a number is sent as "none".</summary>
    public MetricInfo ToInfo(double? latest) => new()
    {
        Id = Id, Name = Name, Unit = Unit, Group = Group, About = About, Keywords = Keywords,
        Latest = latest is { } value && double.IsFinite(value) ? value : null,
    };
}
