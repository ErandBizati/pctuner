using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The stage every 3D scene stands on: a camera, two lights, and one turntable the whole scene sits on.
///
/// The scenes obey the same rules as the rest of the dashboard (see <see cref="Motion"/>): data lands once a
/// second, everything that changed moves briefly, then the scene is still and asks for no frames. Two things
/// are added for depth, and both stop by themselves:
///
/// - The turntable leans a few degrees towards the pointer, so the scene reads as solid. It moves only while
///   the pointer does.
/// - A profile with <see cref="MotionProfile.Ambient"/> lets the turntable drift slowly while the window is
///   in use. It is off by default, and its cost is stated
///   where it is chosen.
/// </summary>
public abstract class SceneHost : Grid
{
    private const double LeanYaw = 7, LeanPitch = 3.5; // degrees at the edge of the scene
    private const double DriftDegreesPerSecond = 3;

    private readonly AxisAngleRotation3D _yaw = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _lean = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _pitch = new(new Vector3D(1, 0, 0), 0);
    private readonly ScaleTransform3D _zoom = new(1, 1, 1);
    private readonly Model3DGroup _root = new();
    private readonly PerspectiveCamera _camera;
    private TimeSpan _lastFrame;
    private bool _drifting;

    protected Viewport3D Viewport { get; }

    /// <summary>Where a scene puts its models. Everything in here turns with the turntable.</summary>
    protected Model3DCollection Models => _root.Children;

