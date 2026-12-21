using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The one palette and the few materials every 3D scene and every panel over it is made from, as the theme in
/// use has them. Scenes take colours and surfaces from here and nowhere else, so the views cannot drift apart.
///
/// The idea of the look: a page from a service manual. Parts are flat-coloured solids with inked edges, in
/// quiet colours, so that anything bright is a reading. Colour says what a thing is (each resource has its
/// own), and heat (the cool-to-hot ramp) says how hard it is working.
///
/// Everything here is replaced when the theme changes (<see cref="Use"/>); a scene then has to be made again.
/// </summary>
public static class Look
{
    // What a thing is.
    public static Color Cpu { get; private set; }
    public static Color Gpu { get; private set; }
    public static Color Memory { get; private set; }
    public static Color Disk { get; private set; }
    public static Color NetDown { get; private set; }
    public static Color NetUp { get; private set; }
    public static Color Frames { get; private set; }

    // What state it is in.
    public static Color Focus { get; private set; }     // the app in front: the accent
    public static Color OnRecord { get; private set; }
    public static Color Held { get; private set; }
    public static Color Watched { get; private set; }
    public static Color Info { get; private set; }
    public static Color Good { get; private set; }
    public static Color Warn { get; private set; }
    public static Color Bad { get; private set; }
    public static Color Now { get; private set; }

    // Words and the things they stand on.
    public static Color Strong { get; private set; }
    public static Color Text { get; private set; }
    public static Color Dim { get; private set; }
    public static Color Faint { get; private set; }
    public static Color Track { get; private set; }
    public static Color Well { get; private set; }
    public static Color Edge { get; private set; }
    public static Color Window { get; private set; }

    private static Color[] _heat = [];
    private static readonly double[] HeatAt = [0, 0.5, 0.78, 1];

    /// <summary>Cool at rest, through the middle, amber when busy, red when flat out. <paramref name="load"/> is 0 to 1.</summary>
    public static Color Heat(double load)
    {
        load = Math.Clamp(load, 0, 1);
        for (int i = 1; i < _heat.Length; i++)
        {
            if (load <= HeatAt[i]) return Mix(_heat[i - 1], _heat[i], (load - HeatAt[i - 1]) / (HeatAt[i] - HeatAt[i - 1]));
        }
        return _heat[^1];
    }

    private const int HeatSteps = 40;
    private static Material[] _heatFlat = [];

    /// <summary>A shared flat surface for a load of 0 to 1: frozen, so a part changes colour by swapping, not by animating a brush.</summary>
    public static Material HeatMaterial(double load) => _heatFlat[(int)Math.Round(Math.Clamp(load, 0, 1) * HeatSteps)];

    /// <summary>One flat colour, lit and nothing more: no shine, no glow. Everything in the drawing is made of this.</summary>
    public static Material Flat(Color color)
    {
        var material = new DiffuseMaterial(Solid(color));
        material.Freeze();
        return material;
    }

    /// <summary>The sheet behind the drawing, for mixing colours back towards it, and the dark ink on it.</summary>
    public static Color SheetColor { get; private set; }
    public static Color InkColor { get; private set; }

    // What the drawing's parts are made of.
    public static Material Bone { get; private set; } = null!;       // housings, fan blades
    public static Material Metal { get; private set; } = null!;      // heat sinks, brackets
    public static Material Copper { get; private set; } = null!;     // heat pipes, cold plates
    public static Material Gunmetal { get; private set; } = null!;   // dark silver: some cards' frames
    public static Material Slate { get; private set; } = null!;      // shrouds, sockets
    public static Material Coal { get; private set; } = null!;       // chips, openings
    public static Material Hose { get; private set; } = null!;       // rubber
    public static Material Board { get; private set; } = null!;      // the motherboard
    public static Material Card { get; private set; } = null!;       // smaller boards
    public static Material Lay { get; private set; } = null!;        // tracks under the board's colour
    public static Material Gold { get; private set; } = null!;       // contacts
    public static Material Empty { get; private set; } = null!;      // the unlit part of a gauge
    public static Material Accent { get; private set; } = null!;     // hubs and caps: the maker's colour
    public static Material Fan { get; private set; } = null!;
    public static Material Shroud { get; private set; } = null!;     // the graphics card's shroud and back plate
    public static Material Cooler { get; private set; } = null!;     // the cooler's fan frames and radiator

