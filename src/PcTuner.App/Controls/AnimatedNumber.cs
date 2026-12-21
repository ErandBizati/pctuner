using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PcTuner.App.Controls;

/// <summary>A number that counts to its new value instead of jumping. Digits are fixed-width so nothing shifts sideways.</summary>
public sealed class AnimatedNumber : TextBlock
{
    private static readonly DependencyProperty ShownProperty = DependencyProperty.Register(
        "Shown", typeof(double), typeof(AnimatedNumber),
        new PropertyMetadata(0.0, (d, _) => ((AnimatedNumber)d).Render()));

    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(AnimatedNumber),
        new PropertyMetadata(0.0, (d, e) => ((AnimatedNumber)d).Show((double)e.NewValue)));

    public AnimatedNumber()
    {
        System.Windows.Documents.Typography.SetNumeralAlignment(this, FontNumeralAlignment.Tabular);
        Loaded += (_, _) => Render();
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>A composite format string, e.g. <c>{0:0}%</c>.</summary>
    public string Format { get; set; } = "{0:0}";

    private void Show(double value)
    {
        // A number is read, not watched: it may count, but it must never run past its target and come back.
        if (Motion.Profile.CountNumbers) this.Animate(ShownProperty, value, Motion.Base, Motion.Move, kind: MotionKind.Effect);
        else this.Jump(ShownProperty, value);
    }

    private void Render() => Text = string.Format(CultureInfo.CurrentCulture, Format, (double)GetValue(ShownProperty));
}
