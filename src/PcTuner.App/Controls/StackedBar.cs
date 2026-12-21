using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace PcTuner.App.Controls;

/// <summary>One part of a <see cref="StackedBar"/>. The key is what identifies it from one sample to the next.</summary>
public sealed record BarPart(string Key, string Name, double Value, string ValueText, Brush Fill);

/// <summary>
/// A whole split into parts, side by side with a gap between them. A part keeps its place and eases to its new
/// width; hovering one names it. Drawn directly, so a change costs no layout pass.
/// </summary>
public sealed class StackedBar : FrameworkElement
{
    private const double Gap = 2;
    private const double Radius = 4;

    private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        "Progress", typeof(double), typeof(StackedBar),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private sealed record Shown(BarPart Part, double From, double To);

    private List<Shown> _shown = [];
    private double _maximum = 1;

    public StackedBar()
    {
        Height = 18;
        ToolTip = "";
    }

    public static readonly DependencyProperty TrackProperty = DependencyProperty.Register(
        nameof(Track), typeof(Brush), typeof(StackedBar), new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush Track { get => (Brush)GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    /// <summary>Shows these parts, in order, out of a whole of <paramref name="maximum"/>.</summary>
    public void Show(IReadOnlyList<BarPart> parts, double maximum)
    {
        // Each part starts from the width it has on screen right now, even if it is still on its way there.
        var now = _shown.ToDictionary(s => s.Part.Key, Current);
        _shown = [.. parts.Select(p => new Shown(p, now.GetValueOrDefault(p.Key), p.Value))];
        _maximum = Math.Max(1, maximum);

        if (Motion.Active && now.Count > 0)
        {
            this.Jump(ProgressProperty, 0);
            this.Animate(ProgressProperty, 1, Motion.Base, Motion.Move, kind: MotionKind.Effect);
        }
        else
        {
            this.Jump(ProgressProperty, 1);
        }
        InvalidateVisual();
    }

    private double Progress => Math.Clamp((double)GetValue(ProgressProperty), 0, 1);

    private double Current(Shown s) => s.From + (s.To - s.From) * Progress;

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), Radius, Radius));
        dc.DrawRectangle(Track, null, new Rect(0, 0, ActualWidth, ActualHeight));

        double left = 0;
        foreach (var s in _shown)
        {
            double width = ActualWidth * Current(s) / _maximum;
            // Too thin to see with its gap taken off: still counted, but nothing is drawn for it.
            if (width > Gap) dc.DrawRectangle(s.Part.Fill, null, new Rect(left, 0, width - Gap, ActualHeight));
            left += width;
        }
        dc.Pop();
    }

    // The whole bar is the hover target, whether or not something is drawn there.
    protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        double at = e.GetPosition(this).X;
        double left = 0;
        foreach (var s in _shown)
        {
            double width = ActualWidth * s.To / _maximum;
            if (at >= left && at < left + width)
            {
                ToolTip = $"{s.Part.Name}: {s.Part.ValueText}";
                return;
            }
            left += width;
        }
        ToolTip = "Free: " + _maximumLeftText;
    }

    private string _maximumLeftText = "";

    /// <summary>Text for the empty stretch at the end of the bar.</summary>
    public string FreeText
    {
        set => _maximumLeftText = value;
    }
}
