using System.Text.RegularExpressions;

namespace PcTuner.Core.Machine;

/// <summary>The families of coolers, each named for what it looks like.</summary>
public enum CardDesign
{
    /// <summary>A short card with one open fan in its middle.</summary>
    Small,
    /// <summary>A closed case with a radial fan at its end: moulded, with grooves (GTX 600).</summary>
    Moulded,
    /// <summary>The same, plain.</summary>
    Plain,
    /// <summary>The same in cast metal with a window (Titan to GTX 980 Ti).</summary>
    Cast,
    /// <summary>The same in folded metal (GTX 10).</summary>
    Faceted,
    /// <summary>A long card with its one fan in the middle and a window at either end (GTX 690, Titan Z).</summary>
    Centre,
    /// <summary>Two fans in a metal shell (RTX 20).</summary>
    Framed,
    /// <summary>Two fans in front, a frame drawn in between them (RTX 3060 Ti, 3070).</summary>
    Waisted,
    /// <summary>A crossed frame, one fan in front and one behind (RTX 3080 to 4090).</summary>
    Crossed,
    /// <summary>Two fans that blow straight through (RTX 50).</summary>
    Through,
    /// <summary>One to three open fans on a flat face: what board makers build where the chip's maker sells no card.</summary>
    Open,
    /// <summary>AMD's, a generation each.</summary>
    Striped, Chiselled, Dimpled, Grooved, Banded, Finned,
    /// <summary>Intel's: two fans in one plain black face.</summary>
    Quiet,
    /// <summary>A laptop's: a bare module under heat pipes.</summary>
    Laptop,
    /// <summary>Part of the processor: there is no card.</summary>
    Integrated,
}

public enum CardFinish { Black, Grey, Steel, Silver, Gold }

/// <summary>What one model of card looks like, as far as a drawing of it needs to know.</summary>
/// <param name="Id">How it is named in the settings.</param>
/// <param name="Name">How people name it, without its series: "2070 SUPER".</param>
/// <param name="Length">In millimetres, as are the other measures.</param>
public sealed record CardModel(string Id, string Name, string Series, CardDesign Design, int Length)
{
    public int Height { get; init; } = 111;
    public double Slots { get; init; } = 2;
    /// <summary>How long the board is where it stops short of the cooler, else 0.</summary>
    public int Board { get; init; }
    public int Fans { get; init; } = 1;
    /// <summary>The width of a fan, where the design leaves that open.</summary>
    public int Fan { get; init; } = 90;
    /// <summary>Its power sockets by their number of pins; none on a card the slot can feed.</summary>
    public IReadOnlyList<int> Power { get; init; } = [];
    /// <summary>Whether they are in the far end instead of the top edge.</summary>
    public bool PowerAtEnd { get; init; }
    /// <summary>Memory chips on the side of the chip.</summary>
    public int Chips { get; init; } = 8;
    /// <summary>Whether it has a plate on its back.</summary>
    public bool Plate { get; init; }
    /// <summary>Whether its fins can be seen from the front.</summary>
    public bool Window { get; init; }
    public CardFinish Finish { get; init; } = CardFinish.Black;
    /// <summary>The darker or brighter finished of two that are otherwise alike: black fins behind the window, a polished band, broad arms.</summary>
    public bool Trim { get; init; }
    /// <summary>How many bars cross the face of a crossed frame.</summary>
    public int Arms { get; init; } = 2;
    /// <summary>Whether the chip's maker sold a card of its own. Where it did not, the measures are those of a usual one.</summary>
    public bool Own { get; init; } = true;
}

/// <summary>
/// The desktop cards the program can draw: NVIDIA's from the GTX 600 to the RTX 50, model by model after the
/// reference card of each, and one for every generation of AMD's.
/// </summary>
public static class CardCatalogue
{
    private const string G6 = "GTX 600", G7 = "GTX 700", G9 = "GTX 900", G10 = "GTX 10", G16 = "GTX 16", R20 = "RTX 20", R30 = "RTX 30", R40 = "RTX 40", R50 = "RTX 50",
        Amd = "Radeon", Other = "Other";

