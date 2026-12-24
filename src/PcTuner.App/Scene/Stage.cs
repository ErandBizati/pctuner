using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The engine under the exploded view: a drawing sheet, a camera without perspective that orbits what stands
/// on it, flat light, parts that slide between their place and where they are pulled out to, callouts with
/// leader lines, and picking (which object is under the pointer). A scene derives from this, builds its
/// parts, sets targets when data lands and moves towards them in <see cref="Frame"/>.
///
/// There is no perspective because a technical drawing has none: lines keep one width, parallel edges stay
/// parallel, and a part is the same size wherever it is pulled to.
///
/// When frames are drawn follows the dashboard's motion rules, not the scene's wishes, and how many is
/// decided in one place, <see cref="FramePacing"/>, because the number of pictures is what the drawing costs:
///
/// - the window cannot be seen (minimised, covered, another desktop, display off): nothing is drawn at all,
///   but for one finished picture for one reading in five while it only seems covered;
/// - motion off, or the pace Still: a sample lands, everything jumps to its new place, one frame is drawn;
/// - otherwise frames are drawn for a short settle after each sample, then the scene is still;
/// - while things are to keep moving (<see cref="CockpitSettings.Spin"/>: by default, whenever the window has
///   the focus) frames are drawn all the time, at the pace chosen (<see cref="CockpitSettings.Pace"/>: by
///   default 16 a second, 8 in the background);
/// - <see cref="MotionProfile.Ambient"/> adds a slow sway of the camera.
///
/// Dragging turns the camera, all the way round and underneath; the wheel moves it in or out and the middle
/// button moves it along. That works in every mode, as smoothly as the display allows, and only while the
/// pointer is doing it.
///
/// Nothing here is made for one point of view. The light turns with the camera, so a box reads as three flat
/// tones from every side; the drawing is fitted to the sheet by what it measures from where it is seen; and
/// callouts, which have set places in the view the scene was composed for, stand in a column at whichever side
/// of the drawing is nearer once the camera has left it.
/// </summary>
public abstract class Stage : Grid
{
    /// <summary>
    /// The most frames drawn in a second, at the Full pace and while the user handles the drawing. Frames then
    /// arrive on the display's own beat, so the rate actually drawn is the display's rate divided by a whole
    /// number: 60 on a 60 or 120 Hz display, 72 on 144 Hz, 82 on 165 Hz. A lower cap (60 was tried) falls to
    /// 48 on a 144 Hz display, which is why this is not 60. The lower paces are kept by a timer instead.
    /// </summary>
    public const double MaxFramesPerSecond = FramePacing.Display;
    private const double SettleSeconds = 0.45;
    private const double SwayDegrees = 7, SwaySeconds = 46;
    private const double MinPitch = -60, MaxPitch = 88;
    private const double ColumnRoom = 158; // pixels for a column of callouts
    private const double TurnPause = 3; // seconds the turntable waits after it was last touched
    private const double CameraDistance = 60;
    private const double PartStiffness = 70, PartDamping = 0.78, PartStagger = 0.055;

    /// <summary>One rigid piece of the machine. Everything in it moves together along the line it is pulled out on.</summary>
    protected sealed class Part
    {
        /// <summary>How far the part is from where it belongs when it is pulled out.</summary>
        public required Vector3D Pull;
        /// <summary>Its turn. The highest leaves first and goes back last, so nothing passes through anything.</summary>
        public required int Order;
        public readonly TranslateTransform3D Place = new();
        /// <summary>Centre lines from where the part belongs to where it is; they grow as the part leaves.</summary>
        public readonly List<ScaleTransform3D> Lines = [];
        public readonly List<GeometryModel3D> Models = [];
        /// <summary>How far out it is now: 0 in its place, 1 pulled out.</summary>
        public double Out;
        public double Speed, Wait;

        public void Settle()
        {
            Place.OffsetX = Pull.X * Out;
            Place.OffsetY = Pull.Y * Out;
            Place.OffsetZ = Pull.Z * Out;
            double drawn = Math.Max(0.001, Out);
            foreach (var line in Lines) line.ScaleX = line.ScaleY = line.ScaleZ = drawn;
        }
    }

    /// <summary>Text beside the drawing, joined by a leader line to the thing it describes (or just standing by it).</summary>
    protected sealed class Callout
    {
        public required FrameworkElement Text;
        /// <summary>The part it belongs to, whose movement it follows.</summary>
        public Part? On;
        /// <summary>The point described, with the part in its place.</summary>
        public Point3D At;
        /// <summary>
        /// From that point to the near corner of the text, in scene units, up being positive. Text to the left
        /// of the point ends there and text to the right starts there; text above it stands on that height and
        /// text below it hangs from it.
        /// </summary>
        public Vector Away;
        /// <summary>The same two while the machine is put together, where other room is free. Null when they serve both.</summary>
        public (Point3D At, Vector Away)? Home;
        /// <summary>The colour of the leader line, or null for text without one.</summary>
        public Pen? Leader;
        public Brush? Dot;
        public bool Shown = true;
        /// <summary>For text without a leader: which way out of the machine it stands, and how much it matters when two want one place.</summary>
        public Vector3D Outward;
        public int Weight;
        /// <summary>Where it stands by once the camera has left the composed view, if not where it did.</summary>
        public Point3D? Turned;
        /// <summary>Half the width of the thing it stands by, across the way out.</summary>
        public double Half;
        /// <summary>It explains how to read the drawing rather than giving a reading.</summary>
        public bool Key;
        public readonly TranslateTransform Place = new();

        // Where it stands now: 0 in its composed place, -1 or 1 in the column on the left or the right. It fades
        // out of one and into another, and slides within one.
        internal int Side;
        internal double Solid = 1, Y = double.NaN;
    }

    // One visual for every leader line, drawn afresh when the view moves: no layout, and no element per line.
    private sealed class LeaderLayer : FrameworkElement
    {
        private readonly DrawingVisual _lines = new();
        public LeaderLayer()
        {
            IsHitTestVisible = false;
            AddVisualChild(_lines);
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _lines;
        public DrawingContext Open() => _lines.RenderOpen();
    }

    private readonly OrthographicCamera _camera = new() { NearPlaneDistance = 1, FarPlaneDistance = CameraDistance * 2, UpDirection = new Vector3D(0, 1, 0) };
    private readonly Model3DGroup _models = new();
    private readonly Canvas _labels = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly LeaderLayer _leaders = new();
    private readonly Dictionary<GeometryModel3D, string> _tags = [];
    private readonly Dictionary<GeometryModel3D, Material> _inks = [];
    private readonly List<Part> _parts = [];
    private readonly List<Callout> _callouts = [];
    private readonly Viewport3D _viewport;

