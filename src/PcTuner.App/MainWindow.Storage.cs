using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PcTuner.App.Controls;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Cleanup;
using PcTuner.Core.Storage;

namespace PcTuner.App;

/// <summary>
/// The Storage page: a map of each fixed drive (made only when asked, by a scan in a process of its own), what
/// is being written to the drives right now (from their change journals, read only while that section is on
/// screen), and the leftovers of removed programs (filled in by MainWindow.Leftovers.cs).
///
/// Cost: nothing here runs while the page is not shown, except a scan the user started, which runs in its own
/// process at idle priority. A loaded map (about 150 MB for a full system drive) is let go when the page is
/// left. The treemap draws again only when what it shows, or its size, changes.
///
/// Privacy: paths are shown on screen; any line written to the log has the profile folder replaced by
/// <c>%USERPROFILE%</c> (<see cref="StorageText.ForLog"/>).
/// </summary>
public partial class MainWindow
{
    private enum StorageSection { Map, Writes, Leftovers }

    private const int MaxListRows = 150;     // the largest items in a folder
    private const int MaxChangeRows = 120;   // files in "Writing now"
    private const double SidePanel = 350;
    private const double BarFloor = 1 << 20;

    // --- what the page knows, kept when it is rebuilt for a new theme ---
    private IStorageSource? _storageSource;
    private StorageSection _storageSection = StorageSection.Map;
    private List<DriveEntry> _drives = [];
    private bool _drivesRead;
    private char? _driveShown;
    private DriveMap? _map;
    private int _mapFolder;
    private int _mapGeneration;
    private bool _mapLoading;
    private string? _mapProblem;
    private bool _askScan;
    private TreemapColour _mapColour = TreemapColour.Folder;
    private (int Folder, int File)? _mapPicked;
    private IScanJob? _scan;
    private ScanLine _scanProgress;
    private string? _scanFailure;
    private readonly Stopwatch _scanClock = new();
    private readonly Queue<char> _scanQueue = new();
    private string _scanSaid = "";
    private CancellationTokenSource? _writesStop;
    private IReadOnlyList<FileChange> _changes = [];
    private IReadOnlyList<string> _changeProblems = [];
    private string _changeDrives = "";
    private FileChange? _pickedChange;
    private string _whoSaid = "";
    private IScanJob? _scanCancelAsked;
    private bool _storageHooked;

    // --- the page itself, made again when the theme changes ---
    private Grid? _storagePage;
    private TextBlock? _storageTitle, _storageDetail;
    private readonly Dictionary<StorageSection, RadioButton> _sectionButtons = [];
    private Grid? _mapSectionHost, _writesSectionHost, _leftoversHost;
    private StackPanel? _driveStrip, _crumbs, _largestRows, _mapDetails, _mapLegend;
    private Treemap? _treemap;
    private Border? _mapOverlay;
    private TextBlock? _mapNote, _mapHoverText, _largestTitle;
    private Button? _scanAgain;
    private readonly Dictionary<TreemapColour, RadioButton> _colourButtons = [];
    private TextBox? _changeFilter;
    private TextBlock? _changeCount, _changeFoot, _writersNote;
    private StackPanel? _changeRowsPanel, _writerRows, _storageDiskRows, _changeDetails;
    private readonly List<ChangeRowView> _changeRows = [];
    private TextBlock? _rescanSaid;

    private IStorageSource Storage => _storageSource ??= _options.Demo ? new DemoStorage() : new RealStorage();

    private void ShowStorageView(object sender, RoutedEventArgs e) => ShowView(View.Storage);

    /// <summary>Filled in by MainWindow.Leftovers.cs: the Leftovers section's panel, empty but for a note until then.</summary>
    partial void FillLeftovers(Grid host);

    private void ShowStorage()
    {
        HookStorage();
        if (_storagePage is null) BuildStoragePage();
        ShowSection(_storageSection);
        // Back on the page: the drive outlined is shown again (leaving let its map go).
        if (_driveShown is { } shown && _map is null && !_mapLoading && _mapProblem is null && !_askScan) PickDrive(shown);
        ReadDrives();
        StorageActivity();
    }

    /// <summary>The page was left: the map is let go and the journals are closed. A running scan carries on.</summary>
    private void LeaveStorage()
    {
        ReleaseMap();
        LeaveLeftovers();
        StorageActivity();
    }

    /// <summary>Made again in the new theme's colours the next time it is shown; what it knows stays.</summary>
    private void RepaintStorage()
    {
        StorageView.Children.Clear();
        StorageView.RowDefinitions.Clear();
        StorageView.ColumnDefinitions.Clear();
        _storagePage = null;
        _treemap = null;
        _sectionButtons.Clear();
        _colourButtons.Clear();
        _changeRows.Clear();
    }

    private void HookStorage()
    {
        if (_storageHooked) return;
        _storageHooked = true;
        StateChanged += (_, _) => StorageActivity();
        Closed += (_, _) =>
        {
            _scanQueue.Clear();
            _scan?.Cancel();
            _writesStop?.Cancel();
        };
    }

    /// <summary>
    /// The one place that decides whether the change journals are read: only while the Writing now section is
    /// on screen and the window is not minimised.
    /// </summary>
    private void StorageActivity()
    {
        bool poll = _view == View.Storage && _storageSection == StorageSection.Writes && WindowState != WindowState.Minimized;
        if (poll && _writesStop is null) StartWrites();
        else if (!poll && _writesStop is not null) StopWrites();
    }

    /// <summary>Each sample, while the page is shown.</summary>
    private void StorageSample(Snapshot s)
    {
        if (_storagePage is null || _storageSection != StorageSection.Writes) return;
        ShowWriters(s);
    }

    // ===================================================================== the page

    private void BuildStoragePage()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _storagePage = page;
        StorageView.Children.Add(page);

