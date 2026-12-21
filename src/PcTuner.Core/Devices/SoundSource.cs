namespace PcTuner.Core.Devices;

/// <summary>One sound endpoint as Windows lists it.</summary>
/// <param name="Id">Windows' identifier for it. Never kept or logged; see <see cref="DeviceKey"/>.</param>
/// <param name="Name">Its name, for the screen only.</param>
/// <param name="Kind">A generic description, e.g. "USB speakers" or "display audio".</param>
public sealed record EndpointRef(string Id, string Name, string Kind)
{
    public string Key => DeviceKey.Of(Id);
}

public enum ServiceRun
{
    Unknown,
    Running,
    Stopped,
}

public enum ProbeOutcome
{
    /// <summary>The device took the silent test stream and its position moved: sound can flow.</summary>
    Flowing,
    /// <summary>The stream was accepted and started, and the position did not move.</summary>
    Stalled,
    /// <summary>Another program holds the device for itself (exclusive mode), so nothing can be told.</summary>
    Busy,
    /// <summary>No other program was playing, so the device was left alone.</summary>
    NotInUse,
    /// <summary>The stream could not be opened or started; <see cref="StreamProbe.Error"/> has Windows' code.</summary>
    Failed,
    /// <summary>The audio service did not answer in time.</summary>
    NoAnswer,
    /// <summary>There is no output device to try.</summary>
    NoDevice,
}

/// <summary>The result of one short silent test stream on the default output.</summary>
public sealed record StreamProbe(DateTimeOffset At, ProbeOutcome Outcome, int Error = 0, double PositionMs = 0, int OtherSessions = 0);

/// <summary>What the sound source read most recently. Made new each time, so a reader always sees a whole one.</summary>
public sealed record SoundReading
{
    public DateTimeOffset At { get; init; }
    public EndpointRef? Output { get; init; }
    public EndpointRef? Input { get; init; }
    /// <summary>The peak level on the default output since the last read, 0 to 1; null when it could not be read.</summary>
    public float? OutputPeak { get; init; }
    public float? InputPeak { get; init; }
    public bool? OutputMuted { get; init; }
    public float? OutputVolume { get; init; }
    public ServiceRun AudioService { get; init; }
    public ServiceRun EndpointBuilder { get; init; }
    /// <summary>The latest finished test stream, or null when none has run.</summary>
    public StreamProbe? Probe { get; init; }
}

public enum RawKind
{
    /// <summary>A sound endpoint changed state; <see cref="RawEvent.Active"/> says whether it can be used now.</summary>
    EndpointState,
    EndpointRemoved,
    UsbArrived,
    UsbRemoved,
    Suspend,
    Resume,
    DisplayOff,
    DisplayOn,
    /// <summary>The session moved between the PC's own screen and a remote one, which swaps its sound devices.</summary>
    Session,
}

/// <summary>Something Windows told the watch, with the time it was told.</summary>
/// <param name="Id">The endpoint's identifier, or for USB the device's instance path.</param>
/// <param name="Class">For USB: the generic class, e.g. "USB audio device".</param>
/// <param name="Name">For USB: the device's name when Windows gave one. For the screen only.</param>
public sealed record RawEvent(DateTimeOffset At, RawKind Kind, string Id = "", bool Active = false, string Class = "", string Name = "");

/// <summary>
/// Where the device watch gets its signals. The real one talks to Windows on a thread of its own; tests use
/// a fake. Nothing here changes anything on the PC.
/// </summary>
public interface ISoundSource : IDisposable
{
    /// <summary>The latest reading, or null before the first.</summary>
    SoundReading? Latest { get; }
    /// <summary>Takes what Windows has reported since the last call, oldest first.</summary>
    List<RawEvent> Drain();
    /// <summary>Asks for one short silent test stream on the default output. The result arrives in a later reading.</summary>
    void RequestProbe();
    /// <summary>Why sound cannot be watched, or null while it can.</summary>
    string? Unavailable { get; }
}