    private readonly DirectionalLight _sun = new() { Color = Color.FromRgb(0xA4, 0xA4, 0xA0) };
    private readonly HashSet<GeometryModel3D> _centreLines = [];
    private List<(Part? Part, Rect3D Box)>? _extent;

    private double _yaw, _pitch, _zoom = 1;             // where the camera is
    private readonly double _setYaw, _setPitch;         // the view the scene was composed for
    private double _homeYaw, _homePitch, _homeZoom = 1; // the view it opens with: that one, or the user's own
    private double _wantYaw, _wantPitch, _wantZoom = 1; // where it is heading
    private Vector _pan, _wantPan;                      // scene units across and up
    private double _away;                               // 0 in the composed view, 1 well out of it
    private double _restless;                           // seconds until the turntable goes on
    private double _sway;
    private readonly Thickness _room;                   // scene units round the drawing in the composed view
    private double _pixel = 0.02;                       // scene units in one pixel
    private Thickness _inset;

    private TimeSpan _lastFrame;
    private int _pace;                                  // pictures a second being asked for; 0 when none
    private System.Windows.Threading.DispatcherTimer? _timer;
    private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();
    private double _settleLeft, _settleLong = SettleSeconds;
    private double _handled;                            // seconds more to count as handled by the user
    private bool _partsMoving;
    private Point? _dragFrom;
    private string? _hover;
    private bool _pulled = true;

    /// <summary>Seconds since the scene was made, advanced only while frames are drawn.</summary>
    protected double Clock { get; private set; }

    /// <summary>
    /// How fast anything that keeps turning should go right now, 0 to 1. Where frames come in short bursts
    /// (the default style) it rises and falls within each burst, so a fan turns a little and comes to rest
    /// with every sample instead of starting and stopping dead.
    /// </summary>
    protected double Pace { get; private set; } = 1;

    /// <summary>The object under the pointer changed; null when it left them all.</summary>
    public event Action<string?>? Hovered;

    /// <summary>An object was clicked.</summary>
    public event Action<string>? Picked;

    /// <summary>How the user wants the drawing.</summary>
    protected CockpitSettings Options { get; }

    /// <param name="room">Scene units to leave round the drawing for its callouts, in the view it is composed for.</param>
    protected Stage(double yaw, double pitch, Thickness room, CockpitSettings options)
    {
        Options = options;
        _setYaw = yaw;
        _setPitch = pitch;
        _homeYaw = options.HomeYaw ?? yaw;
        _homePitch = options.HomePitch ?? pitch;
        _homeZoom = options.HomeZoom ?? 1;
        (_yaw, _pitch, _zoom) = (_wantYaw, _wantPitch, _wantZoom) = (_homeYaw, _homePitch, _homeZoom);
        _room = room;
        _pulled = !options.StartTogether;

        // No shine, and a light that turns with the camera, so that a box reads as three flat tones: the top full
        // strength, the side facing left four fifths of it, the side facing the viewer three fifths. A second one
        // straight from below does for undersides what the first does for tops.
        _models.Children.Add(new AmbientLight(Color.FromRgb(0x7A, 0x7A, 0x7E)));
        _models.Children.Add(_sun);
        _models.Children.Add(new DirectionalLight(Color.FromRgb(0x82, 0x82, 0x80), new Vector3D(0, 1, 0)));

        _viewport = new Viewport3D { Camera = _camera, ClipToBounds = true };
        _viewport.Children.Add(new ModelVisual3D { Content = _models });

        Children.Add(new System.Windows.Shapes.Rectangle { Fill = Look.Sheet, IsHitTestVisible = false });
        if (options.Grid) Children.Add(new System.Windows.Shapes.Rectangle { Fill = Look.SheetGrid, IsHitTestVisible = false });
        Children.Add(_viewport);
        Children.Add(_leaders);
        Children.Add(_labels);

        ClipToBounds = true;
        Background = Brushes.Transparent;
        SizeChanged += (_, _) => { PlaceCamera(); PlaceCallouts(); };
        IsVisibleChanged += (_, _) => Wake();
        Unloaded += (_, _) => StopTicking();
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
            _dragFrom = e.GetPosition(this);
            _dragged = false;
            _panning = e.ChangedButton == MouseButton.Middle || Keyboard.Modifiers == ModifierKeys.Shift;
            CaptureMouse();
        };
        MouseUp += (_, e) => { if (e.ChangedButton is MouseButton.Left or MouseButton.Middle) Release(e.GetPosition(this), e.ChangedButton); };
        // Alt+Tab or a prompt mid-drag: the button never comes up here, so the drag ends with the capture.
        LostMouseCapture += (_, _) => _dragFrom = null;
        MouseMove += (_, e) => Pointer(e.GetPosition(this));
        MouseLeave += (_, _) => SetHover(null);
        MouseWheel += (_, e) => { _wantZoom = Math.Clamp(_wantZoom * (e.Delta > 0 ? 1.11 : 0.9), CockpitSettings.Farthest, CockpitSettings.Nearest); Nudge(); };
        MouseRightButtonUp += (_, _) => GoHome();
        PlaceCamera();
    }

    /// <summary>The view the Cockpit opens with and a right click returns to.</summary>
    public void GoHome() => Turn(_homeYaw, _homePitch, _homeZoom);

    /// <summary>Turns the camera to look from here, the shorter way round.</summary>
    public void Turn(double yaw, double pitch, double zoom = 1)
    {
        _wantYaw = _yaw + Wrap(yaw - _yaw);
        _wantPitch = pitch;
        _wantZoom = zoom;
        _wantPan = default;
        _restless = TurnPause;
        Nudge();
    }

    /// <summary>The view now, for keeping as the one to open with; and taking one as that.</summary>
    public (double Yaw, double Pitch, double Zoom) View
    {
        get => (Wrap(_wantYaw), _wantPitch, _wantZoom);
        set => (_homeYaw, _homePitch, _homeZoom) = value;
    }

    /// <summary>Takes the place of another drawing of the same machine without starting over: same view, same state.</summary>
    protected void Continue(Stage other)
    {
        (_yaw, _pitch, _zoom, _pan) = (other._yaw, other._pitch, other._zoom, other._pan);
        (_wantYaw, _wantPitch, _wantZoom, _wantPan) = (other._wantYaw, other._wantPitch, other._wantZoom, other._wantPan);
        (_inset, _covered, _pulled, _restless) = (other._inset, other._covered, other._pulled, TurnPause);
        foreach (var part in _parts)
        {
            (part.Out, part.Speed, part.Wait) = (_pulled ? 1 : 0, 0, 0);
            part.Settle();
        }
        PlaceCamera();
    }

