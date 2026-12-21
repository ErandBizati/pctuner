using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PcTuner.App.Controls;

/// <summary>
/// A line of text that changes by letting the old line lift away while the new one rises in.
/// Font and colour are inherited: set <c>TextElement.FontSize</c> and friends on this element.
/// </summary>
public sealed class CrossfadeText : Grid
{
    private const double Travel = 6;

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(CrossfadeText),
        new PropertyMetadata("", (d, e) => ((CrossfadeText)d).Swap((string)e.NewValue)));

    private TextBlock _current;
    private TextBlock _spare;

    public CrossfadeText()
    {
        _current = Line();
        _spare = Line();
        _spare.Opacity = 0;
        Children.Add(_current);
        Children.Add(_spare);
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    private void Swap(string text)
    {
        var outgoing = _current;
        var incoming = _spare;
        var outgoingShift = (TranslateTransform)outgoing.RenderTransform;
        var incomingShift = (TranslateTransform)incoming.RenderTransform;

        incoming.Text = text;
        incoming.Jump(OpacityProperty, 0);
        // In a style without travel, both lines stay put and only fade.
        bool travels = Motion.Active && Motion.Profile.Travel;
        incomingShift.Jump(TranslateTransform.YProperty, travels ? Travel : 0);

        // The new line waits until the old one is mostly gone; two lines of text half-visible in the same
        // place read as a smear. With nothing to replace, it comes straight in.
        TimeSpan wait = outgoing.Text.Length > 0 ? Motion.Fast * 0.6 : TimeSpan.Zero;
        outgoing.Animate(OpacityProperty, 0, Motion.Fast, Motion.Leave);
        if (travels) outgoingShift.Animate(TranslateTransform.YProperty, -Travel, Motion.Fast, Motion.Leave);
        incoming.Animate(OpacityProperty, 1, Motion.Base, delay: wait);
        incomingShift.Animate(TranslateTransform.YProperty, 0, Motion.Base, delay: wait);

        (_current, _spare) = (incoming, outgoing);
    }

    private static TextBlock Line() => new()
    {
        RenderTransform = new TranslateTransform(),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };
}
