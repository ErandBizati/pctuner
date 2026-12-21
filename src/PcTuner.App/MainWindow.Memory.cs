using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PcTuner.App.Controls;
using PcTuner.Core;
using PcTuner.App.Scene;

namespace PcTuner.App;

/// <summary>
/// The memory view: where the commit has gone, program by program, and what each of them is doing. It only
/// reports. Nothing here closes or changes a program.
/// </summary>
public partial class MainWindow
{
    private const string OtherKey = "\0other";
    private const string SystemKey = "\0system";
    private const int ColoredPrograms = 3;

    // Checked for colour vision deficiency on the card's background, against each other in any order.
    private static readonly Brush[] ProgramFills = [Solid("#3987E5"), Solid("#D95926"), Solid("#199E70")];
    private static Brush OtherFill => Look.Solid(Look.Faint);
    private static Brush SystemFill => Look.Solid(Theme.Current.Dark ? Look.Edge : Look.Dim);

    private readonly MemoryRanker _memoryRanker = new();
    private readonly ColorSlots _colorSlots = new(ColoredPrograms);
    private readonly Dictionary<string, ProgramRow> _programRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PartRow> _partRows = [];
    private readonly Dictionary<int, string?> _roles = [];
    private readonly HashSet<string> _openPrograms = new(StringComparer.OrdinalIgnoreCase);
    private View _view = View.Scene;

    // In the order of the tabs, so a change of view knows whether it is moving right or left.
    private enum View { Scene, Overview, Explore, Watch, Memory, Storage, Health, History, Record, Setup }

    private void ShowOverview(object sender, RoutedEventArgs e) => ShowView(View.Overview);

    private void ShowMemoryView(object sender, RoutedEventArgs e) => ShowView(View.Memory);

    private void OpenMemoryView(object sender, System.Windows.Input.MouseButtonEventArgs e) => MemoryTab.IsChecked = true;

    private FrameworkElement ViewOf(View view) => view switch
    {
        View.Scene => SceneView,
        View.Explore => ExploreView,
        View.Watch => WatchView,
        View.Memory => MemoryView,
        View.Storage => StorageView,
        View.Health => HealthView,
        View.History => HistoryView,
        View.Record => RecordView,
        View.Setup => SetupView,
        _ => OverviewView,
    };

    private void ShowView(View view)
    {
        if (!IsInitialized || view == _view) return;
        FrameworkElement leaving = ViewOf(_view), coming = ViewOf(view);
        bool forward = view > _view;
        View left = _view;
        _view = view;
        if (left == View.Storage) LeaveStorage();

        // In a style with depth, a picture of the view being left turns away while the new one comes forward.
        // It has to be taken before the views are swapped.
        bool depth = Motion.Active && Motion.Profile.Depth;
        if (depth) Flip.Play(leaving, forward);

        foreach (View other in Enum.GetValues<View>())
            if (ViewOf(other) != coming) ViewOf(other).Visibility = Visibility.Collapsed;
        coming.Visibility = Visibility.Visible;

        // The views fill the same space, so one sliding over the other would say nothing; the new one fades in,
        // and with depth it also comes up from slightly smaller, as if from behind the one that left.
        if (coming.RenderTransform is not ScaleTransform scale)
        {
            coming.RenderTransformOrigin = new Point(0.5, 0.5);
            coming.RenderTransform = scale = new ScaleTransform(1, 1);
        }
        scale.Jump(ScaleTransform.ScaleXProperty, depth ? 0.955 : 1);
        scale.Jump(ScaleTransform.ScaleYProperty, depth ? 0.955 : 1);
        scale.Animate(ScaleTransform.ScaleXProperty, 1, Motion.Slow, kind: MotionKind.Effect);
        scale.Animate(ScaleTransform.ScaleYProperty, 1, Motion.Slow, kind: MotionKind.Effect);
        coming.Jump(OpacityProperty, Motion.Active ? 0 : 1);
        coming.Animate(OpacityProperty, 1, depth ? Motion.Slow : Motion.Base);

        if (_latest is { } s)
        {
            if (view == View.Memory) ShowMemory(s);
            if (view == View.Scene) ShowScene(s);
        }
        if (view == View.Scene)
        {
            CoreView.Enter();
            Terrain.Rebuild();
            Terrain.Enter();
        }
        // Over the scene the findings are a pane of glass; beside a page they are a card like the rest.
        FindingsCard.SetResourceReference(Border.BackgroundProperty, view == View.Scene ? "GlassBrush" : "CardBrush");
        ShowInspector();
        if (view == View.Explore) ShowExplore();
        if (view == View.Watch) ShowWatch();
        if (view == View.Storage) ShowStorage();
        if (view == View.Health) ShowHealth();
        if (view == View.History) ShowHistory();
        if (view == View.Record)
        {
            ShowRecord();
            Skyline.Enter();
        }
        if (view == View.Setup)
        {
            ForgetFixPreview();
            ShowSetup();
        }
    }