    // The same direction between -180 and 180 degrees.
    private static double Wrap(double degrees) => degrees - 360 * Math.Round(degrees / 360);

    /// <summary>The list that lies over the top left corner of the drawing: callouts keep clear of it.</summary>
    public Size Covered
    {
        get => _covered;
        set
        {
            if (value == _covered) return;
            _covered = value;
            PlaceCamera();
            PlaceCallouts();
        }
    }
    private Size _covered;

    /// <summary>Room to leave at the edges for what lies over the drawing. The drawing is centred in the rest.</summary>
    public Thickness Inset
    {
        get => _inset;
        set
        {
            _inset = value;
            PlaceCamera();
            PlaceCallouts();
        }
    }

    // --- building a scene ---

    /// <summary>A part that can be pulled out by <paramref name="pull"/>. Build it where it belongs; it moves by itself.</summary>
    protected Part AddPart(Vector3D pull, int order)
    {
        var part = new Part { Pull = pull, Order = order, Out = _pulled ? 1 : 0 };
        part.Settle();
        _parts.Add(part);
        return part;
    }

    /// <summary>Adds what was drafted to a part. <paramref name="tag"/> makes it pickable; <paramref name="inner"/> moves it within the part.</summary>
    protected void Add(Draft draft, Part? part, string? tag = null, Transform3D? inner = null)
    {
        foreach (var (material, mesh) in draft.Fills) Add(mesh, material, part, tag, inner);
        if (draft.DarkLines is { } dark) _inks[Add(dark, Look.InkDark, part, tag, inner)] = Look.InkDark;
        if (draft.LightLines is { } light) _inks[Add(light, Look.InkLight, part, tag, inner)] = Look.InkLight;
    }

    protected GeometryModel3D Add(MeshGeometry3D mesh, Material material, Part? part, string? tag = null, Transform3D? inner = null)
    {
        Transform3D place = Transform3D.Identity;
        if (part is not null && inner is not null)
        {
            var both = new Transform3DGroup();
            both.Children.Add(inner);
            both.Children.Add(part.Place);
            place = both;
        }
        else if (part is not null) place = part.Place;
        else if (inner is not null) place = inner;

        var model = new GeometryModel3D(mesh, material) { Transform = place };
        _models.Children.Add(model);
        _extent = null;
        part?.Models.Add(model);
        if (tag is not null) _tags[model] = tag;
        return model;
    }

    /// <summary>Adds lines to be drawn as ink: they light up with the rest of what they are tagged with.</summary>
    protected GeometryModel3D AddInk(MeshGeometry3D mesh, Ink ink, Part? part, string? tag = null, Transform3D? inner = null)
    {
        var material = ink == Ink.Light ? Look.InkLight : Look.InkDark;
        var model = Add(mesh, material, part, tag, inner);
        _inks[model] = material;
        return model;
    }

    /// <summary>
    /// Draws a part's centre line: from <paramref name="seat"/>, through any corners, to where the part ends up.
    /// It is drawn once at full length and scaled from the seat, so it grows exactly as fast as the part leaves.
    /// </summary>
    protected void AddCentreLine(Part part, Point3D seat, params Point3D[] through) => AddCentreLine(part, seat, null, through);

    /// <summary>The same for a part that comes off another, <paramref name="carrier"/>, which is itself pulled out: the line runs between the two.</summary>
    protected void AddCentreLine(Part part, Point3D seat, Part? carrier, params Point3D[] through)
    {
        if (!Options.CentreLines) return;
        var draft = new Draft();
        Point3D from = seat;
        foreach (var to in (Point3D[])[.. through, seat + part.Pull - (carrier?.Pull ?? default)])
        {
            draft.Centre(from, to);
            from = to;
        }
        if (draft.LightLines is not { } lines) return;
        var grow = new ScaleTransform3D(new Vector3D(1, 1, 1), seat);
        Transform3D place = grow;
        if (carrier is not null)
        {
            var both = new Transform3DGroup();
            both.Children.Add(grow);
            both.Children.Add(carrier.Place);
            place = both;
        }
        var model = new GeometryModel3D(lines, Look.InkCentre) { Transform = place };
        _models.Children.Add(model);
        _centreLines.Add(model);
        part.Models.Add(model);
        part.Lines.Add(grow);
        part.Settle();
    }

    /// <summary>Takes a part out of the scene for good.</summary>
    protected void Remove(Part part)
    {
        foreach (var model in part.Models)
        {
            _models.Children.Remove(model);
            _tags.Remove(model);
            _inks.Remove(model);
            _centreLines.Remove(model);
        }
        _extent = null;
        _parts.Remove(part);
    }

    /// <summary>Takes a model out of the scene, or puts it back. What is not shown costs nothing to draw.</summary>
    protected void Show(GeometryModel3D model, bool shown)
    {
        bool present = _models.Children.Contains(model);
        _extent = null;
        if (shown && !present) _models.Children.Add(model);
        else if (!shown && present) _models.Children.Remove(model);
    }

    protected void SetTag(GeometryModel3D model, string? tag)
    {
        if (tag is null) _tags.Remove(model);
        else _tags[model] = tag;
    }

    /// <summary>Gives everything tagged <paramref name="from"/> the tag <paramref name="to"/>.</summary>
    protected void Retag(string from, string to)
    {
        foreach (var model in _tags.Where(t => t.Value == from).Select(t => t.Key).ToList()) _tags[model] = to;
    }

    /// <summary>
    /// Adds text to the drawing. It is ordinary text laid over the picture, so it stays sharp and the same
    /// size wherever the camera goes. It must not carry an effect (a drop shadow, say): WPF shades it again
    /// every frame the text moves, which measured as dropped frames.
    /// </summary>
    protected Callout AddCallout(Callout callout)
    {
        callout.Text.RenderTransform = callout.Place;
        // A reading may have to stand in front of a part: the sheet shows through it, but not enough to spoil it.
        if (callout.Leader is not null && callout.Text is Panel { Background: null } text) text.Background = Look.Solid(Color.FromArgb(0xC4, Look.SheetColor.R, Look.SheetColor.G, Look.SheetColor.B));
        // Text to the left of its point ends there, so it must move when its width does.
        callout.Text.SizeChanged += (_, _) => PlaceCallouts();
        _labels.Children.Add(callout.Text);
        _callouts.Add(callout);
        return callout;
    }

