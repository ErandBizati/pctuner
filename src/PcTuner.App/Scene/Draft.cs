using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>The line a solid is drawn with: dark on light parts, light on dark ones.</summary>
public enum Ink { None, Dark, Light }

/// <summary>
/// Draws one rigid part of the exploded view: flat-coloured solids with their edges inked in.
///
/// WPF has no lines in 3D, so an edge is a thin square rod laid along it; seen without perspective, as this
/// drawing is, a rod is the same width everywhere and reads as a pen line. However many solids go in, what
/// comes out is one mesh per colour and one per ink, because WPF pays for each model it draws and hardly at
/// all for triangles.
/// </summary>
public sealed class Draft
{
    /// <summary>Line weights, in scene units: the outline of a part, and the detail on it.</summary>
    public const double Outline = 0.034, Fine = 0.018;

    /// <summary>How heavy the pen is against those weights: the user's choice, read as lines are drawn.</summary>
    public static double Pen { get; set; } = 1;

    private sealed class Builder
    {
        public readonly List<Point3D> Points = [];
        public readonly List<Vector3D> Normals = [];
        public readonly List<int> Corners = [];

        public MeshGeometry3D Mesh()
        {
            var mesh = new MeshGeometry3D { Positions = new Point3DCollection(Points), Normals = new Vector3DCollection(Normals), TriangleIndices = new Int32Collection(Corners) };
            mesh.Freeze();
            return mesh;
        }

        /// <summary>A flat four-cornered face. Corners run anticlockwise seen from the side that is drawn.</summary>
        public void Quad(Point3D a, Point3D b, Point3D c, Point3D d, Vector3D? normal = null)
        {
            var n = normal ?? Facing(a, b, c, d);
            int i = Points.Count;
            Points.Add(a); Points.Add(b); Points.Add(c); Points.Add(d);
            for (int k = 0; k < 4; k++) Normals.Add(n);
            Corners.Add(i); Corners.Add(i + 1); Corners.Add(i + 2);
            Corners.Add(i); Corners.Add(i + 2); Corners.Add(i + 3);
        }

        public void Triangle(Point3D a, Point3D b, Point3D c, Vector3D normal)
        {
            int i = Points.Count;
            Points.Add(a); Points.Add(b); Points.Add(c);
            for (int k = 0; k < 3; k++) Normals.Add(normal);
            Corners.Add(i); Corners.Add(i + 1); Corners.Add(i + 2);
        }

        private static Vector3D Facing(Point3D a, Point3D b, Point3D c, Point3D d)
        {
            var n = Vector3D.CrossProduct(c - a, d - b);
            if (n.LengthSquared > 0) n.Normalize();
            return n;
        }
    }

    private static readonly Vector3D Up = new(0, 1, 0);

    private readonly Dictionary<Material, Builder> _fills = [];
    private readonly Builder _dark = new(), _light = new();

    /// <summary>The finished solids, one mesh per material, in the order the materials were first used.</summary>
    public IEnumerable<(Material Material, MeshGeometry3D Mesh)> Fills => _fills.Select(f => (f.Key, f.Value.Mesh()));
    /// <summary>The solids of a draft made in a single material, or null when there are none.</summary>
    public MeshGeometry3D? Solid => _fills.Count > 0 ? _fills.First().Value.Mesh() : null;
    public MeshGeometry3D? DarkLines => _dark.Points.Count > 0 ? _dark.Mesh() : null;
    public MeshGeometry3D? LightLines => _light.Points.Count > 0 ? _light.Mesh() : null;

    private Builder Fill(Material material)
    {
        if (!_fills.TryGetValue(material, out var fill)) _fills[material] = fill = new Builder();
        return fill;
    }

    // --- solids ---

    /// <summary>A box between two opposite corners.</summary>
    public Draft Box(Material material, double x0, double y0, double z0, double x1, double y1, double z1, Ink ink = Ink.Dark, double weight = Outline)
    {
        var f = Fill(material);
        Point3D a = new(x0, y0, z1), b = new(x1, y0, z1), c = new(x1, y1, z1), d = new(x0, y1, z1);
        Point3D e = new(x0, y0, z0), g = new(x1, y0, z0), h = new(x1, y1, z0), i = new(x0, y1, z0);
        f.Quad(a, b, c, d);
        f.Quad(g, e, i, h);
        f.Quad(e, a, d, i);
        f.Quad(b, g, h, c);
        f.Quad(d, c, h, i);
        f.Quad(e, g, b, a);
        if (ink != Ink.None) BoxLines(x0, y0, z0, x1, y1, z1, ink, weight);
        return this;
    }

