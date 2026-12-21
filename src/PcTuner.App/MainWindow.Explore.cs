using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcTuner.App.Controls;
using PcTuner.App.Scene;
using PcTuner.Core.Control;
using PcTuner.Core.Metrics;
using PcTuner.Core.Watch;

namespace PcTuner.App;

/// <summary>
/// The Explore page: look up any figure the collector records, put up to eight of them on one time axis,
/// and read them against each other. The collector holds the recordings (one point a second for the last
/// quarter of an hour, one a minute for a week); this page only asks for the stretch on screen.
/// </summary>
public partial class MainWindow
{
    private static readonly (string Text, double Seconds)[] ExploreRanges =
        [("5 min", 300), ("15 min", 900), ("1 hour", 3600), ("6 hours", 21600), ("24 hours", 86400), ("7 days", 604800)];

    private readonly List<string> _exploreIds = [];
    private double _exploreSeconds = 900;
    private SeriesSet? _exploreSet;
    private TextBox? _exploreBox;
    private StackPanel? _exploreResults, _exploreStats, _exploreRangeRow;
    private WrapPanel? _exploreChips;
    private SeriesChart? _exploreChart;
    private TextBlock? _exploreReading, _exploreRelation, _exploreSaid;
    private int _exploreAsked;

    private void ShowExploreView(object sender, RoutedEventArgs e) => ShowView(View.Explore);

    private void ShowExplore()
    {
        if (_exploreChart is null) BuildExplorePage();
        if (_exploreIds.Count == 0)
        {
            _exploreIds.Add("cpu.total");
            _exploreIds.Add("mem.used");
        }
        DrawExploreResults();
        DrawExploreChips();
        _ = QueryExplore();
    }

    /// <summary>Puts a figure on the comparison, or makes it the only one.</summary>
    private void ExploreAdd(string id, bool replace)
    {
        if (replace) _exploreIds.Clear();
        if (_exploreIds.Contains(id, StringComparer.OrdinalIgnoreCase)) return;
        if (_exploreIds.Count >= Command.MaxMetrics) _exploreIds.RemoveAt(0);
        _exploreIds.Add(id);
        if (_exploreChart is null) return;
        DrawExploreChips();
        _ = QueryExplore();
    }

    /// <summary>Called each sample while the page is showing: the chart follows the present.</summary>
    private void ExploreTick()
    {
        if (_view != View.Explore || _exploreChart is null) return;
        // The longer the stretch, the less one more second changes it.
        int every = _exploreSeconds <= 900 ? 2 : _exploreSeconds <= 21600 ? 15 : 60;
        if (++_exploreAsked % every == 0) _ = QueryExplore();
    }

    private void BuildExplorePage()
    {
        ExploreView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        ExploreView.ColumnDefinitions.Add(new ColumnDefinition());

        // Left: the catalog.
        _exploreBox = Field(290, "Search every figure");
        _exploreBox.Margin = new Thickness(0, 8, 0, 0);
        _exploreBox.TextChanged += (_, _) => DrawExploreResults();
        _exploreResults = new StackPanel();
        var catalog = Page("EVERY FIGURE ON RECORD", "Click one to add it to the chart. Each says what it measures and what it does not.", _exploreBox, Scrolling(_exploreResults));
        ExploreView.Children.Add(catalog);

        // Right: the comparison.
        _exploreChips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        _exploreRangeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (text, seconds) in ExploreRanges)
        {
            double s = seconds;
            _exploreRangeRow.Children.Add(Act(text, () => { _exploreSeconds = s; MarkExploreRange(); return QueryExplore(); }));
        }
        _exploreReading = new TextBlock { Style = (Style)FindResource("Detail"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, MinHeight = 18 };
        _exploreRelation = new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        _exploreSaid = Said();
        _exploreStats = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _exploreChart = new SeriesChart { MinHeight = 220 };
        _exploreChart.Read += ShowExploreReading;

        var bottom = new StackPanel();
        bottom.Children.Add(_exploreReading);
        bottom.Children.Add(_exploreStats);
        bottom.Children.Add(_exploreRelation);
        bottom.Children.Add(_exploreSaid);
        var dock = new DockPanel();
        void Top(UIElement element)
        {
            DockPanel.SetDock(element, Dock.Top);
            dock.Children.Add(element);
        }
        Top(new TextBlock { Style = (Style)FindResource("Label"), Text = "COMPARE  ·  figures in the same unit share a scale; others are each drawn to their own" });
        Top(_exploreChips);
        Top(_exploreRangeRow);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(new Border { Margin = new Thickness(0, 10, 0, 0), Child = _exploreChart });
        var compare = new Border { Style = (Style)FindResource("Card"), Child = dock };
        Grid.SetColumn(compare, 1);
        ExploreView.Children.Add(compare);
        MarkExploreRange();
    }

    private void MarkExploreRange()
    {
        for (int i = 0; i < ExploreRanges.Length; i++)
            ((Button)_exploreRangeRow!.Children[i]).Opacity = ExploreRanges[i].Seconds == _exploreSeconds ? 1 : 0.55;
    }

