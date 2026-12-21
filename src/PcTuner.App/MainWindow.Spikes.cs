using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PcTuner.App.Controls;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Spikes;

namespace PcTuner.App;

/// <summary>
/// Spikes, where they belong: with time in the history view (a list beside the sessions, and ticks on the day
/// chart) and with the parts in the Cockpit's inspector. Everything here is built when the collector's spike
/// journal changes, which is now and then, never each second.
/// </summary>
public partial class MainWindow
{
    private const int InspectorSpikes = 3;

    private SpikeInfo? _spikes;
    private string _spikesSignature = "";
    private bool _spikesDirty;
    private SpikeFilter _spikeFilter = SpikeFilter.All;
    private readonly Dictionary<string, SpikeCard> _spikeCards = [];
    private List<string> _spikeKeys = [];
    private AnimatedStack? _spikeList;
    private ScrollViewer? _spikeScroll;
    private TextBlock? _spikesTitle, _noSpikes;
    private readonly Dictionary<SpikeFilter, RadioButton> _spikeFilters = [];
    private StackPanel? _inspectorSpikes;
    private string? _spikeShown; // the card opened from the inspector, outlined until another is
    private DateTime _spikesDay;   // the cards say "yesterday" from midnight on, so they are written again then

    /// <summary>Takes the spike journal when the collector sends it; a resend of the same one changes nothing.</summary>
    private void TakeSpikes(Snapshot s)
    {
        if (s.Spikes is not { } info) return;
        string signature = SpikeText.Signature(info);
        if (signature == _spikesSignature) return;
        _spikesSignature = signature;
        _spikes = info;
        _spikesDirty = true;
        DayChart.ShowSpikes(info.Spikes);
        if (_view == View.History) ShowSpikeList();
        FillInspectorSpikes();
    }

    // --- the history view ---

