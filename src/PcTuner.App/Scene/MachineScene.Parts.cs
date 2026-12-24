using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The parts themselves, drafted where they belong when the machine is whole; each part's pull does the rest.
/// Every part is finished on all sides: the model is there to be turned round, so there is no back of the set.
/// One unit is about 3 cm on a real ATX board. The top of the board is y = 0, its back edge is at negative z.
/// </summary>
public sealed partial class MachineScene
{
    private const double BoardLeft = -5.2, BoardRight = 5.2, BoardBack = -4.4, BoardFront = 3.8;

    private void BuildBoard()
    {
        var board = new Draft();
        board.Slab(Look.Board, BoardLeft, BoardBack, BoardRight, BoardFront, -0.16, 0, 0.16, Look.On(Look.Board));
        foreach (var (x, z) in ((double, double)[])[(-4.9, -4.2), (0.35, -4.2), (4.9, -4.15), (-4.9, 3.5), (4.9, 3.5), (1.6, 3.5), (4.9, 0.9)])
        {
            board.Post(Look.Gold, x, z, 0.13, 0, 0.012, Ink.None, sides: 16);
            board.Post(Look.Coal, x, z, 0.07, 0.012, 0.02, Ink.None, sides: 12);
        }

        // Copper: the bundles that run from the processor to the memory, the slots and the chipset.
        for (int i = 0; i < 9; i++)
        {
            double z = -2.75 + i * 0.24;
            Track(board, new(ChipX + 1.3, z), new(0.35 - 0.03 * i, z), new(0.55 - 0.03 * i, z + 0.2), new(0.95, z + 0.2));
        }
        for (int i = 0; i < 7; i++)
        {
            double x = -2.5 + i * 0.2;
            Track(board, new(x, ChipZ + 1.3), new(x, 1.35), new(x - 0.25, 1.6), new(x - 0.25, 1.75));
        }
        for (int i = 0; i < 6; i++)
        {
            double z = 1.35 + i * 0.16;
            Track(board, new(1.35, 2.1 + i * 0.12), new(2.1, 2.1 + i * 0.12), new(2.3, 2.0 + i * 0.12), new(2.5, 2.0 + i * 0.12));
            Track(board, new(4.0, z), new(4.4, z), new(4.55, z + 0.15), new(4.75, z + 0.15));
        }

        DrawSocket(board);

        // Power: two ribbed heat sinks round the socket, and the chokes and capacitors that feed it.
        // With memory at both sides of the socket, the one at the side has no room.
        if (!_cpu.Model.BothSides) Ribs(board, -4.05, -3.35, -3.1, -0.1, 0.62, alongX: false);
        Ribs(board, -3.0, 0.0, -4.1, -3.45, 0.5, alongX: true);
        if (!_cpu.Model.BothSides)
            for (int i = 0; i < 6; i++) board.Block(Look.Slate, -3.12, 0, -2.85 + i * 0.46, 0.22, 0.16, 0.3, Ink.Light, Draft.Fine);
        for (int i = 0; i < 6; i++) board.Post(Look.Metal, -2.75 + i * 0.46, -3.12, 0.1, 0, 0.24, sides: 12);

        // Back panel: the metal block with the sockets the cables go into.
        board.Box(Look.Metal, BoardLeft - 0.04, 0, -4.0, -4.25, 0.95, 0.2);
        for (int i = 0; i < 4; i++) board.Box(Look.Coal, -5.0 + i * 0.17, 0.95, -3.7, -4.94 + i * 0.17, 0.955, -0.1, Ink.None);
        // The side that faces into the case: the sockets' shells, soldered down.
        foreach (double z in (double[])[-3.32, -2.55, -1.85, -1.0, -0.2])
        {
            board.Box(Look.Metal, -4.25, 0.06, z - 0.24, -4.2, 0.84, z + 0.24, Ink.Dark, Draft.Fine);
            for (int i = 0; i < 5; i++) board.Box(Look.Gold, -4.2, 0, z - 0.19 + i * 0.09, -4.12, 0.03, z - 0.15 + i * 0.09, Ink.None);
        }
        foreach (var (z, y, w, h) in ((double, double, double, double)[])[(-3.32, 0.28, 0.5, 0.48), (-2.55, 0.16, 0.42, 0.26), (-2.55, 0.54, 0.42, 0.26), (-1.85, 0.16, 0.42, 0.26), (-1.85, 0.54, 0.42, 0.26), (-1.0, 0.2, 0.7, 0.24), (-1.0, 0.56, 0.5, 0.2), (-0.2, 0.2, 0.22, 0.22), (-0.2, 0.56, 0.22, 0.22)])
            board.Box(Look.Coal, BoardLeft - 0.06, y, z - w / 2, BoardLeft - 0.03, y + h, z + w / 2, Ink.None);
        // What sits inside them: the tongues of the USB sockets, and the rings of the sound ones.
        foreach (double z in (double[])[-2.55, -1.85])
            foreach (double y in (double[])[0.27, 0.65]) board.Box(Look.Accent, BoardLeft - 0.08, y, z - 0.15, BoardLeft - 0.06, y + 0.05, z + 0.15, Ink.None);
        foreach (double y in (double[])[0.26, 0.62]) board.Box(Look.Gold, BoardLeft - 0.1, y, -0.25, BoardLeft - 0.06, y + 0.1, -0.15, Ink.Dark, Draft.Fine);

        // Expansion slots, the chipset, the main power connector, drive sockets, the battery, and small parts.
        foreach (var (z, right) in ((double, double)[])[(1.9, 1.15), (2.65, -2.1), (3.35, 1.15)])
        {
            board.Box(Look.Slate, -3.65, 0, z - 0.13, right, 0.26, z + 0.13, Ink.Light, Draft.Fine);
            board.Box(Look.Coal, -3.5, 0.26, z - 0.035, right - 0.15, 0.265, z + 0.035, Ink.None);
        }
        board.Slab(Look.Metal, 2.45, 1.45, 3.95, 2.95, 0, 0.2, 0.18);
        for (int i = 0; i < 5; i++) board.Line(new(2.75 + i * 0.22, 0.205, 1.75), new(2.75 + i * 0.22, 0.205, 2.65), Ink.Dark);
        board.Box(Look.Bone, 4.55, 0, -3.2, 5.0, 0.5, -1.1);
        for (int i = 0; i < 11; i++)
            foreach (double x in (double[])[4.67, 4.86])
                board.Block(Look.Coal, x, 0.5, -3.08 + i * 0.187, 0.1, 0.004, 0.1, Ink.None);
        for (int i = 0; i < 3; i++) board.Box(Look.Coal, 4.75, 0, 1.45 + i * 0.5, 5.2, 0.26, 1.83 + i * 0.5, Ink.Light, Draft.Fine);
        board.Post(Look.Metal, 1.9, 1.35, 0.3, 0, 0.1);
        foreach (var (x, z) in ((double, double)[])[(-4.6, 2.0), (-4.3, 2.0), (-4.6, 2.35), (3.0, 3.35), (3.35, 3.35), (4.1, 0.1), (4.1, -0.3)])
            board.Post(Look.Metal, x, z, 0.1, 0, 0.24, sides: 12);
        foreach (var (x, z) in ((double, double)[])[(-4.5, 2.9), (2.3, 3.35), (4.1, -0.95)])
            board.Block(Look.Coal, x, 0, z, 0.5, 0.07, 0.42, Ink.Light, Draft.Fine);
        Add(board, null);
        BuildUnderside();
    }