    // What it is drawn with.
    public static Material InkDark { get; private set; } = null!;
    public static Material InkLight { get; private set; } = null!;
    public static Material InkCentre { get; private set; } = null!;
    public static Material InkHot { get; private set; } = null!;
    public static Material InkWarn { get; private set; } = null!;
    public static Material InkBad { get; private set; } = null!;

    /// <summary>What a part's name is printed in, on light parts and on dark ones.</summary>
    public static Color PrintDark { get; private set; }
    public static Color PrintLight { get; private set; }

    static Look() => Use(Theme.Bizati);

    /// <summary>Takes every colour from a theme.</summary>
    public static void Use(Theme t)
    {
        static Color C(string hex) => Theme.Hex(hex);
        (Cpu, Gpu, Memory, Disk, NetDown, NetUp, Frames) = (C(t.Cpu), C(t.Gpu), C(t.Memory), C(t.Disk), C(t.NetDown), C(t.NetUp), C(t.Frames));
        (Focus, OnRecord, Held, Watched) = (C(t.Accent), C(t.OnRecord), C(t.Held), C(t.Watched));
        (Info, Good, Warn, Bad, Now) = (C(t.Info), C(t.Good), C(t.Warn), C(t.Bad), C(t.Orange));
        (Strong, Text, Dim, Faint, Track, Well, Edge, Window) = (C(t.Strong), C(t.Text), C(t.Dim), C(t.Faint), C(t.Track), C(t.Well), C(t.Edge), C(t.Window));
        _heat = [.. t.Heat.Select(C)];
        _heatFlat = [.. Enumerable.Range(0, HeatSteps + 1).Select(i => Flat(Heat(i / (double)HeatSteps)))];
        (SheetColor, InkColor) = (C(t.Sheet), C(t.InkDark));
        (Bone, Metal, Copper, Slate, Coal) = (Flat(C(t.Bone)), Flat(C(t.Metal)), Flat(C(t.Copper)), Flat(C(t.Slate)), Flat(C(t.Coal)));
        (Board, Card, Lay, Gold, Empty) = (Flat(C(t.Board)), Flat(C(t.Sub)), Flat(C(t.Copperlay)), Flat(C(t.Gold)), Flat(C(t.Empty)));
        Gunmetal = Flat(Mix(C(t.Metal), C(t.Slate), 0.5));
        Hose = Flat(Mix(C(t.Slate), C(t.InkLight), 0.22));
        (Accent, Fan, Shroud, Cooler) = (Flat(Focus), Bone, Slate, Slate);
        (InkDark, InkLight, InkCentre) = (Flat(InkColor), Flat(C(t.InkLight)), Flat(C(t.InkCentre)));
        (InkHot, InkWarn, InkBad) = (Flat(Focus), Flat(Warn), Flat(Bad));
        (PrintDark, PrintLight) = (InkColor, C(t.Bone));
        (Sheet, SheetGrid) = (MakeSheet(SheetColor, C(t.SheetEdge)), MakeGrid(C(t.Grid), t.Dark));
    }

    /// <summary>The user's own colours for some parts, over the theme's. Null keeps the theme's.</summary>
    public static void Dress(Color? board, Color? shroud, Color? fans, Color? cooler)
    {
        if (board is { } b) (Board, Lay) = (Flat(b), Flat(Mix(b, Theme.Contrast(b, Colors.White) > 4 ? Colors.White : Colors.Black, 0.25)));
        if (shroud is { } s) Shroud = Flat(s);
        if (fans is { } f) Fan = Flat(f);
        if (cooler is { } c) Cooler = Flat(c);
    }

    /// <summary>The ink that shows on a part of this colour.</summary>
    public static Ink On(Material material) =>
        material is DiffuseMaterial { Brush: SolidColorBrush { Color: var c } } && Theme.Contrast(c, Colors.Black) < 5 ? Ink.Light : Ink.Dark;

