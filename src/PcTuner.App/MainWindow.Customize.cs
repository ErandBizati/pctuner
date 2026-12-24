using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using PcTuner.App.Scene;
using PcTuner.Core;
using PcTuner.Core.Machine;

namespace PcTuner.App;

/// <summary>
/// The Customize panel, and what has to happen when something on it is changed.
///
/// Most of the window follows a new theme by itself, because it names its colours instead of holding them
/// (see <see cref="Theme"/>). The rest is made again: the drawing, for every choice that shows on it, taking
/// over the old one's view and readings; and the pages that are built in code.
/// </summary>
public partial class MainWindow
{
    private const double ViewsRoom = 52; // pixels kept free beside the findings for the buttons that turn the drawing

    private CockpitSettings _look;
    private MachineScene _core = null!;
    private MachineScene CoreView => _core;

    private static readonly (string Name, double Yaw, double Pitch)[] Views =
        [("Front", 0, 14), ("Left", -90, 14), ("Back", 180, 18), ("Right", 90, 14), ("Top", -35, 84), ("Under", -35, -42)];

    // Offered for the accent and for parts; any other can be typed.
    private static readonly string[] Accents = ["#D93200", "#FF3B00", "#C4157A", "#7347BD", "#1F64A8", "#0A7A82", "#18A957", "#E0A21B"];
    private static readonly string[] PartColors = ["#191917", "#3A3935", "#8F8B80", "#F6F5F0", "#1D434C", "#1F4E8C", "#4B2E63", "#7A1F1F", "#FF3B00"];

    // --- applying ---

    /// <summary>Puts the chosen theme and the user's own colours to use. Whatever is already drawn keeps the old ones.</summary>
    private void PaintTheme()
    {
        Theme.Apply(Theme.Find(_look.Theme), _look.Accent, Application.Current.Resources);
        Look.Dress(Theme.TryHex(_look.BoardColor), Theme.TryHex(_look.CardColor), Theme.TryHex(_look.FanColor), Theme.TryHex(_look.CoolerColor));
        Draft.Pen = _look.Lines switch { "fine" => 0.55, "bold" => 1.7, _ => 1 };
    }

    // Read once: a card is not changed while the PC is on. An external one that is plugged in later is drawn at the next start.
    private IReadOnlyList<GraphicsCard>? _cards;

    private string _cardReadFor = ""; // the card whose readings the drawing was last made for

    /// <summary>With several cards, the one the readings are of is the one to draw. Looked at after every reading.</summary>
    private void DrawTheCardRead()
    {
        if (_cards is not { Count: > 1 } || CoreView.CardRead.Length == 0 || CoreView.CardRead == _cardReadFor) return;
        _cardReadFor = CoreView.CardRead;
        if (CardToDraw().Model != CoreView.CardDrawn) MakeScene();
        RefreshCustomize();
    }

    private GraphicsCard? CardFound => _cards is { Count: > 0 } ? _cards.FirstOrDefault(c => string.Equals(c.Name, _cardReadFor, StringComparison.OrdinalIgnoreCase)) ?? _cards[0] : null;

    /// <summary>The graphics card Windows reports, in the shape it is likely to have or the one the user has picked.</summary>
    private GraphicsCard CardToDraw()
    {
        _cards ??= _options.Cards is { } pretend ? GraphicsCards.From(pretend) : _options.Demo ? [] : GraphicsCards.Read();
        var card = CardFound ?? new GraphicsCard("", "", CardCatalogue.Unknown);
        if (CardCatalogue.Get(_look.Card) is { } chosen) card = card with { Model = chosen };
        int fans = _look.CardCooler switch { "single" => 1, "dual" => 2, "triple" => 3, _ => 0 };
        return fans > 0 ? card with { Model = CardCatalogue.WithFans(card.Model, fans) } : card;
    }

    private Processor? _processor; // read once, as the cards are

