using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The few solid shapes the 3D scenes are built from. Each face has its own corners, so faces are lit flat
/// and edges stay crisp; curved shapes share corners so they shade smoothly. Everything returned is frozen:
/// one mesh is shared by every model that uses it, and only transforms change from sample to sample.
/// </summary>
public static class Meshes
{
    /// <summary>A box standing on the ground plane: its base is at y = 0, so scaling Y grows it upward.</summary>
    public static MeshGeometry3D Box(double width, double height, double depth)
    {
        double x = width / 2, z = depth / 2;
        var mesh = new MeshGeometry3D();
        Point3D a = new(-x, 0, z), b = new(x, 0, z), c = new(x, height, z), d = new(-x, height, z);
        Point3D e = new(-x, 0, -z), f = new(x, 0, -z), g = new(x, height, -z), h = new(-x, height, -z);
        Quad(mesh, a, b, c, d); // front
        Quad(mesh, f, e, h, g); // back
        Quad(mesh, e, a, d, h); // left
        Quad(mesh, b, f, g, c); // right
        Quad(mesh, d, c, g, h); // top
        Quad(mesh, e, f, b, a); // bottom
        mesh.Freeze();
        return mesh;
    }

    /// <summary>A surface that both lights catch and that glows a little by itself, so it reads on a dark floor.</summary>
    public static Material Lit(Color color, double glow = 0.35)
    {
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(Solid(color)));
        if (glow > 0) group.Children.Add(new EmissiveMaterial(Solid(Scale(color, glow))));
        group.Freeze();
        return group;
    }

    /// <summary>A surface that only glows: for halos, which are see-through and must not darken what is behind them.</summary>
    public static Material Glow(Color color, double opacity)
    {
        var brush = new SolidColorBrush(color) { Opacity = opacity };
        brush.Freeze();
        var group = new MaterialGroup();
        group.Children.Add(new DiffuseMaterial(Brushes.Transparent));
        group.Children.Add(new EmissiveMaterial(brush));
        group.Freeze();
        return group;
    }

    public static Color Mix(Color from, Color to, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb(
            (byte)(from.R + (to.R - from.R) * t), (byte)(from.G + (to.G - from.G) * t), (byte)(from.B + (to.B - from.B) * t));
    }

    private static Color Scale(Color c, double by) =>
        Color.FromRgb((byte)(c.R * by), (byte)(c.G * by), (byte)(c.B * by));

    private static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    // Corners are given anticlockwise as seen from outside, which is the side WPF draws.
    private static void Quad(MeshGeometry3D mesh, Point3D a, Point3D b, Point3D c, Point3D d)
    {
        int i = mesh.Positions.Count;
        var normal = Vector3D.CrossProduct(b - a, d - a);
        normal.Normalize();
        foreach (var p in (Point3D[])[a, b, c, d])
        {
            mesh.Positions.Add(p);
            mesh.Normals.Add(normal);
        }
        Triangle(mesh, i, i + 1, i + 2);
        Triangle(mesh, i, i + 2, i + 3);
    }

    private static void Triangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }
}

/// <summary>
/// A number that can be animated under the dashboard's motion rules and tells its owner each time it moves.
/// The 3D scenes use it for anything that is not a transform: how many pieces of a gauge are lit, for one.
/// </summary>
public sealed class Dial : Animatable
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(Dial), new PropertyMetadata(0.0, (d, e) => ((Dial)d).Moved?.Invoke((double)e.NewValue)));

    /// <summary>Called with the value on screen each time it changes, including every frame of a glide.</summary>
    public Action<double>? Moved { get; set; }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new Dial();
}
