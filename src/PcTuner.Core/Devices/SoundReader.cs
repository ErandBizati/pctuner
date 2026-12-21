using System.Runtime.InteropServices;
using PcTuner.Core.Native;
using static PcTuner.Core.Native.CoreAudioNative;

namespace PcTuner.Core.Devices;

/// <summary>
/// Reads sound facts from Windows: the default devices, a level, whether the audio services run, and on
/// request one short silent test stream. It changes nothing: no volume, no default device, no service.
/// Every call can block for as long as Windows' audio service does, so it is used from a thread that may be
/// abandoned, never from the sampling thread or the dashboard's own.
/// </summary>
public sealed class SoundReader : IDisposable
{
    private readonly IMMDeviceEnumerator _enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumerator();
    private readonly Dictionary<string, IAudioMeterInformation> _meters = [];
    private IntPtr _manager, _audioService, _builderService;

    internal IMMDeviceEnumerator Enumerator => _enumerator;

    /// <summary>The default device of that direction; null with <paramref name="none"/> set when Windows has none.</summary>
    /// <param name="none">True when Windows said there is no such device, false when the question itself failed.</param>
    public EndpointRef? Default(int flow, out bool none)
    {
        int hr = _enumerator.GetDefaultAudioEndpoint(flow, CoreAudioNative.Console, out var device);
        none = hr == NotFound;
        if (hr != 0 || device is null) return null;
        try
        {
            if (device.GetId(out string? id) != 0 || id is null) return null;
            string name = "", bus = "";
            int form = -1;
            if (device.OpenPropertyStore(0, out var store) == 0 && store is not null)
            {
                name = Text(store, PropertyKey.FriendlyName);
                bus = Text(store, PropertyKey.Enumerator);
                var key = PropertyKey.FormFactor;
                if (store.GetValue(ref key, out var value) == 0)
                {
                    if (value.Type == 19) form = (int)value.Value; // VT_UI4
                    PropVariantClear(ref value);
                }
                Marshal.ReleaseComObject(store);
            }
            return new EndpointRef(id, name, Kind(form, bus, flow));
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    private static string Text(IPropertyStore store, PropertyKey key)
    {
        if (store.GetValue(ref key, out var value) != 0) return "";
        string text = value.Type == 31 ? Marshal.PtrToStringUni(value.Value) ?? "" : ""; // VT_LPWSTR
        PropVariantClear(ref value);
        return text;
    }

    /// <summary>A description that names no product: "USB speakers", "display audio", "microphone".</summary>
    public static string Kind(int formFactor, string bus, int flow)
    {
        string what = formFactor switch
        {
            1 => "speakers", 2 => "line connection", 3 => "headphones", 4 => "microphone", 5 => "headset", 6 => "handset",
            7 or 8 => "digital connection", 9 => "display audio", _ => flow == Render ? "sound output" : "sound input",
        };
        // The bus the device sits on. A maker's own driver names its own bus ("SOMEMAKERUSB"), so this looks for the word.
        string on = bus.ToUpperInvariant();
        string where = on.Contains("USB") ? "USB " : on.StartsWith("BTH", StringComparison.Ordinal) ? "Bluetooth " : on is "ROOT" or "SWD" ? "virtual " : "";
        return formFactor == 9 ? what : where + what;
    }

    /// <summary>The peak level on that device since the last read; null when it cannot be read.</summary>
    public float? Peak(string id)
    {
        if (!_meters.TryGetValue(id, out var meter))
        {
            if (_meters.Count > 4) ForgetMeters();
            if (Activate<IAudioMeterInformation>(id) is not { } made) return null;
            _meters[id] = meter = made;
        }
        if (meter.GetPeakValue(out float peak) == 0 && float.IsFinite(peak)) return peak;
        Marshal.ReleaseComObject(meter);
        _meters.Remove(id);
        return null;
    }

    private void ForgetMeters()
    {
        foreach (var meter in _meters.Values) Marshal.ReleaseComObject(meter);
        _meters.Clear();
    }

    public (bool Muted, float Volume)? Volume(string id)
    {
        if (Activate<IAudioEndpointVolume>(id) is not { } volume) return null;
        try
        {
            return volume.GetMute(out bool muted) == 0 && volume.GetMasterVolumeLevelScalar(out float level) == 0 ? (muted, level) : null;
        }
        finally
        {
            Marshal.ReleaseComObject(volume);
        }
    }

    /// <summary>
    /// Whether Windows still lists that device as usable: false when it is unplugged, disabled or gone, null
    /// when the question itself failed. This is what the watch falls back on when Windows' own report of a
    /// device leaving does not arrive.
    /// </summary>
    public bool? Usable(string id)
    {
        int hr = _enumerator.GetDevice(id, out var device);
        if (hr == NotFound) return false;
        if (hr != 0 || device is null) return null;
        try
        {
            return device.GetState(out int state) == 0 ? state == StateActive : null;
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    private T? Activate<T>(string id) where T : class
    {
        if (_enumerator.GetDevice(id, out var device) != 0 || device is null) return null;
        try
        {
            var iid = typeof(T).GUID;
            if (device.Activate(ref iid, All, IntPtr.Zero, out object? made) != 0 || made is null) return null;
            if (made is T wanted) return wanted;
            Marshal.ReleaseComObject(made);
            return null;
        }
        finally
        {
            Marshal.ReleaseComObject(device);
        }
    }

    /// <summary>How many other programs have a stream running on that device right now.</summary>
    public int OtherSessions(string id)
    {
        if (Activate<IAudioSessionManager2>(id) is not { } manager) return 0;
        int active = 0;
        try
        {
            if (manager.GetSessionEnumerator(out var sessions) != 0 || sessions is null) return 0;
            sessions.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) != 0 || session is null) continue;
                if (session.GetState(out int state) == 0 && state == 1 && session.GetProcessId(out uint pid) == 0 && pid != Environment.ProcessId) active++;
                Marshal.ReleaseComObject(session);
            }
            Marshal.ReleaseComObject(sessions);
        }
        finally
        {
            Marshal.ReleaseComObject(manager);
        }
        return active;
    }

    /// <summary>
    /// Opens a shared stream of silence on the device for a fraction of a second and looks whether the
    /// device's position moves. Shared mode at the device's own format: nothing is reconfigured, nothing is
    /// heard, and other programs' sound is not interrupted.
    /// </summary>
    /// <param name="onlyIfInUse">Leave an idle device alone, so that the check never wakes one.</param>
    /// <param name="waitMs">
    /// The longest the position is given to move. The wait ends as soon as it has moved (on a device that is
    /// already playing, at the first look after 50 ms), so a generous limit costs nothing on a healthy device
    /// and keeps one that is merely slow to start from being called stalled.
    /// </param>
    public StreamProbe Probe(string? id, bool onlyIfInUse, Func<DateTimeOffset> clock, int waitMs = 1000)
    {
        if (id is null) return new StreamProbe(clock(), ProbeOutcome.NoDevice);
        int others = OtherSessions(id);
        if (onlyIfInUse && others == 0) return new StreamProbe(clock(), ProbeOutcome.NotInUse);
        if (Activate<IAudioClient>(id) is not { } client) return new StreamProbe(clock(), ProbeOutcome.Failed, OtherSessions: others);

        IntPtr format = IntPtr.Zero;
        object? render = null, clockService = null;
        try
        {
            int hr = client.GetMixFormat(out format);
            if (hr == 0) hr = client.Initialize(0, 0, 2_000_000, 0, format, IntPtr.Zero); // shared, 200 ms
            if (hr == DeviceInUse) return new StreamProbe(clock(), ProbeOutcome.Busy, hr, OtherSessions: others);
            if (hr != 0) return new StreamProbe(clock(), ProbeOutcome.Failed, hr, OtherSessions: others);

            var renderId = typeof(IAudioRenderClient).GUID;
            var clockId = typeof(IAudioClock).GUID;
            hr = client.GetBufferSize(out uint frames);
            if (hr == 0) hr = client.GetService(ref renderId, out render);
            if (hr == 0) hr = client.GetService(ref clockId, out clockService);
            if (hr != 0 || render is not IAudioRenderClient renderer || clockService is not IAudioClock position)
                return new StreamProbe(clock(), ProbeOutcome.Failed, hr, OtherSessions: others);

            hr = renderer.GetBuffer(frames, out _);
            if (hr == 0) hr = renderer.ReleaseBuffer(frames, BufferSilent);
            ulong frequency = 0;
            if (hr == 0) hr = position.GetFrequency(out frequency);
            if (hr == 0) hr = client.Start();
            if (hr != 0) return new StreamProbe(clock(), ProbeOutcome.Failed, hr, OtherSessions: others);

            double ms = 0;
            for (int i = 0; i < Math.Max(1, waitMs / 50) && ms <= 0; i++)
            {
                Thread.Sleep(50);
                if (position.GetPosition(out ulong at, out _) == 0 && frequency > 0) ms = at * 1000.0 / frequency;
            }
            client.Stop();
            return new StreamProbe(clock(), ms > 0 ? ProbeOutcome.Flowing : ProbeOutcome.Stalled, 0, ms, others);
        }
        finally
        {
            if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            if (render is not null) Marshal.ReleaseComObject(render);
            if (clockService is not null) Marshal.ReleaseComObject(clockService);
            Marshal.ReleaseComObject(client);
        }
    }

    /// <summary>Whether the two Windows audio services are running. Asks for the right to read their state and nothing more.</summary>
    public (ServiceRun Audio, ServiceRun Builder) Services()
    {
        if (_manager == IntPtr.Zero) _manager = OpenSCManager(null, null, ScManagerConnect);
        if (_manager == IntPtr.Zero) return (ServiceRun.Unknown, ServiceRun.Unknown);
        if (_audioService == IntPtr.Zero) _audioService = OpenService(_manager, "Audiosrv", ServiceQueryStatus);
        if (_builderService == IntPtr.Zero) _builderService = OpenService(_manager, "AudioEndpointBuilder", ServiceQueryStatus);
        return (State(_audioService), State(_builderService));

        static ServiceRun State(IntPtr service)
        {
            var status = new ServiceStatus();
            if (service == IntPtr.Zero || !QueryServiceStatus(service, ref status)) return ServiceRun.Unknown;
            // Starting and stopping are on the way somewhere; only a service that is plainly stopped counts.
            return status.State == ServiceRunning ? ServiceRun.Running : status.State == 1 ? ServiceRun.Stopped : ServiceRun.Unknown;
        }
    }

    public void Dispose()
    {
        ForgetMeters();
        if (_audioService != IntPtr.Zero) CloseServiceHandle(_audioService);
        if (_builderService != IntPtr.Zero) CloseServiceHandle(_builderService);
        if (_manager != IntPtr.Zero) CloseServiceHandle(_manager);
        _audioService = _builderService = _manager = IntPtr.Zero;
        Marshal.ReleaseComObject(_enumerator);
    }
}