    /// <summary>The processor Windows reports, by its name and its own list of cores.</summary>
    private Processor ProcessorToDraw() => _processor ??= _options.Processor
        ?? (_options.Demo ? new Processor("", ProcessorCatalogue.Unknown, []) : Processor.Read());

    private string CardNote()
    {
        if (CardFound is not { } card) return "No graphics card was found by name, so an ordinary one is drawn. Pick yours here.";
        string found = $"Found: {card.Name}{(card.Maker.Length > 0 ? $", built by {card.Maker}" : "")}.";
        if (_look.Card != "detected") return found + " The one picked here is drawn instead.";
        var model = CardCatalogue.Find(card.Name, out bool exact);
        string fans = _look.CardCooler == "reference" ? " Windows does not say which cooler yours has: set its fans here if they differ." : " Drawn with the fans picked here.";
        if (model == CardCatalogue.Integrated) return found + " It is part of the processor, and drawn as a layer of it.";
        if (model == CardCatalogue.Laptop) return found + " A laptop's, so drawn as a module without a case.";
        if (model == CardCatalogue.Unknown) return found + " Not a model known here, so an ordinary card is drawn. Pick the nearest here.";
        if (_look.CardCooler != "reference") return found + fans;
        return found + (
            exact ? model.Own ? " Drawn as NVIDIA built it." : " NVIDIA sold no card of its own, so a usual one is drawn."
            : char.IsDigit(model.Id[0]) ? $" That model has no drawing of its own; the nearest, the {model.Name}, stands in for it."
            : $" Drawn as the card that stands for its kind: {model.Name}.") + fans;
    }

    /// <summary>Makes the drawing for the choices in force, in place of the one that is there.</summary>
    private void MakeScene()
    {
        var old = _core;
        var scene = new MachineScene(_look, CardToDraw(), ProcessorToDraw()) { KeepCardName = _options.Cards is { Length: 1 }, KeepProcessorName = _options.Processor is not null };
        scene.Hovered += tag => { if (!_pinned) Select(tag, pin: false); };
        scene.Picked += tag => Select(tag, pin: true);
        if (_machine is { } machine) scene.Fit(machine);
        if (old is not null) scene.TakeOver(old);
        _core = scene;
        // Out of the window before the new one is in it: the old one's frames stop as it leaves.
        CoreHost.Child = scene;
        if (old is not null && _latest is { } s) scene.Update(s, _onRecord, _holds?.Held, WatchedNames());
        ProgramsCard.Visibility = _look.ProgramList ? Visibility.Visible : Visibility.Collapsed;
        NamePull();
        LeaveRoom();
    }

    /// <summary>Changes what the panel changes, shows it, and keeps it for next time.</summary>
    private void ChangeLook(Func<CockpitSettings, CockpitSettings> change)
    {
        var before = _look;
        _look = change(_look).Checked();
        if (_look == before) return;

        _settings.Cockpit = _look;
        if (!_options.Unattended) SaveSettings(); // capture runs must not rewrite the user's preference

        bool colours = _look.Theme != before.Theme || _look.Accent != before.Accent;
        PaintTheme();
        if (_look with { HomeYaw = before.HomeYaw, HomePitch = before.HomePitch, HomeZoom = before.HomeZoom } != before) MakeScene();
        if (colours) PaintPages();
        RefreshCustomize();
    }

    private void SaveSettings()
    {
        try
        {
            _settings.Save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("the preferences could not be saved", e);
        }
    }

