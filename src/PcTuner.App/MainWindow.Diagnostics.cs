using PcTuner.Core.Control;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PcTuner.App;

// Development aids for checking the UI without a person watching it. None of this runs in normal use.
//
//   --demo [--demo-interval ms]         scripted fake data instead of the collector (see DemoFeed)
//   --demo-sound                        with --demo: keep the sound finding (seconds 23 to 28 of the loop) up all the time; it has a fix to follow step by step
//                                       (steps for --try: guide:<fix or finding id>, e.g. guide:no-sound, then
//                                       guide:did, guide:skip, guide:works, guide:open, guide:back, guide:close)
//   --demo-idle                         with --demo: a quiet desktop for the whole script, with the graphics card busy all the same;
//                                       for "what is using it" (--try select:gpu.0.util, select:cpu.total, select:mem.used, select:mem.commit,
//                                       select:gpu.0.vram) and its finding's fix (guide:graphics-busy-at-idle);
//                                       "inspector:end" (or "inspector:260") scrolls that panel, to picture what is further down
//   --no-motion                         behave as if Windows' animation effects were turned off
//   --animation-fps <n>                 cap animation frame rate (default: the display's refresh rate)
//   --motion <whilefocused|always|off>  use this animation setting for the run, without saving it
//                                       (capture runs default to "always", since they sit in the background)
//   --motion-style <id>                 use this motion profile for the run, without saving it
//                                       (research, depth, showcase, still)
//   --look <name>=<value>,...           start with these choices of the Customize panel, without saving them
//                                       (the names of CockpitSettings: theme=carbon,cooler=aio360,spin=always)
//   --card <name>|<pci id>[;...]        draw these adapters in place of the ones Windows reports, _ for a space
//   --cpu <name>|<layout>               draw this processor in place of the one Windows reports, _ for a space;
//                                       the layout is its cores by cache and kind: 8x2,8x2 or 8x2+16 (see ThreadPlace)
//   --slots <gb,gb,...>[|<type>[|<form>]]
//                                       draw these memory slots, 0 for an empty one: 0,16,0,16|DDR5|DIMM
//                                       (a form can be given for each: 8,16|DDR5|Soldered,SODIMM)
//   --no-pointer                        nothing reacts to the mouse, so a picture has no highlight
//   --try <step>:<what>,...             do these from the sixth sample on (see RunSteps)
//   --size <w>,<h>                      open at this size, to check the narrowest the window goes
//   --at <x>,<y>                        open with the top left corner there, to choose the monitor
//   --no-activate                       open without taking focus
//   --activate                          let a capture run take focus, to exercise the focused path
//   --settings-at <sample>              open the settings panel when that sample lands
//   --view <scene|memory|storage|health|health-all|history|record|setup>
//                                       start in that view (storage steps for --try: section:map|writes|leftovers,
//                                       drive:C, into:Games\Steam, pick:<name in the list>, colour:folder|age,
//                                       scan:W (asks first: scan:W! presses Scan), cancel, rescan, filter:<text>, file:<n>, who;
//                                       leftovers: left:find, left:traces:<name>, left:pick:<n>, left:unfold:<n>, left:fold:<n>,
//                                       left:press1, left:keep, left:history, left:mappress1, left:start, left:cancel, left:leave; in the demo only: left:press2, left:mappress2)
//   --switch-at <sample> <view>         change to that view when that sample lands, to capture the change
//   --press-fix-at <sample> <presses>   in the setup view of a demo, press the first button in the list of changes
//                                       when that sample lands and every second sample after, that many times.
//                                       It acts on the pretend PC: 1 = preview, 2 = change, 3 = preview undo, 4 = undo
//   --open <program>                    in the memory view, show that program's processes (e.g. chrome.exe)
//   --maximized                         fill the screen, to measure at the size most people use
//   --screenshot <png> [samples]        save one image after that many samples (default 8), then exit
//   --burst <dir> <sample> <frames> <ms> [x,y,w,h]
//                                       starting when that sample lands, save a frame every <ms> and a
//                                       contact sheet of them all, optionally cropped, then exit
//   --frame-log <txt> <samples>         record the gap between rendered frames for that long, then exit
//   --cost-log <csv>                    write, once a second, how many pictures of the drawing were made; changes
//                                       nothing else about the run, so the window can be measured from outside
public partial class MainWindow
{
    private sealed record Options
    {
        public bool Demo { get; init; }
        public TimeSpan DemoInterval { get; init; } = TimeSpan.FromSeconds(1);
        public bool NoMotion { get; init; }
        public bool NoPointer { get; init; }
        public int? AnimationFps { get; init; }
        public string? ScreenshotPath { get; init; }
        public int ScreenshotAfter { get; init; } = 8;
        /// <summary>Steps to run at the sixth sample, for checking screens that need a click: "select:app:Discord,palette:temp".</summary>
        public string? Try { get; init; }
        public string? BurstDir { get; init; }
        public int BurstAfter { get; init; }
        public int BurstFrames { get; init; }
        public int BurstIntervalMs { get; init; }
        public Rect? BurstCrop { get; init; }
        public string? FrameLogPath { get; init; }
        public int FrameLogSamples { get; init; }

