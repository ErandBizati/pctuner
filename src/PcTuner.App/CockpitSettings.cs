using PcTuner.Core.Machine;

namespace PcTuner.App;

/// <summary>
/// How the user wants the dashboard and its drawing to look and move. Saved with the other preferences.
///
/// Choices are kept as plain words, and a word this build does not know counts as the default: a file from
/// another build, or one edited by hand, can lose a choice but never the rest of the file.
/// </summary>
public sealed record CockpitSettings
{
    /// <summary>How far out and in the drawing can be zoomed, by the wheel and in a saved view.</summary>
    public const double Farthest = 0.6, Nearest = 4;

    public string Theme { get; init; } = "bizati";
    /// <summary>The user's own accent, #RRGGBB, or empty for the theme's.</summary>
    public string Accent { get; init; } = "";

    // --- the machine ---
    /// <summary>What cools the processor: one of <see cref="Coolers"/>. The user's choice: Windows does not say.</summary>
    public string Cooler { get; init; } = "air";
    /// <summary>The design the graphics card is drawn in: the one that goes with what Windows reports, or one the user would rather see.</summary>
    public string Card { get; init; } = "detected";
    /// <summary>How many fans it has, or the cooler the chip's maker gave the series.</summary>
    public string CardCooler { get; init; } = "reference";
    public string BoardColor { get; init; } = "";
    public string CardColor { get; init; } = "";
    public string FanColor { get; init; } = "";
    public string CoolerColor { get; init; } = "";
    /// <summary>Lit rings round the fans: one of <see cref="RingChoices"/>.</summary>
    public string Rings { get; init; } = "off";

    // --- movement ---
    /// <summary>When fans, platters and wires keep moving: one of <see cref="SpinChoices"/>.</summary>
    public string Spin { get; init; } = "focused";
    /// <summary>
    /// How smoothly it moves when it does: one of <see cref="PaceChoices"/>. Each picture of the drawing costs
    /// the same, so this is what the Cockpit costs: see <see cref="FramePacing"/>.
    /// </summary>
    public string Pace { get; init; } = "calm";
    /// <summary>Whether the graphics card's fans turn only as the driver reports, or always at least a little.</summary>
    public string CardFans { get; init; } = "reading";
    public string FanSpeed { get; init; } = "normal";
    /// <summary>Whether the whole machine turns by itself.</summary>
    public string Turntable { get; init; } = "off";
    public bool Opening { get; init; } = true;
    public bool StartTogether { get; init; }

    // --- the drawing ---
    /// <summary>How far apart the parts are pulled.</summary>
    public string Spread { get; init; } = "normal";
    public string Lines { get; init; } = "normal";
    public bool Grid { get; init; } = true;
    public bool Callouts { get; init; } = true;
    public bool Names { get; init; } = true;
    public bool CentreLines { get; init; } = true;
    public bool ProgramList { get; init; } = true;
    public bool Programs { get; init; } = true;
    /// <summary>The view the Cockpit opens with, when the user has saved one of their own.</summary>
    public double? HomeYaw { get; init; }
    public double? HomePitch { get; init; }
    public double? HomeZoom { get; init; }

    public static readonly IReadOnlyList<(string Id, string Name)> Coolers = [("air", "Air cooler"), ("aio240", "AIO 240"), ("aio360", "AIO 360")];
    public static readonly IReadOnlyList<(string Id, string Name)> CardChoices =
        [("detected", "As detected"), .. CardCatalogue.All.Select(m => (m.Id, m.Name))];
    public static readonly IReadOnlyList<(string Id, string Name)> CardFanCounts = [("reference", "Original"), ("single", "One"), ("dual", "Two"), ("triple", "Three")];
    public static readonly IReadOnlyList<(string Id, string Name)> RingChoices = [("off", "Off"), ("accent", "Accent"), ("heat", "By load")];
    public static readonly IReadOnlyList<(string Id, string Name)> SpinChoices = [("focused", "While focused"), ("always", "Always"), ("samples", "Each reading")];
    public static readonly IReadOnlyList<(string Id, string Name)> PaceChoices = [("calm", "Calm"), ("full", "Full"), ("still", "Still")];
    public static readonly IReadOnlyList<(string Id, string Name)> CardFanChoices = [("reading", "As reported"), ("always", "Always turning")];
    public static readonly IReadOnlyList<(string Id, string Name)> SpeedChoices = [("slow", "Slow"), ("normal", "Normal"), ("fast", "Fast")];
    public static readonly IReadOnlyList<(string Id, string Name)> TurntableChoices = [("off", "Off"), ("slow", "Slow"), ("fast", "Fast")];
    public static readonly IReadOnlyList<(string Id, string Name)> SpreadChoices = [("tight", "Tight"), ("normal", "Normal"), ("wide", "Wide")];
    public static readonly IReadOnlyList<(string Id, string Name)> LineChoices = [("fine", "Fine"), ("normal", "Normal"), ("bold", "Bold")];

    /// <summary>The same choices with everything this build cannot use put back to the default.</summary>
    public CockpitSettings Checked()
    {
        // The default is "normal" where there is one, and otherwise the first.
        static string One(string? value, IReadOnlyList<(string Id, string Name)> of) =>
            of.Any(c => c.Id == value) ? value! : of.Any(c => c.Id == "normal") ? "normal" : of[0].Id;
        static string Colour(string? value) => PcTuner.App.Theme.TryHex(value) is null ? "" : value!;
        static double? Within(double? value, double low, double high) => value is { } v && double.IsFinite(v) ? Math.Clamp(v, low, high) : null;
        return this with
        {
            Theme = PcTuner.App.Theme.Find(Theme).Id, Accent = Colour(Accent),
            Cooler = One(Cooler, Coolers), Card = One(Card, CardChoices), CardCooler = One(CardCooler, CardFanCounts), Rings = One(Rings, RingChoices), BoardColor = Colour(BoardColor), CardColor = Colour(CardColor),
            FanColor = Colour(FanColor), CoolerColor = Colour(CoolerColor),
            Spin = One(Spin, SpinChoices), Pace = One(Pace, PaceChoices), CardFans = One(CardFans, CardFanChoices), FanSpeed = One(FanSpeed, SpeedChoices),
            Turntable = One(Turntable, TurntableChoices), Spread = One(Spread, SpreadChoices), Lines = One(Lines, LineChoices),
            HomeYaw = Within(HomeYaw, -180, 180), HomePitch = Within(HomePitch, -60, 88), HomeZoom = Within(HomeZoom, Farthest, Nearest),
        };
    }

    /// <summary>Sets one choice by its name, as a diagnostics run does ("cooler", "aio240"). False when there is none by that name.</summary>
    internal static bool TrySet(ref CockpitSettings settings, string name, string value)
    {
        var property = typeof(CockpitSettings).GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
        if (property?.SetMethod is null) return false;
        object? to = property.PropertyType == typeof(string) ? value : property.PropertyType == typeof(bool) ? bool.Parse(value) : double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        var copy = settings with { };
        property.SetValue(copy, to); // an init-only property can still be set this way, and the copy is not shared yet
        settings = copy.Checked();
        return true;
    }
}