    /// <summary>Makes again what was built in code in the old theme's colours.</summary>
    private void PaintPages()
    {
        PaintChrome();
        Skyline.Repaint();
        foreach (var page in (Grid[])[ExploreView, WatchView])
        {
            page.Children.Clear();
            page.ColumnDefinitions.Clear();
            page.RowDefinitions.Clear();
        }
        _exploreChart = null;
        _watchList = null;
        RepaintStorage();
        BuildInspector();
        DayChart.InvalidateVisual();
        Cores.InvalidateVisual();
        if (_latest is { } s)
        {
            ShowFindings(s);
            ShowProgramList();
            if (_view == View.Memory) ShowMemory(s);
        }
        // The other pages take their colours when they are opened.
        if (_view == View.Explore) ShowExplore();
        if (_view == View.Watch) ShowWatch();
        if (_view == View.Storage) ShowStorage();
        if (_view == View.Health) ShowHealth();
        if (_view == View.Record) ShowRecord();
        if (_view == View.Setup) ShowSetup();
    }

    // --- the buttons that turn the drawing ---

    private void MakeViewButtons()
    {
        ViewButtons.Children.Clear();
        Button Turner(string name, string hint, Action turn)
        {
            var button = new Button { Style = (Style)FindResource("GhostButton"), ToolTip = hint };
            var text = new TextBlock { Text = name, FontSize = 11, Margin = new Thickness(5, 4, 5, 4), TextAlignment = TextAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "DimBrush");
            button.Content = text;
            AutomationProperties.SetName(button, hint);
            button.Click += (_, _) => turn();
            return button;
        }
        ViewButtons.Children.Add(Turner("Home", "Back to the view it opens with", () => CoreView.GoHome()));
        foreach (var (name, yaw, pitch) in Views)
            ViewButtons.Children.Add(Turner(name, name is "Top" or "Under" ? $"Look from {(name == "Top" ? "above" : "underneath")}" : $"Look from the {name.ToLowerInvariant()}", () => CoreView.Turn(yaw, pitch)));
    }

    // --- the panel ---

    private void OpenCustomize(object sender, RoutedEventArgs e) => SetSettingsOpen(true);

    private bool _customizeStale;