    /// <summary>Builds the pane the first time the history view is shown.</summary>
    private void MakeSpikesPane()
    {
        if (_spikeList is not null) return;

        var head = new DockPanel { Margin = new Thickness(0, 0, 8, 8), LastChildFill = true };
        var choices = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (filter, text) in ((SpikeFilter, string)[])[(SpikeFilter.All, "All"), (SpikeFilter.Processor, "Processor"), (SpikeFilter.Core, "One core"), (SpikeFilter.Graphics, "Graphics")])
        {
            var option = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "SpikeFilter", Content = text, IsChecked = filter == _spikeFilter, MinWidth = 34 };
            System.Windows.Automation.AutomationProperties.SetName(option, $"Show spikes: {text}");
            var chosen = filter;
            option.Checked += (_, _) =>
            {
                if (_spikeFilter == chosen) return;
                _spikeFilter = chosen;
                _spikesDirty = true;
                ShowSpikeList();
            };
            _spikeFilters[filter] = option;
            choices.Children.Add(option);
        }
        var well = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = choices, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, -6, 0, 0) };
        well.SetResourceReference(Border.BackgroundProperty, "WellBrush");
        DockPanel.SetDock(well, Dock.Right);
        head.Children.Add(well);
        _spikesTitle = new TextBlock { Style = (Style)FindResource("Label"), Margin = new Thickness(2, 0, 0, 0), Text = "SPIKES", TextTrimming = TextTrimming.CharacterEllipsis };
        head.Children.Add(_spikesTitle);

        _noSpikes = new TextBlock
        {
            Style = (Style)FindResource("Label"), FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Margin = new Thickness(0, 0, 8, 0),
        };
        _spikeList = new AnimatedStack { Spacing = 10, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetIsSharedSizeScope(_spikeList, true); // the rise column is as wide in every card, so the bars line up
        _spikeScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = _spikeList };

        var body = new Grid();
        body.Children.Add(_noSpikes);
        body.Children.Add(_spikeScroll);
        var pane = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        pane.Children.Add(head);
        pane.Children.Add(body);
        SpikesPane.Child = pane;
        _spikesDirty = true;
    }

    /// <summary>Brings the list up to date if the journal or the filter changed since it was last drawn.</summary>
    private void ShowSpikeList()
    {
        MakeSpikesPane();
        var now = _latest?.Time ?? DateTimeOffset.Now;
        if (!_spikesDirty && now.ToLocalTime().Date == _spikesDay) return;
        _spikesDirty = false;
        _spikesDay = now.ToLocalTime().Date;

        var all = _spikes?.Spikes ?? [];
        var shown = all.Where(e => SpikeText.Matches(e, _spikeFilter)).ToList();
        int kept = _spikes?.Kept ?? 0;
        _spikesTitle!.Text = all.Count == 0 ? "SPIKES" : kept > all.Count ? $"SPIKES  ·  newest {all.Count} of {kept}" : $"SPIKES  ·  {all.Count} this week";
        _noSpikes!.Text = _spikes is null
            ? "No spikes have come from the collector yet."
            : all.Count == 0
                ? "No spikes in the last week. One is kept when the processor, one logical processor or the graphics card rises well above its usual level."
                : "None of this kind among the spikes kept.";
        _noSpikes.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var byKey = new Dictionary<string, SpikeEntry>();
        foreach (var e in shown) byKey.TryAdd(SpikeText.Key(e), e);
        _spikeKeys = [.. byKey.Keys];
        foreach (var gone in _spikeCards.Keys.Where(k => !byKey.ContainsKey(k)).ToList()) _spikeCards.Remove(gone);
        foreach (var (key, card) in _spikeCards) card.Update(byKey[key], now);
        _spikeList!.Sync(_spikeKeys, key =>
        {
            // A card that is still fading out is a different element; this one is new.
            var card = new SpikeCard();
            card.Update(byKey[key], now);
            card.Outlined = key == _spikeShown;
            _spikeCards[key] = card;
            return card;
        });
    }

    /// <summary>Opens the history view at one spike, as clicking it in the inspector does.</summary>
    private void OpenSpike(string key)
    {
        if (_spikeFilter != SpikeFilter.All)
        {
            _spikeFilter = SpikeFilter.All;
            _spikesDirty = true;
        }
        _spikeShown = key;
        HistoryTab.IsChecked = true;
        ShowSpikeList();
        if (_spikeFilters.TryGetValue(SpikeFilter.All, out var all)) all.IsChecked = true;
        foreach (var (k, card) in _spikeCards) card.Outlined = k == key;

        // After layout, when every card has its height: the list places them by transform, so the place of
        // one is the heights of those above it.
        Dispatcher.BeginInvoke(() =>
        {
            if (_spikeScroll is null || _spikeList is null) return;
            _spikeList.UpdateLayout();
            double top = 0;
            foreach (string k in _spikeKeys)
            {
                if (k == key) break;
                if (_spikeCards.TryGetValue(k, out var card)) top += card.DesiredSize.Height + _spikeList.Spacing;
            }
            _spikeScroll.ScrollToVerticalOffset(top);
        }, DispatcherPriority.Loaded);
    }

    // --- the inspector ---

    /// <summary>Adds the "recent spikes" part to the inspector when the part pointed at can have them.</summary>
    private void AddInspectorSpikes()
    {
        _inspectorSpikes = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        InspectorBody.Children.Add(_inspectorSpikes);
        FillInspectorSpikes();
    }

    private void FillInspectorSpikes()
    {
        if (_inspectorSpikes is null) return;
        _inspectorSpikes.Children.Clear();
        if (_selected is not { } tag || _spikes is not { } info || SpikeText.ForPart(tag, info.Spikes) is not { } mine)
        {
            _inspectorSpikes.Visibility = Visibility.Collapsed;
            return;
        }
        _inspectorSpikes.Visibility = Visibility.Visible;
        var now = _latest?.Time ?? DateTimeOffset.Now;
        var recent = mine.Take(InspectorSpikes).ToList();

        _inspectorSpikes.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 10.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 3), Text = "RECENT SPIKES" });
        if (recent.Count == 0)
        {
            _inspectorSpikes.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Label"), TextWrapping = TextWrapping.Wrap,
                Text = info.Kept > info.Spikes.Count ? $"None among the newest {info.Spikes.Count} spikes." : "None in the last week.",
            });
            return;
        }
        foreach (var spike in recent)
        {
            var lines = new StackPanel { Margin = new Thickness(6, 2, 6, 3) };
            var top = new DockPanel();
            var when = new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11.5, Margin = new Thickness(10, 0, 0, 0), Text = HealthText.Moment(spike.At, now) + (spike.Times > 1 ? $"  ×{spike.Times}" : ""), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(when, Dock.Right);
            top.Children.Add(when);
            top.Children.Add(new TextBlock { FontSize = 12.5, Foreground = Look.Solid(Look.Text), Text = SpikeText.What(spike), TextTrimming = TextTrimming.CharacterEllipsis });
            lines.Children.Add(top);
            lines.Children.Add(new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Text = SpikeText.Who(spike) });

            string key = SpikeText.Key(spike);
            var row = new Button { Style = (Style)FindResource("GhostButton"), Content = lines, ToolTip = spike.Explanation + "\nClick to see it in the History view." };
            System.Windows.Automation.AutomationProperties.SetName(row, $"{SpikeText.What(spike)} at {HealthText.Moment(spike.At, now)}. Opens it in the History view.");
            row.Click += (_, _) => OpenSpike(key);
            _inspectorSpikes.Children.Add(row);
        }
    }
}

