using System.Globalization;
using PcTuner.Core.Analysis;

namespace PcTuner.Core.Devices;

/// <summary>
/// Watches sound and the devices that drop out, from what Windows reports as it happens (a sound device
/// changing state, a USB device leaving and arriving, sleep and wake) and one cheap reading a second (the
/// level on the default output, whether the audio service runs). It decides what is worth a journal line
/// and what is worth a finding. It never changes anything, and it holds no opinion on what was played.
///
/// What it can and cannot tell is written down in docs/design/device-watch.md. In short: a device that goes
/// away, a service that stops and the audio engine process ending are facts. "The device is still listed but
/// sound has stopped" cannot be read from Windows directly; the watch only notices signs of it (sound that
/// goes exactly silent, a level that stops changing, an audio service that does not answer) and then asks
/// for one short silent test stream to see whether the device still takes audio.
///
/// Called once a second from the sampling thread; everything slow happens in the source, on its own thread.
/// </summary>
public sealed class DeviceWatch
{
    public const string LostId = "sound-device-lost";
    public const string FlappingId = "sound-device-flapping";
    public const string EngineId = "sound-engine-stopped";
    public const string StalledId = "sound-output-stalled";
    public const string ReconnectingId = "device-reconnecting";

    /// <summary>
    /// How long a report waits before it is judged. A notice that the PC is going to sleep or that the
    /// display switched off can arrive a moment after the device changes it causes.
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan QuietLead = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FellBackWithin = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan StalledRecheck = TimeSpan.FromSeconds(30);
    private const int BoxSeconds = 180;
    private const int MaxNames = 200;
    private const string EngineProcess = "audiodg.exe";
    private const string AudioClass = "USB audio device";

    private sealed class Lane(bool output)
    {
        public readonly bool Output = output;
        public EndpointRef? Ref;
        public EndpointRef? Away;
        public DateTimeOffset AwaySince;
        public EndpointRef? Before;
        public DateTimeOffset ChangedAt;
        public DateTimeOffset LastUse = DateTimeOffset.MinValue;
        public string Class => Output ? "sound output" : "microphone";
    }

    private sealed record Pending(
        DateTimeOffset At, DeviceEventKind Kind, string Key, string Class, bool InUse, double Seconds = 0, string Detail = "",
        List<string>? Signals = null, bool Certain = true);

    private readonly record struct Box(float Out, float In);

