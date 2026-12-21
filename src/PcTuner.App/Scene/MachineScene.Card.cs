using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PcTuner.Core.Machine;

namespace PcTuner.App.Scene;

// The graphics card: its board, the plate behind and how it comes apart. Every model has measures of its own, out of
// CardCatalogue; the coolers are in MachineScene.Coolers.cs. Everything is drawn from those few figures, so a card
// costs the program a line of them and no model file.
public sealed partial class MachineScene
{
    private const double CardBack = 1.86, CardFront = 1.95, CardLeft = -3.9;

    /// <summary>The measures a card is drawn by, along it from its bracket.</summary>
    private sealed record CardPlan
    {
        /// <summary>Where the board starts and ends.</summary>
        public double Start { get; init; } = CardLeft;
        public double Board { get; init; }
        /// <summary>Where the cooler ends, half its height, and how far it stands out.</summary>
        public double End { get; init; }
        public double Half { get; init; } = 1.08;
        public double High { get; init; } = 2.8;
        /// <summary>Where the row of power stages stands and how many there are.</summary>
        public double Stages { get; init; } = 1.62;
        public int StageCount { get; init; } = 7;
        /// <summary>The power sockets on the top edge: where each starts, and how many pins wide.</summary>
        public (double At, int Wide)[] Sockets { get; init; } = [];
        public bool Bracket { get; init; } = true;
        public bool Plate { get; init; } = true;
    }

    /// <summary>
    /// The measures of a model. Lengths are drawn in order and in proportion to one another, though a short card
    /// is drawn a little long: the chip, its memory and the contacts have to stay large enough to read.
    /// </summary>
    private static CardPlan PlanOf(CardModel model)
    {
        if (model.Design == CardDesign.Laptop) return new() { Start = -1.95, Board = 2.0, End = 4.2, High = 2.45, Stages = 1.3, StageCount = 6, Bracket = false, Plate = false };
        if (model.Design == CardDesign.Integrated) return new() { End = 3.3 };
        static double At(double length) => Math.Clamp(3.3 + (length - 267) * 0.0165, 1.3, 4.7);
        double end = At(model.Length), board = model.Design == CardDesign.Through && model.Board == 0 ? 1.15 : model.Board > 0 ? Math.Min(end, At(model.Board)) : end;
        var sockets = new List<(double, int)>();
        double at = board - 0.2;
        foreach (int pins in model.PowerAtEnd ? [] : model.Power.Reverse())
        {
            int wide = pins > 8 ? 6 : pins / 2;
            at -= wide * 0.12 + 0.08;
            sockets.Add((at, wide));
            at -= 0.1;
        }
        return new()
        {
            Start = model.Design == CardDesign.Through && model.Board == 0 ? -1.95 : CardLeft, Board = board, End = end,
            Half = model.Height > 125 ? 1.24 : model.Height < 80 ? 0.9 : 1.08,
            High = Math.Max(2.56, 2.8 + (model.Slots - 2) * 0.36),
            Stages = board >= 1.85 ? Math.Min(1.62, board - 0.68) : -2.85,
            StageCount = model.Design is CardDesign.Through or CardDesign.Centre ? 0 : model.Length < 200 ? 4 : board < 3 ? 6 : 7,
            Sockets = [.. sockets], Plate = model.Plate,
        };
    }

    private CardModel _model = CardCatalogue.Unknown;
    private CardPlan _plan = new();
    private double FanRadius => _model.Fan / 102.8;

