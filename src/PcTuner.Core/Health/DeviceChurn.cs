namespace PcTuner.Core.Health;

/// <summary>
/// Notices a device that keeps dropping out and coming back: a loose cable, a tired port, a hub that cannot
/// keep up. Windows writes a line each time a device is started, and one that is started four times in ten
/// minutes was gone three times in between. Only the device setup log has this; the System log says nothing
/// about a device that reconnects cleanly (research note gapfill_remaining_faults.md, sections 4 and 8).
/// </summary>
public sealed class DeviceChurn
{
    public const int StartsNeeded = 4;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private const int MaxDevices = 200;

    private readonly Dictionary<string, List<DateTimeOffset>> _starts = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Takes one event from the device setup log; returns a sighting when a device has just reconnected once too often.</summary>
    public Sighting? Add(LoggedEvent e, Func<string, string?>? deviceName = null)
    {
        if (e is not { Provider: "Microsoft-Windows-Kernel-PnP", Id: 410 }) return null; // 410: "device was started"
        string device = e.Has("DeviceInstanceId") ? e.Named("DeviceInstanceId") : e[0];
        // Devices that are software (virtual cameras, drives and adapters) are made and removed by programs
        // as they go about their work. Nothing is plugged in, so nothing is loose.
        if (device.Length == 0 || device.StartsWith(@"SWD\", StringComparison.OrdinalIgnoreCase) || device.StartsWith(@"ROOT\", StringComparison.OrdinalIgnoreCase)) return null;

        if (!_starts.TryGetValue(device, out var starts))
        {
            if (_starts.Count >= MaxDevices)
                foreach (string quiet in _starts.Where(x => e.At - x.Value[^1] > Window).Select(x => x.Key).ToList()) _starts.Remove(quiet);
            if (_starts.Count >= MaxDevices) return null; // hundreds of devices all starting at once is a boot, not a fault
            _starts[device] = starts = [];
        }
        starts.Add(e.At);
        starts.RemoveAll(t => (e.At - t).Duration() > Window);
        if (starts.Count < StartsNeeded) return null;

        int times = starts.Count;
        double minutes = Math.Max(1, (starts.Max() - starts.Min()).TotalMinutes);
        starts.Clear(); // said once per run of reconnects; it takes four more to say it again

        string[] parts = device.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        string name = deviceName?.Invoke(device) is { Length: > 0 } known ? known : parts.Length >= 2 ? $@"{parts[0]}\{parts[1]}" : device;
        return new Sighting($"device-reconnect:{device}", Severity.Info, $"\"{name}\" keeps reconnecting",
            $"Windows started it {times} times within {minutes:0} minutes, which means it dropped out in between.",
            "Try another port and another cable, and take any hub out of the way. Makers of mice and headsets suggest switching off USB selective suspend for this; Microsoft recommends leaving it on, so try that last.",
            "device setup log", e.At);
    }
}
