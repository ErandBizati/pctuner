using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using PcTuner.Core;
using PcTuner.Core.Control;
using Path = System.IO.Path;

namespace PcTuner.App;

public partial class MainWindow : Window
{
    private const double ProcessRowHeight = 24;

    private readonly ObservableCollection<DiskRow> _diskRows = [];
    private readonly Dictionary<int, ProcessRow> _processRows = [];
    private readonly Dictionary<string, FindingRow> _findingRows = [];
    private readonly ProcessRanker _ranker = new();
    private readonly BarScale _barScale = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly Options _options;
    private readonly AppSettings _settings;
    private bool _settingsOpen;
    private bool _showingMotionChoice;
    private Process? _ownedService;
    private Snapshot? _unshown;
    private Snapshot? _latest;
    private bool _allClear;
    private int _received;

    public MainWindow()
    {
        _options = Options.Parse(Environment.GetCommandLineArgs());
        _settings = AppSettings.Load();
        _look = _settings.Cockpit.Checked();
        foreach (var (name, value) in _options.Look)
            if (!CockpitSettings.TrySet(ref _look, name, value)) Log.Error($"--look: there is no choice called '{name}'");
        // Before anything is made: what is made asks for its colours as it is.
        PaintTheme();
        InitializeComponent();
        Disks.ItemsSource = _diskRows;
        StartCockpit();

        if (_options.Background) ShowActivated = false; // a capture run must not take focus from a game
        if (_options.NoMotion) Motion.Reduced = true;
        IsHitTestVisible = !_options.NoPointer;
        if (_options.AnimationFps is { } fps) Motion.LimitFrameRate(fps);

        // Capture runs sit in the background, where the default would switch motion off; unless a run says
        // otherwise it animates anyway, since motion is usually what it is there to capture.
        Motion.Mode = _options.MotionMode ?? (_options.Unattended ? MotionMode.Always : _settings.Motion);
        Motion.Profile = MotionProfile.Find(_options.MotionStyle ?? _settings.MotionStyle);
        ShowMotionChoice();
        ListMotionStyles();
        BuildCustomize();
        if (_options.WindowSize is { } size) (Width, Height) = (size.Width, size.Height);
        if (_options.WindowAt is { } at) (WindowStartupLocation, Left, Top) = (WindowStartupLocation.Manual, at.X, at.Y);
        // After it is shown: WPF refuses to open a window maximized without activating it.
        if (_options.Maximized) Loaded += (_, _) =>
        {
            // A run that must not take the focus gives it straight back to whoever had it.
            IntPtr before = _options.Background ? GetForegroundWindow() : 0;
            WindowState = WindowState.Maximized;
            if (before != 0) Dispatcher.BeginInvoke(() => SetForegroundWindow(before), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        };
        if (_options.OpenProgram is { } open) _openPrograms.Add(open);
        if (_options.MemoryView) MemoryTab.IsChecked = true;
        if (_options.HealthView) HealthTab.IsChecked = true;
        if (_options.HealthAll) HealthAll.IsChecked = true;
        if (_options.View is "overview" or "explore" or "watch" or "storage" or "history" or "record" or "setup") TabFor(_options.View)!.IsChecked = true;

        ShowSystemMotion();
        SystemParameters.StaticPropertyChanged += SystemSettingChanged; // static, so let go of in Closed

        Activated += (_, _) =>
        {
            Motion.Focused = true;
            TitleMark.Opacity = 1;
            DriftChanged();
            LookAgain(); // in front now, whatever covered it
        };
        Deactivated += (_, _) =>
        {
            Motion.Focused = false;
            TitleMark.Opacity = 0.55; // as any title bar, quieter when another window has the keyboard
            DriftChanged();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _settingsOpen) SetSettingsOpen(false);
        };

        Loaded += async (_, _) =>
        {
            PlayEntrance();
            await ListenAsync();
        };
        StateChanged += (_, _) =>
        {
            FitChrome();
            LookAgain();
        };
        Closed += (_, _) =>
        {
            _closing.Cancel();
            SystemParameters.StaticPropertyChanged -= SystemSettingChanged;
            // The collector this window started is not killed: it watches for this process to go (--parent),
            // then saves its record and history and closes its trace session, none of which a kill allows.
        };
    }

