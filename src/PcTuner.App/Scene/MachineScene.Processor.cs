using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Media3D;
using PcTuner.Core.Machine;

namespace PcTuner.App.Scene;

/// <summary>
/// The processor and its socket, after the one that is fitted: the size of its package, pins or pads, the shape of
/// its lid, how many dies are under it and which threads run on which. The dies are drawn larger than they are, or
/// the tiles on them could not be read; how they lie to one another follows the real package.
/// </summary>
public sealed partial class MachineScene
{
    private const double Millimetre = 2.1 / 40; // on the processor, which is drawn larger than the board round it
    private const double Floor = 0.24;          // the top of the package

    private readonly Processor _cpu;
    private readonly double _pw, _pd;           // half the package, across and along
    private readonly double _postX, _postZ;     // where the cooler is bolted down, from the middle

    private (double X, double Z)[] Posts => [(-_postX, -_postZ), (_postX, -_postZ), (_postX, _postZ), (-_postX, _postZ)];

    /// <summary>Half the package and the place of the cooler's bolts. The server sizes are drawn smaller, to fit between the parts round them.</summary>
    private static (double Width, double Depth, double PostX, double PostZ) Measure(ProcessorModel model)
    {
        double width = model.Width * Millimetre / 2, depth = model.Depth * Millimetre / 2, fit = Math.Min(1, 1.45 / depth);
        return (width * fit, depth * fit, Math.Max(1.22, width * fit + 0.24), Math.Max(1.22, depth * fit + 0.24));
    }

    /// <summary>The contacts under the package or in its socket: a grid with an empty middle, as offsets from the middle.</summary>
    private IEnumerable<(double X, double Z)> Grid(double step = 0.14)
    {
        int across = (int)((_pw * 2 - 0.3) / step), along = (int)((_pd * 2 - 0.3) / step);
        for (int i = 0; i <= across; i++)
            for (int j = 0; j <= along; j++)
            {
                double x = (i - across / 2.0) * step, z = (j - along / 2.0) * step;
                if (Math.Abs(x) > _pw * 0.33 || Math.Abs(z) > _pd * 0.33) yield return (x, z);
            }
    }

