using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PcTuner.Core;
using PcTuner.Core.Analysis;
using PcTuner.Core.Devices;
using PcTuner.Core.Guided;

namespace PcTuner.App;

/// <summary>
/// "Fix this step by step": a finding's guided fix, followed along in the findings column. The steps are the
/// person's to do. PcTuner shows them, opens a Windows page when asked, looks again after each step and says
/// in words whether the problem is gone, and remembers which step fixed it.
///
/// Nothing here changes the PC. Demo and capture runs never open a page and never touch the real sound
/// devices or the real history: they get a scripted check and a history in memory.
/// </summary>
public partial class MainWindow
{
    private static readonly TimeSpan SoundCheckTimeout = TimeSpan.FromSeconds(6);

    private GuidedSession? _guide;
    private GuidedHistory? _guideHistory;
    private SoundInfo? _sound;
    private bool _guideChecking, _guideSaved, _guideOffersMade;
    private string _guideNote = "";   // what the last press of an "Open" button said
    private int _guideDemoChecks;
    private TextBlock? _guideVerdict;

    private bool PretendGuide => _options.Demo || _options.Unattended;

    private GuidedHistory GuideHistory()
    {
        if (_guideHistory is not null) return _guideHistory;
        if (!PretendGuide)
        {
            try
            {
                return _guideHistory = new GuidedHistory(GuidedHistory.DefaultPath);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Error("the history of step-by-step fixes could not be opened; it is kept until the window closes", e);
                return _guideHistory = new GuidedHistory();
            }
        }
        var pretend = new GuidedHistory();
        if (!_options.Demo) return _guideHistory = pretend; // a capture run of the real dashboard: nothing made up, nothing saved
        // The demo has been here before, so that the line about last time can be seen.
        var day = new DateTimeOffset(2025, 12, 12, 21, 40, 0, TimeSpan.Zero);
        pretend.Add(new GuidedRecord { At = day.AddDays(-9), Fix = "no-sound", Outcome = GuidedOutcome.Fixed, Step = "replug", Tried = ["default-device", "app-output"] }, day);
        pretend.Add(new GuidedRecord { At = day, Fix = "no-sound", Outcome = GuidedOutcome.Fixed, Step = "replug", Tried = ["default-device"] }, day);
        return _guideHistory = pretend;
    }

    /// <summary>Keeps the newest sound block, and moves a walk that is waiting to look again.</summary>
    private void GuideSample(Snapshot s)
    {
        if (s.Sound is { } sound) _sound = sound;
        MakeGuideOffers();
        if (_guide is not { Finished: false } guide) return;
        if (guide.RecheckAt is { } at && !_guideChecking)
        {
            if (Now() >= at) _ = GuideCheck();
            else SayVerdict(); // the countdown
        }
    }

    private DateTimeOffset Now() => _options.Demo && _latest is { } latest ? latest.Time : DateTimeOffset.Now;