/// <summary>
/// One spike in the history view: what rose, when, the collector's sentence, and the programs whose use rose
/// with it as small bars. Built in code with the theme's brushes by reference, so a change of theme repaints it.
/// </summary>
public sealed class SpikeCard : Border
{
    private const int ProgramsShown = 3;

    private readonly Border _strip = new() { CornerRadius = new CornerRadius(8, 0, 0, 8) };
    private readonly TextBlock _kind = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _count = new() { FontSize = 11, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _when = new() { FontSize = 12, Margin = new Thickness(16, 0, 0, 0) };
    private readonly TextBlock _what = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sentence = new() { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
    private readonly StackPanel _programs = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _drivers = new() { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private string _shape = "";
    private bool _outlined;

    public SpikeCard()
    {
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(1);
        BorderBrush = Brushes.Transparent;
        SetResourceReference(BackgroundProperty, "WellBrush");
        _when.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        _sentence.SetResourceReference(TextBlock.ForegroundProperty, "DetailBrush");
        _drivers.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
        _what.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");

        var top = new DockPanel();
        DockPanel.SetDock(_when, Dock.Right);
        top.Children.Add(_when);
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(_kind);
        label.Children.Add(_count);
        top.Children.Add(label);

        var body = new StackPanel { Margin = new Thickness(14, 10, 16, 11) };
        body.Children.Add(top);
        body.Children.Add(_what);
        body.Children.Add(_sentence);
        body.Children.Add(_programs);
        body.Children.Add(_drivers);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(body, 1);
        grid.Children.Add(_strip);
        grid.Children.Add(body);
        Child = grid;
    }

    /// <summary>Outlined when it was opened from the inspector, so the eye finds it.</summary>
    public bool Outlined
    {
        get => _outlined;
        set
        {
            _outlined = value;
            if (value) SetResourceReference(BorderBrushProperty, "AccentBrush");
            else BorderBrush = Brushes.Transparent;
        }
    }

    public void Update(SpikeEntry e, DateTimeOffset now)
    {
        string colour = e.Signal == SpikeSignal.Gpu ? "GpuBrush" : "CpuBrush";
        _strip.SetResourceReference(BackgroundProperty, colour);
        _kind.SetResourceReference(TextBlock.ForegroundProperty, colour);
        _count.SetResourceReference(TextBlock.ForegroundProperty, colour);
        _kind.Text = SpikeText.Kind(e);
        _count.Text = SpikeText.Count(e);
        _when.Text = SpikeText.When(e, now);
        _what.Text = SpikeText.What(e);
        _sentence.Text = e.Explanation ?? "";
        _drivers.Text = SpikeText.Drivers(e);
        _drivers.Visibility = _drivers.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetName(this, $"{_what.Text}, {_when.Text}. {e.Explanation ?? ""}");

        // The bars are made again only when the programs change, so a resend does not restart them.
        var shown = (e.Programs ?? []).Take(ProgramsShown).ToList();
        string shape = colour + "|" + string.Join(";", shown.Select(p => $"{p.Name}|{p.Rise}|{p.Share}|{SpikeText.Tag(p)}"));
        if (shape == _shape) return;
        _shape = shape;
        _programs.Children.Clear();
        _programs.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var p in shown) _programs.Children.Add(ProgramLine(e, p, colour));
    }

    private static Grid ProgramLine(SpikeEntry e, SpikeProgram p, string colour)
    {
        // The name with its tag after it, as the Cockpit's list of programs writes them; in a narrow window
        // the tag is trimmed first. The rise column is shared by every card (see the list's size scope).
        var line = new Grid { Margin = new Thickness(0, 2, 0, 2), ToolTip = $"{p.Name}, {SpikeText.Tag(p)}: {SpikeText.Rise(e, p)}, about {SpikeText.Share(p) * 100:0}% of the rise" };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star), MaxWidth = 210 });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star), MinWidth = 30 });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "SpikeRise" });

        var name = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        name.Inlines.Add(Core.Analysis.RuleContext.Short(p.Name));
        var tag = new System.Windows.Documents.Run("  " + SpikeText.Tag(p)) { FontSize = 11.5 };
        tag.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "DimBrush");
        name.Inlines.Add(tag);
        var bar = new Meter { Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 1, 12, 0), Value = SpikeText.Share(p) * 100 };
        bar.SetResourceReference(Meter.FillProperty, colour);
        bar.SetResourceReference(Meter.TrackProperty, "TrackBrush");
        var figure = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Right, Text = SpikeText.Rise(e, p), Typography = { NumeralAlignment = FontNumeralAlignment.Tabular } };
        figure.SetResourceReference(TextBlock.ForegroundProperty, "DetailBrush");

        Grid.SetColumn(bar, 1);
        Grid.SetColumn(figure, 2);
        line.Children.Add(name);
        line.Children.Add(bar);
        line.Children.Add(figure);
        return line;
    }
}