    private void DrawSocket(Draft board)
    {
        double w = _pw, d = _pd;
        // Pin 1, at the corner nearest the back panel and the board's top edge.
        void Corner(double grow, double y, double size) =>
            board.Prism(Look.Bone, [new(ChipX - w - grow, ChipZ - d - grow), new(ChipX - w - grow, ChipZ - d - grow + size), new(ChipX - w - grow + size, ChipZ - d - grow)], y, y + 0.005, Ink.None);
        switch (_cpu.Model.Contacts)
        {
            case Contacts.Pins:
                // A plastic body with a hole for every pin, the cam at the side of the memory, and a lever along the front.
                board.Box(Look.Slate, ChipX - w - 0.06, 0, ChipZ - d - 0.06, ChipX + w + 0.06, 0.09, ChipZ + d + 0.06, Ink.Light, Draft.Fine);
                board.Box(Look.Slate, ChipX + w + 0.06, 0, ChipZ - d * 0.96, ChipX + w + 0.3, 0.14, ChipZ + d * 0.8, Ink.Light, Draft.Fine);
                board.Box(Look.Coal, ChipX - w * 0.3, 0.09, ChipZ - d * 0.3, ChipX + w * 0.3, 0.092, ChipZ + d * 0.3, Ink.None);
                foreach (var (x, z) in Grid()) board.Block(Look.Gold, ChipX + x, 0.09, ChipZ + z, 0.045, 0.006, 0.045, Ink.None);
                board.Wire(Look.Metal, 0.06, new(ChipX + w + 0.2, 0.08, ChipZ + d + 0.02), new(ChipX + w + 0.2, 0.08, ChipZ + d + 0.16), new(ChipX - w + 0.1, 0.08, ChipZ + d + 0.16), new(ChipX - w + 0.02, 0.14, ChipZ + d + 0.16));
                Corner(0.04, 0.09, 0.2);
                break;
            case Contacts.Pads:
                // A bed of springs, and round it the steel frame that presses the processor down by its lid.
                board.Box(Look.Coal, ChipX - w, 0, ChipZ - d, ChipX + w, 0.06, ChipZ + d, Ink.Light, Draft.Fine);
                foreach (var (x, z) in Grid()) board.Block(Look.Gold, ChipX + x, 0.06, ChipZ + z, 0.06, 0.014, 0.035, Ink.None);
                foreach (int side in (int[])[-1, 1])
                {
                    board.Block(Look.Metal, ChipX + side * (w + 0.09), 0, ChipZ, 0.14, 0.15, d * 2 + 0.28, Ink.Dark, Draft.Fine);
                    board.Block(Look.Metal, ChipX, 0, ChipZ + side * (d + 0.08), w * 2 + 0.04, 0.15, 0.12, Ink.Dark, Draft.Fine);
                }
                if (_cpu.Model.Lid == LidShape.Wide) // three screws in place of a lever
                    foreach (var (x, z) in ((double, double)[])[(0, -d - 0.08), (-w * 0.7, d + 0.08), (w * 0.7, d + 0.08)]) board.Post(Look.Gold, ChipX + x, ChipZ + z, 0.07, 0.15, 0.2, sides: 6);
                else board.Wire(Look.Metal, 0.05, new(ChipX + w + 0.2, 0.17, ChipZ - d), new(ChipX + w + 0.2, 0.17, ChipZ + d + 0.05), new(ChipX + w + 0.08, 0.17, ChipZ + d + 0.05));
                Corner(0.14, 0.152, 0.18);
                break;
            default:
                // Soldered: only the lands, and a printed frame.
                foreach (var (x, z) in Grid()) board.Block(Look.Metal, ChipX + x, 0, ChipZ + z, 0.06, 0.014, 0.06, Ink.None);
                foreach (int side in (int[])[-1, 1])
                {
                    board.Line(new(ChipX - w - 0.06, 0.006, ChipZ + side * (d + 0.06)), new(ChipX + w + 0.06, 0.006, ChipZ + side * (d + 0.06)), Look.On(Look.Board));
                    board.Line(new(ChipX + side * (w + 0.06), 0.006, ChipZ - d - 0.06), new(ChipX + side * (w + 0.06), 0.006, ChipZ + d + 0.06), Look.On(Look.Board));
                }
                Corner(0.1, 0.002, 0.14);
                break;
        }
    }

    private Cells BuildProcessor(out GeometryModel3D tileEdges)
    {
        const string Tag = "cpu.total";
        double w = _pw, d = _pd;
        var model = _cpu.Model;
        var package = new Draft();
        package.Slab(Look.Card, ChipX - w, ChipZ - d, ChipX + w, ChipZ + d, 0.13, Floor, 0.05, Ink.Light);
        package.Prism(Look.Gold, [new(ChipX - w + 0.05, ChipZ - d + 0.05), new(ChipX - w + 0.05, ChipZ - d + 0.21), new(ChipX - w + 0.21, ChipZ - d + 0.05)], Floor, Floor + 0.005, Ink.None);
        if (model.Lid is LidShape.Legged or LidShape.Bare) // small parts in the open, along the edges
            foreach (int side in (int[])[-1, 1])
                foreach (double at in (double[])[-0.46, -0.34, 0.34, 0.46])
                {
                    package.Block(Look.Metal, ChipX + side * w * 0.88, Floor, ChipZ + d * at, 0.1, 0.04, 0.06, Ink.Dark, Draft.Fine);
                    if (model.Lid == LidShape.Legged) package.Block(Look.Metal, ChipX + w * at, Floor, ChipZ + side * d * 0.88, 0.06, 0.04, 0.1, Ink.Dark, Draft.Fine);
                }

        // Underneath: pins, pads or balls.
        foreach (var (x, z) in Grid())
        {
            if (model.Contacts == Contacts.Pins) package.Block(Look.Gold, ChipX + x, 0.03, ChipZ + z, 0.04, 0.1, 0.04, Ink.None);
            else if (model.Contacts == Contacts.Pads) package.Block(Look.Gold, ChipX + x, 0.122, ChipZ + z, 0.09, 0.008, 0.075, Ink.None);
            else package.Block(Look.Metal, ChipX + x, 0.09, ChipZ + z, 0.07, 0.04, 0.07, Ink.None);
        }
        Add(package, _package, Tag);
        tileEdges = AddInk(Nothing, Ink.Dark, _package, Tag);
        BuildLid(Tag);

        if (Options.Cooler == "air") BuildAirCooler(Tag);
        else BuildLiquidCooler(Tag, Options.Cooler == "aio360" ? 3 : 2);

        return Scale(new Point3D(ChipX - 1.22, 0.0, ChipZ + Math.Max(1.5, d + 0.42)), new Vector3D(1, 0, 0), 2.44, 25, Look.Cpu, null, Tag);
    }