    /// <summary>The twelve edges of a box, without its faces.</summary>
    public Draft BoxLines(double x0, double y0, double z0, double x1, double y1, double z1, Ink ink, double weight = Outline)
    {
        foreach (double y in (double[])[y0, y1])
        {
            Line(new(x0, y, z0), new(x1, y, z0), ink, weight);
            Line(new(x0, y, z1), new(x1, y, z1), ink, weight);
            Line(new(x0, y, z0), new(x0, y, z1), ink, weight);
            Line(new(x1, y, z0), new(x1, y, z1), ink, weight);
        }
        foreach (double x in (double[])[x0, x1])
            foreach (double z in (double[])[z0, z1])
                Line(new(x, y0, z), new(x, y1, z), ink, weight);
        return this;
    }

    /// <summary>A box standing on a middle point, given by its size.</summary>
    public Draft Block(Material material, double x, double y, double z, double width, double height, double depth, Ink ink = Ink.Dark, double weight = Outline) =>
        Box(material, x - width / 2, y, z - depth / 2, x + width / 2, y + height, z + depth / 2, ink, weight);

    /// <summary>A flat plate with its corners cut off, lying level: boards and lids.</summary>
    public Draft Slab(Material material, double x0, double z0, double x1, double z1, double y0, double y1, double cut, Ink ink = Ink.Dark, double weight = Outline)
    {
        Point[] outline =
        [
            new(x0 + cut, z0), new(x0, z0 + cut), new(x0, z1 - cut), new(x0 + cut, z1),
            new(x1 - cut, z1), new(x1, z1 - cut), new(x1, z0 + cut), new(x1 - cut, z0),
        ];
        return Prism(material, outline, y0, y1, ink, weight);
    }

    /// <summary>A level prism over an outline that bulges everywhere, its corners given anticlockwise seen from above.</summary>
    public Draft Prism(Material material, Point[] outline, double y0, double y1, Ink ink, double weight = Outline, bool uprights = true)
    {
        var f = Fill(material);
        int n = outline.Length;
        Point3D At(int i, double y) => new(outline[i % n].X, y, outline[i % n].Y);
        for (int i = 0; i < n; i++)
        {
            f.Quad(At(i, y0), At(i + 1, y0), At(i + 1, y1), At(i, y1));
            if (i is > 0 && i < n - 1)
            {
                f.Triangle(At(0, y1), At(i, y1), At(i + 1, y1), Up);
                f.Triangle(At(0, y0), At(i + 1, y0), At(i, y0), -Up);
            }
            if (ink == Ink.None) continue;
            Line(At(i, y1), At(i + 1, y1), ink, weight);
            Line(At(i, y0), At(i + 1, y0), ink, weight);
            if (uprights) Line(At(i, y0), At(i, y1), ink, weight);
        }
        return this;
    }

    /// <summary>A level prism over an outline with notches in it, all of which can be seen from the middle. Corners as for <see cref="Prism"/>.</summary>
    public Draft Notched(Material material, Point middle, Point[] outline, double y0, double y1, Ink ink, double weight = Outline)
    {
        var f = Fill(material);
        Point3D At(Point p, double y) => new(p.X, y, p.Y);
        for (int i = 0; i < outline.Length; i++)
        {
            Point a = outline[i], b = outline[(i + 1) % outline.Length];
            f.Quad(At(a, y0), At(b, y0), At(b, y1), At(a, y1));
            f.Triangle(At(middle, y1), At(a, y1), At(b, y1), Up);
            f.Triangle(At(middle, y0), At(b, y0), At(a, y0), -Up);
            if (ink == Ink.None) continue;
            Line(At(a, y1), At(b, y1), ink, weight);
            Line(At(a, y0), At(b, y0), ink, weight);
            Line(At(a, y0), At(a, y1), ink, weight);
        }
        return this;
    }

    /// <summary>An upright cylinder, flat-sided so that it shades in steps like everything else here.</summary>
    public Draft Post(Material material, double x, double z, double radius, double y0, double y1, Ink ink = Ink.Dark, double weight = Fine, int sides = 24) =>
        Prism(material, Circle(x, z, radius, sides), y0, y1, ink, weight, uprights: false);