    /// <summary>A colour as words are written in it on the drawing: nearer to the ink, so small letters can be read.</summary>
    public static Color Word(Color color) => Mix(color, Strong, 0.35);

    /// <summary>The sheet everything is drawn on, a little lighter in the middle.</summary>
    public static Brush Sheet { get; private set; } = null!;
    /// <summary>Its printed grid: a line every 24 pixels and a stronger one every 120.</summary>
    public static Brush SheetGrid { get; private set; } = null!;

    private static Brush MakeSheet(Color middle, Color edge)
    {
        var brush = new RadialGradientBrush { Center = new Point(0.42, 0.45), GradientOrigin = new Point(0.42, 0.45), RadiusX = 0.8, RadiusY = 0.9 };
        brush.GradientStops.Add(new GradientStop(middle, 0));
        brush.GradientStops.Add(new GradientStop(edge, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush MakeGrid(Color ink, bool dark)
    {
        const double Cell = 24, Block = Cell * 5;
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            var fine = Solid(Color.FromArgb((byte)(dark ? 0x0D : 0x1C), ink.R, ink.G, ink.B));
            var strong = Solid(Color.FromArgb((byte)(dark ? 0x1E : 0x3A), ink.R, ink.G, ink.B));
            for (int i = 0; i < 5; i++)
            {
                dc.DrawRectangle(i == 0 ? strong : fine, null, new Rect(i * Cell, 0, 1, Block));
                dc.DrawRectangle(i == 0 ? strong : fine, null, new Rect(0, i * Cell, Block, 1));
            }
        }
        var brush = new DrawingBrush(drawing) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, Block, Block), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, Block, Block), ViewboxUnits = BrushMappingMode.Absolute };
        RenderOptions.SetCachingHint(brush, CachingHint.Cache);
        brush.Freeze();
        return brush;
    }

    /// <summary>The typeface of the drawing: the DIN letters of road signs and engineers' drawings, which Windows has as Bahnschrift.</summary>
    public static readonly FontFamily Lettering = new("Bahnschrift, Segoe UI");

    /// <summary>A typeface by name: one that comes with the app when it has it, else Windows' own.</summary>
    public static FontFamily Type(string name) => new(new Uri("pack://application:,,,/"), $"./Fonts/#{name}, {name}, Segoe UI");

    /// <summary>Words printed on a part: up to two lines, centred, on nothing. Held as a picture, made once.</summary>
    public static Material Print(string small, string large, Color color, double width, double height)
    {
        const double Scale = 160; // pixels to a scene unit: enough to stay sharp when zoomed in
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            FormattedText Set(string text, double size, FontWeight weight)
            {
                var set = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(Lettering, FontStyles.Normal, weight, FontStretches.Normal), size, Solid(color), 1);
                // Long names shrink to fit; they are never cut.
                double room = width * Scale * 0.92;
                if (set.Width > room) set.SetFontSize(size * room / set.Width);
                return set;
            }
            var first = Set(small, height * Scale * 0.22, FontWeights.Normal);
            var second = Set(large, height * Scale * 0.40, FontWeights.SemiBold);
            double top = (height * Scale - first.Height - second.Height) / 2;
            dc.DrawText(first, new Point((width * Scale - first.Width) / 2, top));
            dc.DrawText(second, new Point((width * Scale - second.Width) / 2, top + first.Height));
        }
        var picture = new RenderTargetBitmap((int)(width * Scale), (int)(height * Scale), 96, 96, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        var brush = new ImageBrush(picture);
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
        brush.Freeze();
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    public static Color Mix(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(from.R + (to.R - from.R) * t), (byte)(from.G + (to.G - from.G) * t), (byte)(from.B + (to.B - from.B) * t));
    }

    public static Color Scale(Color c, double by) =>
        Color.FromRgb((byte)Math.Min(255, c.R * by), (byte)Math.Min(255, c.G * by), (byte)Math.Min(255, c.B * by));

    public static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
