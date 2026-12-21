using System.Windows;
using System.Windows.Media;

namespace PcTuner.App.Controls;

/// <summary>A thin 0-100 bar that eases to its new value. Drawn directly, so a change costs no layout pass.</summary>
public sealed class Meter : FrameworkElement
{
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        "Shown", typeof(double), typeof(Meter),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(Meter),
        new PropertyMetadata(0.0, (d, e) => ((Meter)d).Animate(
            ShownProperty, (double)e.NewValue, Motion.Base, Motion.Move, kind: MotionKind.Effect)));

    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(Meter),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(Meter),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Meter() => Height = 6;

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public Brush Fill
    {
        get => (Brush)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>The unfilled part. Leave unset for a bar with no visible track.</summary>
    public Brush? Track
    {
        get => (Brush?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        double radius = ActualHeight / 2;
        if (Track is not null)
            dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, ActualWidth, ActualHeight), radius, radius);

        double shown = Math.Clamp((double)GetValue(ShownProperty), 0, 100);
        if (shown <= 0) return;
        // Never narrower than its own height, so the rounded ends stay round at small values.
        double width = Math.Max(ActualHeight, ActualWidth * shown / 100);
        dc.DrawRoundedRectangle(Fill, null, new Rect(0, 0, width, ActualHeight), radius, radius);
    }
}
