using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PcTuner.Core;
using PcTuner.Core.Spikes;
using PcTuner.Core.Store;
using PcTuner.App.Scene;

namespace PcTuner.App.Controls;

/// <summary>
/// The last day on one chart: CPU, GPU and memory minute by minute, the sessions as bands behind them, and a
/// mark wherever a finding appeared. Spikes are thin ticks above the plot, in the colour of what rose; pointing
/// at one shows the collector's sentence for it. Minutes the collector was not running are gaps, not zeros: a line that
/// dropped to nothing would say the PC was idle when really nobody was looking.
///
/// It is redrawn when a new timeline arrives, once a minute, and does not animate: a day of history that
/// moved every minute would be motion with nothing to say.
/// </summary>
public sealed class TimelineChart : FrameworkElement
{
    // The band above the plot holds the spike ticks.
    private const double Left = 34, Bottom = 20, Top = 16, TickTop = 3, TickBottom = 13, TickReach = 5;

    // Asked for at each drawing, once a minute: the theme may have changed since the last.
    private static Typeface Face => new(Look.Type(Theme.Current.Font), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static Brush Text => Look.Solid(Look.Dim);
    private static Brush Band => Look.Solid(Look.Mix(Theme.Hex(Theme.Current.Card), Look.Info, 0.16));
    private static Pen Grid => FrozenPen(Look.Track, 1);
    private static Pen CpuPen => FrozenPen(Look.Cpu, 1.4);
    private static Pen GpuPen => FrozenPen(Look.Gpu, 1.4);
    private static Pen MemoryPen => FrozenPen(Look.Memory, 1.4);
    private static Pen CpuTick => FrozenPen(Look.Cpu, 2);
    private static Pen GpuTick => FrozenPen(Look.Gpu, 2);
    private static Brush Info => Look.Solid(Look.Info);
    private static Brush Warning => Look.Solid(Look.Warn);
    private static Brush Critical => Look.Solid(Look.Bad);

    private TimelineInfo? _timeline;
    private IReadOnlyList<SpikeEntry> _spikes = [];
    private readonly List<(double X, SpikeEntry Spike)> _ticks = [];
    private readonly ToolTip _tip = new() { Placement = PlacementMode.Mouse, MaxWidth = 420 };
    private SpikeEntry? _pointed;

    public void Show(TimelineInfo timeline)
    {
        _timeline = timeline;
        InvalidateVisual();
    }

    /// <summary>The spikes to mark; those older than the chart are left out. Called only when they change.</summary>
    public void ShowSpikes(IReadOnlyList<SpikeEntry> spikes)
    {
        _spikes = spikes;
        InvalidateVisual();
    }

    // The whole chart takes the pointer, so a tick a pixel wide can still be found.
    protected override HitTestResult HitTestCore(PointHitTestParameters hit) => new PointHitTestResult(this, hit.HitPoint);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = e.GetPosition(this);
        SpikeEntry? near = null;
        double best = TickReach;
        foreach (var (x, spike) in _ticks)
        {
            double off = Math.Abs(x - at.X);
            if (off <= best) (best, near) = (off, spike);
        }
        if (near == _pointed) return;
        _pointed = near;
        if (near is null)
        {
            _tip.IsOpen = false;
            return;
        }
        string when = near.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string times = near.Times > 1 ? $"  ·  {near.Times} times" : "";
        _tip.Content = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = $"{when}{times}\n{near.Explanation}" };
        _tip.PlacementTarget = this;
        _tip.IsOpen = false;
        _tip.IsOpen = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pointed = null;
        _tip.IsOpen = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - Left, height = ActualHeight - Bottom - Top;
        if (width <= 10 || height <= 10) return;
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (int percent in (int[])[0, 50, 100])
        {
            double y = Top + height * (1 - percent / 100.0);
            dc.DrawLine(Grid, new Point(Left, y), new Point(Left + width, y));
            var label = Label($"{percent}%", dip);
            dc.DrawText(label, new Point(Left - label.Width - 6, y - label.Height / 2));
        }

