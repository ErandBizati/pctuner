using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Cleanup;
using PcTuner.Core.Storage;

namespace PcTuner.App;

/// <summary>
/// The Leftovers section of the Storage page, and the drive map's "Move to Recycle Bin…".
///
/// Nothing runs until "Look for leftovers" (or "Find") is pressed; the finder reads, on a background thread,
/// and changes nothing. Nothing is ever selected for the user: one item at a time is picked, and removing it
/// takes two presses, the first a preview that writes nothing, the second re-checking everything before Windows
/// is asked to move it to the Recycle Bin. There is no "remove all". The results are let go when the page is left.
///
/// Privacy: paths are shown on screen; the log gets counts and outcomes only (<see cref="LeftoverText.ForLog"/>).
/// </summary>
public partial class MainWindow
{
    private const double KindColumn = 112, SizeColumn = 92, AgeColumn = 84, SignsColumn = 86, ActionColumn = 106;

    // --- what the section knows, kept when the page is rebuilt for a new theme, let go when the page is left ---
    private ILeftoverSource? _leftoverSource;
    private LeftoverReport? _leftReport;
    private string? _leftTraceName;              // the program searched for, or null for the general look
    private List<LeftoverGroupView> _leftGroups = [];
    private readonly Dictionary<string, bool> _leftFolded = [];
    private readonly List<Leftover> _leftVisible = [];
    /// <summary>Each row's face by item id, so picking restyles two rows instead of making the list again.</summary>
    private readonly Dictionary<string, Border> _leftFaces = new(StringComparer.Ordinal);
    private Leftover? _leftPicked;
    private readonly TwoPress _leftPress = new();
    private CancellationTokenSource? _leftFind;
    private Task? _leftFindTask;
    private Task? _leftPressTask;
    private readonly Stopwatch _leftClock = new();
    private int _leftGeneration;
    private bool _leftHistory;

    // --- the drive map's two presses ---
    private readonly TwoPress _mapPress = new();
    private (string Path, bool Folder, long Bytes)? _mapPressTarget;
    private Task? _mapPressTask;
    /// <summary>What was moved from each drive since its map was made: the map is a copy and is not changed.</summary>
    private readonly Dictionary<char, HashSet<string>> _mapGone = [];

    // --- the section itself, made again when the theme changes ---
    private StackPanel? _leftRows, _leftSide;
    private TextBlock? _leftStatus;
    private bool _leftCancelled;
    private Border? _leftOverlay;
    private Grid? _leftHeader;
    private TextBox? _leftTraceBox;
    private Button? _leftLookButton, _leftHistoryButton;
    private System.Windows.Threading.DispatcherTimer? _leftTicker;
    private FrameworkElement? _leftPressHolder, _mapPressHolder;

    private ILeftoverSource Leftovers => _leftoverSource ??= _options.Demo ? new DemoLeftovers() : new RealLeftovers(new WindowInteropHelper(this).Handle);

    // ===================================================================== the section