        // The top: what the page is about, and its three sections.
        var head = new DockPanel();
        var segments = new UniformGrid { Rows = 1 };
        foreach (var (section, text) in ((StorageSection, string)[])[(StorageSection.Map, "Map"), (StorageSection.Writes, "Writing now"), (StorageSection.Leftovers, "Leftovers")])
        {
            var button = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "StorageSection", Content = text, MinWidth = 96, IsChecked = section == _storageSection };
            System.Windows.Automation.AutomationProperties.SetName(button, "Storage: " + text);
            button.Checked += (_, _) => ShowSection(section);
            _sectionButtons[section] = button;
            segments.Children.Add(button);
        }
        var well = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = segments, VerticalAlignment = VerticalAlignment.Top, Background = Look.Solid(Look.Well) };
        DockPanel.SetDock(well, Dock.Right);
        head.Children.Add(well);
        var words = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        words.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "STORAGE  ·  read without administrator rights" });
        _storageTitle = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Look.Solid(Look.Text) };
        _storageDetail = new TextBlock { Style = (Style)FindResource("Detail"), Margin = new Thickness(0, 3, 0, 0) };
        words.Children.Add(_storageTitle);
        words.Children.Add(_storageDetail);
        head.Children.Add(words);
        page.Children.Add(new Border { Style = (Style)FindResource("Card"), Child = head });

        _mapSectionHost = BuildMapSection();
        _writesSectionHost = BuildWritesSection();
        _leftoversHost = new Grid();
        _leftoversHost.Children.Add(new Border
        {
            Style = (Style)FindResource("Card"),
            Child = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new TextBlock { Style = (Style)FindResource("Label"), HorizontalAlignment = HorizontalAlignment.Center, Text = "LEFTOVERS" },
                    new TextBlock { Style = (Style)FindResource("Detail"), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center,
                        Text = "What removed programs leave behind (folders, services, tasks, start-up entries)." },
                },
            },
        });
        FillLeftovers(_leftoversHost);
        foreach (var host in (Grid[])[_mapSectionHost, _writesSectionHost, _leftoversHost])
        {
            Grid.SetRow(host, 1);
            page.Children.Add(host);
        }
    }

    private void ShowSection(StorageSection section)
    {
        _storageSection = section;
        if (_storagePage is null) return;
        if (_sectionButtons.TryGetValue(section, out var button) && button.IsChecked != true) button.IsChecked = true;
        _mapSectionHost!.Visibility = section == StorageSection.Map ? Visibility.Visible : Visibility.Collapsed;
        _writesSectionHost!.Visibility = section == StorageSection.Writes ? Visibility.Visible : Visibility.Collapsed;
        _leftoversHost!.Visibility = section == StorageSection.Leftovers ? Visibility.Visible : Visibility.Collapsed;
        ShowStorageHead();
        if (section == StorageSection.Map) DrawMap();
        if (section == StorageSection.Leftovers) ShowLeftovers(); // after leaving the page this is the intro again
        if (section == StorageSection.Writes)
        {
            ShowChanges();
            if (_latest is { } s) ShowWriters(s);
        }
        StorageActivity();
    }

    private void ShowStorageHead()
    {
        if (_storageTitle is null || _storageDetail is null) return;
        switch (_storageSection)
        {
            case StorageSection.Map:
                long used = _drives.Sum(d => d.TotalBytes - d.FreeBytes), total = _drives.Sum(d => d.TotalBytes);
                _storageTitle.Text = !_drivesRead ? "Reading the drives…"
                    : _drives.Count == 0 ? "No fixed drives found"
                    : $"{StorageText.Size(used)} used of {StorageText.Size(total)} on {(_drives.Count == 1 ? "1 drive" : $"{_drives.Count} drives")}";
                int mapped = _drives.Count(d => d.MapSavedUtc is not null);
                _storageDetail.Text = mapped == 0
                    ? "No drive has been mapped yet. A map is made only when you ask for one, and kept until you scan again."
                    : $"{mapped} of {_drives.Count} drives mapped. Maps are made only when asked and never rescanned by themselves.";
                break;
            case StorageSection.Writes:
                _storageTitle.Text = _changes.Count switch
                {
                    0 => "Watching for writes…",
                    1 => "1 file changed in the last 5 minutes",
                    var n => $"{n:N0} files changed in the last 5 minutes",
                };
                _storageDetail.Text = _changeDrives.Length > 0
                    ? $"Read from the change journal of {_changeDrives} every 2 seconds, only while this is on screen."
                    : "Read from each drive's change journal every 2 seconds, only while this is on screen.";
                break;
            default:
                (_storageTitle.Text, _storageDetail.Text) = LeftoversHead();
                break;
        }
    }

    // ===================================================================== map: drives

    private void ReadDrives()
    {
        var source = Storage;
        Task.Run(() =>
        {
            try { return source.Drives(); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Error(StorageText.ForLog($"storage: the drives could not be listed ({e.GetType().Name}: {e.Message})"));
                return [];
            }
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            _drives = t.Result;
            _drivesRead = true;
            ShowDrives();
            ShowStorageHead();
            if (_view == View.Storage && _driveShown is null && !_askScan && _drives.FirstOrDefault(d => d.MapSavedUtc is not null) is { } first)
                PickDrive(first.Letter);
            else if (_view == View.Storage) UpdateMapOverlay();
        }), TaskScheduler.Default);
    }

    private void ShowDrives()
    {
        if (_driveStrip is null) return;
        _driveStrip.Children.Clear();
        var now = DateTime.UtcNow;
        foreach (var drive in _drives)
        {
            bool shown = drive.Letter == _driveShown;
            bool scanning = _scan?.Drive == drive.Letter;
            var body = new StackPanel { Width = 178 };
            var top = new DockPanel();
            var state = new TextBlock
            {
                Style = (Style)FindResource("Label"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
                Text = drive.FileSystem.Length > 0 ? drive.FileSystem : "",
            };
            DockPanel.SetDock(state, Dock.Right);
            top.Children.Add(state);
            top.Children.Add(new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = drive.Name, TextTrimming = TextTrimming.CharacterEllipsis });
            body.Children.Add(top);
            body.Children.Add(new Meter { Height = 4, Margin = new Thickness(0, 6, 0, 5), Fill = Look.Solid(Look.Disk), Track = Look.Solid(Look.Track), Value = drive.UsedShare * 100 });
            body.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12, Text = drive.Sizes });
            string mapState = scanning
                ? $"scanning…  {StorageText.Size(_scanProgress.Bytes)} so far"
                : _scanQueue.Contains(drive.Letter) ? "waiting to be scanned" : drive.MapState(now);
            body.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Label"), FontSize = 11.5, Margin = new Thickness(0, 1, 0, 0), Text = mapState,
                Foreground = Look.Solid(scanning ? Look.Focus : drive.MapSavedUtc is null ? Look.Faint : Look.Dim),
            });
            var face = new Border
            {
                Child = body, CornerRadius = new CornerRadius(8), Padding = new Thickness(11, 8, 11, 9),
                Background = Look.Solid(shown ? Look.Well : Colors.Transparent),
                BorderBrush = Look.Solid(shown ? Look.Focus : Look.Edge), BorderThickness = new Thickness(shown ? 1.5 : 1),
            };
            var button = new Button { Style = (Style)FindResource("GhostButton"), Content = face, Margin = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Drive {drive.Letter}: {drive.MapState(now)}");
            char letter = drive.Letter;
            button.Click += (_, _) => PickDrive(letter);
            _driveStrip.Children.Add(button);
        }
        if (_drives.Count == 0 && _drivesRead)
            _driveStrip.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 13, Text = "Windows reports no fixed drives." });
    }

    private void PickDrive(char letter)
    {
        var drive = _drives.Find(d => d.Letter == letter);
        bool same = _driveShown == letter && (_map is not null || _mapLoading);
        if (!same) ReleaseMap();
        _driveShown = letter;
        _askScan = false;
        if (same)
        {
            // Already shown: back to its top.
            if (_map is not null) EnterFolder(0);
            return;
        }
        _mapProblem = null;
        if (drive?.MapSavedUtc is not null && _scan?.Drive != letter) LoadMap(letter);
        else if (drive is not null && drive.MapSavedUtc is null && _scan?.Drive != letter && !_scanQueue.Contains(letter)) _askScan = true;
        ShowDrives();
        DrawMap();
    }

    // ===================================================================== map: loading and letting go

    private void LoadMap(char letter)
    {
        int generation = ++_mapGeneration;
        _mapLoading = true;
        _mapProblem = null;
        var source = Storage;
        var clock = Stopwatch.StartNew();
        Task.Run(() =>
        {
            var loaded = source.LoadMap(letter);
            loaded.Map?.ChildrenOf(0); // built here, once, not on the UI thread
            return loaded;
        }).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            // Left the page, or picked another drive, while it was reading: what was read is dropped.
            if (generation != _mapGeneration || _view != View.Storage) return;
            _mapLoading = false;
            var loaded = t.IsFaulted ? new DriveMapLoad(null, $"the map could not be read ({t.Exception?.InnerException?.GetType().Name})") : t.Result;
            _map = loaded.Map;
            _mapProblem = loaded.Problem;
            _mapFolder = 0;
            _mapPicked = _map is null ? null : (0, -1);
            if (_map is { } map) Log.Info($"storage: map of {letter}: read, {map.Folders.Count:N0} folders, in {clock.ElapsedMilliseconds} ms");
            else Log.Info(StorageText.ForLog($"storage: map of {letter}: not read ({loaded.Problem})"));
            DrawMap();
        }), TaskScheduler.Default);
        DrawMap();
    }

    /// <summary>Lets the map go (a full system drive's is about 150 MB), with everything drawn from it.</summary>
    private void ReleaseMap()
    {
        _mapGeneration++;
        _mapLoading = false;
        _map = null;
        _mapPicked = null;
        _mapFolder = 0;
        _treemap?.Show(null, 0, _mapColour);
        _largestRows?.Children.Clear();
        _mapDetails?.Children.Clear();
        _crumbs?.Children.Clear();
    }

    // ===================================================================== map: the section

    private Grid BuildMapSection()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidePanel) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // The drives, the way into a folder, and the map.
        var dock = new DockPanel();
        _driveStrip = new StackPanel { Orientation = Orientation.Horizontal };
        var strip = new ScrollViewer { Content = _driveStrip, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        DockPanel.SetDock(strip, Dock.Top);
        dock.Children.Add(strip);

        var bar = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        _scanAgain = Act("Scan again", () => { if (_driveShown is { } d) StartScan(d); return Task.CompletedTask; });
        _scanAgain.Margin = new Thickness(8, 0, 0, 0);
        _scanAgain.ToolTip = "Make the map again from what is on the drive now. It runs at low priority in a process of its own.";
        DockPanel.SetDock(_scanAgain, Dock.Right);
        bar.Children.Add(_scanAgain);
        var colours = new UniformGrid { Rows = 1 };
        foreach (var (mode, text) in ((TreemapColour, string)[])[(TreemapColour.Folder, "By folder"), (TreemapColour.Age, "By age")])
        {
            var button = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "MapColour", Content = text, MinWidth = 74, IsChecked = mode == _mapColour };
            System.Windows.Automation.AutomationProperties.SetName(button, "Colour the map " + text.ToLowerInvariant());
            button.Checked += (_, _) => { _mapColour = mode; DrawMap(); };
            _colourButtons[mode] = button;
            colours.Children.Add(button);
        }
        var colourWell = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = colours, Background = Look.Solid(Look.Well), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(colourWell, Dock.Right);
        bar.Children.Add(colourWell);
        _crumbs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bar.Children.Add(new ScrollViewer { Content = _crumbs, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(bar, Dock.Top);
        dock.Children.Add(bar);

        _mapNote = new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8), LineHeight = 17 };
        DockPanel.SetDock(_mapNote, Dock.Top);
        dock.Children.Add(_mapNote);

        var foot = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        _mapLegend = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_mapLegend, Dock.Right);
        foot.Children.Add(_mapLegend);
        _mapHoverText = new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        foot.Children.Add(_mapHoverText);
        DockPanel.SetDock(foot, Dock.Bottom);
        dock.Children.Add(foot);

        var area = new Grid();
        _treemap = new Treemap { IsGone = MapBlockGone };
        _treemap.Hovered += MapHovered;
        _treemap.Clicked += MapClicked;
        area.Children.Add(new Border { CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = Look.Solid(Look.Well), Child = _treemap });
        _mapOverlay = new Border
        {
            Background = Look.Solid(Theme.Hex(Theme.Current.Raised)), BorderBrush = Look.Solid(Look.Edge), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(22, 18, 22, 18), MaxWidth = 470,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
        };
        area.Children.Add(_mapOverlay);
        dock.Children.Add(area);

        var mapCard = new Border { Style = (Style)FindResource("Card"), Child = dock };
        Grid.SetRowSpan(mapCard, 2);
        grid.Children.Add(mapCard);

        // The largest things in the folder shown, and the one picked.
        var listDock = new DockPanel();
        _largestTitle = new TextBlock { Style = (Style)FindResource("Label"), Text = "LARGEST HERE", Margin = new Thickness(0, 0, 0, 6) };
        DockPanel.SetDock(_largestTitle, Dock.Top);
        listDock.Children.Add(_largestTitle);
        _largestRows = new StackPanel();
        listDock.Children.Add(new ScrollViewer { Content = _largestRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(-6, 0, -10, 0), Padding = new Thickness(6, 0, 10, 0) });
        var listCard = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 10, 8), Child = listDock };
        Grid.SetColumn(listCard, 1);
        grid.Children.Add(listCard);

        _mapDetails = new StackPanel();
        var detailCard = new Border
        {
            Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 10, 12),
            Child = new ScrollViewer { Content = _mapDetails, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false },
        };
        Grid.SetColumn(detailCard, 1);
        Grid.SetRow(detailCard, 1);
        grid.Children.Add(detailCard);
        return grid;
    }

    private void DrawMap()
    {
        if (_storagePage is null || _storageSection != StorageSection.Map) return;
        ShowDrives();
        var map = _map;
        if (map is not null && (_mapFolder < 0 || _mapFolder >= map.Folders.Count)) _mapFolder = 0;
        _treemap!.Show(map, _mapFolder, _mapColour);
        _scanAgain!.Visibility = _driveShown is not null && _scan?.Drive != _driveShown && (map is not null || _mapProblem is not null) ? Visibility.Visible : Visibility.Collapsed;
        ShowCrumbs(map);
        ShowMapNote(map);
        ShowLegend();
        ShowLargest(map);
        ShowMapDetails(map);
        UpdateMapOverlay();
        _mapHoverText!.Text = map is null ? "" : "Point at a block for its size; click a folder to open it.";
    }

    private void ShowCrumbs(DriveMap? map)
    {
        _crumbs!.Children.Clear();
        if (map is null)
        {
            if (_driveShown is { } d) _crumbs.Children.Add(new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Text = $"{d}:\\" });
            return;
        }
        var chain = new List<int>();
        for (int at = _mapFolder; at >= 0; at = map.Folders[at].Parent) chain.Add(at);
        chain.Reverse();
        for (int i = 0; i < chain.Count; i++)
        {
            int folder = chain[i];
            bool last = i == chain.Count - 1;
            if (i > 0) _crumbs.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 13, Text = "›", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 1) });
            string name = folder == 0 ? map.Folders[0].Name + "\\" : map.Folders[folder].Name;
            var text = new TextBlock
            {
                Text = name, FontSize = 13.5, Margin = new Thickness(5, 3, 5, 4),
                FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Look.Solid(last ? Look.Text : Look.Dim),
            };
            if (last)
            {
                _crumbs.Children.Add(text);
                continue;
            }
            var button = new Button { Style = (Style)FindResource("GhostButton"), Content = text, ToolTip = "Back to " + map.PathOf(folder) };
            button.Click += (_, _) => EnterFolder(folder);
            _crumbs.Children.Add(button);
        }
    }

    private void ShowMapNote(DriveMap? map)
    {
        if (_mapNote is null) return;
        string said = _scanSaid.Length > 0 ? _scanSaid + "  " : "";
        if (map is null)
        {
            _mapNote.Text = said.Length > 0 ? said : " ";
            return;
        }
        var h = map.Header;
        var made = h.ScanStarted.UtcDateTime + h.ScanDuration;
        var parts = new List<string>
        {
            $"Scanned {made.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.CurrentCulture)} ({StorageText.Age(made, DateTime.UtcNow)}) in {Seconds(h.ScanDuration)}",
            $"{map.Root.FolderCount:N0} folders, {map.Root.FileCount:N0} files",
        };
        if (map.RefusedFolders > 0) parts.Add($"{map.RefusedFolders:N0} folders Windows would not list");
        _mapNote.Text = said + string.Join("  ·  ", parts) + ".  The map is a copy of the drive as it was then; it can be out of date.";
    }

    private static string Seconds(TimeSpan t) => t.TotalSeconds < 90 ? $"{t.TotalSeconds:0.#} s" : $"{t.TotalMinutes:0.#} min";

    private void ShowLegend()
    {
        _mapLegend!.Children.Clear();
        if (_map is null || _mapColour != TreemapColour.Age) return;
        foreach (var (words, days) in Treemap.AgeSteps)
        {
            _mapLegend.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = Look.Solid(_treemap!.AgeColour(days == double.MaxValue ? 9999 : days)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 5, 0) });
            _mapLegend.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = words, VerticalAlignment = VerticalAlignment.Center });
        }
    }

    private void UpdateMapOverlay()
    {
        if (_mapOverlay is null || _storageSection != StorageSection.Map) return;
        var body = new StackPanel();
        void Title(string text) => body.Children.Add(new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), TextWrapping = TextWrapping.Wrap, Text = text });
        void Words(string text, double top = 6) => body.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None, LineHeight = 19, Margin = new Thickness(0, top, 0, 0), Text = text });
        void Quiet(string text) => body.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 8, 0, 0), Text = text });
        WrapPanel Buttons()
        {
            var row = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            body.Children.Add(row);
            return row;
        }

        char? d = _driveShown;
        if (d is { } scanning && _scan?.Drive == scanning)
        {
            var drive = _drives.Find(x => x.Letter == scanning);
            long used = drive is null ? 0 : drive.TotalBytes - drive.FreeBytes;
            Title($"Scanning {scanning}:");
            Words(_scanProgress.Kind == ScanLineKind.Progress
                ? $"{_scanProgress.Folders:N0} folders  ·  {_scanProgress.Files:N0} files  ·  {StorageText.Size(_scanProgress.Bytes)}{(used > 0 ? $" of about {StorageText.Size(used)} used" : "")}"
                : "Starting…");
            if (used > 0)
                body.Children.Add(new Meter { Height = 4, Margin = new Thickness(0, 10, 0, 0), Fill = Look.Solid(Look.Disk), Track = Look.Solid(Look.Track), Value = Math.Clamp(100.0 * _scanProgress.Bytes / used, 0, 99) });
            Quiet($"At low priority, in a process of its own{(_scan.ProcessId > 0 ? $" (process {_scan.ProcessId})" : "")}: it gives way to everything else on the drive. {Seconds(_scanClock.Elapsed)} so far.");
            var row = Buttons();
            var job = _scan;
            row.Children.Add(Act("Cancel", () => { CancelScan(job); return Task.CompletedTask; }));
        }
        else if (d is { } waiting && _scanQueue.Contains(waiting))
        {
            Title($"{waiting}: is waiting to be scanned");
            Words($"The scan of {_scan?.Drive}: comes first; one drive is scanned at a time.");
        }
        else if (_mapLoading)
        {
            Title($"Reading the map of {d}:…");
            Words("A large drive's map takes a second or two.");
        }
        else if (_askScan && d is { } ask)
        {
            Title($"Scan {ask}:?");
            Words(ask == 'C'
                ? "It reads every folder name and size on the drive, at low priority. A large system drive can take about a minute."
                : "It reads every folder name and size on the drive, at low priority. A large hard disk can take several minutes.");
            Quiet("The map is kept and not made again until you ask. Tools that read the drive's master file table are faster, but need administrator rights; PcTuner does not ask for them, so folders other accounts keep private are not seen.");
            var row = Buttons();
            row.Children.Add(Act("Scan", () => { StartScan(ask); return Task.CompletedTask; }, primary: true));
            row.Children.Add(Act("Not now", () => { _askScan = false; DrawMap(); return Task.CompletedTask; }));
        }
        else if (_map is null && _mapProblem is not null && d is { } broken)
        {
            Title($"The map of {broken}: could not be read");
            Words(Capital(_mapProblem) + ".");
            var row = Buttons();
            row.Children.Add(Act("Scan again", () => { StartScan(broken); return Task.CompletedTask; }, primary: true));
        }
        else if (_map is null && _drivesRead && _drives.Count > 0)
        {
            Title(_scanSaid.Length > 0 ? _scanSaid : "Pick a drive");
            Words("Click a drive above to see its map, or to make one.");
        }
        else
        {
            _mapOverlay.Visibility = Visibility.Collapsed;
            return;
        }
        _mapOverlay.Child = body;
        _mapOverlay.Visibility = Visibility.Visible;
    }

    private static string Capital(string text) => text.Length > 0 ? char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..] : text;

    // ===================================================================== map: going in, pointing, picking

    private void EnterFolder(int folder)
    {
        if (_map is null || _mapPress.Locked || folder < 0 || folder >= _map.Folders.Count) return;
        _mapFolder = folder;
        _mapPicked = (folder, -1);
        DrawMap();
    }

    private void MapHovered(TreemapHit? hit)
    {
        if (_mapHoverText is null || _map is not { } map) return;
        _mapHoverText.Text = hit is { } h ? Describe(map, h.Folder, h.File) : "Point at a block for its size; click a folder to open it.";
    }

    private void MapClicked(TreemapHit hit)
    {
        if (_map is null) return;
        if (hit.IsFolder && _map.Folders[hit.Folder] is { IsLink: false, IsRefused: false } && _map.ChildrenOf(hit.Folder).Count + _map.Folders[hit.Folder].Files.Count > 0)
        {
            EnterFolder(hit.Folder);
            return;
        }
        Pick(hit.Folder, hit.File);
    }

    private void Pick(int folder, int file)
    {
        // While a removal runs, its answer comes first: picking waits, so the outcome is not replaced by another item.
        if (_mapPress.Locked) return;
        _mapPicked = (folder, file);
        // Picking the item the presses are about again keeps what they show (a preview, or a removal's outcome).
        bool same = _map is { } map && MapPickedPath(map, (folder, file)) is { } picked && _mapPressTarget is { } target && Core.Cleanup.PathGuard.Same(picked.Path, target.Path);
        if (!same)
        {
            _mapPressTarget = null;
            _mapPress.Show(null);
        }
        ShowLargest(_map);
        ShowMapDetails(_map);
    }

    /// <summary>"C:\Games\Steam  ·  412 GB  ·  18,000 files  ·  changed 3 days ago": one line for the pointer.</summary>
    private static string Describe(DriveMap map, int folder, int file)
    {
        var f = map.Folders[folder];
        var now = DateTime.UtcNow;
        if (file == -1)
            return $"{map.PathOf(folder)}  ·  {StorageText.Size(f.TotalBytes)}  ·  {f.FileCount:N0} files" + (f.NewestChangeUtc is { } c ? $"  ·  changed {StorageText.Age(c, now)}" : "");
        if (file == -2)
            return $"{f.RestCount:N0} smaller files in {map.PathOf(folder)}  ·  {StorageText.Size(f.RestBytes)}";
        var x = f.Files[file];
        return $"{StorageText.Join(map.PathOf(folder), x.Name)}  ·  {StorageText.Size(x.Bytes)}" + (x.LastWriteUtc is { } w ? $"  ·  changed {StorageText.Age(w, now)}" : "");
    }

    private void ShowLargest(DriveMap? map)
    {
        if (_largestRows is null) return;
        _largestRows.Children.Clear();
        if (map is null)
        {
            _largestTitle!.Text = "LARGEST HERE";
            _largestRows.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Label"), FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 18,
                Text = _mapLoading ? "Reading…" : "The largest folders and files of the folder on the map show here, with their share and when they last changed. Click one for its details and what can be done with it.",
            });
            return;
        }
        var here = map.Folders[_mapFolder];
        var children = map.ChildrenOf(_mapFolder);
        // Folders and files together, largest first; both lists already are, so they are merged.
        var items = new List<(int Folder, int File, long Bytes)>(MaxListRows + 1);
        int a = 0, b = 0;
        while (items.Count < MaxListRows && (a < children.Count || b < here.Files.Count))
        {
            long folderBytes = a < children.Count ? map.Folders[children[a]].TotalBytes : -1;
            long fileBytes = b < here.Files.Count ? here.Files[b].Bytes : -1;
            if (folderBytes >= fileBytes) items.Add((children[a], -1, map.Folders[children[a++]].TotalBytes));
            else items.Add((_mapFolder, b, here.Files[b++].Bytes));
        }
        if (here.RestCount > 0) items.Add((_mapFolder, -2, here.RestBytes));
        int all = children.Count + here.Files.Count + (here.RestCount > 0 ? 1 : 0);
        _largestTitle!.Text = all > items.Count ? $"LARGEST HERE  ·  {items.Count} of {all:N0}" : "LARGEST HERE";

        double whole = Math.Max(1, here.TotalBytes);
        var now = DateTime.UtcNow;
        foreach (var (folder, file, bytes) in items)
        {
            bool isFolder = file == -1, isRest = file == -2;
            string name = isFolder ? map.Folders[folder].Name : isRest ? $"{here.RestCount:N0} smaller files" : here.Files[file].Name;
            DateTime? changed = isFolder ? map.Folders[folder].NewestChangeUtc : isRest ? null : here.Files[file].LastWriteUtc;
            bool picked = _mapPicked is { } p && p.Folder == folder && p.File == file && !(isFolder && folder == _mapFolder);
            bool gone = !isRest && MapGone(isFolder ? map.PathOf(folder) : StorageText.Join(map.PathOf(folder), here.Files[file].Name));

            var row = new Grid { Height = 26 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(19) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            row.Children.Add(new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center,
                Foreground = Look.Solid(isFolder ? Look.Disk : Look.Faint), Text = isFolder ? "\uE8B7" : isRest ? "\uE8B9" : "\uE7C3",
            });
            var nameText = new TextBlock { Style = (Style)FindResource("Detail"), Foreground = Look.Solid(isRest ? Look.Dim : Look.Text), VerticalAlignment = VerticalAlignment.Center, Text = name };
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);
            if (gone)
            {
                nameText.Foreground = Look.Solid(Look.Faint);
                nameText.TextDecorations = TextDecorations.Strikethrough;
                nameText.ToolTip = LeftoverText.MapGoneNote;
            }
            var size = new TextBlock { Style = (Style)FindResource("Cell"), Text = gone ? "gone" : StorageText.Size(bytes), Foreground = gone ? Look.Solid(Look.Faint) : Look.Solid(Look.Text) };
            Grid.SetColumn(size, 2);
            row.Children.Add(size);
            var share = new TextBlock { Style = (Style)FindResource("Cell"), Foreground = Look.Solid(Look.Dim), FontSize = 12, Text = $"{100 * bytes / whole:0}%" };
            Grid.SetColumn(share, 3);
            row.Children.Add(share);
            var when = new TextBlock { Style = (Style)FindResource("Cell"), Foreground = Look.Solid(Look.Dim), FontSize = 12, Text = changed is { } c ? StorageText.AgeShort(c, now) : "", ToolTip = changed is { } t ? "Last change " + StorageText.Age(t, now) : null };
            Grid.SetColumn(when, 4);
            row.Children.Add(when);

            var face = new Border { Child = row, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0, 6, 0), Background = Look.Solid(picked ? Look.Well : Colors.Transparent) };
            var button = new Button { Style = (Style)FindResource("GhostButton"), Content = face, ToolTip = isFolder ? "Click to pick it, double-click to open it" : null };
            int f = folder, x = file;
            button.Click += (_, _) => Pick(f, x);
            if (isFolder) button.MouseDoubleClick += (_, e) => { e.Handled = true; EnterFolder(f); };
            _largestRows.Children.Add(button);
        }
        if (items.Count == 0) _largestRows.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 13, Margin = new Thickness(2, 10, 2, 0), TextWrapping = TextWrapping.Wrap, Text = "Nothing in this folder was seen. Windows may have refused to list it." });
    }

    private void ShowMapDetails(DriveMap? map)
    {
        if (_mapDetails is null) return;
        _mapDetails.Children.Clear();
        if (map is null || _mapPicked is not { } picked) return;
        var (folder, file) = picked;
        var f = map.Folders[folder];
        bool isFolder = file == -1, isRest = file == -2;
        string path = isFolder || isRest ? map.PathOf(folder) : StorageText.Join(map.PathOf(folder), f.Files[file].Name);
        string name = isFolder ? (folder == 0 ? path : f.Name) : isRest ? $"{f.RestCount:N0} smaller files" : f.Files[file].Name;

        _mapDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = isFolder ? "FOLDER" : isRest ? "SMALLER FILES" : "FILE" });
        _mapDetails.Children.Add(new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Look.Solid(Look.Text), Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Text = name, ToolTip = name });
        _mapDetails.Children.Add(new TextBox
        {
            Text = isRest ? $"in {path}" : path, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            Foreground = Look.Solid(Look.Dim), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(-2, 3, 0, 0),
        });

        var facts = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        facts.ColumnDefinitions.Add(new ColumnDefinition());
        void Fact(string what, string value)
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
        var now = DateTime.UtcNow;
        string When(DateTime? t) => t is { } x ? $"{x.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)} ({StorageText.Age(x, now)})" : "unknown";
        if (isFolder)
        {
            Fact("Size", StorageText.Size(f.TotalBytes));
            Fact("On the disk", StorageText.Size(f.AllocatedBytes));
            Fact("Files", $"{f.FileCount:N0} in {f.FolderCount:N0} folders");
            Fact("Newest change", When(f.NewestChangeUtc));
            if (f.IsRefused) Fact("Note", "Windows would not list it for this account, so its size is not known.");
            if (f.IsLink) Fact("Note", "A link to somewhere else: not entered, so nothing is counted twice.");
            if (f.Flags.HasFlag(FolderFlags.Incomplete)) Fact("Note", "Listing stopped part way, so it may be larger.");
        }
        else if (isRest)
        {
            Fact("Size", StorageText.Size(f.RestBytes));
            Fact("Files", $"{f.RestCount:N0}, each smaller than the {f.Files.Count} kept by name");
        }
        else
        {
            var x = f.Files[file];
            Fact("Size", $"{StorageText.Size(x.Bytes)}  ({x.Bytes:N0} bytes)");
            Fact("On the disk", StorageText.Size(x.AllocatedBytes));
            Fact("Last change", When(x.LastWriteUtc));
            if (x.Link) Fact("Note", "A link to another file: not followed.");
        }
        if (map.Root.TotalBytes > 0 && !(isFolder && folder == 0))
            Fact("Share", $"{100.0 * (isFolder ? f.TotalBytes : isRest ? f.RestBytes : f.Files[file].Bytes) / map.Root.TotalBytes:0.0}% of all the map counted");
        _mapDetails.Children.Add(facts);

        var said = Said();
        bool gone = !isRest && MapGone(path);
        var actions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        if (!gone) actions.Children.Add(Act("Open in Explorer", () => { PageSay(said, OpenInExplorer(path), false); return Task.CompletedTask; }));
        actions.Children.Add(Act("Copy path", () => { PageSay(said, CopyPath(path), true); return Task.CompletedTask; }));
        foreach (UIElement child in actions.Children)
            if (child is Button b) b.Margin = new Thickness(0, 6, 6, 0);
        _mapDetails.Children.Add(actions);
        _mapDetails.Children.Add(said);

        // Moving it: the same two presses as a leftover, with the same guard; the map itself is a copy and is not changed.
        bool shownGone = gone && !(_mapPress.State == PressState.Done && _mapPressTarget is { } t && PathGuard.Same(t.Path, path));
        if (shownGone)
            _mapDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 10, 0, 0), Text = LeftoverText.MapGoneNote });
        else if (MapPickedPath(map, picked) is { } target)
            _mapDetails.Children.Add(MapPressPanel(map.Header.Drive, target.Path, target.Folder, target.Bytes));
        else if (isFolder && folder == 0)
            _mapDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Text = "A whole drive is never moved to the Recycle Bin." });
    }

    // ===================================================================== map: scans

    private void StartScan(char letter)
    {
        HookStorage();
        letter = char.ToUpperInvariant(letter);
        _askScan = false;
        _scanSaid = "";
        if (_scan is not null)
        {
            if (_scan.Drive != letter && !_scanQueue.Contains(letter)) _scanQueue.Enqueue(letter);
            DrawMap();
            return;
        }

        IScanJob? job = null;
        _scanProgress = default;
        _scanFailure = null;
        try
        {
            job = Storage.StartScan(letter,
                line => Dispatcher.BeginInvoke(() => ScanLineRead(job, line)),
                code => Dispatcher.BeginInvoke(() => ScanEnded(job, code)));
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _scanSaid = $"The scan of {letter}: could not be started ({e.GetType().Name}).";
            Log.Error(StorageText.ForLog($"storage: the scan of {letter}: could not be started: {e.Message}"));
            DrawMap();
            return;
        }
        _scan = job;
        _scanClock.Restart();
        Log.Info($"storage: scan of {letter}: started{(job.ProcessId > 0 ? $", process {job.ProcessId}" : " (pretend)")}");
        DrawMap();
        if (_storagePage is not null) ShowDrives();
    }

    private void ScanLineRead(IScanJob? job, ScanLine line)
    {
        if (job is null || job != _scan) return;
        if (line.Kind == ScanLineKind.Progress) _scanProgress = line;
        else if (line.Kind == ScanLineKind.Failed) _scanFailure = line.Text;
        if (_view != View.Storage || _storagePage is null || _storageSection != StorageSection.Map) return;
        // Two lines a second at most: the overlay and the drive's button, nothing else.
        if (_driveShown == job.Drive) UpdateMapOverlay();
        ShowDrives();
    }

    private void ScanEnded(IScanJob? job, int code)
    {
        if (job is null || job != _scan) return;
        _scan = null;
        // Cancel ends the child by force, so its code is not ExitCancelled; what was asked decides the words.
        int exitCode = code;
        if (ReferenceEquals(_scanCancelAsked, job) && code != ScanCommand.ExitDone) code = ScanCommand.ExitCancelled;
        _scanCancelAsked = null;
        var took = _scanClock.Elapsed;
        _scanClock.Reset();
        char letter = job.Drive;
        _scanSaid = code switch
        {
            ScanCommand.ExitDone => $"{letter}: was mapped in {Seconds(took)}.",
            ScanCommand.ExitCancelled => $"The scan of {letter}: was cancelled; the map it had before, if any, is kept.",
            ScanCommand.ExitBadArguments => $"The scan of {letter}: did not start: this build of the scanner (PcTuner.Service.exe) is older than the dashboard and refused how it was asked.",
            _ => $"The scan of {letter}: did not finish: {(_scanFailure is { Length: > 0 } why ? why : $"it ended with code {code}")}.",
        };
        // The reason can hold a path in the profile folder; the log gets it without the account name.
        Log.Info(StorageText.ForLog($"storage: scan of {letter}: ended with code {exitCode}{(exitCode != code ? " (cancelled)" : "")} after {took.TotalSeconds:0.0} s{(_scanFailure is { } f ? $" ({f})" : "")}"));

        if (_scanQueue.Count > 0) StartScan(_scanQueue.Dequeue());
        if (_view != View.Storage) return;
        // The list is read again for the new map's date; the map is read if it is the drive on screen.
        if (code == ScanCommand.ExitDone) ForgetMapGone(letter);
        if (code == ScanCommand.ExitDone && _driveShown == letter)
        {
            ReleaseMap();
            LoadMap(letter);
        }
        ReadDrives();
        DrawMap();
    }

    private void CancelScan(IScanJob? job)
    {
        if (job is null) return;
        Log.Info($"storage: scan of {job.Drive}: cancel asked");
        _scanCancelAsked = job;
        job.Cancel();
    }

    /// <summary>In the settings panel: rescans every drive that already has a map.</summary>
    private void AddStorageSettings()
    {
        Head("DRIVE MAPS");
        Note("A drive is mapped only when you ask, and its map is never made again by itself. This rescans every drive that already has one, one after another, at low priority.");
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(Small("Rescan drives", RescanDrives));
        CustomizeBody.Children.Add(buttons);
        _rescanSaid = new TextBlock { Style = (Style)FindResource("OptionDetail"), FontSize = 11.5, Visibility = Visibility.Collapsed };
        CustomizeBody.Children.Add(_rescanSaid);
    }

    private void RescanDrives()
    {
        var source = Storage;
        Task.Run(source.Drives).ContinueWith(t => Dispatcher.BeginInvoke(() =>
        {
            var mapped = t.IsFaulted ? [] : t.Result.Where(d => d.MapSavedUtc is not null).Select(d => d.Letter).ToList();
            if (!t.IsFaulted) _drives = t.Result;
            foreach (char letter in mapped) StartScan(letter);
            if (_rescanSaid is not null)
            {
                _rescanSaid.Text = mapped.Count == 0 ? "No drive has a map yet. Make one on the Storage page." : $"Rescanning {string.Join(", ", mapped.Select(l => l + ":"))}. Progress is on the Storage page.";
                _rescanSaid.Visibility = Visibility.Visible;
            }
        }), TaskScheduler.Default);
    }

    // ===================================================================== acting on a path

    private string OpenInExplorer(string path)
    {
        if (Storage.Pretend) return "In the demo nothing is opened.";
        if (StorageText.ExplorerArguments(path) is not { } arguments) return "This path cannot be opened in Explorer.";
        try
        {
            // By its full path, never by name, with the path quoted.
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false })?.Dispose();
            return "";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"Explorer could not be started ({e.GetType().Name}).";
        }
    }

    private string CopyPath(string path)
    {
        if (Storage.Pretend) return "In the demo nothing is copied.";
        try
        {
            Clipboard.SetText(path);
            return "Copied.";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            return "Another program is holding the clipboard. Try again.";
        }
    }

    // ===================================================================== writing now

    private sealed class ChangeRowView
    {
        public required Button Button;
        public required Border Face;
        public required TextBlock Time, File, What, Count, Size;
        public FileChange? Change;
    }

    private Grid BuildWritesSection()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SidePanel) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // The files.
        var dock = new DockPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _changeFilter = Field(220, "Only files whose path or change holds this");
        _changeFilter.Margin = new Thickness(0);
        _changeFilter.MaxLength = 200;
        _changeFilter.TextChanged += (_, _) => ShowChanges();
        System.Windows.Automation.AutomationProperties.SetName(_changeFilter, "Filter the files");
        DockPanel.SetDock(_changeFilter, Dock.Right);
        top.Children.Add(_changeFilter);
        var filterWord = new TextBlock { Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), Text = "Filter" };
        DockPanel.SetDock(filterWord, Dock.Right);
        top.Children.Add(filterWord);
        top.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), VerticalAlignment = VerticalAlignment.Center, Text = "FILES CHANGED  ·  newest first, the last 5 minutes" });
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(top);

        var header = ChangeColumns();
        foreach (var (column, text, right) in ((int, string, bool)[])[(0, "When", false), (1, "File", false), (2, "What happened", false), (3, "Times", true), (4, "Size now", true)])
        {
            var label = new TextBlock { Style = (Style)FindResource("Label"), Text = text, TextAlignment = right ? TextAlignment.Right : TextAlignment.Left };
            Grid.SetColumn(label, column);
            header.Children.Add(label);
        }
        header.Margin = new Thickness(6, 0, 12, 4);
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        _changeFoot = new TextBlock { Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(_changeFoot, Dock.Bottom);
        dock.Children.Add(_changeFoot);
        _changeCount = new TextBlock { Style = (Style)FindResource("Label"), Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(_changeCount, Dock.Bottom);
        dock.Children.Add(_changeCount);

        _changeRowsPanel = new StackPanel();
        dock.Children.Add(new ScrollViewer { Content = _changeRowsPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, Focusable = false, Margin = new Thickness(0, 0, -6, 0) });
        var files = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 10, 10), Child = dock };
        Grid.SetRowSpan(files, 2);
        grid.Children.Add(files);

        // Who is writing, and the drives.
        var side = new StackPanel();
        side.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "PROGRAMS WRITING NOW" });
        _writerRows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        side.Children.Add(_writerRows);
        side.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "DISKS", Margin = new Thickness(0, 14, 0, 0) });
        _storageDiskRows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        side.Children.Add(_storageDiskRows);
        _writersNote = new TextBlock
        {
            Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 14, 0, 0),
            Text = "Windows does not tell PcTuner which program wrote which file without administrator rights, so these two lists are not joined.",
        };
        side.Children.Add(_writersNote);
        var writers = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 12, 12), Child = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false } };
        Grid.SetColumn(writers, 1);
        grid.Children.Add(writers);

        _changeDetails = new StackPanel();
        var details = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(14, 12, 12, 12), Child = _changeDetails, MinHeight = 150 };
        Grid.SetColumn(details, 1);
        Grid.SetRow(details, 1);
        grid.Children.Add(details);
        ShowChangeDetails();
        return grid;
    }

    private static Grid ChangeColumns()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(156) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        return grid;
    }

    private void StartWrites()
    {
        var stop = new CancellationTokenSource();
        _writesStop = stop;
        var source = Storage;
        // One thread opens, reads and closes the journals, so none is closed under a read.
        Task.Run(async () =>
        {
            IChangeFeed? feed = null;
            try
            {
                feed = source.OpenChanges();
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
                do
                {
                    var changes = feed.Poll(DateTimeOffset.Now);
                    var copy = changes.ToArray();
                    var problems = feed.Problems;
                    string drives = feed.Drives;
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (_writesStop != stop) return;
                        _changes = copy;
                        _changeProblems = problems;
                        _changeDrives = drives;
                        ShowChanges();
                        ShowStorageHead();
                    });
                }
                while (await timer.WaitForNextTickAsync(stop.Token));
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Error(StorageText.ForLog($"storage: live writes stopped ({e.GetType().Name}: {e.Message})"));
                // Not watching any more: the next time the section is shown it starts again (not at once, so a
                // journal that fails to open does not spin).
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_writesStop != stop) return;
                    _writesStop = null;
                    ShowChanges();
                });
            }
            finally
            {
                // The token source is not disposed here: StopWrites may still cancel it from the window's thread.
                feed?.Dispose();
            }
        });
    }

    private void StopWrites()
    {
        _writesStop?.Cancel();
        _writesStop = null;
        _changes = [];
        _pickedChange = null;
        _whoSaid = "";
    }

    private static string ChangePath(FileChange c) => c.Path ?? c.Folder ?? "";

    private static string ChangeName(FileChange c, int maxChars) => c.Path is { } path
        ? StorageText.Shorten(path, maxChars)
        : c.Refused
            ? (c.Folder is { } f ? $"a file Windows will not name, in {StorageText.Shorten(f, Math.Max(12, maxChars - 32))}" : "a file Windows will not name")
            : (c.Folder is { } g ? $"a file now gone, in {StorageText.Shorten(g, Math.Max(12, maxChars - 20))}" : "a file now gone");

    private void ShowChanges()
    {
        if (_changeRowsPanel is null || _storageSection != StorageSection.Writes) return;
        string filter = _changeFilter?.Text.Trim() ?? "";
        double width = _changeRowsPanel.ActualWidth > 0 ? _changeRowsPanel.ActualWidth : 600;
        int chars = Math.Max(24, (int)((width - 62 - 156 - 44 - 72 - 26) / 6.6));

        int matched = 0, shown = 0;
        foreach (var c in _changes)
        {
            if (filter.Length > 0 && !ChangePath(c).Contains(filter, StringComparison.OrdinalIgnoreCase) && !c.What.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
            matched++;
            if (shown >= MaxChangeRows) continue;
            var row = shown < _changeRows.Count ? _changeRows[shown] : NewChangeRow();
            row.Change = c;
            row.Time.Text = c.Last.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture);
            row.File.Text = ChangeName(c, chars);
            row.File.Foreground = Look.Solid(c.Path is null ? Look.Dim : Look.Text);
            row.File.ToolTip = ChangePath(c);
            row.What.Text = c.What;
            row.Count.Text = c.Count > 1 ? $"×{c.Count:N0}" : "";
            row.Size.Text = c.Gone ? "gone" : c.Refused ? "" : c.Bytes is { } b ? StorageText.Size(b) : "";
            row.Face.Background = Look.Solid(ReferenceEquals(c, _pickedChange) || (_pickedChange is { } p && p.Path is not null && p.Path == c.Path) ? Look.Well : Colors.Transparent);
            row.Button.Visibility = Visibility.Visible;
            shown++;
        }
        for (int i = shown; i < _changeRows.Count; i++)
        {
            _changeRows[i].Button.Visibility = Visibility.Collapsed;
            _changeRows[i].Change = null;
        }

        _changeCount!.Text = _changes.Count == 0 ? ""
            : filter.Length > 0 ? $"{matched:N0} of {_changes.Count:N0} match" + (matched > shown ? $"; the newest {shown} are listed" : "")
            : matched > shown ? $"The newest {shown} of {matched:N0} are listed; type in the box to narrow them." : "";
        var foot = new List<string>();
        if (_changes.Count == 0) foot.Add(_writesStop is null ? "Not watching: this section is read only while it is on screen." : "Nothing written since this section opened. Changes show here as they happen.");
        foot.AddRange(_changeProblems);
        foot.Add("A file gone before it could be looked up (most temporary files) shows the folder it was in. The journal has no byte counts: the size is the file's size now.");
        _changeFoot!.Text = string.Join("  ", foot);
    }

    private ChangeRowView NewChangeRow()
    {
        var grid = ChangeColumns();
        grid.Height = 24;
        TextBlock Cell(int column, bool right, Color color)
        {
            var text = new TextBlock { Style = (Style)FindResource(right ? "Cell" : "Detail"), VerticalAlignment = VerticalAlignment.Center, Foreground = Look.Solid(color), FontSize = 12.5 };
            Grid.SetColumn(text, column);
            grid.Children.Add(text);
            return text;
        }
        var face = new Border { Child = grid, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0, 10, 0) };
        var row = new ChangeRowView
        {
            Face = face,
            Button = new Button { Style = (Style)FindResource("GhostButton"), Content = face },
            Time = Cell(0, false, Look.Dim),
            File = Cell(1, false, Look.Text),
            What = Cell(2, false, Look.Dim),
            Count = Cell(3, true, Look.Dim),
            Size = Cell(4, true, Look.Text),
        };
        row.File.Margin = new Thickness(0, 0, 10, 0);
        row.Button.Click += (_, _) =>
        {
            if (row.Change is null) return;
            _pickedChange = row.Change;
            _whoSaid = "";
            ShowChangeDetails();
            ShowChanges();
        };
        _changeRows.Add(row);
        _changeRowsPanel!.Children.Add(row.Button);
        return row;
    }

    private void ShowChangeDetails()
    {
        if (_changeDetails is null) return;
        _changeDetails.Children.Clear();
        _changeDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), Text = "THE FILE PICKED" });
        if (_pickedChange is not { } c)
        {
            _changeDetails.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Text = "Click a file to ask which program has it open, or to show it in Explorer." });
            return;
        }
        string path = ChangePath(c);
        _changeDetails.Children.Add(new TextBox
        {
            Text = c.Path ?? ChangeName(c, 400), IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            Foreground = Look.Solid(Look.Text), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(-2, 6, 0, 0),
        });
        _changeDetails.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
            Text = $"{Capital(c.What)}  ·  {c.Count:N0} {(c.Count == 1 ? "time" : "times")}  ·  last at {c.Last.ToLocalTime():HH:mm:ss}" + (c.Bytes is { } b ? $"  ·  size now {StorageText.Size(b)}" : ""),
        });
        var said = Said();
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        if (c.Path is { } file && !c.Gone)
        {
            actions.Children.Add(Act("Who has it open?", () => AskWhoHasItOpen(c, file, said), primary: true));
        }
        if (path.Length > 0) actions.Children.Add(Act("Open in Explorer", () => { PageSay(said, OpenInExplorer(path), false); return Task.CompletedTask; }));
        foreach (UIElement child in actions.Children)
            if (child is Button button) button.Margin = new Thickness(0, 4, 6, 0);
        _changeDetails.Children.Add(actions);
        _changeDetails.Children.Add(said);
        if (_whoSaid.Length > 0) PageSay(said, _whoSaid, true);
    }

    private async Task AskWhoHasItOpen(FileChange change, string file, TextBlock said)
    {
        var source = Storage;
        var users = await Task.Run(() => source.WhoHasItOpen(file));
        // Another file may have been picked while Windows was asked.
        if (!ReferenceEquals(_pickedChange, change)) return;
        _whoSaid = users.Count == 0
            ? "No program has it open right now. Most programs open a file, write and close it again, so this often names nobody."
            : "Open in " + string.Join(", ", users.Select(u => $"{Short(u.Name)} (process {u.ProcessId}{(u.Service.Length > 0 ? $", service {u.Service}" : "")})")) + ".";
        PageSay(said, _whoSaid, true);
    }

    private void ShowWriters(Snapshot s)
    {
        if (_writerRows is null || _storageDiskRows is null) return;
        var writers = Storage.Pretend
            ? DemoStorage.Writers(_received)
            : (s.AllProcesses ?? s.Processes).Where(p => p.WriteBytesPerSec > 0 && p.Name.Length > 0)
                .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (Program: g.Key, BytesPerSec: g.Sum(p => p.WriteBytesPerSec)))
                .OrderByDescending(w => w.BytesPerSec).Take(8).ToList();
        writers = [.. writers.Where(w => w.BytesPerSec >= 1024).Take(8)];
        // The bars never scale below 1 MB/s, so a trickle does not draw as a full bar.
        double top = writers.Count > 0 ? Math.Max(BarFloor, writers.Max(w => w.BytesPerSec)) : BarFloor;
        Rows(_writerRows, writers.Count, i => (Short(writers[i].Program), Rate(writers[i].BytesPerSec), 100 * writers[i].BytesPerSec / top), Look.Disk,
            "No program is writing more than 1 KB a second.");
        var disks = s.Disks;
        double topDisk = disks.Count > 0 ? Math.Max(BarFloor, disks.Max(d => d.WriteBytesPerSec)) : BarFloor;
        Rows(_storageDiskRows, disks.Count, i => (disks[i].Name, Rate(disks[i].WriteBytesPerSec), 100 * disks[i].WriteBytesPerSec / topDisk), Look.Disk, "No disk figures yet.");
    }

    /// <summary>Fills a short list of name, meter and figure, reusing its rows so a sample costs no new elements.</summary>
    private void Rows(StackPanel panel, int count, Func<int, (string Name, string Value, double Bar)> row, Color fill, string empty)
    {
        while (panel.Children.Count < Math.Max(1, count))
        {
            var grid = new Grid { Height = 24 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            var name = new TextBlock { Style = (Style)FindResource("Detail"), Foreground = Look.Solid(Look.Text), VerticalAlignment = VerticalAlignment.Center };
            var meter = new Meter { Height = 4, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Fill = Look.Solid(fill), Track = Look.Solid(Look.Track) };
            Grid.SetColumn(meter, 1);
            var value = new TextBlock { Style = (Style)FindResource("Cell") };
            Grid.SetColumn(value, 2);
            grid.Children.Add(name);
            grid.Children.Add(meter);
            grid.Children.Add(value);
            panel.Children.Add(grid);
        }
        for (int i = 0; i < panel.Children.Count; i++)
        {
            var grid = (Grid)panel.Children[i];
            var (nameText, meter, valueText) = ((TextBlock)grid.Children[0], (Meter)grid.Children[1], (TextBlock)grid.Children[2]);
            if (i < count)
            {
                var (name, value, bar) = row(i);
                nameText.Text = name;
                nameText.Foreground = Look.Solid(Look.Text);
                valueText.Text = value;
                meter.Value = bar;
                meter.Visibility = Visibility.Visible;
                grid.Visibility = Visibility.Visible;
            }
            else if (i == 0)
            {
                nameText.Text = empty;
                nameText.Foreground = Look.Solid(Look.Dim);
                valueText.Text = "";
                meter.Visibility = Visibility.Collapsed;
                grid.Visibility = Visibility.Visible;
            }
            else grid.Visibility = Visibility.Collapsed;
        }
    }

    // ===================================================================== --try steps

    private async Task StorageStep(string what, string arg)
    {
        if (_view != View.Storage) StorageTab.IsChecked = true;
        switch (what)
        {
            case "section":
                ShowSection(arg switch { "writes" => StorageSection.Writes, "leftovers" => StorageSection.Leftovers, _ => StorageSection.Map });
                break;
            case "drive" when arg.Length > 0:
                await UntilDrivesRead();
                PickDrive(char.ToUpperInvariant(arg[0]));
                await UntilMapRead();
                break;
            case "into":
                await UntilMapRead();
                if (_map is { } map && map.Find(StorageText.Join(map.PathOf(0), arg.Trim('\\'))) is var folder and >= 0) EnterFolder(folder);
                break;
            case "pick":
                await UntilMapRead();
                if (_map is { } m)
                {
                    int child = m.ChildrenOf(_mapFolder).FirstOrDefault(c => string.Equals(m.Folders[c].Name, arg, StringComparison.OrdinalIgnoreCase), -1);
                    int file = m.Folders[_mapFolder].Files.ToList().FindIndex(x => string.Equals(x.Name, arg, StringComparison.OrdinalIgnoreCase));
                    if (child >= 0) Pick(child, -1);
                    else if (file >= 0) Pick(_mapFolder, file);
                }
                break;
            case "colour":
                if (_colourButtons.TryGetValue(arg == "age" ? TreemapColour.Age : TreemapColour.Folder, out var button)) button.IsChecked = true;
                break;
            case "scan" when arg.Length > 0:
                await UntilDrivesRead();
                char letter = char.ToUpperInvariant(arg[0]);
                if (arg.EndsWith('!')) StartScan(letter);
                else
                {
                    PickDrive(letter);
                    _askScan = true;
                    DrawMap();
                }
                break;
            case "filter":
                if (_changeFilter is not null) _changeFilter.Text = arg;
                break;
            case "file" when int.TryParse(arg, out int n):
                if (n >= 0 && n < _changeRows.Count && _changeRows[n].Change is { } change)
                {
                    _pickedChange = change;
                    _whoSaid = "";
                    ShowChangeDetails();
                    ShowChanges();
                }
                break;
            case "who":
                if (_pickedChange is { Path: { } open, Gone: false } picked && _changeDetails is not null)
                {
                    var said = _changeDetails.Children.OfType<TextBlock>().LastOrDefault();
                    if (said is not null) await AskWhoHasItOpen(picked, open, said);
                }
                break;
            case "cancel":
                CancelScan(_scan);
                break;
            case "rescan":
                RescanDrives();
                break;
        }
    }

    private async Task UntilDrivesRead()
    {
        for (int i = 0; i < 100 && !_drivesRead; i++) await Task.Delay(50);
    }

    private async Task UntilMapRead()
    {
        for (int i = 0; i < 300 && _mapLoading; i++) await Task.Delay(50);
    }
}
