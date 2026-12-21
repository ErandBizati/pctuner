using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PcTuner.App.Scene;
using PcTuner.Core.Storage;

namespace PcTuner.App.Controls;

/// <summary>How the treemap's blocks are coloured.</summary>
public enum TreemapColour { Folder, Age }

/// <summary>What a block of the treemap stands for.</summary>
/// <param name="Folder">The folder's index in the map, or for a file or a remainder the folder it is in.</param>
/// <param name="File">The file's index in its folder's kept files; -1 for a folder, -2 for the smaller files' remainder.</param>
public readonly record struct TreemapHit(int Folder, int File, Rect Bounds)
{
    public bool IsFolder => File == -1;
    public bool IsRest => File == -2;
}

/// <summary>
/// A squarified treemap of one folder of a drive map: its folders, and inside them their folders, as blocks
/// sized by bytes, its own largest files beside them, and the smaller files as one block. Drawn into two
/// visuals (the blocks, and the outline under the pointer) instead of thousands of elements, and drawn again
/// only when the folder, the colouring, the theme or the size changes.
/// </summary>
public sealed class Treemap : FrameworkElement
{
    private const int MaxBlocks = 5000;
    private const double MinBlock = 3;          // smaller is not drawn
    private const double Header = 17;           // the name strip of a folder big enough to be opened up
    private const int MaxDepth = 7;

    private readonly DrawingVisual _blocks = new(), _hover = new();
    private readonly VisualCollection _visuals;
    private readonly List<TreemapHit> _hits = [];
    private DriveMap? _map;
    private int _folder;
    private TreemapColour _colour;
    private DateTime _nowUtc = DateTime.UtcNow;
    private Size _drawnFor;
    private int _hovered = -1;
    private Color[] _palette = [];
    private readonly Dictionary<Color, SolidColorBrush> _brushes = [];
    private Typeface _face = new("Segoe UI");

    public Treemap()
    {
        _visuals = new VisualCollection(this) { _blocks, _hover };
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        Focusable = false;
    }

    /// <summary>The block under the pointer changed; null when it left the map.</summary>
    public event Action<TreemapHit?>? Hovered;

    /// <summary>A block was clicked.</summary>
    public event Action<TreemapHit>? Clicked;

    /// <summary>
    /// Whether a block (folder index, file index or -1 for the folder) was moved away since the map was made: it is
    /// drawn faded, labelled "gone" and not opened up. The map is a copy and is not changed.
    /// </summary>
    public Func<int, int, bool>? IsGone { get; set; }

    /// <summary>Draws again, after something <see cref="IsGone"/> answers changed.</summary>
    public void Refresh() => Redraw();

    /// <summary>Blocks drawn last time: for tests of the cost and for the log.</summary>
    public int BlockCount => _hits.Count;

    /// <summary>Shows a folder of a map, or nothing when <paramref name="map"/> is null.</summary>
    public void Show(DriveMap? map, int folder, TreemapColour colour)
    {
        if (ReferenceEquals(map, _map) && folder == _folder && colour == _colour && _map is not null) return;
        _map = map;
        _folder = folder;
        _colour = colour;
        _nowUtc = DateTime.UtcNow;
        Redraw();
    }

    /// <summary>Draws again in the theme's colours now in force.</summary>
    public void Repaint()
    {
        _palette = [];
        _brushes.Clear();
        Redraw();
    }

    /// <summary>The colour of a top-level block, for the legend beside the map.</summary>
    public Color ColourOf(int index) => Palette()[index % Palette().Length];

    /// <summary>The age colours, newest first, with their words: for the legend.</summary>
    public static (string Words, double Days)[] AgeSteps => [("this week", 7), ("this month", 30), ("this half-year", 182), ("this year", 365), ("older", double.MaxValue)];

    public Color AgeColour(double days)
    {
        // Recent is warm, old fades towards the card: what changed lately stands out.
        double t = days <= 7 ? 0 : days <= 30 ? 0.25 : days <= 182 ? 0.5 : days <= 365 ? 0.75 : 1;
        var card = Theme.Hex(Theme.Current.Card);
        Color hot = Look.Heat(0.86), cool = Look.Heat(0.08);
        return Look.Mix(Look.Mix(hot, cool, t), card, t * 0.55);
    }

