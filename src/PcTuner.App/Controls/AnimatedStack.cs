using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PcTuner.App.Controls;

/// <summary>
/// A vertical list whose items have identity. Given the keys that should be showing, in order, it slides
/// existing items to their new positions, brings new ones in and lets removed ones fade out, rather than
/// redrawing the list. Used for the process table (keyed by pid) and the findings (keyed by finding id).
/// </summary>
public sealed class AnimatedStack : Panel
{
    private const double EnterFrom = 14; // pixels to the right an item starts from

    private sealed class Item
    {
        public required FrameworkElement Element;
        public readonly TranslateTransform Offset = new();
        public int Order;
        public double Top = double.NaN; // NaN until first placed
    }

    private readonly Dictionary<object, Item> _items = [];

    public double Spacing { get; set; }

    /// <summary>Makes the list show exactly these keys in this order, creating an element for any new key.</summary>
    public void Sync<TKey>(IReadOnlyList<TKey> keys, Func<TKey, FrameworkElement> create) where TKey : notnull
    {
        var wanted = new HashSet<object>(keys.Count);
        foreach (var key in keys) wanted.Add(key);

        foreach (var (key, item) in _items.Where(i => !wanted.Contains(i.Key)).ToList())
        {
            _items.Remove(key);
            Dismiss(item);
        }

        for (int i = 0; i < keys.Count; i++)
        {
            if (!_items.TryGetValue(keys[i], out var item))
            {
                item = new Item { Element = create(keys[i]) };
                item.Element.RenderTransform = item.Offset;
                _items[keys[i]] = item;
                Children.Add(item.Element);
            }
            item.Order = i;
        }

        InvalidateMeasure();
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size available)
    {
        var slot = new Size(available.Width, double.PositiveInfinity);
        foreach (UIElement child in Children) child.Measure(slot);

        double height = _items.Values.Sum(i => i.Element.DesiredSize.Height) + Spacing * Math.Max(0, _items.Count - 1);
        double width = double.IsInfinity(available.Width) ? _items.Values.Select(i => i.Element.DesiredSize.Width).DefaultIfEmpty().Max() : available.Width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        // Every child is laid out at the top and moved by its transform, so repositioning is a transform
        // animation rather than a layout change. Items on their way out keep the place they had.
        foreach (UIElement child in Children)
            child.Arrange(new Rect(0, 0, final.Width, child.DesiredSize.Height));

        double top = 0;
        bool othersMoved = false;
        var arriving = new List<Item>();
        foreach (var item in _items.Values.OrderBy(i => i.Order))
        {
            if (double.IsNaN(item.Top))
            {
                item.Offset.Jump(TranslateTransform.YProperty, top);
                arriving.Add(item);
            }
            else if (item.Top != top)
            {
                // An item moving up has been promoted, so it passes in front of the ones it overtakes.
                SetZIndex(item.Element, top < item.Top ? 1 : 0);
                item.Offset.Animate(TranslateTransform.YProperty, top, Motion.Base, Motion.Move);
                othersMoved = true;
            }
            item.Top = top;
            top += item.Element.DesiredSize.Height + Spacing;
        }

        // When existing items have to make room, they move first and the newcomer appears in the space they
        // leave. Starting both at once has the newcomer fading in underneath an item still sliding off it,
        // and so does starting it before they have arrived: a move that eases out is still a fifth of the
        // way short two thirds of the way through its time.
        // In a style without travel the others are already in place, so there is nothing to wait for.
        bool wait = othersMoved && Motion.Profile.Travel;
        foreach (var item in arriving) Admit(item, wait ? Motion.Base : TimeSpan.Zero);
        return final;
    }

    private static void Admit(Item item, TimeSpan delay)
    {
        if (!Motion.Active) return;
        item.Element.Jump(OpacityProperty, 0);
        item.Offset.Jump(TranslateTransform.XProperty, Motion.Profile.Travel ? EnterFrom : 0);
        item.Element.Animate(OpacityProperty, 1, Motion.Slow, delay: delay);
        item.Offset.Animate(TranslateTransform.XProperty, 0, Motion.Slow, delay: delay);
    }

    private void Dismiss(Item item)
    {
        item.Element.IsHitTestVisible = false;
        // In a style without travel the others snap into this item's place at once, so it goes at once too;
        // fading it out would leave it showing through the gaps between them for a frame or two.
        if (!Motion.Profile.Travel)
        {
            Children.Remove(item.Element);
            return;
        }
        item.Offset.Animate(TranslateTransform.XProperty, EnterFrom / 2, Motion.Fast, Motion.Leave);
        item.Element.Animate(OpacityProperty, 0, Motion.Fast, Motion.Leave, then: () => Children.Remove(item.Element));
    }
}