    private readonly RuleSettings _settings;
    private readonly ISoundSource? _source;
    private readonly Lane _out = new(true), _in = new(false);
    private readonly Dictionary<string, (bool Active, DateTimeOffset At)> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _returned = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset At, string Class)> _usbGone = [];
    private readonly Dictionary<string, string> _names = [];
    private readonly List<(DateTimeOffset From, DateTimeOffset To, string Why)> _quiet = [];
    private readonly List<Pending> _pending = [];
    private readonly List<SoundProblem> _problems = [];
    private readonly Box[] _box = new Box[BoxSeconds];
    private readonly Queue<bool> _recentSound = new();
    private int _boxAt, _boxCount;
    private bool _started;
    private DateTimeOffset _lastTick;

    private (int Pid, long Created)? _engine;
    private DateTimeOffset? _serviceStoppedSince;
    private bool _serviceReported;

    private DateTimeOffset _lastReadingAt;
    private int _staleTicks, _zeroRun, _soundBefore, _sameRun, _unreadRun;
    private float _lastPeak = -1;
    private bool _staleReported;
    private DateTimeOffset _probeAsked = DateTimeOffset.MinValue, _probeSeen = DateTimeOffset.MinValue;
    private string _probeWhy = "";
    private int _reportedVersion = -1, _journalVersion = -1;
    private SoundInfo _current = new();

    public DeviceJournal Journal { get; }

    /// <summary>Grows whenever what the dashboard should show has changed.</summary>
    public int Version { get; private set; }

    public DeviceWatch(RuleSettings settings, DeviceJournal journal, ISoundSource? source)
    {
        _settings = settings;
        Journal = journal;
        _source = source;
    }

    /// <summary>What is flagged now. For the rules; cheap to call every sample.</summary>
    public IReadOnlyList<SoundProblem> Problems => _problems;

    /// <param name="elapsedSeconds">0 on the first call and after a gap (the PC slept or the collector stalled).</param>
    /// <param name="all">Every process, for the audio engine's own process. May be empty.</param>
    /// <param name="app">The game or heavy app running now, as a file name; "" for none.</param>
    public void Observe(DateTimeOffset now, double elapsedSeconds, IReadOnlyList<ProcessInfo> all, string app)
    {
        if (_source is null) return;
        bool gap = elapsedSeconds <= 0;
        if (!_started)
        {
            _started = true;
            Quiet(now - QuietLead, now.AddSeconds(_settings.DeviceQuietStartSeconds), "start");
        }
        else if (gap)
        {
            // Whatever happened while nobody was sampling belongs to the sleep, and so does the waking up.
            Quiet(_lastTick, now.AddSeconds(_settings.DeviceQuietResumeSeconds), "resume");
            ResetRuns();
        }
        _lastTick = now;

        foreach (var e in _source.Drain()) Take(e, now);

        var reading = _source.Latest;
        bool fresh = reading is not null && reading.At != _lastReadingAt;
        if (fresh)
        {
            _lastReadingAt = reading!.At;
            _staleTicks = 0;
            if (_staleReported)
            {
                _staleReported = false;
                Close(StalledId, "service", now);
            }
            Remember(reading.Output);
            Remember(reading.Input);
            if (reading.OutputPeak > 0) _out.LastUse = now;
            if (reading.InputPeak > 0) _in.LastUse = now;
            Follow(_out, reading.Output, now);
            Follow(_in, reading.Input, now);
            WatchServices(reading, now);
            Record(reading);
            if (!gap && QuietAt(now).Length == 0) WatchFlow(reading, now);
            else ResetRuns();
            TakeProbe(reading, now);
        }
        else if (!gap && reading is not null && _source.Unavailable is null && ++_staleTicks >= _settings.SoundNoAnswerSeconds && !_staleReported)
        {
            // The source reads once a second on its own thread. No new reading for this long means a call
            // into the audio service has not returned: a sign in its own right, and all that can be said.
            _staleReported = true;
            _pending.Add(new Pending(now, DeviceEventKind.OutputUnsure, "service", "audio service", InUse(_out, now),
                Detail: $"Windows' audio service did not answer for {_staleTicks} s", Signals: Signals(), Certain: false));
        }

        Returns(_out, fresh ? reading!.Output : null, _lastReadingAt, now);
        Returns(_in, fresh ? reading!.Input : null, _lastReadingAt, now);
        if (all.Count > 0) WatchEngine(all, now);
        Commit(now, app);
        Expire(now);
    }

    // --- what Windows reported ---

    private void Take(RawEvent e, DateTimeOffset now)
    {
        switch (e.Kind)
        {
            case RawKind.EndpointState:
                _states[e.Id] = (e.Active, e.At);
                break;
            case RawKind.EndpointRemoved:
                _states[e.Id] = (false, e.At);
                break;
            case RawKind.Suspend or RawKind.Resume:
                Quiet(e.At - QuietLead, e.At.AddSeconds(_settings.DeviceQuietResumeSeconds), "resume");
                _pending.Add(new Pending(e.At, DeviceEventKind.Power, "", "", false, Detail: e.Kind == RawKind.Suspend ? "the PC went to sleep" : "the PC woke"));
                break;
            case RawKind.DisplayOff or RawKind.DisplayOn:
                // A display that sleeps takes its own sound output with it. Not journaled: it happens all day.
                Quiet(e.At - QuietLead, e.At.AddSeconds(_settings.DeviceQuietDisplaySeconds), "display");
                break;
            case RawKind.Session:
                // Connecting to the PC from another one (Remote Desktop), or coming back to its own screen,
                // swaps every sound device for the session's own. None of that is a fault.
                Quiet(e.At - QuietLead, e.At.AddSeconds(_settings.DeviceQuietDisplaySeconds), "session");
                break;
            case RawKind.UsbRemoved:
            {
                string key = DeviceKey.Of(e.Id);
                if (e.Name.Length > 0) Name(key, e.Name);
                _usbGone[key] = (e.At, e.Class);
                if (_usbGone.Count > MaxNames) _usbGone.Remove(_usbGone.MinBy(g => g.Value.At).Key);
                _pending.Add(new Pending(e.At, DeviceEventKind.UsbRemoved, key, e.Class, InUse(_out, now),
                    Signals: e.Class == AudioClass ? Signals() : null));
                break;
            }
            case RawKind.UsbArrived:
            {
                string key = DeviceKey.Of(e.Id);
                if (e.Name.Length > 0) Name(key, e.Name);
                // A device that was not seen leaving is one being plugged in, which is nobody's fault.
                if (!_usbGone.Remove(key, out var gone)) break;
                string kind = e.Class.Length > 0 && e.Class != "USB device" ? e.Class : gone.Class;
                _pending.Add(new Pending(e.At, DeviceEventKind.UsbReturned, key, kind, InUse(_out, now), (e.At - gone.At).TotalSeconds));
                break;
            }
        }
        if (_states.Count > MaxNames * 2)
            foreach (string old in _states.OrderBy(s => s.Value.At).Take(MaxNames).Select(s => s.Key).ToList()) _states.Remove(old);
    }

    private void Remember(EndpointRef? endpoint)
    {
        if (endpoint is not null) Name(endpoint.Key, endpoint.Name);
    }

    private void Name(string key, string name)
    {
        if (_names.Count >= MaxNames && !_names.ContainsKey(key)) _names.Clear();
        if (!_names.TryGetValue(key, out string? had) || had != name)
        {
            _names[key] = name;
            Version++;
        }
    }

    // --- the default output and input ---

    private bool InUse(Lane lane, DateTimeOffset now) => (now - lane.LastUse).TotalSeconds <= _settings.SoundInUseSeconds;

    private void Follow(Lane lane, EndpointRef? current, DateTimeOffset now)
    {
        if (lane.Ref is null)
        {
            if (current is not null)
            {
                lane.Ref = current;
                Version++;
            }
            return;
        }

        // A change that looked like someone's choice turns out to be Windows falling back: the old one is reported gone.
        if (lane.Before is { } before && lane.Away is null)
        {
            if (now - lane.ChangedAt > Settle + Settle) lane.Before = null;
            else if (Gone(before.Id, now, out var at))
            {
                _pending.RemoveAll(p => p.Kind == DeviceEventKind.DefaultChanged && p.At == lane.ChangedAt && p.Class == lane.Class);
                lane.Before = null;
                Lose(lane, before, at, now);
            }
        }

        if (lane.Away is { } away)
        {
            // Away, and Windows names a fallback or goes back to it.
            if (current is not null && current.Id != lane.Ref.Id)
            {
                lane.Ref = current;
                Version++;
            }
            // The fallback going as well is a new loss; the first one stays in the journal.
            else if (lane.Ref.Id != away.Id && Gone(lane.Ref.Id, now, out var again)) Lose(lane, lane.Ref, again, now);
            return;
        }

        bool gone = Gone(lane.Ref.Id, now, out var goneAt);
        if (current is null || gone)
        {
            var lost = lane.Ref;
            Lose(lane, lost, gone ? goneAt : now, now);
            if (current is not null && current.Id != lost.Id)
            {
                lane.Ref = current;
                Version++;
            }
            return;
        }
        if (current.Id == lane.Ref.Id) return;

        var old = lane.Ref;
        lane.Ref = current;
        Version++;
        if (_returned.TryGetValue(current.Id, out var back) && now - back <= FellBackWithin + FellBackWithin) return; // Windows going back to it
        lane.Before = old;
        lane.ChangedAt = now;
        _pending.Add(new Pending(now, DeviceEventKind.DefaultChanged, current.Key, lane.Class, InUse(lane, now),
            Detail: $"the default {lane.Class} was changed while the previous one was still available"));
    }

    /// <summary>Whether Windows reported that endpoint unusable within the last few seconds.</summary>
    private bool Gone(string id, DateTimeOffset now, out DateTimeOffset at)
    {
        at = now;
        if (!_states.TryGetValue(id, out var state) || state.Active || now - state.At > FellBackWithin) return false;
        at = state.At;
        return true;
    }

    private void Lose(Lane lane, EndpointRef device, DateTimeOffset at, DateTimeOffset now)
    {
        lane.Away = device;
        lane.AwaySince = at;
        // A stalled output that then goes away (someone unplugged it) is a different device state from here on.
        if (lane.Output) EndStall(at);
        _pending.Add(new Pending(at, lane.Output ? DeviceEventKind.OutputLost : DeviceEventKind.InputLost, device.Key, lane.Class,
            InUse(lane, now), Signals: Signals()));
    }

    private void Returns(Lane lane, EndpointRef? current, DateTimeOffset readAt, DateTimeOffset now)
    {
        if (lane.Away is not { } away) return;
        DateTimeOffset at;
        if (_states.TryGetValue(away.Id, out var state) && state.Active && state.At > lane.AwaySince) at = state.At;
        // Or it is simply the default again, in a reading taken well after it went.
        else if (current?.Id == away.Id && readAt > lane.AwaySince + Settle) at = now;
        // Or it has been away so long that it is not coming back: someone took it out.
        else
        {
            if (now - lane.AwaySince > TimeSpan.FromMinutes(_settings.SoundLostGiveUpMinutes))
            {
                lane.Away = null;
                if (_problems.RemoveAll(p => p.Kind == LostId && p.DeviceKey == away.Key && p.Until is null) > 0) Version++;
            }
            return;
        }
        _returned[away.Id] = at;
        if (_returned.Count > MaxNames) _returned.Remove(_returned.MinBy(r => r.Value).Key);
        _pending.Add(new Pending(at, lane.Output ? DeviceEventKind.OutputBack : DeviceEventKind.InputBack, away.Key, lane.Class,
            false, (at - lane.AwaySince).TotalSeconds));
        lane.Away = null;
    }

    // --- the audio service and the audio engine's process ---

    private void WatchServices(SoundReading reading, DateTimeOffset now)
    {
        bool stopped = reading.AudioService == ServiceRun.Stopped || reading.EndpointBuilder == ServiceRun.Stopped;
        if (stopped)
        {
            _serviceStoppedSince ??= now;
            // A service that is still starting with the PC is not one that stopped: wait out the quiet spell.
            if (!_serviceReported && QuietAt(now).Length == 0 && (now - _serviceStoppedSince.Value).TotalSeconds >= _settings.SoundServiceStoppedSeconds)
            {
                _serviceReported = true;
                _pending.Add(new Pending(now, DeviceEventKind.ServiceStopped, "service", "audio service", InUse(_out, now),
                    Detail: reading.AudioService == ServiceRun.Stopped ? "the Windows Audio service is not running" : "the Windows Audio Endpoint Builder service is not running",
                    Signals: Signals()));
            }
            return;
        }
        if (_serviceReported && _serviceStoppedSince is { } since)
            _pending.Add(new Pending(now, DeviceEventKind.ServiceBack, "service", "audio service", false, (now - since).TotalSeconds));
        _serviceStoppedSince = null;
        _serviceReported = false;
    }

    private void WatchEngine(IReadOnlyList<ProcessInfo> all, DateTimeOffset now)
    {
        (int Pid, long Created)? seen = null;
        for (int i = 0; i < all.Count; i++)
        {
            if (!all[i].Name.Equals(EngineProcess, StringComparison.OrdinalIgnoreCase)) continue;
            seen = (all[i].Pid, all[i].CreateTime);
            break;
        }
        if (_engine is { } before && seen != before)
        {
            // It is started when sound is first needed and may be closed when none is, so its going only
            // means something when sound was coming out a moment ago.
            _pending.Add(new Pending(now, DeviceEventKind.EngineEnded, "engine", "audio engine", InUse(_out, now),
                Detail: seen is null ? "the Windows audio engine process (audiodg.exe) ended" : "the Windows audio engine process (audiodg.exe) was restarted",
                Signals: Signals()));
        }
        _engine = seen;
    }

    // --- is sound still flowing? ---

    private void ResetRuns()
    {
        _staleTicks = _zeroRun = _sameRun = _unreadRun = _soundBefore = 0;
        _lastPeak = -1;
        _recentSound.Clear();
    }

    private void Record(SoundReading reading)
    {
        _box[_boxAt] = new Box(reading.OutputPeak ?? -1, reading.InputPeak ?? -1);
        _boxAt = (_boxAt + 1) % BoxSeconds;
        if (_boxCount < BoxSeconds) _boxCount++;
    }

    /// <summary>The last minutes of levels, ten seconds a line, oldest first. Levels only: nothing of what was played.</summary>
    private List<string> Signals()
    {
        var lines = new List<string>();
        for (int from = _boxCount; from > 0; from -= 10)
        {
            float outMax = -1, inMax = -1;
            int zero = 0, unread = 0, n = 0;
            for (int age = from; age > Math.Max(0, from - 10); age--)
            {
                var b = _box[((_boxAt - age) % BoxSeconds + BoxSeconds) % BoxSeconds];
                n++;
                if (b.Out < 0) unread++;
                else if (b.Out == 0) zero++;
                outMax = Math.Max(outMax, b.Out);
                inMax = Math.Max(inMax, b.In);
            }
            string F(float v) => v < 0 ? "unread" : v.ToString("0.0000", CultureInfo.InvariantCulture);
            lines.Add($"-{from}s: output peak {F(outMax)}, silent {zero}/{n}{(unread > 0 ? $", unread {unread}" : "")}; input peak {F(inMax)}");
        }
        return lines;
    }

    private void WatchFlow(SoundReading reading, DateTimeOffset now)
    {
        bool usable = reading.Output is not null && _out.Away is null && _serviceStoppedSince is null;
        float? peak = reading.OutputPeak;
        string why = "";

        if (!usable) ResetRuns();
        else if (peak is null)
        {
            if (++_unreadRun == (int)_settings.SoundFrozenSeconds) why = $"the level of the default output could not be read for {_unreadRun} s";
        }
        else
        {
            _unreadRun = 0;
            float level = peak.Value;
            if (level == 0)
            {
                if (_zeroRun++ == 0) _soundBefore = _recentSound.Count(s => s);
                // Sound that was playing and then reads exactly zero for a while. A pause looks the same,
                // which is why this only asks for the test stream and is never a finding by itself.
                if (_zeroRun == (int)_settings.SoundSilentSeconds && _soundBefore >= 5)
                    why = $"sound was playing and then the output read exactly silent for {_zeroRun} s";
            }
            else _zeroRun = 0;

            // A real signal never reads the same to the last digit second after second; full scale can.
            _sameRun = level > 0 && level < 0.999f && level == _lastPeak ? _sameRun + 1 : 0;
            if (_sameRun == (int)_settings.SoundFrozenSeconds) why = $"the level of the default output stayed exactly the same for {_sameRun} s";
            _lastPeak = level;
            _recentSound.Enqueue(level > 0);
            while (_recentSound.Count > 10) _recentSound.Dequeue();
        }

        bool stalled = _problems.Exists(p => p.Kind == StalledId && p.Confirmed && p.Until is null);
        if (stalled && usable && now - _probeAsked >= StalledRecheck) why = _probeWhy.Length > 0 ? _probeWhy : "checking again";
        else if (why.Length > 0 && (now - _probeAsked).TotalSeconds < _settings.SoundProbeEverySeconds) why = "";
        if (why.Length == 0) return;

        _probeWhy = why;
        _probeAsked = now;
        _source!.RequestProbe();
    }

    private void TakeProbe(SoundReading reading, DateTimeOffset now)
    {
        if (reading.Probe is not { } probe || probe.At <= _probeSeen) return;
        _probeSeen = probe.At;
        bool inUse = InUse(_out, now) || _soundBefore >= 5;
        string key = reading.Output?.Key ?? "";
        switch (probe.Outcome)
        {
            case ProbeOutcome.Stalled:
                _pending.Add(new Pending(probe.At, DeviceEventKind.OutputStalled, key, "sound output", inUse,
                    Detail: $"{_probeWhy}; a silent test stream was accepted and its position did not move", Signals: Signals()));
                break;
            case ProbeOutcome.Flowing:
                if (_problems.Exists(p => p.Kind == StalledId && p.Until is null))
                    _pending.Add(new Pending(probe.At, DeviceEventKind.OutputFlowing, key, "sound output", false));
                break;
            case ProbeOutcome.NotInUse or ProbeOutcome.Busy or ProbeOutcome.NoDevice:
                // Nothing can be told either way. A stall that was measured before cannot be measured again
                // (the program that was playing closed its sound, or took the device for itself), so it ends
                // here as "not tested again" rather than staying up for good.
                EndStall(probe.At);
                break;
            case ProbeOutcome.Failed or ProbeOutcome.NoAnswer:
                _pending.Add(new Pending(probe.At, DeviceEventKind.OutputUnsure, key, "sound output", inUse,
                    Detail: probe.Outcome == ProbeOutcome.NoAnswer
                        ? $"{_probeWhy}; a silent test stream got no answer from the audio service"
                        : $"{_probeWhy}; a silent test stream could not be opened (Windows code 0x{probe.Error:X8})",
                    Signals: Signals(), Certain: false));
                break;
        }
    }

    // --- judging ---

    private void Quiet(DateTimeOffset from, DateTimeOffset to, string why)
    {
        _quiet.Add((from, to, why));
        if (_quiet.Count > 40) _quiet.RemoveAt(0);
    }

    private string QuietAt(DateTimeOffset at)
    {
        for (int i = _quiet.Count - 1; i >= 0; i--)
            if (at >= _quiet[i].From && at <= _quiet[i].To) return _quiet[i].Why;
        return "";
    }

    private void Commit(DateTimeOffset now, string app)
    {
        if (_pending.Count == 0) return;
        foreach (var p in _pending.Where(p => now - p.At >= Settle).OrderBy(p => p.At).ToList())
        {
            _pending.Remove(p);
            // A sleep is its own quiet spell and is still worth its line.
            string quiet = p.Kind == DeviceEventKind.Power ? "" : QuietAt(p.At);
            Journal.Add(new DeviceEntry
            {
                At = p.At, Kind = p.Kind, Device = p.Key, Class = p.Class, Playing = p.InUse, App = app, Quiet = quiet,
                Seconds = p.Seconds, Detail = p.Detail, Signals = p.Signals ?? [],
            });
            Log.Info($"devices: {p.Kind} {DeviceKey.ForLog(p.Class, p.Key)}{(p.Seconds > 0 ? $" after {p.Seconds:0} s" : "")}{(p.InUse ? ", in use" : "")}{(quiet.Length > 0 ? $" (not counted: {quiet})" : "")}");
            if (quiet.Length == 0) Judge(p, now);
            else if (p.Kind is DeviceEventKind.OutputBack or DeviceEventKind.InputBack or DeviceEventKind.ServiceBack or DeviceEventKind.OutputFlowing) Judge(p, now);
            Version++;
        }
    }

    private void Judge(Pending p, DateTimeOffset now)
    {
        switch (p.Kind)
        {
            case DeviceEventKind.OutputLost or DeviceEventKind.InputLost:
            {
                // A device that goes away while nothing is using it is usually someone unplugging it.
                if (p.InUse) Open(LostId, p, confirmed: true);
                var window = TimeSpan.FromMinutes(_settings.SoundFlapWindowMinutes);
                var losses = Journal.Counted(p.Kind, p.Key, p.At - window);
                if (losses.Count >= _settings.SoundFlapCount)
                {
                    var flap = Open(FlappingId, p with { InUse = losses.Exists(l => l.Playing), Seconds = (p.At - losses[0].At).TotalSeconds }, confirmed: true);
                    flap.Since = losses[0].At;
                    flap.Count = losses.Count;
                    flap.Until = p.At;
                }
                break;
            }
            case DeviceEventKind.OutputBack or DeviceEventKind.InputBack:
                Close(LostId, p.Key, p.At, p.Seconds);
                break;
            case DeviceEventKind.EngineEnded:
                if (!p.InUse) break;
                var ended = Open(EngineId, p, confirmed: true);
                ended.Count++;
                ended.Until = p.At;
                break;
            case DeviceEventKind.ServiceStopped:
                Open(EngineId, p, confirmed: true);
                break;
            case DeviceEventKind.ServiceBack:
                Close(EngineId, p.Key, p.At, p.Seconds);
                break;
            case DeviceEventKind.OutputStalled:
                _problems.RemoveAll(x => x.Kind == StalledId && !x.Confirmed);
                Open(StalledId, p, confirmed: true);
                break;
            case DeviceEventKind.OutputFlowing:
                foreach (var open in _problems.Where(x => x.Kind == StalledId && x.Until is null))
                {
                    open.Until = p.At;
                    open.Flowed = true;
                }
                break;
            case DeviceEventKind.OutputUnsure:
                if (_problems.Exists(x => x.Kind == StalledId && x.Confirmed && x.Until is null)) break;
                var unsure = Open(StalledId, p, confirmed: false);
                // The service not answering lasts until it answers; a test stream that would not open is a moment.
                // By the time this is judged (a few seconds after it was noticed) the service may have answered
                // again already, and then nothing later would end it.
                if (p.Key != "service" || !_staleReported) unsure.Until = p.At;
                break;
            case DeviceEventKind.UsbReturned:
            {
                var burst = Journal.Counted(DeviceEventKind.UsbReturned, p.Key, p.At - TimeSpan.FromMinutes(_settings.UsbReconnectWindowMinutes));
                var days = Journal.Counted(DeviceEventKind.UsbReturned, p.Key, p.At - TimeSpan.FromDays(_settings.UsbRepeatDays));
                int occasions = DeviceJournal.Occasions(days, TimeSpan.FromHours(1));
                SoundProblem? problem = null;
                if (burst.Count >= _settings.UsbReconnectCount)
                {
                    problem = Open(ReconnectingId, p, confirmed: true);
                    problem.Since = burst[0].At;
                    problem.Count = burst.Count;
                    problem.Seconds = (p.At - burst[0].At).TotalSeconds;
                    problem.Detail = "burst";
                }
                else if (p.Class == AudioClass && occasions >= _settings.UsbRepeatOccasions)
                {
                    problem = Open(ReconnectingId, p, confirmed: true);
                    problem.Since = days[0].At;
                    problem.Count = occasions;
                    problem.Seconds = (p.At - days[0].At).TotalSeconds;
                    problem.Detail = "occasions";
                }
                if (problem is not null)
                {
                    problem.InUse = (problem.Detail == "burst" ? burst : days).Exists(e => e.Playing);
                    problem.Until = p.At;
                }
                break;
            }
        }
    }

    private SoundProblem Open(string kind, Pending p, bool confirmed)
    {
        var problem = _problems.Find(x => x.Kind == kind && x.DeviceKey == p.Key);
        if (problem is null)
        {
            problem = new SoundProblem { Kind = kind, DeviceKey = p.Key, Since = p.At };
            _problems.Add(problem);
        }
        else if (problem.Until is not null && kind is LostId or StalledId)
        {
            problem.Since = p.At; // it had ended and is happening again
        }
        problem.Until = null;
        problem.Flowed = false;
        problem.Class = p.Class;
        problem.InUse = p.InUse;
        problem.Confirmed = confirmed;
        problem.Detail = p.Detail;
        problem.Seconds = p.Seconds;
        return problem;
    }

    private void Close(string kind, string key, DateTimeOffset at, double seconds = 0)
    {
        foreach (var problem in _problems.Where(x => x.Kind == kind && x.DeviceKey == key && x.Until is null))
        {
            problem.Until = at;
            problem.Seconds = seconds > 0 ? seconds : (at - problem.Since).TotalSeconds;
            Version++;
        }
    }

    /// <summary>Ends a measured stall without a later stream having moved: it could not be tested again.</summary>
    private void EndStall(DateTimeOffset at)
    {
        foreach (var open in _problems.Where(x => x.Kind == StalledId && x.Confirmed && x.Until is null))
        {
            open.Until = at;
            open.Seconds = Math.Max(0, (at - open.Since).TotalSeconds);
            Version++;
        }
    }

    /// <summary>What has ended stays up for the hold time, so that it is still there when someone looks.</summary>
    private void Expire(DateTimeOffset now)
    {
        var hold = TimeSpan.FromMinutes(_settings.SoundHoldMinutes);
        if (_problems.RemoveAll(p => p.Until is { } until && now - until > hold) > 0) Version++;
    }

    // --- the dashboard's copy ---

    /// <summary>The copy for the dashboard; made again only when something changed.</summary>
    public SoundInfo Report(DateTimeOffset now)
    {
        bool playing = InUse(_out, now);
        if (_reportedVersion == Version && _journalVersion == Journal.Version && _current.Playing == playing) return _current;
        _reportedVersion = Version;
        _journalVersion = Journal.Version;
        var recent = Journal.Newest(now);
        foreach (var e in recent) e.Name = _names.GetValueOrDefault(e.Device, "");
        return _current = new SoundInfo
        {
            Watching = _source is { Unavailable: null },
            Unavailable = _source?.Unavailable ?? "",
            Output = _out.Ref is { } o && _out.Away?.Id != o.Id ? o.Name : "",
            OutputKind = _out.Ref?.Kind ?? "",
            Input = _in.Ref is { } i && _in.Away?.Id != i.Id ? i.Name : "",
            InputKind = _in.Ref?.Kind ?? "",
            Playing = playing,
            Problems = [.. _problems.Select(p => new SoundProblem
            {
                Kind = p.Kind, Since = p.Since, Until = p.Until, DeviceKey = p.DeviceKey, Class = p.Class, InUse = p.InUse,
                Count = p.Count, Seconds = p.Seconds, Confirmed = p.Confirmed, Flowed = p.Flowed, Detail = p.Detail,
                Device = _names.GetValueOrDefault(p.DeviceKey, ""),
            })],
            Recent = recent,
            Kept = Journal.Count,
        };
    }
}