    protected override int VisualChildrenCount => _visuals.Count;
    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size MeasureOverride(Size available) => new(
        double.IsInfinity(available.Width) ? 400 : available.Width,
        double.IsInfinity(available.Height) ? 300 : available.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        // Only when the size has really changed: a layout pass that gives the same size costs nothing.
        if (Math.Abs(info.NewSize.Width - _drawnFor.Width) >= 1 || Math.Abs(info.NewSize.Height - _drawnFor.Height) >= 1) Redraw();
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters p) => new PointHitTestResult(this, p.HitPoint);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        SetHover(Find(e.GetPosition(this)));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SetHover(-1);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        int at = Find(e.GetPosition(this));
        if (at >= 0) Clicked?.Invoke(_hits[at]);
    }

    private int Find(Point p)
    {
        // Drawn outside in, so the last block holding the point is the innermost.
        for (int i = _hits.Count - 1; i >= 0; i--)
            if (_hits[i].Bounds.Contains(p)) return i;
        return -1;
    }

    private void SetHover(int at)
    {
        if (at == _hovered) return;
        _hovered = at;
        using (var dc = _hover.RenderOpen())
        {
            if (at >= 0)
            {
                var pen = new Pen(Look.Solid(Look.Strong), 2);
                pen.Freeze();
                var r = _hits[at].Bounds;
                dc.DrawRectangle(null, pen, new Rect(r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2)));
            }
        }
        Hovered?.Invoke(at >= 0 ? _hits[at] : null);
    }

    private Color[] Palette()
    {
        if (_palette.Length > 0) return _palette;
        // Hues told apart with the common colour vision deficiencies, as the memory view's are, then the
        // theme's own colours for kinds of things. Softened towards the card so labels can sit on them.
        Color[] hues =
        [
            Color.FromRgb(0x39, 0x87, 0xE5), Color.FromRgb(0xD9, 0x59, 0x26), Color.FromRgb(0x19, 0x9E, 0x70), Look.Memory,
            Color.FromRgb(0xE0, 0xB8, 0x3A), Look.NetDown, Look.NetUp, Look.Disk,
        ];
        var card = Theme.Hex(Theme.Current.Card);
        _palette = [.. hues.Select(h => Look.Mix(h, card, Theme.Current.Dark ? 0.32 : 0.22))];
        _face = new Typeface(Theme.Current.Font is { Length: > 0 } font ? Look.Type(font) : new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        return _palette;
    }

    private SolidColorBrush Brush(Color c)
    {
        if (!_brushes.TryGetValue(c, out var b))
        {
            if (_brushes.Count > 512) _brushes.Clear();
            _brushes[c] = b = Look.Solid(c);
        }
        return b;
    }

    private void Redraw()
    {
        _hits.Clear();
        _hovered = -1;
        using (_hover.RenderOpen()) { }
        _drawnFor = RenderSize;
        using var dc = _blocks.RenderOpen();
        if (_map is not { } map || ActualWidth < 4 || ActualHeight < 4) return;
        var palette = Palette();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var area = new Rect(0, 0, ActualWidth, ActualHeight);
        Lay(dc, map, _folder, area, 0, -1, palette, dpi);
    }

    // One folder's contents laid into an area: its folders, its kept files, and its remainder.
    private void Lay(DrawingContext dc, DriveMap map, int folder, Rect area, int depth, int group, Color[] palette, double dpi)
    {
        var f = map.Folders[folder];
        var children = map.ChildrenOf(folder);
        // Small folders and files beyond what can be seen are left to the remainder.
        int folderCount = 0;
        while (folderCount < children.Count && folderCount < 400 && map.Folders[children[folderCount]].TotalBytes > 0) folderCount++;
        int fileCount = 0;
        while (fileCount < f.Files.Count && fileCount < 60 && f.Files[fileCount].Bytes > 0) fileCount++;

        var sizes = new double[folderCount + fileCount + 1];
        long shown = 0;
        for (int i = 0; i < folderCount; i++) shown += map.Folders[children[i]].TotalBytes;
        for (int i = 0; i < fileCount; i++) shown += f.Files[i].Bytes;
        for (int i = 0; i < folderCount; i++) sizes[i] = map.Folders[children[i]].TotalBytes;
        for (int i = 0; i < fileCount; i++) sizes[folderCount + i] = f.Files[i].Bytes;
        sizes[^1] = Math.Max(0, f.TotalBytes - shown); // the smaller files and anything not drawn
        var rects = TreemapLayout.Squarify(sizes, area);

        for (int i = 0; i < sizes.Length && _hits.Count < MaxBlocks; i++)
        {
            var r = rects[i];
            if (r.IsEmpty || r.Width < MinBlock || r.Height < MinBlock) continue;
            bool isFolder = i < folderCount, isRest = i == sizes.Length - 1;
            int child = isFolder ? children[i] : folder;
            int g = depth == 0 ? (isFolder ? i : isRest ? -1 : palette.Length - 1 - i % 2) : group;
            long newest = isFolder ? map.Folders[child].NewestChange : isRest ? f.NewestChange : f.Files[i - folderCount].LastWrite;

            Color fill = _colour == TreemapColour.Age
                ? AgeColour(newest > 0 ? (_nowUtc - DateTime.FromFileTimeUtc(newest)).TotalDays : 9999)
                : g < 0 ? Look.Mix(Look.Faint, Theme.Hex(Theme.Current.Card), 0.45) : palette[g % palette.Length];
            // Inner levels a step lighter or darker, so nesting reads; files a step further.
            double step = depth * 0.10 + (isFolder ? 0 : 0.12);
            if (step > 0) fill = Look.Mix(fill, Theme.Current.Dark ? Colors.Black : Colors.White, Math.Min(0.5, step));
            if (isRest) fill = Look.Mix(fill, Theme.Hex(Theme.Current.Card), 0.35);
            bool gone = !isRest && IsGone is { } isGone && isGone(child, isFolder ? -1 : i - folderCount);
            if (gone) fill = Look.Mix(fill, Theme.Hex(Theme.Current.Card), 0.78);

            var block = new Rect(r.X + 0.5, r.Y + 0.5, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
            dc.DrawRectangle(Brush(fill), null, block);
            _hits.Add(new TreemapHit(child, isFolder ? -1 : isRest ? -2 : i - folderCount, block));

            string name = isFolder ? map.Folders[child].Name : isRest ? (f.RestCount > 0 ? $"{f.RestCount:N0} smaller files" : "") : f.Files[i - folderCount].Name;
            if (gone) name += " (gone)";
            bool open = !gone && isFolder && depth + 1 < MaxDepth && block.Width > 46 && block.Height > Header + 22;
            if (open)
            {
                Label(dc, name, sizes[i], fill, new Rect(block.X + 4, block.Y + 1, block.Width - 8, Header - 1), dpi, depth == 0);
                Lay(dc, map, child, new Rect(block.X + 2, block.Y + Header, block.Width - 4, block.Height - Header - 2), depth + 1, g, palette, dpi);
            }
            else if (block.Width > 38 && block.Height > 15 && name.Length > 0)
            {
                Label(dc, name, sizes[i], fill, new Rect(block.X + 4, block.Y + 1, block.Width - 8, block.Height - 2), dpi, false);
            }
        }
    }

    private void Label(DrawingContext dc, string name, double bytes, Color fill, Rect room, double dpi, bool strong)
    {
        if (room.Width < 20 || room.Height < 12) return;
        // Dark letters on a light block, light on a dark one, whatever the theme.
        var ink = Theme.Contrast(fill, Color.FromRgb(0x11, 0x11, 0x11)) >= 4.5 ? Color.FromRgb(0x11, 0x11, 0x11) : Colors.White;
        var text = new FormattedText(name, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _face, 11.5, Brush(ink), dpi)
        {
            MaxTextWidth = room.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
        };
        if (strong) text.SetFontWeight(FontWeights.SemiBold);
        dc.DrawText(text, new Point(room.X, room.Y + 1));
        if (room.Height >= 30 && !strong)
        {
            var size = new FormattedText(StorageText.Size((long)bytes), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _face, 10.5, Brush(Look.Mix(ink, fill, 0.3)), dpi)
            {
                MaxTextWidth = room.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            dc.DrawText(size, new Point(room.X, room.Y + 15));
        }
        else if (strong && text.Width + 60 < room.Width)
        {
            var size = new FormattedText(StorageText.Size((long)bytes), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, _face, 10.5, Brush(Look.Mix(ink, fill, 0.3)), dpi);
            dc.DrawText(size, new Point(room.X + text.Width + 8, room.Y + 2));
        }
    }
}