    /// <summary>Half of the flat top of the lid, where the name goes.</summary>
    private (double Width, double Depth) LidTop => _cpu.Model.Lid switch
    {
        LidShape.Plain => (_pw * 0.93, _pd * 0.93),
        LidShape.Eared => (_pw * 0.74, _pd * 0.80),
        LidShape.Legged => (_pw * 0.72, _pd * 0.72),
        LidShape.Wide => (_pw * 0.80, _pd * 0.84),
        _ => (_pw, _pd),
    };

    private void BuildLid(string tag)
    {
        const double Top = 0.52;
        bool bare = _cpu.Model.Lid == LidShape.Bare;
        double w = _pw, d = _pd, low = bare ? 0.4 : 0.31;
        var (tw, td) = LidTop;
        var lid = new Draft();
        void Plate(double x, double z, double y0, double y1, double cut) => lid.Slab(Look.Metal, ChipX - x, ChipZ - z, ChipX + x, ChipZ + z, y0, y1, cut);
        switch (_cpu.Model.Lid)
        {
            case LidShape.Plain:
                Plate(tw, td, low, Top, 0.14);
                break;
            case LidShape.Eared:
                // The raised middle, its lower rim, and the two ears the frame presses on.
                foreach (int side in (int[])[-1, 1]) lid.Block(Look.Metal, ChipX + side * (tw + w * 0.94) / 2, low, ChipZ, w * 0.94 - tw, 0.07, d, Ink.Dark, Draft.Fine);
                Plate(tw + 0.05, td + 0.06, low, 0.4, 0.06);
                Plate(tw, td, 0.4, Top, 0.08);
                break;
            case LidShape.Legged:
                // Eight legs: one at each corner and one in the middle of each side. The gaps narrow towards the middle.
                var outline = new List<Point>();
                foreach (var (along, outwards) in ((double, double)[])[(-0.95, 0.95), (-0.62, 0.95), (-0.47, 0.72), (-0.2425, 0.72), (-0.32, 0.95), (0.32, 0.95), (0.2425, 0.72), (0.47, 0.72), (0.62, 0.95)]) outline.Add(new(-outwards, along));
                for (int i = 0; i < 27; i++) outline.Add(new(outline[i].Y, -outline[i].X)); // the next side is this one, a quarter turn on
                lid.Notched(Look.Metal, new(ChipX, ChipZ), [.. outline.Select(p => new Point(ChipX + p.X * w, ChipZ + p.Y * d))], low, Top, Ink.Dark);
                break;
            case LidShape.Wide:
                Plate(w * 0.92, d * 0.93, low, 0.4, 0.1);
                Plate(tw, td, 0.4, Top, 0.1);
                break;
            default:
                // No lid: what lies on the silicon is the laptop's own cold plate.
                lid.Slab(Look.Copper, ChipX - w, ChipZ - d, ChipX + w, ChipZ + d, low, Top, 0.1);
                break;
        }
        // What is left of the paste, on the underside.
        lid.Slab(Look.Coal, ChipX - tw * 0.55, ChipZ - td * 0.5, ChipX + tw * 0.55, ChipZ + td * 0.5, low - 0.008, low, 0.12, Ink.None);
        Add(lid, _lid, tag);
    }