    private async Task ListenAsync()
    {
        var stop = _closing.Token;
        try
        {
            if (_options.Demo)
            {
                // The demo has its own pretend collector brain, so searching, watching and holding can all be
                // tried: it records the demo's figures and "holds" its made-up programs, and touches nothing real.
                var brain = Brain.CreatePretend();
                DateTimeOffset demoNow = DateTimeOffset.Now;
                brain.Clock = () => demoNow;
                _ask = command => Task.FromResult(brain.Handle(command));
                await foreach (var snapshot in DemoFeed.RunAsync(_options.DemoInterval, stop))
                {
                    snapshot.AllProcesses ??= snapshot.Processes;
                    demoNow = snapshot.Time;
                    // The demo's clock moves a second a sample however fast the samples come.
                    brain.Observe(snapshot, 1, 0, snapshot.Time);
                    Take(snapshot);
                }
            }
            else
            {
                await ReadCollectorAsync(stop);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ReadCollectorAsync(CancellationToken stop)
    {
        while (true)
        {
            try
            {
                // The client refuses a pipe some other account made under this name, and one whose owner is
                // not this app's own collector program (see CollectorClient).
                var connection = await CollectorClient.ConnectAsync(CollectorClient.ServicePath, TimeSpan.FromMilliseconds(500), stop);
                if (connection.Outcome == ConnectOutcome.NoPipe)
                {
                    StartService();
                    connection = await CollectorClient.ConnectAsync(CollectorClient.ServicePath, TimeSpan.FromSeconds(5), stop);
                }
                if (connection.Client is { } client)
                {
                    await using (client)
                    {
                        // Stopping a big program and squeezing its memory takes a while; everything else is quick.
                        _ask = command => client.SendAsync(command, TimeSpan.FromSeconds(command.Kind == CommandKind.HoldStart ? 30 : 4), stop);
                        await foreach (var snapshot in client.ReadAsync(stop)) Take(snapshot);
                    }
                }
                else if (connection.Outcome == ConnectOutcome.NotOurCollector)
                {
                    Status.Text = "Something else is answering in the collector's place. PcTuner will not read from it.";
                }
            }
            catch (Exception e) when (e is IOException or TimeoutException)
            {
            }
            _ask = null;

            LiveDot.Fill = (Brush)FindResource("TrackBrush");
            if (!Status.Text.StartsWith("Something else", StringComparison.Ordinal)) Status.Text = "Collector not reachable. Retrying…";
            await Task.Delay(2000, stop);
        }
    }

    private void StartService()
    {
        if (_ownedService is { HasExited: false }) return;
        // Started by its full path from this app's own folder, never by name. The collector follows this
        // window (--parent) unless a watch or a hold gives it a reason to stay.
        _ownedService = CollectorClient.StartService(Environment.ProcessId);
    }

    // One sample that cannot be drawn costs that sample. It must never end the feed: with the feed gone
    // nothing on screen moves and nothing can be asked of the collector, a release included.
    private bool _drawFailed;

    private void Take(Snapshot s)
    {
        try
        {
            Receive(s);
        }
        catch (Exception e) when (e is not OutOfMemoryException and not OperationCanceledException)
        {
            if (!_drawFailed) Log.Error("a sample could not be shown and was skipped", e);
            _drawFailed = true;
        }
    }

    private void Receive(Snapshot s)
    {
        _received++;

        // History is recorded even while nobody can see the window, so the lines are complete when it comes back.
        CpuHistory.Push(s.Cpu.TotalPercent);
        GpuHistory.Push(s.Gpus.Count > 0 ? s.Gpus[0].UtilPercent : 0);
        MemHistory.Push(Share(s.Memory.TotalBytes - s.Memory.AvailableBytes, s.Memory.TotalBytes));
        Terrain.Push(s.Cpu.CorePercent);

        long started = Stopwatch.GetTimestamp();
        LookAgain();
        if (_hidden)
        {
            // Minimised, on another desktop or on a dark display: nothing is drawn. Covered: one reading in five (MainWindow.Presence.cs).
            // These are sent only now and then, so the one held back must not lose them to a later sample without.
            s.Health ??= _unshown?.Health;
            s.Sound ??= _unshown?.Sound;
            s.Ledger ??= _unshown?.Ledger;
            s.Timeline ??= _unshown?.Timeline;
            s.Machine ??= _unshown?.Machine;
            s.Catalog ??= _unshown?.Catalog;
            s.Watches ??= _unshown?.Watches;
            s.Holds ??= _unshown?.Holds;
            if (TakeGlimpse())
            {
                // Only covered, as far as can be told from outside: one finished picture now and then all the same.
                _unshown = null;
                Motion.Glimpse = true;
                try
                {
                    Show(s);
                }
                finally
                {
                    Motion.Glimpse = false;
                }
            }
            else
            {
                _unshown = s;
                PushCommit(s); // its line stays complete as the others do
            }
        }
        else Show(s);
        if (_options.FrameLogPath is not null) _updateMs.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);

        AfterSample();
    }

    private void Show(Snapshot s)
    {
        _latest = s;
        ShowWorkload(s);
        TakeHealth(s);
        TakeSlowParts(s);
        TakeControlParts(s);
        GuideSample(s);
        if (_view == View.Scene) ShowScene(s);
        ExploreTick();
        if (_view == View.Watch && _received % 5 == 0) DrawWatches();
        if (_view == View.Storage) StorageSample(s);
        if (_view == View.Memory) ShowMemory(s);
        else PushCommit(s); // keeps its line complete

        // CPU
        CpuName.Text = s.Cpu.Name;
        CpuTotal.Value = s.Cpu.TotalPercent;
        string clock = s.Cpu.EffectiveMhz is { } mhz ? $"{mhz / 1000:0.00} GHz" : "clock –";
        string cpuTemp = s.Cpu.TemperatureC is { } t ? $"{t:0} °C" : "temperature needs sensor driver";
        CpuDetail.Text = $"{clock}  ·  {cpuTemp}";
        Cores.Update(s.Cpu.CorePercent);
        double busiest = s.Cpu.CorePercent.Length > 0 ? s.Cpu.CorePercent.Max() : 0;
        CoreSummary.Text = $"Per thread  ·  busiest {busiest:0}%";

        // GPU
        if (s.Gpus.Count > 0)
        {
            var g = s.Gpus[0];
            GpuName.Text = g.Name;
            GpuTotal.Value = g.UtilPercent;
            GpuDetail.Text = string.Join("  ·  ", new[]
            {
                g.TemperatureC is { } gt ? $"{gt:0} °C" : null,
                g.PowerWatts is { } w ? $"{w:0} W" : null,
                g.CoreClockMhz is { } c ? $"{c:0} MHz" : null,
                g.FanPercent is { } f ? $"fan {f:0}%" : null,
            }.Where(x => x is not null));

            double vramShare = Share(g.VramUsedBytes, g.VramTotalBytes);
            VramText.Text = $"VRAM  {Gb(g.VramUsedBytes)} / {Gb(g.VramTotalBytes)} GB  ({vramShare:0}%)";
            VramBar.Value = vramShare;
            string throttle = g.ThrottleReasons.Count > 0 ? string.Join(", ", g.ThrottleReasons) : "none";
            GpuExtra.Text = $"Encoder {g.EncoderPercent ?? 0:0}%  ·  Decoder {g.DecoderPercent ?? 0:0}%  ·  Throttling: {throttle}";
        }
        else
        {
            GpuName.Text = "No supported GPU sensor";
        }

        // Memory
        long used = s.Memory.TotalBytes - s.Memory.AvailableBytes;
        double commitShare = Share(s.Memory.CommitBytes, s.Memory.CommitLimitBytes);
        MemUsed.Value = used / 1073741824.0;
        MemTotal.Text = $" / {Gb(s.Memory.TotalBytes)} GB";
        MemDetail.Text = $"{Share(used, s.Memory.TotalBytes):0}% in use  ·  {s.Memory.HardFaultsPerSec:N0} hard faults/s";
        CommitText.Text = $"Commit  {Gb(s.Memory.CommitBytes)} / {Gb(s.Memory.CommitLimitBytes)} GB  ({commitShare:0}%)";
        CommitBar.Value = commitShare;

        // Disks
        while (_diskRows.Count < s.Disks.Count) _diskRows.Add(new DiskRow());
        while (_diskRows.Count > s.Disks.Count) _diskRows.RemoveAt(_diskRows.Count - 1);
        for (int i = 0; i < s.Disks.Count; i++)
        {
            var d = s.Disks[i];
            var row = _diskRows[i];
            row.Name = d.Name;
            row.Active = Math.Round(d.ActivePercent);
            row.ActiveText = $"{d.ActivePercent:0}%";
            row.Throughput = $"R {Rate(d.ReadBytesPerSec)}   W {Rate(d.WriteBytesPerSec)}";
        }

        ShowProcesses(s);
        ShowFindings(s);

        Status.Text = $"Live  ·  {s.Time:HH:mm:ss}{(_options.Demo ? "  ·  demo data" : "")}";
        Overhead.Text = ViewText.OwnCost(s.Self, Environment.ProcessId);
        Beat();
    }

    private void ShowWorkload(Snapshot s)
    {
        var workload = s.Workload;
        bool primary = workload.PrimaryPid != 0;
        string kind = (primary, workload.Capturing) switch
        {
            (true, true) => "Gaming and capturing",
            (true, false) => "Gaming",
            (false, true) => "Capturing",
            _ => "Desktop",
        };
        WorkloadTitle.Text = primary ? $"{kind}  ·  {Short(workload.PrimaryName)}" : kind;

        var detail = new List<string>();
        if (s.Frames is { } frames) detail.Add($"{frames.Fps:0} fps, 1% low {frames.LowFps:0}");
        if (primary) detail.Add("Analysis is centred on this app");
        else detail.Add("No game or GPU-heavy app detected");
        if (workload.Capturing && workload.CaptureName.Length > 0) detail.Add($"video encoder in use by {Short(workload.CaptureName)}");
        WorkloadDetail.Text = string.Join("  ·  ", detail);
    }

    private void ShowProcesses(Snapshot s)
    {
        // Show only as many rows as fit, so the last one is never cut in half.
        int fit = Math.Max(1, (int)(ProcessHost.ActualHeight / ProcessRowHeight));
        var visible = _ranker.Rank(s.Processes).Take(fit).ToList();
        double full = _barScale.Next(visible.Count > 0 ? visible.Max(p => p.CpuPercent) : 0);

        foreach (var gone in _processRows.Keys.Where(pid => !visible.Exists(p => p.Pid == pid)).ToList())
            _processRows.Remove(gone);

        foreach (var p in visible)
        {
            if (!_processRows.TryGetValue(p.Pid, out var row)) _processRows[p.Pid] = row = new ProcessRow();
            row.Name = p.Name;
            row.Bar = 100 * p.CpuPercent / full;
            row.Cpu = $"{p.CpuPercent:0.0}%";
            row.Gpu = p.GpuPercent >= 0.05 ? $"{p.GpuPercent:0.0}%" : "";
            row.Memory = $"{p.PrivateBytes / 1048576.0:N0} MB";
            row.Vram = p.VramBytes > 0 ? $"{p.VramBytes / 1048576.0:N0} MB" : "";
            row.HardFaults = p.HardFaultsPerSec >= 1 ? $"{p.HardFaultsPerSec:N0}" : "";
            row.Written = p.WriteBytesPerSec >= 10 * 1024 ? Rate(p.WriteBytesPerSec) : "";
        }

        Processes.Sync(visible.ConvertAll(p => p.Pid), pid => Present(_processRows[pid], "ProcessRowTemplate"));
    }

    private void ShowFindings(Snapshot s)
    {
        foreach (var gone in _findingRows.Keys.Where(id => !s.Findings.Exists(f => f.Id == id)).ToList())
            _findingRows.Remove(gone);

        foreach (var finding in s.Findings)
        {
            if (!_findingRows.TryGetValue(finding.Id, out var row)) _findingRows[finding.Id] = row = new FindingRow();
            row.Update(finding);
        }

        Findings.Sync(s.Findings.ConvertAll(f => f.Id), id => Present(_findingRows[id], "FindingTemplate"));
        FindingCount.Text = s.Findings.Count switch
        {
            0 => "",
            1 => "1 finding",
            var n => $"{n} findings",
        };

        bool gathering = s.WatchNeededMinutes > 0 && s.WatchedMinutes < s.WatchNeededMinutes;
        WatchNote.Visibility = gathering ? Visibility.Visible : Visibility.Collapsed;
        if (gathering)
            WatchNote.Text = $"Long-term checks (constant disk writers, memory growth, stuck background apps) need {s.WatchNeededMinutes:0} minutes of history. Watching for {s.WatchedMinutes:0} so far.";

        AllClearDetail.Text = s.Workload.PrimaryPid != 0
            ? $"Nothing is holding {Short(s.Workload.PrimaryName)} back right now."
            : "Nothing is holding this PC back right now.";
        SetAllClear(s.Findings.Count == 0);
    }

    private void SetAllClear(bool allClear)
    {
        if (allClear == _allClear) return;
        _allClear = allClear;

        if (!allClear)
        {
            AllClear.Animate(OpacityProperty, 0, Motion.Fast, Motion.Leave);
            return;
        }

        // The panel fades in once the last card has left, and the tick draws itself as it arrives.
        // The tick is hidden first (its dash offset pushed past its length), or it would sit there fully
        // drawn from last time until the draw-in began.
        AllClear.Animate(OpacityProperty, 1, Motion.Slow, delay: Motion.Fast);
        // It is also made invisible until then, because a round line cap still draws a dot at the start
        // of a path whose stroke is entirely dashed away.
        TimeSpan drawAt = Motion.Fast + Motion.Fast;
        AllClearTick.Jump(Shape.StrokeDashOffsetProperty, Motion.Active ? 12 : 0);
        AllClearTick.Jump(OpacityProperty, Motion.Active ? 0 : 1);
        AllClearTick.Animate(OpacityProperty, 1, Motion.Fast, delay: drawAt);
        AllClearTick.Animate(Shape.StrokeDashOffsetProperty, 0, Motion.Slow, delay: drawAt);
    }

    /// <summary>One ring out from the dot beside the title each time a sample lands: proof the data is live.</summary>
    private void Beat()
    {
        LiveDot.Fill = LiveHalo.Fill;
        if (!Motion.Active) return;

        // A style without travel gets a ring that fades at a fixed size rather than one that grows.
        var scale = (ScaleTransform)LiveHalo.RenderTransform;
        if (Motion.Profile.Travel)
        {
            var grow = new DoubleAnimation(1, 2.8, Motion.Pulse) { EasingFunction = Motion.Arrive };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }
        else
        {
            scale.Jump(ScaleTransform.ScaleXProperty, 2);
            scale.Jump(ScaleTransform.ScaleYProperty, 2);
        }
        LiveHalo.BeginAnimation(OpacityProperty, new DoubleAnimation(0.5, 0, Motion.Pulse));
    }

    /// <summary>On launch the cards rise into place one after another instead of all appearing at once.</summary>
    private void PlayEntrance()
    {
        if (!Motion.Active) return;

        // Only the overview's cards rise one by one; a run that opens on another view shows it at once.
        FrameworkElement[] parts = _view == View.Overview
            ? [Header, CpuCard, GpuCard, MemoryCard, DiskCard, ProcessCard, FindingsCard]
            : [Header, FindingsCard];
        for (int i = 0; i < parts.Length; i++)
        {
            var rise = new TranslateTransform(0, 12);
            parts[i].RenderTransform = rise;
            parts[i].Opacity = 0;
            parts[i].Animate(OpacityProperty, 1, Motion.Slow, delay: i * Motion.Stagger);
            rise.Animate(TranslateTransform.YProperty, 0, Motion.Slow, delay: i * Motion.Stagger);
        }
    }

    private void ToggleSettings(object sender, RoutedEventArgs e) => SetSettingsOpen(!_settingsOpen);

    private void CloseSettings(object sender, RoutedEventArgs e) => SetSettingsOpen(false);

    private void SetSettingsOpen(bool open)
    {
        _settingsOpen = open;
        var drop = (TranslateTransform)SettingsPanel.RenderTransform;
        if (open)
        {
            SettingsLayer.Visibility = Visibility.Visible;
            SettingsPanel.Jump(OpacityProperty, Motion.Active ? 0 : 1);
            drop.Jump(TranslateTransform.YProperty, Motion.Active && Motion.Profile.Travel ? -8 : 0);
            SettingsPanel.Animate(OpacityProperty, 1, Motion.Base);
            drop.Animate(TranslateTransform.YProperty, 0, Motion.Base);
        }
        else
        {
            if (Motion.Profile.Travel) drop.Animate(TranslateTransform.YProperty, -8, Motion.Fast, Motion.Leave);
            SettingsPanel.Animate(OpacityProperty, 0, Motion.Fast, Motion.Leave, then: () =>
            {
                // Reopened before the fade finished: leave it showing.
                if (!_settingsOpen) SettingsLayer.Visibility = Visibility.Collapsed;
            });
        }
    }

    private void ShowMotionChoice()
    {
        _showingMotionChoice = true;
        (Motion.Mode switch
        {
            MotionMode.Always => MotionAlways,
            MotionMode.Off => MotionOff,
            _ => MotionWhileFocused,
        }).IsChecked = true;
        _showingMotionChoice = false;
    }

    private void MotionPicked(object sender, RoutedEventArgs e)
    {
        if (_showingMotionChoice || sender is not RadioButton { Tag: string tag }) return;

        Motion.Mode = Enum.Parse<MotionMode>(tag);
        DriftChanged();
        _settings.Motion = Motion.Mode;
        if (!_options.Unattended) _settings.Save(); // capture runs must not rewrite the user's preference
    }

    private void ListMotionStyles()
    {
        foreach (var profile in MotionProfile.All)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Style = (Style)FindResource("OptionTitle"), Text = profile.Name });
            text.Children.Add(new TextBlock { Style = (Style)FindResource("OptionDetail"), Text = profile.Summary });

            var option = new RadioButton
            {
                Style = (Style)FindResource("Option"),
                GroupName = "MotionStyle",
                Tag = profile.Id,
                Content = text,
                IsChecked = profile == Motion.Profile,
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(option, "Style_" + profile.Id);
            option.Checked += MotionStylePicked; // attached after IsChecked, so listing the styles saves nothing
            MotionStyles.Children.Add(option);
        }
    }

