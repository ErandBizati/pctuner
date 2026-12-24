using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcTuner.App;

/// <summary>
/// The dashboard's motion language, kept in one place so every transition feels like the same hand made it.
/// The numbers (durations, curves, springs) come from the active <see cref="MotionProfile"/>; the rules do not:
///
/// - Data arrives once a second, and everything that changes moves together, briefly, then rests. Nothing
///   animates continuously except in the Cockpit, where the user chooses: fans and wires move while the window
///   has the focus (the default), always, or only with each reading, and Showcase sways. Every other page
///   costs no frames between samples. That includes the heartbeat ring, which is no longer than any other change.
/// - Things arriving decelerate into place; things leaving go quickly. Exits are never slower than entrances.
/// - Every animation starts from what is on screen, so a change landing mid-transition bends the motion
///   instead of restarting it.
/// - Values a person reads (numbers, meters, colours, opacity) never overshoot, whatever the profile.
/// - By default motion only plays while the dashboard is the focused window. Animating in the background
///   was measured, with the first motion style, at about 1% CPU and 10% of a GPU engine during a game,
///   which is the wrong trade for a tool meant to protect performance. The user can change this in settings.
/// - Motion is always off when Windows' "animation effects" setting is off, on battery power, in a remote
///   session, and while the window cannot be seen (minimised, covered, another desktop, display off). Covered
///   cannot be proved from outside, so a covered window still shows one reading in five, without motion.
/// - The Cockpit's drawing is paced by <see cref="FramePacing"/>: each picture of it costs the same, so how
///   many are made in a second is decided in one place.
/// </summary>
public static class Motion
{
    /// <summary>The user's choice of when animations play.</summary>
    public static MotionMode Mode { get; set; } = MotionMode.WhileFocused;

    /// <summary>The set of durations, curves and springs in use.</summary>
    public static MotionProfile Profile { get; set; } = MotionProfile.Default;

    /// <summary>Whether the dashboard is the window the user is working in.</summary>
    public static bool Focused { get; set; }

    /// <summary>For things leaving, and for colour changes (severity, hover).</summary>
    public static TimeSpan Fast => Profile.Fast;
    /// <summary>For values and positions changing.</summary>
    public static TimeSpan Base => Profile.Base;
    /// <summary>For things arriving.</summary>
    public static TimeSpan Slow => Profile.Slow;
    /// <summary>The heartbeat ring beside the title, which marks each sample landing.</summary>
    public static TimeSpan Pulse => Profile.Pulse;
    public static TimeSpan Stagger => Profile.Stagger;

    /// <summary>For something appearing.</summary>
    public static IEasingFunction Arrive => Profile.Arrive;
    /// <summary>For something already on screen going somewhere else, or a value changing.</summary>
    public static IEasingFunction Move => Profile.Move;
    /// <summary>For something on its way out.</summary>
    public static IEasingFunction Leave => Profile.Leave;

    /// <summary>True when the user has turned animation effects off in Windows. Changes then apply instantly.</summary>
    public static bool Reduced { get; set; } = !SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// True while the window cannot be seen (minimised, covered by other windows, on another virtual desktop,
    /// the display off or the session locked), so nothing is animated, or drawn, for nobody.
    /// </summary>
    public static bool Suspended { get; set; }

    /// <summary>
    /// True for the length of one reading being shown although <see cref="Suspended"/> holds: the window only
    /// seems covered, which cannot be proved, so now and then it is drawn once all the same
    /// (<see cref="Presence.Glimpse"/>). Nothing animates; everything is put where it belongs.
    /// </summary>
    public static bool Glimpse { get; set; }

    /// <summary>
    /// True on battery power and in a remote session: the one where every frame shortens the charge, the other
    /// where every frame is sent over a network. Changes then apply instantly, as with <see cref="Reduced"/>.
    /// </summary>
    public static bool Sparing { get; set; }

    /// <summary>True unless animation is off altogether: in Windows, in settings, to spare a battery or a network, or because the window cannot be seen.</summary>
    public static bool Permitted => !Reduced && !Sparing && !Suspended && Mode != MotionMode.Off;

    public static bool Active => Permitted && (Mode == MotionMode.Always || Focused);

    /// <summary>
    /// Caps how many frames per second timeline animations are drawn at. By default WPF animates at the
    /// display's refresh rate, so on a 144 Hz monitor every transition costs more than twice what it does
    /// at 60. Must be called once, before the first animation starts.
    /// </summary>
    public static void LimitFrameRate(int framesPerSecond) =>
        Timeline.DesiredFrameRateProperty.OverrideMetadata(typeof(Timeline), new FrameworkPropertyMetadata(framesPerSecond));