        public MotionMode? MotionMode { get; init; }
        public string? MotionStyle { get; init; }
        public IReadOnlyList<(string Name, string Value)> Look { get; init; } = [];
        /// <summary>A graphics card to pretend to have: its name and PCI address, as Windows gives them.</summary>
        public (string Name, string Id)[]? Cards { get; init; }
        /// <summary>A processor to pretend to have.</summary>
        public Core.Machine.Processor? Processor { get; init; }
        /// <summary>Memory slots to pretend to have.</summary>
        public List<Core.Machine.MemorySlot>? Slots { get; init; }
        public bool Activate { get; init; }
        public bool NoActivate { get; init; }
        public bool MemoryView { get; init; }
        public bool HealthView { get; init; }
        public bool HealthAll { get; init; }
        public string View { get; init; } = "";
        public int SwitchAt { get; init; }
        public string SwitchTo { get; init; } = "";
        public int PressFixAt { get; init; }
        public int PressFixTimes { get; init; }
        public string? OpenProgram { get; init; }
        public Size? WindowSize { get; init; }
        public Point? WindowAt { get; init; }
        public bool Maximized { get; init; }
        public int SettingsAt { get; init; }

        /// <summary>A capture run: it exits by itself and must leave the user's saved preferences alone.</summary>
        public bool Unattended => ScreenshotPath is not null || BurstDir is not null || FrameLogPath is not null;

        /// <summary>Whether the window should open without taking focus.</summary>
        public bool Background => NoActivate || (Unattended && !Activate);

