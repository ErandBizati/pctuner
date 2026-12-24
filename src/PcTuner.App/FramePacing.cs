namespace PcTuner.App;

/// <summary>Everything that decides how often the exploded drawing is drawn, at one moment.</summary>
/// <param name="Seen">The drawing can be seen: its view is open and the window is not minimised, covered, on another desktop or on a display that is off (see <see cref="Presence"/> for how sure each of those is; a window that only seems covered is still drawn once for one reading in five).</param>
/// <param name="Permitted">Animation is allowed at all: on in Windows, not Off in settings, not on battery or a remote session.</param>
/// <param name="Mode">The user's choice of when animations play.</param>
/// <param name="Focused">This window has the keyboard.</param>
/// <param name="Travel">The motion style lets things move (every style but Still).</param>
/// <param name="Spin">When fans and wires keep moving: "focused", "always" or "samples" (<see cref="CockpitSettings.Spin"/>).</param>
/// <param name="Pace">How smoothly: "full", "calm" or "still" (<see cref="CockpitSettings.Pace"/>).</param>
/// <param name="Drifting">The camera moves by itself (the turntable, or the Showcase style).</param>
/// <param name="Handled">The user is turning or zooming it, or parts are on their way out or back: movement someone asked for and is watching.</param>
/// <param name="Settling">A reading has just landed and bars, tiles and colours are on their way to it.</param>
public readonly record struct SceneMoment(
    bool Seen, bool Permitted, MotionMode Mode, bool Focused, bool Travel, string Spin, string Pace,
    bool Drifting = false, bool Handled = false, bool Settling = false);

/// <summary>
/// How many pictures of the exploded drawing are made in a second. A picture costs the same whatever changed
/// in it (measured: 0.12 to 0.2% of an RTX 2070 SUPER's 3D engine and about 0.03% of a 16-thread processor
/// each, per monitor the window touches), so the number of pictures is the whole cost, and this is where it
/// is decided:
///
/// - not seen: none at all, not even one per reading;
/// - motion not allowed, or the pace is Still: one finished picture per reading (0 here: no loop);
/// - while the user handles it (a drag, the wheel, pulling it apart): as fast as the display, briefly;
/// - otherwise only while something is to move (fans and wires, the turntable, a reading settling), at the
///   pace chosen, and at half that or less when another window has the keyboard.
///
/// Before this the drawing was made 64 to 72 times a second on a 144 Hz display whenever it moved, in the
/// background too, and a covered window cost what a visible one did.
///
/// The paces below 60 are ones a Windows timer can keep: it ticks every 15.6 ms, so 16, 8 and 32 pictures a
/// second (every 4th, 8th and 2nd tick) come out as asked, where 20, 10 and 30 came out as 16, 9 and 21.
/// </summary>
public static class FramePacing
{
    /// <summary>"As fast as the display": every frame of a 60 Hz display, every second one of 120 or 144 Hz.</summary>
    public const int Display = 90;
    /// <summary>The Full pace while another window has the keyboard.</summary>
    public const int FullBackground = 32;
    /// <summary>The Calm pace, the default: fans and wires visibly turn and flow, at well under half the cost.</summary>
    public const int Calm = 16;
    /// <summary>The Calm pace while another window has the keyboard.</summary>
    public const int CalmBackground = 8;

    /// <summary>At or under this many pictures a second a timer asks for them; above it the display's own beat does.</summary>
    public const int TimerUpTo = 32;

    /// <summary>
    /// How long a timer is set for to keep a pace. A little short of the pace's own interval: Windows rounds a
    /// timer up to its next tick, so one set for exactly four ticks fires on the fifth.
    /// </summary>
    public static TimeSpan TimerInterval(int pace) => TimeSpan.FromMilliseconds(Math.Max(1, 1000.0 / pace - 3));

    /// <summary>Whether the drawing may move by itself at all right now. When not, each reading is one finished picture.</summary>
    public static bool MayAnimate(in SceneMoment m) =>
        m.Seen && m.Permitted && m.Travel && (m.Mode == MotionMode.Always || m.Focused || m.Spin == "always");

    /// <summary>Whether fans and wires keep moving between readings.</summary>
    public static bool Spinning(in SceneMoment m) => m.Pace != "still" && m.Spin switch { "always" => true, "focused" => m.Focused, _ => false };