    public static readonly CardModel Unknown = new("card", "Ordinary", Other, CardDesign.Open, 240) { Fans = 2, Power = [8], Plate = true, Own = false };
    public static readonly CardModel Laptop = new("laptop", "Laptop", Other, CardDesign.Laptop, 200) { Own = false };
    public static readonly CardModel Integrated = new("integrated", "In the processor", Other, CardDesign.Integrated, 0) { Own = false };
    public static readonly CardModel Workstation = new("workstation", "Workstation", Other, CardDesign.Plain, 267) { Power = [8], Plate = true };

    public static readonly IReadOnlyList<CardModel> All =
    [
        new("640", "GT 640", G6, CardDesign.Small, 154) { Slots = 1, Fan = 60, Own = false },
        new("650", "650", G6, CardDesign.Small, 145) { Fan = 80, Power = [6], Chips = 4 },
        new("650ti", "650 Ti", G6, CardDesign.Small, 145) { Window = true, Fan = 88, Power = [6], Chips = 4 },
        new("650tiboost", "650 Ti Boost", G6, CardDesign.Moulded, 241) { Board = 173, Power = [6] },
        new("660", "660", G6, CardDesign.Moulded, 241) { Board = 173, Power = [6] },
        new("660ti", "660 Ti", G6, CardDesign.Moulded, 241) { Board = 173, Power = [6, 6], Chips = 8 },
        new("670", "670", G6, CardDesign.Moulded, 241) { Board = 173, Power = [6, 6] },
        new("680", "680", G6, CardDesign.Moulded, 254) { Power = [6, 6], Trim = true },
        new("690", "690", G6, CardDesign.Centre, 279) { Chips = 12, Power = [8, 8], Window = true, Finish = CardFinish.Silver },

        new("710", "GT 710", G7, CardDesign.Small, 145) { Own = false, Slots = 1, Fan = 50, Height = 69, Chips = 4 },
        new("750", "750", G7, CardDesign.Small, 145) { Window = true, Fan = 66, Chips = 4 },
        new("750ti", "750 Ti", G7, CardDesign.Small, 145) { Window = true, Fan = 76, Chips = 4 },
        new("760", "760", G7, CardDesign.Moulded, 241) { Board = 173, Power = [6, 6] },
        new("770", "770", G7, CardDesign.Cast, 267) { Window = true, Power = [8, 6], Finish = CardFinish.Silver },
        new("780", "780", G7, CardDesign.Cast, 267) { Window = true, Power = [8, 6], Chips = 12, Finish = CardFinish.Silver },
        new("780ti", "780 Ti", G7, CardDesign.Cast, 267) { Window = true, Trim = true, Power = [8, 6], Chips = 12, Finish = CardFinish.Silver },
        new("titan", "Titan", G7, CardDesign.Cast, 267) { Window = true, Power = [8, 6], Chips = 12, Finish = CardFinish.Silver },
        new("titanblack", "Titan Black", G7, CardDesign.Cast, 267) { Window = true, Trim = true, Power = [8, 6], Chips = 12, Finish = CardFinish.Silver },
        new("titanz", "Titan Z", G7, CardDesign.Centre, 267) { Slots = 3, Power = [8, 8], Plate = true, Window = true, Chips = 12, Finish = CardFinish.Silver },

        new("950", "950", G9, CardDesign.Open, 202) { Fans = 2, Power = [6], Chips = 4, Own = false },
        new("960", "960", G9, CardDesign.Open, 241) { Fans = 2, Power = [6], Chips = 4, Plate = true, Own = false },
        new("970", "970", G9, CardDesign.Cast, 267) { Window = true, Power = [6, 6], Finish = CardFinish.Silver },
        new("980", "980", G9, CardDesign.Cast, 267) { Window = true, Trim = true, Power = [6, 6], Plate = true, Finish = CardFinish.Silver },
        new("980ti", "980 Ti", G9, CardDesign.Cast, 267) { Window = true, Trim = true, Power = [8, 6], Chips = 12, Finish = CardFinish.Silver },
        new("titanxm", "Titan X (900)", G9, CardDesign.Cast, 267) { Window = true, Power = [8, 6], Chips = 12 },

        new("1030", "GT 1030", G10, CardDesign.Small, 145) { Own = false, Slots = 1, Fan = 50, Height = 69, Chips = 2 },
        new("1050", "1050", G10, CardDesign.Small, 145) { Own = false, Fan = 80, Chips = 4 },
        new("1050ti", "1050 Ti", G10, CardDesign.Small, 145) { Own = false, Fan = 88, Chips = 4 },
        new("1060", "1060", G10, CardDesign.Faceted, 250) { Board = 175, Power = [6], PowerAtEnd = true, Chips = 6, Plate = true, Finish = CardFinish.Steel },
        new("1070", "1070", G10, CardDesign.Faceted, 267) { Window = true, Power = [8], Plate = true, Finish = CardFinish.Silver },
        new("1070ti", "1070 Ti", G10, CardDesign.Faceted, 267) { Window = true, Power = [8], Plate = true, Finish = CardFinish.Silver },
        new("1080", "1080", G10, CardDesign.Faceted, 267) { Window = true, Power = [8], Plate = true, Finish = CardFinish.Silver },
        new("1080ti", "1080 Ti", G10, CardDesign.Faceted, 267) { Window = true, Power = [8, 6], Plate = true, Chips = 11, Finish = CardFinish.Silver },
        new("titanx", "Titan X (10)", G10, CardDesign.Faceted, 267) { Window = true, Power = [8, 6], Plate = true, Chips = 12 },
        new("titanxp", "Titan Xp", G10, CardDesign.Faceted, 267) { Window = true, Power = [8, 6], Plate = true, Chips = 12 },

        new("1630", "1630", G16, CardDesign.Open, 145) { Power = [6], Chips = 2, Own = false },
        new("1650", "1650", G16, CardDesign.Open, 150) { Chips = 4, Own = false },
        new("1650super", "1650 Super", G16, CardDesign.Open, 172) { Power = [6], Chips = 4, Own = false },
        new("1660", "1660", G16, CardDesign.Open, 205) { Fans = 2, Power = [8], Chips = 6, Own = false },
        new("1660super", "1660 Super", G16, CardDesign.Open, 225) { Fans = 2, Power = [8], Chips = 6, Plate = true, Own = false },
        new("1660ti", "1660 Ti", G16, CardDesign.Open, 190) { Slots = 2.75, Power = [8], Chips = 6, Own = false },

        new("2060", "2060", R20, CardDesign.Framed, 229) { Fans = 2, Power = [8], PowerAtEnd = true, Plate = true, Chips = 6, Finish = CardFinish.Silver },
        new("2060super", "2060 Super", R20, CardDesign.Framed, 229) { Fans = 2, Power = [8], PowerAtEnd = true, Plate = true, Trim = true, Finish = CardFinish.Silver },
        new("2070", "2070", R20, CardDesign.Framed, 229) { Fans = 2, Power = [8], PowerAtEnd = true, Plate = true, Finish = CardFinish.Silver },
        new("2070super", "2070 Super", R20, CardDesign.Framed, 267) { Fans = 2, Power = [8, 6], Plate = true, Trim = true, Finish = CardFinish.Silver },
        new("2080", "2080", R20, CardDesign.Framed, 267) { Fans = 2, Power = [8, 6], Plate = true, Finish = CardFinish.Silver },
        new("2080super", "2080 Super", R20, CardDesign.Framed, 267) { Fans = 2, Power = [8, 6], Plate = true, Trim = true, Finish = CardFinish.Silver },
        new("2080ti", "2080 Ti", R20, CardDesign.Framed, 267) { Fans = 2, Power = [8, 8], Plate = true, Chips = 11, Finish = CardFinish.Silver },
        new("titanrtx", "Titan RTX", R20, CardDesign.Framed, 267) { Fans = 2, Power = [8, 8], Plate = true, Chips = 12, Finish = CardFinish.Gold },

        new("3050", "3050", R30, CardDesign.Open, 200) { Fans = 2, Power = [8], Chips = 4, Plate = true, Own = false },
        new("3060", "3060", R30, CardDesign.Open, 242) { Fans = 2, Power = [8], Chips = 6, Plate = true, Own = false },
        new("3060ti", "3060 Ti", R30, CardDesign.Waisted, 242) { Fans = 2, Board = 170, Power = [12], Plate = true, Finish = CardFinish.Silver },
        new("3070", "3070", R30, CardDesign.Waisted, 242) { Fans = 2, Board = 170, Power = [12], Plate = true, Finish = CardFinish.Grey },
        new("3070ti", "3070 Ti", R30, CardDesign.Crossed, 267) { Fans = 2, Arms = 1, Fan = 88, Board = 190, Power = [12], Plate = true, Finish = CardFinish.Steel },
        new("3080", "3080", R30, CardDesign.Crossed, 285) { Fans = 2, Fan = 90, Board = 200, Power = [12], Plate = true, Chips = 10, Finish = CardFinish.Steel },
        new("3080ti", "3080 Ti", R30, CardDesign.Crossed, 285) { Fans = 2, Fan = 90, Board = 200, Power = [12], Plate = true, Chips = 12, Finish = CardFinish.Steel },
        new("3090", "3090", R30, CardDesign.Crossed, 313) { Fans = 2, Fan = 110, Height = 138, Slots = 3, Board = 200, Power = [12], Plate = true, Chips = 12, Finish = CardFinish.Steel },
        new("3090ti", "3090 Ti", R30, CardDesign.Crossed, 313) { Fans = 2, Fan = 110, Height = 138, Slots = 3, Board = 200, Power = [16], Plate = true, Chips = 12, Finish = CardFinish.Silver },

        new("4060", "4060", R40, CardDesign.Open, 240) { Fans = 2, Power = [8], Chips = 4, Plate = true, Own = false },
        new("4060ti", "4060 Ti", R40, CardDesign.Crossed, 244) { Fans = 2, Fan = 88, Board = 170, Power = [16], Plate = true, Chips = 4, Finish = CardFinish.Silver },
        new("4070", "4070", R40, CardDesign.Crossed, 244) { Fans = 2, Fan = 88, Board = 175, Power = [16], Plate = true, Chips = 6, Finish = CardFinish.Steel },
        new("4070super", "4070 Super", R40, CardDesign.Crossed, 244) { Fans = 2, Fan = 88, Board = 175, Power = [16], Plate = true, Chips = 6 },
        new("4070ti", "4070 Ti", R40, CardDesign.Open, 305) { Fans = 3, Slots = 3, Power = [16], Plate = true, Chips = 6, Own = false },
        new("4070tisuper", "4070 Ti Super", R40, CardDesign.Open, 305) { Fans = 3, Slots = 3, Power = [16], Plate = true, Chips = 8, Own = false },
        new("4080", "4080", R40, CardDesign.Crossed, 304) { Fans = 2, Fan = 115, Height = 137, Slots = 3, Board = 200, Power = [16], Plate = true, Trim = true, Finish = CardFinish.Steel },
        new("4080super", "4080 Super", R40, CardDesign.Crossed, 304) { Fans = 2, Fan = 115, Height = 137, Slots = 3, Board = 200, Power = [16], Plate = true, Trim = true },
        new("4090", "4090", R40, CardDesign.Crossed, 304) { Fans = 2, Fan = 116, Height = 137, Slots = 3, Board = 200, Power = [16], Plate = true, Trim = true, Chips = 12, Finish = CardFinish.Steel },

        new("5050", "5050", R50, CardDesign.Open, 200) { Fans = 2, Power = [8], Chips = 4, Plate = true, Own = false },
        new("5060", "5060", R50, CardDesign.Open, 240) { Fans = 2, Power = [8], Chips = 4, Plate = true, Own = false },
        new("5060ti", "5060 Ti", R50, CardDesign.Open, 250) { Fans = 2, Power = [8], Chips = 4, Plate = true, Own = false },
        new("5070", "5070", R50, CardDesign.Through, 242) { Fans = 2, Board = 160, Power = [16], Plate = true, Chips = 6 },
        new("5070ti", "5070 Ti", R50, CardDesign.Open, 305) { Fans = 3, Slots = 2.5, Power = [16], Plate = true, Own = false },
        new("5080", "5080", R50, CardDesign.Through, 304) { Fans = 2, Height = 137, Power = [16], Plate = true, Finish = CardFinish.Grey },
        new("5090", "5090", R50, CardDesign.Through, 304) { Fans = 2, Height = 137, Power = [16], Plate = true, Chips = 16 },

        new("hd7000", "HD 7000", Amd, CardDesign.Striped, 275) { Power = [8, 6], Chips = 12 },
        new("r9200", "R9 200", Amd, CardDesign.Chiselled, 275) { Chips = 16, Power = [8, 6] },
        new("r9300", "R9 Fury", Amd, CardDesign.Open, 152) { Fans = 1, Fan = 92, Power = [8], PowerAtEnd = true, Chips = 4 },
        new("rx400", "RX 400/500", Amd, CardDesign.Dimpled, 241) { Board = 180, Power = [6] },
        new("vega", "Vega", Amd, CardDesign.Dimpled, 279) { Power = [8, 8], Plate = true, Chips = 2 },
        new("rx5000", "RX 5000", Amd, CardDesign.Grooved, 267) { Power = [8, 6], Plate = true, Finish = CardFinish.Grey },
        new("rx6000", "RX 6000", Amd, CardDesign.Banded, 267) { Height = 120, Fans = 3, Slots = 2.5, Power = [8, 8], Plate = true },
        new("rx7000", "RX 7000", Amd, CardDesign.Finned, 287) { Height = 135, Fans = 3, Slots = 2.5, Power = [8, 8], Plate = true, Chips = 12 },
        new("rx9000", "RX 9000", Amd, CardDesign.Open, 320) { Fans = 3, Slots = 3, Height = 120, Power = [8, 8], Plate = true, Own = false },
        new("arc", "Arc", Other, CardDesign.Quiet, 270) { Fans = 2, Power = [8, 6], Plate = true },
        Workstation, Laptop, Integrated, Unknown,
    ];

