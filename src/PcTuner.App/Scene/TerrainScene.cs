using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>
/// The last minute of every processor thread as a landscape: time runs left to right, threads front to back,
/// and height and colour are how busy each was. A flat graph of the total hides which threads did the work;
/// here one pegged thread is a ridge and a burst on all of them is a wall.
///
/// Once a second the newest readings join at the right-hand edge and the surface slides one step to the left
/// to make room, then rests.
/// </summary>
public sealed class TerrainScene : SceneHost
{
    private const int Columns = 60;      // seconds kept
    private new const double Width = 7.2, Height = 1.7;
    private const double Depth = 3.6;

    private readonly Queue<double[]> _history = new();
    private readonly MeshGeometry3D _mesh = new();
    private readonly TranslateTransform3D _slide = new();
    private int _rows, _columns;

    public TerrainScene() : base(eye: new Point3D(0, 4.6, 11), target: new Point3D(0, 0.75, 0), frame: new System.Windows.Size(8.6, 3.5))
    {
        // Colour is looked up by height: the texture coordinate of each corner is its load, and the brush
        // maps load to colour. WPF stretches a brush over whatever range of coordinates a mesh uses, so two
        // extra corners (see Rebuild) always carry 0 and 1, pinning the ends of the gradient to 0 and 100%
        // whatever the current readings happen to span.
        var heat = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        foreach (double load in (double[])[0, 0.25, 0.5, 0.78, 1]) heat.GradientStops.Add(new GradientStop(Look.Heat(load), load));
        heat.Freeze();
        var glow = heat.Clone();
        glow.Opacity = 0.45;
        glow.Freeze();

        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(heat));
        material.Children.Add(new EmissiveMaterial(glow));
        material.Freeze();

        Add(Meshes.Box(Width + 0.5, 0.04, Depth + 0.5), Meshes.Lit(Look.Well, 0.9),
            new TranslateTransform3D(0, -0.05, 0));
        Models.Add(new GeometryModel3D(_mesh, material) { BackMaterial = material, Transform = _slide });
    }

    /// <summary>Whether anything has been recorded yet.</summary>
    public bool HasData => _history.Count > 1;

    /// <summary>Records a sample. Called for every sample, shown or not, so the minute is complete when the view opens.</summary>
    public void Push(double[] cores)
    {
        if (cores.Length == 0) return;
        _history.Enqueue(cores);
        while (_history.Count > Columns) _history.Dequeue();
        if (!IsVisible) return;

        Rebuild();
        // The surface was just redrawn one step further left; start it a step to the right and let it glide home.
        double step = Width / (Columns - 1);
        if (Motion.Active && Motion.Profile.Travel && _history.Count > 2) _slide.Jump(TranslateTransform3D.OffsetXProperty, step);
        _slide.Animate(TranslateTransform3D.OffsetXProperty, 0, Motion.Base, Motion.Move, kind: MotionKind.Effect);
    }

    /// <summary>Draws what has been recorded. Called when the view opens.</summary>
    public void Rebuild()
    {
        var samples = _history.ToArray();
        if (samples.Length < 2) return;
        int rows = samples.Max(s => s.Length);

        // Only what has been recorded is drawn, against the right-hand edge where the newest sample sits;
        // until a minute has passed the left of the floor is simply bare.
        int columns = samples.Length;
        var positions = new Point3DCollection(columns * rows + 2);
        var coordinates = new PointCollection(columns * rows + 2);
        for (int column = 0; column < columns; column++)
        {
            double[] sample = samples[column];
            double x = Width / 2 - Width * (columns - 1 - column) / (Columns - 1);
            for (int row = 0; row < rows; row++)
            {
                double load = row < sample.Length ? Math.Clamp(sample[row], 0, 100) / 100 : 0;
                double z = rows == 1 ? 0 : -Depth / 2 + Depth * row / (rows - 1);
                positions.Add(new Point3D(x, 0.02 + load * Height, z));
                coordinates.Add(new Point(load, 0.5));
            }
        }
        // Two corners no triangle uses, there only to pin the colour scale (see the constructor).
        positions.Add(new Point3D(0, 0, 0));
        coordinates.Add(new Point(0, 0));
        positions.Add(new Point3D(0, 0, 0));
        coordinates.Add(new Point(1, 1));

        _mesh.Positions = positions;
        _mesh.TextureCoordinates = coordinates;
        if (rows != _rows || columns != _columns)
        {
            (_rows, _columns) = (rows, columns);
            var triangles = new Int32Collection((columns - 1) * (rows - 1) * 6);
            for (int column = 0; column < columns - 1; column++)
            {
                for (int row = 0; row < rows - 1; row++)
                {
                    int a = column * rows + row, b = a + rows;
                    triangles.Add(a); triangles.Add(a + 1); triangles.Add(b);
                    triangles.Add(a + 1); triangles.Add(b + 1); triangles.Add(b);
                }
            }
            _mesh.TriangleIndices = triangles;
        }
    }
}
