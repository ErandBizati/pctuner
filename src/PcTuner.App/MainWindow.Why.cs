using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using PcTuner.App.Controls;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Guided;
using PcTuner.Core.Why;

namespace PcTuner.App;

/// <summary>
/// "What is using it, why, and what can be done", in the Cockpit's inspector, for the processor, the graphics
/// card and memory. The words come from <see cref="WhyBuilder"/>; this file only lays them out.
///
/// It costs nothing until a part is clicked. Then the report is made once a sample; rows are made again only
/// when who is listed, or their order, changes, and otherwise their figures are written in place, so nothing
/// is swapped out from under the pointer. Nothing here changes the PC: a button opens a step-by-step fix, one
/// of the Windows pages on the fixed list, or another view of PcTuner.
/// </summary>
public partial class MainWindow
{
    private sealed record WhyRow(Run Name, Run Tags, Meter Bar, TextBlock Figure, TextBlock Detail, Button Button);

    private static readonly TimeSpan DisplaysAreOldAfter = TimeSpan.FromSeconds(60);

    private ScrollViewer? _inspectorScroll;
    private StackPanel? _why, _whyFacts, _whyUsers, _whyLines, _whyActions;
    private TextBlock? _whyHeadline, _whyRemainder, _whyUsersTitle, _whyLinesTitle, _whyActionsTitle;
    private WhyPart _whyPart;
    private int _whyCore, _whyCard;
    private List<string> _whyOrder = [];
    private readonly Dictionary<string, WhyRow> _whyRows = new(StringComparer.OrdinalIgnoreCase);
    private string _whyLinesShape = "", _whyActionsShape = "";
    private IReadOnlyList<DisplayMode>? _displays;
    private DateTime _displaysRead;
    private bool _displaysReading;