    // --- dies ---

    /// <summary>The dies with cores, one after another, and the others. In the board's directions, as offsets from the middle.</summary>
    private static (List<Rect> Cores, List<Rect> Others) LayDies(Silicon silicon, int dies, double w, double d)
    {
        // Fractions of the space there is, from the corner towards the back panel and the board's top edge.
        Rect At(double x, double z, double width, double depth) => new((x * 2 - 1) * w, (z * 2 - 1) * d, width * 2 * w, depth * 2 * d);
        var cores = new List<Rect>();
        var others = new List<Rect>();
        switch (silicon)
        {
            case Silicon.Chiplets:
                // The cores lie towards the expansion slots, which is why some coolers can be set a little that way.
                others.Add(At(0.1, 0, 0.8, 0.3));
                if (dies == 1) cores.Add(At(0.4, 0.37, 0.6, 0.63));
                else for (int i = 0; i < 2; i++) cores.Add(At(i * 0.515, 0.37, 0.485, 0.63));
                break;
            case Silicon.Ring:
                others.Add(At(0.12, 0.39, 0.76, 0.22));
                // As many at one end as at the other.
                for (int end = 0; end < 2; end++)
                {
                    int here = end == 0 ? (dies + 1) / 2 : dies / 2;
                    if (here == 0) continue;
                    int columns = here > 4 ? 3 : Math.Min(2, here), rows = (here + columns - 1) / columns;
                    for (int i = 0; i < here; i++)
                        cores.Add(At((double)(i % columns) / columns + 0.015, end * 0.65 + i / columns * 0.35 / rows + 0.01, 1.0 / columns - 0.03, 0.35 / rows - 0.02));
                }
                break;
            case Silicon.Quarters:
                // Four always, so that the lid lies flat. With two at work they are the ones across from each other.
                var corners = (Rect[])[At(0, 0, 0.485, 0.485), At(0.515, 0.515, 0.485, 0.485), At(0.515, 0, 0.485, 0.485), At(0, 0.515, 0.485, 0.485)];
                cores.AddRange(corners[..dies]);
                others.AddRange(corners[dies..]);
                break;
            case Silicon.Tiles when d > w * 1.5:
                cores.Add(At(0.05, 0, 0.9, 0.48));
                others.AddRange([At(0.05, 0.49, 0.9, 0.3), At(0.05, 0.8, 0.9, 0.2)]);
                break;
            case Silicon.Tiles:
                cores.Add(At(0, 0, 0.64, 0.8));
                others.AddRange([At(0.65, 0, 0.35, 0.62), At(0.65, 0.63, 0.35, 0.37), At(0, 0.81, 0.64, 0.19)]);
                break;
            default:
                cores.Add(At(0.03, 0.03, 0.94, 0.94));
                break;
        }
        return (cores, others);
    }