    protected void Remove(Callout callout)
    {
        _labels.Children.Remove(callout.Text);
        _callouts.Remove(callout);
    }

    // --- what a scene overrides ---

    /// <summary>
    /// Moves everything towards its target. <paramref name="dt"/> is the time since the last frame, in
    /// seconds; <paramref name="snap"/> means motion is off and everything goes straight to where it belongs.
    /// </summary>
    protected abstract void Frame(double dt, bool snap);

    /// <summary>The ink for things with this tag when something is wrong with them, or null when nothing is.</summary>
    protected virtual Material? MarkFor(string tag) => null;

    /// <summary>How quickly a value closes on its target: the share of the gap covered in <paramref name="dt"/> seconds.</summary>
    protected static double Ease(double dt, double perSecond = 9) => 1 - Math.Exp(-dt * perSecond);

    /// <summary>Call when new data has been taken in: draws the settle, or one frame when motion is off.</summary>
    protected void Changed()
    {
        Settle(SettleSeconds);
        Wake();
    }

    /// <summary>Called by the window when a motion setting changes, so a loop never outlives its permission.</summary>
    public void SetDrift() => Wake();

    /// <summary>Whether the machine is pulled apart or put together.</summary>
    public bool Pulled
    {
        get => _pulled;
        set
        {
            if (value == _pulled) return;
            _pulled = value;
            Dispatch();
        }
    }

    /// <summary>Called when the view is opened: the machine is whole for a moment, then comes apart.</summary>
    public void Enter()
    {
        (_wantYaw, _wantPitch, _wantZoom, _wantPan) = (_homeYaw, _homePitch, _homeZoom, default);
        (_yaw, _pitch, _zoom, _pan, _restless) = (_homeYaw, _homePitch, _homeZoom, default, TurnPause);
        if (MayAnimate && !Still && _pulled && Options.Opening)
        {
            _yaw = _homeYaw - 10;
            foreach (var part in _parts)
            {
                (part.Out, part.Speed) = (0, 0);
                part.Settle();
            }
        }
        Dispatch();
    }

    /// <summary>Sends every part on its way, one after another.</summary>
    private void Dispatch()
    {
        int last = _parts.Count > 0 ? _parts.Max(p => p.Order) : 0;
        foreach (var part in _parts) part.Wait = PartStagger * (_pulled ? last - part.Order : part.Order);
        Settle(0.9);
        _handled = Math.Max(_handled, 0.9);
        _partsMoving = true;
        Wake();
    }

    // --- frames ---

    // Where things stand, for the one place that decides how often to draw.
    private SceneMoment Moment => new(
        Seen: IsVisible && !Motion.Suspended, Permitted: Motion.Permitted, Mode: Motion.Mode, Focused: Motion.Focused,
        Travel: Motion.Profile.Travel, Spin: Options.Spin, Pace: Options.Pace, Drifting: Drifting,
        Handled: _dragFrom is not null || _handled > 0 || _partsMoving, Settling: _settleLeft > 0);

    // A style in which nothing slides gets each sample as one finished picture, like motion off.
    private bool MayAnimate => FramePacing.MayAnimate(Moment);

    // Whether fans and wires keep moving between readings. "While focused" means this window, even when the
    // rest of the dashboard is allowed to animate in the background.
    private bool Spinning => FramePacing.Spinning(Moment);

    private bool Still => Options.Pace == "still";

    // Whether the camera moves by itself. That needs frames too, but says nothing about the fans.
    private bool Drifting => !Still && (Motion.Profile.Ambient || TurnSpeed > 0);

    // Degrees a second.
    private double TurnSpeed => Options.Turntable switch { "slow" => 6, "fast" => 18, _ => 0 };

    private void Settle(double seconds)
    {
        if (seconds < _settleLeft) return;
        _settleLeft = _settleLong = seconds;
    }

    private void Wake()
    {
        var moment = Moment;
        if (!moment.Seen)
        {
            // Nobody can see it: nothing is drawn, and the next reading after it is seen again puts it right.
            // Except for the one picture now and then while it only seems covered.
            StopTicking();
            if (Motion.Glimpse && IsVisible) Land(0);
            return;
        }
        int pace = FramePacing.FramesPerSecond(moment);
        if (pace == 0)
        {
            // Motion is off, or there is nothing to move: one frame, everything in place.
            StopTicking();
            Land(0);
            return;
        }
        Drive(pace);
    }