    private void MotionStylePicked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string id }) return;

        // Takes effect from the next change on screen; anything already moving finishes as it started.
        Motion.Profile = MotionProfile.Find(id);
        DriftChanged();
        _settings.MotionStyle = Motion.Profile.Id;
        if (!_options.Unattended) _settings.Save();
    }

    /// <summary>Starts or stops the scenes' slow turn when what permits it (focus, the setting, the style) changes.</summary>
    private void SystemSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Motion.Reduced = _options.NoMotion || !SystemParameters.ClientAreaAnimation;
        ShowSystemMotion();
        DriftChanged();
    }

    private void ShowSystemMotion()
    {
        bool off = !SystemParameters.ClientAreaAnimation;
        MotionSystemNote.Visibility = off || Motion.Sparing ? Visibility.Visible : Visibility.Collapsed;
        MotionSystemNote.Text = off
            ? "Animation effects are turned off in Windows, so animations stay off whatever is chosen here."
            : "On battery power and in a remote session animations stay off whatever is chosen here: every frame costs charge, or has to be sent.";
    }

    private void DriftChanged()
    {
        CoreView.SetDrift();
        Terrain.SetDrift();
        Skyline.SetDrift();
    }

    private ContentPresenter Present(object row, string template) =>
        new() { Content = row, ContentTemplate = (DataTemplate)FindResource(template) };

    private static double Share(long part, long whole) => whole > 0 ? 100.0 * part / whole : 0;

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0");

    private static string Short(string processName) => Core.Analysis.RuleContext.Short(processName);

    private static string Rate(double bytesPerSec) => bytesPerSec >= 1048576
        ? $"{bytesPerSec / 1048576:0.0} MB/s"
        : $"{bytesPerSec / 1024:0} KB/s";
}
