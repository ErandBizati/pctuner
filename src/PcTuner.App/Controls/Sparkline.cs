using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcTuner.App.Controls;

/// <summary>
/// A two-minute history line. Each new sample slides the line one step left rather than redrawing it shifted:
/// the path is built once per sample and the slide is a transform, so the motion costs no geometry work.
/// </summary>
public sealed class Sparkline : FrameworkElement
{
    private const int Capacity = 120;
    private const double HeadRoom = 7; // space on the right so the dot marking the newest value is never clipped

    // One more than is visible: the extra, oldest point sits just off the left edge so the slide never opens a gap.
    private readonly double[] _values = new double[Capacity + 1];
    private readonly TranslateTransform _slide = new();
    private int _count;
    private int _next;
    private Pen? _pen;
    private Brush? _fill;
    private Brush? _halo;

    public Sparkline() => ClipToBounds = true;

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender, (line, _) => ((Sparkline)line)._pen = null));

    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public double Maximum { get; set; } = 100;

    private double Step => Math.Max(0, ActualWidth - HeadRoom) / (Capacity - 1);

    public void Push(double value)
    {
        _values[_next] = value;
        _next = (_next + 1) % _values.Length;
        if (_count < _values.Length) _count++;
        InvalidateVisual();

        if (Motion.Active && Motion.Profile.Travel && _count >= 2 && Step > 0)
        {
            // The redrawn line starts one step to the right of where it belongs and glides home.
            var slide = new DoubleAnimation(Step, 0, Motion.Base) { EasingFunction = Motion.Move };
            _slide.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        else
        {
            _slide.Jump(TranslateTransform.XProperty, 0);
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_count < 2 || ActualWidth <= HeadRoom || ActualHeight <= 0) return;

        if (_pen is null)
        {
            _pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round };
            _pen.Freeze();
            _fill = Faded(0.14);
            _halo = Faded(0.25);
        }

        double step = Step;
        double newestX = ActualWidth - HeadRoom;
        double startX = newestX - (_count - 1) * step;
        int oldest = (_next - _count + _values.Length) % _values.Length;

        var line = new StreamGeometry();
        var area = new StreamGeometry();
        var head = new Point();
        using (var l = line.Open())
        using (var a = area.Open())
        {
            a.BeginFigure(new Point(startX, ActualHeight), isFilled: true, isClosed: true);
            for (int i = 0; i < _count; i++)
            {
                double value = Math.Clamp(_values[(oldest + i) % _values.Length] / Maximum, 0, 1);
                head = new Point(startX + i * step, ActualHeight - 1 - value * (ActualHeight - 6));
                if (i == 0) l.BeginFigure(head, isFilled: false, isClosed: false);
                else l.LineTo(head, isStroked: true, isSmoothJoin: true);
                a.LineTo(head, isStroked: false, isSmoothJoin: false);
            }
            a.LineTo(new Point(head.X, ActualHeight), isStroked: false, isSmoothJoin: false);
        }
        line.Freeze();
        area.Freeze();

        dc.PushTransform(_slide);
        dc.DrawGeometry(_fill, null, area);
        dc.DrawGeometry(null, _pen, line);
        dc.DrawEllipse(_halo, null, head, 5, 5);
        dc.DrawEllipse(Stroke, null, head, 2.5, 2.5);
        dc.Pop();
    }

    private Brush Faded(double opacity)
    {
        var brush = Stroke.Clone();
        brush.Opacity = opacity;
        brush.Freeze();
        return brush;
    }
}
