using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcTuner.App.Controls;
using PcTuner.App.Scene;
using PcTuner.Core.Control;
using PcTuner.Core.Hold;
using PcTuner.Core.Metrics;
using PcTuner.Core.Watch;

namespace PcTuner.App;

/// <summary>
/// The Watch page: timed watches on programs and their reports, the user's own alerts, and programs on hold.
/// The collector runs all three; this page asks for them and shows what it sends back.
/// </summary>
public partial class MainWindow
{
    private static readonly double[] WatchMinutes = [5, 15, 60, 240];

    private StackPanel? _watchList, _alertList, _holdList;
    private TextBox? _watchProgram, _holdProgram;
    private WrapPanel? _watchQuick, _holdQuick;
    private bool _alertBelow;
    private TextBlock? _watchSaid, _alertSaid, _holdSaid;
    private TextBox? _alertMetric, _alertValue, _alertSeconds;
    private HoldCheck? _pageHoldCheck;
    private readonly HashSet<string> _openReports = [];

    private void ShowWatchView(object sender, RoutedEventArgs e) => ShowView(View.Watch);

    private void ShowWatch()
    {
        if (_watchList is null) BuildWatchPage();
        FillPrograms(_watchProgram!, _watchQuick!);
        FillPrograms(_holdProgram!, _holdQuick!);
        DrawWatches();
        DrawAlerts();
        DrawHolds();
    }