        public static Options Parse(string[] args)
        {
            var options = new Options
            {
                Demo = args.Contains("--demo"), NoMotion = args.Contains("--no-motion"),
                Activate = args.Contains("--activate"), NoActivate = args.Contains("--no-activate"),
                Maximized = args.Contains("--maximized"),
            };

            options = options with { NoPointer = args.Contains("--no-pointer") };
            if (options.Demo && args.Contains("--demo-sound")) DemoFeed.Sound = true;
            if (options.Demo && args.Contains("--demo-idle")) DemoFeed.Idle = true;
            if (After("--try") is [var steps, ..]) options = options with { Try = steps };
            if (After("--view") is [var view, ..])
                options = options with { View = view, MemoryView = view == "memory", HealthView = view.StartsWith("health"), HealthAll = view == "health-all" };
            if (After("--switch-at") is [var switchAt, var switchTo, ..])
                options = options with { SwitchAt = int.Parse(switchAt), SwitchTo = switchTo };
            if (After("--press-fix-at") is [var pressAt, var presses, ..])
                options = options with { PressFixAt = int.Parse(pressAt), PressFixTimes = int.Parse(presses) };
            if (After("--open") is [var program, ..]) options = options with { OpenProgram = program };

            if (After("--size") is [var dimensions, ..] && dimensions.Split(',') is [var w, var h])
                options = options with { WindowSize = new Size(double.Parse(w), double.Parse(h)) };

            if (After("--at") is [var spot, ..] && spot.Split(',') is [var x, var y])
                options = options with { WindowAt = new Point(double.Parse(x, CultureInfo.InvariantCulture), double.Parse(y, CultureInfo.InvariantCulture)) };

            if (After("--motion") is [var mode, ..])
                options = options with { MotionMode = Enum.Parse<MotionMode>(mode, ignoreCase: true) };

            if (After("--motion-style") is [var style, ..])
                options = options with { MotionStyle = style };

            if (After("--look") is [var look, ..])
                options = options with { Look = [.. look.Split(',').Select(c => c.Split('=', 2)).Where(c => c.Length == 2).Select(c => (c[0], c[1]))] };

            if (After("--card") is [var cards, ..]) // several with a semicolon between them
                options = options with { Cards = [.. cards.Split(';').Select(c => c.Split('|')).Where(c => c.Length == 2).Select(c => (c[0].Replace('_', ' '), c[1]))] };

            if (After("--cpu") is [var cpu, ..])
            {
                string[] parts = cpu.Split('|');
                string name = parts[0].Replace('_', ' ');
                options = options with { Processor = new(name, Core.Machine.ProcessorCatalogue.Find(name), parts.Length > 1 ? Core.Machine.ThreadPlace.Parse(parts[1]) : []) };
            }

            if (After("--slots") is [var slots, ..])
            {
                string[] parts = slots.Split('|');
                options = options with
                {
                    Slots = [.. parts[0].Split(',').Select((g, i) => new Core.Machine.MemorySlot
                    {
                        SizeBytes = long.Parse(g) << 30, Type = parts.Length > 1 ? parts[1] : "DDR4", Form = parts.Length > 2 ? parts[2].Split(',') is var forms && i < forms.Length ? forms[i] : forms[^1] : "DIMM",
                    })],
                };
            }

            if (After("--settings-at") is [var settingsAt, ..])
                options = options with { SettingsAt = int.Parse(settingsAt) };

            if (After("--demo-interval") is [var interval, ..])
                options = options with { DemoInterval = TimeSpan.FromMilliseconds(int.Parse(interval)) };

            if (After("--animation-fps") is [var fps, ..])
                options = options with { AnimationFps = int.Parse(fps) };

            if (After("--screenshot") is [var path, .. var rest])
                options = options with
                {
                    ScreenshotPath = path,
                    ScreenshotAfter = rest is [var n, ..] && int.TryParse(n, out int samples) ? samples : 8,
                };

            if (After("--burst") is [var dir, var sample, var frames, var ms, .. var tail])
            {
                options = options with
                {
                    BurstDir = dir, BurstAfter = int.Parse(sample), BurstFrames = int.Parse(frames), BurstIntervalMs = int.Parse(ms),
                };
                if (tail is [var crop, ..] && crop.Split(',') is { Length: 4 } c)
                    options = options with { BurstCrop = new Rect(double.Parse(c[0]), double.Parse(c[1]), double.Parse(c[2]), double.Parse(c[3])) };
            }

            if (After("--cost-log") is [var cost, ..]) Scene.FrameMeter.WriteTo(cost);

            if (After("--frame-log") is [var log, var count, ..])
                options = options with { FrameLogPath = log, FrameLogSamples = int.Parse(count) };

            return options;

            string[] After(string flag)
            {
                int at = Array.IndexOf(args, flag);
                return at < 0 ? [] : args[(at + 1)..];
            }
        }
    }

    private readonly List<double> _updateMs = []; // time spent applying each sample on the UI thread
    private readonly List<double> _frameGaps = [];
    private TimeSpan _lastFrame;

