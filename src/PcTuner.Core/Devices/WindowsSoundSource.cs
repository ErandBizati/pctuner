using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using PcTuner.Core.Native;
using static PcTuner.Core.Native.CoreAudioNative;

namespace PcTuner.Core.Devices;

/// <summary>
/// The device watch's ears on a real PC. Windows calls back when a sound device changes state, when a USB
/// device leaves or arrives, and when the PC sleeps, wakes or switches its display off; those cost nothing
/// until they happen. One thread of its own, at low priority, reads the level of the default output and
/// input once a second (about a tenth of a millisecond each), the two audio services every few seconds, and
/// runs the silent test stream when asked. No stream is kept open, so nothing here keeps the audio engine
/// or a device awake.
///
/// Everything that talks to the audio service happens on that one thread, because a call into a broken audio
/// service may never return: the sampling thread only ever reads <see cref="Latest"/>, and a reading that
/// stops being renewed is itself what the watch reports.
///
/// It needs no administrator rights and changes nothing.
/// </summary>
public sealed class WindowsSoundSource : ISoundSource
{
    private const int MaxQueued = 2000;

    private readonly ConcurrentQueue<RawEvent> _events = new();
    private readonly ConcurrentQueue<(bool Arrived, string Link, DateTimeOffset At)> _usb = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Dictionary<string, (string Class, string Name)> _usbKnown = [];
    private readonly Thread _thread;
    private readonly NotifyCallback _onDevice;
    private readonly PowerCallback _onPower;
    private volatile SoundReading? _latest;
    private volatile string? _unavailable;
    private volatile bool _stop, _defaultsStale = true;
    private int _probeWanted, _displayReports;
    private IntPtr _deviceHandle, _displayHandle, _sleepHandle;

    public SoundReading? Latest => _latest;
    public string? Unavailable => _unavailable;