    partial void FillLeftovers(Grid host)
    {
        host.Children.Clear();
        host.ColumnDefinitions.Clear();
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidePanel) });

        var dock = new DockPanel();

        // The two ways in: the general look, and one program's traces.
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        _leftHistoryButton = Act("History", () => { _leftHistory = !_leftHistory; ShowLeftovers(); return Task.CompletedTask; });
        _leftHistoryButton.Margin = new Thickness(8, 0, 0, 0);
        _leftHistoryButton.VerticalAlignment = VerticalAlignment.Center;
        _leftHistoryButton.ToolTip = "What PcTuner has removed so far, when, and how it went (the removal log, cleanup.json).";
        DockPanel.SetDock(_leftHistoryButton, Dock.Right);
        bar.Children.Add(_leftHistoryButton);

        var trace = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        trace.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), Text = "Find everything left by" });
        _leftTraceBox = Field(190, "A program's name, as Installed apps shows it or as you remember it");
        _leftTraceBox.Margin = new Thickness(0);
        _leftTraceBox.MaxLength = 100;
        _leftTraceBox.Text = _leftTraceName ?? "";
        System.Windows.Automation.AutomationProperties.SetName(_leftTraceBox, "Find everything left by this program");
        var box = _leftTraceBox;
        box.KeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter) return;
            e.Handled = true;
            _ = StartFind(box.Text);
        };
        trace.Children.Add(box);
        var findTraces = Act("Find", () => StartFind(box.Text));
        findTraces.Margin = new Thickness(6, 0, 0, 0);
        trace.Children.Add(findTraces);
        DockPanel.SetDock(trace, Dock.Right);
        bar.Children.Add(trace);

        _leftLookButton = Act("Look for leftovers", () => StartFind(null), primary: true);
        _leftLookButton.HorizontalAlignment = HorizontalAlignment.Left;
        _leftLookButton.VerticalAlignment = VerticalAlignment.Center;
        bar.Children.Add(_leftLookButton);
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        _leftStatus = new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_leftStatus, Dock.Top);
        dock.Children.Add(_leftStatus);

        _leftHeader = LeftColumns();
        foreach (var (column, text, right) in ((int, string, bool)[])[(0, "Item", false), (1, "Kind", false), (2, "Size", true), (3, "Last change", true), (4, "Signs", false), (5, "Can be done", false)])
        {
            var label = new TextBlock { Style = (Style)FindResource("Label"), Text = text, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left, Margin = right ? new Thickness(0, 0, 14, 0) : new Thickness(0) };
            Grid.SetColumn(label, column);
            _leftHeader.Children.Add(label);
        }
        _leftHeader.Margin = new Thickness(6, 0, 16, 4);
        DockPanel.SetDock(_leftHeader, Dock.Top);
        dock.Children.Add(_leftHeader);

        var area = new Grid();
        _leftRows = new StackPanel();
        area.Children.Add(new ScrollViewer { Content = _leftRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, -6, 0), Padding = new Thickness(0, 0, 6, 0) });
        _leftOverlay = new Border
        {
            Background = Look.Solid(Theme.Hex(Theme.Current.Raised)), BorderBrush = Look.Solid(Look.Edge), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(22, 18, 22, 18), MaxWidth = 500,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        area.Children.Add(_leftOverlay);
        dock.Children.Add(area);

        host.Children.Add(new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 10, 10), Child = dock });

        _leftSide = new StackPanel();
        var side = new Border
        {
            Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 10, 12),
            Child = new ScrollViewer { Content = _leftSide, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
        };
        Grid.SetColumn(side, 1);
        host.Children.Add(side);

        ShowLeftovers();
    }

    private static Grid LeftColumns()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(KindColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SizeColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(AgeColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SignsColumn) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ActionColumn) });
        return grid;
    }

    /// <summary>The page's heading while this section is on screen.</summary>
    private (string Title, string Detail) LeftoversHead()
    {
        const string rule = "Nothing is selected for you: one item at a time, two presses, and only to the Recycle Bin.";
        if (_leftHistory) return ("Removal history", "Every removal is written to the log before anything is moved.");
        if (_leftFind is not null) return (_leftTraceName is { } n ? $"Looking for traces of {n}…" : "Looking for leftovers…", "Reading only: nothing is changed.");
        if (_leftReport is not { } report) return ("Leftovers", "What programs no longer installed leave behind. Nothing runs until you ask.");
        int count = report.Items.Count;
        string items = count == 1 ? "1 item" : $"{count:N0} items";
        return (_leftTraceName is { } name ? $"{items} found for “{name}”" : $"{items} left behind by programs no longer installed", rule);
    }

    /// <summary>Everything in the section, from what it knows. Cheap enough to call after any change.</summary>
    private void ShowLeftovers()
    {
        if (_leftRows is null || _leftSide is null) return;
        ShowStorageHead();
        bool running = _leftFind is not null;
        if (_leftLookButton is not null)
        {
            // Before the first look the overlay holds the button; afterwards this one looks again.
            _leftLookButton.IsEnabled = !running;
            _leftLookButton.Visibility = _leftReport is null && !running && !_leftHistory ? Visibility.Hidden : Visibility.Visible;
            _leftLookButton.Content = _leftReport is null ? "Look for leftovers" : "Look again";
        }
        if (_leftHistoryButton?.Content is Border { Child: TextBlock historyWord }) historyWord.Text = _leftHistory ? "Back to the list" : "History";

        if (_leftHistory)
        {
            ShowLeftHistory();
            ShowLeftSide();
            return;
        }
        _leftHeader!.Visibility = _leftReport is { Items.Count: > 0 } && !running ? Visibility.Visible : Visibility.Collapsed;
        ShowLeftStatus();
        ShowLeftRows();
        ShowLeftOverlay();
        ShowLeftSide();
    }

    private void ShowLeftStatus()
    {
        if (_leftStatus is null) return;
        if (_leftReport is not { } report || _leftFind is not null)
        {
            bool cancelled = _leftCancelled && _leftFind is null;
            _leftStatus.Text = cancelled ? "Cancelled before anything was found; nothing was changed." : "";
            _leftStatus.Visibility = cancelled ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        var parts = new List<string>();
        string what = _leftTraceName is { } name ? $"Searched for “{name}”" : $"Looked through {report.ProgramsSeen:N0} installed programs and {report.FoldersSeen:N0} folders";
        parts.Add($"{what} in {report.Elapsed.TotalSeconds:0.0} s; nothing was changed.");
        if (_leftGroups.Count > 0)
            parts.Add("Click an item for the facts behind it. “Possible” means something points the other way: read the evidence first.");
        parts.AddRange(report.Notes);
        _leftStatus.Text = string.Join("  ", parts);
        _leftStatus.Visibility = Visibility.Visible;
    }

    private bool Folded(LeftoverGroupView group) => _leftFolded.TryGetValue(group.Name, out bool folded) ? folded : group.FoldedByDefault;

    private void ShowLeftRows()
    {
        var rows = _leftRows!;
        rows.Children.Clear();
        _leftVisible.Clear();
        _leftFaces.Clear();
        if (_leftReport is null || _leftFind is not null || _leftHistory) return;
        var now = DateTime.UtcNow;
        foreach (var group in _leftGroups)
        {
            bool folded = Folded(group);
            rows.Children.Add(GroupHeading(group, folded));
            if (group.FoldedByDefault)
                rows.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(30, 0, 12, 6), Text = LeftoverText.FoldedNote });
            if (folded) continue;
            foreach (var item in group.Items)
            {
                _leftVisible.Add(item);
                rows.Children.Add(LeftRow(item, now));
            }
        }
        if (_leftGroups.Count == 0)
            rows.Children.Add(Empty(_leftTraceName is null
                ? "Nothing found. Every folder, entry, service, task, start-up entry and shortcut PcTuner looked at belongs to something installed or still in use."
                : "Nothing found under that name. Try a shorter part of it, or the publisher's name."));
    }

    private Button GroupHeading(LeftoverGroupView group, bool folded)
    {
        var line = new DockPanel { Margin = new Thickness(2, 0, 4, 0) };
        var summary = new TextBlock { Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, Text = LeftoverText.GroupSummary(group) };
        DockPanel.SetDock(summary, Dock.Right);
        line.Children.Add(summary);
        line.Children.Add(new TextBlock
        {
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 10, Width = 22, VerticalAlignment = VerticalAlignment.Center,
            Foreground = Look.Solid(Look.Dim), Text = folded ? "" : "",
        });
        line.Children.Add(new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), VerticalAlignment = VerticalAlignment.Center, Text = group.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        var face = new Border { Child = line, CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 7, 6, 7), Margin = new Thickness(0, 6, 0, 2), Background = Look.Solid(Look.Well) };
        var button = new Button { Style = (Style)FindResource("GhostButton"), Content = face, ToolTip = folded ? "Show these items" : "Hide these items" };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{group.Name}: {LeftoverText.GroupSummary(group)}, {(folded ? "folded" : "open")}");
        string name = group.Name;
        button.Click += (_, _) =>
        {
            _leftFolded[name] = !folded;
            ShowLeftRows();
        };
        return button;
    }

    private Button LeftRow(Leftover item, DateTime now)
    {
        var grid = LeftColumns();
        grid.Height = 26;
        TextBlock Cell(int column, string text, Color color, bool right = false)
        {
            var t = new TextBlock
            {
                Style = (Style)FindResource(right ? "Cell" : "Detail"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Solid(color), Text = text,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = right ? new Thickness(0, 0, 14, 0) : new Thickness(0, 0, 8, 0),
            };
            Grid.SetColumn(t, column);
            grid.Children.Add(t);
            return t;
        }
        Cell(0, item.Title, Look.Text).ToolTip = item.Path ?? item.Registry ?? item.Title;
        Cell(1, LeftoverText.Kind(item.Kind), Look.Dim);
        Cell(2, LeftoverText.Size(item), Look.Text, right: true);
        var age = Cell(3, item.LastChangeUtc is { } t ? StorageText.AgeShort(t, now) : "", Look.Dim, right: true);
        if (item.LastChangeUtc is { } changed) age.ToolTip = "Last change " + StorageText.Age(changed, now);
        Cell(4, LeftoverText.Confidence(item.Confidence), item.Confidence == Confidence.Strong ? Look.Text : Look.Dim);
        bool offered = item.Action is LeftoverAction.Recycle or LeftoverAction.RemoveRunValue;
        Cell(5, LeftoverText.ActionShort(item), offered ? Look.Focus : Look.Dim);

        var face = new Border { Child = grid, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0, 6, 0), BorderThickness = new Thickness(2, 0, 0, 0) };
        StyleLeftFace(face, _leftPicked is { } p && p.Id == item.Id);
        _leftFaces[item.Id] = face;
        var button = new Button { Style = (Style)FindResource("GhostButton"), Content = face };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{item.Title}, {LeftoverText.Kind(item.Kind)}, {LeftoverText.Confidence(item.Confidence)}");
        button.Click += (_, _) => PickLeftover(item);
        return button;
    }

    private void ShowLeftOverlay()
    {
        if (_leftOverlay is null) return;
        var body = new StackPanel();
        if (_leftFind is not null)
        {
            body.Children.Add(new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = _leftTraceName is { } n ? $"Looking for traces of {n}…" : "Looking for leftovers…" });
            body.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0),
                Text = $"Reading installed programs, folders, services, tasks, start-up entries and shortcuts. {_leftClock.Elapsed.TotalSeconds:0} s so far; usually about 5. Nothing is changed.",
            });
            body.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 12, 0, 0), Foreground = Look.Solid(Look.Focus), Background = Look.Solid(Look.Track), BorderThickness = new Thickness(0) });
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Act("Cancel", () => { CancelFind(); return Task.CompletedTask; }));
            body.Children.Add(row);
        }
        else if (_leftReport is null)
        {
            body.Children.Add(new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = "Look for leftovers?" });
            body.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0), Text = LeftoverText.WhatItReads });
            body.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 8, 0, 0),
                Text = "Nothing is selected for you and nothing is removed without two presses. Files and folders only ever go to the Recycle Bin; services, tasks and machine-wide entries get the exact steps instead.",
            });
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            row.Children.Add(Act("Look for leftovers", () => StartFind(null), primary: true));
            body.Children.Add(row);
        }
        else
        {
            _leftOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        _leftOverlay.Child = body;
        _leftOverlay.Visibility = Visibility.Visible;
    }

    // ===================================================================== finding

    /// <summary>Runs the finder (or, with a name, the trace search) on a background thread. Completes when it is done.</summary>
    private Task StartFind(string? programName)
    {
        if (_leftFind is not null) return _leftFindTask ?? Task.CompletedTask;
        if (_leftPress.Locked) return Task.CompletedTask;
        string? name = programName?.Trim();
        if (programName is not null && string.IsNullOrEmpty(name)) return Task.CompletedTask;

        var source = Leftovers;
        var stop = new CancellationTokenSource();
        int generation = ++_leftGeneration;
        _leftFind = stop;
        _leftCancelled = false;
        _leftTraceName = name;
        _leftHistory = false;
        _leftReport = null;
        _leftGroups = [];
        _leftPicked = null;
        _leftPress.Show(null);
        _leftClock.Restart();
        StartLeftTicker();
        ShowLeftovers();

        _leftFindTask = Task.Run(() =>
        {
            // Below normal, as the design asks: the finder gives way to whatever the PC is doing.
            var thread = Thread.CurrentThread;
            var before = thread.Priority;
            thread.Priority = ThreadPriority.BelowNormal;
            try
            {
                return name is null ? source.FindLeftovers(stop.Token) : source.FindTraces(name, stop.Token);
            }
            catch (OperationCanceledException)
            {
                return new LeftoverReport { Cancelled = true, Notes = ["Cancelled before anything was found."] };
            }
            finally
            {
                thread.Priority = before;
            }
        }).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            stop.Dispose();
            if (generation != _leftGeneration) return; // left the page, or a new search started
            _leftFind = null;
            _leftClock.Stop();
            StopLeftTicker();
            if (t.IsFaulted)
            {
                var e = t.Exception?.InnerException;
                Log.Error(StorageText.ForLog($"leftovers: the search failed ({e?.GetType().Name}: {e?.Message})"));
                _leftReport = new LeftoverReport { Notes = [$"The search stopped with an error ({e?.GetType().Name}); nothing was changed."] };
            }
            else _leftReport = t.Result;
            _leftGroups = LeftoverList.Group(_leftReport.Items);
            Log.Info("leftovers: " + (name is null ? "look" : "trace search") + ": " + LeftoverText.ForLog(_leftGroups, _leftReport));
            if (_leftReport is { Cancelled: true, Items.Count: 0 })
            {
                // Cancelled before anything was found: back to the start, not an empty list that reads like "nothing found".
                _leftReport = null;
                _leftGroups = [];
                _leftCancelled = true;
            }
            ShowLeftovers();
        }).Task, TaskScheduler.Default).Unwrap();
        return _leftFindTask;
    }

    private void CancelFind()
    {
        if (_leftFind is not { } stop) return;
        Log.Info("leftovers: cancel asked");
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void StartLeftTicker()
    {
        _leftTicker ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _leftTicker.Tick -= LeftTick;
        _leftTicker.Tick += LeftTick;
        _leftTicker.Start();
    }

    private void StopLeftTicker() => _leftTicker?.Stop();

    private void LeftTick(object? sender, EventArgs e)
    {
        if (_leftFind is null || _view != View.Storage || _storageSection != StorageSection.Leftovers) return;
        ShowLeftOverlay();
    }

    /// <summary>The page was left: the search stops and what it found is let go. A second press already running finishes.</summary>
    private void LeaveLeftovers()
    {
        _leftGeneration++;
        CancelFind();
        _leftFind = null;
        _leftFindTask = null;
        StopLeftTicker();
        _leftReport = null;
        _leftGroups = [];
        _leftVisible.Clear();
        _leftFolded.Clear();
        _leftHistory = false;
        _leftCancelled = false;
        if (!_leftPress.Locked)
        {
            _leftPicked = null;
            _leftPress.Show(null);
        }
        if (!_mapPress.Locked)
        {
            _mapPressTarget = null;
            _mapPress.Show(null);
        }
        _leftRows?.Children.Clear();
        _leftSide?.Children.Clear();
    }

    // ===================================================================== the item picked

    private static void StyleLeftFace(Border face, bool picked)
    {
        face.Background = Look.Solid(picked ? Look.Well : Colors.Transparent);
        face.BorderBrush = Look.Solid(picked ? Look.Focus : Colors.Transparent);
    }

    private void PickLeftover(Leftover item)
    {
        if (_leftPress.Locked) return; // the second press is running: its answer comes first
        // Only the row picked before and the one picked now change; the list is not made again.
        if (_leftPicked is { } old && _leftFaces.TryGetValue(old.Id, out var before)) StyleLeftFace(before, false);
        _leftPicked = item;
        if (_leftFaces.TryGetValue(item.Id, out var now)) StyleLeftFace(now, true);
        _leftPress.Show(item.Id);
        ShowLeftSide();
    }

    private void ShowLeftSide()
    {
        var side = _leftSide!;
        side.Children.Clear();
        _leftPressHolder = null;
        if (_leftPicked is not { } item)
        {
            side.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "THE ITEM PICKED" });
            side.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0),
                Text = "Click an item in the list to see where it is, the facts behind it, and what can be done about it.",
            });
            side.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 10, 0, 0),
                Text = "Nothing is ever selected for you, and there is no “remove all”: each item is looked at and removed on its own, in two presses.",
            });
            return;
        }

        var now = DateTime.UtcNow;
        side.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = $"{LeftoverText.Kind(item.Kind).ToUpperInvariant()}  ·  {LeftoverText.Confidence(item.Confidence).ToUpperInvariant()}" });
        side.Children.Add(new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, Text = item.Title });
        string where = LeftoverWhere(item);
        if (where.Length > 0) side.Children.Add(PathText(where));

        var facts = FactGrid();
        if (LeftoverText.Size(item) is { Length: > 0 } size) AddFact(facts, "Size", item.FileCount is { } files ? $"{size} in {files:N0} file{(files == 1 ? "" : "s")}" : size);
        if (item.LastChangeUtc is { } changed) AddFact(facts, "Last change", $"{changed.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)} ({StorageText.Age(changed, now)})");
        AddFact(facts, "Signs", item.Confidence == Confidence.Strong ? "Clear signs: the facts point the same way." : "Possible: something points the other way, or programs keep data here without an entry.");
        AddFact(facts, "Can be done", LeftoverText.ActionLong(item));
        side.Children.Add(facts);

        if (item.Evidence.Count > 0)
        {
            side.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "WHY IT IS LISTED", Margin = new Thickness(0, 12, 0, 2) });
            foreach (string sentence in item.Evidence) side.Children.Add(Bullet(sentence));
        }

        var said = Said();
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (item.Path is { } path && OffersExplorer(item))
            actions.Children.Add(Act("Open in Explorer", () => { PageSay(said, OpenInExplorer(path), false); return Task.CompletedTask; }));
        if (where.Length > 0)
            actions.Children.Add(Act(item.Path is null || item.ValueName is not null ? "Copy" : "Copy path", () => { PageSay(said, CopyPath(where), true); return Task.CompletedTask; }));
        if (LeftoverText.OffersInstalledApps(item))
            actions.Children.Add(Act("Open Installed apps", () => { PageSay(said, OpenInstalledApps(), false); return Task.CompletedTask; }));
        foreach (UIElement child in actions.Children)
            if (child is Button b) b.Margin = new Thickness(0, 6, 6, 0);
        if (actions.Children.Count > 0) side.Children.Add(actions);
        side.Children.Add(said);

        switch (item.Action)
        {
            case LeftoverAction.Recycle or LeftoverAction.RemoveRunValue:
            {
                var panel = PressPanel(_leftPress, LeftoverText.FirstPress(item), item.Action == LeftoverAction.RemoveRunValue,
                    () => PressFirst(item), PressSecond, () => { _leftPress.Keep(); ShowLeftSide(); });
                side.Children.Add(panel);
                _leftPressHolder = panel as FrameworkElement;
                break;
            }
            case LeftoverAction.ManualStep:
            {
                var step = Item(item.NeedsAdministrator ? Look.Warn : Look.Info);
                step.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = item.NeedsAdministrator ? "WHAT TO DO  ·  NEEDS AN ADMINISTRATOR" : "WHAT TO DO" });
                step.Children.Add(Words(item.ManualStep));
                if (item.NeedsAdministrator)
                    step.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 6, 0, 0), Text = "This needs an administrator. PcTuner never asks for administrator rights, so it shows the step instead of doing it." });
                side.Children.Add(Spaced(Framed(step)));
                break;
            }
            default:
            {
                var why = Item(Look.Faint);
                why.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "WHY NOTHING IS OFFERED" });
                why.Children.Add(Words(item.ManualStep.Length > 0 ? item.ManualStep : "There is nothing PcTuner can safely do about this one."));
                side.Children.Add(Spaced(Framed(why)));
                break;
            }
        }
    }

    private static string LeftoverWhere(Leftover item) =>
        item.ValueName is { } value && item.Registry is { } key ? $"{key}\\{value}  =  {item.ValueData}"
        : item.Path ?? item.Registry ?? "";

    private static bool OffersExplorer(Leftover item) =>
        item.Kind is LeftoverKind.ProgramFolder or LeftoverKind.Shortcut or LeftoverKind.InstalledProgram or LeftoverKind.DriveMapItem
        || (item.Kind == LeftoverKind.StartupEntry && item.ValueName is null);

    private static TextBox PathText(string text) => new()
    {
        Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
        Foreground = Look.Solid(Look.Dim), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(-2, 3, 0, 0),
    };

    private static Grid FactGrid()
    {
        var facts = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        return facts;
    }

    private void AddFact(Grid facts, string what, string value)
    {
        int at = facts.RowDefinitions.Count;
        facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Style = (Style)FindResource("Label"), Text = what, Margin = new Thickness(0, 2, 0, 2) };
        Grid.SetRow(label, at);
        facts.Children.Add(label);
        var text = new TextBlock { Style = (Style)FindResource("Detail"), Foreground = Look.Solid(Look.Text), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, Text = value, Margin = new Thickness(0, 2, 0, 2) };
        Grid.SetRow(text, at);
        Grid.SetColumn(text, 1);
        facts.Children.Add(text);
    }

    private TextBlock Words(string text) =>
        new() { Style = (Style)FindResource("Detail"), Foreground = Look.Solid(Look.Text), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 18, Margin = new Thickness(0, 4, 0, 0), Text = text };

    private UIElement Bullet(string text)
    {
        var grid = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock { Text = "•", Foreground = Look.Solid(Look.Dim), FontSize = 12.5 });
        var words = new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 18, Text = text };
        Grid.SetColumn(words, 1);
        grid.Children.Add(words);
        return grid;
    }

    private static Border Spaced(Border framed)
    {
        framed.Margin = new Thickness(0, 12, 0, 0);
        return framed;
    }

    // ===================================================================== two presses

    /// <summary>
    /// The two presses as a panel: the first-press button; then what would happen, with "Move it" and "Keep it";
    /// then "checking again…"; then the outcome in words. Shared by the leftovers and the drive map.
    /// </summary>
    private UIElement PressPanel(TwoPress press, string firstLabel, bool runValue, Func<Task> first, Func<Task> second, Action keep)
    {
        var holder = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        switch (press.State)
        {
            case PressState.Idle:
            {
                var button = Act(firstLabel, first);
                button.HorizontalAlignment = HorizontalAlignment.Left;
                button.ToolTip = "Shows exactly what would happen. Nothing is changed by this press.";
                holder.Children.Add(button);
                holder.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Text = "This press only looks. Nothing is changed until you confirm." });
                break;
            }
            case PressState.Previewing:
                holder.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "Looking at it again…" });
                break;
            case PressState.Previewed or PressState.Removing when press.Preview is { } preview:
            {
                bool removing = press.State == PressState.Removing;
                var box = Item(preview.Allowed ? Look.Focus : Look.Warn);
                box.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = preview.Allowed ? "WHAT THE SECOND PRESS WILL DO" : "NOT OFFERED" });
                box.Children.Add(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, Text = LeftoverText.OutcomeTitle(preview.Outcome, runValue) });
                // The engine's sentence names the exact path, file count and size, where it goes and any warning.
                box.Children.Add(Words(preview.Message));
                if (preview.Allowed)
                {
                    string read = preview.LastChangeUtc is { } changed ? $"Read again just now: last change {changed.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture)} ({StorageText.Age(changed, DateTime.UtcNow)}). " : "Read again just now. ";
                    box.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 6, 0, 0), Text = read + "The second press checks everything once more before anything is moved." });
                }
                var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                if (preview.Allowed)
                {
                    var move = Act(runValue ? "Remove it" : "Move it", second, primary: true);
                    move.IsEnabled = !removing;
                    move.Margin = new Thickness(0, 0, 8, 0);
                    row.Children.Add(move);
                }
                var keepButton = Act(preview.Allowed ? "Keep it" : "Close", () => { keep(); return Task.CompletedTask; });
                keepButton.IsEnabled = !removing;
                row.Children.Add(keepButton);
                box.Children.Add(row);
                if (removing) box.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Margin = new Thickness(0, 8, 0, 0), Text = "Checking again…" });
                holder.Children.Add(Framed(box));
                break;
            }
            case PressState.Done when press.Result is { } result:
            {
                var box = Item(LeftoverText.Good(result.Outcome) ? Look.Good : Look.Warn);
                box.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "WHAT HAPPENED" });
                box.Children.Add(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap, Text = LeftoverText.OutcomeTitle(result.Outcome, runValue) });
                box.Children.Add(Words(LeftoverText.OutcomeDetail(result.Outcome, result.Message)));
                var said = Said();
                var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                if (!runValue && result.Outcome is CleanupOutcome.Removed or CleanupOutcome.PartlyRemoved)
                    row.Children.Add(Act("Open Recycle Bin", () => { PageSay(said, OpenRecycleBin(), false); return Task.CompletedTask; }));
                if (runValue && result.Outcome == CleanupOutcome.Removed && result.Entry is { } entry)
                    row.Children.Add(Act("Put it back", () => PutBack(entry.Id, said)));
                row.Children.Add(Act("Close", () => { keep(); return Task.CompletedTask; }));
                foreach (UIElement child in row.Children)
                    if (child is Button b) b.Margin = new Thickness(0, 0, 6, 0);
                box.Children.Add(row);
                box.Children.Add(said);
                holder.Children.Add(Framed(box));
                break;
            }
        }
        return holder;
    }

    /// <summary>The first press for the item on screen: a preview on a background thread. Writes nothing.</summary>
    private Task PressFirst(Leftover item)
    {
        if (!_leftPress.BeginPreview(item.Id)) return Task.CompletedTask;
        var source = Leftovers;
        ShowLeftSide();
        _leftPressTask = Task.Run(() => source.Preview(item)).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            var preview = t.IsFaulted
                ? new CleanupPreview { Allowed = false, ItemId = item.Id, Title = item.Title, Outcome = CleanupOutcome.Failed, Message = $"It could not be looked at ({t.Exception?.InnerException?.GetType().Name}). Nothing was changed." }
                : t.Result;
            if (!_leftPress.Previewed(item.Id, preview)) return;
            Log.Info($"leftovers: preview of a {item.Kind}: {preview.Outcome}");
            if (_leftPicked?.Id == item.Id && _leftSide is not null)
            {
                ShowLeftSide();
                ShowPressPanel();
            }
        }).Task, TaskScheduler.Default).Unwrap();
        return _leftPressTask;
    }

    /// <summary>The second press: the engine checks everything again (about 2 seconds) and acts.</summary>
    private Task PressSecond()
    {
        if (_leftPicked is not { } item || !_leftPress.BeginRemove()) return Task.CompletedTask;
        var source = Leftovers;
        ShowLeftSide();
        _leftPressTask = Task.Run(() => source.Remove(item)).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            var result = t.IsFaulted
                ? new CleanupResult { Success = false, Outcome = CleanupOutcome.Failed, Message = $"The removal stopped with an error ({t.Exception?.InnerException?.GetType().Name}). Look in the Recycle Bin and the history for what happened." }
                : t.Result;
            _leftPress.Finished(result);
            Log.Info($"leftovers: removal of a {item.Kind}: {result.Outcome}");
            if (LeftoverText.Gone(result.Outcome) && _leftReport is { } report)
            {
                _leftReport = new LeftoverReport
                {
                    Items = [.. report.Items.Where(i => i.Id != item.Id)], Elapsed = report.Elapsed, Notes = report.Notes, Cancelled = report.Cancelled,
                    StoppedAtTimeLimit = report.StoppedAtTimeLimit, ProgramsSeen = report.ProgramsSeen, FoldersSeen = report.FoldersSeen,
                };
                _leftGroups = LeftoverList.Group(_leftReport.Items);
            }
            ShowLeftovers();
            ShowPressPanel();
        }).Task, TaskScheduler.Default).Unwrap();
        return _leftPressTask;
    }

    /// <summary>Scrolls the side panel so what the press says is in view.</summary>
    private void ShowPressPanel()
    {
        if (_leftPressHolder is { } holder)
            Dispatcher.BeginInvoke(() => holder.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private async Task PutBack(string entryId, TextBlock said)
    {
        var source = Leftovers;
        var result = await Task.Run(() => source.PutBack(entryId));
        Log.Info($"leftovers: put back: {result.Outcome}");
        PageSay(said, $"{LeftoverText.OutcomeTitle(result.Outcome, true)}. {result.Message}", result.Success);
    }

    // ===================================================================== history

    private void ShowLeftHistory()
    {
        _leftOverlay!.Visibility = Visibility.Collapsed;
        _leftHeader!.Visibility = Visibility.Collapsed;
        var rows = _leftRows!;
        rows.Children.Clear();
        _leftVisible.Clear();
        IReadOnlyList<CleanupEntry> history;
        try
        {
            history = Leftovers.History;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            history = [];
        }
        _leftStatus!.Text = history.Count == 0
            ? "Nothing has been removed yet. Every removal is written here first: what, where, how large, why, and how it went."
            : $"{history.Count:N0} removal{(history.Count == 1 ? "" : "s")}, newest first. Files and folders are put back from the Recycle Bin; a removed start-up entry can be put back here.";
        _leftStatus.Visibility = Visibility.Visible;
        foreach (var entry in history.Take(200))
        {
            var body = Item(entry.State is CleanupState.Done or CleanupState.PutBack ? Look.Good : Look.Warn);
            var top = new DockPanel();
            var when = new TextBlock { Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Text = entry.Time.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture) };
            DockPanel.SetDock(when, Dock.Right);
            top.Children.Add(when);
            top.Children.Add(new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), TextTrimming = TextTrimming.CharacterEllipsis, Text = $"{entry.Title}  ·  {LeftoverText.HistoryState(entry)}" });
            body.Children.Add(top);
            string where = entry.Path ?? (entry.ValueName is { } v ? $"{entry.RunKey} value \"{v}\" = {entry.ValueData}" : "");
            if (where.Length > 0) body.Children.Add(PathText(where + (entry.SizeBytes is { } b ? $"  ·  {(entry.SizeIsLowerBound ? "at least " : "")}{StorageText.Size(b)}" : "")));
            if (entry.Outcome.Length > 0) body.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 3, 0, 0), Text = entry.Outcome });
            if (entry.Action == LeftoverAction.RemoveRunValue && entry.State is CleanupState.Done or CleanupState.Interrupted)
            {
                var said = Said();
                var put = Act("Put it back", () => PutBack(entry.Id, said));
                put.HorizontalAlignment = HorizontalAlignment.Left;
                put.Margin = new Thickness(0, 6, 0, 0);
                body.Children.Add(put);
                body.Children.Add(said);
            }
            rows.Children.Add(Framed(body));
        }
    }

    // ===================================================================== opening things

    private string OpenInstalledApps()
    {
        if (Leftovers.Pretend) return "In the demo nothing is opened.";
        try
        {
            // A settings page by its fixed address: nothing here comes from a file or the pipe.
            Process.Start(new ProcessStartInfo(CleanupEngine.InstalledAppsUri) { UseShellExecute = true })?.Dispose();
            return "";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Installed apps could not be opened ({e.GetType().Name}). Open Settings, Apps, Installed apps.";
        }
    }

    private string OpenRecycleBin()
    {
        if (Leftovers.Pretend) return "In the demo nothing is opened.";
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, CleanupEngine.RecycleBinShellPath) { UseShellExecute = false })?.Dispose();
            return "";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"The Recycle Bin could not be opened ({e.GetType().Name}).";
        }
    }

    // ===================================================================== the drive map's "Move to Recycle Bin…"

    /// <summary>What can be moved for the item picked on the map: a folder below the root, or a file; not the smaller files lumped together.</summary>
    private static (string Path, bool Folder, long Bytes)? MapPickedPath(DriveMap map, (int Folder, int File) picked)
    {
        var (folder, file) = picked;
        if (file == -2 || folder < 0 || folder >= map.Folders.Count) return null;
        var f = map.Folders[folder];
        if (file == -1) return folder == 0 ? null : (map.PathOf(folder), true, f.TotalBytes);
        return file < f.Files.Count ? (StorageText.Join(map.PathOf(folder), f.Files[file].Name), false, f.Files[file].Bytes) : null;
    }

    /// <summary>The map's two presses for the item picked, or the first-press button.</summary>
    private UIElement MapPressPanel(char drive, string path, bool isFolder, long bytes)
    {
        if (_mapPressTarget is not { } target || !PathGuard.Same(target.Path, path))
        {
            if (!_mapPress.Locked) _mapPress.Show(null);
            var idle = new TwoPress();
            return PressPanel(idle, "Move to Recycle Bin…", false, () => MapPressFirst(drive, path, isFolder, bytes), () => Task.CompletedTask, () => { });
        }
        var panel = new StackPanel();
        panel.Children.Add(PressPanel(_mapPress, "Move to Recycle Bin…", false, () => MapPressFirst(drive, path, isFolder, bytes), () => MapPressSecond(drive),
            () => { _mapPress.Keep(); _mapPressTarget = null; ShowMapDetails(_map); }));
        if (_mapPress.State == PressState.Done && _mapPress.Result is { } result && LeftoverText.Gone(result.Outcome))
            panel.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 8, 0, 0), Text = LeftoverText.MapGoneNote });
        _mapPressHolder = panel;
        return panel;
    }

    /// <summary>Scrolls the map's details so what the press says is in view.</summary>
    private void ShowMapPressPanel()
    {
        if (_mapPressHolder is { } holder)
            Dispatcher.BeginInvoke(() => holder.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private Task MapPressFirst(char drive, string path, bool isFolder, long bytes)
    {
        if (_mapPress.Locked) return Task.CompletedTask;
        _mapPressTarget = (path, isFolder, bytes);
        if (!_mapPress.BeginPreview(path)) return Task.CompletedTask;
        var source = Leftovers;
        ShowMapDetails(_map);
        _mapPressTask = Task.Run(() => source.PreviewPath(path, isFolder, bytes)).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            var preview = t.IsFaulted
                ? new CleanupPreview { Allowed = false, ItemId = path, Title = Path.GetFileName(path), Outcome = CleanupOutcome.Failed, Message = $"It could not be looked at ({t.Exception?.InnerException?.GetType().Name}). Nothing was changed." }
                : t.Result;
            if (!_mapPress.Previewed(path, preview)) return;
            Log.Info($"storage: map item on {drive}: preview {preview.Outcome}");
            ShowMapDetails(_map);
            ShowMapPressPanel();
        }).Task, TaskScheduler.Default).Unwrap();
        return _mapPressTask;
    }

    private Task MapPressSecond(char drive)
    {
        if (_mapPressTarget is not { } target || !_mapPress.BeginRemove()) return Task.CompletedTask;
        var source = Leftovers;
        ShowMapDetails(_map);
        _mapPressTask = Task.Run(() => source.RemovePath(target.Path)).ContinueWith(t => Dispatcher.InvokeAsync(() =>
        {
            var result = t.IsFaulted
                ? new CleanupResult { Success = false, Outcome = CleanupOutcome.Failed, Message = $"The removal stopped with an error ({t.Exception?.InnerException?.GetType().Name}). Look in the Recycle Bin and the history for what happened." }
                : t.Result;
            _mapPress.Finished(result);
            Log.Info($"storage: map item on {drive}: removal {result.Outcome}");
            if (LeftoverText.Gone(result.Outcome))
            {
                if (!_mapGone.TryGetValue(drive, out var gone)) _mapGone[drive] = gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                gone.Add(target.Path.TrimEnd('\\'));
                _treemap?.Refresh();
                ShowLargest(_map);
            }
            ShowMapDetails(_map);
            ShowMapPressPanel();
        }).Task, TaskScheduler.Default).Unwrap();
        return _mapPressTask;
    }

    /// <summary>Whether a path on the map shown was moved since the map was made (or is inside something that was).</summary>
    private bool MapGone(string path)
    {
        if (_map is not { } map || !_mapGone.TryGetValue(map.Header.Drive, out var gone) || gone.Count == 0) return false;
        string p = path.TrimEnd('\\');
        foreach (string g in gone)
            if (PathGuard.SameOrUnder(p, g)) return true;
        return false;
    }

    /// <summary>For the treemap: whether a block was moved since the map was made. Cheap when nothing was.</summary>
    private bool MapBlockGone(int folder, int file)
    {
        if (_map is not { } map || !_mapGone.TryGetValue(map.Header.Drive, out var gone) || gone.Count == 0 || file == -2) return false;
        if (file >= 0 && file >= map.Folders[folder].Files.Count) return false;
        return MapGone(file == -1 ? map.PathOf(folder) : StorageText.Join(map.PathOf(folder), map.Folders[folder].Files[file].Name));
    }

    /// <summary>A new map of the drive was made: what was marked gone on the old one is let go.</summary>
    private void ForgetMapGone(char drive) => _mapGone.Remove(char.ToUpperInvariant(drive));

    // ===================================================================== --try steps

    /// <summary>
    /// left:find, left:traces:&lt;name&gt;, left:pick:&lt;n&gt; (n-th row shown), left:unfold:&lt;n&gt; / left:fold:&lt;n&gt; (n-th group),
    /// left:press1, left:press2 (demo only), left:keep, left:history, left:mappress1, left:mappress2 (demo only).
    /// </summary>
    private async Task LeftStep(string arg)
    {
        if (_view != View.Storage) StorageTab.IsChecked = true;
        int cut = arg.IndexOf(':');
        string what = cut < 0 ? arg : arg[..cut], rest = cut < 0 ? "" : arg[(cut + 1)..];
        if (what is not ("mappress1" or "mappress2")) ShowSection(StorageSection.Leftovers);
        switch (what)
        {
            case "find":
                await StartFind(null);
                break;
            case "traces" when rest.Length > 0:
                if (_leftTraceBox is not null) _leftTraceBox.Text = rest;
                await StartFind(rest);
                break;
            case "pick" when int.TryParse(rest, out int n):
                if (n >= 0 && n < _leftVisible.Count) PickLeftover(_leftVisible[n]);
                break;
            case "unfold" or "fold" when int.TryParse(rest, out int g):
                if (g >= 0 && g < _leftGroups.Count)
                {
                    _leftFolded[_leftGroups[g].Name] = what == "fold";
                    ShowLeftRows();
                }
                break;
            case "press1":
                if (_leftPicked is { } item && item.Action is LeftoverAction.Recycle or LeftoverAction.RemoveRunValue) await PressFirst(item);
                break;
            case "press2" when _options.Demo: // never on a real PC from a step
                await PressSecond();
                break;
            case "keep":
                _leftPress.Keep();
                ShowLeftSide();
                break;
            case "history":
                _leftHistory = true;
                ShowLeftovers();
                break;
            case "mappress1":
                await UntilMapRead();
                if (_map is { } map && _mapPicked is { } p && MapPickedPath(map, p) is { } target) await MapPressFirst(map.Header.Drive, target.Path, target.Folder, target.Bytes);
                break;
            case "mappress2" when _options.Demo: // never on a real PC from a step
                await MapPressSecond(_map?.Header.Drive ?? 'C');
                break;
            case "start": // starts a look without waiting, to show the progress or press Cancel
                _ = StartFind(null);
                break;
            case "cancel":
                CancelFind();
                break;
            case "leave": // goes to the Cockpit and back: the results are let go
                SceneTab.IsChecked = true;
                StorageTab.IsChecked = true;
                ShowSection(StorageSection.Leftovers);
                break;
        }
    }
}