    private void AfterSample()
    {
        if (_options.SettingsAt == _received) SetSettingsOpen(true);
        if (_options.SwitchAt == _received && TabFor(_options.SwitchTo) is { } tab) tab.IsChecked = true;
        int sincePress = _received - _options.PressFixAt;
        if (_options.PressFixAt > 0 && sincePress >= 0 && sincePress % 2 == 0 && sincePress / 2 < _options.PressFixTimes) PressFirstFix();

        if (_options.Try is { } trying && _received == 6) _ = RunTry(trying);

        if (_options.ScreenshotPath is { } path && _received == _options.ScreenshotAfter)
        {
            // Let this sample be shown completely before capturing: a finding makes room and fades in, colours and
            // the heading change over, for about half a second. Waiting for the app to fall idle used to be enough,
            // because the drawing asked for every frame until it had settled. At a calm pace the app is idle
            // between two pictures, and a capture taken then was half the old reading and half the new.
            var settled = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(700) };
            settled.Tick += (_, _) =>
            {
                settled.Stop();
                Save(Capture(), path);
                Close();
            };
            settled.Start();
        }

        if (_options.BurstDir is not null && _received == _options.BurstAfter) StartBurst();

        if (_options.FrameLogPath is not null)
        {
            if (_received == 1)
            {
                CompositionTarget.Rendering += RecordFrame;
                CoreView.DrawnGaps = [];
            }
            if (_received == _options.FrameLogSamples) FinishFrameLog();
        }
    }

    private System.Windows.Controls.RadioButton? TabFor(string view) => view switch
    {
        "overview" => OverviewTab, "scene" => SceneTab, "explore" => ExploreTab, "watch" => WatchTab, "memory" => MemoryTab, "storage" => StorageTab, "health" or "health-all" => HealthTab,
        "history" => HistoryTab, "record" => RecordTab, "setup" => SetupTab, _ => null,
    };

    private BitmapSource Capture()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var bitmap = new RenderTargetBitmap(
            (int)(Root.ActualWidth * dpi.DpiScaleX), (int)(Root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(Root);
        bitmap.Freeze();
        return bitmap;
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        if (System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) is { } folder) Directory.CreateDirectory(folder);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private void StartBurst()
    {
        Directory.CreateDirectory(_options.BurstDir!);
        var frames = new List<(BitmapSource Image, double Ms)>();
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(_options.BurstIntervalMs) };

        void Grab()
        {
            double ms = clock.Elapsed.TotalMilliseconds;
            BitmapSource image = Capture();
            if (_options.BurstCrop is { } crop)
            {
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                image = new CroppedBitmap(image, new Int32Rect(
                    (int)(crop.X * scale), (int)(crop.Y * scale), (int)(crop.Width * scale), (int)(crop.Height * scale)));
                image.Freeze();
            }
            frames.Add((image, ms));
        }

        timer.Tick += (_, _) =>
        {
            Grab();
            if (frames.Count < _options.BurstFrames) return;

            timer.Stop();
            for (int i = 0; i < frames.Count; i++)
                Save(frames[i].Image, System.IO.Path.Combine(_options.BurstDir!, $"frame_{i:00}_{frames[i].Ms:0}ms.png"));
            Save(ContactSheet(frames), System.IO.Path.Combine(_options.BurstDir!, "sheet.png"));
            Close();
        };

        // The first frame is taken once this sample's layout has run, which is when new items start moving.
        Dispatcher.BeginInvoke(() =>
        {
            clock.Restart();
            Grab();
            timer.Start();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>All frames of a burst on one image, each labelled with the time it was taken.</summary>
    private static BitmapSource ContactSheet(List<(BitmapSource Image, double Ms)> frames)
    {
        const int Columns = 4;
        const double Gutter = 10, Caption = 22;

        // Shrink wide captures so four columns stay a readable size.
        double scale = Math.Min(1, 520.0 / frames[0].Image.PixelWidth);
        double w = frames[0].Image.PixelWidth * scale, h = frames[0].Image.PixelHeight * scale;
        int rows = (frames.Count + Columns - 1) / Columns;
        double sheetW = Columns * (w + Gutter) + Gutter, sheetH = rows * (h + Caption + Gutter) + Gutter;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, sheetW, sheetH));
            for (int i = 0; i < frames.Count; i++)
            {
                double x = Gutter + (i % Columns) * (w + Gutter), y = Gutter + (i / Columns) * (h + Caption + Gutter);
                var label = new FormattedText($"{frames[i].Ms:0} ms", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 13, Brushes.White, 1.0);
                dc.DrawText(label, new Point(x, y));
                dc.DrawImage(frames[i].Image, new Rect(x, y + Caption, w, h));
            }
        }

        var sheet = new RenderTargetBitmap((int)sheetW, (int)sheetH, 96, 96, PixelFormats.Pbgra32);
        sheet.Render(visual);
        sheet.Freeze();
        return sheet;
    }

    private void RecordFrame(object? sender, EventArgs e)
    {
        // The event can fire more than once for the same frame; RenderingTime identifies the frame.
        TimeSpan frame = ((RenderingEventArgs)e).RenderingTime;
        if (frame == _lastFrame) return;
        if (_lastFrame != TimeSpan.Zero) _frameGaps.Add((frame - _lastFrame).TotalMilliseconds);
        _lastFrame = frame;
    }

    private void FinishFrameLog()
    {
        CompositionTarget.Rendering -= RecordFrame;
        var gaps = _frameGaps.Order().ToList();
        if (gaps.Count > 0)
        {
            double median = gaps[gaps.Count / 2];
            // The window may draw more often than the scene, which skips frames to keep an even pace of its own.
            var drawn = CoreView.DrawnGaps?.Order().ToList() ?? [];
            File.WriteAllLines(_options.FrameLogPath!,
            [
                $"frames: {gaps.Count + 1}",
                $"window: {ActualWidth:0} x {ActualHeight:0}, {WindowState}, at {Left:0},{Top:0}",
                $"median gap: {median:0.0} ms ({1000 / median:0} fps)",
                $"95th percentile: {gaps[(int)(gaps.Count * 0.95)]:0.0} ms",
                $"99th percentile: {gaps[(int)(gaps.Count * 0.99)]:0.0} ms",
                $"worst: {gaps[^1]:0.0} ms",
                $"gaps over 2x median (a dropped frame): {gaps.Count(g => g > 2 * median + 1)}",
                $"gaps over 50 ms (a visible hitch): {gaps.Count(g => g > 50)}",
                $"applying a sample on the UI thread: median {_updateMs.Order().ElementAt(_updateMs.Count / 2):0.0} ms, worst after the first {_updateMs.Skip(1).Max():0.0} ms, first {_updateMs[0]:0.0} ms",
                drawn.Count == 0 ? "the 3D scene drew single pictures only, or was not on screen"
                    : $"the 3D scene: {drawn.Count} drawings, median gap {drawn[drawn.Count / 2]:0.0} ms ({1000 / drawn[drawn.Count / 2]:0} fps), 95th percentile {drawn[(int)(drawn.Count * 0.95)]:0.0} ms, 99th {drawn[(int)(drawn.Count * 0.99)]:0.0} ms, worst {drawn[^1]:0.0} ms",
            ]);
        }
        Close();
    }

    // Does what a few clicks would, so a screenshot can show the screens behind them. Anything that would
    // change something (a watch, an alert, a hold) is only ever done in the demo.
    private async Task RunTry(string steps)
    {
        try
        {
            await RunSteps(steps);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A step that fails is the finding: it goes in the log instead of vanishing with the task.
            PcTuner.Core.Log.Error($"--try '{steps}' failed", e);
        }
    }

    /// <summary>One sheet of the Cockpit from eight sides, and from above and below: "turntable.png" or "turntable.png/12" for another height.</summary>
    private void SaveAround(string arg)
    {
        string[] parts = arg.Split('/');
        double pitch = parts.Length > 1 ? double.Parse(parts[1]) : 24;
        const int Across = 4, Rows = 2;
        int w = (int)(SceneCard.ActualWidth - CoreView.Inset.Right), h = (int)SceneCard.ActualHeight;
        var sheet = new DrawingVisual();
        using (var dc = sheet.RenderOpen())
            for (int i = 0; i < Across * Rows; i++)
            {
                CoreView.LookFrom(-35 + i * 45, pitch);
                SceneCard.UpdateLayout();
                var one = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                one.Render(SceneCard);
                dc.DrawImage(one, new Rect(i % Across * w / 2.0, i / Across * h / 2.0, w / 2.0, h / 2.0));
            }
        var all = new System.Windows.Media.Imaging.RenderTargetBitmap(w * Across / 2, h * Rows / 2, 96, 96, PixelFormats.Pbgra32);
        all.Render(sheet);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(all));
        using var file = File.Create(PcTuner.Core.Store.DataFolder.PathOf(parts[0]));
        encoder.Save(file);
    }

    private async Task RunSteps(string steps)
    {
        foreach (string step in steps.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int cut = step.IndexOf(':');
            string what = cut < 0 ? step : step[..cut], arg = cut < 0 ? "" : step[(cut + 1)..];
            switch (what)
            {
                case "select": Select(arg, pin: true); break;
                // Scrolls the inspector, to picture what is further down: "inspector:260", or "inspector:end".
                case "inspector": _inspectorScroll?.ScrollToVerticalOffset(arg == "end" ? double.MaxValue : double.Parse(arg, CultureInfo.InvariantCulture)); break;
                case "spike" when _spikes is { } spikes && int.TryParse(arg, out int nth) && nth < spikes.Spikes.Count: OpenSpike(SpikeText.Key(spikes.Spikes[nth])); break;
                case "point": CoreView.PointAt(arg); break;
                case "turn": { var a = arg.Split('/'); CoreView.LookFrom(double.Parse(a[0]), a.Length > 1 ? double.Parse(a[1]) : 30); break; }
                case "around": SaveAround(arg); break;
                case "look":
                {
                    // Changes a choice as the panel would: "look:theme=carbon".
                    var pair = arg.Split('=', 2);
                    var to = _look;
                    if (CockpitSettings.TrySet(ref to, pair[0], pair[1])) ChangeLook(_ => to);
                    break;
                }
                case "census": PcTuner.Core.Log.Info("census: " + CoreView.Census); break;
                case "pull": PullClicked(this, new RoutedEventArgs()); break;
                case "wait": await Task.Delay(int.Parse(arg)); break;
                case "reach": PcTuner.Core.Log.Info("in reach: " + string.Join(", ", CoreView.TagsInReach().OrderBy(t => t.Key).Select(t => $"{t.Key} {t.Value}"))); break;
                case "palette":
                    OpenPalette(this, new RoutedEventArgs());
                    PaletteBox.Text = arg;
                    break;
                case "watch" when _options.Demo: await Ask(new Command { Kind = CommandKind.WatchStart, Program = arg, Minutes = 1 }); break;
                case "alert" when _options.Demo: await Ask(new Command { Kind = CommandKind.AlertSet, Alert = new PcTuner.Core.Watch.AlertRule { Metric = arg, Op = PcTuner.Core.Watch.AlertOp.Above, Value = 1, ForSeconds = 2 } }); break;
                case "hold" when _options.Demo: await Ask(new Command { Kind = CommandKind.HoldStart, Program = arg }); break;
                case "section" or "drive" or "into" or "pick" or "colour" or "scan" or "filter" or "file" or "who" or "cancel" or "rescan": await StorageStep(what, arg); break;
                case "left": await LeftStep(arg); break;
                case "guide": await GuideStep(arg); break;
                case "release" when _options.Demo: await Ask(new Command { Kind = CommandKind.HoldRelease, Target = "" }); break;
            }
        }
    }
}