    /// <summary>The back of the board: solder under everything that is soldered, the plate that holds the cooler, and a name.</summary>
    private void BuildUnderside()
    {
        const double Y = -0.16;
        var under = new Draft();
        void Row(double x0, double z0, double x1, double z1, int count)
        {
            for (int i = 0; i < count; i++)
            {
                double t = count > 1 ? i / (double)(count - 1) : 0;
                under.Block(Look.Metal, x0 + (x1 - x0) * t, Y - 0.03, z0 + (z1 - z0) * t, 0.05, 0.03, 0.05, Ink.None);
            }
        }
        foreach (var (z, right) in ((double, double)[])[(1.9, 1.15), (2.65, -2.1), (3.35, 1.15)])
            foreach (double side in (double[])[-0.07, 0.07]) Row(-3.5, z + side, right - 0.15, z + side, (int)((right + 3.35) / 0.17));
        foreach (double x in (double[])[4.67, 4.86]) Row(x, -3.08, x, -1.2, 12);
        foreach (double z in (double[])[-3.32, -2.55, -1.85, -1.0, -0.2]) Row(-4.9, z - 0.18, -4.9, z + 0.18, 4);
        Row(-2.75, -3.12, -0.45, -3.12, 12);
        if (!_cpu.Model.BothSides) Row(-3.12, -2.85, -3.12, -0.5, 12);
        // The cooler is bolted through the board to a plate behind it.
        under.Slab(Look.Metal, ChipX - _postX - 0.23, ChipZ - _postZ - 0.23, ChipX + _postX + 0.23, ChipZ + _postZ + 0.23, Y - 0.08, Y, 0.3);
        under.Slab(Look.Coal, ChipX - 0.8, ChipZ - 0.8, ChipX + 0.8, ChipZ + 0.8, Y - 0.085, Y - 0.08, 0.12, Ink.None);
        foreach (var (dx, dz) in Posts)
            under.Post(Look.Gold, ChipX + dx, ChipZ + dz, 0.13, Y - 0.14, Y - 0.08, sides: 6);
        // Parts too low to need the front, and the copper between them.
        foreach (var (x, z, w, d) in ((double, double, double, double)[])[(3.2, 2.2, 0.9, 0.9), (4.3, 1.3, 0.5, 0.35), (-4.3, 2.4, 0.45, 0.6), (4.2, 0.2, 0.4, 0.5)])
            under.Block(Look.Coal, x, Y - 0.05, z, w, 0.05, d, Ink.Light, Draft.Fine);
        for (int i = 0; i < 8; i++)
        {
            double z = 0.75 + i * 0.1;
            under.Wire(Look.Lay, 0.03, new(-4.6, Y - 0.004, z), new(1.0 + i * 0.1, Y - 0.004, z), new(1.5 + i * 0.1, Y - 0.004, z + 0.5), new(2.7, Y - 0.004, z + 0.5));
        }
        Add(under, null);
        var ink = Look.On(Look.Board) == Ink.Light ? Look.PrintLight : Look.PrintDark;
        // Upright to someone looking up at it from the front.
        Add(Face(new(0.9, Y - 0.005, 2.8), new(3.0, 0, 0), new(0, 0, 0.75)), Look.Print("", "PCTUNER", ink, 3.0, 0.75), null);
    }

    /// <summary>A run of copper on the board, its corners given as x and z.</summary>
    private static void Track(Draft board, params Point[] path) =>
        board.Wire(Look.Lay, 0.034, [.. path.Select(p => new Point3D(p.X, 0.004, p.Y))]);