    /// <summary>
    /// Asks for frames at this pace. Up to <see cref="FramePacing.TimerUpTo"/> a second a timer does, so the app
    /// is woken only for the pictures it makes; above that the display's own beat does, which is the only way to
    /// be smooth, and costs a call for every frame of the display.
    /// </summary>
    private void Drive(int pace)
    {
        if (pace == _pace) return;
        StopTicking();
        _pace = pace;
        _lastFrame = TimeSpan.Zero;
        if (pace > FramePacing.TimerUpTo)
        {
            CompositionTarget.Rendering += OnDisplayFrame;
            return;
        }
        _timer ??= new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Render);
        _timer.Tick -= OnTimer;
        _timer.Tick += OnTimer;
        _timer.Interval = FramePacing.TimerInterval(pace);
        _timer.Start();
    }

    /// <summary>Puts everything exactly where it belongs and draws that.</summary>
    private void Land(double dt)
    {
        _yaw = _wantYaw; _pitch = _wantPitch; _zoom = _wantZoom; _pan = _wantPan;
        _sway = _swayShare = 0;
        _settleLeft = _handled = 0;
        _partsMoving = false;
        foreach (var part in _parts)
        {
            (part.Out, part.Speed, part.Wait) = (_pulled ? 1 : 0, 0, 0);
            part.Settle();
        }
        Frame(dt, snap: true);
        PlaceCamera();
        PlaceCallouts();
    }

    private void StopTicking()
    {
        if (_pace == 0) return;
        _pace = 0;
        CompositionTarget.Rendering -= OnDisplayFrame;
        _timer?.Stop();
    }

    /// <summary>The user did something to the view: it moves smoothly until it has arrived.</summary>
    private void Nudge()
    {
        Settle(0.6);
        _handled = Math.Max(_handled, 0.6);
        Wake();
    }

    private void OnTimer(object? sender, EventArgs e)
    {
        FrameMeter.CountWoken();
        Tick(_watch.Elapsed);
    }

    private void OnDisplayFrame(object? sender, EventArgs e)
    {
        FrameMeter.CountWoken();
        TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
        if (_lastFrame != TimeSpan.Zero && (now - _lastFrame).TotalSeconds < 1 / MaxFramesPerSecond) return;
        Tick(now);
    }

    private void Tick(TimeSpan now)
    {
        if (!MayAnimate)
        {
            StopTicking();
            Wake(); // lands everything where it belongs, or leaves it be while nobody can see it
            return;
        }
        if (_lastFrame != TimeSpan.Zero) DrawnGaps?.Add((now - _lastFrame).TotalMilliseconds);
        double dt = _lastFrame == TimeSpan.Zero ? 1.0 / Math.Max(_pace, 60) : Math.Min((now - _lastFrame).TotalSeconds, 0.1);
        _lastFrame = now;

        _partsMoving = MoveParts(dt);
        _settleLeft = Math.Max(0, _settleLeft - dt);
        _handled = Math.Max(0, _handled - dt);
        // The camera on its way somewhere is the user's doing too, however long it takes to arrive.
        if (Math.Abs(_wantYaw - _yaw) > 0.05 || Math.Abs(_wantPitch - _pitch) > 0.05 || Math.Abs(_wantZoom - _zoom) > 0.002 || (_wantPan - _pan).Length > 0.01)
            _handled = Math.Max(_handled, TurnSpeed > 0 && _dragFrom is null && _restless <= 0 ? 0 : 0.05);
        int pace = FramePacing.FramesPerSecond(Moment);
        if (pace == 0)
        {
            // Still again until the next sample: finish the move exactly, then stop asking for frames.
            Land(dt);
            StopTicking();
            return;
        }
        FrameMeter.CountDrawn();
        Drive(pace);
        Pace = Spinning ? 1 : Math.Sin(Math.PI * Math.Clamp(_settleLeft / _settleLong, 0, 1));

        Clock += dt;
        _restless = _dragFrom is not null || _hover is not null ? TurnPause : Math.Max(0, _restless - dt);
        if (_restless <= 0) _wantYaw += TurnSpeed * dt;
        bool swaying = Motion.Profile.Ambient && TurnSpeed <= 0 && _dragFrom is null;
        _swayShare += ((swaying ? 1 : 0) - _swayShare) * Ease(dt, swaying ? 0.8 : 7);
        _sway = SwayDegrees * _swayShare * Math.Sin(2 * Math.PI * Clock / SwaySeconds);
        double k = Ease(dt, 7);
        _yaw += (_wantYaw - _yaw) * k;
        _pitch += (_wantPitch - _pitch) * k;
        _zoom += (_wantZoom - _zoom) * k;
        _pan += (_wantPan - _pan) * k;
        Frame(dt, snap: false);
        PlaceCamera();
        PlaceCallouts(dt);
    }

    /// <summary>Moves the parts that are on their way. They travel on springs, so one called back mid-way turns round smoothly.</summary>
    private bool MoveParts(double dt)
    {
        bool moving = false;
        double to = _pulled ? 1 : 0;
        foreach (var part in _parts)
        {
            if (part.Out == to && part.Speed == 0) continue;
            moving = true;
            if (part.Wait > 0)
            {
                part.Wait -= dt;
                continue;
            }
            var (offset, speed) = Springs.Solve(part.Out - to, part.Speed, Math.Sqrt(PartStiffness), PartDamping, dt);
            part.Out = to + offset;
            part.Speed = speed;
            // Going home, a part stops where it meets its seat; it does not swing through it.
            if (!_pulled && part.Out < 0 || Springs.AtRest(offset, speed, 0.001)) (part.Out, part.Speed) = (to, 0);
            part.Settle();
        }
        return moving;
    }

    // --- camera ---

    private Vector3D _right = new(1, 0, 0), _up = new(0, 1, 0);

    private void PlaceCamera()
    {
        double angle = _yaw + _sway, height0 = Math.Clamp(_pitch, MinPitch, MaxPitch);
        double yaw = angle * Math.PI / 180, pitch = height0 * Math.PI / 180;
        var back = new Vector3D(Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), Math.Cos(yaw) * Math.Cos(pitch));
        _right = new Vector3D(Math.Cos(yaw), 0, -Math.Sin(yaw));
        _up = Vector3D.CrossProduct(back, _right);
        // From over the viewer's left shoulder, wherever the viewer stands.
        double by = (angle + 35) * Math.PI / 180;
        _sun.Direction = new Vector3D(0.52 * Math.Cos(by) - 0.2 * Math.Sin(by), -0.82, -0.52 * Math.Sin(by) - 0.2 * Math.Cos(by));

        double off = Math.Clamp((Math.Max(Math.Abs(Wrap(angle - _setYaw)), Math.Abs(height0 - _setPitch) * 1.2) - 12) / 28, 0, 1);
        _away = off * off * (3 - 2 * off);

        double width = Math.Max(1, ActualWidth), height = Math.Max(1, ActualHeight);
        double left = _inset.Left;
        double freeWidth = Math.Max(60, width - left - _inset.Right), freeHeight = Math.Max(60, height - _inset.Top - _inset.Bottom);
        _drawn = Measure();
        double x0 = _drawn.X - _room.Left, x1 = _drawn.Right + _room.Right, y0 = _drawn.Y - _room.Bottom, y1 = _drawn.Bottom + _room.Top;
        double composed = Math.Max((x1 - x0) / freeWidth, (y1 - y0) / freeHeight);
        // Out of the composed view, callouts stand in a column on either side, as wide as their text whatever the scale.
        double beside = Options.Callouts ? ColumnRoom * 2 : 40;
        double turned = Math.Max((x1 - x0) / Math.Max(60, freeWidth - beside), (y1 - y0) / freeHeight);
        Unit = 1 / (composed + (turned - composed) * _away);
        double columns = beside * _away, aside = 0;
        if (_covered.Width > 0)
            (Unit, aside) = Clear(Unit, width - _inset.Right - columns / 2, height - _inset.Bottom, freeWidth - columns, freeHeight, x0, x1, y0, y1);
        _pixel = 1 / (Unit * _zoom);
        _camera.Width = width * _pixel;
        // The middle of the drawing goes to the middle of the free space, which is not the middle of the control.
        double across = (x0 + x1) / 2 - ((left - _inset.Right) / 2 + aside * Math.Max(0, freeWidth - columns - (x1 - x0) * Unit) / 2) * _pixel - _pan.X;
        // Turned, it stands low on the sheet anyway, and leaves the top to the views and the list.
        double lower = Math.Max(0, freeHeight - (y1 - y0) * Unit) / 2 * Math.Max(0.8 * _away, aside);
        double upward = (y0 + y1) / 2 + ((_inset.Top - _inset.Bottom) / 2 + lower) * _pixel - _pan.Y;
        _camera.Position = new Point3D() + _right * across + _up * upward + back * CameraDistance;
        _camera.LookDirection = -back;
        _camera.UpDirection = _up;
    }

    /// <summary>
    /// How many pixels a unit may be, and how far the drawing goes from the middle of the free space
    /// towards its lower right corner (0 to 1), for no part to go behind the list in the upper left corner. It gives up a
    /// seventh of its size at most: in a very small window a little is hidden after all.
    /// </summary>
    private (double Unit, double Aside) Clear(double unit, double right, double bottom, double freeWidth, double freeHeight, double x0, double x1, double y0, double y1)
    {
        double wide = _covered.Width + 10, high = _covered.Height + 10, fits = unit;
        _outline.Clear();
        foreach (var (part, box) in _extent!)
        {
            var size = new Vector3D(box.SizeX, box.SizeY, box.SizeZ);
            var along = size.X >= size.Y && size.X >= size.Z ? new Vector3D(size.X, 0, 0) : size.Y >= size.Z ? new Vector3D(0, size.Y, 0) : new Vector3D(0, 0, size.Z);
            var rest = size - along;
            var from = new Vector3D(box.X, box.Y, box.Z);
            if (part is not null) from += part.Pull * part.Out;
            // Along the four long edges of its box: the corner of a leaning part's outline would claim far too much.
            for (int edge = 0; edge < 4; edge++)
            {
                bool first = (edge & 1) != 0, second = (edge & 2) != 0;
                var start = from + (along.X > 0 ? new Vector3D(0, first ? rest.Y : 0, second ? rest.Z : 0)
                    : along.Y > 0 ? new Vector3D(first ? rest.X : 0, 0, second ? rest.Z : 0) : new Vector3D(first ? rest.X : 0, second ? rest.Y : 0, 0));
                double x = Vector3D.DotProduct(start, _right), y = Vector3D.DotProduct(start, _up), dx = Vector3D.DotProduct(along, _right) / 6, dy = Vector3D.DotProduct(along, _up) / 6;
                for (int i = 0; i <= 6; i++) _outline.Add(new Point(x + dx * i, y + dy * i));
            }
        }
        foreach (var p in _outline)
            fits = Math.Min(fits, Math.Max((right - wide) / Math.Max(0.01, x1 - p.X), (bottom - high) / Math.Max(0.01, p.Y - y0)));
        fits = Math.Max(fits, unit * 6 / 7);

        double spareX = Math.Max(0, freeWidth - (x1 - x0) * fits) / 2, spareY = Math.Max(0, freeHeight - (y1 - y0) * fits) / 2, aside = 0;
        foreach (var p in _outline)
        {
            double missingX = wide - (right - spareX - (x1 - p.X) * fits), missingY = high - (bottom - spareY - (p.Y - y0) * fits);
            if (missingX <= 0 || missingY <= 0) continue;
            aside = Math.Max(aside, Math.Min(missingX / Math.Max(0.01, spareX), missingY / Math.Max(0.01, spareY)));
        }
        return (fits, Math.Min(1, aside));
    }

    private readonly List<Point> _outline = [];

    // What the machine covers as it is seen now, in scene units across and up from the origin (so its "bottom" is its top).
    private Rect _drawn;

    private Rect Measure()
    {
        if (_extent is null)
        {
            var part = new Dictionary<GeometryModel3D, Part>();
            foreach (var p in _parts) foreach (var m in p.Models) part[m] = p;
            _extent = [];
            foreach (var model in _models.Children.OfType<GeometryModel3D>())
            {
                if (_centreLines.Contains(model) || model.Bounds is not { IsEmpty: false } box) continue;
                var on = part.GetValueOrDefault(model);
                if (on is not null) box.Offset(-on.Place.OffsetX, -on.Place.OffsetY, -on.Place.OffsetZ);
                _extent.Add((on, box));
            }
        }
        double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
        foreach (var (part, box) in _extent)
        {
            // The furthest corner of a box in a direction is its middle and half its size, each way counted as forward.
            var middle = new Vector3D(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2);
            if (part is not null) middle += part.Pull * part.Out;
            double x = Vector3D.DotProduct(middle, _right), y = Vector3D.DotProduct(middle, _up);
            double dx = (Math.Abs(_right.X) * box.SizeX + Math.Abs(_right.Y) * box.SizeY + Math.Abs(_right.Z) * box.SizeZ) / 2;
            double dy = (Math.Abs(_up.X) * box.SizeX + Math.Abs(_up.Y) * box.SizeY + Math.Abs(_up.Z) * box.SizeZ) / 2;
            (x0, x1, y0, y1) = (Math.Min(x0, x - dx), Math.Max(x1, x + dx), Math.Min(y0, y - dy), Math.Max(y1, y + dy));
        }
        return x1 < x0 ? new Rect(-5, -3, 10, 6) : new Rect(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>For diagnostics: what the drawing measures from here, and how many models it is made of.</summary>
    internal virtual string Census => $"measures {_drawn.X:0.00},{_drawn.Y:0.00} to {_drawn.Right:0.00},{_drawn.Bottom:0.00}; {_models.Children.Count} models, {_parts.Count} parts, {_callouts.Count} callouts; camera at {_yaw:0.0}";

    /// <summary>Pixels to a scene unit when not zoomed in: how large the whole drawing is on screen.</summary>
    protected double Unit { get; private set; } = 50;

    /// <summary>Where a point in the scene falls on this control.</summary>
    protected Point Project(Point3D point)
    {
        var p = point - _camera.Position;
        return new Point(ActualWidth / 2 + Vector3D.DotProduct(p, _right) / _pixel, ActualHeight / 2 - Vector3D.DotProduct(p, _up) / _pixel);
    }

    /// <summary>Puts every callout where it belongs for this view. <paramref name="dt"/> is the time since the last frame; with none, at once.</summary>
    private void PlaceCallouts(double dt = 0)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        using var lines = _leaders.Open();
        double across = ActualWidth - _inset.Right;
        // The middle of the drawing, and the columns' edges: just clear of it, and on the sheet.
        Point low = Project(new Point3D() + _right * _drawn.X + _up * _drawn.Y), high = Project(new Point3D() + _right * _drawn.Right + _up * _drawn.Bottom);
        double middle = (low.X + high.X) / 2;

        var standing = new List<(Callout Callout, Point At, Size Size, double Y)>();
        _taken.Clear();
        foreach (var callout in _callouts)
        {
            bool wanted = callout.Shown && (callout.Leader is not null ? Options.Callouts : Options.Names);
            if (!wanted)
            {
                if (callout.Text.Visibility != Visibility.Hidden) callout.Text.Visibility = Visibility.Hidden;
                continue;
            }
            if (callout.Leader is null) continue;
            if (callout.Text.Visibility != Visibility.Visible) callout.Text.Visibility = Visibility.Visible;
            var size = SizeOf(callout);
            var at = Project(callout.On is { } on ? callout.At + on.Pull * on.Out : callout.At);

            int side = _away < 0.35 ? 0 : callout.Side != 0 && Math.Abs(at.X - middle) < 46 ? callout.Side : at.X < middle ? -1 : 1;
            if (dt <= 0) (callout.Side, callout.Solid, callout.Y) = (side, 1, double.NaN);
            else if (side != callout.Side)
            {
                callout.Solid -= dt * 6;
                if (callout.Solid <= 0) (callout.Side, callout.Solid, callout.Y) = (side, 0, double.NaN);
            }
            else callout.Solid = Math.Min(1, callout.Solid + dt * 5);

            if (callout.Side != 0 && callout.Key)
            {
                // What explains the drawing, and describes no one thing, has its place in the composed view only.
                callout.Text.Visibility = Visibility.Hidden;
                continue;
            }
            if (callout.Side == 0) PlaceComposed(lines, callout, at, size, across);
            else standing.Add((callout, at, size, at.Y));
        }

        foreach (int side in (int[])[-1, 1])
        {
            var column = standing.Where(c => c.Callout.Side == side).OrderBy(c => c.At.Y).ToList();
            if (column.Count == 0) continue;
            // Each wants to be level with what it describes; from the top down each then makes room for the one
            // above it, and from the bottom up for the sheet's edge.
            const double Gap = 14;
            double widest = column.Max(c => c.Size.Width);
            double edge = side < 0 ? Math.Max(8 + widest, low.X - 22) : Math.Min(across - 8 - widest, high.X + 22);
            double top = side < 0 && edge - widest < _covered.Width + 8 ? _covered.Height + 16 : 12, bottom = ActualHeight - _inset.Bottom - 12;
            var feet = new double[column.Count];
            double free = top;
            for (int i = 0; i < column.Count; i++) free = (feet[i] = Math.Max(column[i].Y, free + column[i].Size.Height)) + Gap;
            free = bottom;
            for (int i = column.Count - 1; i >= 0; i--) free = (feet[i] = Math.Min(feet[i], free)) - column[i].Size.Height - Gap;
            for (int i = 0; i < column.Count; i++)
            {
                var (callout, at, size, _) = column[i];
                callout.Y = dt <= 0 || double.IsNaN(callout.Y) ? feet[i] : callout.Y + (feet[i] - callout.Y) * Ease(dt, 8);
                Draw(lines, callout, at, size, side < 0 ? edge - size.Width : edge, callout.Y, callout.Solid);
            }
        }

        // Last the names that simply stand by their thing: the weightiest first, and none on top of another.
        foreach (var callout in _callouts.Where(c => c.Leader is null && c.Shown && Options.Names).OrderByDescending(c => c.Weight))
        {
            // Seen from behind, a row of names would stand in front of everything else.
            bool behind = _away >= 0.35 && callout.Weight < 50 && (_pitch < -5 || Vector3D.DotProduct(callout.Outward, _camera.LookDirection) > -0.35);
            var size = SizeOf(callout);
            var (x, y) = Beside(callout, size);
            var box = new Rect(x, y + 3, size.Width, Math.Max(1, size.Height - 6));
            bool free = !behind && x > 2 && x + size.Width < across && !_taken.Exists(t => t.IntersectsWith(box)) && !(box.Left < _covered.Width && box.Top < _covered.Height);
            // Hidden, not collapsed: collapsed text measures nothing, so it would fit, show, not fit, and so on.
            var shown = free ? Visibility.Visible : Visibility.Hidden;
            if (callout.Text.Visibility != shown) callout.Text.Visibility = shown;
            if (!free) continue;
            _taken.Add(box);
            callout.Place.X = Math.Round(x);
            callout.Place.Y = Math.Round(y);
            if (callout.Text.Opacity != 1) callout.Text.Opacity = 1;
        }
    }

    private readonly List<Rect> _taken = [];

    private static Size SizeOf(Callout callout)
    {
        if (callout.Text.DesiredSize.Width == 0) callout.Text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return callout.Text.DesiredSize;
    }

    /// <summary>The top left corner of text that stands by its thing: on the side that faces out of the machine, or under it when that is towards or away from the viewer.</summary>
    private (double X, double Y) Beside(Callout callout, Size size)
    {
        var part = callout.On;
        var (point, away) = callout.Home is { } home && (part?.Out ?? (_pulled ? 1 : 0)) < 0.5 ? home : (callout.At, callout.Away);
        if (_away >= 0.35 && callout.Turned is { } turned) point = turned;
        var p = Project(part is null ? point : point + part.Pull * part.Out);
        if (_away < 0.35) return (p.X + away.X * Unit - (away.X < 0 ? size.Width : 0), p.Y - away.Y * Unit - size.Height / 2);
        double out_ = Vector3D.DotProduct(callout.Outward, _right);
        if (Math.Abs(out_) < 0.35) return (p.X - size.Width / 2, p.Y + 4);
        double clear = 6 + callout.Half * Math.Abs(Vector3D.DotProduct(Vector3D.CrossProduct(callout.Outward, new Vector3D(0, 1, 0)), _right)) * Unit * _zoom;
        return (p.X + Math.Sign(out_) * clear - (out_ < 0 ? size.Width : 0), p.Y - size.Height / 2);
    }

    /// <summary>A callout in the place it was composed for, or on its way between the two it has.</summary>
    private void PlaceComposed(DrawingContext lines, Callout callout, Point point, Size size, double across)
    {
        const double Margin = 8;
        var part = callout.On;
        var (at, x, y) = Spot(callout.At, callout.Away);
        double solid = callout.Solid;
        if (callout.Home is { } home && Math.Clamp(part?.Out ?? (_pulled ? 1 : 0), 0, 1) is < 1 and var pulled)
        {
            // On the way between the two it is as far between its two places, and faint, as it crosses other parts.
            solid *= Math.Clamp(Math.Abs(pulled - 0.5) * 4 - 1, 0, 1);
            var (homeAt, homeX, homeY) = Spot(home.At, home.Away);
            at = homeAt + (at - homeAt) * pulled;
            x = homeX + (x - homeX) * pulled;
            y = homeY + (y - homeY) * pulled;
        }

        // Where the point falls, and the left end and the foot of the text.
        (Point At, double X, double Y) Spot(Point3D described, Vector away)
        {
            var p = Project(part is null ? described : described + part.Pull * part.Out);
            return (p, p.X + away.X * Unit - (away.X < 0 ? size.Width : 0), p.Y - away.Y * Unit + (away.Y < 0 ? size.Height : 0));
        }
        // Described things stay described: text with a leader is kept on the sheet, and the line follows.
        x = Math.Clamp(x, Margin, Math.Max(Margin, across - size.Width - Margin));
        bool small = ActualWidth - _inset.Right < KeyRoom;
        y = Math.Clamp(y, Margin + size.Height, Math.Max(Margin + size.Height, ActualHeight - Margin - (small && callout.Leader is not null && !callout.Key ? _inset.Bottom + 4 : 0)));
        // In a small window the key would run under the title block; what it says is also on the bars themselves.
        if (callout.Key && y > ActualHeight - _inset.Bottom && small) solid = 0;
        // The names along the bars close up there too. One that would be written over another is left out, and one
        // that shows needs a little more of a reason to go than it needed to come, so none flickers.
        if (callout.Leader is null && !callout.Key && callout.Weight < 50)
        {
            double slack = callout.Text.Opacity > 0 ? 2.5 : 1.5;
            var box = new Rect(x, y - size.Height + slack, size.Width, Math.Max(1, size.Height - 2 * slack));
            if (_taken.Exists(t => t.IntersectsWith(box))) solid = 0;
            else _taken.Add(box);
        }
        Draw(lines, callout, at, size, x, y, solid);
    }

    private const double KeyRoom = 1010;

    /// <summary>Puts a callout's text with its left end and its foot here, and runs its line to the thing described.</summary>
    private void Draw(DrawingContext lines, Callout callout, Point at, Size size, double x, double y, double solid)
    {
        x = Math.Round(x);
        y = Math.Round(y);
        if (callout.Text.Opacity != solid) callout.Text.Opacity = solid;
        callout.Place.X = x;
        callout.Place.Y = y - size.Height;
        _taken.Add(new Rect(x, y - size.Height, size.Width, size.Height));
        // The line runs to the near end of the text and on underneath it.
        bool leftward = x + size.Width / 2 < at.X;
        Point near = new(leftward ? x + size.Width : x, y + 0.5), far = new(leftward ? x : x + size.Width, y + 0.5);
        lines.PushOpacity(solid);
        lines.DrawLine(callout.Leader, at, near);
        lines.DrawLine(callout.Leader, near, far);
        lines.DrawEllipse(callout.Dot, null, at, 2.6, 2.6);
        lines.Pop();
    }

    // --- pointer ---

    private bool _dragged, _panning;
    private double _swayShare;

    private void Pointer(Point at)
    {
        if (_dragFrom is { } from)
        {
            var moved = at - from;
            if (!_dragged && moved.Length < 4) return;
            _dragged = true;
            _dragFrom = at;
            if (_panning) _wantPan += new Vector(moved.X * _pixel, -moved.Y * _pixel);
            else
            {
                _wantYaw -= moved.X * 0.35;
                _wantPitch = Math.Clamp(_wantPitch + moved.Y * 0.25, MinPitch, MaxPitch);
            }
            if (!MayAnimate)
            {
                (_yaw, _pitch, _pan) = (_wantYaw, _wantPitch, _wantPan);
                PlaceCamera();
                PlaceCallouts();
            }
            else Nudge();
            return;
        }
        SetHover(TagAt(at));
    }

    private void Release(Point at, MouseButton button)
    {
        bool wasDrag = _dragged;
        _dragFrom = null;
        _dragged = false;
        ReleaseMouseCapture();
        if (!wasDrag && button == MouseButton.Left && TagAt(at) is { } tag) Picked?.Invoke(tag);
    }

    private void SetHover(string? tag)
    {
        if (tag == _hover) return;
        _hover = tag;
        Cursor = tag is null ? null : Cursors.Hand;
        InkAll();
        Hovered?.Invoke(tag);
    }

    /// <summary>Gives every line its ink: bright where the pointer is, a warning colour where something is wrong, else its own.</summary>
    protected void InkAll()
    {
        foreach (var (model, own) in _inks)
        {
            var ink = own;
            if (_tags.TryGetValue(model, out string? tag)) ink = tag == _hover ? Look.InkHot : MarkFor(tag) ?? own;
            if (!ReferenceEquals(model.Material, ink)) model.Material = ink;
        }
    }

    /// <summary>Call after tags have changed hands: what is no longer there is no longer pointed at, and every line gets its ink anew.</summary>
    protected void TagsMoved()
    {
        if (_hover is { } tag && !_tags.ContainsValue(tag)) SetHover(null);
        else InkAll();
    }

    /// <summary>For diagnostics: every tag a pointer could find, and over how many points of a grid it would.</summary>
    internal Dictionary<string, int> TagsInReach(int step = 6)
    {
        var found = new Dictionary<string, int>();
        for (double y = step; y < ActualHeight; y += step)
            for (double x = step; x < ActualWidth - _inset.Right; x += step)
                if (TagAt(new Point(x, y)) is { } tag) found[tag] = found.GetValueOrDefault(tag) + 1;
        return found;
    }

    /// <summary>For diagnostics: when set, the milliseconds between one drawing of the scene and the next are added to it.</summary>
    internal List<double>? DrawnGaps { get; set; }

    /// <summary>For diagnostics: looks from here at once, with everything where it belongs.</summary>
    internal void LookFrom(double yaw, double pitch)
    {
        _wantYaw = yaw;
        _wantPitch = pitch;
        StopTicking();
        Land(0);
    }

    /// <summary>For diagnostics: as if the pointer were over something with this tag.</summary>
    internal void PointAt(string? tag) => SetHover(tag);

    private string? TagAt(Point at)
    {
        string? found = null;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult { ModelHit: GeometryModel3D model } && _tags.TryGetValue(model, out string? tag))
            {
                found = tag;
                return HitTestResultBehavior.Stop;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(TranslatePoint(at, _viewport)));
        return found;
    }
}
