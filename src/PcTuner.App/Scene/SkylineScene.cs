using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace PcTuner.App.Scene;

/// <summary>One row of the skyline: a label for the legend, a colour, and one value per column.</summary>
public sealed record SkylineRow(string Key, Color Color, IReadOnlyList<double> Values);

/// <summary>
/// A block of columns: one row per program, one column per day, each column as tall as what was recorded.
/// It shows at once what a table of counts hides: whether something happens every day or happened once, and
/// whether several programs act up on the same days.
///
/// Columns rise from the floor when the view opens or the figures change, the back rows a moment after the
/// front, and then stand still.
/// </summary>
public sealed class SkylineScene : SceneHost
{
    private new const double Width = 7.4, MaxHeight = 1.8;
    private const double RowDepth = 0.5;

    private static readonly MeshGeometry3D Column = Meshes.Box(1, 1, 1);
    private readonly List<GeometryModel3D> _columns = [];
    private readonly Dictionary<(string Key, int Column), ScaleTransform3D> _heights = [];
    private string _layout = "";

    public SkylineScene() : base(eye: new Point3D(0, 5.2, 11.5), target: new Point3D(0, 0.9, 0), frame: new System.Windows.Size(9.2, 4.6))
    {
        _floor = Add(Meshes.Box(Width + 0.6, 0.04, 5), Floor(Look.Well), new TranslateTransform3D(0, -0.05, 0));
    }

    private readonly GeometryModel3D _floor;

    // The lights are set for a dark floor; a light one under them would burn out or take their tint, so it shows its own colour.
    private static Material Floor(Color color) => Theme.Current.Dark ? Meshes.Lit(color, 0.85) : Plain(color);

    private static Material Plain(Color color)
    {
        var group = new MaterialGroup { Children = { new DiffuseMaterial(Brushes.Black), new EmissiveMaterial(new SolidColorBrush(color)) } };
        group.Freeze();
        return group;
    }

    /// <summary>Takes the colours of the theme in use. The columns follow when they are next shown.</summary>
    public void Repaint()
    {
        _floor.Material = Floor(Look.Well);
        _layout = "";
    }

    public void Show(IReadOnlyList<SkylineRow> rows)
    {
        int columns = rows.Count > 0 ? rows.Max(r => r.Values.Count) : 0;
        string layout = $"{columns}|{string.Join('|', rows.Select(r => r.Key + r.Color))}";
        double tallest = Math.Max(1, rows.Count > 0 ? rows.Max(r => r.Values.Count > 0 ? r.Values.Max() : 0) : 0);

        // The models are rebuilt only when the rows themselves change; a new count just changes a height.
        if (layout != _layout)
        {
            _layout = layout;
            foreach (var model in _columns) Models.Remove(model);
            _columns.Clear();
            _heights.Clear();

            double cell = columns > 0 ? Width / columns : 1;
            for (int r = 0; r < rows.Count; r++)
            {
                var lit = Meshes.Lit(rows[r].Color, 0.3);
                var empty = Floor(Look.Edge);
                // The first row is nearest the viewer.
                double z = (rows.Count - 1) * RowDepth / 2 - r * RowDepth;
                for (int c = 0; c < columns; c++)
                {
                    double value = c < rows[r].Values.Count ? rows[r].Values[c] : 0;
                    var height = new ScaleTransform3D(cell * 0.72, 0.012, RowDepth * 0.62);
                    var place = new Transform3DGroup();
                    place.Children.Add(height);
                    place.Children.Add(new TranslateTransform3D(-Width / 2 + cell * (c + 0.5), 0, z));
                    var model = new GeometryModel3D(Column, value > 0 ? lit : empty) { Transform = place };
                    Models.Add(model);
                    _columns.Add(model);
                    _heights[(rows[r].Key, c)] = height;
                }
            }
        }

        for (int r = 0; r < rows.Count; r++)
        {
            for (int c = 0; c < rows[r].Values.Count; c++)
            {
                if (!_heights.TryGetValue((rows[r].Key, c), out var height)) continue;
                double value = rows[r].Values[c];
                // A day with nothing is a tile on the floor, so the grid stays readable; one occurrence is
                // already a visible column, however tall the tallest is.
                double to = value <= 0 ? 0.012 : Math.Max(0.12, MaxHeight * value / tallest);
                height.Animate(ScaleTransform3D.ScaleYProperty, to, Motion.Slow, Motion.Arrive,
                    delay: TimeSpan.FromTicks(Motion.Stagger.Ticks * r * 2), kind: MotionKind.Effect);
            }
        }
    }
}