    /// <summary>
    /// The inspector can now be taller than the column it sits in, so it scrolls, and takes at most a good
    /// half of the column: the findings above it keep the rest.
    /// </summary>
    private void MakeInspectorScroll()
    {
        if (_inspectorScroll is not null) return;
        Inspector.Child = null;
        _inspectorScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = InspectorBody, Margin = new Thickness(0, 0, -6, 0), Padding = new Thickness(0, 0, 6, 0) };
        Inspector.Child = _inspectorScroll;
        void Fit() => _inspectorScroll.MaxHeight = Math.Max(200, FindingsCard.ActualHeight * 0.62 - 20);
        FindingsCard.SizeChanged += (_, _) => Fit();
        Fit();
    }

    /// <summary>Adds the three sections to the inspector being built, when what was clicked is a part that has users.</summary>
    private void AddWhy(string tag)
    {
        _why = null;
        if (WhyBuilder.PartOf(tag, out int index) is not { } part) return;
        if (!_pinned)
        {
            // Under the pointer only: one line, so that moving over the drawing builds nothing.
            InspectorBody.Children.Add(Words("Click it to see what is using it, why, and what can be done.", 11.5, "DimBrush", new Thickness(0, 6, 0, 0)));
            return;
        }
        _whyPart = part;
        _whyCore = part == WhyPart.Processor ? index : -1;
        _whyCard = part is WhyPart.Graphics or WhyPart.GraphicsMemory ? index : -1;
        _whyOrder = [];
        _whyRows.Clear();
        _whyLinesShape = _whyActionsShape = "";

        _why = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _whyHeadline = Words("", 12.5, "TextBrush", default);
        _whyFacts = new StackPanel();
        _whyUsersTitle = Section("WHAT IS USING IT");
        _whyUsers = new StackPanel();
        _whyRemainder = Words("", 11.5, "DimBrush", new Thickness(0, 4, 0, 0));
        _whyLinesTitle = Section("WHY");
        _whyLines = new StackPanel();
        _whyActionsTitle = Section("WHAT YOU CAN DO");
        _whyActions = new StackPanel();
        foreach (UIElement child in (UIElement[])[_whyHeadline, _whyFacts, _whyUsersTitle, _whyUsers, _whyRemainder, _whyLinesTitle, _whyLines, _whyActionsTitle, _whyActions])
            _why.Children.Add(child);
        InspectorBody.Children.Add(_why);
        ReadDisplays();
    }

    private TextBlock Section(string title) => new()
    {
        Style = (Style)FindResource("Label"), FontSize = 10.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 12, 0, 3), Text = title,
    };

    /// <summary>
    /// The monitors and their refresh rates, for the line about the program that draws the desktop. Read on
    /// another thread when a part is opened, and again when the reading is a minute old; the demo has its own.
    /// </summary>
    private void ReadDisplays()
    {
        if (_options.Demo)
        {
            _displays = [new DisplayMode(1, 2560, 1440, 144, 144), new DisplayMode(2, 1920, 1080, 60, 60), new DisplayMode(3, 1920, 1080, 60, 60)];
            return;
        }
        if (_displaysReading || DateTime.UtcNow - _displaysRead < DisplaysAreOldAfter) return;
        _displaysReading = true;
        _ = Task.Run(() =>
        {
            try { return new Win32EnvironmentProbe().GetDisplayModes(); }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        }).ContinueWith(read =>
        {
            _displaysReading = false;
            _displaysRead = DateTime.UtcNow;
            if (read.Result is { Count: > 0 } displays) _displays = displays;
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Called each sample while a part is open: writes the newest report into the sections.</summary>
    private void RefreshWhy(Snapshot s)
    {
        if (_why is null) return;
        var onRecord = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var offender in _ledger?.Offenders ?? []) onRecord.TryAdd(offender.Program, offender.Summary);
        var report = WhyBuilder.Build(_whyPart, s, new WhyContext
        {
            Displays = _displays, OnRecord = onRecord, Core = _whyCore, Card = _whyCard,
            Own = s.Self.Windows?.Find(w => w.Pid == Environment.ProcessId),
        });

        _whyHeadline!.Text = report.Headline;
        _whyHeadline.Visibility = Shown(report.Headline.Length > 0);
        // The facts carry figures that change with every reading: their lines are made again only when there
        // are more or fewer of them, and otherwise written in place.
        if (_whyFacts!.Children.Count != report.Facts.Count)
        {
            _whyFacts.Children.Clear();
            foreach (string _ in report.Facts) _whyFacts.Children.Add(Words("", 11.5, "DimBrush", new Thickness(0, 3, 0, 0)));
        }
        for (int i = 0; i < report.Facts.Count; i++)
            if (_whyFacts.Children[i] is TextBlock line && line.Text != report.Facts[i]) line.Text = report.Facts[i];

        ShowWhyUsers(report);
        ShowWhyLines(report);
        ShowWhyActions(report);
    }

    private void ShowWhyUsers(WhyReport report)
    {
        bool missing = report.Missing.Length > 0;
        _whyUsersTitle!.Visibility = Shown(report.Users.Count > 0 || missing);
        _whyRemainder!.Text = missing ? report.Missing : report.Remainder;
        _whyRemainder.Visibility = Shown(_whyRemainder.Text.Length > 0);

        var users = WhyOrder.Stable(_whyOrder, report.Users);
        var order = users.ConvertAll(u => u.Name);
        if (!order.SequenceEqual(_whyOrder, StringComparer.OrdinalIgnoreCase))
        {
            _whyOrder = order;
            _whyUsers!.Children.Clear();
            foreach (string gone in _whyRows.Keys.Where(k => !order.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList()) _whyRows.Remove(gone);
            foreach (var user in users)
            {
                if (!_whyRows.TryGetValue(user.Name, out var row)) _whyRows[user.Name] = row = MakeWhyRow(user.Name);
                _whyUsers.Children.Add(row.Button);
            }
        }
        foreach (var user in users)
        {
            var row = _whyRows[user.Name];
            row.Name.Text = user.Label;
            row.Tags.Text = user.Tags.Count > 0 ? "  " + string.Join(", ", user.Tags) : "";
            row.Bar.Value = Math.Clamp(user.Share, 0, 1) * 100;
            row.Figure.Text = user.Figure;
            row.Detail.Text = user.Detail;
            row.Detail.Visibility = Shown(user.Detail.Length > 0);
            System.Windows.Automation.AutomationProperties.SetName(row.Button, $"{user.Label}: {user.Figure}. {user.Detail}. Opens the program.");
        }
    }

    private WhyRow MakeWhyRow(string program)
    {
        string colour = _whyPart switch { WhyPart.Processor => "CpuBrush", WhyPart.Memory or WhyPart.Commit => "MemoryBrush", _ => "GpuBrush" };
        var top = new DockPanel();

        // The name first, its tags after it in a quieter colour; in a narrow column the tags are trimmed first.
        var name = new Run();
        var tags = new Run { FontSize = 11 };
        tags.SetResourceReference(TextElement.ForegroundProperty, "DimBrush");
        var title = new TextBlock { FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        title.Inlines.Add(name);
        title.Inlines.Add(tags);
        var bar = new Meter { Height = 4, Margin = new Thickness(0, 4, 0, 0) };
        bar.SetResourceReference(Meter.FillProperty, colour);
        bar.SetResourceReference(Meter.TrackProperty, "TrackBrush");
        var figure = new TextBlock { Style = (Style)FindResource("Cell"), FontSize = 12.5, Margin = new Thickness(10, 0, 0, 0) };
        figure.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        DockPanel.SetDock(figure, Dock.Right);
        top.Children.Add(figure);
        top.Children.Add(title);

        // The bar under the name, the full width of the row: it is the program's part of everything in use.
        var detail = new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
        var lines = new StackPanel { Margin = new Thickness(6, 4, 6, 5) };
        lines.Children.Add(top);
        lines.Children.Add(bar);
        lines.Children.Add(detail);
        var button = new Button { Style = (Style)FindResource("GhostButton"), Content = lines, ToolTip = "Open this program: watch, chart or hold it." };
        button.Click += (_, _) => Select("app:" + program, pin: true);
        return new WhyRow(name, tags, bar, figure, detail, button);
    }

    private void ShowWhyLines(WhyReport report)
    {
        _whyLinesTitle!.Visibility = Shown(report.Why.Count > 0);
        // Figures inside a line change each second; the lines are made again only when it is a different set.
        string shape = string.Join("|", report.Why.Select(l => $"{l.Program}/{l.Basis}"));
        if (shape != _whyLinesShape)
        {
            _whyLinesShape = shape;
            _whyLines!.Children.Clear();
            foreach (var _ in report.Why)
            {
                var block = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 17, Margin = new Thickness(0, 0, 0, 6) };
                block.SetResourceReference(TextBlock.ForegroundProperty, "DetailBrush");
                var basis = new Run { FontSize = 11 };
                basis.SetResourceReference(TextElement.ForegroundProperty, "DimBrush");
                block.Inlines.Add(new Run());
                block.Inlines.Add(basis);
                _whyLines.Children.Add(block);
            }
        }
        for (int i = 0; i < report.Why.Count && i < _whyLines!.Children.Count; i++)
        {
            var inlines = ((TextBlock)_whyLines.Children[i]).Inlines;
            ((Run)inlines.FirstInline).Text = report.Why[i].Text;
            ((Run)inlines.LastInline).Text = report.Why[i].Basis.Length > 0 ? $"  ({report.Why[i].Basis})" : "";
        }
    }

    private void ShowWhyActions(WhyReport report)
    {
        _whyActionsTitle!.Visibility = Shown(report.Suggestions.Count > 0);
        string shape = string.Join("|", report.Suggestions.Select(x => $"{x.Id}/{x.Fix}/{x.Open}/{x.View}/{x.Effect.Length > 0}"));
        if (shape != _whyActionsShape)
        {
            _whyActionsShape = shape;
            _whyActions!.Children.Clear();
            foreach (var suggestion in report.Suggestions)
            {
                var item = new StackPanel { Margin = new Thickness(0, 0, 0, 9) };
                item.Children.Add(Words("", 12, suggestion.Note ? "DetailBrush" : "TextBrush", default));
                item.Children.Add(Words("", 11.5, "DimBrush", new Thickness(0, 2, 0, 0)));
                var buttons = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
                if (suggestion.Fix.Length > 0 && GuidedCatalog.Default.Find(suggestion.Fix) is { } fix)
                    buttons.Children.Add(Act("Fix this step by step", () =>
                    {
                        // Tied to its finding when that is up, so the walk's history is kept with it.
                        OpenGuide(fix, _latest?.Findings.Find(f => fix.Findings.Contains(f.Id))?.Id ?? "");
                        return Task.CompletedTask;
                    }));
                if (suggestion.Open.Length > 0 && OpenTargets.Find(suggestion.Open) is { } page)
                    buttons.Children.Add(Act(page.Label, () =>
                    {
                        // A demo or capture run opens nothing on the PC it runs on.
                        Say(PretendGuide ? $"The demo does not open pages: this would open \"{page.Label}\"." : OpenTargets.Open(page.Id) ? "" : "Windows would not open that page. Find it from the Start menu instead.");
                        return Task.CompletedTask;
                    }));
                if (TabFor(suggestion.View) is { } tab)
                    buttons.Children.Add(Act($"Open the {char.ToUpperInvariant(suggestion.View[0])}{suggestion.View[1..]} view", () => { tab.IsChecked = true; return Task.CompletedTask; }));
                if (buttons.Children.Count > 0) item.Children.Add(buttons);
                _whyActions.Children.Add(item);
            }
        }
        for (int i = 0; i < report.Suggestions.Count && i < _whyActions!.Children.Count; i++)
        {
            var item = (StackPanel)_whyActions.Children[i];
            ((TextBlock)item.Children[0]).Text = report.Suggestions[i].Text;
            var effect = (TextBlock)item.Children[1];
            effect.Text = report.Suggestions[i].Effect;
            effect.Visibility = Shown(effect.Text.Length > 0);
        }
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
