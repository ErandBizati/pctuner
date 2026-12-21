using PcTuner.Core.Analysis;

namespace PcTuner.Core.Devices;

/// <summary>
/// The findings the device watch can raise. The watch decides what is flagged (see <see cref="DeviceWatch"/>);
/// these only put it into words. A title never carries a device's name, because titles are kept in the
/// history; the name is in the evidence, which is only shown.
/// </summary>
public static class DeviceRules
{
    // The wording PcTuner already uses for a device that keeps reconnecting (Health/DeviceChurn).
    private const string PortAdvice = "Try another port and another cable, and take any hub out of the way. Makers of mice and headsets suggest switching off USB selective suspend for this; Microsoft recommends leaving it on, so try that last.";
    private const string Walk = " \"Fix this step by step\" walks through it and remembers what helped.";

    public static Finding? DeviceLost(RuleContext c)
    {
        if (Find(c, DeviceWatch.LostId) is not { } p) return null;
        bool output = p.Class != "microphone";
        string ended = p.Until is { } until
            ? $" and came back after {Span(p.Seconds)}, at {until.ToLocalTime():HH:mm:ss}."
            : $" and has not come back ({Span((c.Latest.Time - p.Since).TotalSeconds)} so far).";
        return new Finding
        {
            Severity = Severity.Warning,
            Title = output ? "The sound output went away while sound was playing" : "The microphone went away while it was in use",
            Evidence = $"{Named(p)} stopped being available at {p.Since.ToLocalTime():HH:mm:ss}{ended} Windows reported the device itself gone; it did not just go quiet.",
            Advice = "For a USB or Bluetooth device this is a drop on the connection: the cable, the port, a hub or power saving. For a display's own sound it is the display switching off." + Walk,
        };
    }

    public static Finding? DeviceFlapping(RuleContext c)
    {
        if (Find(c, DeviceWatch.FlappingId) is not { } p) return null;
        bool output = p.Class != "microphone";
        return new Finding
        {
            Severity = p.InUse ? Severity.Warning : Severity.Info,
            Title = output ? "The sound output keeps dropping out" : "The microphone keeps dropping out",
            Evidence = $"{Named(p)} went away {p.Count} times in {Span(Math.Max(60, p.Seconds))}, the last time at {(p.Until ?? p.Since).ToLocalTime():HH:mm:ss}"
                       + (p.InUse ? ", at least once while it was in use." : "."),
            Advice = PortAdvice + Walk,
        };
    }

    public static Finding? EngineStopped(RuleContext c)
    {
        if (Find(c, DeviceWatch.EngineId) is not { } p) return null;
        if (p.DeviceKey == "service")
        {
            string state = p.Until is { } until ? $" It was running again at {until.ToLocalTime():HH:mm:ss}, after {Span(p.Seconds)}." : " It is still not running.";
            return new Finding
            {
                Severity = Severity.Warning,
                Title = "A Windows audio service is not running",
                Evidence = $"{Sentence(p.Detail)}, since {p.Since.ToLocalTime():HH:mm:ss}.{state}",
                Advice = "Without it no program can play or record sound. Restarting the PC brings it back; so does restarting the \"Windows Audio\" service, which needs administrator rights. PcTuner does neither for you." + Walk,
            };
        }
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "The Windows audio engine restarted while sound was playing",
            Evidence = $"{Sentence(p.Detail)} at {(p.Until ?? p.Since).ToLocalTime():HH:mm:ss}{(p.Count > 1 ? $", {p.Count} times since {p.Since.ToLocalTime():HH:mm}" : "")}.",
            Advice = "Programs that were playing lose their sound when this happens and often have to be paused and resumed, or restarted. If it keeps happening, an audio driver or an audio enhancement is the usual cause." + Walk,
        };
    }

    public static Finding? OutputStalled(RuleContext c)
    {
        if (Find(c, DeviceWatch.StalledId) is not { } p) return null;
        if (!p.Confirmed)
        {
            return new Finding
            {
                Severity = Severity.Info,
                Title = "Sound may have stopped",
                Evidence = $"At {p.Since.ToLocalTime():HH:mm:ss}: {p.Detail}. This is a sign, not a measurement: it could not be checked further.",
                Advice = "If you can hear sound, ignore this." + Walk,
            };
        }
        string after = p.Until is not { } until ? " It is still the case."
            : p.Flowed ? $" A later test stream moved again at {until.ToLocalTime():HH:mm:ss}."
            : $" It was not tested again after {until.ToLocalTime():HH:mm:ss}: the device went away, or no program had sound open on it any more.";
        return new Finding
        {
            Severity = Severity.Warning,
            Title = "The sound device has stopped taking audio",
            Evidence = $"{Named(p)} is still listed by Windows, but at {p.Since.ToLocalTime():HH:mm:ss} {p.Detail}.{after}",
            Advice = "Present but not playing is what a stalled USB audio device looks like from the PC. Unplugging it and plugging it back in usually restarts it; the steps start with less disruptive things." + Walk,
        };
    }

    public static Finding? Reconnecting(RuleContext c)
    {
        if (Find(c, DeviceWatch.ReconnectingId) is not { } p) return null;
        if (p.Detail == "occasions")
        {
            int days = Math.Max(1, (int)Math.Ceiling(p.Seconds / 86400));
            return new Finding
            {
                Severity = Severity.Info,
                Title = "A USB audio device has been reconnected several times",
                Evidence = $"{Named(p)} was disconnected and connected again on {p.Count} separate occasions in the last {days} day{(days == 1 ? "" : "s")}"
                           + (p.InUse ? ", at least once while sound was playing." : "."),
                Advice = "If you replugged it to get sound back, that is the pattern of a device or a USB connection that stalls. Try a port on the PC itself (not a hub), another cable, and the maker's current driver or firmware." + Walk,
            };
        }
        return new Finding
        {
            Severity = Severity.Info,
            Title = "A USB device keeps reconnecting",
            Evidence = $"{Named(p)} disconnected and came back {p.Count} times in {Span(Math.Max(60, p.Seconds))}.",
            Advice = PortAdvice,
        };
    }

    private static SoundProblem? Find(RuleContext c, string kind)
    {
        var problems = c.Facts.Sound;
        SoundProblem? found = null;
        for (int i = 0; i < problems.Count; i++)
        {
            // The one still going on first, then the newest.
            var p = problems[i];
            if (p.Kind != kind) continue;
            if (found is null || (p.Until is null && found.Until is not null) || (p.Until is null == found.Until is null && p.Since > found.Since)) found = p;
        }
        return found;
    }

    /// <summary>The device as the evidence names it: its name when known, with what kind of thing it is.</summary>
    private static string Named(SoundProblem p) => p.Device.Length > 0 ? $"\"{p.Device}\" ({p.Class})" : $"The {p.Class}";

    private static string Sentence(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Span(double seconds) => seconds < 90 ? $"{Math.Max(1, seconds):0} s" : seconds < 5400 ? $"{seconds / 60:0} minutes" : $"{seconds / 3600:0.#} hours";
}
