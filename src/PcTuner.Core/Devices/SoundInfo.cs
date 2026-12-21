using System.Security.Cryptography;
using System.Text;

namespace PcTuner.Core.Devices;

/// <summary>
/// What the device watch knows about sound and about devices that drop out, as the dashboard gets it.
/// Sent when it changes and every few samples. Device names are in here because the screen shows them; the
/// journal on disk and the logs hold only a kind and a short key (see <see cref="DeviceKey"/>).
/// </summary>
public sealed class SoundInfo
{
    /// <summary>False when sound could not be watched at all on this PC; <see cref="Unavailable"/> says why.</summary>
    public bool Watching { get; set; }
    public string Unavailable { get; set; } = "";
    /// <summary>The default output as Windows names it, or "" when there is none.</summary>
    public string Output { get; set; } = "";
    public string OutputKind { get; set; } = "";
    public string Input { get; set; } = "";
    public string InputKind { get; set; } = "";
    /// <summary>Sound was coming out of the default output within the last few seconds.</summary>
    public bool Playing { get; set; }
    /// <summary>What is wrong now, or was within the hold time. Each one is a finding.</summary>
    public List<SoundProblem> Problems { get; set; } = [];
    /// <summary>The newest journal entries, newest first.</summary>
    public List<DeviceEntry> Recent { get; set; } = [];
    /// <summary>How many entries the journal holds.</summary>
    public int Kept { get; set; }
}

/// <summary>One thing the device watch flags. <see cref="Kind"/> is the id of the finding it becomes.</summary>
public sealed class SoundProblem
{
    public string Kind { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    /// <summary>When it ended; null while it is still the case.</summary>
    public DateTimeOffset? Until { get; set; }
    /// <summary>The device's name for the screen, or a generic description when the name is not known.</summary>
    public string Device { get; set; } = "";
    public string DeviceKey { get; set; } = "";
    /// <summary>"sound output", "microphone", "USB audio device": never a name.</summary>
    public string Class { get; set; } = "";
    /// <summary>Sound was playing (or the microphone was in use) when it happened.</summary>
    public bool InUse { get; set; }
    public int Count { get; set; }
    public double Seconds { get; set; }
    /// <summary>A measurement stands behind it. False for a sign that could not be checked.</summary>
    public bool Confirmed { get; set; }
    /// <summary>For a stall that ended: a later test stream moved again. False when it ended without one (it could not be tested again).</summary>
    public bool Flowed { get; set; }
    /// <summary>What was measured, in a sentence, without a device name.</summary>
    public string Detail { get; set; } = "";
}

public enum DeviceEventKind
{
    /// <summary>The default sound output stopped being available.</summary>
    OutputLost,
    OutputBack,
    InputLost,
    InputBack,
    /// <summary>The default output changed while the old one was still there: someone chose another.</summary>
    DefaultChanged,
    UsbRemoved,
    UsbReturned,
    /// <summary>The Windows audio engine process (audiodg.exe) ended or was replaced.</summary>
    EngineEnded,
    ServiceStopped,
    ServiceBack,
    /// <summary>A silent test stream was accepted and its position did not move.</summary>
    OutputStalled,
    OutputFlowing,
    /// <summary>A sign of trouble that could not be checked: the test stream could not be opened, or nothing answered.</summary>
    OutputUnsure,
    /// <summary>The PC went to sleep or woke, or the display switched off or on. Kept so drops can be placed against it.</summary>
    Power,
}

/// <summary>One line of the device journal. It holds no device name: a kind, a class and a short key.</summary>
public sealed class DeviceEntry
{
    public DateTimeOffset At { get; set; }
    public DeviceEventKind Kind { get; set; }
    /// <summary>A short key that is the same every time for the same device (see <see cref="DeviceKey"/>).</summary>
    public string Device { get; set; } = "";
    /// <summary>"sound output", "USB audio device", "USB input device": the kind of thing, never its name.</summary>
    public string Class { get; set; } = "";
    /// <summary>Sound was coming out when it happened.</summary>
    public bool Playing { get; set; }
    /// <summary>The game or heavy app that was running, as a file name; "" for none.</summary>
    public string App { get; set; } = "";
    /// <summary>Why it is not counted: "start", "resume", "display" or "session". "" when it counts.</summary>
    public string Quiet { get; set; } = "";
    /// <summary>For a return: how long the device was away.</summary>
    public double Seconds { get; set; }
    public string Detail { get; set; } = "";
    /// <summary>
    /// The signals of the minutes before, ten seconds a line, kept with the entries that may mark a real
    /// failure so that the next one leaves evidence. Empty otherwise.
    /// </summary>
    public List<string> Signals { get; set; } = [];
    /// <summary>The device's name, filled in only on the copy sent to the dashboard when it is known. Never saved.</summary>
    public string Name { get; set; } = "";
}

/// <summary>Keys and generic descriptions for devices, so that nothing kept or logged carries a name.</summary>
public static class DeviceKey
{
    /// <summary>Six hex digits of a hash of the device's identifier: the same for the same device, and it names nothing.</summary>
    public static string Of(string identifier) =>
        identifier.Length == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identifier.ToUpperInvariant())))[..6].ToLowerInvariant();

    /// <summary>How a device is written in a log: its kind and its key, e.g. "USB speakers 3fa2c1".</summary>
    public static string ForLog(string kind, string key) => $"{(kind.Length > 0 ? kind : "device")} {key}".Trim();
}