    /// <summary>A level ring: a plate with a round hole in it, its outside square (half-width given) or round.</summary>
    public Draft Ring(Material material, double x, double z, double hole, double outside, bool square, double y0, double y1, Ink ink, double weight = Outline, int sides = 32)
    {
        var f = Fill(material);
        Point Out(double angle)
        {
            double c = Math.Cos(angle), s = -Math.Sin(angle);
            double reach = square ? outside / Math.Max(Math.Abs(c), Math.Abs(s)) : outside;
            return new(x + reach * c, z + reach * s);
        }
        Point In(double angle) => new(x + hole * Math.Cos(angle), z - hole * Math.Sin(angle));
        Point3D Lift(Point p, double y) => new(p.X, y, p.Y);
        for (int i = 0; i < sides; i++)
        {
            // Starting an eighth of a turn in puts a joint exactly on each corner of a square outside.
            double a = 2 * Math.PI * i / sides + Math.PI / 4, b = 2 * Math.PI * (i + 1) / sides + Math.PI / 4;
            Point oa = Out(a), ob = Out(b), ia = In(a), ib = In(b);
            f.Quad(Lift(ia, y1), Lift(oa, y1), Lift(ob, y1), Lift(ib, y1));
            f.Quad(Lift(ib, y0), Lift(ob, y0), Lift(oa, y0), Lift(ia, y0));
            f.Quad(Lift(oa, y0), Lift(ob, y0), Lift(ob, y1), Lift(oa, y1));
            f.Quad(Lift(ib, y0), Lift(ia, y0), Lift(ia, y1), Lift(ib, y1));
            if (ink == Ink.None) continue;
            foreach (double y in (double[])[y0, y1])
            {
                Line(Lift(oa, y), Lift(ob, y), ink, weight);
                Line(Lift(ia, y), Lift(ib, y), ink, Fine);
            }
            if (square && i % (sides / 4) == 0) Line(Lift(oa, y0), Lift(oa, y1), ink, weight);
        }
        return this;
    }

    /// <summary>The blades and hub of a fan, lying level around a middle point.</summary>
    public Draft Blades(Material blades, Material hub, double x, double y, double z, double radius, double height, int count = 9, Ink ink = Ink.Dark)
    {
        var f = Fill(blades);
        double inner = radius * 0.34;
        const int Steps = 5;
        for (int blade = 0; blade < count; blade++)
        {
            double start = 2 * Math.PI * blade / count, width = 2 * Math.PI / count * 0.74;
            Point3D At(int step, bool front)
            {
                double t = step / (double)Steps, r = inner + (radius - inner) * t;
                // Each blade sweeps back as it goes out, and its front edge stands higher than its back one.
                double angle = start + 0.62 * t * t + (front ? width : 0) * (0.72 + 0.28 * t);
                return new(x + r * Math.Cos(angle), y + (front ? height : 0.02), z - r * Math.Sin(angle));
            }
            for (int s = 0; s < Steps; s++)
            {
                Point3D a = At(s, false), b = At(s + 1, false), c = At(s + 1, true), d = At(s, true);
                f.Quad(a, b, c, d);
                f.Quad(d, c, b, a);
                Line(a, b, ink, Fine);
                Line(d, c, ink, Fine);
            }
            Line(At(Steps, false), At(Steps, true), ink, Fine);
        }
        return Post(hub, x, z, inner, y, y + height * 1.15, ink);
    }

    /// <summary>An upright four-sided face between two opposite corners, given the way round that is drawn.</summary>
    public Draft Plate(Material material, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        Fill(material).Quad(a, b, c, d);
        return this;
    }

    /// <summary>
    /// A round pipe through several points, bent smoothly: hoses and heat pipes. Shaded as a round thing in
    /// steps, so it needs no ink along it; its ends are open, being always inside something.
    /// </summary>
    public Draft Pipe(Material material, double radius, IReadOnlyList<Point3D> points, int sides = 8)
    {
        var f = Fill(material);
        Vector3D side = default;
        Point3D[]? last = null;
        for (int i = 0; i < points.Count; i++)
        {
            var along = points[Math.Min(i + 1, points.Count - 1)] - points[Math.Max(i - 1, 0)];
            if (along.LengthSquared < 1e-12) continue;
            along.Normalize();
            // The side is carried along the pipe, or it would twist where the pipe turns upright.
            if (last is null) side = Vector3D.CrossProduct(along, Math.Abs(along.Y) > 0.9 ? new Vector3D(1, 0, 0) : Up);
            else side -= along * Vector3D.DotProduct(side, along);
            if (side.LengthSquared < 1e-12) side = Vector3D.CrossProduct(along, new Vector3D(0.3, 0.2, 0.9));
            side.Normalize();
            var over = Vector3D.CrossProduct(along, side);
            var ring = new Point3D[sides];
            for (int k = 0; k < sides; k++)
            {
                double angle = 2 * Math.PI * k / sides;
                ring[k] = points[i] + (side * Math.Cos(angle) + over * Math.Sin(angle)) * radius;
            }
            if (last is not null)
                for (int k = 0; k < sides; k++) f.Quad(last[k], last[(k + 1) % sides], ring[(k + 1) % sides], ring[k]);
            last = ring;
        }
        return this;
    }

