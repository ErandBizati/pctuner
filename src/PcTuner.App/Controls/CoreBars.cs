using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcTuner.App.Controls;

/// <summary>
/// One bar per logical processor, so a single pegged core stands out even when total CPU looks modest.
/// Bars ease to each new height, and shade from blue towards red as a core approaches full load.
/// </summary>
public sealed class CoreBars : FrameworkElement
{
    private const double Gap = 3;
    private const double WarmFrom = 80; // percent at which a bar starts turning red
    private const double HotAt = 95;    // percent at which it is fully red

    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(CoreBars),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));


    private double[] _from = [];
    private double[] _to = [];

    public void Update(double[] values)
    {
        // Start from what is on screen right now, so a sample landing mid-transition bends the motion.
        double progress = (double)GetValue(ProgressProperty);
        var from = new double[values.Length];
        for (int i = 0; i < from.Length; i++)
            from[i] = i < _to.Length ? Lerp(_from[i], _to[i], progress) : 0;
        _from = from;
        _to = values;

        if (Motion.Active)
            BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, Motion.Base) { EasingFunction = Motion.Move });
        else
            this.Jump(ProgressProperty, 1);

        // With motion off the progress value does not change (it is already 1), so nothing else asks for a redraw.
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_to.Length == 0 || ActualWidth <= 0) return;

        double progress = (double)GetValue(ProgressProperty);
        Brush track = Scene.Look.Solid(Scene.Look.Track);
        double width = (ActualWidth - Gap * (_to.Length - 1)) / _to.Length;
        for (int i = 0; i < _to.Length; i++)
        {
            double value = Math.Clamp(Lerp(_from[i], _to[i], progress), 0, 100);
            double x = i * (width + Gap);
            double height = ActualHeight * value / 100;
            dc.DrawRoundedRectangle(track, null, new Rect(x, 0, width, ActualHeight), 2, 2);
            dc.DrawRoundedRectangle(Shade(value), null, new Rect(x, ActualHeight - height, width, height), 2, 2);
        }
    }

    private static Brush Shade(double value)
    {
        float heat = (float)Math.Clamp((value - WarmFrom) / (HotAt - WarmFrom), 0, 1);
        return Scene.Look.Solid(Scene.Look.Mix(Scene.Look.Cpu, Scene.Look.Bad, heat));
    }

    private static double Lerp(double from, double to, double t) => from + (to - from) * t;
}
