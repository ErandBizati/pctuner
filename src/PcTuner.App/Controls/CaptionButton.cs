using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PcTuner.App.Controls;

/// <summary>
/// One of the three buttons of the window's own title bar: a line drawing on a full-height target.
///
/// <see cref="Over"/> says whether the pointer is on it, in place of IsMouseOver: Windows must be told that
/// the middle button is the maximize button for its snap layouts to open over it, and from then on the
/// pointer is Windows' business there and WPF no longer hears of it (see MainWindow.Chrome.cs).
/// </summary>
public sealed class CaptionButton : Button
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(CaptionButton));
    public static readonly DependencyProperty OverProperty = DependencyProperty.Register(nameof(Over), typeof(bool), typeof(CaptionButton));
    public static readonly DependencyProperty DownProperty = DependencyProperty.Register(nameof(Down), typeof(bool), typeof(CaptionButton));

    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public bool Over { get => (bool)GetValue(OverProperty); set => SetValue(OverProperty, value); }
    public bool Down { get => (bool)GetValue(DownProperty); set => SetValue(DownProperty, value); }

    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        Over = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Over = false;
    }

    protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsPressedChanged(e);
        Down = IsPressed;
    }
}