    private void BuildWatchPage()
    {
        WatchView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star) });
        WatchView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        WatchView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.15, GridUnitType.Star) });
        WatchView.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Timed watches.
        _watchProgram = Field(200, "A program's file name, e.g. chrome.exe");
        _watchQuick = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var start = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        start.Children.Add(_watchProgram);
        foreach (double minutes in WatchMinutes)
        {
            double m = minutes;
            start.Children.Add(Act(m >= 60 ? $"{m / 60:0} h" : $"{m:0} min", async () =>
            {
                string program = PickedProgram(_watchProgram);
                var reply = await Ask(new Command { Kind = CommandKind.WatchStart, Program = program, Minutes = m });
                PageSay(_watchSaid, reply.Ok ? $"Watching {Short(program)}. The report appears here when the time is up, whether or not this window stays open." : reply.Message, reply.Ok);
            }));
        }
        _watchSaid = Said();
        _watchList = new StackPanel();
        var watches = Page("TIMED WATCHES", "Type or pick a program, then how long. PcTuner measures everything it does in that time and writes a report.", start, _watchQuick, _watchSaid, Scrolling(_watchList));
        Grid.SetRowSpan(watches, 2);
        WatchView.Children.Add(watches);

        // Alerts.
        _alertMetric = Field(170, "a figure, e.g. gpu temp");
        Button op = null!;
        op = Act("above", () => { _alertBelow = !_alertBelow; ((TextBlock)((Border)op.Content).Child).Text = _alertBelow ? "below" : "above"; return Task.CompletedTask; });
        op.ToolTip = "Click to switch between above and below";
        _alertValue = Field(70, "value");
        _alertSeconds = Field(54, "30");
        _alertSeconds.Text = "30";
        var form = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        form.Children.Add(_alertMetric);
        form.Children.Add(op);
        form.Children.Add(_alertValue);
        form.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "for", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 6) });
        form.Children.Add(_alertSeconds);
        form.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "s", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6) });
        form.Children.Add(Act("Add alert", AddAlert, primary: true));
        _alertSaid = Said();
        _alertList = new StackPanel();
        var alerts = Page("YOUR ALERTS", "Shown among the findings while they hold. Values take a unit: 8 GB, 85 %, 70 (for °C), 2 MB/s.", form, _alertSaid, Scrolling(_alertList));
        Grid.SetColumn(alerts, 1);
        WatchView.Children.Add(alerts);

        // Holds.
        _holdProgram = Field(200, "A program's file name, e.g. chrome.exe");
        _holdQuick = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        var hold = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        hold.Children.Add(_holdProgram);
        hold.Children.Add(Act("Check", async () =>
        {
            string program = PickedProgram(_holdProgram);
            var reply = await Ask(new Command { Kind = CommandKind.HoldCheck, Program = program });
            _pageHoldCheck = reply.HoldCheck ?? new HoldCheck { Program = program, Reason = reply.Message };
            DrawHolds();
        }));
        _holdSaid = Said();
        _holdList = new StackPanel();
        var holds = Page("ON HOLD", "A held program is stopped exactly where it is and its memory is taken out of RAM for Windows to compress. It is never ended: release it and it carries on, same windows, same tabs. How much RAM comes back depends on how well its memory compresses. Its page-file commit stays; only the program itself can give that up (for a browser, its own Memory Saver does).", hold, _holdQuick, _holdSaid, Scrolling(_holdList));
        Grid.SetColumn(holds, 1);
        Grid.SetRow(holds, 1);
        WatchView.Children.Add(holds);
    }

    // --- watches ---

    private void DrawWatches()
    {
        if (_watchList is null) return;
        _watchList.Children.Clear();
        var info = _watches;
        if (info is null || (info.Running.Count == 0 && info.Reports.Count == 0))
        {
            _watchList.Children.Add(Empty("No watches yet. Start one above, or click a program in the cockpit."));
            return;
        }

        foreach (var watch in info.Running)
        {
            var card = Item(Look.Watched);
            double done = Math.Clamp((DateTimeOffset.Now - watch.Start).TotalMinutes / Math.Max(0.01, watch.Minutes), 0, 1);
            card.Children.Add(Heading($"{Short(watch.Program)}", $"watching  ·  {Math.Max(0, watch.Minutes * (1 - done)):0} of {watch.Minutes:0} min left"));
            card.Children.Add(new Meter { Height = 4, Margin = new Thickness(0, 8, 0, 8), Fill = Look.Solid(Look.Watched), Track = (Brush)FindResource("TrackBrush"), Value = done * 100 });
            card.Children.Add(Numbers(watch));
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            string id = watch.Id;
            actions.Children.Add(Act("Stop and report", async () => PageSay(_watchSaid, (await Ask(new Command { Kind = CommandKind.WatchStop, Target = id })).Message, true)));
            card.Children.Add(actions);
            _watchList.Children.Add(Framed(card));
        }

        foreach (var report in info.Reports)
        {
            var card = Item(report.State == WatchState.ProgramNeverSeen ? Look.Dim : Look.Cpu);
            string when = report.Start.ToLocalTime().ToString(report.Start.ToLocalTime().Date == DateTime.Today ? "HH:mm" : "ddd HH:mm", CultureInfo.CurrentCulture);
            string state = report.State switch
            {
                WatchState.Stopped => "stopped early",
                WatchState.ProgramNeverSeen => "never ran",
                _ => "finished",
            };
            card.Children.Add(Heading(Short(report.Program), $"{when}  ·  {report.ObservedSeconds / 60:0.#} min watched  ·  {state}"));
            card.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = new Thickness(0, 6, 0, 0), Text = report.Summary });

            string id = report.Id;
            bool open = _openReports.Contains(id);
            if (open && report.State != WatchState.ProgramNeverSeen)
            {
                card.Children.Add(Numbers(report));
                card.Children.Add(Trace("Processor", "%", report.CpuTrace, report, 0));
                card.Children.Add(Trace("Private memory", "bytes", report.PrivateTrace, report, 2));
                if (report.Findings.Count > 0)
                    card.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Text = "Findings meanwhile: " + string.Join("; ", report.Findings.Select(f => $"{f.Title} ({f.Minutes:0.#} min)")) });
            }
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (report.State != WatchState.ProgramNeverSeen)
                actions.Children.Add(Act(open ? "Less" : "Full report", () => { if (!_openReports.Remove(id)) _openReports.Add(id); DrawWatches(); return Task.CompletedTask; }));
            string program = report.Program;
            double again = report.Minutes;
            actions.Children.Add(Act("Watch again", async () => PageSay(_watchSaid, (await Ask(new Command { Kind = CommandKind.WatchStart, Program = program, Minutes = again })).Message, true)));
            actions.Children.Add(Act("Forget", async () => await Ask(new Command { Kind = CommandKind.WatchForget, Target = id })));
            card.Children.Add(actions);
            _watchList.Children.Add(Framed(card));
        }
    }

    private UIElement Numbers(WatchRecord w)
    {
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 8, 0, 0) };
        void Add(string what, string value) => grid.Children.Add(new StackPanel
        {
            Margin = new Thickness(0, 0, 8, 8),
            Children =
            {
                new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, Text = what },
                new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = value },
            },
        });
        Add("Processor, average", $"{w.CpuAvgPercent:0.0}%");
        Add("Processor, peak", $"{w.CpuMaxPercent:0.0}%");
        Add("Processor time", w.CpuSeconds >= 90 ? $"{w.CpuSeconds / 60:0.0} core-min" : $"{w.CpuSeconds:0} core-s");
        Add("Memory, start to end", $"{SeriesChart.Say(w.PrivateStartBytes, "bytes")} → {SeriesChart.Say(w.PrivateEndBytes, "bytes")}");
        Add("Memory, peak", SeriesChart.Say(w.PrivateMaxBytes, "bytes"));
        Add("Graphics card, peak", $"{w.GpuMaxPercent:0}%");
        Add("Written", SeriesChart.Say(w.BytesWritten, "bytes"));
        Add("Read", SeriesChart.Say(w.BytesRead, "bytes"));
        Add("Hard faults", $"{w.HardFaults:0}");
        Add("Processes at most", w.ProcessesMax.ToString());
        Add("Started / ended", $"{w.Starts} / {w.Exits}");
        Add("In focus", $"{w.ForegroundSeconds / 60:0.#} min");
        return grid;
    }

    private UIElement Trace(string name, string unit, float[] values, WatchRecord w, int colour)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        if (values.Length < 2) return panel;
        float[] finite = [.. values.Where(float.IsFinite)];
        var series = new Series { Id = name, Name = name, Unit = unit, Values = values, Min = finite.Length > 0 ? finite.Min() : 0, Max = finite.Length > 0 ? finite.Max() : 1 };
        // The palette is by position, so the series is padded to the colour wanted.
        var set = new SeriesSet { Start = w.Start, StepSeconds = w.TraceStepSeconds };
        for (int i = 0; i < colour; i++) set.Series.Add(new Series { Unit = "pad" + i });
        set.Series.Add(series);
        var chart = new SeriesChart { Height = 70 };
        chart.Show(set);
        panel.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, Text = $"{name}  ·  {SeriesChart.Say(series.Min, unit)} to {SeriesChart.Say(series.Max, unit)}" });
        panel.Children.Add(chart);
        return panel;
    }

    // --- alerts ---

    private async Task AddAlert()
    {
        string text = _alertMetric!.Text.Trim();
        var metric = Describe(text) ?? (_catalog is { } catalog && text.Length > 0 ? MetricCatalog.Search(text, catalog.Metrics, 1).FirstOrDefault() : null);
        if (metric is null)
        {
            PageSay(_alertSaid, "No figure by that name is being recorded. Try the search (Ctrl+K) to find its name.", false);
            return;
        }
        if (ParseValue(_alertValue!.Text, metric.Unit) is not { } value)
        {
            PageSay(_alertSaid, $"That value was not understood. {metric.Name} is measured in {UnitWords(metric.Unit)}.", false);
            return;
        }
        if (!double.TryParse(_alertSeconds!.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double seconds)) seconds = 30;
        var reply = await Ask(new Command
        {
            Kind = CommandKind.AlertSet,
            Alert = new AlertRule { Metric = metric.Id, Op = _alertBelow ? AlertOp.Below : AlertOp.Above, Value = value, ForSeconds = seconds },
        });
        PageSay(_alertSaid, reply.Ok ? $"Alert added: {metric.Name} {(_alertBelow ? "below" : "above")} {SeriesChart.Say(value, metric.Unit)} for {seconds:0} s." : reply.Message, reply.Ok);
        if (reply.Ok) _alertMetric.Text = _alertValue.Text = "";
    }

    private void DrawAlerts()
    {
        if (_alertList is null) return;
        _alertList.Children.Clear();
        var alerts = _watches?.Alerts ?? [];
        if (alerts.Count == 0)
        {
            _alertList.Children.Add(Empty("No alerts. Add one above, or from a figure on the Explore page."));
            return;
        }
        foreach (var alert in alerts)
        {
            var info = Describe(alert.Metric);
            string unit = info?.Unit ?? "";
            var card = Item(alert.Firing ? Look.Warn : alert.Enabled ? Look.Good : Look.Dim);
            card.Children.Add(Heading($"{info?.Name ?? alert.Metric} {(alert.Op == AlertOp.Above ? "above" : "below")} {SeriesChart.Say(alert.Value, unit)}",
                $"for {alert.ForSeconds:0} s  ·  now {(alert.Latest is { } v ? SeriesChart.Say(v, unit) : "no reading")}  ·  "
                + (alert.Firing ? $"holding since {alert.FiringSince?.ToLocalTime():HH:mm:ss}" : alert.Enabled ? "quiet" : "switched off")
                + (alert.TimesFired > 0 ? $"  ·  fired {alert.TimesFired}×" : "")));
            var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var rule = alert;
            actions.Children.Add(Act(alert.Enabled ? "Switch off" : "Switch on", async () => await Ask(new Command
            {
                Kind = CommandKind.AlertSet,
                Alert = new AlertRule { Id = rule.Id, Metric = rule.Metric, Op = rule.Op, Value = rule.Value, ForSeconds = rule.ForSeconds, Enabled = !rule.Enabled },
            })));
            actions.Children.Add(Act("Remove", async () => await Ask(new Command { Kind = CommandKind.AlertRemove, Target = rule.Id })));
            actions.Children.Add(Act("Chart", () => { OpenInExplore([rule.Metric]); return Task.CompletedTask; }));
            card.Children.Add(actions);
            _alertList.Children.Add(Framed(card));
        }
    }

    /// <summary>"8 GB", "85%", "2 MB/s", "70": a typed value in the units of a metric, or null when it is not one.</summary>
    internal static double? ParseValue(string text, string unit)
    {
        text = text.Trim().Replace("/s", "", StringComparison.OrdinalIgnoreCase).Replace("°C", "", StringComparison.OrdinalIgnoreCase).TrimEnd('%', ' ');
        double scale = 1;
        bool sized = false;
        foreach (var (suffix, by) in ((string, double)[])[("TB", 1L << 40), ("GB", 1L << 30), ("MB", 1 << 20), ("KB", 1 << 10), ("B", 1)])
        {
            if (!text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            // A size suffix only means something for a size.
            if (unit is not ("bytes" or "bytes/s")) return null;
            scale = by;
            sized = true;
            text = text[..^suffix.Length].TrimEnd();
            break;
        }
        // A bare number for a size is taken as gigabytes (megabytes a second for a rate): nobody types bytes.
        if (!sized && unit == "bytes") scale = 1L << 30;
        else if (!sized && unit == "bytes/s") scale = 1 << 20;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && double.IsFinite(value) ? value * scale : null;
    }

    private static string UnitWords(string unit) => unit switch
    {
        "bytes" => "bytes: type 8 GB or 500 MB",
        "bytes/s" => "bytes a second: type 2 MB/s",
        "%" => "percent",
        "" => "a plain number",
        _ => unit,
    };

    // --- holds ---

    private void DrawHolds()
    {
        if (_holdList is null) return;
        _holdList.Children.Clear();

        if (_pageHoldCheck is { } check)
        {
            var card = Item(check.Allowed ? Look.Held : Look.Warn);
            card.Children.Add(Heading(Short(check.Program), check.Allowed ? $"{check.Processes} processes  ·  {SeriesChart.Say(check.WorkingSetBytes, "bytes")} in RAM  ·  {SeriesChart.Say(check.PrivateBytes, "bytes")} commit" : "cannot be held"));
            card.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = new Thickness(0, 6, 0, 0), Text = check.Reason });
            var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (check.Allowed)
            {
                string program = check.Program;
                foreach (var (text, minutes) in ((string, double)[])[("Hold until released", 0), ("Hold 30 min", 30), ("Hold 2 h", 120)])
                {
                    actions.Children.Add(Act(text, async () =>
                    {
                        var reply = await Ask(new Command { Kind = CommandKind.HoldStart, Program = program, Minutes = minutes });
                        _pageHoldCheck = null;
                        PageSay(_holdSaid, reply.Message, reply.Ok);
                        DrawHolds();
                    }, primary: minutes == 0));
                }
            }
            actions.Children.Add(Act("Cancel", () => { _pageHoldCheck = null; DrawHolds(); return Task.CompletedTask; }));
            card.Children.Add(actions);
            _holdList.Children.Add(Framed(card));
        }

        var info = _holds;
        if (info is not null)
        {
            foreach (var held in info.Held)
            {
                var card = Item(Look.Held);
                long back = Math.Max(0, held.WorkingSetBeforeBytes - held.WorkingSetNowBytes);
                card.Children.Add(Heading(Short(held.Program), $"on hold since {held.Since.ToLocalTime():HH:mm}" + (held.Until is { } until ? $"  ·  released by itself at {until.ToLocalTime():HH:mm}" : "")));
                card.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Margin = new Thickness(0, 6, 0, 0), Text = $"{SeriesChart.Say(back, "bytes")} taken out of its working set ({SeriesChart.Say(held.WorkingSetBeforeBytes, "bytes")} before, {SeriesChart.Say(held.WorkingSetNowBytes, "bytes")} now) across {held.Processes} processes. Its {SeriesChart.Say(held.PrivateBytes, "bytes")} of commit is unchanged." });
                string id = held.Id;
                var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                actions.Children.Add(Act("Release", async () => PageSay(_holdSaid, (await Ask(new Command { Kind = CommandKind.HoldRelease, Target = id })).Message, true), primary: true));
                card.Children.Add(actions);
                _holdList.Children.Add(Framed(card));
            }
            if (info.Held.Count > 1)
                _holdList.Children.Add(Act("Release everything", async () => PageSay(_holdSaid, (await Ask(new Command { Kind = CommandKind.HoldRelease, Target = "" })).Message, true)));
            foreach (var past in info.Recent.Take(4))
            {
                var card = Item(Look.Dim);
                card.Children.Add(Heading(Short(past.Program), $"held {past.Since.ToLocalTime():HH:mm}  ·  {past.Note}"));
                _holdList.Children.Add(Framed(card));
            }
        }
        if (_holdList.Children.Count == 0) _holdList.Children.Add(Empty("Nothing is on hold. Pick a program above and press Check: PcTuner says first whether it is safe to hold."));
    }

    // --- shared pieces of the page ---

    private Border Page(string title, string about, params UIElement[] parts)
    {
        var dock = new DockPanel();
        void Top(UIElement element)
        {
            DockPanel.SetDock(element, Dock.Top);
            dock.Children.Add(element);
        }
        Top(new TextBlock { Style = (Style)FindResource("Label"), Text = title });
        Top(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Text = about });
        for (int i = 0; i < parts.Length - 1; i++) Top(parts[i]);
        dock.Children.Add(parts[^1]);
        return new Border { Style = (Style)FindResource("Card"), Child = dock };
    }

    private static ScrollViewer Scrolling(UIElement content) =>
        new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 10, 0, 0) };

    private TextBlock Empty(string text) =>
        new() { Style = (Style)FindResource("Label"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 14, 2, 0), Text = text };

    private TextBlock Said() =>
        new() { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };

    private static void PageSay(TextBlock? where, string message, bool good)
    {
        if (where is null) return;
        where.Text = message;
        where.Foreground = Look.Solid(good ? Look.Dim : Look.Warn);
        where.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static StackPanel Item(Color edge) => new() { Tag = edge };

    private static Border Framed(StackPanel body) => new()
    {
        Background = Look.Solid(Look.Well), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 6, 8),
        BorderBrush = Look.Solid((Color)body.Tag), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(13, 10, 14, 11), Child = body,
    };

    private UIElement Heading(string name, string detail)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        panel.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Text = detail });
        return panel;
    }

    private TextBox Field(double width, string hint) => new()
    {
        Width = width, Margin = new Thickness(0, 0, 6, 6), Padding = new Thickness(7, 4, 7, 5), MaxLength = Command.MaxText, FontSize = 13,
        Background = Look.Solid(Look.Window), Foreground = Look.Solid(Look.Text),
        BorderBrush = Look.Solid(Look.Edge), CaretBrush = Look.Solid(Look.Strong), ToolTip = hint,
    };

    /// <summary>The heaviest programs running, as one-click fillers for the box above them.</summary>
    private void FillPrograms(TextBox box, WrapPanel quick)
    {
        if (_latest is not { } s) return;
        var names = s.Processes.Where(p => p.Pid > 4 && p.Name.Length > 0).GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(p => p.PrivateBytes)).Select(g => g.Key).Take(7).ToList();
        if (quick.Tag is string had && had == string.Join('|', names)) return;
        quick.Tag = string.Join('|', names);
        quick.Children.Clear();
        foreach (string name in names)
        {
            string program = name;
            var chip = Act(Short(program), () => { box.Text = program; return Task.CompletedTask; });
            chip.Margin = new Thickness(0, 0, 6, 6);
            chip.Opacity = 0.8;
            quick.Children.Add(chip);
        }
    }

    private static string PickedProgram(TextBox box)
    {
        string text = (box.Text ?? "").Trim();
        // "chrome" is what people type; the collector knows programs by file name.
        return text.Length > 0 && !text.Contains('.') ? text + ".exe" : text;
    }
}
