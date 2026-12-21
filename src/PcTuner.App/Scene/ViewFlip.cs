using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// Changing view, shown in depth: a picture of the view being left turns away to one side and falls back,
/// like the face of a block being turned, while the new view (the real one, underneath) comes up to full
/// size. It turns left when moving to a tab on the right and right when moving back, so the tabs keep a place.
///
/// Only the picture is three-dimensional, and only for the third of a second it is moving: when it has gone
/// the overlay holds nothing and draws nothing.
/// </summary>
public sealed class ViewFlip : Grid
{
    private const double FieldOfView = 30;
    private const double TurnDegrees = 74;

    private readonly Viewport3D _viewport;
    private readonly ModelVisual3D _face = new();
    private readonly AxisAngleRotation3D _turn = new(new Vector3D(0, 1, 0), 0);
    private readonly TranslateTransform3D _fall = new();
    private int _run;

    public ViewFlip()
    {
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
        _viewport = new Viewport3D { ClipToBounds = true };
        _viewport.Children.Add(new ModelVisual3D { Content = new AmbientLight(Colors.White) });
        _viewport.Children.Add(_face);
        Children.Add(_viewport);
    }

    /// <summary>
    /// Plays the turn. Call with the old view still on screen; swap the views straight afterwards.
    /// </summary>
    /// <param name="leaving">The view being left, still laid out and visible.</param>
    /// <param name="forward">True when moving to a tab further right.</param>
    public void Play(FrameworkElement leaving, bool forward)
    {
        if (!Motion.Active || !Motion.Profile.Depth || leaving.ActualWidth < 1 || leaving.ActualHeight < 1) return;

        var dpi = VisualTreeHelper.GetDpi(leaving);
        var picture = new RenderTargetBitmap(
            (int)Math.Ceiling(leaving.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(leaving.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        picture.Render(leaving);
        picture.Freeze();

        // The face is two units tall and stands exactly where it fills the camera's view, so at the first
        // frame the picture covers the view it was taken from, pixel for pixel.
        double aspect = leaving.ActualWidth / leaving.ActualHeight;
        double distance = 1 / Math.Tan(FieldOfView / 2 * Math.PI / 180);
        _viewport.Camera = new PerspectiveCamera(new Point3D(0, 0, distance), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0),
            // WPF's field of view is horizontal; the face must fill the height.
            2 * Math.Atan(Math.Tan(FieldOfView / 2 * Math.PI / 180) * aspect) * 180 / Math.PI);

        var mesh = new MeshGeometry3D
        {
            Positions = [new(-aspect, -1, 0), new(aspect, -1, 0), new(aspect, 1, 0), new(-aspect, 1, 0)],
            TextureCoordinates = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
            TriangleIndices = [0, 1, 2, 0, 2, 3],
        };
        var brush = new ImageBrush(picture);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);

        // It hinges on the edge it is turning towards, as a door does, rather than spinning about its middle.
        double hinge = forward ? -aspect : aspect;
        var motion = new Transform3DGroup();
        motion.Children.Add(new RotateTransform3D(_turn, new Point3D(hinge, 0, 0)));
        motion.Children.Add(_fall);
        _face.Content = new GeometryModel3D(mesh, material) { BackMaterial = material, Transform = motion };

        int run = ++_run;
        Visibility = Visibility.Visible;
        _turn.Jump(AxisAngleRotation3D.AngleProperty, 0);
        _fall.Jump(TranslateTransform3D.OffsetZProperty, 0);
        this.Jump(OpacityProperty, 1);

        _turn.Animate(AxisAngleRotation3D.AngleProperty, forward ? TurnDegrees : -TurnDegrees, Motion.Slow, Motion.Move, kind: MotionKind.Effect);
        _fall.Animate(TranslateTransform3D.OffsetZProperty, -0.9, Motion.Slow, Motion.Move, kind: MotionKind.Effect);
        this.Animate(OpacityProperty, 0, Motion.Slow, Motion.Leave, then: () =>
        {
            // A second change of view may have started before this one finished; only the latest clears up.
            if (run != _run) return;
            Visibility = Visibility.Collapsed;
            _face.Content = null;
        });
    }
}