    /// <summary>
    /// Makes the panel again once the input at hand is dealt with, and gives the keyboard back to the control that
    /// had it. Not while the mouse button is down: leaving a colour box applies the colour, and the control under
    /// the pointer has to be there still when the button comes up.
    /// </summary>
    private void RefreshCustomize()
    {
        if (_customizeStale) return;
        _customizeStale = true;
        void Rebuild(object? sender, EventArgs e)
        {
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) return; // looked at again at the next tick
            ((System.Windows.Threading.DispatcherTimer)sender!).Stop();
            _customizeStale = false;
            string? had = System.Windows.Input.Keyboard.FocusedElement is Control control && CustomizeBody.IsAncestorOf(control) ? NameOf(control) : null;
            BuildCustomize();
            if (had is null) return;
            CustomizeBody.UpdateLayout();
            var controls = Within(CustomizeBody).ToList();
            // A button can go with what it did ("Forget that view"); its neighbour is nearer than the top of the window.
            (controls.Find(c => NameOf(c) == had) ?? controls.LastOrDefault())?.Focus();
        }
        new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(15), System.Windows.Threading.DispatcherPriority.Input, Rebuild, Dispatcher).Start();

        static string NameOf(Control control) => AutomationProperties.GetName(control) is { Length: > 0 } name ? name : (control as ContentControl)?.Content as string ?? "";
        static IEnumerable<Control> Within(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Control { Focusable: true } control and (System.Windows.Controls.Primitives.ButtonBase or TextBox)) yield return control;
                foreach (var deeper in Within(child)) yield return deeper;
            }
        }
    }

    private void BuildCustomize()
    {
        CustomizeBody.Children.Clear();

        Head("THEME");
        var themes = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var theme in Theme.All) themes.Children.Add(ThemeCard(theme));
        CustomizeBody.Children.Add(themes);
        Swatches("Accent", Accents, _look.Accent, hex => ChangeLook(l => l with { Accent = hex }));

        Head("THE MACHINE");
        Pick("Processor cooler", CockpitSettings.Coolers, _look.Cooler, id => ChangeLook(l => l with { Cooler = id }));
        Note("Windows does not say which cooler is fitted, so pick yours. The pump shows the processor's load; pump speed and liquid temperature are not readable.");
        // A series first and then its models: sixty cards in one list would be a search.
        var drawn = CardToDraw().Model;
        string series = _look.Card == "detected" ? "detected" : (CardCatalogue.Get(_look.Card) ?? drawn).Series;
        Pick("Graphics card", [("detected", "Detected"), .. CardCatalogue.Series.Select(name => (name, name))], series, id => ChangeLook(l => l with { Card = id == "detected" ? id : CardCatalogue.In(id, like: drawn).Id }), columns: 4);
        if (series != "detected")
            Pick("Its model", [.. CardCatalogue.All.Where(m => m.Series == series).Select(m => (m.Id, m.Name))], _look.Card, id => ChangeLook(l => l with { Card = id }), columns: 3);
        Pick("Its fans", CockpitSettings.CardFanCounts, _look.CardCooler, id => ChangeLook(l => l with { CardCooler = id }), columns: 4);
        Note(CardNote());
        Swatches("Motherboard", PartColors, _look.BoardColor, hex => ChangeLook(l => l with { BoardColor = hex }));
        Swatches("Graphics card colour", PartColors, _look.CardColor, hex => ChangeLook(l => l with { CardColor = hex }));
        Swatches("Cooler colour", PartColors, _look.CoolerColor, hex => ChangeLook(l => l with { CoolerColor = hex }));
        Swatches("Fan blades", PartColors, _look.FanColor, hex => ChangeLook(l => l with { FanColor = hex }));
        Pick("Fan light rings", CockpitSettings.RingChoices, _look.Rings, id => ChangeLook(l => l with { Rings = id }));

        Head("MOVEMENT");
        Pick("Fans and wires move", CockpitSettings.SpinChoices, _look.Spin, id => ChangeLook(l => l with { Spin = id }));
        Pick("How smoothly", CockpitSettings.PaceChoices, _look.Pace, id => ChangeLook(l => l with { Pace = id }));
        Note(_look.Pace switch
        {
            "full" => "Full draws as fast as the display allows, and 32 times a second in the background. On the graphics card it costs two to three times what Calm does.",
            "still" => "Still draws one finished picture for each reading. Turning and zooming stay smooth.",
            _ => "Calm draws 16 times a second, and 8 in the background: enough for fans to turn and wires to flow at under half the cost of Full.",
        });
        Pick("Graphics card fans", CockpitSettings.CardFanChoices, _look.CardFans, id => ChangeLook(l => l with { CardFans = id }));
        Pick("Fan speed", CockpitSettings.SpeedChoices, _look.FanSpeed, id => ChangeLook(l => l with { FanSpeed = id }));
        Pick("Turntable", CockpitSettings.TurntableChoices, _look.Turntable, id => ChangeLook(l => l with { Turntable = id }));
        Switch("Play the opening", _look.Opening, on => ChangeLook(l => l with { Opening = on }));
        Switch("Start put together", _look.StartTogether, on => ChangeLook(l => l with { StartTogether = on }));
        Note("The motion style Still, and animations set to Off, stop all of this. So do battery power and a remote session, and nothing is drawn while the window is minimised. Covered completely by other windows, it shows one reading in five.");

        Head("THE DRAWING");
        Pick("Spread", CockpitSettings.SpreadChoices, _look.Spread, id => ChangeLook(l => l with { Spread = id }));
        Pick("Lines", CockpitSettings.LineChoices, _look.Lines, id => ChangeLook(l => l with { Lines = id }));
        Switch("Readings beside the parts", _look.Callouts, on => ChangeLook(l => l with { Callouts = on }));
        Switch("Names of programs and drives", _look.Names, on => ChangeLook(l => l with { Names = on }));
        Switch("Programs on the drawing", _look.Programs, on => ChangeLook(l => l with { Programs = on }));
        Switch("List of programs", _look.ProgramList, on => ChangeLook(l => l with { ProgramList = on }));
        Switch("Grid", _look.Grid, on => ChangeLook(l => l with { Grid = on }));
        Switch("Centre lines", _look.CentreLines, on => ChangeLook(l => l with { CentreLines = on }));

        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Small("Open with this view", () =>
        {
            var (yaw, pitch, zoom) = CoreView.View;
            CoreView.View = (yaw, pitch, zoom);
            ChangeLook(l => l with { HomeYaw = yaw, HomePitch = pitch, HomeZoom = zoom });
        }));
        if (_look.HomeYaw is not null) buttons.Children.Add(Small("Forget that view", () =>
        {
            CoreView.View = (MachineScene.SetYaw, MachineScene.SetPitch, 1);
            ChangeLook(l => l with { HomeYaw = null, HomePitch = null, HomeZoom = null });
            CoreView.GoHome();
        }));
        buttons.Children.Add(Small("Reset everything here", () =>
        {
            CoreView.View = (MachineScene.SetYaw, MachineScene.SetPitch, 1);
            ChangeLook(_ => new CockpitSettings());
            CoreView.GoHome();
        }));
        CustomizeBody.Children.Add(buttons);
        AddStorageSettings();
    }

    private void Head(string text) => CustomizeBody.Children.Add(new TextBlock
    {
        Style = (Style)FindResource("Label"), FontWeight = FontWeights.SemiBold, Text = text, Margin = new Thickness(0, CustomizeBody.Children.Count == 0 ? 0 : 20, 0, 6),
    });

    private void Note(string text) => CustomizeBody.Children.Add(new TextBlock { Style = (Style)FindResource("OptionDetail"), Text = text, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 2) });

    private static TextBlock Words(string text, double size = 13) => new() { Text = text, FontSize = size, Foreground = Look.Solid(Look.Text), VerticalAlignment = VerticalAlignment.Center };

    private Button Small(string text, Action act)
    {
        var button = new Button { Style = (Style)FindResource("TextButton"), Content = text, Margin = new Thickness(0, 0, 6, 6) };
        button.Click += (_, _) => act();
        return button;
    }

    /// <summary>A theme as a small picture of itself.</summary>
    private RadioButton ThemeCard(Theme theme)
    {
        bool chosen = theme.Id == _look.Theme;
        static Brush B(string hex) => Look.Solid(Theme.Hex(hex));
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 7, 0, 0) };
        foreach (string hex in (string[])[theme.Accent, theme.Board, theme.Cpu, theme.Gpu, theme.Memory])
            dots.Children.Add(new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(3), Background = B(hex), BorderBrush = B(theme.Edge), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 4, 0) });
        var body = new StackPanel { Margin = new Thickness(10, 8, 10, 9) };
        body.Children.Add(new TextBlock { Text = theme.Name, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B(theme.Text) });
        body.Children.Add(dots);
        var card = new RadioButton
        {
            Style = (Style)FindResource("Bare"), GroupName = "Theme", IsChecked = chosen, Margin = new Thickness(0, 0, 6, 6), ToolTip = theme.Summary,
            Content = new Border
            {
                Background = B(theme.Sheet), CornerRadius = new CornerRadius(8), Child = body,
                BorderBrush = chosen ? Look.Solid(Look.Focus) : Look.Solid(Look.Edge), BorderThickness = new Thickness(chosen ? 2 : 1), Padding = new Thickness(chosen ? 0 : 1),
            },
        };
        AutomationProperties.SetName(card, "Theme: " + theme.Name);
        card.Checked += (_, _) => ChangeLook(l => l with { Theme = theme.Id });
        return card;
    }

    private void Pick(string name, IReadOnlyList<(string Id, string Name)> choices, string now, Action<string> chosen, int columns = 0)
    {
        CustomizeBody.Children.Add(new TextBlock { Text = name, FontSize = 13, Foreground = Look.Solid(Look.Text), Margin = new Thickness(0, 8, 0, 4) });
        var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = columns > 0 ? 0 : 1, Columns = columns };
        foreach (var (id, text) in choices)
        {
            var option = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "Look" + name, Content = text, IsChecked = id == now };
            AutomationProperties.SetName(option, $"{name}: {text}");
            option.Checked += (_, _) => chosen(id); // attached after IsChecked, so showing the panel changes nothing
            row.Children.Add(option);
        }
        var well = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(3), Child = row };
        well.SetResourceReference(Border.BackgroundProperty, "WellBrush");
        CustomizeBody.Children.Add(well);
    }

    private void Switch(string name, bool on, Action<bool> set)
    {
        var box = new CheckBox { Style = (Style)FindResource("Switch"), Content = name, IsChecked = on, Margin = new Thickness(0, 7, 0, 0) };
        AutomationProperties.SetName(box, name);
        box.Checked += (_, _) => set(true);
        box.Unchecked += (_, _) => set(false);
        CustomizeBody.Children.Add(box);
    }

    /// <summary>A row of colours: the theme's own first, then some to pick, then a box for any other.</summary>
    private void Swatches(string name, string[] colours, string now, Action<string> chosen)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var top = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        CustomizeBody.Children.Add(top);

        var own = new RadioButton { Style = (Style)FindResource("Segment"), GroupName = "Colour" + name, Content = "Theme", IsChecked = now.Length == 0, Margin = new Thickness(0, 0, 5, 4) };
        AutomationProperties.SetName(own, $"{name}: the theme's colour");
        own.Checked += (_, _) => chosen("");
        row.Children.Add(own);
        foreach (string hex in colours)
        {
            bool on = string.Equals(hex, now, StringComparison.OrdinalIgnoreCase);
            var dot = new RadioButton
            {
                Style = (Style)FindResource("Bare"), GroupName = "Colour" + name, IsChecked = on, Margin = new Thickness(0, 2, 5, 4), ToolTip = hex,
                Content = new Border
                {
                    Width = 21, Height = 21, CornerRadius = new CornerRadius(11), Background = Look.Solid(Theme.Hex(hex)),
                    BorderBrush = Look.Solid(on ? Look.Focus : Look.Edge), BorderThickness = new Thickness(on ? 3 : 1),
                },
            };
            AutomationProperties.SetName(dot, $"{name}: {hex}");
            dot.Checked += (_, _) => chosen(hex);
            row.Children.Add(dot);
        }
        var box = Field(74, "Any colour as six hex digits, then Enter");
        (box.FontSize, box.Text, box.MaxLength) = (11.5, now.TrimStart('#'), 7);
        box.Margin = new Thickness(0, 0, 0, 2);
        AutomationProperties.SetName(box, $"{name}: any colour, as #RRGGBB");
        void Take()
        {
            string text = box.Text.Trim();
            if (text.Length == 6 && text[0] != '#') text = "#" + text;
            if (text.Length == 0 && now.Length == 0) return;
            if (Theme.TryHex(text) is null)
            {
                box.Text = now.TrimStart('#'); // not a colour: what is in force stands
                return;
            }
            if (!string.Equals(text, now, StringComparison.OrdinalIgnoreCase)) chosen(text.ToUpperInvariant());
        }
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Take(); };
        box.LostKeyboardFocus += (_, _) => { if (box.IsLoaded) Take(); };
        DockPanel.SetDock(box, Dock.Right);
        var hex16 = new TextBlock { Style = (Style)FindResource("Label"), FontSize = 11, Text = "any other  #", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 4) };
        DockPanel.SetDock(hex16, Dock.Right);
        top.Children.Add(box);
        top.Children.Add(hex16);
        top.Children.Add(Words(name));
        CustomizeBody.Children.Add(row);
    }
}