    /// <param name="eye">Where the camera stands; it looks at <paramref name="target"/>.</param>
    /// <param name="frame">
    /// How much of the scene must be in view, in the scene's own units, measured across the point looked at.
    /// The camera widens or narrows its view as the control changes shape so that this always fits: a scene
    /// in a wide, short card is not cut off at the top, and one in a tall card is not cut off at the sides.
    /// </param>
    protected SceneHost(Point3D eye, Point3D target, Size frame)
    {
        _camera = new PerspectiveCamera(eye, target - eye, new Vector3D(0, 1, 0), 40) { NearPlaneDistance = 0.1, FarPlaneDistance = 200 };
        double distance = (target - eye).Length;
        SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width < 1 || e.NewSize.Height < 1) return;
            // WPF's field of view is the horizontal one.
            double halfWidth = Math.Max(frame.Width / 2, frame.Height / 2 * e.NewSize.Width / e.NewSize.Height);
            _camera.FieldOfView = 2 * Math.Atan(halfWidth / distance) * 180 / Math.PI;
        };

        var turntable = new Transform3DGroup();
        turntable.Children.Add(_zoom);
        turntable.Children.Add(new RotateTransform3D(_yaw));
        turntable.Children.Add(new RotateTransform3D(_lean));
        turntable.Children.Add(new RotateTransform3D(_pitch));
        _root.Transform = turntable;

        var lights = new Model3DGroup();
        // Kept low: surfaces also glow a little by themselves, and bright lights on top of that wash every
        // colour out towards white.
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x38, 0x3C, 0x44)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x8C, 0x90, 0x98), new Vector3D(-0.5, -1, -0.6)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x24, 0x28, 0x30), new Vector3D(0.7, -0.3, 0.6)));

        Viewport = new Viewport3D { Camera = _camera, ClipToBounds = true, IsHitTestVisible = false };
        Viewport.Children.Add(new ModelVisual3D { Content = lights });
        Viewport.Children.Add(new ModelVisual3D { Content = _root });
        Children.Add(Viewport);

        Background = Brushes.Transparent; // so the pointer is seen over empty parts of the scene
        MouseMove += (_, e) => Lean(e.GetPosition(this));
        MouseLeave += (_, _) => Lean(null);
        IsVisibleChanged += (_, _) => SetDrift();
        Unloaded += (_, _) => StopDrift();
    }

    /// <summary>
    /// Brings the scene in when its view opens: it turns the last few degrees into place and settles to full
    /// size. With motion off it is simply there.
    /// </summary>
    public void Enter()
    {
        SetDrift();
        if (!Motion.Active || !Motion.Profile.Travel)
        {
            _yaw.Jump(AxisAngleRotation3D.AngleProperty, 0);
            Jump(_zoom, 1);
            return;
        }
        _yaw.Jump(AxisAngleRotation3D.AngleProperty, -28);
        Jump(_zoom, 0.88);
        _yaw.Animate(AxisAngleRotation3D.AngleProperty, 0, Motion.Slow + Motion.Slow, Motion.Arrive, kind: MotionKind.Effect);
        foreach (var axis in (DependencyProperty[])[ScaleTransform3D.ScaleXProperty, ScaleTransform3D.ScaleYProperty, ScaleTransform3D.ScaleZProperty])
            _zoom.Animate(axis, 1, Motion.Slow + Motion.Slow, Motion.Arrive, kind: MotionKind.Effect);
    }

    private static void Jump(ScaleTransform3D scale, double to)
    {
        scale.Jump(ScaleTransform3D.ScaleXProperty, to);
        scale.Jump(ScaleTransform3D.ScaleYProperty, to);
        scale.Jump(ScaleTransform3D.ScaleZProperty, to);
    }

    private void Lean(Point? pointer)
    {
        double yaw = 0, pitch = 0;
        if (pointer is { } p && ActualWidth > 0 && ActualHeight > 0 && Motion.Active && Motion.Profile.Travel)
        {
            yaw = (p.X / ActualWidth - 0.5) * 2 * LeanYaw;
            pitch = (p.Y / ActualHeight - 0.5) * 2 * LeanPitch;
        }
        _lean.Animate(AxisAngleRotation3D.AngleProperty, yaw, Motion.Slow, Motion.Arrive, kind: MotionKind.Effect);
        _pitch.Animate(AxisAngleRotation3D.AngleProperty, pitch, Motion.Slow, Motion.Arrive, kind: MotionKind.Effect);
    }

    /// <summary>Called by the window when motion is switched on or off, so a drift never outlives its permission.</summary>
    public void SetDrift()
    {
        bool want = IsVisible && Motion.Active && Motion.Profile.Ambient;
        if (want == _drifting) return;
        _drifting = want;
        if (want)
        {
            _lastFrame = TimeSpan.Zero;
            CompositionTarget.Rendering += Drift;
        }
        else StopDrift();
    }

    private void StopDrift()
    {
        CompositionTarget.Rendering -= Drift;
        _drifting = false;
    }

    private void Drift(object? sender, EventArgs e)
    {
        if (!IsVisible || !Motion.Active || !Motion.Profile.Ambient)
        {
            StopDrift();
            return;
        }
        TimeSpan now = ((RenderingEventArgs)e).RenderingTime;
        if (now == _lastFrame) return;
        double dt = _lastFrame == TimeSpan.Zero ? 0 : Math.Min((now - _lastFrame).TotalSeconds, 0.1);
        _lastFrame = now;
        // The entrance eases this same angle on a spring; the drift waits for it to land, then carries on from there.
        if (Springs.IsRunning(_yaw, AxisAngleRotation3D.AngleProperty)) return;
        double angle = (double)_yaw.GetValue(AxisAngleRotation3D.AngleProperty);
        _yaw.Jump(AxisAngleRotation3D.AngleProperty, (angle + DriftDegreesPerSecond * dt) % 360);
    }

    /// <summary>A model with its own transform group, added to the scene.</summary>
    protected GeometryModel3D Add(MeshGeometry3D mesh, Material material, Transform3D? transform = null, bool twoSided = false)
    {
        var model = new GeometryModel3D(mesh, material) { Transform = transform ?? Transform3D.Identity };
        if (twoSided) model.BackMaterial = material;
        Models.Add(model);
        return model;
    }
}