    private (Cells Load, Cells Vram, GeometryModel3D Chip, GeometryModel3D Fins) BuildCard()
    {
        _model = _cardMade.Model;
        _plan = PlanOf(_model);
        if (_model.Design == CardDesign.Integrated) return BuildInProcessor();

        var chip = BuildCardBoard();
        if (_plan.Plate) BuildCardPlate();
        else _cardGlow = null;
        var vram = BuildCardMemory();
        bool laptop = _model.Design == CardDesign.Laptop;
        var fins = laptop ? BuildLaptopCooler() : BuildCooler();
        // The load runs along the top edge of the cooler, or of the plate on the chip where the cooler has none.
        var (from, to, top, front) = laptop ? (-1.85, 1.1, 2.3, 2.14)
            : (CardLeft, _plan.End, _plan.Half + 1.35 + (_model.Design is CardDesign.Crossed or CardDesign.Waisted or CardDesign.Banded ? 0.06 : _model.Design == CardDesign.Through ? 0.05 : 0), _model.Design == CardDesign.Through ? FinsFront + 0.08 : _plan.High);
        var load = Scale(new Point3D(from + 0.1, top, front - 0.06), new Vector3D(1, 0, 0), to - from - 0.2, 40, Look.Gpu, _shroud, "gpu.0.util", size: 0.15);
        return (load, vram, chip, fins);
    }

    // --- the board ---