    /// <summary>The dies, and on each a tile for every thread that runs there, the two of one core side by side.</summary>
    private void BuildTiles(int count)
    {
        var (places, dies) = _cpu.Dies(count);
        double edge = _cpu.Model.Lid == LidShape.Bare ? 0.9 : 0.8;
        var (cores, others) = LayDies(_cpu.Model.Silicon, dies, _pw * edge, _pd * edge);
        var silicon = new Draft();
        foreach (var die in cores) silicon.Box(Look.Bone, ChipX + die.Left, Floor, ChipZ + die.Top, ChipX + die.Right, TileFloor, ChipZ + die.Bottom, Ink.Dark, Draft.Fine);
        foreach (var die in others) silicon.Box(Look.Slate, ChipX + die.Left, Floor, ChipZ + die.Top, ChipX + die.Right, TileFloor, ChipZ + die.Bottom, Ink.Light, Draft.Fine);
        Add(silicon, _package, "cpu.total");

        var feet = new Rect[places.Count];
        for (int die = 0; die < cores.Count; die++)
            LayCores([.. places.Index().Where(p => p.Item.Group == die || dies == 1).GroupBy(p => p.Item.Core).Select(c => (c.First().Item.Class, c.Select(p => p.Index).ToArray()))], cores[die], feet);

        for (int i = 0; i < feet.Length; i++)
        {
            var foot = feet[i];
            foot.Offset(ChipX, ChipZ);
            // Drawn one unit tall and scaled from the chip up.
            var height = new ScaleTransform3D(new Vector3D(1, 0.01, 1), new Point3D(0, TileFloor, 0));
            var mesh = new Draft().Box(Look.Bone, foot.Left, TileFloor, foot.Top, foot.Right, TileFloor + 1, foot.Bottom, Ink.None).Solid!;
            _tiles.Add(new Tile { Foot = foot, Height = height, Model = Add(mesh, Look.HeatMaterial(0), _package, $"cpu.core.{i}", height) });
        }
    }

    /// <summary>Shares a die out among its cores: the most capable kind first, and a larger place for each of those.</summary>
    private static void LayCores(List<(int Class, int[] Threads)> cores, Rect die, Rect[] feet)
    {
        if (cores.Count == 0) return;
        var kinds = cores.GroupBy(c => c.Class).OrderByDescending(g => g.Key).Select(g => g.ToList()).ToList();
        double Weight(int kind) => kinds[kind].Count * (kind == 0 ? 1 : 0.42);
        double all = Enumerable.Range(0, kinds.Count).Sum(Weight), z = die.Top + 0.03, deep = die.Height - 0.06, wide = die.Width - 0.06;
        for (int kind = 0; kind < kinds.Count; kind++)
        {
            var here = kinds[kind];
            double share = deep * Weight(kind) / all;
            // The number of columns that leaves the fewest empty places, and of those the squarest ones.
            int columns = Enumerable.Range(1, here.Count).MinBy(c =>
            {
                int r = (here.Count + c - 1) / c;
                return Math.Abs(Math.Log(wide / c / (share / r))) + (r * c - here.Count) * 0.5;
            });
            int rows = (here.Count + columns - 1) / columns;
            double across = wide / columns, down = share / rows, gap = Math.Min(across, down) * 0.14;
            for (int i = 0; i < here.Count; i++)
            {
                double x = die.Left + 0.03 + i % columns * across + gap / 2, top = z + i / columns * down + gap / 2;
                int threads = here[i].Threads.Length;
                // Split the longer way of the core's place.
                bool sideways = across >= down;
                double part = ((sideways ? across : down) - gap) / threads, seam = threads > 1 ? part * 0.06 : 0;
                for (int t = 0; t < threads; t++)
                    feet[here[i].Threads[t]] = sideways ? new Rect(x + t * part + seam, top, part - seam * 2, down - gap) : new Rect(x, top + t * part + seam, across - gap, part - seam * 2);
            }
            z += share;
        }
    }

    /// <summary>Prints the processor's name on its lid, as the maker does.</summary>
    private void PrintProcessor(string name)
    {
        var (maker, model) = ProcessorCatalogue.Lettering(name);
        _cpuModel = model;
        if (_cpuPrint is not null) Show(_cpuPrint, false);
        double width = LidTop.Width * 1.7, depth = Math.Min(1.0, LidTop.Depth * 1.4);
        _cpuPrint = Add(Face(new(ChipX - width / 2, 0.524, ChipZ + depth / 2), new(width, 0, 0), new(0, 0, -depth)),
            Look.Print(maker.ToUpperInvariant(), model, Look.InkColor, width, depth), _lid, "cpu.total");
    }

    private static string Tidy(string name) => Regex.Replace(Regex.Replace(name, @"\((R|TM|C)\)", "", RegexOptions.IgnoreCase), @"\s+", " ").Trim();
}
