using System.Windows;
using System.Windows.Media;

namespace PcTuner.App;

/// <summary>
/// Every colour of the dashboard, as data. The window takes the ones in <see cref="Surfaces"/> as resources of
/// those names (<c>{DynamicResource TextBrush}</c>, or <c>TextColor</c> where a bare colour is wanted),
/// and the drawing takes its inks and parts from here through <see cref="Scene.Look"/>. Nothing else names a
/// colour, so a theme is one entry in <see cref="All"/>.
///
/// A rule every theme keeps: the accent means "you": what is pointed at, chosen, or the program in front. It
/// is never a reading and never a warning, so it stays apart from the heat ramp and from the warning colours.
/// </summary>
public sealed record Theme
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Summary { get; init; }
    public required bool Dark { get; init; }

    // --- the window ---
    public required string Window { get; init; }     // behind everything
    public required string Bar { get; init; }        // the title bar
    public required string Card { get; init; }       // a panel
    public required string Well { get; init; }       // something set into a panel: an item card, a text box
    public required string Raised { get; init; }     // something standing on it: a menu, a chosen tab
    public required string Track { get; init; }      // the empty part of a meter, hairlines
    public required string Hover { get; init; }
    public required string Edge { get; init; }       // outlines
    public required string Strong { get; init; }     // large figures
    public required string Text { get; init; }
    public required string Detail { get; init; }
    public required string Dim { get; init; }        // labels
    public required string Faint { get; init; }      // things at rest
    public required string Accent { get; init; }
    public required string OnAccent { get; init; }
    public required string Info { get; init; }
    public required string Good { get; init; }
    public required string Warn { get; init; }
    public required string Bad { get; init; }
    public required string Orange { get; init; }     // happening now
    public string Font { get; init; } = "Segoe UI";

    // --- what a thing is, wherever it is charted or drawn ---
    public required string Cpu { get; init; }
    public required string Gpu { get; init; }
    public required string Memory { get; init; }
    public required string Disk { get; init; }
    public required string NetDown { get; init; }
    public required string NetUp { get; init; }
    public required string Frames { get; init; }
    public required string OnRecord { get; init; }
    public required string Held { get; init; }
    public required string Watched { get; init; }
    /// <summary>Cool, half way, busy, flat out.</summary>
    public required string[] Heat { get; init; }

    // --- the drawing ---
    public required string Sheet { get; init; }
    public required string SheetEdge { get; init; }
    public required string Grid { get; init; }       // with its strength in front
    public required string InkDark { get; init; }    // the outline of light parts
    public required string InkLight { get; init; }   // the outline of dark parts
    public required string InkCentre { get; init; }
    public required string Bone { get; init; }       // housings, fan blades
    public required string Metal { get; init; }
    public required string Copper { get; init; }
    public required string Slate { get; init; }      // shrouds, sockets
    public required string Coal { get; init; }       // chips, openings
    public required string Board { get; init; }
    public required string Copperlay { get; init; }  // tracks under the board's colour
    public required string Sub { get; init; }        // smaller boards
    public required string Gold { get; init; }
    public required string Empty { get; init; }      // the unlit part of a gauge

    public static readonly Theme Bizati = new()
    {
        Id = "bizati", Name = "Bizati", Dark = false, Font = "Plus Jakarta Sans",
        Summary = "Stone ground, carbon ink, one red-orange accent.",
        Window = "#EDEBE4", Bar = "#F6F5F0", Card = "#FBFAF7", Well = "#F1EFE8", Raised = "#FFFFFF", Track = "#DDDAD0", Hover = "#E6E3DA", Edge = "#CFCBBF",
        Strong = "#111111", Text = "#1D1C1A", Detail = "#3F3D38", Dim = "#5C5A52", Faint = "#8B887D", Accent = "#D93200", OnAccent = "#FFFFFF",
        Info = "#1F64A8", Good = "#12783D", Warn = "#96610A", Bad = "#A30F2D", Orange = "#B04A12",
        Cpu = "#1F6FB2", Gpu = "#12804A", Memory = "#7347BD", Disk = "#9A6206", NetDown = "#0A7A82", NetUp = "#B0387A", Frames = "#7E6200",
        OnRecord = "#8A5A1C", Held = "#4F86A8", Watched = "#111111",
        Heat = ["#7FA9C4", "#2F8F9D", "#E0A21B", "#B5122B"],
        Sheet = "#F9F8F4", SheetEdge = "#E9E6DD", Grid = "#8B887D", InkDark = "#1B1A18", InkLight = "#8F8B80", InkCentre = "#8B887D",
        Bone = "#FFFFFF", Metal = "#CFCBC0", Copper = "#C9824F", Slate = "#3A3935", Coal = "#191917", Board = "#2E2D2A", Copperlay = "#57544C", Sub = "#45433D",
        Gold = "#D9AE5F", Empty = "#B9B5A8",
    };

    public static readonly Theme Carbon = new()
    {
        Id = "carbon", Name = "Bizati Carbon", Dark = true, Font = "Plus Jakarta Sans",
        Summary = "The same marks on carbon, for a dark room.",
        Window = "#111111", Bar = "#0D0D0D", Card = "#191919", Well = "#212120", Raised = "#2A2A28", Track = "#2E2D2A", Hover = "#34332F", Edge = "#45433D",
        Strong = "#FFFFFF", Text = "#F6F5F0", Detail = "#CFCBC0", Dim = "#ABA89E", Faint = "#7C796F", Accent = "#FF5A26", OnAccent = "#111111",
        Info = "#7DB4E6", Good = "#4CC57F", Warn = "#E8B04A", Bad = "#FF6B7C", Orange = "#E89A62",
        Cpu = "#6FB2EC", Gpu = "#4CC57F", Memory = "#B597F0", Disk = "#E8B04A", NetDown = "#4FC4C4", NetUp = "#EE85BB", Frames = "#E5CE7A",
        OnRecord = "#C99A5B", Held = "#BFDDEB", Watched = "#FFFFFF",
        Heat = ["#4C7A99", "#4DB6BE", "#EDB23C", "#E0314B"],
        Sheet = "#1E1D1B", SheetEdge = "#121211", Grid = "#ABA89E", InkDark = "#0E0E0D", InkLight = "#A8A498", InkCentre = "#7C796F",
        Bone = "#F1EFE8", Metal = "#B5B1A5", Copper = "#C9824F", Slate = "#45433D", Coal = "#1A1917", Board = "#35332E", Copperlay = "#5E5A4F", Sub = "#4D4A42",
        Gold = "#D9AE5F", Empty = "#4D4B45",
    };

    public static readonly Theme Workshop = new()
    {
        Id = "workshop", Name = "Workshop", Dark = true,
        Summary = "A service manual at night: slate, ice and a teal board.",
        Window = "#111418", Bar = "#0D1014", Card = "#1A1F26", Well = "#212730", Raised = "#232A34", Track = "#262D37", Hover = "#303946", Edge = "#3D4756",
        Strong = "#FFFFFF", Text = "#E6E9EE", Detail = "#B6BECB", Dim = "#8A94A3", Faint = "#7C8798", Accent = "#FFD694", OnAccent = "#111418",
        Info = "#4FA3FF", Good = "#6FCF73", Warn = "#F2A65A", Bad = "#FF6B6B", Orange = "#FF8A5B",
        Cpu = "#4FA8FF", Gpu = "#52E5A3", Memory = "#B38CFF", Disk = "#FFB654", NetDown = "#3FE0D0", NetUp = "#FF7AC8", Frames = "#FFD27A",
        OnRecord = "#FF8A4C", Held = "#BFE9FF", Watched = "#FFFFFF",
        Heat = ["#2E6BFF", "#36D6E7", "#FFB03A", "#FF3A30"],
        Sheet = "#1A212B", SheetEdge = "#10141B", Grid = "#9FB8D4", InkDark = "#12171E", InkLight = "#8FA6B8", InkCentre = "#6C7F92",
        Bone = "#E9E3D5", Metal = "#B4BBC2", Copper = "#C9824F", Slate = "#333D4A", Coal = "#1C222B", Board = "#1D434C", Copperlay = "#356973", Sub = "#273552",
        Gold = "#D8A84E", Empty = "#3A4657",
    };

    public static readonly Theme Blueprint = new()
    {
        Id = "blueprint", Name = "Blueprint", Dark = true,
        Summary = "White lines on drafting blue.",
        Window = "#0B2545", Bar = "#081D38", Card = "#11305A", Well = "#173A69", Raised = "#1B4275", Track = "#21497D", Hover = "#275390", Edge = "#4373AD",
        Strong = "#FFFFFF", Text = "#EAF2FB", Detail = "#C6D8EC", Dim = "#9DB9D8", Faint = "#7F9FC3", Accent = "#FFE08A", OnAccent = "#0B2545",
        Info = "#8CC8FF", Good = "#86E3AE", Warn = "#FFC070", Bad = "#FF8C96", Orange = "#FFAE85",
        Cpu = "#8CC8FF", Gpu = "#86E3AE", Memory = "#CDB6FF", Disk = "#FFC987", NetDown = "#84E6E0", NetUp = "#FFA8D6", Frames = "#FFE08A",
        OnRecord = "#FFAE85", Held = "#E0F4FF", Watched = "#FFFFFF",
        Heat = ["#3F7FC4", "#8FDDEB", "#FFC860", "#FF6A63"],
        Sheet = "#15407A", SheetEdge = "#0D2C58", Grid = "#CFE3FA", InkDark = "#0A2342", InkLight = "#D6E7FA", InkCentre = "#9DBFE6",
        Bone = "#E6EFF9", Metal = "#A9C3E0", Copper = "#D9A27C", Slate = "#1F4E8C", Coal = "#0F2F5B", Board = "#1A4680", Copperlay = "#4C7CB8", Sub = "#24589A",
        Gold = "#F0CF8A", Empty = "#3A68A3",
    };

    public static readonly IReadOnlyList<Theme> All = [Bizati, Carbon, Workshop, Blueprint];

    /// <summary>The theme with this id; an unknown one, saved by another build say, gives the default.</summary>
    public static Theme Find(string? id) => All.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Bizati;

    /// <summary>The theme in use, with the user's own accent in it.</summary>
    public static Theme Current { get; private set; } = Bizati;

    public static Color Hex(string text) => TryHex(text) ?? Colors.Magenta;

    /// <summary>A colour written #RRGGBB, or null when the text is anything else.</summary>
    public static Color? TryHex(string? text) =>
        text is { Length: 7 } && text[0] == '#' && uint.TryParse(text.AsSpan(1), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out uint rgb)
            ? Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;

    /// <summary>Which of two colours is easier to read on this one.</summary>
    public static Color Over(Color back, Color a, Color b) => Contrast(back, a) >= Contrast(back, b) ? a : b;

    /// <summary>The WCAG contrast ratio between two colours, 1 to 21.</summary>
    public static double Contrast(Color a, Color b)
    {
        static double Part(byte c) { double v = c / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        static double Light(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private IEnumerable<(string Name, string Hex)> Surfaces =>
    [
        (nameof(Window), Window), (nameof(Bar), Bar), (nameof(Card), Card), (nameof(Well), Well), (nameof(Raised), Raised), (nameof(Track), Track),
        (nameof(Hover), Hover), (nameof(Edge), Edge), (nameof(Strong), Strong), (nameof(Text), Text), (nameof(Detail), Detail), (nameof(Dim), Dim),
        (nameof(Faint), Faint), (nameof(Accent), Accent), (nameof(OnAccent), OnAccent), (nameof(Info), Info), (nameof(Good), Good), (nameof(Warn), Warn),
        (nameof(Bad), Bad), (nameof(Orange), Orange), (nameof(Cpu), Cpu), (nameof(Gpu), Gpu), (nameof(Memory), Memory), (nameof(Disk), Disk),
    ];

    /// <summary>Puts a theme to use: the drawing's palette and the window's resources. What is already drawn in old colours is the caller's to draw again.</summary>
    public static void Apply(Theme theme, string? accent, ResourceDictionary resources)
    {
        if (TryHex(accent) is { } own)
        {
            // The user's colour as they gave it; only what is written on it is chosen to suit.
            theme = theme with { Accent = accent!, OnAccent = Over(own, Colors.White, Hex("#111111")) == Colors.White ? "#FFFFFF" : "#111111" };
        }
        Current = theme;
        Scene.Look.Use(theme);

        void Put(string name, Color color)
        {
            resources[name + "Brush"] = Scene.Look.Solid(color);
            resources[name + "Color"] = color;
        }
        foreach (var (name, hex) in theme.Surfaces) Put(name, Hex(hex));
        Color Clear(string hex, byte alpha) { var c = Hex(hex); return Color.FromArgb(alpha, c.R, c.G, c.B); }
        // The same colours seen through: a button at rest, panels over the drawing, what lies behind a dialog.
        Put("TrackClear", Clear(theme.Track, 0));
        Put("HoverClear", Clear(theme.Hover, 0));
        Put("Glass", Clear(theme.Card, 0xDC));
        Put("Plate", Clear(theme.Card, 0xD9));
        Put("Menu", Hex(theme.Raised));
        Put("Veil", theme.Dark ? Color.FromArgb(0x99, 0, 0, 0) : Color.FromArgb(0x66, 0x2A, 0x28, 0x24));
        Put("Band", Scene.Look.Mix(Hex(theme.Card), Hex(theme.Info), 0.16));
        resources["Face"] = Scene.Look.Type(theme.Font);
    }
}