    /// <summary>Points along a smooth curve that leaves one end in one direction and arrives at the other in another.</summary>
    public static Point3D[] Bend(Point3D from, Vector3D leaving, Point3D to, Vector3D arriving, int steps = 18)
    {
        Point3D a = from + leaving, b = to - arriving;
        var points = new Point3D[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            double t = i / (double)steps, u = 1 - t;
            double p = u * u * u, q = 3 * u * u * t, r = 3 * u * t * t, s = t * t * t;
            points[i] = new(from.X * p + a.X * q + b.X * r + to.X * s, from.Y * p + a.Y * q + b.Y * r + to.Y * s, from.Z * p + a.Z * q + b.Z * r + to.Z * s);
        }
        return points;
    }

    /// <summary>The fixed half of a fan: the motor's cup and the arms that hold it, on the side the air leaves by.</summary>
    public Draft Arms(Material material, double x, double z, double hub, double reach, double y0, double y1, Ink ink, int count = 4)
    {
        Post(material, x, z, hub, y0, y1, ink, sides: 20);
        for (int i = 0; i < count; i++)
        {
            double a = 2 * Math.PI * i / count + 0.4, b = a + 0.3;
            Wire(material, (y1 - y0) * 0.9, new(x + hub * 0.9 * Math.Cos(a), (y0 + y1) / 2, z - hub * 0.9 * Math.Sin(a)), new(x + reach * Math.Cos(b), (y0 + y1) / 2, z - reach * Math.Sin(b)));
        }
        return this;
    }

    // --- lines ---

    public Draft Line(Point3D from, Point3D to, Ink ink, double weight = Fine)
    {
        Rod(ink == Ink.Light ? _light : _dark, from, to, weight);
        return this;
    }

    /// <summary>A line through several points.</summary>
    public Draft Path(Ink ink, double weight, params Point3D[] points)
    {
        for (int i = 1; i < points.Length; i++) Line(points[i - 1], points[i], ink, weight);
        return this;
    }

    /// <summary>A coloured strip through several points: a wire, or a track.</summary>
    public Draft Wire(Material material, double weight, params Point3D[] points)
    {
        for (int i = 1; i < points.Length; i++) Rod(Fill(material), points[i - 1], points[i], weight);
        return this;
    }

    /// <summary>A centre line, the long-short-long line that joins a part to the place it came from.</summary>
    public Draft Centre(Point3D from, Point3D to, Ink ink = Ink.Light, double weight = Fine)
    {
        const double Long = 0.34, Gap = 0.09, Short = 0.07;
        var along = to - from;
        double length = along.Length;
        if (length < 1e-6) return this;
        along /= length;
        for (double at = 0; at < length; at += Long + Gap + Short + Gap)
        {
            Line(from + along * at, from + along * Math.Min(length, at + Long), ink, weight);
            double dot = at + Long + Gap;
            if (dot < length) Line(from + along * dot, from + along * Math.Min(length, dot + Short), ink, weight);
        }
        return this;
    }

    /// <summary>A circle lying level.</summary>
    public Draft Loop(double x, double y, double z, double radius, Ink ink, double weight = Fine, int sides = 28)
    {
        var points = Circle(x, z, radius, sides);
        for (int i = 0; i < sides; i++)
        {
            Point a = points[i], b = points[(i + 1) % sides];
            Line(new(a.X, y, a.Y), new(b.X, y, b.Y), ink, weight);
        }
        return this;
    }

    private static Point[] Circle(double x, double z, double radius, int sides)
    {
        var points = new Point[sides];
        for (int i = 0; i < sides; i++)
        {
            double angle = 2 * Math.PI * i / sides;
            points[i] = new(x + radius * Math.Cos(angle), z - radius * Math.Sin(angle));
        }
        return points;
    }

    private void Rod(Builder into, Point3D from, Point3D to, double weight)
    {
        var along = to - from;
        double length = along.Length;
        if (length < 1e-9) return;
        along /= length;
        var side = Vector3D.CrossProduct(along, Math.Abs(along.Y) > 0.9 ? new Vector3D(1, 0, 0) : Up);
        side.Normalize();
        var over = Vector3D.CrossProduct(side, along);
        double h = weight / 2;
        if (ReferenceEquals(into, _dark) || ReferenceEquals(into, _light)) h *= Pen;
        // Half a width longer at each end, so two lines meeting at a corner close it.
        Point3D a = from - along * h, b = to + along * h;
        Vector3D s = side * h, o = over * h;
        // Every face but the under one is lit as if it faced up, and the light from below is as strong as the
        // one from above: a line has one colour, whichever way it runs and from wherever it is seen.
        into.Quad(a + s + o, b + s + o, b - s + o, a - s + o, Up);
        into.Quad(a - s - o, b - s - o, b + s - o, a + s - o, -Up);
        into.Quad(a + s - o, b + s - o, b + s + o, a + s + o, Up);
        into.Quad(a - s + o, b - s + o, b - s - o, a - s - o, Up);
    }
}