    public WindowsSoundSource()
    {
        _onDevice = OnDevice;
        _onPower = OnPower;
        _thread = new Thread(Run) { IsBackground = true, Name = "sound", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public List<RawEvent> Drain()
    {
        var taken = new List<RawEvent>();
        while (_events.TryDequeue(out var e)) taken.Add(e);
        return taken;
    }

    public void RequestProbe()
    {
        Interlocked.Exchange(ref _probeWanted, 1);
        _wake.Set();
    }

    private void Post(RawEvent e)
    {
        // A storm of reports (a dock with a dozen devices) must not grow without end if nobody is draining.
        if (_events.Count < MaxQueued) _events.Enqueue(e);
    }

    // --- callbacks: they only note what happened and return ---

    private sealed class Listener(WindowsSoundSource owner) : IMMNotificationClient
    {
        public void OnDeviceStateChanged(string id, int state) => owner.Changed(new RawEvent(DateTimeOffset.Now, RawKind.EndpointState, id, state == StateActive));
        public void OnDeviceAdded(string id) => owner._defaultsStale = true;
        public void OnDeviceRemoved(string id) => owner.Changed(new RawEvent(DateTimeOffset.Now, RawKind.EndpointRemoved, id));
        public void OnDefaultDeviceChanged(int flow, int role, string? id)
        {
            owner._defaultsStale = true;
            owner._wake.Set();
        }
        public void OnPropertyValueChanged(string id, PropertyKey key)
        {
        }
    }

    private void Changed(RawEvent e)
    {
        Post(e);
        _defaultsStale = true;
        _wake.Set();
    }

    private int OnDevice(IntPtr handle, IntPtr context, int action, IntPtr data, int size)
    {
        try
        {
            // CM_NOTIFY_EVENT_DATA: the filter type and a reserved word, the class, then the device's path.
            if (action is not (InterfaceArrival or InterfaceRemoval) || data == IntPtr.Zero || size < 26) return 0;
            int chars = Math.Min((size - 24) / 2, 1024);
            string link = (Marshal.PtrToStringUni(data + 24, chars) ?? "").TrimEnd('\0');
            int end = link.IndexOf('\0');
            if (end >= 0) link = link[..end];
            if (_usb.Count < MaxQueued) _usb.Enqueue((action == InterfaceArrival, link, DateTimeOffset.Now));
            _wake.Set();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Nothing may escape into Windows' own thread.
        }
        return 0;
    }

    private int OnPower(IntPtr context, int type, IntPtr setting)
    {
        try
        {
            var now = DateTimeOffset.Now;
            if (type == PowerSettingChange && setting != IntPtr.Zero)
            {
                // POWERBROADCAST_SETTING: the setting's id, the length, then the value. Windows reports the
                // current state once on registering; that first report is not a change.
                int state = Marshal.ReadInt32(setting + 20);
                if (Interlocked.Increment(ref _displayReports) > 1) Post(new RawEvent(now, state == 0 ? RawKind.DisplayOff : RawKind.DisplayOn));
            }
            else if (type == Suspend) Post(new RawEvent(now, RawKind.Suspend));
            else if (type is ResumeSuspend or ResumeAutomatic) Post(new RawEvent(now, RawKind.Resume));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
        return 0;
    }

    // --- the thread ---

    private void Run()
    {
        SoundReader? reader = null;
        Listener? listener = null;
        try
        {
            RegisterDevices();
            try
            {
                reader = new SoundReader();
                listener = new Listener(this);
                int hr = reader.Enumerator.RegisterEndpointNotificationCallback(listener);
                if (hr != 0) Log.Warn($"sound: Windows would not report device changes (0x{hr:X8}); only the once-a-second reading is used");
            }
            catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                _unavailable = "Windows' sound interface could not be opened on this PC.";
                Log.Warn($"sound: the sound interface could not be opened ({e.GetType().Name} 0x{e.HResult:X8}); sound is not watched");
                reader = null;
            }

            EndpointRef? output = null, input = null;
            (bool Muted, float Volume)? volume = null;
            var services = (Audio: ServiceRun.Unknown, Builder: ServiceRun.Unknown);
            StreamProbe? probe = null;
            for (int loop = 0; !_stop; loop++)
            {
                DescribeUsb();
                if (reader is not null)
                {
                    try
                    {
                        if (_defaultsStale || loop % 10 == 0)
                        {
                            _defaultsStale = false;
                            var nowOut = reader.Default(Render, out bool noOut);
                            if (nowOut is not null || noOut) output = Replaced(reader, output, nowOut);
                            var nowIn = reader.Default(Capture, out bool noIn);
                            if (nowIn is not null || noIn) input = Replaced(reader, input, nowIn);
                        }
                        if (loop % 5 == 0)
                        {
                            services = reader.Services();
                            volume = output is null ? null : reader.Volume(output.Id);
                        }
                        float? outPeak = output is null ? null : reader.Peak(output.Id);
                        float? inPeak = input is null ? null : reader.Peak(input.Id);
                        if (Interlocked.Exchange(ref _probeWanted, 0) == 1)
                            probe = reader.Probe(output?.Id, onlyIfInUse: true, () => DateTimeOffset.Now);
                        WatchSession();

                        _latest = new SoundReading
                        {
                            At = DateTimeOffset.Now, Output = output, Input = input, OutputPeak = outPeak, InputPeak = inPeak,
                            OutputMuted = volume?.Muted, OutputVolume = volume?.Volume,
                            AudioService = services.Audio, EndpointBuilder = services.Builder, Probe = probe,
                        };
                    }
                    catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
                    {
                        // The audio service restarting takes every interface with it; the next round starts afresh.
                        _defaultsStale = true;
                    }
                }
                _wake.WaitOne(1000);
                // A burst of reports wakes the thread at once; it still reads at most about once a second.
                if (!_stop) Thread.Sleep(50);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _unavailable ??= "The sound and device watch stopped after an error.";
            Log.Error("sound: the watch thread stopped", e);
        }
        finally
        {
            try
            {
                if (reader is not null && listener is not null) reader.Enumerator.UnregisterEndpointNotificationCallback(listener);
                reader?.Dispose();
            }
            catch (Exception e) when (e is COMException or InvalidCastException or InvalidComObjectException)
            {
            }
        }
    }

    /// <summary>
    /// The default device is another one than a moment ago. Windows should have reported it if the old one
    /// left, but that report has never been seen arriving on a real PC, so the watch does not depend on it:
    /// the old device is asked for directly, and if Windows no longer lists it as usable that is noted as if
    /// it had been reported. Without this a device that drops out while Windows has another to fall back on
    /// would be taken for someone choosing a different device.
    /// </summary>
    private EndpointRef? Replaced(SoundReader reader, EndpointRef? before, EndpointRef? now)
    {
        if (before is not null && before.Id != now?.Id && reader.Usable(before.Id) == false)
            Post(new RawEvent(DateTimeOffset.Now, RawKind.EndpointState, before.Id, Active: false));
        return now;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private int _remote = -1;

    /// <summary>Notes the session moving to or from a remote screen, which swaps its sound devices. One cheap read a round.</summary>
    private void WatchSession()
    {
        int remote = GetSystemMetrics(0x1000) != 0 ? 1 : 0; // SM_REMOTESESSION
        if (_remote >= 0 && remote != _remote)
        {
            Post(new RawEvent(DateTimeOffset.Now, RawKind.Session));
            _defaultsStale = true;
        }
        _remote = remote;
    }

    private void RegisterDevices()
    {
        var filter = new NotifyFilter { Size = 416, Flags = 0, FilterType = 0, ClassGuid = UsbDevice };
        int result = CM_Register_Notification(ref filter, IntPtr.Zero, _onDevice, out _deviceHandle);
        if (result != 0) Log.Warn($"devices: Windows would not report USB devices arriving and leaving (code {result})");
        else
        {
            // So that a device that leaves is known by its kind: Windows forgets what it was once it is gone.
            foreach (string path in UsbDevices.Present()) _usbKnown[path] = UsbDevices.Describe(path);
        }

        var recipient = new NotifySubscribe { Callback = Marshal.GetFunctionPointerForDelegate(_onPower), Context = IntPtr.Zero };
        var display = ConsoleDisplayState;
        if (PowerSettingRegisterNotification(ref display, NotifyCallbackFlag, ref recipient, out _displayHandle) != 0) _displayHandle = IntPtr.Zero;
        if (PowerRegisterSuspendResumeNotification(NotifyCallbackFlag, ref recipient, out _sleepHandle) != 0) _sleepHandle = IntPtr.Zero;
    }

    private void DescribeUsb()
    {
        while (_usb.TryDequeue(out var seen))
        {
            string path = UsbDevices.InstancePath(seen.Link);
            if (path.Length == 0) continue;
            (string Class, string Name) what;
            if (seen.Arrived || !_usbKnown.TryGetValue(path, out what))
            {
                what = UsbDevices.Describe(path);
                if (_usbKnown.Count > 400) _usbKnown.Clear();
                if (seen.Arrived || what.Name.Length > 0) _usbKnown[path] = what;
            }
            Post(new RawEvent(seen.At, seen.Arrived ? RawKind.UsbArrived : RawKind.UsbRemoved, path, Class: what.Class, Name: what.Name));
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        // Never from inside its own callback, and never waited on for long: a stuck audio call must not hold up an exit.
        if (_deviceHandle != IntPtr.Zero) CM_Unregister_Notification(_deviceHandle);
        if (_displayHandle != IntPtr.Zero) PowerSettingUnregisterNotification(_displayHandle);
        if (_sleepHandle != IntPtr.Zero) PowerUnregisterSuspendResumeNotification(_sleepHandle);
        _deviceHandle = _displayHandle = _sleepHandle = IntPtr.Zero;
        _thread.Join(1500);
        GC.KeepAlive(_onDevice);
        GC.KeepAlive(_onPower);
    }
}
