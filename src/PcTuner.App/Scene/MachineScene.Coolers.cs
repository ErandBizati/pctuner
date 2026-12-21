using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PcTuner.Core.Machine;

namespace PcTuner.App.Scene;

// The coolers of the graphics cards, each family after the card its maker sold. What sets one model of a family
// apart from the next (length, thickness, fans, sockets, colour, window, plate) comes from its CardModel.
// None carries its name: the label beside the drawing does, where it can always be read.
public sealed partial class MachineScene
{
    // Coolers are drafted lying down, face up, and tipped towards the viewer: y becomes z, and z height.
    private static readonly RotateTransform3D Tipped = new(new AxisAngleRotation3D(new Vector3D(1, 0, 0), 90));
    private const double CoolerMiddle = -1.35, FinsBack = 2.08, FinsFront = 2.42;

    /// <summary>
    /// The shell of a cooler while it is drafted. Places on its face are given as the distance from the bracket's
    /// end and the height above (negative) or below the middle.
    /// </summary>
    private sealed class Shell(Draft draft, double left, double right, double half, double high)
    {
        public Draft Draft => draft;
        public double Left => left;
        public double Right => right;
        public double Half => half;
        public double High => high;
        /// <summary>The level its face lies at, below the rim.</summary>
        public double Floor => high - 0.08;

        /// <summary>A flat piece lying on the face, convex, its corners in either order.</summary>
        public void Sheet(Material material, double up, params (double X, double Z)[] corners) => Sheet(material, Floor - 0.02, Floor + up, Look.On(material), corners);

        public void Sheet(Material material, double from, double to, Ink ink, params (double X, double Z)[] corners)
        {
            double turn = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                var (a, b) = (corners[i], corners[(i + 1) % corners.Length]);
                turn += a.X * b.Z - b.X * a.Z;
            }
            var outline = corners.Select(c => new Point(c.X, CoolerMiddle + c.Z));
            draft.Prism(material, [.. turn > 0 ? outline.Reverse() : outline], from, to, ink, Draft.Fine);
        }

        /// <summary>The body from one place to another, over its whole height.</summary>
        public void Body(Material material, double from, double to, double top, double weight = Draft.Outline) =>
            draft.Box(material, from, FinsFront, CoolerMiddle - half, to, top, CoolerMiddle + half, Look.On(material), weight);

        /// <summary>A straight bar between two places on the face.</summary>
        public void Bar(Material material, double width, double from, double to, (double X, double Z) a, (double X, double Z) b, Ink? ink = null)
        {
            var across = new Vector(b.Z - a.Z, a.X - b.X);
            across *= width / 2 / across.Length;
            Sheet(material, from, to, ink ?? Look.On(material), (a.X + across.X, a.Z + across.Y), (b.X + across.X, b.Z + across.Y), (b.X - across.X, b.Z - across.Y), (a.X - across.X, a.Z - across.Y));
        }

        /// <summary>Upright fins seen on the face, between two edges that may lean.</summary>
        public void Comb(Material material, double from, double to, double top, double pitch, Func<double, (double Up, double Down)> edges)
        {
            int count = Math.Max(1, (int)((to - from) / pitch));
            for (int i = 0; i < count; i++)
            {
                double x = from + (i + 0.5) * (to - from) / count;
                var (up, down) = edges(x);
                if (down - up > 0.05) draft.Box(material, x - pitch * 0.22, FinsFront, CoolerMiddle + up, x + pitch * 0.22, top, CoolerMiddle + down, Ink.None);
            }
        }