    /// <summary>The series there are, in the order of the catalogue.</summary>
    public static readonly IReadOnlyList<string> Series = [.. All.Select(m => m.Series).Distinct()];

    private static readonly Dictionary<string, CardModel> ById = All.ToDictionary(m => m.Id, StringComparer.OrdinalIgnoreCase);

    public static CardModel? Get(string id) => ById.GetValueOrDefault(id);

    /// <summary>The model to begin with when a series is picked: the one that stands where the present one does in its own.</summary>
    public static CardModel In(string series, CardModel like)
    {
        var models = All.Where(m => m.Series == series).ToList();
        if (models.Count == 0) return like;
        int tier = char.IsDigit(like.Id[0]) ? NumberOf(like) % 100 : 80;
        return models.FirstOrDefault(m => char.IsDigit(m.Id[0]) && NumberOf(m) % 100 == tier) ?? (models.Contains(Unknown) ? Unknown : models.Last());
    }

    /// <summary>The same card under another cooler: one, two or three open fans, on a card long enough for them.</summary>
    public static CardModel WithFans(CardModel model, int fans) => model.Design is CardDesign.Laptop or CardDesign.Integrated ? model : model with
    {
        Design = CardDesign.Open, Fans = fans, Plate = model.Plate || fans > 1, PowerAtEnd = false, Board = 0, Finish = CardFinish.Black, Own = false, Height = 111,
        Length = fans switch { 1 => Math.Min(model.Length, 175), 2 => Math.Clamp(model.Length, 200, 270), _ => Math.Max(model.Length, 285) },
        Slots = Math.Max(2, model.Slots),
    };