    /// <summary>Pictures to make in a second, at most. 0 means no loop: nothing while unseen, else one picture when a reading lands.</summary>
    public static int FramesPerSecond(in SceneMoment m)
    {
        if (!MayAnimate(m)) return 0;
        if (m.Handled) return Display;
        if (m.Pace == "still") return 0;
        if (!Spinning(m) && !m.Drifting && !m.Settling) return 0;
        return (m.Pace, m.Focused) switch
        {
            ("full", true) => Display,
            ("full", false) => FullBackground,
            (_, true) => Calm,
            _ => CalmBackground,
        };
    }

    /// <summary>
    /// The furthest something that repeats (a fan's blades, the marks on a wire) may move between two pictures:
    /// well under half the way to where the next one stood, or at a low pace it would seem to stand still or
    /// run backwards. <paramref name="wanted"/> is the step its speed asks for and <paramref name="period"/>
    /// the distance from one to the next.
    /// </summary>
    public static double Step(double wanted, double period) => Math.Clamp(wanted, -0.4 * period, 0.4 * period);
}

/// <summary>
/// Whether anyone can see the window, decided from what Windows says about it. Kept apart from the calls that
/// ask Windows, so the rule can be tested: a stale picture in a window someone is looking at is worse than a
/// picture drawn for nobody, so every sign that can be wrong has something that overrules it.
/// </summary>
public static class Presence
{
    public enum Sight
    {
        /// <summary>It can be seen, or nothing says otherwise.</summary>
        Seen,
        /// <summary>
        /// Other windows seem to cover all of it. That is worked out from their outlines and styles, and a
        /// window can be see-through without saying so, so this is not proof: a reading is still shown every
        /// <see cref="GlimpseEvery"/> seconds.
        /// </summary>
        Covered,
        /// <summary>Windows itself says nobody can: minimised, on another desktop, the display off, the session locked.</summary>
        Unseen,
    }

    /// <param name="Minimised">The window is minimised.</param>
    /// <param name="Cloaked">Windows keeps it from the screen (another virtual desktop).</param>
    /// <param name="DisplayOff">The last word from Windows was that the display is off.</param>
    /// <param name="Locked">The last word from Windows was that the session is locked.</param>
    /// <param name="Covered">Opaque windows above it leave none of it showing, as far as their outlines tell.</param>
    /// <param name="Remote">The session is a remote one: the display that is "off" is not the one being looked at.</param>
    /// <param name="Touched">The pointer or the keyboard was used inside the window a moment ago.</param>
    public readonly record struct Signs(bool Minimised, bool Cloaked, bool DisplayOff, bool Locked, bool Covered, bool Remote, bool Touched);

    /// <summary>While only covered, one reading in this many is shown all the same.</summary>
    public const int GlimpseEvery = 5;

    /// <summary>For how long after the pointer or keyboard was used inside the window it counts as seen whatever else is said.</summary>
    public const double TouchedSeconds = 3;

    public static Sight Of(in Signs s)
    {
        if (s.Minimised || s.Cloaked) return Sight.Unseen;
        // Someone is using it: whatever said it could not be seen was wrong, or is out of date.
        if (s.Touched) return Sight.Seen;
        if (s.Locked || s.DisplayOff && !s.Remote) return Sight.Unseen;
        return s.Covered ? Sight.Covered : Sight.Seen;
    }

    /// <summary>Whether a reading is shown although the window counts as hidden: now and then while it is only covered.</summary>
    /// <param name="heldBack">How many readings in a row were not shown.</param>
    public static bool Glimpse(Sight sight, int heldBack) => sight == Sight.Covered && heldBack >= GlimpseEvery - 1;
}

/// <summary>Whether other windows hide this one completely. Plain rectangles, so it can be checked without a desktop.</summary>
public static class Occlusion
{
    /// <summary>
    /// Whether a window with these extended styles and this window class hides what is behind it, as far as
    /// can be told from outside. Layered and click-through windows never count. One that an app composes
    /// itself (no redirection bitmap) may be see-through, and nothing says so, so it counts only when it is a
    /// browser's or a browser-built app's own frame (Chrome, Edge, and everything made with Electron), which
    /// is what most often lies over a dashboard left open and is opaque unless it is layered as well.
    /// </summary>
    public static bool Hides(long extendedStyle, string windowClass)
    {
        const long Layered = 0x80000, ClickThrough = 0x20, SelfComposed = 0x200000;
        if ((extendedStyle & (Layered | ClickThrough)) != 0) return false;
        return (extendedStyle & SelfComposed) == 0 || windowClass.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
    }