    private GeometryModel3D BuildCardBoard()
    {
        const string Util = "gpu.0.util";
        const double Back = CardBack, Front = CardFront, Left = CardLeft;
        var (start, end) = (_plan.Start, _plan.Board);
        var board = new Draft();

        // The back of the board: the spring that holds the chip, the undersides of everything, and its own small parts.
        foreach (var (a, b) in ((Point, Point)[])[(new(-1.15, 0.62), new(0.35, 2.12)), (new(-1.15, 2.12), new(0.35, 0.62))])
            board.Wire(Look.Metal, 0.09, new(a.X, a.Y, Back - 0.05), new(b.X, b.Y, Back - 0.05));
        foreach (var (x, y) in ((double, double)[])[(-1.15, 0.62), (0.35, 2.12), (-1.15, 2.12), (0.35, 0.62)]) board.Box(Look.Gold, x - 0.08, y - 0.08, Back - 0.12, x + 0.08, y + 0.08, Back, Ink.Dark, Draft.Fine);
        for (int i = 0; i < 5; i++)
            for (int j = 0; j < 5; j++) board.Box(Look.Gold, -0.66 + i * 0.12, 1.12 + j * 0.12, Back - 0.03, -0.6 + i * 0.12, 1.18 + j * 0.12, Back, Ink.None);
        for (int i = 0; i < 9; i++)
        {
            double at = _plan.Stages - 0.12 + i % 3 * 0.24;
            if (_plan.StageCount > 0) board.Box(Look.Metal, at, 0.55 + i / 3 * 0.45, Back - 0.07, at + 0.14, 0.8 + i / 3 * 0.45, Back, Ink.Dark, Draft.Fine);
            if (start <= Left) board.Box(Look.Coal, -3.5 + i % 3 * 0.4, 0.6 + i / 3 * 0.5, Back - 0.05, -3.25 + i % 3 * 0.4, 0.85 + i / 3 * 0.5, Back, Ink.Light, Draft.Fine);
        }
        if (end > 3)
            for (int i = 0; i < 6; i++) board.Wire(Look.Lay, 0.025, new(0.5, 0.5 + i * 0.07, Back - 0.004), new(1.3, 0.5 + i * 0.07, Back - 0.004), new(2.2, 1.4 + i * 0.07, Back - 0.004), new(3.1, 1.4 + i * 0.07, Back - 0.004));
        board.Box(Look.Card, start, 0.3, Back, end, 2.4, Front, Ink.Light);

        // The contacts. A small board in the middle of the card reaches the slot by a strip of its own; a laptop's module has its own row.
        double edge = _plan.Bracket ? -3.3 : -1.7, last = _plan.Bracket ? 0.9 : 1.6;
        if (start > Left && _plan.Bracket) board.Box(Look.Card, -3.45, 0.3, Back, start, 0.62, Front, Ink.Light, Draft.Fine);
        board.Box(Look.Gold, edge, 0.08, Back + 0.02, last, 0.3, Front - 0.02, Ink.None);
        foreach (double z in (double[])[Front - 0.012, Back + 0.012])
            for (double x = edge + 0.1; x < last - 0.05; x += 0.21) board.Line(new(x, 0.09, z), new(x, 0.29, z), Ink.Dark, 0.03);

        if (_plan.Bracket)
        {
            board.Box(Look.Metal, Left - 0.07, 0.02, 1.55, Left, 2.55, 2.5);
            // The sockets behind the bracket, the tab it is screwed down by, and the vents above them.
            foreach (double y in (double[])[0.5, 1.0, 1.5])
            {
                board.Box(Look.Coal, Left - 0.08, y, 1.75, Left - 0.065, y + 0.3, 2.25, Ink.None);
                board.Box(Look.Metal, Left, y - 0.04, Front, Left + 0.55, y + 0.34, 2.3, Ink.Dark, Draft.Fine);
                board.Box(Look.Gold, Left - 0.085, y + 0.12, 1.85, Left - 0.08, y + 0.17, 2.15, Ink.None);
            }
            // The sockets need a board to stand on when the card's own does not reach them.
            if (start > Left) board.Box(Look.Card, Left, 0.4, Back, Left + 0.6, 1.95, Front, Ink.Light, Draft.Fine);
            for (int i = 0; i < 4; i++) board.Box(Look.Coal, Left - 0.08, 2.0 + i * 0.1, 1.75, Left - 0.065, 2.05 + i * 0.1, 2.3, Ink.None);
            board.Box(Look.Metal, Left - 0.4, 2.5, 1.55, Left, 2.55, 2.5, Ink.Dark, Draft.Fine);
            board.Post(Look.Coal, Left - 0.22, 2.2, 0.08, 2.55, 2.555, Ink.None, sides: 12);
        }

        // The chip's frame; the chip itself is a model of its own, for its colour.
        board.Box(Look.Slate, -1.05, 0.72, Front, 0.25, 2.02, Front + 0.05, Ink.Light, Draft.Fine);
        bool twin = _model.Design == CardDesign.Centre;
        if (twin) board.Box(Look.Slate, 1.15, 0.82, Front, 2.25, 1.92, Front + 0.05, Ink.Light, Draft.Fine);
        // Power stages and the sockets they are fed from.
        for (int i = 0; i < _plan.StageCount; i++)
        {
            board.Box(Look.Slate, _plan.Stages, 0.5 + i * 0.25, Front, _plan.Stages + 0.28, 0.68 + i * 0.25, Front + 0.13, Ink.Light, Draft.Fine);
            board.Box(Look.Metal, _plan.Stages + 0.4, 0.52 + i * 0.25, Front, _plan.Stages + 0.54, 0.66 + i * 0.25, Front + 0.1, Ink.None);
        }
        foreach (var (at, wide) in _plan.Sockets)
        {
            board.Box(Look.Coal, at, 2.1, Front, at + wide * 0.12 + 0.08, 2.5, Front + 0.28, Ink.Light, Draft.Fine);
            for (int i = 0; i < wide * 2; i++) board.Box(Look.Metal, at + 0.07 + i % wide * 0.12, 2.16 + i / wide * 0.12, Back - 0.03, at + 0.13 + i % wide * 0.12, 2.22 + i / wide * 0.12, Back, Ink.None);
        }
        if (end > 3 && !twin)
            for (int i = 0; i < 3; i++) board.Box(Look.Metal, 2.5 + i * 0.22, 0.55, Front, 2.64 + i * 0.22, 1.7, Front + 0.07, Ink.None);
        if (start <= Left)
            for (int i = 0; i < 5; i++) board.Box(Look.Slate, -3.55 + i * 0.34, 0.55, Front, -3.35 + i * 0.34, 0.7, Front + 0.05, Ink.None);
        Add(board, _cardBoard, Util);

        // Two of the cards have two chips. The figures are one's; both are drawn in its colour.
        var dies = new Draft().Box(Look.Bone, -0.85, 0.92, Front + 0.05, 0.05, 1.82, Front + 0.12, Ink.None);
        if (twin) dies.Box(Look.Bone, 1.3, 0.97, Front + 0.05, 2.1, 1.77, Front + 0.12, Ink.None);
        var chip = Add(dies.Solid!, Look.HeatMaterial(0), _cardBoard, Util);
        if (twin) AddInk(new Draft().BoxLines(1.3, 0.97, Front + 0.05, 2.1, 1.77, Front + 0.12, Ink.Dark, Draft.Fine).DarkLines!, Ink.Dark, _cardBoard, Util);
        AddInk(new Draft().BoxLines(-0.85, 0.92, Front + 0.05, 0.05, 1.82, Front + 0.12, Ink.Dark, Draft.Fine).DarkLines!, Ink.Dark, _cardBoard, Util);
        // The power sockets' holes, on the top edge.
        var holes = new Draft();
        foreach (var (at, wide) in _plan.Sockets)
            for (int i = 0; i < wide * 2; i++)
                holes.Box(Look.Gold, at + 0.07 + i % wide * 0.12, 2.5, Front + 0.05 + i / wide * 0.11, at + 0.13 + i % wide * 0.12, 2.505, Front + 0.11 + i / wide * 0.11, Ink.None);
        if (_plan.Sockets.Length > 0) Add(holes, _cardBoard, Util);
        return chip;
    }