    private void ShowMemory(Snapshot s)
    {
        var m = s.Memory;
        var programs = _memoryRanker.Rank(s.Programs);
        string minutes = programs.FirstOrDefault(p => p.ChangeMinutes > 0)?.ChangeMinutes.ToString("0") ?? "10";
        ChangeHeader.Text = $"Last {minutes} min";

        CommitNumber.Value = m.CommitBytes / 1073741824.0;
        CommitOf.Text = $" / {Gb(m.CommitLimitBytes)} GB";
        double share = Share(m.CommitBytes, m.CommitLimitBytes);
        CommitDetail.Text = $"{share:0}% committed  ·  {Gb(Math.Max(0, m.CommitLimitBytes - m.CommitBytes))} GB left  ·  peak {Gb(m.CommitPeakBytes)} GB since the PC started";
        string limit = m.PageFileManaged switch
        {
            true => "Windows sizes the page file, so it can raise this limit as it fills",
            false => "The page file has a fixed size, so this limit cannot rise",
            null => "Whether the limit can rise could not be read",
        };
        CommitFoot.Text = $"Page file {Gb(m.PageFileUsedBytes)} of {Gb(m.PageFileBytes)} GB used.  {limit}.";
        CommitHistory.Push(share);
        ShowCommitBar(s, programs);
        ShowPrograms(programs);
    }

    private void ShowCommitBar(Snapshot s, List<ProgramUse> programs)
    {
        var m = s.Memory;
        var top = programs.Take(ColoredPrograms).ToList();
        var slots = _colorSlots.Assign(top.ConvertAll(p => p.Name));
        long named = top.Sum(p => p.PrivateBytes);

        var parts = top.Select(p => new BarPart(p.Name, Short(p.Name), p.PrivateBytes, $"{Gb(p.PrivateBytes)} GB", ProgramFills[slots[p.Name]])).ToList();
        parts.Add(new BarPart(OtherKey, "Other programs", Math.Max(0, m.PrivateBytes - named), $"{Gb(Math.Max(0, m.PrivateBytes - named))} GB", OtherFill));
        long system = Math.Max(0, m.CommitBytes - m.PrivateBytes);
        parts.Add(new BarPart(SystemKey, "System and shared", system, $"{Gb(system)} GB ({Gb(m.KernelBytes)} kernel, {Gb(m.SharedBytes)} shared memory that Windows does not assign to a program)", SystemFill));

        CommitStack.FreeText = $"{Gb(Math.Max(0, m.CommitLimitBytes - m.CommitBytes))} GB";
        CommitStack.Show(parts, m.CommitLimitBytes);

        CommitLegend.Children.Clear();
        foreach (var part in parts)
        {
            string text = part.Key switch
            {
                SystemKey => $"{part.Name}  {Gb(system)} GB",
                _ => $"{part.Name}  {part.ValueText}",
            };
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 18, 2) };
            item.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(2), Background = part.Fill, VerticalAlignment = VerticalAlignment.Center });
            item.Children.Add(new TextBlock { Style = (Style)FindResource("Detail"), FontSize = 12.5, Margin = new Thickness(7, 0, 0, 0), Text = text });
            CommitLegend.Children.Add(item);
        }
    }

    private void ShowPrograms(List<ProgramUse> programs)
    {
        double largest = programs.Count > 0 ? Math.Max(1, programs.Max(p => p.PrivateBytes)) : 1;
        foreach (var gone in _programRows.Keys.Where(n => !programs.Exists(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _programRows.Remove(gone);
            _openPrograms.Remove(gone);
        }

        var keys = new List<string>();
        var wantedParts = new HashSet<string>();
        foreach (var p in programs)
        {
            if (!_programRows.TryGetValue(p.Name, out var row)) _programRows[p.Name] = row = new ProgramRow();
            row.Update(p, largest, _openPrograms.Contains(p.Name));
            keys.Add(p.Name);
            if (!_openPrograms.Contains(p.Name)) continue;

            foreach (var part in p.Largest)
            {
                string key = $"{p.Name}\0{part.Pid}";
                wantedParts.Add(key);
                if (!_partRows.TryGetValue(key, out var partRow)) _partRows[key] = partRow = new PartRow();
                if (!_roles.TryGetValue(part.Pid, out string? role))
                    _roles[part.Pid] = role = _options.Demo || part.Pid == _latest?.Workload.PrimaryPid ? null : ProcessRole.Read(part.Pid);
                partRow.Update(part, p, role ?? ProcessRole.MainProcess(part.Pid, p.Largest.ConvertAll(x => x.Pid), _roles));
                keys.Add(key);
            }
        }
        foreach (var gone in _partRows.Keys.Where(k => !wantedParts.Contains(k)).ToList()) _partRows.Remove(gone);
        // Windows reuses ids, so a role is forgotten as soon as its process is no longer listed.
        var listed = wantedParts.Select(k => int.Parse(k[(k.IndexOf('\0') + 1)..])).ToHashSet();
        foreach (int gone in _roles.Keys.Where(pid => !listed.Contains(pid)).ToList()) _roles.Remove(gone);

        Programs.Sync(keys, key => key.Contains('\0')
            ? Present(_partRows[key], "PartRowTemplate")
            : ProgramButton(key));
        ProgramCount.Text = programs.Count == 0 ? "" : $"{programs.Count} largest";
    }

    private FrameworkElement ProgramButton(string name)
    {
        var button = new Button
        {
            Style = (Style)FindResource("RowButton"),
            Content = _programRows[name],
            ContentTemplate = (DataTemplate)FindResource("ProgramRowTemplate"),
            Tag = name,
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{Short(name)}: show its processes");
        button.Click += ToggleProgram;
        return button;
    }

    private void ToggleProgram(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name }) return;
        if (!_openPrograms.Remove(name)) _openPrograms.Add(name);
        if (_latest is { } s) ShowPrograms(_memoryRanker.Rank(s.Programs));
    }

    private static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