    private static bool Has(string name, string pattern) => Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The model an adapter's name stands for; the nearest of its series when that one is not in the catalogue.</summary>
    public static CardModel Find(string name) => Find(name, out _);

    /// <param name="exact">Whether it is that very model. A card that stands for its whole generation is not.</param>
    public static CardModel Find(string name, out bool exact)
    {
        exact = false;
        // In a processor: named for no model ("Radeon Graphics", "Intel Graphics"), or with the number of one that only
        // comes in processors ("Radeon 780M Graphics"). A card can be called Graphics too: "Radeon RX 480 Graphics".
        if (Has(name, @"\b(UHD|HD|Iris)\b.*Graphics|\bIris\b|\bIntel Graphics\b|Radeon( (RX )?Vega( \d{1,2})?( Mobile)?| R\d| \d{3}M| \d{4}S)? Graphics|Radeon \d{3}M\b|\bHD \d{4}[DG]\b|\bArc( \d{3}[TV]| B3\d0)?( GPU| Graphics|$)")) return Integrated;
        if (Has(name, @"\bLaptop\b|Max-Q|\bMobile\b|\b(GeForce|GTX?|RTX|MX|RX|HD|R[579]|Arc|Pro|Quadro)\b.*\b([A-Z]?\d{3,4})(M|MX|S Mobile)\b|\bMX ?\d{3}\b|\bRX \d{4}(M|S)\b|\bR[579] M\d{3}")) return Laptop;
        if (Has(name, @"Quadro|Tesla|FirePro|Radeon Pro|\bRTX (PRO|A?\d{4} (Ada|SFF)|A\d{4}|[456]000\b)|\bT\d{3,4}\b|Arc Pro")) return Workstation;
        // Two cards were sold as the Titan X. The older one is a GeForce to its driver, the later one is not.
        if (Has(name, @"\bTITAN\b"))
        {
            exact = true;
            return ById[Has(name, "RTX") ? "titanrtx" : Has(name, @"TITAN (Xp|V)\b") ? "titanxp" : Has(name, @"TITAN X\b") ? Has(name, "GTX") && !Has(name, "Pascal") ? "titanxm" : "titanx"
                : Has(name, "Black") ? "titanblack" : Has(name, @"TITAN Z\b") ? "titanz" : "titan"];
        }

        var match = Regex.Match(name, @"\b(\d{3,4}) ?(Ti)?( ?SUPER)?( BOOST)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        int number = match.Success ? int.Parse(match.Groups[1].Value) : 0;
        if (Has(name, @"\b(GTX?|RTX|GeForce|NVIDIA)\b"))
        {
            // Four digits without an X in front are from before the three-digit ones: a GeForce 9800 is not nearly a 5090.
            if (number < 200 || number >= 6000 && !Has(name, "RTX")) return Unknown;
            if (number < 600) number = Math.Max(640, 600 + number % 100); // older than the catalogue: its place in the first series there is
            string suffix = (match.Groups[2].Success ? "ti" : "") + (match.Groups[3].Success ? "super" : "") + (match.Groups[4].Success ? "boost" : "");
            if (ById.TryGetValue(number + suffix, out var same))
            {
                exact = same.Id == match.Groups[1].Value + suffix; // and not a place given to an older one
                return same;
            }
            // The nearest by number, and of those the one that shares the most of what follows it.
            return All.Where(m => char.IsDigit(m.Id[0])).OrderBy(m => Math.Abs(NumberOf(m) - number)).ThenBy(m => m.Id == NumberOf(m) + suffix[..Math.Min(2, suffix.Length)] ? 0 : 1).First();
        }
        if (Has(name, @"\bArc\b")) return ById["arc"];
        if (!Has(name, @"Radeon|\b(RX|AMD|R[579])\b")) return Unknown;
        if (Has(name, @"Vega|Radeon VII\b")) return ById["vega"];
        if (Has(name, @"Fury|Nano")) return ById["r9300"];
        if (Has(name, @"\bHD\b")) return ById["hd7000"];
        return ById[number switch { >= 9000 => "rx9000", >= 7000 => "rx7000", >= 6000 => "rx6000", >= 5000 => "rx5000", >= 400 => "rx400", >= 300 => "r9300", >= 200 => "r9200", _ => "card" }];
    }

    private static int NumberOf(CardModel model) => int.Parse(new string([.. model.Id.TakeWhile(char.IsDigit)]));
}