    private static void Ribs(Draft board, double x0, double x1, double z0, double z1, double height, bool alongX)
    {
        board.Box(Look.Metal, x0, 0, z0, x1, height * 0.45, z1, Ink.Dark, Draft.Fine);
        double from = alongX ? x0 : z0, length = (alongX ? x1 : z1) - from;
        int ribs = (int)(length / 0.22);
        for (int i = 0; i < ribs; i++)
        {
            double a = from + (i + 0.2) * length / ribs, b = a + 0.1;
            if (alongX) board.Box(Look.Metal, a, height * 0.45, z0, b, height, z1, Ink.Dark, Draft.Fine);
            else board.Box(Look.Metal, x0, height * 0.45, a, x1, height, b, Ink.Dark, Draft.Fine);
        }
    }

    /// <summary>A scale of small marks lying on something, lit as far as its value goes.</summary>
    private Cells Scale(Point3D from, Vector3D along, double length, int count, Color color, Part? on, string tag, double size = 0.16)
    {
        double step = length / count;
        return AddCells(count, color, on, tag, (draft, material, i) =>
        {
            var p = from + along * (step * (i + 0.5));
            // Every fifth mark is longer, as on a ruler.
            double across = i % 5 == 4 ? size * 1.5 : size, thin = step * 0.56;
            if (along.X != 0) draft.Box(material, p.X - thin / 2, p.Y, p.Z - across, p.X + thin / 2, p.Y + 0.03, p.Z, Ink.None);
            else draft.Box(material, p.X, p.Y, p.Z - thin / 2, p.X + across, p.Y + 0.03, p.Z + thin / 2, Ink.None);
        });
    }

    private Cells AddCells(int count, Color color, Part? on, string tag, Action<Draft, Material, int> draw)
    {
        var cells = new Cells { Draw = draw, Count = count, Lit = Add(Nothing, Look.Flat(color), on, tag), Unlit = Add(Nothing, Look.Empty, on, tag) };
        cells.Step(1, snap: true);
        return cells;
    }

    // --- processor coolers ---

    /// <summary>A stack of fins on four heat pipes, blown through from above.</summary>
    private void BuildAirCooler(string tag)
    {
        var cooler = new Draft();
        cooler.Block(Look.Copper, ChipX, 0.53, ChipZ, Math.Max(1.7, _pw * 1.8), 0.11, Math.Max(1.7, _pd * 1.7));
        foreach (var (dx, dz) in Posts)
        {
            cooler.Post(Look.Slate, ChipX + dx, ChipZ + dz, 0.09, 0.3, 0.8, Ink.Light, sides: 12);
            cooler.Post(Look.Metal, ChipX + dx, ChipZ + dz, 0.13, 0.5, 0.58, sides: 12);
            // Further out than the fins reach, they are held by arms.
            if (_postX + _postZ > 2.5) cooler.Wire(Look.Metal, 0.1, new(ChipX + dx * 0.6, 0.62, ChipZ + dz * 0.6), new(ChipX + dx, 0.62, ChipZ + dz));
        }
        const int Fins = 17;
        for (int i = 0; i < Fins; i++)
        {
            double x = ChipX - 1.3 + i * 2.6 / (Fins - 1);
            cooler.Box(Look.Metal, x - 0.035, 0.72, ChipZ - 1.3, x + 0.035, 1.55, ChipZ + 1.3, Ink.Dark, Draft.Fine);
        }
        // The pipes come out of the base on both sides, turn up and go back in through every fin.
        for (int i = 0; i < 4; i++)
        {
            double z = ChipZ - 0.6 + i * 0.4, reach = 1.3 + (i % 2 == 0 ? 0.16 : 0.24), up = i % 2 == 0 ? 1.1 : 1.32;
            foreach (int side in (int[])[-1, 1])
            {
                Point3D low = new(ChipX + side * 0.8, 0.6, z), high = new(ChipX + side * 1.28, up, z);
                cooler.Pipe(Look.Copper, 0.065, [new(ChipX + side * 0.6, 0.6, z), .. Draft.Bend(new(ChipX + side * 1.1, 0.6, z), new((reach - 1.0) * side * 1.5, 0, 0), high, new(-side * (reach - 1.0) * 1.5, 0, 0), 10)]);
            }
        }
        Add(cooler, _cooler, tag);

        var frame = new Draft();
        var ink = Look.On(Look.Cooler);
        frame.Ring(Look.Cooler, ChipX, ChipZ, 1.2, 1.34, square: true, 1.6, 2.0, ink);
        FanFrame(frame, ChipX, ChipZ, 1.34, 1.6, 2.0);
        frame.Arms(Look.Cooler, ChipX, ChipZ, 0.4, 1.24, 1.6, 1.66, ink);
        Add(frame, _coolerFan, tag);
        AddBlades(ChipX, 1.69, ChipZ, 1.14, 0.24, 9, _coolerTurn, _coolerFan, tag);
        AddRing(ChipX, ChipZ, 1.2, 2.0, _coolerFan, tag, null, _cpuRings);
    }

    /// <summary>The screws in a fan's corners, seen from both sides.</summary>
    private static void FanFrame(Draft draft, double x, double z, double half, double low, double high)
    {
        foreach (int dx in (int[])[-1, 1])
            foreach (int dz in (int[])[-1, 1])
                draft.Post(Look.Metal, x + dx * (half - 0.13), z + dz * (half - 0.13), 0.07, low - 0.02, high + 0.02, sides: 8);
    }

