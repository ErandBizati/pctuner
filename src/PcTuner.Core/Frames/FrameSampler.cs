using System.Diagnostics;

namespace PcTuner.Core.Frames;

/// <summary>
/// Frame pacing of one app, from the Present events Windows' graphics libraries write. Needs no download and
/// no elevation, but Windows only lets administrators and members of Performance Log Users start the trace
/// session; anyone else gets <see cref="Unavailable"/> and no frame figures, and nothing else changes.
///
/// Register it after ProcessSampler: the program's name is taken from the snapshot's process list, and
/// without the process in that list no figures are published.
///
/// Still to do before this is on by default (research note "Cost of measuring"): compare a game's frame times
/// with capture on and off. Only this process's own CPU time has been measured, not what writing the events
/// costs the game.
/// </summary>
public sealed class FrameSampler : ISampler
{
    public const string SessionBaseName = "PcTuner.Frames";
    public const string SourceName = "ETW (DXGI and D3D9 present events)";

    private EtwSession? _session;
    private int _listeningTo;
    private int _samplesWithoutFrames;

    // Figures need a batch of events (they come about once a second) and ten frames; this long without any
    // is no longer "just started".
    private const int SamplesBeforeSayingWhy = 5;

    private FrameSampler(EtwSession? session, FrameWindow window, string? unavailable)
    {
        _session = session;
        Window = window;
        Unavailable = unavailable;
    }

    /// <summary>
    /// The app to measure, normally the primary app; 0 for none. While it is 0 the event sources are switched
    /// off, so an idle desktop pays nothing. Figures start about two seconds after it is set.
    /// </summary>
    public int TargetPid { get; set; }

    /// <summary>
    /// Listen to every process, not just <see cref="TargetPid"/>, and read any of them through
    /// <see cref="Window"/>. For checking the capture itself; the collector leaves it off, because then every
    /// program that draws is made to write events.
    /// </summary>
    public bool EveryProcess { get; set; }

    /// <summary>Why there are no frame figures, in plain words for the dashboard; null while capture works.</summary>
    public string? Unavailable { get; private set; }

    /// <summary>
    /// Why the target has no frame figures although capture works, in plain words for the dashboard; null
    /// while there are figures, while there is no target, and for the first few seconds after a new one.
    /// Some games never will have any, and an elevated PcTuner would not change that.
    /// </summary>
    public string? NoFrames { get; private set; }

    /// <summary>What capture has received since it started, in words, for a log line. Empty when it is off.</summary>
    public string Describe() => _session?.Describe() ?? "";

    /// <summary>The presents seen so far. Read-only use from outside: figures for any process it holds.</summary>
    public FrameWindow Window { get; }

    /// <summary>
    /// Starts the trace session. When Windows refuses, the sampler is still returned, switched off, with the
    /// reason in <see cref="Unavailable"/> and logged once; it is never retried. Null is not returned today;
    /// the shape matches the other optional samplers.
    /// </summary>
    /// <param name="sessionName">The trace session's name. Two collectors with the same name take it from each other.</param>
    public static FrameSampler? TryCreate(string? sessionName = null)
    {
        var window = new FrameWindow();
        string? failure;
        EtwSession? session = null;
        try
        {
            session = EtwSession.TryStart(window.Add, out failure, sessionName ?? EtwSession.DefaultName);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Frame capture is an extra. Whatever goes wrong starting it must not stop the collector starting.
            failure = $"Frame capture could not start ({e.GetType().Name}: {e.Message}).";
        }

        if (failure is not null) Log.Warn(failure);
        return new FrameSampler(session, window, failure);
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        if (_session is not { } session) return;

        if (session.Failure is { } failure)
        {
            // The session ended by itself (it logs why). Off for good: see EtwSession.Pump.
            Unavailable = failure;
            NoFrames = null;
            _session = null;
            session.Dispose();
            Window.Clear();
            return;
        }

        int target = TargetPid;
        int listenTo = EveryProcess ? EtwSession.EveryProcess : target;
        if (listenTo != _listeningTo)
        {
            // Another app's presents are of no use to the new one.
            if (!EveryProcess) Window.Clear();
            session.SetTarget(listenTo);
            _listeningTo = listenTo;
            _samplesWithoutFrames = 0;
        }

        long now = Stopwatch.GetTimestamp();
        Window.Forget(now);
        NoFrames = null;
        if (target <= 0) return;
        if (Window.Measure(target, now) is not { } frames)
        {
            if (++_samplesWithoutFrames >= SamplesBeforeSayingWhy)
                NoFrames = Array.IndexOf(Window.Pids, target) < 0
                    ? "Windows reports no frames from this app. It may draw with Vulkan or OpenGL, which this capture does not see, " +
                      "be minimised or not drawing, or be a protected game that blocks tracing."
                    : $"This app is drawing too rarely to measure: fewer than {FrameWindow.MinFrames} frames in the last few seconds.";
            return;
        }
        _samplesWithoutFrames = 0;

        // No name means the process is no longer in the list: it has exited, and its last frames are history.
        if (snapshot.Processes.Find(p => p.Pid == target) is not { } process) return;

        frames.Program = process.Name;
        frames.Source = SourceName;
        snapshot.Frames = frames;
    }

    public void Dispose()
    {
        _session?.Dispose();
        _session = null;
    }
}
