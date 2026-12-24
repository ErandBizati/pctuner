using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PcTuner.App.Controls;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Control;
using PcTuner.Core.Hold;
using PcTuner.Core.Metrics;
using PcTuner.Core.Watch;

namespace PcTuner.App;

/// <summary>
/// The cockpit: the PC as an exploded drawing, with the list of its programs, the inspector for whatever is pointed at,
/// and the search box that reaches every figure, program and page from the keyboard.
///
/// Everything here that changes something (a watch, a hold) is a request to the collector, which decides;
/// the dashboard only asks and shows the answer.
/// </summary>
public partial class MainWindow
{
    private const int InspectorSeconds = 300;
    private const int PaletteRows = 9;

    private CatalogInfo? _catalog;
    private WatchInfo? _watches;
    private HoldInfo? _holds;

    /// <summary>How the dashboard asks its collector for something. Null until connected (and in a plain demo).</summary>
    private Func<Command, Task<Reply>>? _ask;

    private string? _selected;          // "app:<file name>" or a metric id
    private bool _pinned;               // clicked, so it stays when the pointer moves on
    private TextBlock? _inspectorFigure, _inspectorStatus;
    private StackPanel? _inspectorFacts, _inspectorActions;
    private SeriesChart? _inspectorChart;
    private HoldCheck? _holdCheck;
    private int _inspectorAsked;

    private readonly List<(string Title, string Detail, Color Color, Action Open, Action? Add)> _paletteHits = [];
    private int _paletteAt;