    // The more blades, the sooner one reaches the place of the next: a blower of 23 has to turn slower than a fan of 9.
    // At the fastest (880 degrees a second, 60 frames) this keeps a frame's step under half of the way between two.
    private double _cardPace = 1;
    private int _cardBlades = 9; // the most on any of the card's fans

    private void AddBlades(double x, double y, double z, double radius, double height, int count, AxisAngleRotation3D turn, Part part, string tag, Transform3D? tip = null)
    {
        if (turn != _coolerTurn) (_cardPace, _cardBlades) = (Math.Min(_cardPace, 10.3 / count), Math.Max(_cardBlades, count));
        Transform3D spin = new RotateTransform3D(turn, new Point3D(x, 0, z));
        if (tip is not null)
        {
            var both = new Transform3DGroup();
            both.Children.Add(spin);
            both.Children.Add(tip);
            spin = both;
        }
        var blades = new Draft().Blades(Look.Fan, Look.Fan, x, y, z, radius, height, count, Look.On(Look.Fan));
        // The cap on the hub has a mark, or a turning hub would look like a still one.
        blades.Post(Look.Accent, x, z, radius * 0.2, y + height * 1.15, y + height * 1.15 + 0.012, Ink.None, sides: 20);
        Add(blades, part, tag, spin);
    }

    /// <summary>The lit ring round a fan, when the user wants one: in the accent, or in the colour of the load behind the fan.</summary>
    private void AddRing(double x, double z, double radius, double y, Part part, string tag, Transform3D? tip, List<GeometryModel3D> byLoad)
    {
        if (Options.Rings == "off") return;
        var ring = Add(new Draft().Ring(Look.Accent, x, z, radius - 0.05, radius + 0.04, square: false, y - 0.02, y + 0.015, Ink.None).Solid!, Look.Accent, part, tag, tip);
        if (Options.Rings == "heat") byLoad.Add(ring);
    }

    // --- liquid cooling ---

    private const double RadiatorZ = -5.35;

