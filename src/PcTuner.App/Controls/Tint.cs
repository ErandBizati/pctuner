using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PcTuner.App.Controls;

/// <summary>
/// Colours a border's background or a text block's foreground, and blends to a new colour when it changes.
/// Used for finding severity, so a card going from warning to critical shifts colour rather than flicking.
/// </summary>
public static class Tint
{
    public static readonly DependencyProperty ColorProperty = DependencyProperty.RegisterAttached(
        "Color", typeof(Color), typeof(Tint), new PropertyMetadata(Colors.Transparent, OnColorChanged));

    public static Color GetColor(DependencyObject element) => (Color)element.GetValue(ColorProperty);
    public static void SetColor(DependencyObject element, Color value) => element.SetValue(ColorProperty, value);

    /// <summary>An element's opacity, eased to each new value. Lets a style trigger fade something rather than switch it.</summary>
    public static readonly DependencyProperty OpacityProperty = DependencyProperty.RegisterAttached(
        "Opacity", typeof(double), typeof(Tint), new PropertyMetadata(1.0, (element, e) =>
        {
            if (element is UIElement target) target.Animate(UIElement.OpacityProperty, (double)e.NewValue, Motion.Fast);
        }));

    public static double GetOpacity(DependencyObject element) => (double)element.GetValue(OpacityProperty);
    public static void SetOpacity(DependencyObject element, double value) => element.SetValue(OpacityProperty, value);

    private static void OnColorChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        var color = (Color)e.NewValue;
        var property = element is TextBlock ? TextBlock.ForegroundProperty : Border.BackgroundProperty;

        // The brush has to be one this element owns: shared or frozen brushes cannot be animated.
        if (element.ReadLocalValue(property) is not SolidColorBrush { IsFrozen: false } brush)
        {
            element.SetValue(property, new SolidColorBrush(color));
            return;
        }

        if (Motion.Active)
        {
            // The shortest step: a colour change is feedback (hover) or a state to read (severity), and the
            // published figures for both are 50 to 170 ms. Anything longer reads as lag.
            var blend = new ColorAnimation(color, Motion.Fast) { EasingFunction = Motion.Move };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, blend, HandoffBehavior.SnapshotAndReplace);
        }
        else
        {
            brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            brush.Color = color;
        }
    }
}