    private async Task<Reply> Ask(Command command)
    {
        if (_ask is null) return new Reply { Message = "Not connected to the collector yet." };
        try
        {
            return await _ask(command);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
        {
            return new Reply { Message = "The collector did not answer." };
        }
    }

    private void StartCockpit()
    {
        FindingsCard.SetResourceReference(Border.BackgroundProperty, "GlassBrush");
        // The sheet runs on under the findings; what is drawn on it does not.
        FindingsCard.SizeChanged += (_, _) => LeaveRoom();
        CoreHost.SizeChanged += (_, _) => LeaveRoom();
        ProgramsCard.SizeChanged += (_, _) => LeaveRoom();
        MakeViewButtons();
        MakeScene();
        MakeInspectorScroll();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                OpenPalette(this, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && PaletteLayer.Visibility == Visibility.Visible)
            {
                ClosePalette(this, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _pinned && _view == View.Scene) Select(null, pin: false);
        };
    }

    private bool _narrow;

    private void LeaveRoom()
    {
        double findings = FindingsCard.ActualWidth + FindingsCard.Margin.Left + FindingsCard.Margin.Right - SceneCard.Margin.Right;
        TitleBlock.Margin = new Thickness(0, 0, findings + 6, 10);
        ViewsCard.Margin = new Thickness(0, 12, findings + 10, 0);
        CoreView.Inset = new Thickness(0, 0, findings + ViewsRoom, 52);
        CoreView.Covered = ProgramsCard.Visibility == Visibility.Visible ? new Size(ProgramsCard.ActualWidth + 12, ProgramsCard.ActualHeight + 12) : default;
        double free = CoreHost.ActualWidth - findings;
        _narrow = free < 1140;
        ProgramsCard.Width = free < 960 ? 252 : 278;
    }

    private void PullClicked(object sender, RoutedEventArgs e)
    {
        CoreView.Pulled = !CoreView.Pulled;
        NamePull();
    }

    private void NamePull() => PullButton.Content = CoreView.Pulled ? "Put together" : "Pull apart";

    /// <summary>Keeps the newest catalog, watches and holds, which the collector sends only now and then.</summary>
    private void TakeControlParts(Snapshot s)
    {
        if (s.Catalog is { } catalog)
        {
            bool first = _catalog is null;
            _catalog = catalog;
            // The first list of figures gives the pages their names for things; later ones only change values.
            if (first && _view == View.Explore) ShowExplore();
            else if (_view == View.Explore && _received % 8 == 0 && !(_exploreBox?.IsKeyboardFocusWithin ?? false)) DrawExploreResults();
        }
        if (s.Watches is { } watches)
        {
            _watches = watches;
            if (_view == View.Watch) ShowWatch();
        }
        if (s.Holds is { } holds)
        {
            _holds = holds;
            if (_view == View.Watch) ShowWatch();
        }
        int busy = (_watches?.Running.Count ?? 0) + (_holds?.Held.Count ?? 0) + (_watches?.Alerts.Count(a => a.Firing) ?? 0);
        WatchTab.Content = busy > 0 ? $"Watch  {busy}" : "Watch";
    }

    private HashSet<string> WatchedNames() => new(_watches?.Running.Select(w => w.Program) ?? [], StringComparer.OrdinalIgnoreCase);

    private MetricInfo? Describe(string id) => _catalog?.Metrics.Find(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    // --- the list of programs beside the drawing ---

    private void ShowProgramList()
    {
        // Rebuilt each sample: a dozen short rows. In a small window fewer, so that the list stays clear of
        // the drawing; the rest still stand there with their names.
        ScenePrograms.Children.Clear();
        int rows = Math.Max(4, (int)((CoreHost.ActualHeight * (_narrow ? 0.36 : 0.39) - 75) / 23));
        int left = CoreView.Programs.Count - rows;
        ProgramsFoot.Text = left > 0 ? _look.Programs ? $"{left} more on the drawing. Click one to open it." : $"{left} more; Search finds them. Click one to open it." : "Click one to watch, chart or hold it.";
        foreach (var program in CoreView.Programs.Take(rows))
        {
            string state = program.Held ? "on hold" : program.Primary ? "in focus" : program.Watched ? "watched" : program.OnRecord ? "on record" : "";
            var line = new Grid { Margin = new Thickness(6, 3, 6, 3) };
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Solid(program.Color), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            var name = new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12.5, Foreground = Look.Solid(Look.Text) };
            name.Inlines.Add(Short(program.Name));
            if (state.Length > 0) name.Inlines.Add(new System.Windows.Documents.Run("  " + state) { Foreground = Look.Solid(Look.Mix(program.Color, Look.Dim, 0.35)), FontSize = 11 });
            var cpu = new TextBlock { Style = (Style)FindResource("Cell"), FontSize = 12, Text = $"{program.CpuPercent:0.0}%" };
            var memory = new TextBlock { Style = (Style)FindResource("Cell"), FontSize = 12, Text = SeriesChart.Say(program.PrivateBytes, "bytes") };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(cpu, 2);
            Grid.SetColumn(memory, 3);
            line.Children.Add(dot);
            line.Children.Add(name);
            line.Children.Add(cpu);
            line.Children.Add(memory);

            string tag = "app:" + program.Name;
            var row = new Button { Style = (Style)FindResource("GhostButton"), Content = line, Focusable = true };
            System.Windows.Automation.AutomationProperties.SetName(row, $"{Short(program.Name)}: {program.CpuPercent:0.0}% of the processor, {SeriesChart.Say(program.PrivateBytes, "bytes")} of memory");
            row.Click += (_, _) => Select(tag, pin: true);
            ScenePrograms.Children.Add(row);
        }
        ProgramsNote.Text = "CPU       memory";
    }

    /// <summary>The collector's time, as far as the window knows it: the demo runs on a clock of its own.</summary>
    private DateTimeOffset Clock() => _options.Demo && _latest is { } s ? s.Time : DateTimeOffset.Now;

    // --- the inspector ---

    private void Select(string? tag, bool pin)
    {
        // Clicking the pinned thing again lets it go.
        if (pin && _pinned && tag == _selected) tag = null;
        else if (tag == _selected && pin == _pinned) return;
        _selected = tag;
        _pinned = pin && tag is not null;
        _holdCheck = null;
        BuildInspector();
    }

    /// <summary>The inspector sits under the findings, which every page has; it belongs to the Cockpit alone.</summary>
    private void ShowInspector() => Inspector.Visibility = _selected is not null && _view == View.Scene ? Visibility.Visible : Visibility.Collapsed;

    private void BuildInspector()
    {
        InspectorBody.Children.Clear();
        _inspectorChart = null;
        _inspectorFigure = _inspectorStatus = null;
        _inspectorFacts = _inspectorActions = null;
        _inspectorSpikes = null;
        _why = null;
        _inspectorScroll?.ScrollToTop();
        if (_selected is not { } tag)
        {
            ShowInspector();
            return;
        }
        ShowInspector();

        bool program = tag.StartsWith("app:", StringComparison.Ordinal);
        string name = program ? tag[4..] : tag;
        var info = program ? null : Describe(tag);

        var head = new DockPanel();
        if (_pinned)
        {
            var close = new Button { Style = (Style)FindResource("GhostButton"), Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10, Foreground = Look.Solid(Look.Dim), Margin = new Thickness(7) }, ToolTip = "Close (Esc)" };
            System.Windows.Automation.AutomationProperties.SetName(close, "Close");
            close.Click += (_, _) => Select(null, pin: false);
            DockPanel.SetDock(close, Dock.Right);
            head.Children.Add(close);
        }
        _inspectorFigure = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Strong), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(_inspectorFigure, Dock.Right);
        head.Children.Add(_inspectorFigure);
        var title = new StackPanel();
        title.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 10.5, FontWeight = FontWeights.Bold, Text = program ? "PROGRAM" : (info?.Group ?? "FIGURE").ToUpperInvariant() });
        title.Children.Add(new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Strong), Text = program ? Short(name) : info?.Name ?? tag, TextTrimming = TextTrimming.CharacterEllipsis });
        head.Children.Add(title);
        InspectorBody.Children.Add(head);

        if (!program && info?.About is { Length: > 0 } about)
            InspectorBody.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Text = about });

        _inspectorFacts = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        InspectorBody.Children.Add(_inspectorFacts);
        // For a part that has users: what is using it, why, and what can be done (MainWindow.Why.cs).
        if (!program) AddWhy(tag);

        _inspectorChart = new SeriesChart { Height = 64, Detailed = false, Margin = new Thickness(0, 8, 0, 0) };
        InspectorBody.Children.Add(_inspectorChart);
        InspectorBody.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 10.5, Margin = new Thickness(0, 2, 0, 0), Text = program ? "last 5 minutes  ·  the first line is processor, the second memory" : "last 5 minutes" });
        if (!program) AddInspectorSpikes();

        _inspectorActions = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        InspectorBody.Children.Add(_inspectorActions);
        _inspectorStatus = new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        InspectorBody.Children.Add(_inspectorStatus);

        RefreshInspector(force: true);
    }

    /// <summary>Called each sample: brings the inspector's figures up to date, and its chart every few seconds.</summary>
    private void RefreshInspector(bool force = false)
    {
        if (_selected is not { } tag || _inspectorFigure is null || _latest is not { } s) return;
        bool program = tag.StartsWith("app:", StringComparison.Ordinal);
        string name = program ? tag[4..] : tag;

        if (program)
        {
            var parts = s.Processes.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var total = s.Programs.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            var held = _holds?.Held.Find(h => string.Equals(h.Program, name, StringComparison.OrdinalIgnoreCase));
            var watch = _watches?.Running.Find(w => string.Equals(w.Program, name, StringComparison.OrdinalIgnoreCase));
            _inspectorFigure.Text = parts.Count > 0 ? $"{parts.Sum(p => p.CpuPercent):0.0}%" : total is not null ? $"{total.CpuPercent:0.0}%" : "";
            _inspectorFacts!.Children.Clear();
            if (parts.Count == 0 && total is null && held is null) Fact("Not among the busiest programs right now.", "");
            else
            {
                // Only the heaviest processes are sent one by one; the totals by program count them all.
                Fact("Memory it has been promised (commit)", SeriesChart.Say(total?.PrivateBytes ?? Math.Max(parts.Sum(p => p.PrivateBytes), held?.PrivateBytes ?? 0), "bytes"));
                Fact("Of that, in RAM now", SeriesChart.Say(total?.WorkingSetBytes ?? (parts.Count > 0 ? parts.Sum(p => p.WorkingSetBytes) : held?.WorkingSetNowBytes ?? 0), "bytes"));
                if (parts.Count > 0 && parts.Max(p => p.GpuPercent) >= 1) Fact("Graphics card", $"{parts.Max(p => p.GpuPercent):0}%");
                if (total is not null || held is not null) Fact("Processes", (total?.Processes ?? held!.Processes).ToString());
                else Fact("Processes among the busiest", parts.Count.ToString());
            }
            if (held is not null) Fact("On hold since " + held.Since.ToLocalTime().ToString("HH:mm"), $"{SeriesChart.Say(Math.Max(0, held.WorkingSetBeforeBytes - held.WorkingSetNowBytes), "bytes")} out of its working set", Look.Held);
            if (watch is not null) Fact("Being watched", $"{Math.Max(0, watch.Minutes - (Clock() - watch.Start).TotalMinutes):0} min left", Look.Watched);
            ProgramActions(name, held, watch);
        }
        else
        {
            var info = Describe(tag);
            // From this very sample: the list of figures comes every few seconds, and would lag the drawing.
            double? now = MetricCatalog.TryParse(tag, out var metric) ? metric.Read(s) : info?.Latest;
            _inspectorFigure.Text = info is not null && now is { } v && double.IsFinite(v) ? SeriesChart.Say(v, info.Unit) : "";
            if (force) MetricActions(tag);
            RefreshWhy(s);
        }

        if (force || ++_inspectorAsked % 3 == 0) _ = FillInspectorChart(tag, program ? [$"app:{name}:cpu", $"app:{name}:private"] : [tag]);
    }

    private async Task FillInspectorChart(string tag, List<string> metrics)
    {
        var reply = await Ask(new Command { Kind = CommandKind.Query, Metrics = metrics, From = Clock().AddSeconds(-InspectorSeconds), MaxPointsWanted = 300 });
        // The answer may arrive after the pointer has moved on.
        if (tag == _selected && reply.Series is { } set) _inspectorChart?.Show(set);
    }

    private void Fact(string what, string value, Color? color = null)
    {
        var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
        var figure = new TextBlock { Style = (Style)FindResource("Cell"), FontSize = 12.5, Text = value, Foreground = color is { } c ? Look.Solid(c) : Look.Solid(Look.Text) };
        DockPanel.SetDock(figure, Dock.Right);
        line.Children.Add(figure);
        line.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 12.5, Text = what });
        _inspectorFacts!.Children.Add(line);
    }

    private void ProgramActions(string name, HoldRecord? held, WatchRecord? watch)
    {
        // Rebuilt only when what it offers changes, so a button is never swapped out from under the pointer.
        string shape = $"{held?.Id}|{watch?.Id}|{_holdCheck?.Program}|{_holdCheck?.Allowed}";
        if (_inspectorActions!.Tag as string == shape) return;
        _inspectorActions.Tag = shape;
        _inspectorActions.Children.Clear();

        var row = new WrapPanel();
        _inspectorActions.Children.Add(row);
        if (watch is null)
        {
            row.Children.Add(Act("Watch 15 min", () => StartWatch(name, 15)));
            row.Children.Add(Act("Watch 1 hour", () => StartWatch(name, 60)));
        }
        else row.Children.Add(Act("Stop watching", async () => Say((await Ask(new Command { Kind = CommandKind.WatchStop, Target = watch.Id })).Message)));

        if (held is not null)
        {
            row.Children.Add(Act("Release", async () => Say((await Ask(new Command { Kind = CommandKind.HoldRelease, Target = held.Id })).Message), primary: true));
        }
        else if (_holdCheck is { } check && string.Equals(check.Program, name, StringComparison.OrdinalIgnoreCase))
        {
            // The second press: the collector has said whether it may be held and what that means.
            _inspectorActions.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6), Foreground = Look.Solid(check.Allowed ? Look.Held : Look.Warn), Text = check.Allowed ? $"{check.Processes} processes, {SeriesChart.Say(check.WorkingSetBytes, "bytes")} in RAM. {check.Reason}" : check.Reason });
            if (check.Allowed)
            {
                var confirm = new WrapPanel();
                confirm.Children.Add(Act("Hold it now", async () =>
                {
                    var reply = await Ask(new Command { Kind = CommandKind.HoldStart, Program = name });
                    _holdCheck = null;
                    Say(reply.Message);
                }, primary: true));
                confirm.Children.Add(Act("Hold for 30 min", async () =>
                {
                    var reply = await Ask(new Command { Kind = CommandKind.HoldStart, Program = name, Minutes = 30 });
                    _holdCheck = null;
                    Say(reply.Message);
                }));
                confirm.Children.Add(Act("Cancel", () => { _holdCheck = null; RefreshInspector(); return Task.CompletedTask; }));
                _inspectorActions.Children.Add(confirm);
            }
        }
        else
        {
            row.Children.Add(Act("Hold…", async () =>
            {
                var reply = await Ask(new Command { Kind = CommandKind.HoldCheck, Program = name });
                _holdCheck = reply.HoldCheck ?? new HoldCheck { Program = name, Reason = reply.Message };
                RefreshInspector();
            }));
        }
        row.Children.Add(Act("Chart", () => { OpenInExplore([$"app:{name}:cpu", $"app:{name}:private"]); return Task.CompletedTask; }));
    }

    private void MetricActions(string id)
    {
        _inspectorActions!.Children.Clear();
        var row = new WrapPanel();
        row.Children.Add(Act("Open in Explore", () => { OpenInExplore([id]); return Task.CompletedTask; }));
        row.Children.Add(Act("Add to comparison", () => { ExploreAdd(id, replace: false); Say("Added to the comparison on the Explore page."); return Task.CompletedTask; }));
        _inspectorActions.Children.Add(row);
    }

    private async Task StartWatch(string program, double minutes)
    {
        var reply = await Ask(new Command { Kind = CommandKind.WatchStart, Program = program, Minutes = minutes });
        Say(reply.Ok ? $"Watching {Short(program)} for {minutes:0} minutes. The report will be on the Watch page." : reply.Message);
    }

    private void Say(string message)
    {
        if (_inspectorStatus is null) return;
        _inspectorStatus.Text = message;
        _inspectorStatus.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A small button for an action. Pressing it twice in a row is not possible: it is off until the answer is back.</summary>
    private Button Act(string text, Func<Task> action, bool primary = false)
    {
        var button = new Button
        {
            Style = (Style)FindResource(primary ? "TextButton" : "GhostButton"), Margin = new Thickness(0, 0, 6, 0),
            Content = primary ? text : new Border { BorderBrush = Look.Solid(Look.Edge), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(11, 5, 11, 6), Child = new TextBlock { Text = text, FontSize = 12.5, Foreground = Look.Solid(Look.Text) } },
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await action(); }
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private void OpenInExplore(IEnumerable<string> metrics)
    {
        bool first = true;
        foreach (string id in metrics)
        {
            ExploreAdd(id, replace: first);
            first = false;
        }
        ExploreTab.IsChecked = true;
    }

    // --- search ---

    private void OpenPalette(object sender, RoutedEventArgs e)
    {
        PaletteLayer.Visibility = Visibility.Visible;
        PaletteBox.Text = "";
        FillPalette("");
        PaletteBox.Focus();
    }

    private void ClosePalette(object sender, RoutedEventArgs e) => PaletteLayer.Visibility = Visibility.Collapsed;

    private void PaletteTyped(object sender, TextChangedEventArgs e) => FillPalette(PaletteBox.Text);

    private void PaletteKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Down or Key.Up && _paletteHits.Count > 0)
        {
            _paletteAt = (_paletteAt + (e.Key == Key.Down ? 1 : _paletteHits.Count - 1)) % _paletteHits.Count;
            DrawPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _paletteAt < _paletteHits.Count)
        {
            var hit = _paletteHits[_paletteAt];
            bool add = Keyboard.Modifiers == ModifierKeys.Control && hit.Add is not null;
            if (add) hit.Add!();
            else
            {
                ClosePalette(this, e);
                hit.Open();
            }
            e.Handled = true;
        }
    }

    private void FillPalette(string text)
    {
        text = text.Trim();
        _paletteHits.Clear();
        _paletteAt = 0;

        // Programs first when the text names one: "chrome" should reach Chrome before "chrome: handles".
        if (text.Length > 0 && _latest is { } s)
        {
            foreach (string program in s.Processes.Select(p => p.Name).Where(n => n.Contains(text, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(3))
            {
                string name = program;
                _paletteHits.Add((Short(name), "Program  ·  watch, chart or hold it", Look.Focus, () => { SceneTab.IsChecked = true; Select("app:" + name, pin: true); }, null));
            }
        }

        if (_catalog is { } catalog)
        {
            var found = text.Length == 0 ? catalog.Metrics.Where(m => m.Group != "Programs").Take(PaletteRows) : MetricCatalog.Search(text, catalog.Metrics, PaletteRows);
            foreach (var metric in found)
            {
                string id = metric.Id;
                string latest = metric.Latest is { } v ? SeriesChart.Say(v, metric.Unit) + "  ·  " : "";
                _paletteHits.Add((metric.Name, $"{latest}{metric.Group}  ·  {metric.About}", GroupColor(metric.Group), () => OpenInExplore([id]), () => ExploreAdd(id, replace: false)));
            }
        }

        foreach (var (title, tab) in ((string, RadioButton)[])[("Cockpit", SceneTab), ("Details", OverviewTab), ("Explore", ExploreTab), ("Watch", WatchTab), ("Memory", MemoryTab), ("Health", HealthTab), ("History", HistoryTab), ("Record", RecordTab), ("Setup", SetupTab)])
        {
            if (text.Length == 0 || !title.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            var target = tab;
            _paletteHits.Add((title, "Page", Look.Dim, () => target.IsChecked = true, null));
        }

        if (_paletteHits.Count > PaletteRows) _paletteHits.RemoveRange(PaletteRows, _paletteHits.Count - PaletteRows);
        DrawPalette();
    }

    private void DrawPalette()
    {
        PaletteResults.Children.Clear();
        if (_paletteHits.Count == 0)
        {
            PaletteResults.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Margin = new Thickness(4, 8, 0, 8), Text = _catalog is null ? "The list of figures has not arrived from the collector yet." : "Nothing by that name is being recorded." });
            return;
        }
        for (int i = 0; i < _paletteHits.Count; i++)
        {
            var hit = _paletteHits[i];
            var line = new DockPanel { Margin = new Thickness(8, 6, 8, 7) };
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Look.Solid(hit.Color), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            line.Children.Add(dot);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { FontSize = 14, Foreground = Look.Solid(Look.Strong), Text = hit.Title });
            text.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11.5, Text = hit.Detail, TextTrimming = TextTrimming.CharacterEllipsis });
            line.Children.Add(text);
            int index = i;
            // The chosen row gets a plate behind it. An element can only have one parent, so the row is given
            // either the line or the plate holding it, never the line twice.
            object content = i == _paletteAt ? new Border { Background = Look.Solid(Look.Track), CornerRadius = new CornerRadius(6), Child = line } : line;
            var row = new Button { Style = (Style)FindResource("GhostButton"), Content = content, Focusable = false, Background = Brushes.Transparent };
            row.Click += (_, e) =>
            {
                ClosePalette(this, e);
                _paletteHits[index].Open();
            };
            PaletteResults.Children.Add(row);
        }
    }

    private static Color GroupColor(string group) => group switch
    {
        "Processor" => Look.Cpu,
        "Graphics" => Look.Gpu,
        "Memory" => Look.Memory,
        "Disks" => Look.Disk,
        "Network" => Look.NetDown,
        "Frames" => Look.Frames,
        "Programs" => Look.Focus,
        _ => Look.Dim,
    };
}