    private void DrawExploreResults()
    {
        if (_exploreResults is null) return;
        _exploreResults.Children.Clear();
        if (_catalog is not { } catalog)
        {
            _exploreResults.Children.Add(Empty("The list of figures has not arrived from the collector yet."));
            return;
        }
        string text = _exploreBox!.Text.Trim();
        IEnumerable<MetricInfo> found = text.Length == 0 ? catalog.Metrics : MetricCatalog.Search(text, catalog.Metrics, 60);
        string group = "";
        int shown = 0;
        foreach (var metric in found)
        {
            if (++shown > 140) break;
            // Headings only when browsing; a search result is in order of fit, not of kind.
            if (text.Length == 0 && metric.Group != group)
            {
                group = metric.Group;
                _exploreResults.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Look.Solid(GroupColor(group)), Margin = new Thickness(6, 10, 0, 2), Text = group.ToUpperInvariant() });
            }
            var line = new DockPanel { Margin = new Thickness(6, 4, 6, 5) };
            var value = new TextBlock { Style = (Style)FindResource("Cell"), FontSize = 12, Text = metric.Latest is { } v ? SeriesChart.Say(v, metric.Unit) : "", Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(value, Dock.Right);
            line.Children.Add(value);
            var words = new StackPanel();
            words.Children.Add(new TextBlock { FontSize = 13, Foreground = Look.Solid(Look.Text), Text = metric.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            // Browsing, the list is long and the explanation is one hover away; searching, it helps choose.
            if (text.Length > 0) words.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, Text = metric.About, TextWrapping = TextWrapping.Wrap });
            line.Children.Add(words);
            string id = metric.Id;
            var row = new Button { Style = (Style)FindResource("GhostButton"), Content = line, ToolTip = metric.About };
            System.Windows.Automation.AutomationProperties.SetName(row, $"Add {metric.Name} to the chart");
            row.Click += (_, _) => ExploreAdd(id, replace: false);
            _exploreResults.Children.Add(row);
        }
        if (shown == 0) _exploreResults.Children.Add(Empty("Nothing by that name is being recorded."));
    }

    private void DrawExploreChips()
    {
        if (_exploreChips is null) return;
        _exploreChips.Children.Clear();
        for (int i = 0; i < _exploreIds.Count; i++)
        {
            string id = _exploreIds[i];
            var color = SeriesChart.ColorOf(i);
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(9, 5, 8, 6) };
            chip.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Solid(color), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            chip.Children.Add(new TextBlock { FontSize = 12.5, Foreground = Look.Solid(Look.Text), Text = Describe(id)?.Name ?? id });
            chip.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 8, Foreground = Look.Solid(Look.Dim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 1, 0, 0) });
            var button = new Button { Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 6, 6), ToolTip = "Take it off the chart", Content = new Border { BorderBrush = Look.Solid(Look.Mix(color, Look.Well, 0.45)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = chip } };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Remove {Describe(id)?.Name ?? id}");
            button.Click += (_, _) =>
            {
                _exploreIds.Remove(id);
                DrawExploreChips();
                _ = QueryExplore();
            };
            _exploreChips.Children.Add(button);
        }
        if (_exploreIds.Count == 0) _exploreChips.Children.Add(Empty("Nothing on the chart. Pick figures on the left, or press Ctrl+K."));
    }

    private async Task QueryExplore()
    {
        if (_exploreChart is null) return;
        if (_exploreIds.Count == 0)
        {
            _exploreSet = null;
            _exploreChart.Show(null);
            DrawExploreStats();
            return;
        }
        var asked = _exploreIds.ToList();
        var reply = await Ask(new Command { Kind = CommandKind.Query, Metrics = asked, From = Clock().AddSeconds(-_exploreSeconds), MaxPointsWanted = 900 });
        // An answer to a question that has since changed is dropped.
        if (!asked.SequenceEqual(_exploreIds)) return;
        if (reply.Series is not { } set)
        {
            PageSay(_exploreSaid, reply.Message, false);
            return;
        }
        // The chart colours by position, so the answer is put back in the order asked.
        set.Series = [.. asked.Select(id => set.Series.Find(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? new Series { Id = id, Name = Describe(id)?.Name ?? id, Unit = Describe(id)?.Unit ?? "" })];
        PageSay(_exploreSaid, "", true);
        _exploreSet = set;
        _exploreChart.Show(set);
        DrawExploreStats();
    }

    private void ShowExploreReading(DateTimeOffset? at, IReadOnlyList<double> values)
    {
        if (_exploreReading is null) return;
        _exploreReading.Inlines.Clear();
        if (at is not { } time || _exploreSet is not { } set) return;
        _exploreReading.Inlines.Add(new System.Windows.Documents.Run(time.ToLocalTime().ToString(_exploreSeconds > 86400 ? "ddd HH:mm" : "HH:mm:ss", CultureInfo.CurrentCulture) + "    ") { Foreground = Look.Solid(Look.Dim) });
        for (int i = 0; i < Math.Min(values.Count, set.Series.Count); i++)
        {
            _exploreReading.Inlines.Add(new System.Windows.Documents.Run("● ") { Foreground = Look.Solid(SeriesChart.ColorOf(i)) });
            _exploreReading.Inlines.Add(new System.Windows.Documents.Run($"{set.Series[i].Name} {SeriesChart.Say(values[i], set.Series[i].Unit)}    "));
        }
    }

    private void DrawExploreStats()
    {
        if (_exploreStats is null) return;
        _exploreStats.Children.Clear();
        _exploreRelation!.Text = "";
        if (_exploreSet is not { } set) return;

        var head = StatRow("", "lowest", "average", "highest", "now", null, null);
        _exploreStats.Children.Add(head);
        for (int i = 0; i < set.Series.Count; i++)
        {
            var s = set.Series[i];
            bool any = s.Values.Any(float.IsFinite);
            string last = s.Values.LastOrDefault(float.IsFinite, float.NaN) is var v && float.IsFinite(v) ? SeriesChart.Say(v, s.Unit) : "none";
            string id = s.Id;
            double mean = s.Mean, max = s.Max;
            string unit = s.Unit;
            _exploreStats.Children.Add(StatRow(s.Name, any ? SeriesChart.Say(s.Min, s.Unit) : "none", any ? SeriesChart.Say(s.Mean, s.Unit) : "none", any ? SeriesChart.Say(s.Max, s.Unit) : "none", last, SeriesChart.ColorOf(i),
                any ? Act("Alert above this", async () =>
                {
                    // A starting point the user can change on the Watch page: halfway from the average to the peak.
                    double threshold = mean + (max - mean) / 2;
                    var reply = await Ask(new Command { Kind = CommandKind.AlertSet, Alert = new AlertRule { Metric = id, Op = AlertOp.Above, Value = threshold, ForSeconds = 30 } });
                    PageSay(_exploreSaid, reply.Ok ? $"Alert added: above {SeriesChart.Say(threshold, unit)} for 30 s. Change or remove it on the Watch page." : reply.Message, reply.Ok);
                }) : null));
        }
        if (set.Unknown.Count > 0)
            _exploreStats.Children.Add(Empty("Not on record: " + string.Join(", ", set.Unknown) + ". A program is recorded from the moment it is notable, watched or has an alert."));

        // Two figures: say how far they move together, in words, with the number.
        if (set.Series.Count == 2 && Correlation(set.Series[0].Values, set.Series[1].Values) is { } r)
        {
            string how = Math.Abs(r) switch
            {
                >= 0.8 => r > 0 ? "rise and fall together closely" : "move in opposite directions closely",
                >= 0.5 => r > 0 ? "tend to rise and fall together" : "tend to move in opposite directions",
                >= 0.25 => "are loosely related",
                _ => "show no relation",
            };
            _exploreRelation.Text = $"Over this stretch, {set.Series[0].Name} and {set.Series[1].Name} {how} (correlation {r:+0.00;-0.00}). Moving together is not proof that one causes the other.";
        }
    }

    /// <summary>Pearson's r over the points both series have, or null when there are too few or one is flat.</summary>
    internal static double? Correlation(float[] a, float[] b)
    {
        int n = 0;
        double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (!float.IsFinite(a[i]) || !float.IsFinite(b[i])) continue;
            n++;
            sa += a[i]; sb += b[i];
            saa += (double)a[i] * a[i]; sbb += (double)b[i] * b[i]; sab += (double)a[i] * b[i];
        }
        if (n < 20) return null;
        double va = saa - sa * sa / n, vb = sbb - sb * sb / n;
        if (va <= 1e-9 * Math.Max(1, saa) || vb <= 1e-9 * Math.Max(1, sbb)) return null;
        return Math.Clamp((sab - sa * sb / n) / Math.Sqrt(va * vb), -1, 1);
    }

    private Grid StatRow(string name, string min, string mean, string max, string now, Color? color, UIElement? action)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        foreach (double width in (double[])[16, 0, 84, 84, 84, 84, 136])
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width) });
        bool heading = color is null;
        if (color is { } c) grid.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Solid(c), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left });
        void Cell(int column, string text, bool right)
        {
            var block = new TextBlock { Style = (Style)FindResource(heading ? "Label" : right ? "Cell" : "Detail"), FontSize = heading ? 11 : 12.5, Text = text, VerticalAlignment = VerticalAlignment.Center };
            if (right) block.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(block, column);
            grid.Children.Add(block);
        }
        Cell(1, name, false);
        Cell(2, min, true);
        Cell(3, mean, true);
        Cell(4, max, true);
        Cell(5, now, true);
        if (action is FrameworkElement element)
        {
            element.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(element, 6);
            grid.Children.Add(element);
        }
        return grid;
    }
}