    /// <summary>A rectangle in screen pixels: left, top, right, bottom.</summary>
    public readonly record struct Box(int Left, int Top, int Right, int Bottom)
    {
        public bool Empty => Right <= Left || Bottom <= Top;
    }

    /// <summary>
    /// True when the opaque windows <paramref name="above"/> leave no pixel of <paramref name="window"/> showing.
    /// What is left of the window is kept as a list of rectangles and each window above takes its bite; a
    /// pathological desktop that shatters it into very many pieces counts as visible, the safe answer.
    /// </summary>
    public static bool Covered(Box window, IEnumerable<Box> above)
    {
        if (window.Empty) return false;
        List<Box> left = [window], next = [];
        foreach (var cover in above)
        {
            if (cover.Empty) continue;
            next.Clear();
            foreach (var piece in left) Subtract(piece, cover, next);
            (left, next) = (next, left);
            if (left.Count == 0) return true;
            if (left.Count > 512) return false;
        }
        return false;
    }

    /// <summary>
    /// Where a maximized window should stand on a monitor, given the monitor and its working area (what the
    /// taskbar leaves).
    ///
    /// Left to itself Windows makes a maximized window larger than the working area by its resize border on
    /// every side, so that the border is off the screen. On a desk with several monitors those few pixels are
    /// on the neighbours, and WPF draws a window once for every monitor it touches: the whole Cockpit was drawn
    /// two to four times for pixels nobody can see (measured on the development PC: 9% of the graphics card
    /// on one monitor, 18% touching two, 36% touching four).
    ///
    /// Asking for exactly the working area does not help, and nor does a pixel more: Windows recognises a
    /// window that fills it and adds the border again (tried, on Windows 11). One row of pixels less at the
    /// bottom is left alone. So a maximized PcTuner stops one pixel short of the taskbar, and stays on one monitor.
    /// </summary>
    public static Box Maximized(Box work) => work.Bottom - work.Top > 1 ? work with { Bottom = work.Bottom - 1 } : work;

    /// <summary>
    /// Where a maximized window should stand on this monitor, or null to leave it to Windows.
    ///
    /// Windows reads the size an app asks for as if it were meant for the primary monitor: in a direction in
    /// which it is at least the primary monitor's size, the difference between the two monitors is added. On
    /// a monitor that is the primary one, or no larger than it in either direction, the size asked for is
    /// used as it is (the one direction that can match, an equal width, has nothing added). On a monitor
    /// larger than the primary one a size "one row short" cannot be asked for at all: it would come out
    /// larger than the monitor. There Windows' own maximized size is kept: right, at the old cost of touching
    /// the neighbours. Reasoned from Windows' documented rule; only monitors of one size were there to try.
    /// </summary>
    public static Box? MaximizedOn(Box monitor, Box work, bool primary, int primaryWidth, int primaryHeight)
    {
        bool fits = primary || monitor.Right - monitor.Left <= primaryWidth && monitor.Bottom - monitor.Top <= primaryHeight;
        return fits ? Maximized(work) : null;
    }

    /// <summary>Adds to <paramref name="into"/> the parts of <paramref name="piece"/> that <paramref name="cover"/> does not hide: up to four.</summary>
    private static void Subtract(Box piece, Box cover, List<Box> into)
    {
        if (cover.Left >= piece.Right || cover.Right <= piece.Left || cover.Top >= piece.Bottom || cover.Bottom <= piece.Top)
        {
            into.Add(piece);
            return;
        }
        if (cover.Top > piece.Top) into.Add(piece with { Bottom = cover.Top });
        if (cover.Bottom < piece.Bottom) into.Add(piece with { Top = cover.Bottom });
        int top = Math.Max(piece.Top, cover.Top), bottom = Math.Min(piece.Bottom, cover.Bottom);
        if (cover.Left > piece.Left) into.Add(new Box(piece.Left, top, cover.Left, bottom));
        if (cover.Right < piece.Right) into.Add(new Box(cover.Right, top, piece.Right, bottom));
    }
}