        public void Screw(double x, double z, double up = 0.03) => draft.Post(Look.Coal, x, CoolerMiddle + z, 0.055, Floor, Floor + 0.06 + up, Ink.None, sides: 6);
    }

    // A colour the user picked is the colour of the case, whatever the model comes in.
    private Material Finish(CardFinish finish) => _painted ? Look.Shroud : finish switch
    {
        CardFinish.Silver => Look.Bone, CardFinish.Steel => Look.Metal, CardFinish.Gold => Look.Gold, CardFinish.Grey => Look.Gunmetal, _ => Look.Shroud,
    };

    private GeometryModel3D BuildCooler()
    {
        var shell = new Shell(new Draft(), CardLeft, _plan.End, _plan.Half, _plan.High);
        var block = _model.Design switch
        {
            CardDesign.Small => Small(shell),
            CardDesign.Moulded or CardDesign.Cast or CardDesign.Faceted or CardDesign.Plain or CardDesign.Striped or CardDesign.Chiselled or CardDesign.Dimpled or CardDesign.Grooved => Blower(shell),
            CardDesign.Centre => Centre(shell),
            CardDesign.Framed => Framed(shell),
            CardDesign.Waisted => Waisted(shell),
            CardDesign.Crossed => Crossed(shell),
            CardDesign.Through => Through(shell),
            _ => Open(shell),
        };
        Add(shell.Draft, _shroud, "gpu.0.util", Tipped);
        return block;
    }

    /// <summary>A block of upright fins, which takes the colour of the card's temperature.</summary>
    private GeometryModel3D AddFins(double pitch, params (double From, double To)[] blocks)
    {
        const string Temp = "gpu.0.temp";
        var fins = new Draft();
        foreach (var (from, to) in blocks)
        {
            int count = Math.Max(1, (int)((to - from) / pitch));
            for (int i = 0; i <= count; i++)
            {
                double x = from + i * (to - from) / count;
                fins.Box(Look.Metal, x - pitch * 0.2, 0.5, FinsBack, x + pitch * 0.2, 2.15, FinsFront, Ink.None);
            }
            AddInk(new Draft().BoxLines(from - 0.05, 0.5, FinsBack, to + 0.05, 2.15, FinsFront, Ink.Dark, Draft.Fine).DarkLines!, Ink.Dark, _shroud, Temp);
        }
        return Add(fins.Solid!, Look.Metal, _shroud, Temp);
    }

    /// <summary>What touches the chip: a copper plate, and the pipes that carry its heat along the fins. Seen from behind.</summary>
    private void AddPlumbing(double from, double to, int pipes = 4)
    {
        var plumbing = new Draft();
        plumbing.Box(Look.Copper, -0.95, 0.82, 2.02, 0.15, 1.92, FinsBack);
        for (int i = 0; i < pipes; i++)
        {
            double y = 0.95 + i * 0.84 / (pipes - 1), far = i % 2 == 0 ? 0 : 0.35, off = (i - (pipes - 1) / 2.0) * 0.16;
            plumbing.Pipe(Look.Copper, 0.07, [new(from + far, y + off, 2.07), new(-1.6, y + off, 2.07), new(-1.1, y, 2.05), new(0.3, y, 2.05), new(0.8, y + off, 2.07), new(Math.Max(0.9, to - far), y + off, 2.07)]);
        }
        double left = _plan.Bracket ? -3.7 : _plan.Start + 0.2, right = _plan.End - 0.2;
        foreach (var (x, y) in ((double, double)[])[(left, 0.42), (right, 0.42), (left, 2.2), (right, 2.2)]) plumbing.Box(Look.Metal, x - 0.07, y - 0.07, 2.0, x + 0.07, y + 0.07, FinsFront, Ink.Dark, Draft.Fine);
        Add(plumbing, _shroud, "gpu.0.temp");
    }

    /// <summary>An open fan on the cooler, with what holds it and the ring that shows how hard the card blows.</summary>
    private void AddCardFan(Shell shell, double at, double radius, int blades, bool mirrored = false)
    {
        shell.Draft.Arms(Look.Shroud, at, CoolerMiddle, radius * 0.3, radius + 0.06, FinsFront, FinsFront + 0.06, Look.On(Look.Shroud), 3);
        AddBlades(at, FinsFront + 0.08, CoolerMiddle, radius, Math.Min(0.2, shell.High - FinsFront - 0.1), blades, mirrored ? _cardTurnB : _cardTurnA, _shroud, "gpu.0.temp", Tipped);
        AddRing(at, CoolerMiddle, radius + 0.05, shell.High, _shroud, "gpu.0.temp", Tipped, _gpuRings);
    }

    /// <summary>The walls that close the fins in above and below, slotted at the ends where the air comes out.</summary>
    private void AddSkirts(Shell shell, Material material, bool slots = true, double from = 2.12)
    {
        var ink = Look.On(material);
        foreach (double side in (double[])[-1, 1])
        {
            double z = CoolerMiddle + side * (shell.Half - 0.025);
            shell.Draft.Box(material, shell.Left, from, z - 0.025, shell.Right, FinsFront, z + 0.025, ink, Draft.Fine);
        }
        foreach (double x in slots ? (double[])[shell.Left + 0.06, shell.Right - 0.06] : [])
            for (int i = 0; i < 6; i++) shell.Draft.Box(Look.Metal, x - 0.03, from, CoolerMiddle - 0.86 + i * 0.32, x + 0.03, FinsFront, CoolerMiddle - 0.78 + i * 0.32, Ink.None);
    }

    /// <summary>Power sockets in the far end of the cooler, on the cards whose board stops short of it.</summary>
    private void AddEndSockets(Shell shell)
    {
        if (!_model.PowerAtEnd) return;
        double z = CoolerMiddle - shell.Half + 0.2;
        foreach (int pins in _model.Power)
        {
            double wide = pins / 2 * 0.12 + 0.1;
            shell.Draft.Box(Look.Coal, shell.Right - 0.02, 2.12, z, shell.Right + 0.1, 2.12 + 0.3, z + wide, Ink.Light, Draft.Fine);
            for (int i = 0; i < pins; i++)
                shell.Draft.Box(Look.Gold, shell.Right + 0.1, 2.16 + i % 2 * 0.12, z + 0.07 + i / 2 * 0.12, shell.Right + 0.105, 2.23 + i % 2 * 0.12, z + 0.14 + i / 2 * 0.12, Ink.None);
            z += wide + 0.12;
        }
    }

    // --- small cards ---

    /// <summary>A short card with one open fan in its middle: the chip makers' boards for the small models.</summary>
    private GeometryModel3D Small(Shell s)
    {
        double at = (s.Left + s.Right) / 2, radius = Math.Min(s.Half - 0.13, FanRadius);
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.17, (s.Left + 0.25, s.Right - 0.25));
        AddPlumbing(s.Left + 0.5, s.Right - 0.4, 3);
        if (_model.Window)
        {
            // The fan on a frame of four arms, and the fins bare on either side of it.
            s.Draft.Ring(body, at, CoolerMiddle, radius + 0.05, radius + 0.2, square: false, FinsFront, s.High, ink);
            foreach (double dx in (double[])[-1, 1])
            {
                s.Comb(Look.Metal, dx < 0 ? s.Left + 0.16 : at + radius * 0.75, dx < 0 ? at - radius * 0.75 : s.Right - 0.16, s.High - 0.12, 0.15, x =>
                {
                    double reach = Math.Abs(x - at) >= radius + 0.2 ? 0 : Math.Sqrt(Math.Pow(radius + 0.2, 2) - Math.Pow(x - at, 2));
                    return (-s.Half + 0.1, -reach);
                });
                s.Comb(Look.Metal, dx < 0 ? s.Left + 0.16 : at + radius * 0.75, dx < 0 ? at - radius * 0.75 : s.Right - 0.16, s.High - 0.12, 0.15, x =>
                {
                    double reach = Math.Abs(x - at) >= radius + 0.2 ? 0 : Math.Sqrt(Math.Pow(radius + 0.2, 2) - Math.Pow(x - at, 2));
                    return (reach, s.Half - 0.1);
                });
                foreach (double dz in (double[])[-1, 1])
                    s.Bar(body, 0.2, FinsFront, s.High - 0.03, (at + dx * (radius + 0.1) * 0.72, dz * (radius + 0.1) * 0.72), (dx < 0 ? s.Left + 0.12 : s.Right - 0.12, dz * (s.Half - 0.12)));
            }
        }
        else
        {
            s.Draft.Ring(body, at, CoolerMiddle, radius + 0.05, s.Half, square: true, FinsFront, s.High, ink);
            s.Body(body, s.Left, at - s.Half, s.High);
            s.Body(body, at + s.Half, s.Right, s.High);
            double near = s.Left + 0.12, far = s.Right - 0.12;
            if (_model.Series == "GTX 10")
                // Folded at the corners, as its larger sisters are all over.
                foreach (var (x, dx) in ((double, double)[])[(near, 1), (far, -1)])
                {
                    s.Sheet(Look.Slate, 0.13, (x, -s.Half + 0.1), (x + dx * 0.95, -s.Half + 0.1), (x, 0.1));
                    s.Sheet(Look.Metal, 0.11, (x, s.Half - 0.1), (x + dx * 0.75, s.Half - 0.1), (x, 0.3));
                }
            else
                foreach (double x in (double[])[near + 0.08, far - 0.08])
                    for (int i = 0; i < 5; i++) s.Draft.Box(Look.Coal, x - 0.1, s.High, CoolerMiddle - 0.6 + i * 0.28, x + 0.1, s.High + 0.01, CoolerMiddle - 0.48 + i * 0.28, Ink.None);
        }
        AddSkirts(s, Look.Shroud);
        AddCardFan(s, at, radius, _model.Window ? 9 : 11);
        return block;
    }

    // --- closed cases with one radial fan at the far end, which blows along the fins and out through the bracket ---

    private GeometryModel3D Blower(Shell s)
    {
        double fan = s.Right - s.Half - 0.07, near = s.Left + 0.12, far = fan - s.Half - 0.05, hole = 0.8;
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.13, (s.Left + 0.3, far - 0.3));
        AddPlumbing(s.Left + 0.55, far - 0.2, 3);

        s.Draft.Ring(body, fan, CoolerMiddle, hole, s.Half, square: true, FinsFront, s.High, ink);
        s.Body(body, fan + s.Half, s.Right, s.High, Draft.Fine);
        s.Body(body, s.Left, fan - s.Half, s.Floor);
        switch (_model.Design)
        {
            case CardDesign.Cast: CastFace(s, body, near, far); break;
            case CardDesign.Faceted: FacetedFace(s, body, near, far); break;
            case CardDesign.Striped: StripedFace(s, near, far); break;
            case CardDesign.Chiselled: ChiselledFace(s, near, far); break;
            case CardDesign.Dimpled: DimpledFace(s, near, far); break;
            case CardDesign.Grooved: GroovedFace(s, near, far); break;
            case CardDesign.Plain:
                for (int i = 0; i < 4; i++) s.Draft.Box(Look.Coal, near + 0.1, s.Floor, CoolerMiddle - 0.72 + i * 0.42, far, s.Floor + 0.012, CoolerMiddle - 0.6 + i * 0.42, Ink.None);
                break;
            default: MouldedFace(s, near, far); break;
        }
        // The rim of the fan: metal where the body is dark, dark where it is metal.
        var rim = _model.Finish == CardFinish.Black && _model.Design is CardDesign.Moulded or CardDesign.Plain or CardDesign.Grooved && !_model.Trim ? Look.Slate : _model.Design == CardDesign.Cast && _model.Finish != CardFinish.Black ? Look.Coal : Look.Metal;
        s.Draft.Ring(rim, fan, CoolerMiddle, hole, hole + 0.08, square: false, s.High - 0.02, s.High + 0.025, Look.On(rim), Draft.Fine);
        // Closed all round: that is what makes the air go the one way.
        AddSkirts(s, Look.Shroud, slots: false, from: 2.0);
        s.Draft.Box(Look.Shroud, s.Right - 0.05, 2.0, CoolerMiddle - s.Half, s.Right, FinsFront, CoolerMiddle + s.Half, Look.On(Look.Shroud), Draft.Fine);
        s.Draft.Arms(Look.Shroud, fan, CoolerMiddle, 0.3, hole + 0.02, 2.04, 2.1, Look.On(Look.Shroud), 3);
        AddEndSockets(s);
        AddBlades(fan, 2.14, CoolerMiddle, hole - 0.04, Math.Min(0.46, s.High - 2.2), 23, _cardTurnA, _shroud, "gpu.0.temp", Tipped);
        AddRing(fan, CoolerMiddle, hole, s.High + 0.02, _shroud, "gpu.0.temp", Tipped, _gpuRings);
        return block;
    }

    /// <summary>The GTX 600: moulded in black, a raised back along the card with long grooves in it.</summary>
    private static void MouldedFace(Shell s, double near, double far)
    {
        double up = s.Half - 0.16;
        s.Sheet(Look.Slate, 0.07, (near, -up), (near, up - 0.3), (near + 0.3, up), (far - 0.5, up), (far, up - 0.45), (far, -up + 0.45), (far - 0.5, -up));
        for (int i = 0; i < 6; i++)
            s.Draft.Box(Look.Coal, near + 0.3, s.Floor + 0.07, CoolerMiddle - 0.58 + i * 0.21, far - 0.55, s.Floor + 0.08, CoolerMiddle - 0.5 + i * 0.21, Ink.None);
        s.Screw(near + 0.14, -up + 0.14);
        s.Screw(near + 0.14, up - 0.44);
    }

    /// <summary>From the Titan to the GTX 980 Ti: a cast metal body, screwed together, with a window onto the fins.</summary>
    private void CastFace(Shell s, Material body, double near, double far)
    {
        double up = s.Half - 0.1, from = near + (far - near) * 0.34, to = far - 0.28;
        // Two castings, with the dark of the case between them.
        s.Sheet(body, 0.06, (near, -up), (near, up), (from - 0.42, up), (from - 0.12, -up));
        s.Sheet(body, 0.06, (from + 0.02, -up), (from - 0.28, up), (far, up), (far, -up));
        // The frame of the window, and what is behind the pane.
        s.Sheet(Look.Slate, 0.085, (from + 0.16, -0.68), (from - 0.02, 0.68), (to, 0.68), (to + 0.14, -0.68));
        s.Sheet(Look.Coal, s.Floor, s.Floor + 0.09, Ink.None, (from + 0.24, -0.6), (from + 0.08, 0.6), (to - 0.06, 0.6), (to + 0.05, -0.6));
        if (_model.Window) Panes(s, _model.Trim ? Look.Slate : Look.Bone, from + 0.3, to - 0.08, 0.5);
        foreach (var (x, z) in ((double, double)[])[(near + 0.14, -up + 0.14), (near + 0.14, up - 0.14), (from - 0.6, up - 0.14), (from - 0.3, -up + 0.14), (far - 0.1, -up + 0.12), (far - 0.1, up - 0.12)]) s.Screw(x, z);
    }

    /// <summary>The fins behind a window, catching the light.</summary>
    private static void Panes(Shell s, Material fins, double from, double to, double reach)
    {
        for (double x = from; x <= to; x += 0.13) s.Draft.Box(fins, x - 0.028, s.Floor + 0.085, CoolerMiddle - reach, x + 0.028, s.Floor + 0.1, CoolerMiddle + reach, Ink.None);
    }

    /// <summary>The GTX 10: sheets folded to meet at odd angles, round a window with slanting sides.</summary>
    private void FacetedFace(Shell s, Material body, double near, double far)
    {
        double up = s.Half - 0.1, long_ = far - near;
        double X(double part) => near + long_ * part;
        Material light = body, dark = _model.Finish == CardFinish.Black ? Look.Slate : Look.Metal, deep = _model.Finish == CardFinish.Black ? Look.Coal : Look.Slate;
        if (!_model.Window)
        {
            // The smaller model: the half by the bracket is plain black and ribbed, only the half by the fan is folded metal.
            s.Sheet(Look.Shroud, 0.07, (X(0), -up), (X(0), up), (X(0.4), up), (X(0.54), -up));
            for (int i = 0; i < 6; i++) s.Bar(Look.Coal, 0.05, s.Floor + 0.07, s.Floor + 0.08, (X(0.05 + i * 0.065), up - 0.16), (X(0.15 + i * 0.065), -up + 0.16), Ink.None);
            s.Sheet(light, 0.09, (X(0.57), -up), (X(0.49), 0.05), (X(1), -up));
            s.Sheet(dark, 0.07, (X(0.485), 0.12), (X(0.43), up), (X(0.74), up));
            s.Sheet(deep, 0.08, (X(0.52), 0.08), (X(0.77), up), (X(1), up), (X(1), -up + 0.1));
            return;
        }
        s.Sheet(light, 0.07, (X(0), -up), (X(0), up), (X(0.2), up), (X(0.33), 0.12), (X(0.25), -up));
        s.Sheet(dark, 0.11, (X(0.27), -up), (X(0.35), 0.06), (X(0.6), -up));
        s.Sheet(deep, 0.08, (X(0.22), up), (X(0.53), up), (X(0.35), 0.2));
        s.Sheet(Look.Coal, s.Floor, s.Floor + 0.06, Look.On(Look.Shroud), (X(0.63), -up + 0.06), (X(0.38), 0.13), (X(0.57), up - 0.06), (X(0.74), 0.16));
        // What shows of the fins follows the pane's slanting sides.
        for (double part = 0.44; part < 0.715; part += 0.04)
        {
            double a = part < 0.63 ? 0.13 - (part - 0.38) / 0.25 * (up + 0.07) : -up + 0.06 + (part - 0.63) / 0.11 * (up + 0.1);
            double b = part < 0.57 ? 0.13 + (part - 0.38) / 0.19 * (up - 0.19) : up - 0.06 - (part - 0.57) / 0.17 * (up - 0.22);
            s.Draft.Box(Look.Metal, X(part) - 0.025, s.Floor + 0.06, CoolerMiddle + a + 0.08, X(part) + 0.025, s.Floor + 0.072, CoolerMiddle + b - 0.08, Ink.None);
        }
        s.Sheet(dark, 0.07, (X(0.66), -up), (X(0.77), 0.12), (X(1), 0.4), (X(1), -up));
        s.Sheet(light, 0.11, (X(0.765), 0.2), (X(0.6), up), (X(1), up), (X(1), 0.48));
    }

    // --- two chips, or one fan in the middle of a long card ---

    /// <summary>The GTX 690 and the Titan Z: a metal frame with the fan in its middle and a window onto the fins at either end.</summary>
    private GeometryModel3D Centre(Shell s)
    {
        double at = (s.Left + s.Right) / 2, hole = s.Half - 0.16;
        var body = Finish(_model.Finish);
        var block = AddFins(0.14, (s.Left + 0.3, at - s.Half), (at + s.Half, s.Right - 0.3));
        AddPlumbing(s.Left + 0.55, s.Right - 0.55);
        s.Draft.Ring(Look.Shroud, at, CoolerMiddle, hole, s.Half, square: true, FinsFront, s.High, Look.On(Look.Shroud));
        s.Draft.Ring(Look.Metal, at, CoolerMiddle, hole, hole + 0.07, square: false, s.High - 0.02, s.High + 0.025, Ink.Dark, Draft.Fine);
        s.Body(body, s.Left, at - s.Half, s.Floor);
        s.Body(body, at + s.Half, s.Right, s.Floor);
        foreach (double side in (double[])[-1, 1])
        {
            double inner = at + side * (s.Half + 0.12), outer = side < 0 ? s.Left + 0.3 : s.Right - 0.3, low = Math.Min(inner, outer), up = Math.Max(inner, outer);
            s.Sheet(Look.Slate, 0.06, (low, -0.76), (low, 0.76), (up, 0.76), (up, -0.76));
            s.Sheet(Look.Coal, s.Floor, s.Floor + 0.07, Ink.None, (low + 0.07, -0.69), (low + 0.07, 0.69), (up - 0.07, 0.69), (up - 0.07, -0.69));
            Panes(s, Look.Bone, low + 0.17, up - 0.15, 0.6);
            foreach (double z in (double[])[-s.Half + 0.13, s.Half - 0.13]) { s.Screw(low + 0.06, z); s.Screw(up - 0.06, z); }
        }
        AddSkirts(s, Look.Shroud);
        AddCardFan(s, at, hole - 0.05, 9);
        return block;
    }

    // --- two fans in a metal frame ---

    /// <summary>The RTX 20: a metal shell from end to end, two fans let into it and a black band between them.</summary>
    private GeometryModel3D Framed(Shell s)
    {
        double near = s.Left + s.Half + 0.22, far = s.Right - s.Half - 0.22, hole = s.Half - 0.17;
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.15, (s.Left + 0.3, s.Right - 0.3));
        AddPlumbing(s.Left + 0.55, s.Right - 0.55);
        foreach (double at in (double[])[near, far])
        {
            s.Draft.Ring(body, at, CoolerMiddle, hole + 0.06, s.Half, square: true, FinsFront, s.High, ink);
            s.Draft.Ring(Look.Coal, at, CoolerMiddle, hole, hole + 0.06, square: false, FinsFront, s.High + 0.02, Ink.Light, Draft.Fine);
        }
        // The ends, cut back at their corners, with a slot across each.
        foreach (var (a, b) in ((double, double)[])[(s.Left, near - s.Half), (far + s.Half, s.Right)]) s.Body(body, a, b, s.High);
        // The band: black, or polished on the SUPER models; the frame runs on above and below it.
        double from = near + s.Half, to = far - s.Half;
        var band = _model.Trim ? Look.Metal : Look.Coal;
        if (to - from > 0.05)
        {
            s.Body(body, from, to, s.High);
            s.Draft.Box(band, from - 0.02, s.High, CoolerMiddle - s.Half + 0.2, to + 0.02, s.High + 0.02, CoolerMiddle + s.Half - 0.2, Look.On(band), Draft.Fine);
            for (int i = 0; i < 3; i++) s.Draft.Box(Look.Slate, from + 0.06, s.High + 0.02, CoolerMiddle - 0.24 + i * 0.2, to - 0.06, s.High + 0.03, CoolerMiddle - 0.17 + i * 0.2, Ink.None);
        }
        else s.Draft.Box(band, from - 0.16, s.High, CoolerMiddle - 0.3, to + 0.16, s.High + 0.02, CoolerMiddle + 0.3, Look.On(band), Draft.Fine);
        AddSkirts(s, body);
        AddEndSockets(s);
        AddCardFan(s, near, hole - 0.06, 13);
        AddCardFan(s, far, hole - 0.06, 13, mirrored: true);
        return block;
    }

    /// <summary>The RTX 3060 Ti and 3070: both fans in front, and between them a frame drawn in at the waist with the fins showing.</summary>
    private GeometryModel3D Waisted(Shell s)
    {
        double near = s.Left + s.Half + 0.05, far = s.Right - s.Half - 0.05, hole = s.Half - 0.15, waist = (near + far) / 2, reach = 0.62;
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.15, (s.Left + 0.3, s.Right - 0.3));
        AddPlumbing(s.Left + 0.55, s.Right - 0.55);
        foreach (double at in (double[])[near, far])
        {
            s.Draft.Ring(Look.Shroud, at, CoolerMiddle, hole, s.Half - 0.02, square: false, FinsFront, s.High - 0.03, Look.On(Look.Shroud));
            s.Draft.Ring(body, at, CoolerMiddle, hole + 0.03, hole + 0.1, square: false, s.High - 0.05, s.High + 0.01, ink, Draft.Fine);
        }
        // The fins between and round the fans, standing close, up to the frame.
        s.Comb(Look.Slate, s.Left + 0.1, s.Right - 0.1, s.High - 0.14, 0.12, x =>
        {
            double off = Math.Min(Math.Abs(x - near), Math.Abs(x - far)), clear = off < s.Half ? Math.Sqrt(s.Half * s.Half - off * off) : 0;
            return (-s.Half + 0.08, -clear);
        });
        s.Comb(Look.Slate, s.Left + 0.1, s.Right - 0.1, s.High - 0.14, 0.12, x =>
        {
            double off = Math.Min(Math.Abs(x - near), Math.Abs(x - far)), clear = off < s.Half ? Math.Sqrt(s.Half * s.Half - off * off) : 0;
            return (clear, s.Half - 0.08);
        });
        foreach (double side in (double[])[-1, 1])
        {
            // The rim of the card, and from each corner of the waist an arm in to the middle.
            s.Bar(body, 0.12, 2.08, s.High, (s.Left, side * (s.Half - 0.02)), (s.Right, side * (s.Half - 0.02)));
            foreach (double z in (double[])[-1, 1]) s.Bar(body, 0.13, FinsFront, s.High - 0.01, (waist + side * reach, z * (s.Half - 0.06)), (waist + side * 0.1, z * 0.12));
        }
        s.Sheet(body, FinsFront, s.High, ink, (waist - 0.17, 0), (waist, 0.2), (waist + 0.17, 0), (waist, -0.2));
        foreach (double x in (double[])[s.Left, s.Right - 0.1]) s.Draft.Box(body, x, 2.08, CoolerMiddle - s.Half + 0.04, x + 0.1, s.High - 0.02, CoolerMiddle + s.Half - 0.04, ink, Draft.Fine);
        AddCardFan(s, near, hole - 0.05, 9);
        AddCardFan(s, far, hole - 0.05, 9, mirrored: true);
        return block;
    }

    /// <summary>From the RTX 3080 to the RTX 4090: a frame crossed in its middle over bare fins, one fan in front by the bracket and one behind at the far end.</summary>
    private GeometryModel3D Crossed(Shell s)
    {
        double near = s.Left + s.Half + 0.02, far = s.Right - s.Half - 0.1, hole = Math.Min(s.Half - 0.1, FanRadius);
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.15, (s.Left + 0.3, s.Right - 0.3));
        AddPlumbing(s.Left + 0.55, s.Right - 0.55);

        s.Draft.Ring(Look.Shroud, near, CoolerMiddle, hole, s.Half - 0.03, square: true, FinsFront, s.High - 0.05, Look.On(Look.Shroud));
        s.Draft.Ring(body, near, CoolerMiddle, hole, hole + 0.06, square: false, s.High - 0.07, s.High, ink, Draft.Fine);
        foreach (double side in (double[])[-1, 1])
            s.Draft.Box(body, s.Left, 2.05, CoolerMiddle + side * s.Half - 0.06, s.Right, s.High, CoolerMiddle + side * s.Half + 0.06, ink);
        s.Draft.Box(body, s.Right - 0.1, 2.05, CoolerMiddle - s.Half, s.Right, s.High, CoolerMiddle + s.Half, ink);
        double from = near + s.Half, to = s.Right - 0.1, edge = s.Half - 0.08;
        s.Comb(Look.Slate, from + 0.03, to - 0.03, s.High - 0.2, 0.115, _ => (-edge + 0.05, edge - 0.05));
        // The cross: two flat arms, the one over the other, from the corners by the fan to those at the far end.
        double width = _model.Trim ? 0.3 : 0.2;
        if (_model.Arms > 1) s.Bar(body, width, s.High - 0.24, s.High - 0.04, (from + 0.06, -edge + 0.06), (to - 0.04, edge - 0.06));
        s.Bar(body, width, s.High - 0.2, s.High, (from + 0.06, edge - 0.06), (to - 0.04, -edge + 0.06));
        s.Draft.Box(body, from - 0.04, FinsFront, CoolerMiddle - edge, from + 0.07, s.High - 0.02, CoolerMiddle + edge, ink, Draft.Fine);

        // Behind: the second fan's ring, which looks the other way.
        s.Draft.Ring(Look.Shroud, far, CoolerMiddle, hole, s.Half - 0.05, square: true, 1.68, 2.05, Look.On(Look.Shroud));
        s.Draft.Ring(body, far, CoolerMiddle, hole, hole + 0.06, square: false, 1.655, 1.7, ink, Draft.Fine);
        s.Draft.Arms(Look.Shroud, far, CoolerMiddle, hole * 0.3, hole + 0.02, 1.99, 2.05, Look.On(Look.Shroud), 3);
        AddCardFan(s, near, hole - 0.05, _model.Series == "RTX 40" ? 7 : 9);
        AddBlades(far, 1.72, CoolerMiddle, hole - 0.05, 0.2, _model.Series == "RTX 40" ? 7 : 9, _cardTurnB, _shroud, "gpu.0.temp", Tipped);
        Add(new Draft().Post(Look.Accent, far, CoolerMiddle, 0.18, 1.7, 1.72, Ink.None, sides: 20), _shroud, "gpu.0.temp", Tipped);
        AddRing(far, CoolerMiddle, hole, 1.65, _shroud, "gpu.0.temp", Tipped, _gpuRings);
        return block;
    }

    /// <summary>The RTX 50: a small board in the middle, and on either side of it a fan that blows straight through the card.</summary>
    private GeometryModel3D Through(Shell s)
    {
        double near = s.Left + s.Half + 0.06, far = s.Right - s.Half - 0.06, hole = s.Half - 0.1, floor = FinsFront + 0.16;
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        // Wide apart, so that one sees through them as the air goes.
        var block = AddFins(0.24, (s.Left + 0.25, -1.95), (Math.Max(1.2, far - s.Half), s.Right - 0.25));
        AddPlumbing(s.Left + 0.45, s.Right - 0.45, 5);
        foreach (double at in (double[])[near, far])
        {
            s.Draft.Ring(body, at, CoolerMiddle, hole, s.Half, square: true, FinsFront, s.High, ink);
            s.Draft.Ring(Look.Metal, at, CoolerMiddle, hole, hole + 0.04, square: false, s.High - 0.02, s.High + 0.02, Ink.Dark, Draft.Fine);
        }
        // Between the fans the face falls back in a shallow V, crossed by two ridges.
        double from = near + s.Half, to = far - s.Half, mid = (from + to) / 2, up = CoolerMiddle - s.Half, down = CoolerMiddle + s.Half;
        s.Draft.Plate(body, new(from, s.High, down), new(mid, floor, down), new(mid, floor, up), new(from, s.High, up));
        s.Draft.Plate(body, new(mid, floor, down), new(to, s.High, down), new(to, s.High, up), new(mid, floor, up));
        foreach (double z in (double[])[up, down])
        {
            s.Draft.Path(ink, Draft.Outline, new Point3D(from, s.High, z), new(mid, floor, z), new(to, s.High, z));
            s.Draft.Box(Look.Metal, s.Left, 2.05, z - 0.05, s.Right, FinsFront + 0.1, z + 0.05, Ink.Dark, Draft.Fine);
        }
        s.Draft.Line(new(mid, floor, down), new(mid, floor, up), ink, Draft.Fine);
        foreach (double z in (double[])[-1, 1])
        {
            double lift = 0.02, inner = z * 0.1, outer = z * (s.Half - 0.04);
            s.Draft.Path(ink, 0.05, new Point3D(from + 0.04, s.High + lift, CoolerMiddle + outer), new(mid, floor + lift, CoolerMiddle + inner), new(to - 0.04, s.High + lift, CoolerMiddle + outer));
        }
        foreach (double x in (double[])[s.Left, s.Right - 0.08]) s.Draft.Box(Look.Metal, x, 2.05, up, x + 0.08, FinsFront, down, Ink.Dark, Draft.Fine);
        AddCardFan(s, near, hole - 0.05, 7);
        AddCardFan(s, far, hole - 0.05, 7, mirrored: true);
        return block;
    }

    // --- the cards of others, and AMD's and Intel's ---

    /// <summary>Open fans in a row, one, two or three: what the board makers build for the models their chip's maker sells none of.</summary>
    private GeometryModel3D Open(Shell s)
    {
        int count = Math.Clamp(_model.Fans, 1, 3);
        double length = s.Right - s.Left, radius = Math.Min(s.Half - 0.1, (length - 0.3 - (count - 1) * 0.14) / count / 2 - 0.02), hole = radius - 0.02;
        double[] fans = count == 1 ? [(s.Left + s.Right) / 2] : [.. Enumerable.Range(0, count).Select(i => s.Left + 0.2 + radius + i * (length - 0.4 - 2 * radius) / (count - 1))];
        var body = Finish(_model.Finish);
        var ink = Look.On(body);
        var block = AddFins(0.195, (s.Left + 0.3, s.Right - 0.3));
        AddPlumbing(s.Left + 0.55, s.Right - 0.55);

        // One flat face, with a hole for each fan: squares round the holes and what is left between.
        double square = Math.Min(s.Half, count > 1 ? (fans[1] - fans[0]) / 2 : s.Half), at0 = s.Left;
        foreach (double at in fans)
        {
            s.Body(body, at0, at - square, s.High, Draft.Fine);
            s.Draft.Ring(body, at, CoolerMiddle, hole, square, square: true, FinsFront, s.High, Ink.None);
            if (square < s.Half)
                foreach (double z in (double[])[-1, 1]) s.Sheet(body, FinsFront, s.High, Ink.None, (at - square, z * square), (at - square, z * s.Half), (at + square, z * s.Half), (at + square, z * square));
            at0 = at + square;
        }
        s.Body(body, at0, s.Right, s.High, Draft.Fine);
        s.Draft.BoxLines(s.Left, FinsFront, CoolerMiddle - s.Half, s.Right, s.High, CoolerMiddle + s.Half, ink);
        // The look of each: what lies between the fans and along the edges.
        var trim = _model.Design switch { CardDesign.Banded => Look.Metal, CardDesign.Finned => Look.Slate, CardDesign.Quiet => Look.Coal, _ => Look.Metal };
        foreach (double at in fans) s.Draft.Ring(trim, at, CoolerMiddle, hole, hole + 0.05, square: false, s.High - 0.02, s.High + 0.025, Look.On(trim), Draft.Fine);
        double edge = s.Half - 0.04;
        switch (_model.Design)
        {
            case CardDesign.Banded:
                // Radeon RX 6000: a light frame above and below, and one line of colour.
                foreach (double z in (double[])[-1, 1]) s.Bar(Look.Metal, 0.11, s.High - 0.05, s.High + 0.04, (s.Left, z * edge), (s.Right, z * edge));
                for (int i = 1; i < fans.Length; i++)
                {
                    double x = (fans[i - 1] + fans[i]) / 2;
                    foreach (double z in (double[])[-1, 1]) s.Sheet(Look.Metal, s.High, s.High + 0.02, Ink.Dark, (x - 0.5, z * (edge - 0.06)), (x + 0.5, z * (edge - 0.06)), (x, z * 0.5));
                }
                s.Draft.Box(Look.Accent, s.Left, 2.24, CoolerMiddle - s.Half - 0.012, s.Right, 2.32, CoolerMiddle - s.Half, Ink.None);
                break;
            case CardDesign.Finned:
                // Radeon RX 7000: dark and angular, with three of the fins in colour.
                for (int i = 1; i < fans.Length; i++)
                {
                    double x = (fans[i - 1] + fans[i]) / 2;
                    foreach (double z in (double[])[-1, 1]) s.Sheet(Look.Slate, s.High, s.High + 0.03, Ink.Light, (x - 0.62, z * (s.Half - 0.03)), (x + 0.62, z * (s.Half - 0.03)), (x + 0.12, z * 0.42), (x - 0.12, z * 0.42));
                }
                for (int i = 0; i < 3; i++) s.Draft.Box(Look.Accent, s.Right - 1.5 + i * 0.16, 2.1, CoolerMiddle - s.Half - 0.02, s.Right - 1.43 + i * 0.16, 2.4, CoolerMiddle - s.Half + 0.04, Ink.None);
                break;
            case CardDesign.Quiet:
                // Intel's own: one unbroken black face, rounded off with a fine line.
                s.Draft.BoxLines(s.Left + 0.06, s.High, CoolerMiddle - edge + 0.03, s.Right - 0.06, s.High + 0.004, CoolerMiddle + edge - 0.03, ink, Draft.Fine);
                break;
            default:
                for (int i = 1; i < fans.Length; i++)
                {
                    double x = (fans[i - 1] + fans[i]) / 2;
                    foreach (double z in (double[])[-1, 1]) s.Sheet(Look.Slate, s.High, s.High + 0.03, Look.On(Look.Slate), (x - 0.45, z * (s.Half - 0.05)), (x + 0.45, z * (s.Half - 0.05)), (x, z * 0.5));
                }
                if (count == 1)
                    foreach (double side in (double[])[-1, 1])
                        foreach (double z in (double[])[-1, 1])
                        {
                            double x = side < 0 ? s.Left + 0.08 : s.Right - 0.08;
                            s.Sheet(Look.Slate, s.High, s.High + 0.03, Look.On(Look.Slate), (x, z * (s.Half - 0.08)), (x - side * 0.6, z * (s.Half - 0.08)), (x, z * 0.25));
                        }
                break;
        }
        AddSkirts(s, Look.Shroud);
        AddEndSockets(s);
        for (int i = 0; i < fans.Length; i++) AddCardFan(s, fans[i], hole - 0.05, count == 3 ? 9 : 11, i % 2 == 1);
        return block;
    }

    /// <summary>Radeon HD 7000: a glossy black case, scooped towards the fan, with a band of colour along each edge.</summary>
    private static void StripedFace(Shell s, double near, double far)
    {
        double up = s.Half - 0.12;
        s.Sheet(Look.Coal, 0.06, (near, -up + 0.22), (near, up - 0.22), (far - 0.7, up - 0.22), (far, 0.3), (far, -0.3), (far - 0.7, -up + 0.22));
        foreach (double z in (double[])[-1, 1])
        {
            s.Bar(Look.Accent, 0.09, s.Floor, s.Floor + 0.09, (near, z * (up - 0.06)), (far - 0.62, z * (up - 0.06)), Ink.None);
            s.Bar(Look.Accent, 0.09, s.Floor, s.Floor + 0.09, (far - 0.66, z * (up - 0.05)), (far, z * 0.42), Ink.None);
        }
        for (int i = 0; i < 3; i++) s.Draft.Box(Look.Slate, near + 0.2, s.Floor + 0.06, CoolerMiddle - 0.3 + i * 0.26, far - 0.75, s.Floor + 0.075, CoolerMiddle - 0.22 + i * 0.26, Ink.None);
    }

    /// <summary>Radeon R9 200: a black case cut into blocks by deep channels, the two that cross it in colour.</summary>
    private static void ChiselledFace(Shell s, double near, double far)
    {
        double up = s.Half - 0.1, third = (far - near) / 3;
        for (int i = 0; i < 3; i++)
        {
            double a = near + i * third + (i > 0 ? 0.1 : 0), b = near + (i + 1) * third - (i < 2 ? 0.1 : 0);
            s.Sheet(Look.Shroud, 0.08, (a, -up), (a + (i > 0 ? 0.14 : 0), -0.1), (b + (i < 2 ? 0.14 : 0), -0.1), (b, -up));
            s.Sheet(Look.Shroud, 0.08, (a + (i > 0 ? 0.14 : 0), 0.1), (a, up), (b, up), (b + (i < 2 ? 0.14 : 0), 0.1));
            if (i == 0) continue;
            double x = near + i * third;
            s.Bar(Look.Accent, 0.09, s.Floor, s.Floor + 0.03, (x, -up), (x + 0.14, 0), Ink.None);
            s.Bar(Look.Accent, 0.09, s.Floor, s.Floor + 0.03, (x + 0.14, 0), (x, up), Ink.None);
        }
    }

    /// <summary>Radeon RX 400 to Vega: a plain black case covered in a grid of small dimples.</summary>
    private static void DimpledFace(Shell s, double near, double far)
    {
        const double Pitch = 0.16;
        for (double x = near + 0.08; x < far; x += Pitch)
            for (double z = -s.Half + 0.18; z < s.Half - 0.12; z += Pitch)
                s.Draft.Box(Look.Gunmetal, x, s.Floor, CoolerMiddle + z, x + 0.07, s.Floor + 0.008, CoolerMiddle + z + 0.07, Ink.None);
        s.Draft.Box(Look.Accent, s.Right - 0.3, s.High, CoolerMiddle - s.Half, s.Right, s.High + 0.03, CoolerMiddle - s.Half + 0.3, Ink.None);
    }

    /// <summary>Radeon RX 5000: a grey case grooved from end to end, with a dent in the grooves.</summary>
    private static void GroovedFace(Shell s, double near, double far)
    {
        double dent = near + (far - near) * 0.55;
        for (int i = 0; i < 9; i++)
        {
            double z = -0.84 + i * 0.21, push = 0.16 * (1 - Math.Abs(i - 1.5) / 6);
            double[] x = [near, dent - 0.5, dent, dent + 0.5, far];
            double[] to = [z, z, z + push, z, z];
            for (int n = 1; n < x.Length; n++) s.Bar(Look.Metal, 0.06, s.Floor, s.Floor + 0.05, (x[n - 1], to[n - 1]), (x[n], to[n]), Ink.None);
        }
        s.Bar(Look.Accent, 0.05, s.Floor, s.Floor + 0.06, (near, s.Half - 0.09), (far, s.Half - 0.09), Ink.None);
    }

    // --- laptops ---

    /// <summary>What a laptop has instead: a plate on the chip, flat pipes to one side, and a thin fan blowing through a comb of fins.</summary>
    private GeometryModel3D BuildLaptopCooler()
    {
        const double Fan = 2.65;
        double high = _plan.High, right = _plan.End;
        var ink = Look.On(Look.Shroud);
        var block = AddFins(0.09, (right - 0.5, right - 0.05));
        var pipes = new Draft();
        pipes.Box(Look.Copper, -1.1, 0.72, 2.08, 0.3, 2.02, 2.16);
        pipes.Box(Look.Metal, -1.85, 0.4, 2.1, 1.1, 2.3, 2.14, Ink.Dark, Draft.Fine);
        foreach (double y in (double[])[0.95, 1.35, 1.75])
            pipes.Pipe(Look.Copper, 0.09, [new(-1.0, y, 2.24), new(0.6, y, 2.24), new(1.4, 1.35 + (y - 1.35) * 0.4 + 0.72, 2.24), new(right - 0.1, 1.35 + (y - 1.35) * 0.4 + 0.72, 2.24)]);
        foreach (var (x, y) in ((double, double)[])[(-1.7, 0.5), (0.95, 0.5), (-1.7, 2.2), (0.95, 2.2)]) pipes.Box(Look.Metal, x - 0.07, y - 0.07, 2.0, x + 0.07, y + 0.07, 2.2, Ink.Dark, Draft.Fine);
        Add(pipes, _shroud, "gpu.0.temp");
        var house = new Draft();
        house.Ring(Look.Shroud, Fan, CoolerMiddle, 0.72, 0.98, square: true, 2.0, high - 0.12, ink);
        house.Arms(Look.Shroud, Fan, CoolerMiddle, 0.26, 0.74, 2.0, 2.04, ink, 3);
        Add(house, _shroud, "gpu.0.util", Tipped);
        AddBlades(Fan, 2.06, CoolerMiddle, 0.69, 0.16, 27, _cardTurnA, _shroud, "gpu.0.temp", Tipped);
        AddRing(Fan, CoolerMiddle, 0.72, high - 0.12, _shroud, "gpu.0.temp", Tipped, _gpuRings);
        return block;
    }
}
