using System.Windows;
using System.Windows.Media.Media3D;
using PcTuner.Core.Machine;

namespace PcTuner.App.Scene;

/// <summary>
/// The memory: as many slots as the firmware lists, with a stick in those it says are filled, the right way round.
///
/// A stick goes in one way only, because the notch among its contacts is off the middle. In the manual this is drawn
/// after (MSI's, for the X570 Gaming Edge) the notch is a little nearer the expansion slots than the top edge, so the
/// front of the stick, where the first contact is at the left, looks at the processor; and the slots count outwards
/// from the processor: A1, A2, B1, B2. Boards with slots at both sides of the socket differ, and no one rule was
/// found for them: the sticks beyond the socket are drawn the same way round as the others.
/// </summary>
public sealed partial class MachineScene
{
    private const double MemoryBack = -3.1, MemoryFront = 0.5;
    private IReadOnlyList<MemorySlot> _slots = [];

    /// <summary>How far along from its first contact a stick's notch is. Each generation has its own place, so that the wrong one does not fit.</summary>
    private static double NotchAt(string type) => type switch { "DDR3" => 0.41, "DDR5" => 0.507, _ => 0.532 };

    /// <summary>Where a slot is, across the board.</summary>
    private double SlotAt(int slot, int slots)
    {
        if (!_cpu.Model.BothSides || slots < 4) return 1.15 + slot * Math.Min(0.5, 2.0 / slots);
        // Half of them at each side of the socket. Which half differs from board to board; each is counted outwards.
        int right = (slots + 1) / 2;
        return slot < right ? 1.15 + slot * Math.Min(0.5, 2.0 / right) : -3.2 - (slot - right) * Math.Min(0.27, 1.1 / (slots - right));
    }

    private void BuildMemory(IReadOnlyList<MemorySlot> slots)
    {
        foreach (var part in _memory) Remove(part);
        _memory.Clear();
        _stickCells.Clear();
        _slots = slots;
        _memoryCallout.On = null;

        // The slots do not move, so their part is pulled nowhere.
        var bed = AddPart(default, 0);
        _memory.Add(bed);
        var board = new Draft();
        int sticks = slots.Index().Count(s => s.Item.SizeBytes > 0 && SlotAt(s.Index, slots.Count) > ChipX), stick = 0;
        double rise = Math.Min(0.7, 2.4 / Math.Max(1, sticks - 1));
        // A laptop can have both: chips on the board, and a slot beside them.
        int chips = slots.Count(s => s.Form == "Soldered"), chip = 0, slot = 0;
        bool flat = chips > 0 || slots.Any(s => s.Form == "SODIMM");
        string type = slots.FirstOrDefault(s => s.Type.Length > 0)?.Type ?? "";
        for (int i = 0; i < slots.Count; i++)
        {
            Part? part = null;
            if (slots[i].SizeBytes > 0)
            {
                // Those at the far side of the socket stay low, or they would stand in front of the processor.
                bool beyond = !flat && SlotAt(i, slots.Count) < ChipX;
                part = Pull(0, beyond ? 0.4 + 0.1 * (slots.Count - i) : 1.25 + stick * rise, 0, 1 + stick % 4);
                _memory.Add(part);
                stick++;
            }
            if (slots[i].Form == "Soldered") BuildFlat(board, part, chip++, chips, true, 0, chips < slots.Count ? 1.5 : 3.4);
            else if (flat) BuildFlat(board, part, slot++, slots.Count - chips, false, chips > 0 ? 1.6 : 0, chips > 0 ? 2.0 : 3.6);
            else BuildStick(board, part, SlotAt(i, slots.Count), type);
        }
        Add(board, bed, "mem.used");

        _memoryCallout.Home = (_memoryCallout.At, new Vector(0.4, 2.4));
        FillSticks();
        InkAll();
    }