    /// <summary>Memory chips beside the chip, lit in strips as the memory fills: as many as the model has, up to the twelve there is room for.</summary>
    private Cells BuildCardMemory()
    {
        const string Vram = "gpu.0.vram";
        double[] columns = _model.Design == CardDesign.Centre ? [-1.75, 0.45, 2.4] : _plan.Start < -2.5 ? [-1.75, 0.45, -2.4] : [-1.75, 0.45];
        var chips = columns.SelectMany(x => ((double[])[0.45, 0.93, 1.41, 1.89]).Select(y => (X: x, Y: y))).Take(Math.Max(2, _model.Chips)).ToArray();
        int strips = chips.Length <= 4 ? 8 : chips.Length <= 8 ? 4 : 3;
        double strip = 0.54 / strips;
        var vram = AddCells(chips.Length * strips, Look.Gpu, _cardBoard, Vram, (draft, material, i) =>
        {
            var (x, y) = chips[i / strips];
            double left = x + i % strips * strip;
            draft.Box(material, left, y, CardFront, left + strip * 0.85, y + 0.36, CardFront + 0.07, Ink.None);
            // As many again behind, so the reading is there from both sides.
            draft.Box(material, left, y, CardBack - 0.06, left + strip * 0.85, y + 0.36, CardBack, Ink.None);
        });
        var outlines = new Draft();
        foreach (var (x, y) in chips)
        {
            outlines.BoxLines(x - 0.02, y - 0.02, CardFront, x + 0.54, y + 0.38, CardFront + 0.07, Ink.Light, Draft.Fine);
            outlines.BoxLines(x - 0.02, y - 0.02, CardBack - 0.06, x + 0.54, y + 0.38, CardBack, Ink.Light, Draft.Fine);
        }
        Add(outlines, _cardBoard, Vram);
        return vram;
    }

    // --- the plate behind ---