    /// <summary>
    /// A pump on the processor, and a radiator with its fans standing behind the board, where a case has its
    /// roof. The fans turn with the processor's load, as the air cooler's does; what the pump and the liquid
    /// are doing is not something Windows gives, so the hoses show nothing.
    /// </summary>
    private void BuildLiquidCooler(string tag, int fans)
    {
        const double Fan = 1.06, End = 0.34, Foot = 0.3;
        var ink = Look.On(Look.Cooler);

        // The pump: cold plate, bracket, housing, and a face that shows the processor's load.
        var pump = new Draft();
        pump.Block(Look.Copper, ChipX, 0.53, ChipZ, Math.Max(1.6, _pw * 1.8), 0.1, Math.Max(1.6, _pd * 1.7));
        foreach (var (dx, dz) in Posts)
        {
            pump.Post(Look.Slate, ChipX + dx, ChipZ + dz, 0.09, 0.3, 0.82, Ink.Light, sides: 12);
            pump.Post(Look.Metal, ChipX + dx, ChipZ + dz, 0.16, 0.78, 0.86, sides: 12);
            pump.Wire(Look.Metal, 0.1, new(ChipX + dx * 0.5, 0.72, ChipZ + dz * 0.5), new(ChipX + dx, 0.72, ChipZ + dz));
        }
        pump.Post(Look.Cooler, ChipX, ChipZ, 1.0, 0.63, 1.3, ink, Draft.Outline, sides: 40);
        for (int i = 0; i < 20; i++)
        {
            double a = 2 * Math.PI * i / 20;
            pump.Line(new(ChipX + 1.0 * Math.Cos(a), 0.74, ChipZ + 1.0 * Math.Sin(a)), new(ChipX + 1.0 * Math.Cos(a), 1.14, ChipZ + 1.0 * Math.Sin(a)), ink);
        }
        pump.Post(Look.Coal, ChipX, ChipZ, 0.86, 1.3, 1.34, Ink.None, sides: 40);
        // The two swivels the hoses come from, on the side towards the radiator.
        foreach (double x in (double[])[-0.34, 0.34])
        {
            pump.Pipe(Look.Metal, 0.17, [new(ChipX + x, 1.0, ChipZ - 0.9), new(ChipX + x, 1.0, ChipZ - 1.18)], 12);
            pump.Pipe(Look.Accent, 0.175, [new(ChipX + x, 1.0, ChipZ - 1.1), new(ChipX + x, 1.0, ChipZ - 1.15)], 12);
        }
        Add(pump, _cooler, tag);
        var ring = Add(new Draft().Ring(Look.Accent, ChipX, ChipZ, 0.86, 0.94, square: false, 1.3, 1.35, Ink.None, sides: 40).Solid!, Look.Accent, _cooler, tag);
        if (Options.Rings == "heat") _cpuRings.Add(ring);
        _pumpFace = Add(Face(new(ChipX - 0.7, 1.345, ChipZ + 0.42), new(1.4, 0, 0), new(0, 0, -0.84)), Look.Empty, _cooler, tag);
        Show(_pumpFace, false);

        // The radiator and its fans are drafted lying down, as the graphics card's shroud is, and stood up.
        var tip = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0, 0), 90));
        double length = fans * Fan * 2 + End * 2, left = fans == 3 ? -2.9 : -2.2, right = left + length, up = -(Foot + Fan);
        var frames = new Draft();
        for (int i = 0; i < fans; i++)
        {
            double at = left + End + Fan * (2 * i + 1);
            frames.Ring(Look.Cooler, at, up, 0.96, Fan - 0.015, square: true, RadiatorZ, RadiatorZ + 0.4, ink);
            FanFrame(frames, at, up, Fan, RadiatorZ, RadiatorZ + 0.4);
            frames.Arms(Look.Cooler, at, up, 0.32, 0.98, RadiatorZ, RadiatorZ + 0.06, ink);
            AddBlades(at, RadiatorZ + 0.09, up, 0.91, 0.22, 9, _coolerTurn, _coolerFan, tag, tip);
            AddRing(at, up, 0.96, RadiatorZ + 0.4, _coolerFan, tag, tip, _cpuRings);
        }
        Add(frames, _coolerFan, tag, tip);

        const double Back = RadiatorZ - 0.62, Front = RadiatorZ - 0.06, Top = Foot + Fan * 2;
        var core = new Draft();
        core.Box(Look.Cooler, left, Foot, Back, left + End, Top, Front, ink);
        core.Box(Look.Cooler, right - End, Foot, Back, right, Top, Front, ink);
        core.Box(Look.Cooler, left + End, Foot, Back, right - End, Foot + 0.1, Front, ink, Draft.Fine);
        core.Box(Look.Cooler, left + End, Top - 0.1, Back, right - End, Top, Front, ink, Draft.Fine);
        // Flat tubes with folded fins between them, the same from both sides.
        core.Box(Look.Coal, left + End, Foot + 0.1, Back + 0.08, right - End, Top - 0.1, Front - 0.08, Ink.None);
        const int Tubes = 9;
        for (int i = 0; i < Tubes; i++)
        {
            double y = Foot + 0.16 + i * (Top - Foot - 0.36) / (Tubes - 1);
            core.Box(Look.Metal, left + End, y, Back + 0.04, right - End, y + 0.05, Front - 0.04, Ink.None);
            if (i == Tubes - 1) break;
            double next = y + (Top - Foot - 0.36) / (Tubes - 1);
            int folds = (int)((right - left - End * 2) / 0.17);
            for (int n = 0; n < folds; n++)
            {
                double x = left + End + (n + 0.5) * (right - left - End * 2) / folds, lean = n % 2 == 0 ? 0.05 : -0.05;
                foreach (double z in (double[])[Back + 0.07, Front - 0.07]) core.Wire(Look.Empty, 0.022, new(x - lean, y + 0.05, z), new(x + lean, next, z));
            }
        }
        // Where the hoses go in, and the plug it was filled through.
        foreach (double x in (double[])[0.1, 0.3]) core.Post(Look.Metal, left + End * (x < 0.2 ? 0.28 : 0.78), (Back + Front) / 2 + (x < 0.2 ? -0.1 : 0.1), 0.11, Foot - 0.14, Foot, sides: 12);
        core.Post(Look.Accent, right - End / 2, (Back + Front) / 2, 0.08, Top, Top + 0.03, Ink.Dark, sides: 6);
        Add(core, _radiator!, tag);

        double middle = (Back + Front) / 2;
        _hoseEnds =
        [
            (new Point3D(ChipX - 0.34, 1.0, ChipZ - 1.16), new Point3D(left + End * 0.28, Foot - 0.12, middle - 0.1)),
            (new Point3D(ChipX + 0.34, 1.0, ChipZ - 1.16), new Point3D(left + End * 0.78, Foot - 0.12, middle + 0.1)),
        ];
        _hoses = Add(Nothing, Look.Hose, null, tag);
        foreach (var (x, y) in ((double, double)[])[(left + End + 0.13, Foot + 0.13), (right - End - 0.13, Top - 0.13)])
            AddCentreLine(_radiator!, new Point3D(x, y, RadiatorZ - 0.06), _coolerFan);
    }

    /// <summary>Draws the hoses between the pump and the radiator, wherever the two are now.</summary>
    private void DrawHoses()
    {
        if (_hoses is null || _radiator is null) return;
        double at = _cooler.Out * 1000 + _radiator.Out;
        if (at == _hosesAt) return;
        _hosesAt = at;
        var draft = new Draft();
        foreach (var (pump, radiator) in _hoseEnds)
        {
            Point3D from = pump + _cooler.Pull * _cooler.Out, to = radiator + _radiator.Pull * _radiator.Out;
            double slack = 0.8 + (to - from).Length * 0.3;
            draft.Pipe(Look.Hose, 0.12, Draft.Bend(from, new Vector3D(0, 0.15, -slack), to, new Vector3D(-0.1, slack * 0.9, 0.2)), 10);
        }
        _hoses.Geometry = draft.Solid;
    }

    /// <summary>Writes the processor's load on the pump's face.</summary>
    private void ShowOnPump(double percent)
    {
        string text = $"{percent:0}%";
        if (_pumpFace is null || text == _pumpText) return;
        _pumpText = text;
        _pumpFace.Material = Look.Print("CPU", text, Look.PrintLight, 1.4, 0.84);
        Show(_pumpFace, true);
    }

    /// <summary>A flat face with its picture upright: from its lower left corner, along its width and up its height.</summary>
    private static MeshGeometry3D Face(Point3D corner, Vector3D width, Vector3D height)
    {
        var normal = Vector3D.CrossProduct(width, height);
        normal.Normalize();
        var mesh = new MeshGeometry3D
        {
            Positions = [corner, corner + width, corner + width + height, corner + height],
            Normals = [normal, normal, normal, normal],
            TextureCoordinates = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)],
            TriangleIndices = [0, 1, 2, 0, 2, 3],
        };
        mesh.Freeze();
        return mesh;
    }

    // --- drives ---

    private Disk AddDisk(int index, int count, string kind, string tag)
    {
        double pitch = count <= 4 ? 1.95 : 7.8 / count, scale = pitch / 1.95;
        double z0 = -4.5 + index * pitch, depth = 1.55 * scale, z1 = z0 + depth, middle = z0 + depth / 2;
        const double Left = 5.5, Right = 7.5;
        var body = Pull(2.2, 0, 0, 1 + index % 3);
        AddCentreLine(body, new Point3D(BoardRight, 0.1, middle));

        var platter = new AxisAngleRotation3D(new Vector3D(0, 1, 0), 0);
        var draft = new Draft();
        double top;
        switch (kind)
        {
            case "m2":
                // A bare stick: controller, then the flash.
                top = 0.1;
                draft.Box(Look.Card, Left, 0.02, z0 + depth * 0.28, Right, top, z1 - depth * 0.16, Ink.Light);
                draft.Box(Look.Gold, Left - 0.08, 0.03, z0 + depth * 0.34, Left, 0.09, z1 - depth * 0.22, Ink.None);
                draft.Box(Look.Metal, Left + 0.2, top, z0 + depth * 0.38, Left + 0.55, 0.17, z1 - depth * 0.28, Ink.Dark, Draft.Fine);
                foreach (double x in (double[])[0.72, 1.28]) draft.Box(Look.Coal, Left + x, top, z0 + depth * 0.35, Left + x + 0.48, 0.18, z1 - depth * 0.24, Ink.Light, Draft.Fine);
                break;
            case "disk":
                // A hard disk with its lid off: platter, arm and the magnet it swings in.
                top = 0.3;
                draft.Slab(Look.Metal, Left, z0, Right, z1, 0, top, 0.08);
                draft.Slab(Look.Coal, Left + 0.1, z0 + 0.08, Right - 0.1, z1 - 0.08, top, top + 0.004, 0.08, Ink.None);
                double reach = depth * 0.43, hub = Left + 0.82;
                var disc = new Draft();
                disc.Post(Look.Bone, hub, middle, reach, top + 0.03, top + 0.07, sides: 36);
                disc.Post(Look.Metal, hub, middle, reach * 0.3, top + 0.07, top + 0.12, sides: 18);
                // A mark from the hub out, or a turning platter would look like a still one.
                foreach (double side in (double[])[-1, 1])
                    disc.Line(new(hub + side * reach * 0.34, top + 0.075, middle), new(hub + side * reach * 0.94, top + 0.075, middle), Ink.Dark, 0.03);
                Add(disc, body, tag, new RotateTransform3D(platter, new Point3D(hub, 0, middle)));
                draft.Post(Look.Metal, Right - 0.36, z1 - depth * 0.26, 0.15 * scale, top, top + 0.16, sides: 16);
                draft.Line(new(Right - 0.36, top + 0.13, z1 - depth * 0.26), new(hub + 0.2, top + 0.13, middle + depth * 0.14), Ink.Dark, 0.07);
                break;
            case "ssd":
                // A 2.5 inch drive with its lid off: controller and flash on a small board.
                top = 0.2;
                draft.Slab(Look.Slate, Left, z0, Right, z1, 0, top, 0.06, Ink.Light);
                draft.Box(Look.Card, Left + 0.12, top, z0 + 0.1, Right - 0.12, top + 0.03, z1 - 0.1, Ink.Light, Draft.Fine);
                draft.Box(Look.Metal, Left + 0.28, top + 0.03, middle - 0.2 * scale, Left + 0.68, top + 0.1, middle + 0.2 * scale, Ink.Dark, Draft.Fine);
                foreach (double x in (double[])[0.86, 1.36])
                    foreach (double dz in (double[])[-0.31, 0.31])
                        draft.Box(Look.Coal, Left + x, top + 0.03, middle + (dz - 0.24) * scale, Left + x + 0.4, top + 0.1, middle + (dz + 0.24) * scale, Ink.Light, Draft.Fine);
                break;
            default:
                // Not known what it is, so it stays a closed box.
                top = 0.26;
                draft.Slab(Look.Slate, Left, z0, Right, z1, 0, top, 0.08, Ink.Light);
                draft.Box(Look.Bone, Left + 0.4, top, z0 + depth * 0.25, Right - 0.4, top + 0.006, z1 - depth * 0.3, Ink.None);
                break;
        }
        if (kind != "m2")
        {
            // Underneath: a board with its chips, the screws, and at the end towards the machine the two plugs.
            draft.Box(Look.Card, Left + 0.15, -0.03, z0 + depth * 0.12, Left + 1.1, 0, z1 - depth * 0.12, Ink.Light, Draft.Fine);
            draft.Box(Look.Coal, Left + 0.35, -0.07, middle - 0.18 * scale, Left + 0.7, -0.03, middle + 0.18 * scale, Ink.Light, Draft.Fine);
            draft.Box(Look.Coal, Left + 0.8, -0.06, middle - 0.35 * scale, Left + 0.98, -0.03, middle - 0.1 * scale, Ink.Light, Draft.Fine);
            foreach (double x in (double[])[Left + 0.12, Right - 0.14])
                foreach (double z in (double[])[z0 + 0.12, z1 - 0.12]) draft.Post(Look.Coal, x, z, 0.05, -0.012, 0, Ink.None, sides: 10);
            draft.Post(Look.Metal, Right - 0.6, middle, 0.22 * scale, -0.02, 0, sides: 20);
            foreach (var (from, to) in ((double, double)[])[(0.18, 0.42), (0.48, 0.84)])
            {
                draft.Box(Look.Coal, Left - 0.05, 0.03, z0 + depth * from, Left, 0.15, z0 + depth * to, Ink.Light, Draft.Fine);
                draft.Box(Look.Gold, Left - 0.055, 0.08, z0 + depth * (from + 0.03), Left - 0.05, 0.1, z0 + depth * (to - 0.03), Ink.None);
            }
        }
        else foreach (double x in (double[])[0.5, 1.1]) draft.Box(Look.Coal, Left + x, -0.04, z0 + depth * 0.38, Left + x + 0.4, 0.02, z1 - depth * 0.28, Ink.Light, Draft.Fine);
        Add(draft, body, tag);

        var text = new TextBlock { FontFamily = Look.Lettering, FontSize = 13, Foreground = Look.Solid(Look.Word(Look.Disk)), Background = Look.Solid(Color.FromArgb(0xB0, Look.SheetColor.R, Look.SheetColor.G, Look.SheetColor.B)) };
        var disk = new Disk
        {
            Platter = platter, Text = text,
            // Along the side towards the board: the next drive stands in front of every other side.
            Busy = Scale(new Point3D(Left - 0.34, 0.0, z0), new Vector3D(0, 0, 1), depth, 15, Look.Disk, body, tag, size: 0.16),
            Label = AddCallout(new Callout { Text = text, On = body, At = new Point3D(Left - 0.34, 0.05, z0), Away = new Vector(-0.22, -0.12), Turned = new Point3D(Right, 0.1, middle), Half = depth / 2, Home = (new Point3D(Right, 0.1, z1), new Vector(0.3, 0.5)), Outward = new Vector3D(1, 0, 0), Weight = 50 }),
        };
        disk.Parts.Add(body);

        if (kind is "disk" or "ssd")
        {
            var lid = Pull(2.2, 0.95 * scale + 0.1, 0, 4 + index % 3);
            foreach (var (x, z) in ((double, double)[])[(Left + 0.14, z0 + 0.14), (Right - 0.14, z1 - 0.14)])
                AddCentreLine(lid, new Point3D(x, top, z), body);
            bool hard = kind == "disk";
            double bottom = hard ? top + 0.18 : top + 0.11;
            var cover = new Draft().Slab(hard ? Look.Metal : Look.Slate, Left, z0, Right, z1, bottom, bottom + 0.06, 0.08, hard ? Ink.Dark : Ink.Light);
            cover.Box(Look.Bone, Left + 0.45, bottom + 0.06, z0 + depth * 0.22, Right - 0.45, bottom + 0.064, z1 - depth * 0.28, Ink.Dark, Draft.Fine);
            for (int i = 0; i < 3; i++)
            {
                double z = z0 + depth * (0.32 + 0.12 * i);
                cover.Line(new(Left + 0.58, bottom + 0.068, z), new(Left + 0.95 + 0.25 * (2 - i), bottom + 0.068, z), Ink.Dark, 0.03);
            }
            Add(cover, lid, tag);
            disk.Parts.Add(lid);
        }
        return disk;
    }

    // --- network ---

    private void BuildNetwork()
    {
        const double Z = -3.32, Y = 0.5;
        var plug = new Draft();
        plug.Box(Look.Bone, -5.75, 0.3, Z - 0.22, -5.25, 0.72, Z + 0.22);
        plug.Box(Look.Bone, -5.7, 0.72, Z - 0.07, -5.38, 0.8, Z + 0.07, Ink.Dark, Draft.Fine);
        for (int i = 0; i < 6; i++) plug.Box(Look.Gold, -5.36, 0.715, Z - 0.17 + i * 0.062, -5.25, 0.725, Z - 0.135 + i * 0.062, Ink.None);
        plug.Box(Look.Slate, -6.1, 0.36, Z - 0.16, -5.75, 0.66, Z + 0.16, Ink.Light, Draft.Fine);
        Add(plug, _plug, "net.recv");

        foreach (var (z, color, slide, inward, tag) in ((double, Color, TranslateTransform3D, bool, string)[])[(Z - 0.1, Look.NetDown, _in, true, "net.recv"), (Z + 0.1, Look.NetUp, _out, false, "net.send")])
        {
            Add(new Draft().Wire(Look.Slate, 0.1, new Point3D(CableEnd, Y, z), new Point3D(CableFrom, Y, z)), _plug, tag);
            // The marks are one model. Each stands one gap short of the last place it reaches.
            var marks = new Draft();
            int count = (int)((CableFrom - CableEnd) / PacketGap);
            for (int i = 0; i < count; i++)
            {
                double x = CableEnd + 0.1 + (i + (inward ? 0 : 1)) * PacketGap;
                marks.Box(Look.Bone, x - 0.1, Y - 0.068, z - 0.068, x + 0.1, Y + 0.068, z + 0.068, Ink.None);
            }
            Add(marks.Solid!, Look.Flat(color), _plug, tag, slide);
        }
        // Where the drawing stops but the cable does not: a break line.
        Add(new Draft().Path(Ink.Light, Draft.Fine * 1.4, new(CableEnd, Y - 0.1, Z + 0.5), new(CableEnd, Y, Z + 0.12), new(CableEnd - 0.14, Y + 0.12, Z + 0.04), new(CableEnd + 0.14, Y - 0.12, Z - 0.04), new(CableEnd, Y, Z - 0.12), new(CableEnd, Y + 0.1, Z - 0.5)), _plug);
    }

    // --- programs ---

    private Program AddProgram(int slot)
    {
        var lift = new TranslateTransform3D();
        var text = new TextBlock { FontFamily = Look.Lettering, FontSize = 12.5 };
        return new Program
        {
            Slot = slot, Lift = lift, Text = text,
            Wire = Add(Nothing, Look.Empty, null),
            Block = Add(Nothing, Look.Bone, null, null, lift),
            Edges = AddInk(Nothing, Ink.Dark, null, null, lift),
            Label = AddCallout(new Callout { Text = text, At = new Point3D(RailX - 0.34, -0.1, RailZ + slot * RailPitch - 0.27), Away = new Vector(-0.05, -0.07), Outward = new Vector3D(-1, 0, 0), Shown = false }),
        };
    }

    /// <summary>The sockets of the rail: one under each program on it.</summary>
    private void DrawSockets()
    {
        var draft = new Draft();
        foreach (var program in _programs)
        {
            if (program.Name.Length == 0) continue;
            double z = RailZ + program.Slot * RailPitch;
            draft.Block(Look.Slate, RailX, -0.1, z, 0.68, 0.1, 0.54, Ink.Light, Draft.Fine);
            draft.Block(Look.Slate, RailX + 0.39, -0.06, z, 0.1, 0.12, 0.24, Ink.Light, Draft.Fine);
        }
        if (_programs.LastOrDefault(p => p.Name.Length > 0) is { } last) _programsCallout.At = new Point3D(RailX - 0.2, -0.1, RailZ + last.Slot * RailPitch + 0.27);
        _sockets.Geometry = draft.Solid;
        _socketEdges.Geometry = draft.LightLines;
    }

    private static void DrawBlock(Program program)
    {
        if (program.Height.Now < 0.02)
        {
            program.Block.Geometry = program.Edges.Geometry = null;
            return;
        }
        var draft = new Draft().Block(Look.Bone, RailX, 0, RailZ + program.Slot * RailPitch, 0.5, program.Height.Now, 0.4);
        program.Block.Geometry = draft.Solid;
        program.Edges.Geometry = draft.DarkLines;
    }

    /// <summary>
    /// Runs a program's wire to a part, the way a loom is laid: out from the rail to a lane of its own, along
    /// it to the board's edge, across in step with the others, and off to the part. Lanes are ordered so that
    /// wires leaving the rail never cross.
    /// </summary>
    private static void Rewire(Program program, Leans on)
    {
        program.On = on;
        program.MaybeFor = 0;
        int i = program.Slot;
        double z = RailZ + i * RailPitch, across = 0.66 + 0.095 * i;
        double lane = -5.75 - 0.13 * (z < across ? i : MaxPrograms - 1 - i);
        var (x, end) = on switch
        {
            Leans.Processor => (ChipX - 0.95 + 0.17 * i, ChipZ + 1.58),
            Leans.Graphics => (-3.35 + 0.17 * i, 1.74),
            _ => (1.1 + 0.15 * i, 0.64),
        };
        program.Route = [new(RailX + 0.44, 0.02, z), new(lane, 0.02, z), new(lane, 0.02, across), new(x, 0.02, across), new(x, 0.02, end)];
        program.Length = 0;
        for (int n = 1; n < program.Route.Length; n++) program.Length += (program.Route[n] - program.Route[n - 1]).Length;
        (program.Drawn.Now, program.Drawn.Want) = (0, 1);
        program.Travel = 0;
    }

    private static void DrawWire(Program program)
    {
        double left = program.Length * program.Drawn.Now;
        var draft = new Draft();
        for (int n = 1; n < program.Route.Length && left > 0.001; n++)
        {
            Point3D a = program.Route[n - 1], b = program.Route[n];
            double length = (b - a).Length;
            if (length < 1e-6) continue;
            draft.Wire(Look.Bone, 0.05, a, a + (b - a) * Math.Min(1, left / length));
            left -= length;
        }
        program.Wire.Geometry = draft.Solid;
    }

    private static Point3D Along(Point3D[] route, double distance)
    {
        for (int n = 1; n < route.Length; n++)
        {
            double length = (route[n] - route[n - 1]).Length;
            if (distance <= length && length > 0) return route[n - 1] + (route[n] - route[n - 1]) * (distance / length);
            distance -= length;
        }
        return route[^1];
    }

    // --- callouts ---

    private (TextBlock Value, Callout Callout) Describe(string title, Color color, Part? on, Point3D at, Vector away, Vector? home = null)
    {
        var name = new TextBlock { Text = title, FontFamily = Look.Lettering, FontSize = 11, Foreground = Look.Solid(color) };
        var value = new TextBlock { FontFamily = Look.Lettering, FontSize = 15, Foreground = Look.Solid(Look.Strong), Margin = new Thickness(0, 0, 0, 3) };
        var text = new StackPanel { Margin = new Thickness(2, 0, 2, 0) };
        text.Children.Add(name);
        text.Children.Add(value);
        var pen = new Pen(Look.Solid(Look.Mix(color, Look.SheetColor, 0.25)), 1);
        pen.Freeze();
        return (value, AddCallout(new Callout { Text = text, On = on, At = at, Away = away, Home = home is { } h ? (at, h) : null, Leader = pen, Dot = Look.Solid(color) }));
    }
}