    /// <summary>Moves a property to a value from wherever it currently is on screen.</summary>
    /// <param name="duration">One of <see cref="Fast"/>, <see cref="Base"/> or <see cref="Slow"/>.</param>
    /// <param name="kind">Whether the value may overshoot. Left to itself, opacity may not and everything else may.</param>
    public static void Animate<T>(
        this T target, DependencyProperty property, double to, TimeSpan duration,
        IEasingFunction? easing = null, TimeSpan delay = default, Action? then = null, MotionKind kind = MotionKind.Auto)
        where T : DependencyObject, IAnimatable
    {
        // In a profile without travel, positions change at once and only fades play.
        if (!Active || (!Profile.Travel && target is Transform))
        {
            target.Jump(property, to);
            then?.Invoke();
            return;
        }

        bool effect = kind == MotionKind.Effect || (kind == MotionKind.Auto && property == UIElement.OpacityProperty);
        if ((effect ? Profile.EffectSpring : Profile.SpatialSpring) is { } spring)
        {
            // "Slow" only when longer than Base: a profile may give Base and Slow the same duration, and a
            // Base-paced change must then still get the default spring.
            double stiffness = duration <= Profile.Fast ? spring.Fast : duration > Profile.Base ? spring.Slow : spring.Default;
            Springs.Start(target, property, to, stiffness, spring.Damping, delay, then);
            return;
        }

        Springs.Cancel(target, property);
        var animation = new DoubleAnimation(to, duration) { EasingFunction = easing ?? Arrive };
        if (delay > TimeSpan.Zero) animation.BeginTime = delay;
        if (then is not null) animation.Completed += (_, _) => then();
        target.BeginAnimation(property, animation, HandoffBehavior.SnapshotAndReplace);
    }

    /// <summary>Sets a property immediately, dropping any animation that was holding it.</summary>
    public static void Jump<T>(this T target, DependencyProperty property, double value)
        where T : DependencyObject, IAnimatable
    {
        Springs.Cancel(target, property);
        target.BeginAnimation(property, null);
        target.SetValue(property, value);
    }
}

public enum MotionMode
{
    WhileFocused,
    Always,
    Off,
}

public enum MotionKind
{
    /// <summary>Decide from the property: opacity is an effect, anything else is spatial.</summary>
    Auto,
    /// <summary>A position or size. A springy profile may let it overshoot and settle.</summary>
    Spatial,
    /// <summary>Something read rather than watched (a number, a meter, opacity, colour). Never overshoots.</summary>
    Effect,
}

/// <summary>A CSS-style cubic-bezier timing curve, so easings can be specified the way designers quote them.</summary>
public sealed class CubicBezierEase : EasingFunctionBase
{
    private readonly double _x1, _y1, _x2, _y2;

    public CubicBezierEase(double x1, double y1, double x2, double y2)
    {
        (_x1, _y1, _x2, _y2) = (x1, y1, x2, y2);
        EasingMode = EasingMode.EaseIn; // use the curve as given; the default mode would mirror it
    }

    /// <summary>A frozen curve, safe to share between animations.</summary>
    public static IEasingFunction Of(double x1, double y1, double x2, double y2)
    {
        var ease = new CubicBezierEase(x1, y1, x2, y2);
        ease.Freeze();
        return ease;
    }

    protected override double EaseInCore(double time)
    {
        // The curve is parametric: find the parameter whose x equals the elapsed time, then read off y.
        double s = time;
        for (int i = 0; i < 8; i++)
        {
            double error = Curve(s, _x1, _x2) - time;
            double slope = 3 * (1 - s) * (1 - s) * _x1 + 6 * (1 - s) * s * (_x2 - _x1) + 3 * s * s * (1 - _x2);
            if (Math.Abs(error) < 1e-5 || Math.Abs(slope) < 1e-6) break;
            s = Math.Clamp(s - error / slope, 0, 1);
        }
        return Curve(s, _y1, _y2);
    }

    private static double Curve(double s, double a, double b) =>
        3 * (1 - s) * (1 - s) * s * a + 3 * (1 - s) * s * s * b + s * s * s;

    protected override Freezable CreateInstanceCore() => new CubicBezierEase(_x1, _y1, _x2, _y2);
}
