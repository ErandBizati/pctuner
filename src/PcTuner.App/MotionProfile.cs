using System.Windows.Media.Animation;

namespace PcTuner.App;

/// <summary>Stiffness for each pace, and how damped the spring is (1 never overshoots; lower bounces more).</summary>
public sealed record SpringSet(double Damping, double Fast, double Default, double Slow);

/// <summary>
/// One complete set of motion values. Six drafts were built and compared in the running app; Research was
/// chosen as the default and Still kept as the low-motion alternative. The four that were dropped
/// (Instrument, Windows, Spring, Lively) are recorded value by value, with their sources and captures, in
/// docs/design/motion.md, so any of them can be rebuilt from that page.
/// </summary>
public sealed class MotionProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Summary { get; init; }

    public required TimeSpan Fast { get; init; }
    public required TimeSpan Base { get; init; }
    public required TimeSpan Slow { get; init; }
    /// <summary>How long the heartbeat ring takes. No longer than <see cref="Base"/>: it plays every second.</summary>
    public required TimeSpan Pulse { get; init; }
    public required TimeSpan Stagger { get; init; }

    public required IEasingFunction Arrive { get; init; }
    public required IEasingFunction Move { get; init; }
    public required IEasingFunction Leave { get; init; }

    /// <summary>
    /// When set, positions are driven by springs with these values instead of timed curves. Neither current
    /// style sets it; the engine keeps the path because the specification allows a no-bounce spring for
    /// reorders, which would let a move interrupted by new data flow on instead of restarting.
    /// </summary>
    public SpringSet? SpatialSpring { get; init; }
    /// <summary>When set, opacity, numbers and meters are driven by these springs. Always critically damped.</summary>
    public SpringSet? EffectSpring { get; init; }

    /// <summary>False for a profile in which nothing slides: positions change at once and only fades play.</summary>
    public bool Travel { get; init; } = true;
    /// <summary>False to show a new number at once instead of counting to it.</summary>
    public bool CountNumbers { get; init; } = true;

    /// <summary>
    /// True for a profile in which a change of view is shown in depth: the view being left turns away like the
    /// face of a block while the new one comes forward. Costs one picture of the old view and about a third
    /// of a second of 3D drawing per change of view; nothing between changes.
    /// </summary>
    public bool Depth { get; init; }
    /// <summary>
    /// True for the one profile that lets a 3D scene keep swaying slowly while nothing is changing. Every
    /// other rule in <see cref="Motion"/> says an idle dashboard draws nothing; this breaks it on purpose,
    /// for a screen that is being shown off rather than glanced at, and says so where it is chosen.
    /// </summary>
    public bool Ambient { get; init; }

    private static TimeSpan Ms(double milliseconds) => TimeSpan.FromMilliseconds(milliseconds);

    /// <summary>
    /// The default. What the research report recommends when the published systems and the studies are put
    /// together (reports/, "A motion specification for PcTuner"). Numbers change at once, because a value
    /// that is read exactly should not show figures that were never measured. Meters glide on a spring that
    /// cannot overshoot. Rows that trade places start and finish slowly, which tracked best in the studies.
    /// Entrances use Windows 11's curve at 250 ms, exits its 167 ms, and the launch stagger is Carbon's 20 ms.
    /// The heartbeat takes the same 250 ms as everything else, so each sample's motion is over in a quarter
    /// of a second.
    /// </summary>
    public static readonly MotionProfile Research = new()
    {
        Id = "research",
        Name = "Research",
        Summary = "The default. Numbers change at once, meters glide, rows ease into their new places.",
        Fast = Ms(167), Base = Ms(250), Slow = Ms(250),
        Pulse = Ms(250),
        Stagger = Ms(20),
        Arrive = CubicBezierEase.Of(0, 0, 0, 1),
        Move = CubicBezierEase.Of(0.33, 0, 0.67, 1),
        Leave = CubicBezierEase.Of(0, 0, 0, 1),
        EffectSpring = new SpringSet(Damping: 1, Fast: 3800, Default: 1600, Slow: 800),
        CountNumbers = false,
    };

    /// <summary>
    /// Nothing slides and nothing counts: changes fade across in about a tenth of a second. This is what
    /// Apple and Material prescribe for reduced motion, offered here as a deliberate style for a monitoring
    /// tool. Measured at under half the cost of Research (0.22% CPU against 0.52%, one 60-second run each).
    /// </summary>
    public static readonly MotionProfile Still = new()
    {
        Id = "still",
        Name = "Still",
        Summary = "No sliding, only short fades. The calmest, and the cheapest to draw.",
        Fast = Ms(83), Base = Ms(100), Slow = Ms(150),
        Pulse = Ms(100),
        Stagger = TimeSpan.Zero,
        Arrive = CubicBezierEase.Of(0, 0, 1, 1),
        Move = CubicBezierEase.Of(0, 0, 0, 1),
        Leave = CubicBezierEase.Of(0, 0, 1, 1),
        Travel = false,
        CountNumbers = false,
    };

    /// <summary>
    /// Research's values, with depth added where depth says something: changing view turns the old one away
    /// and brings the new one forward, the 3D scenes turn into place when opened. The turn takes 333 ms, Fluent's longest standard step,
    /// because a rotation covers more of the screen than a fade and a shorter one reads as a flicker.
    /// </summary>
    public static readonly MotionProfile Solid = new()
    {
        Id = "depth",
        Name = "Depth",
        Summary = "Research, plus views that turn in 3D when you switch.",
        Fast = Ms(167), Base = Ms(250), Slow = Ms(333),
        Pulse = Ms(250),
        Stagger = Ms(20),
        Arrive = CubicBezierEase.Of(0, 0, 0, 1),
        Move = CubicBezierEase.Of(0.33, 0, 0.67, 1),
        Leave = CubicBezierEase.Of(0, 0, 0, 1),
        EffectSpring = new SpringSet(Damping: 1, Fast: 3800, Default: 1600, Slow: 500),
        CountNumbers = false,
        Depth = true,
    };

    /// <summary>
    /// Depth, with the 3D scenes left swaying slowly. The camera never rests, so this is the
    /// style that costs most while nothing changes: use it on a screen you are showing someone, not beside a game.
    /// </summary>
    public static readonly MotionProfile Showcase = new()
    {
        Id = "showcase",
        Name = "Showcase",
        Summary = "Depth, with the 3D scenes swaying slowly all the time. The one for showing off.",
        Fast = Ms(167), Base = Ms(250), Slow = Ms(333),
        Pulse = Ms(250),
        Stagger = Ms(30),
        Arrive = CubicBezierEase.Of(0, 0, 0, 1),
        Move = CubicBezierEase.Of(0.33, 0, 0.67, 1),
        Leave = CubicBezierEase.Of(0, 0, 0, 1),
        EffectSpring = new SpringSet(Damping: 1, Fast: 3800, Default: 1600, Slow: 500),
        CountNumbers = false,
        Depth = true,
        Ambient = true,
    };

    public static MotionProfile Default => Research;

    public static readonly IReadOnlyList<MotionProfile> All = [Research, Solid, Showcase, Still];

    /// <summary>The profile with this id. An unknown id, such as a dropped draft saved by an older build, gives the default.</summary>
    public static MotionProfile Find(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Default;
}