    /// <summary>One slot, and the stick that stands in it if there is one.</summary>
    private void BuildStick(Draft board, Part? part, double x, string type)
    {
        const double Back = MemoryBack, Front = MemoryFront, Half = 0.09;
        double notch = Back + 0.12 + (Front - Back - 0.24) * NotchAt(type);
        (double From, double To)[] runs = [(Back + 0.12, notch - 0.05), (notch + 0.05, Front - 0.12)];
        board.Box(Look.Slate, x - Half, 0, Back, x + Half, 0.17, Front, Ink.Light, Draft.Fine);
        // The groove is closed where the notch goes, and has contacts down both sides.
        foreach (var (from, to) in runs)
        {
            board.Box(Look.Coal, x - 0.04, 0.17, from, x + 0.04, 0.173, to, Ink.None);
            foreach (double side in (double[])[-0.05, 0.05]) board.Box(Look.Gold, x + side - 0.008, 0.17, from, x + side + 0.008, 0.176, to, Ink.None);
        }
        board.Box(Look.Bone, x - Half, 0, Front, x + Half, 0.3, Front + 0.12, Ink.Dark, Draft.Fine);
        board.Box(Look.Bone, x - Half, 0, Back - 0.12, x + Half, 0.3, Back, Ink.Dark, Draft.Fine);
        // Its solder, under the board.
        for (int n = 0; n < 22; n++)
            foreach (double side in (double[])[-0.06, 0.06]) board.Block(Look.Metal, x + side, -0.19, -2.95 + n * 3.3 / 21, 0.05, 0.03, 0.05, Ink.None);
        if (part is null) return;

        AddCentreLine(part, new Point3D(x, 0.1, Front - 0.2));
        AddCentreLine(part, new Point3D(x, 0.1, Back + 0.2));
        var stick = new Draft();
        stick.Box(Look.Card, x - 0.045, 0.24, Back + 0.05, x + 0.045, 1.2, Front - 0.05, Ink.Light);
        foreach (var (from, to) in runs) stick.Box(Look.Gold, x - 0.05, 0.08, from, x + 0.05, 0.25, to, Ink.None);
        double Chip(int n) => Back + 0.2 + n * 0.4 + (n >= 4 ? 0.06 : 0);
        foreach (double face in (double[])[x - 0.1, x + 0.045])
            for (int n = 0; n < 8; n++) stick.BoxLines(face, 0.38, Chip(n) - 0.015, face + 0.055, 1.02, Chip(n) + 0.355, Ink.Light, Draft.Fine);
        // The label is on the front, which looks at the processor, and so is the mark over the first contact.
        stick.Box(Look.Bone, x - 0.104, 0.5, Chip(3) - 0.1, x - 0.1, 0.9, Chip(5) + 0.2, Ink.Dark, Draft.Fine);
        for (int n = 0; n < 3; n++) stick.Line(new(x - 0.107, 0.6 + n * 0.1, Chip(3)), new(x - 0.107, 0.6 + n * 0.1, Chip(5) - 0.1 * n), Ink.Dark, 0.02);
        stick.Box(Look.Bone, x - 0.05, 0.28, Back + 0.12, x - 0.045, 0.34, Back + 0.2, Ink.None);
        Add(stick, part, "mem.used");
        // Each chip is lit in two halves, filling from the near end.
        _stickCells.Add(AddCells(16, Look.Memory, part, "mem.used", (draft, material, n) =>
        {
            double from = Chip(7 - n / 2) + (n % 2 == 0 ? 0.17 : 0);
            draft.Box(material, x - 0.1, 0.4, from + 0.012, x - 0.045, 1.0, from + 0.158, Ink.None);
            draft.Box(material, x + 0.045, 0.4, from + 0.012, x + 0.1, 1.0, from + 0.158, Ink.None);
        }));
        if (x > ChipX || _memoryCallout.On is null) (_memoryCallout.On, _memoryCallout.At) = (part, new Point3D(x, 1.2, -0.6));
    }

    /// <summary>A laptop's memory: a short stick lying flat in its slot, or chips soldered to the board.</summary>
    /// <param name="from">Where its kind begins, from the board's top edge, and how much room it has.</param>
    private void BuildFlat(Draft board, Part? part, int index, int count, bool soldered, double from, double room)
    {
        double left, back, width, depth;
        (double From, double To)[] runs = [(0.06, 0.6), (0.7, 1.82)]; // the gap where the stick's notch goes
        if (soldered)
        {
            int rows = (count + 1) / 2;
            (width, depth) = (0.8, Math.Min(0.75, room / rows * 0.82));
            (left, back) = (1.25 + index % 2 * 0.95, MemoryBack + from + index / 2 * room / rows);
            board.Box(Look.Coal, left + 0.06, 0, back + 0.06, left + width - 0.06, 0.02, back + depth - 0.06, Ink.Light, Draft.Fine);
        }
        else
        {
            double pitch = Math.Min(1.25, room / count);
            (left, back, width, depth) = (1.15, MemoryBack + 0.1 + from + index * pitch, 1.88, Math.Min(0.81, pitch - 0.2));
            board.Box(Look.Slate, left - 0.1, 0, back - 0.12, left + width + 0.1, 0.16, back + 0.04, Ink.Light, Draft.Fine);
            foreach (var (a, b) in runs) board.Box(Look.Gold, left + a, 0.16, back - 0.03, left + b, 0.164, back + 0.02, Ink.None);
            foreach (double x in (double[])[left - 0.1, left + width]) board.Box(Look.Metal, x, 0, back + 0.04, x + 0.1, 0.14, back + depth, Ink.Dark, Draft.Fine);
        }
        if (part is null) return;

        double right = left + width, front = back + depth;
        AddCentreLine(part, new Point3D(left + 0.1, 0.05, back + depth / 2));
        AddCentreLine(part, new Point3D(right - 0.1, 0.05, back + depth / 2));
        var stick = new Draft();
        if (soldered) stick.Box(Look.Coal, left, 0.03, back, right, 0.13, front, Ink.Light, Draft.Fine);
        else
        {
            stick.Box(Look.Card, left, 0.07, back + 0.1, right, 0.13, front, Ink.Light, Draft.Fine);
            foreach (var (a, b) in runs) stick.Box(Look.Gold, left + a, 0.065, back, left + b, 0.135, back + 0.11, Ink.None);
        }
        Add(stick, part, "mem.used");
        double inner = width - 0.2, z0 = back + (soldered ? 0.1 : 0.2), z1 = front - 0.1;
        int cells = soldered ? 6 : 16;
        _stickCells.Add(AddCells(cells, Look.Memory, part, "mem.used", (draft, material, n) =>
        {
            double x = left + 0.1 + (n + 0.1) * inner / cells;
            draft.Box(material, x, 0.13, z0, x + inner / cells * 0.8, 0.2, z1, Ink.None);
        }));
        (_memoryCallout.On, _memoryCallout.At) = (part, new Point3D(right, 0.13, front - 0.1));
    }
}