    /// <summary>The questions at the foot of the findings column, one for each fix that can be started by hand.</summary>
    private void MakeGuideOffers()
    {
        if (_guideOffersMade) return;
        _guideOffersMade = true;
        foreach (var fix in GuidedCatalog.Default.Offered)
        {
            var offer = new Button { Style = (Style)FindResource("GhostButton"), Tag = fix, Margin = new Thickness(0, 0, 8, 0) };
            var text = new TextBlock { FontSize = 12, Margin = new Thickness(8, 4, 8, 5) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            text.Inlines.Add(fix.Offer + "  ");
            var go = new System.Windows.Documents.Run("Fix it step by step");
            go.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextBrush");
            text.Inlines.Add(go);
            offer.Content = text;
            System.Windows.Automation.AutomationProperties.SetName(offer, $"{fix.Offer} Fix it step by step");
            offer.Click += (_, _) => OpenGuide(fix, "");
            GuideOffers.Children.Add(offer);
        }
    }

    private void GuideButtonClicked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FindingRow row } && GuidedCatalog.Default.For(row.Id) is { } fix) OpenGuide(fix, row.Id);
    }

    /// <summary>Opens the walk for a fix, or goes back to the one already under way for it.</summary>
    private void OpenGuide(GuidedFix fix, string findingId)
    {
        if (_guide is null || _guide.Fix.Id != fix.Id || _guide.Finished)
        {
            EndGuide(); // a different walk left open is closed and kept in the history if anything was tried
            _guide = new GuidedSession(fix, findingId, Now());
            _guideSaved = false;
            _guideNote = "";
            _guideDemoChecks = 0;
            _ = GuideCheck(first: true);
        }
        ShowGuide(true);
    }

    private void ShowGuide(bool show)
    {
        GuideScroll.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        FindingsScroll.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        AllClear.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        GuideOffers.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        FindingsTitle.Text = show ? "FIX STEP BY STEP" : "FINDINGS";
        FindingCount.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        if (show) DrawGuide();
    }

    /// <summary>Closes the walk. One in which something was tried goes into the history, however it ended.</summary>
    private void EndGuide()
    {
        if (_guide is not { } guide) return;
        guide.Close(Now());
        SaveGuide();
        _guide = null;
    }

    private void SaveGuide()
    {
        if (_guide is not { Finished: true, Tried: true } guide || _guideSaved) return;
        _guideSaved = true;
        if (!GuideHistory().Add(guide.ToRecord(), DateTimeOffset.Now))
            Log.Warn("the history of step-by-step fixes could not be saved; this walk is remembered until the window closes");
    }

    // --- looking again ---

    private async Task GuideCheck(bool first = false)
    {
        if (_guide is not { Finished: false } guide || _guideChecking) return;
        _guideChecking = true;
        SayVerdict();
        try
        {
            var input = PretendGuide ? PretendInput(guide, first) : await LiveInput(guide);
            if (!ReferenceEquals(guide, _guide) || guide.Finished) return; // closed, or settled by hand, while it looked
            var result = GuidedChecks.Run(guide.Fix.Check, input);
            string reading = input.Sound?.Summary() ?? "";
            if (first) guide.Begin(result, reading);
            else guide.Checked(result, Now(), reading);
            SaveGuide();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("a step-by-step fix could not look again", e);
        }
        finally
        {
            _guideChecking = false;
        }
        if (ReferenceEquals(guide, _guide)) DrawGuide();
    }

    private async Task<CheckInput> LiveInput(GuidedSession guide)
    {
        var input = BaseInput(guide);
        switch (guide.Fix.Check)
        {
            case "sound-output":
                // On a thread of its own, with a time limit: a broken audio service may never answer.
                return input with { Sound = await Task.Run(() => SoundProbe.Check(SoundCheckTimeout)) };
            case "power-plan":
                return input with { Plan = await Task.Run(() => new Win32EnvironmentProbe().GetPowerPlan()) };
            case "refresh-rate":
                return input with { Displays = await Task.Run(() => new Win32EnvironmentProbe().GetDisplayModes()) };
            default:
                return input;
        }
    }

    private CheckInput BaseInput(GuidedSession guide) => new()
    {
        FindingId = guide.FindingId, Findings = _latest?.Findings ?? [], Now = Now(), StepAt = guide.StepAt,
        SoundProblems = _sound?.Problems ?? [],
        Use = _latest?.Use,
        MemoryInUsePercent = _latest is { Memory.TotalBytes: > 0 } sample ? 100.0 * (sample.Memory.TotalBytes - sample.Memory.AvailableBytes) / sample.Memory.TotalBytes : null,
        // Readings come once a second. With none for this long, a finding that is "not in the list" proves nothing.
        Live = _latest is { } newest && (Now() - newest.Time).Duration() < FeedIsOldAfter,
    };

    private static readonly TimeSpan FeedIsOldAfter = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The demo's stand-in for looking at the PC: the first steps change nothing, replugging brings the
    /// device back with nothing playing, and the look after that hears sound. Scripted, so pictures repeat.
    /// </summary>
    private CheckInput PretendInput(GuidedSession guide, bool first)
    {
        var input = BaseInput(guide);
        // A capture run of the real dashboard looks at nothing and makes nothing up: the check then says it cannot tell.
        if (!_options.Demo) return input;
        var speakers = new EndpointRef("demo", "Speakers (USB Audio Interface)", "USB speakers");
        bool replugged = !first && guide.CurrentStep is { Id: "replug" or "restart-app" or "audio-service" };
        if (replugged) _guideDemoChecks++;
        return guide.Fix.Check switch
        {
            "sound-output" => input with
            {
                Sound = new SoundCheck
                {
                    Output = speakers, Muted = false, Volume = 0.8f, Peak = _guideDemoChecks >= 2 ? 0.21f : 0,
                    Probe = new StreamProbe(input.Now, replugged ? ProbeOutcome.Flowing : ProbeOutcome.Stalled, OtherSessions: 2),
                },
            },
            "power-plan" => input with { Plan = first ? PowerPlan.PowerSaver : PowerPlan.Balanced },
            "refresh-rate" => input with { Displays = [new DisplayMode(1, 2560, 1440, first ? 60 : 144, 144)] },
            // The script's wallpaper never pauses, so the walk pretends: once that step is done, its share is gone.
            "graphics-idle" when !first && guide.CurrentStep is { Id: "pause-wallpaper" or "pctuner-drawing" or "browser-tab" } && input.Use is { } use => input with
            {
                Use = new Core.Why.UseInfo
                {
                    Foreground = use.Foreground, GpuEngines = [.. use.GpuEngines.Select((e, k) => Math.Max(0, e - Core.Why.GpuEngines.At(use.Programs.Find(p => p.Name == "wallpaper64.exe")?.Engines, k)))],
                    Programs = [.. use.Programs.Where(p => p.Name != "wallpaper64.exe")],
                },
            },
            _ => input,
        };
    }

    // --- the panel ---

    private void DrawGuide()
    {
        if (_guide is not { } guide)
        {
            ShowGuide(false);
            return;
        }
        var body = GuideBody.Children;
        body.Clear();
        _guideVerdict = null;

        var back = new Button { Style = (Style)FindResource("GhostButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-6, 0, 0, 6) };
        back.Content = Words("‹  Findings", 12, "DimBrush", new Thickness(6, 3, 8, 4));
        System.Windows.Automation.AutomationProperties.SetName(back, "Back to the findings; the steps stay as they are");
        back.Click += (_, _) => ShowGuide(false);
        body.Add(back);

        body.Add(Words(guide.Fix.Title, 17, "TextBrush", new Thickness(0, 0, 0, 5), FontWeights.SemiBold));
        body.Add(Words(guide.Fix.Intro, 12.5, "DimBrush", new Thickness(0, 0, 0, 10)));

        if (GuideHistory().Summary(guide.Fix) is { Length: > 0 } before)
        {
            var note = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 9, 12, 10), Margin = new Thickness(0, 0, 0, 10) };
            note.SetResourceReference(Border.BackgroundProperty, "BandBrush");
            note.Child = Words(before, 12.5, "DetailBrush", default);
            body.Add(note);
        }

        FrameworkElement? focus = null;
        for (int i = 0; i < guide.Fix.Steps.Count; i++)
        {
            var card = StepCard(guide, i);
            if (guide.States[i] == StepState.Current) focus = card;
            body.Add(card);
        }

        if (guide.Finished) body.Add(focus = Ending(guide));
        else
        {
            var foot = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            foot.Children.Add(GuideButton("It works now", "Say that it is fixed; the step you did last is remembered as what helped", () =>
            {
                guide.WorksNow(Now());
                SaveGuide();
                DrawGuide();
            }));
            foot.Children.Add(GuideButton("Close", "Stop here; what was tried is remembered", () =>
            {
                EndGuide();
                ShowGuide(false);
            }));
            body.Add(foot);
        }
        SayVerdict();
        // The step in hand is what should be on screen, whatever was read above it. Once it has a size.
        if (focus is not null && (guide.Current > 0 || guide.Finished))
            Dispatcher.BeginInvoke(() => focus.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        else GuideScroll.ScrollToTop();
    }

    private Border StepCard(GuidedSession guide, int index)
    {
        var step = guide.Fix.Steps[index];
        var state = guide.States[index];
        bool current = state == StepState.Current;

        var badge = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
        var disc = new Ellipse();
        disc.SetResourceReference(Shape.FillProperty, state switch { StepState.Current => "AccentBrush", StepState.Fixed => "GoodBrush", _ => "TrackBrush" });
        badge.Children.Add(disc);
        var mark = new TextBlock
        {
            Text = state switch { StepState.Fixed => "✓", StepState.DidNotHelp => "✕", StepState.Skipped => "–", _ => (index + 1).ToString() },
            FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        mark.SetResourceReference(TextBlock.ForegroundProperty, state switch { StepState.Current => "OnAccentBrush", StepState.Fixed => "WindowBrush", _ => "DimBrush" });
        badge.Children.Add(mark);

        var text = new StackPanel();
        text.Children.Add(Words(step.Title, 13.5, current || state == StepState.Fixed ? "TextBrush" : "DimBrush", default, FontWeights.SemiBold));
        string said = state switch
        {
            StepState.DidNotHelp => "Done; it did not fix it.",
            StepState.Skipped => "Skipped.",
            StepState.Fixed => guide.ConfirmedByUser ? "This is the step after which you said it works." : "This fixed it.",
            _ => "",
        };
        if (said.Length > 0) text.Children.Add(Words(said, 12, state == StepState.Fixed ? "GoodBrush" : "DimBrush", new Thickness(0, 2, 0, 0)));

        if (current && !guide.Finished)
        {
            text.Children.Add(Words(step.Do, 12.5, "DetailBrush", new Thickness(0, 6, 0, 0)));
            if (step.NeedsAdministrator)
                text.Children.Add(Words("Needs administrator rights. PcTuner does not do this step for you.", 12, "WarnBrush", new Thickness(0, 6, 0, 0)));

            var buttons = new WrapPanel { Margin = new Thickness(0, 9, 0, 0) };
            if (OpenTargets.Find(step.Open) is { } page)
                buttons.Children.Add(GuideButton(page.Label, page.Label + ". It only opens the page; nothing is changed.", () => OpenPage(page)));
            buttons.Children.Add(GuideButton(guide.StepAt is null ? "I did this: check again" : "Check again", "Look again and say whether the problem is gone", () =>
            {
                if (_guideChecking) return;
                guide.Did(Now());
                _guideNote = "";
                DrawGuide();
                _ = GuideCheck();
            }));
            buttons.Children.Add(GuideButton("Skip", "Go to the next step without doing this one", () =>
            {
                guide.Skip(Now());
                _guideNote = "";
                SaveGuide();
                DrawGuide();
            }));
            text.Children.Add(buttons);
            if (_guideNote.Length > 0) text.Children.Add(Words(_guideNote, 12, "DimBrush", new Thickness(0, 6, 0, 0)));
            // What the last look said: about this step once it is done, before that about the one before (or the first look).
            text.Children.Add(_guideVerdict = Words("", 12.5, "DetailBrush", new Thickness(0, 8, 0, 0)));
        }

        var row = new DockPanel();
        DockPanel.SetDock(badge, Dock.Left);
        row.Children.Add(badge);
        row.Children.Add(text);
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, current ? 12 : 10), Margin = new Thickness(0, 0, 0, 6), Child = row };
        if (current) card.SetResourceReference(Border.BackgroundProperty, "WellBrush");
        return card;
    }

    private Border Ending(GuidedSession guide)
    {
        var words = new StackPanel();
        string head, detail, brush;
        switch (guide.Outcome)
        {
            case GuidedOutcome.Fixed when guide.FixedBy >= 0:
                (head, brush) = ("Fixed", "GoodBrush");
                detail = $"\"{guide.Fix.Steps[guide.FixedBy].Title}\" is what helped{(guide.ConfirmedByUser ? ", by your word" : "")}. {guide.Last?.Text}".Trim()
                         + " PcTuner will remember it, and say so the next time this comes up.";
                break;
            case GuidedOutcome.Fixed:
                (head, brush) = ("It works again", "GoodBrush");
                detail = "No step was needed this time: it cleared by itself. That is remembered too; a fault that comes and goes by itself is worth knowing about.";
                break;
            case GuidedOutcome.NotFixed:
                (head, brush) = ("Still happening", "WarnBrush");
                detail = guide.Fix.IfNothingHelped;
                break;
            default:
                (head, brush) = ("Closed", "DimBrush");
                detail = "";
                break;
        }
        words.Children.Add(Words(head, 15, brush, default, FontWeights.SemiBold));
        if (detail.Length > 0) words.Children.Add(Words(detail, 12.5, "DetailBrush", new Thickness(0, 5, 0, 0)));
        var done = GuideButton("Done", "Back to the findings", () =>
        {
            EndGuide();
            ShowGuide(false);
        });
        done.Margin = new Thickness(0, 10, 0, 0);
        done.HorizontalAlignment = HorizontalAlignment.Left;
        words.Children.Add(done);
        var card = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 6, 0, 0), Child = words };
        card.SetResourceReference(Border.BackgroundProperty, "WellBrush");
        return card;
    }

    /// <summary>Writes what the last look said where the panel shows it, in the verdict's colour.</summary>
    private void SayVerdict()
    {
        if (_guideVerdict is not { } line || _guide is not { } guide) return;
        if (_guideChecking)
        {
            line.Text = guide.Fix.Check == "sound-output" && !PretendGuide ? "Looking again… (a silent test stream, about a second)" : "Looking again…";
            line.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            return;
        }
        if (guide.Last is not { } last)
        {
            line.Text = "";
            return;
        }
        string lead = guide.StepAt is null && guide.Current == 0
            ? "Right now: "
            : (guide.StepAt is null ? "After the last step: " : "") + last.Verdict switch { Verdict.Fixed => "fixed. ", Verdict.StillHappening => "still happening. ", _ => "cannot tell yet. " };
        lead = char.ToUpperInvariant(lead[0]) + lead[1..];
        string wait = guide.RecheckAt is { } at ? $" Looking again by itself in {Math.Max(1, (int)Math.Ceiling((at - Now()).TotalSeconds))} s." : "";
        line.Text = lead + last.Text + wait;
        line.SetResourceReference(TextBlock.ForegroundProperty, last.Verdict switch { Verdict.Fixed => "GoodBrush", Verdict.StillHappening => "WarnBrush", _ => "InfoBrush" });
    }

    private void OpenPage(OpenTarget page)
    {
        // A demo or a capture run must leave the desktop alone.
        if (PretendGuide) _guideNote = $"In the demo nothing is opened. On a real PC this opens: {page.Label.Replace("Open ", "")}.";
        else _guideNote = OpenTargets.Open(page.Id) ? "Opened. Come back here when you have done the step." : "Windows would not open that page. Find it from the Start menu instead.";
        DrawGuide();
    }

    private TextBlock Words(string text, double size, string brush, Thickness margin, FontWeight? weight = null)
    {
        var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = margin, LineHeight = Math.Round(size * 1.45), FontWeight = weight ?? FontWeights.Normal };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private Button GuideButton(string text, string name, Action press)
    {
        var button = new Button { Style = (Style)FindResource("TextButton"), Content = text, Margin = new Thickness(0, 0, 8, 6) };
        System.Windows.Automation.AutomationProperties.SetName(button, name);
        button.Click += (_, _) => press();
        return button;
    }

    // --- for --try: what the buttons do, without a pointer ---

    /// <summary>
    /// <c>guide:&lt;fix or finding id&gt;</c> opens a walk; then <c>guide:did</c>, <c>guide:skip</c>,
    /// <c>guide:works</c>, <c>guide:open</c>, <c>guide:back</c> and <c>guide:close</c> press its buttons.
    /// </summary>
    private async Task GuideStep(string arg)
    {
        switch (arg)
        {
            case "did" when _guide is { Finished: false } guide:
                guide.Did(Now());
                _guideNote = "";
                await GuideCheck();
                break;
            case "skip" when _guide is { Finished: false } guide:
                guide.Skip(Now());
                SaveGuide();
                DrawGuide();
                break;
            case "works" when _guide is { Finished: false } guide:
                guide.WorksNow(Now());
                SaveGuide();
                DrawGuide();
                break;
            case "open" when _guide?.CurrentStep is { } step && OpenTargets.Find(step.Open) is { } page && PretendGuide:
                OpenPage(page);
                break;
            case "back":
                ShowGuide(false);
                break;
            case "close":
                EndGuide();
                ShowGuide(false);
                break;
            default:
                if ((GuidedCatalog.Default.Find(arg) ?? GuidedCatalog.Default.For(arg)) is { } fix)
                    OpenGuide(fix, GuidedCatalog.Default.Find(arg) is null ? arg : fix.Findings.FirstOrDefault(f => _latest?.Findings.Exists(x => x.Id == f) == true) ?? "");
                break;
        }
    }
}