        if (_timeline is not { } t || t.Cpu.Length == 0) return;
        int points = t.Cpu.Length;
        var end = t.Start.AddSeconds((double)t.StepSeconds * points);
        double X(DateTimeOffset at) => Left + width * Math.Clamp((at - t.Start).TotalSeconds / (end - t.Start).TotalSeconds, 0, 1);

        // Sessions first, so the lines are drawn over them.
        foreach (var session in t.Sessions.Where(s => s.End > t.Start))
        {
            double from = X(session.Start), to = Math.Max(from + 2, X(session.End));
            dc.DrawRoundedRectangle(Band, null, new Rect(from, Top, to - from, height), 3, 3);
            var name = Label(Core.Analysis.RuleContext.Short(session.Program), dip);
            if (name.Width + 8 < to - from) dc.DrawText(name, new Point(from + 4, Top + 2));
        }

        // An hour line every three hours, labelled with the local time.
        var hour = t.Start.ToLocalTime();
        hour = new DateTimeOffset(hour.Year, hour.Month, hour.Day, hour.Hour, 0, 0, hour.Offset).AddHours(1);
        for (; hour < end; hour = hour.AddHours(1))
        {
            if (hour.Hour % 3 != 0) continue;
            double x = X(hour);
            dc.DrawLine(Grid, new Point(x, Top), new Point(x, Top + height));
            var label = Label(hour.ToString("HH:mm", CultureInfo.InvariantCulture), dip);
            if (x + label.Width / 2 < Left + width) dc.DrawText(label, new Point(x - label.Width / 2, Top + height + 4));
        }

        Line(dc, t.Memory, MemoryPen, width, height);
        Line(dc, t.Gpu, GpuPen, width, height);
        Line(dc, t.Cpu, CpuPen, width, height);

        // Oldest first, so a newer tick at the same place is drawn over an older one.
        _ticks.Clear();
        foreach (var spike in _spikes.Where(s => s.LastAt >= t.Start && s.At <= end).OrderBy(s => s.At))
        {
            double x = Math.Round(X(spike.At)) + 0.5;
            var pen = spike.Signal == SpikeSignal.Gpu ? GpuTick : CpuTick;
            dc.DrawLine(pen, new Point(x, TickTop), new Point(x, TickBottom));
            _ticks.Add((x, spike));
        }

        foreach (var mark in t.Marks.Where(m => m.Raised && m.At >= t.Start))
        {
            double x = X(mark.At), y = Top + height;
            var triangle = new StreamGeometry();
            using (var g = triangle.Open())
            {
                g.BeginFigure(new Point(x, y - 7), isFilled: true, isClosed: true);
                g.LineTo(new Point(x + 4, y), false, false);
                g.LineTo(new Point(x - 4, y), false, false);
            }
            triangle.Freeze();
            dc.DrawGeometry(mark.Severity switch { Severity.Critical => Critical, Severity.Warning => Warning, _ => Info }, null, triangle);
        }
    }

    private void Line(DrawingContext dc, float[] values, Pen pen, double width, double height)
    {
        if (values.Length < 2) return;

        // A day is 1,440 points and the chart is narrower than that, so several minutes share a pixel column.
        // Each column draws the highest of them: a spike is what the eye is looking for, and an average would
        // flatten it.
        int columns = (int)Math.Min(values.Length, Math.Max(2, width / 1.5));
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            bool drawing = false;
            for (int column = 0; column < columns; column++)
            {
                int from = (int)((long)column * values.Length / columns), to = Math.Max(from + 1, (int)((long)(column + 1) * values.Length / columns));
                float peak = float.NaN;
                for (int i = from; i < to && i < values.Length; i++)
                    if (!float.IsNaN(values[i]) && (float.IsNaN(peak) || values[i] > peak)) peak = values[i];

                if (float.IsNaN(peak))
                {
                    drawing = false; // not watched: leave a gap
                    continue;
                }
                var point = new Point(Left + width * (column + 0.5) / columns, Top + height * (1 - Math.Clamp(peak, 0, 100) / 100.0));
                if (!drawing) g.BeginFigure(point, isFilled: false, isClosed: false);
                else g.LineTo(point, isStroked: true, isSmoothJoin: true);
                drawing = true;
            }
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static FormattedText Label(string text, double dip) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 11, Text, dip);

    private static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(Look.Solid(color), thickness) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