    private void BuildCardPlate()
    {
        const string Util = "gpu.0.util";
        const double Back = 1.66, Front = 1.72, Left = CardLeft;
        var cover = _model.Design is CardDesign.Crossed or CardDesign.Waisted or CardDesign.Framed ? Finish(_model.Finish) : Look.Shroud;
        var ink = Look.On(cover);
        var plate = new Draft();
        bool middle = _plan.Start > Left;
        // Past the board's end there is nothing to cover, and the air of the last fan goes out that way.
        double from = middle ? -2.05 : Left + 0.05, to = middle ? 1.3 : _plan.Board;
        plate.Box(cover, from, 0.42, Back, to, 2.4, Front, ink);

        void Grille(double x0, double x1)
        {
            plate.Box(cover, x0, 2.28, Back, x1, 2.4, Front, ink, Draft.Fine);
            plate.Box(cover, x0, 0.42, Back, x1, 0.54, Front, ink, Draft.Fine);
            int bars = (int)((x1 - x0) / 0.24);
            for (int i = 0; i < bars; i++)
            {
                double x = x0 + (i + 0.5) * (x1 - x0) / bars;
                plate.Box(cover, x - 0.035, 0.54, Back, x + 0.035, 2.28, Front, Ink.None);
            }
        }
        if (middle) Grille(Left + 0.05, from);
        // Past the end of the board there is only the cooler: the air of the last fan goes out through there,
        // unless that fan stands on this side itself.
        if (_plan.End - to > 0.3 && _model.Design is not (CardDesign.Crossed or CardDesign.Moulded or CardDesign.Faceted or CardDesign.Dimpled))
        {
            Grille(to, _plan.End);
            plate.Box(cover, _plan.End - 0.1, 0.42, Back, _plan.End, 2.4, Front, ink, Draft.Fine);
        }
        if (!middle)
        {
            // Ribs on the one end; on the other a seam, where the plates of the large models are in two parts.
            for (int i = 0; i < 7; i++) plate.Line(new(-3.0 + i * 0.16, 0.62, Back - 0.004), new(-3.0 + i * 0.16 - 0.35, 2.2, Back - 0.004), ink, 0.03);
            if (to > 2.4) plate.Line(new(0.95, 0.44, Back - 0.004), new(0.7, 2.38, Back - 0.004), ink, 0.04);
        }
        foreach (double x in (double[])[from + 0.2, to - 0.2])
            foreach (double y in (double[])[0.6, 2.22]) plate.Box(Look.Metal, x - 0.06, y - 0.06, Back - 0.03, x + 0.06, y + 0.06, Back, Ink.Dark, Draft.Fine);
        // A window the chip's colour shows through.
        plate.BoxLines(-1.05, 0.72, Back - 0.01, 0.25, 2.02, Back, ink, Draft.Fine);
        for (int i = 0; i < 8 && !middle && _plan.Board > 2; i++) plate.Box(Look.Metal, Left + 0.4 + i * 0.2, 0.5, Front, Left + 0.46 + i * 0.2, 2.3, Front + 0.03, Ink.None);
        Add(plate, _cardBack, Util);
        _cardGlow = Add(new Draft().Box(Look.Bone, -0.85, 0.92, Back - 0.03, 0.05, 1.82, Back, Ink.None).Solid!, Look.Empty, _cardBack, Util);
    }

    /// <summary>No card: the graphics are a part of the processor, and are drawn as a layer of it. The slot stays empty.</summary>
    private (Cells Load, Cells Vram, GeometryModel3D Chip, GeometryModel3D Fins) BuildInProcessor()
    {
        const string Util = "gpu.0.util";
        const double Y = 0.27;
        // As large as the package it is a layer of.
        double X(double at) => ChipX + at * _pw / 1.05;
        double Z(double at) => ChipZ + at * _pd / 1.05;
        var layer = new Draft();
        layer.Slab(Look.Card, X(-0.95), Z(-0.95), X(0.95), Z(0.95), Y - 0.05, Y, 0.08, Ink.Light);
        for (int i = 0; i < 9; i++) layer.Box(Look.Gold, X(-0.8 + i * 0.19), Y, Z(0.72), X(-0.72 + i * 0.19), Y + 0.02, Z(0.82), Ink.None);
        Add(layer, _cardBoard, Util);
        var chip = Add(new Draft().Box(Look.Bone, X(-0.8), Y, Z(-0.78), X(0.8), Y + 0.07, Z(0.1), Ink.None).Solid!, Look.Empty, _cardBoard, Util);
        AddInk(new Draft().BoxLines(X(-0.8), Y, Z(-0.78), X(0.8), Y + 0.07, Z(0.1), Ink.Dark, Draft.Fine).DarkLines!, Ink.Dark, _cardBoard, Util);
        var memory = AddCells(16, Look.Gpu, _cardBoard, "gpu.0.vram", (draft, material, i) =>
            draft.Box(material, X(-0.8 + i * 0.1), Y, Z(0.22), X(-0.72 + i * 0.1), Y + 0.05, Z(0.56), Ink.None));

        var load = AddCells(1, Look.Gpu, _cardBoard, Util, (draft, material, _) => draft.Box(material, X(-0.95), Y, Z(0.86), X(0.95), Y + 0.02, Z(0.92), Ink.None));
        return (load, memory, chip, Add(Nothing, Look.Metal, _cardBoard, "gpu.0.temp"));
    }
}
