using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PcTuner.App.Scene;
using PcTuner.Core.Metrics;

namespace PcTuner.App.Controls;

/// <summary>
/// Any recorded metrics on one time axis, for comparing them. Series that share a unit share a scale, so two
/// percentages or two memory figures can be read against each other; a series in another unit gets its own
/// scale, and the chart says so in its legend rather than pretending the heights are comparable.
///
/// Where nothing was recorded there is a gap, not a zero. Moving the pointer over the chart reads every
/// series at that moment.
/// </summary>
public sealed class SeriesChart : FrameworkElement
{
    private const double Left = 8, Right = 8, Top = 8, Bottom = 20;

    public static Color[] Palette => [Look.Cpu, Look.Gpu, Look.Memory, Look.Disk, Look.NetDown, Look.NetUp, Look.Frames, Look.Bad];

    // Asked for at each drawing: the theme may have changed since the last.
    private static Typeface Face => new(Look.Type(Theme.Current.Font), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static Brush Text => Look.Solid(Look.Dim);
    private static Pen GridPen => Frozen(new Pen(Look.Solid(Look.Track), 1));
    private static Pen Cross => Frozen(new Pen(Look.Solid(Look.Faint), 1));

    private SeriesSet? _set;
    private double? _pointer; // 0 to 1 along the time axis

    /// <summary>The reading under the pointer changed: the time and one value per series (NaN = none), or null when the pointer left.</summary>
    public event Action<DateTimeOffset?, IReadOnlyList<double>>? Read;

    /// <summary>False for a small chart with no axis text and no crosshair.</summary>
    public bool Detailed { get; set; } = true;

    public SeriesChart()
    {
        ClipToBounds = true;
        MouseMove += (_, e) => Point(e.GetPosition(this).X);
        MouseLeave += (_, _) => Point(null);
    }

    public void Show(SeriesSet? set)
    {
        _set = set;
        InvalidateVisual();
        if (_pointer is not null) Report();
    }

    public static Color ColorOf(int index) => Palette[index % Palette.Length];

    /// <summary>The scale a series is drawn against: shared by every series of its unit.</summary>
    public static (double Min, double Max) Scale(SeriesSet set, Series series)
    {
        double min = double.PositiveInfinity, max = double.NegativeInfinity;
        foreach (var other in set.Series.Where(s => s.Unit == series.Unit && s.Values.Length > 0))
        {
            if (double.IsFinite(other.Min)) min = Math.Min(min, other.Min);
            if (double.IsFinite(other.Max)) max = Math.Max(max, other.Max);
        }
        if (!double.IsFinite(min) || !double.IsFinite(max)) return (0, 1);
        // A percentage is always read against 0 to 100; anything else starts at zero unless it never comes near it.
        if (series.Unit == "%") return (0, Math.Max(100, max));
        if (min >= 0 && min < max * 0.6) min = 0;
        if (max - min < 1e-9) max = min + 1;
        return (min, max);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double bottom = Detailed ? Bottom : 2, top = Detailed ? Top : 2, left = Detailed ? Left : 0, right = Detailed ? Right : 0;
        double width = ActualWidth - left - right, height = ActualHeight - top - bottom;
        if (width <= 10 || height <= 10) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // so the pointer is seen everywhere
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (Detailed)
        {
            for (int i = 0; i <= 4; i++)
            {
                double y = Math.Round(top + height * i / 4) + 0.5;
                dc.DrawLine(GridPen, new Point(left, y), new Point(left + width, y));
            }
        }
        if (_set is not { } set || set.Series.Count == 0) return;
        int points = set.Series.Max(s => s.Values.Length);
        if (points < 2) return;

        if (Detailed)
        {
            var span = TimeSpan.FromSeconds(set.StepSeconds * (points - 1));
            string format = span.TotalHours > 30 ? "ddd HH:mm" : span.TotalMinutes > 20 ? "HH:mm" : "HH:mm:ss";
            for (int i = 0; i <= 4; i++)
            {
                var label = Label(set.Start.AddSeconds(span.TotalSeconds * i / 4).ToLocalTime().ToString(format, CultureInfo.CurrentCulture), dip);
                double x = left + width * i / 4 - (i == 0 ? 0 : i == 4 ? label.Width : label.Width / 2);
                dc.DrawText(label, new Point(x, top + height + 4));
            }
        }

        for (int index = 0; index < set.Series.Count; index++)
        {
            var series = set.Series[index];
            var (min, max) = Scale(set, series);
            var color = ColorOf(index);
            var pen = Frozen(new Pen(Look.Solid(color), Detailed ? 1.6 : 1.3) { LineJoin = PenLineJoin.Round });
            var line = new StreamGeometry();
            var area = new StreamGeometry();
            using (var lc = line.Open())
            using (var ac = area.Open())
            {
                bool drawing = false;
                double lastX = 0;
                for (int i = 0; i < series.Values.Length; i++)
                {
                    double v = series.Values[i];
                    if (!double.IsFinite(v))
                    {
                        // A gap ends the stroke: the line does not bridge time nobody was measuring.
                        if (drawing) { ac.LineTo(new Point(lastX, top + height), false, false); drawing = false; }
                        continue;
                    }
                    double x = left + width * i / (points - 1);
                    double y = top + height * (1 - Math.Clamp((v - min) / (max - min), 0, 1));
                    if (!drawing)
                    {
                        lc.BeginFigure(new Point(x, y), false, false);
                        ac.BeginFigure(new Point(x, top + height), true, true);
                        ac.LineTo(new Point(x, y), false, false);
                        drawing = true;
                    }
                    else
                    {
                        lc.LineTo(new Point(x, y), true, true);
                        ac.LineTo(new Point(x, y), false, false);
                    }
                    lastX = x;
                }
                if (drawing) ac.LineTo(new Point(lastX, top + height), false, false);
            }
            line.Freeze();
            area.Freeze();
            // Only the first series is filled, and faintly: more than one fill turns to mud.
            if (index == 0)
            {
                var fill = new LinearGradientBrush(Color.FromArgb(0x40, color.R, color.G, color.B), Color.FromArgb(0x00, color.R, color.G, color.B), 90);
                fill.Freeze();
                dc.DrawGeometry(fill, null, area);
            }
            dc.DrawGeometry(null, pen, line);
        }

        if (Detailed && _pointer is { } at)
        {
            double x = Math.Round(left + width * at) + 0.5;
            dc.DrawLine(Cross, new Point(x, top), new Point(x, top + height));
            int i = (int)Math.Round(at * (points - 1));
            for (int index = 0; index < set.Series.Count; index++)
            {
                var series = set.Series[index];
                if (i >= series.Values.Length || !double.IsFinite(series.Values[i])) continue;
                var (min, max) = Scale(set, series);
                double y = top + height * (1 - Math.Clamp((series.Values[i] - min) / (max - min), 0, 1));
                dc.DrawEllipse(Look.Solid(ColorOf(index)), null, new Point(x, y), 3.2, 3.2);
            }
        }
    }

    private void Point(double? x)
    {
        double width = ActualWidth - Left - Right;
        _pointer = x is { } at && width > 10 ? Math.Clamp((at - Left) / width, 0, 1) : null;
        if (!Detailed) return;
        InvalidateVisual();
        Report();
    }

    private void Report()
    {
        if (_set is not { } set || _pointer is not { } at || set.Series.Count == 0)
        {
            Read?.Invoke(null, []);
            return;
        }
        int points = set.Series.Max(s => s.Values.Length);
        if (points < 2) return;
        int i = (int)Math.Round(at * (points - 1));
        Read?.Invoke(set.Start.AddSeconds(set.StepSeconds * i), [.. set.Series.Select(s => i < s.Values.Length ? (double)s.Values[i] : double.NaN)]);
    }

    /// <summary>A value with its unit, as short as it can be said: "7.4 GB", "62%", "1.2 MB/s".</summary>
    public static string Say(double value, string unit)
    {
        if (!double.IsFinite(value)) return "none";
        return unit switch
        {
            "bytes" => Bytes(value),
            "bytes/s" => Bytes(value) + "/s",
            "%" => $"{value:0.#}%",
            "°C" => $"{value:0} °C",
            "" => $"{value:0.##}",
            _ => $"{(Math.Abs(value) >= 100 ? value.ToString("0", CultureInfo.CurrentCulture) : value.ToString("0.#", CultureInfo.CurrentCulture))} {unit}",
        };
    }

    private static string Bytes(double bytes) => Math.Abs(bytes) switch
    {
        >= 1L << 30 => $"{bytes / (1L << 30):0.0} GB",
        >= 1 << 20 => $"{bytes / (1 << 20):0.0} MB",
        >= 1 << 10 => $"{bytes / (1 << 10):0} KB",
        _ => $"{bytes:0} B",
    };

    private static FormattedText Label(string text, double dip) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 10.5, Text, dip);

    private static Pen Frozen(Pen pen)
    {
        pen.Freeze();
        return pen;
    }
}
