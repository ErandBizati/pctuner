using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcTuner.App;

/// <summary>
/// Spring-driven animation. A timed curve always takes its full duration and starts from rest, so when its
/// target changes mid-flight the motion visibly restarts. A spring carries its velocity into the new target
/// instead, which is why the spring-first design systems use them for anything that can be interrupted.
///
/// Each frame advances every running spring by the exact solution of the damped-spring equation for the
/// time that actually passed, so the result does not depend on frame rate and cannot blow up after a long
/// frame. Frames are only requested while something is moving: when the last spring comes to rest, the
/// driver unhooks itself and the app goes back to drawing nothing.
/// </summary>
public static class Springs
{
    // A spring is at rest when what is left of its journey cannot be seen and it is moving too slowly to
    // cover that distance again within a frame. Carrying on past that point only asks for frames nobody
    // can tell apart, and those tail frames are most of what an animation costs.
    private const double RestFraction = 0.001;   // of the journey, where the smallest visible step is not known
    private const double RestPixels = 0.25;      // for positions
    private const double RestOpacity = 1.0 / 256; // one level of an 8-bit channel
    private const double RestFramesPerSecond = 60;
    private const double MaxStepSeconds = 0.064; // after a stall, do not leap further than four 60 Hz frames

    private sealed class Run
    {
        public required DependencyObject Target;
        public required DependencyProperty Property;
        public double Value;
        public double Velocity;
        public double To;
        public double Frequency; // natural angular frequency: sqrt(stiffness) at unit mass
        public double Damping;   // damping ratio: 1 is critical (no overshoot), below 1 overshoots
        public double Rest;      // how close to the target counts as arrived
        public double Delay;
        public Action? Then;
    }

    private static readonly Dictionary<(DependencyObject, DependencyProperty), Run> Runs = [];
    private static TimeSpan _lastFrame;
    private static bool _hooked;

    /// <summary>Number of springs currently moving. Zero means the driver is not asking for frames.</summary>
    public static int ActiveCount => Runs.Count;

    public static void Start<T>(
        T target, DependencyProperty property, double to, double stiffness, double damping, TimeSpan delay, Action? then)
        where T : DependencyObject, IAnimatable
    {
        var key = ((DependencyObject)target, property);
        if (!Runs.TryGetValue(key, out var run))
        {
            // Take over from whatever was showing, including a timed animation that was holding the value.
            double current = (double)target.GetValue(property);
            target.BeginAnimation(property, null);
            target.SetValue(property, current);
            Runs[key] = run = new Run { Target = target, Property = property, Value = current };
        }

        // Retargeting keeps Value and Velocity: that continuity is the whole point.
        run.To = to;
        run.Frequency = Math.Sqrt(stiffness);
        run.Damping = Math.Clamp(damping, 0.05, 1);
        run.Rest = RestDistance(property, Math.Abs(to - run.Value));
        run.Delay = delay.TotalSeconds;
        run.Then = then;

        if (!_hooked)
        {
            _hooked = true;
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }
    }

    /// <summary>Whether a spring is still moving this property.</summary>
    public static bool IsRunning(DependencyObject target, DependencyProperty property) => Runs.ContainsKey((target, property));

    /// <summary>Stops a spring where it is, without running its completion callback.</summary>
    public static void Cancel(DependencyObject target, DependencyProperty property) => Runs.Remove((target, property));

    private static void OnFrame(object? sender, EventArgs e)
    {
        // The event can fire more than once per frame; the rendering time identifies the frame.
        TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : Math.Min((now - _lastFrame).TotalSeconds, MaxStepSeconds);
        _lastFrame = now;

        List<Run>? finished = null;
        foreach (var run in Runs.Values)
        {
            double step = dt;
            if (run.Delay > 0)
            {
                run.Delay -= dt;
                if (run.Delay > 0) continue;
                step = -run.Delay;
            }

            Advance(run, step);
            if (AtRest(run.Value - run.To, run.Velocity, run.Rest))
            {
                // The last step is smaller than anything visible, so landing exactly on the target is free.
                run.Value = run.To;
                (finished ??= []).Add(run);
            }
            run.Target.SetValue(run.Property, run.Value);
        }

        if (finished is not null)
        {
            foreach (var run in finished)
            {
                // A callback may start a new spring on the same property; only remove the run it replaced.
                if (Runs.TryGetValue((run.Target, run.Property), out var current) && ReferenceEquals(current, run))
                    Runs.Remove((run.Target, run.Property));
            }
            foreach (var run in finished) run.Then?.Invoke();
        }

        if (Runs.Count == 0)
        {
            CompositionTarget.Rendering -= OnFrame;
            _hooked = false;
        }
    }

    /// <summary>
    /// How close to its target a spring on this property must be to count as arrived. Positions and opacity
    /// have a smallest step the eye can see, so they use it whatever the distance travelled. Anything else
    /// (a meter's value, a number) settles within a thousandth of its journey.
    /// </summary>
    public static double RestDistance(DependencyProperty property, double journey)
    {
        if (property == UIElement.OpacityProperty) return RestOpacity;
        if (property == TranslateTransform.XProperty || property == TranslateTransform.YProperty) return RestPixels;
        return Math.Max(RestFraction * journey, 1e-9);
    }

    /// <summary>True when a spring this far from its target, moving this fast, has visibly finished.</summary>
    public static bool AtRest(double offset, double velocity, double rest) =>
        Math.Abs(offset) <= rest && Math.Abs(velocity) <= rest * RestFramesPerSecond;

    private static void Advance(Run run, double seconds)
    {
        var (offset, velocity) = Solve(run.Value - run.To, run.Velocity, run.Frequency, run.Damping, seconds);
        run.Value = run.To + offset;
        run.Velocity = velocity;
    }

    /// <summary>
    /// The damped harmonic oscillator, solved exactly. Takes displacement from the target and velocity now,
    /// and returns both after <paramref name="t"/> seconds.
    /// </summary>
    public static (double Offset, double Velocity) Solve(double offset, double velocity, double frequency, double damping, double t)
    {
        if (t <= 0) return (offset, velocity);

        double decay = Math.Exp(-damping * frequency * t);
        if (damping >= 1)
        {
            // Critically damped: the fastest approach that never crosses the target.
            double c = velocity + frequency * offset;
            return (decay * (offset + c * t), decay * (velocity - frequency * c * t));
        }

        // Under-damped: a decaying oscillation around the target.
        double damped = frequency * Math.Sqrt(1 - damping * damping);
        double a = offset;
        double b = (velocity + damping * frequency * offset) / damped;
        double cos = Math.Cos(damped * t), sin = Math.Sin(damped * t);
        return (
            decay * (a * cos + b * sin),
            decay * ((b * damped - damping * frequency * a) * cos - (a * damped + damping * frequency * b) * sin));
    }
}
