using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PcTuner.Core.Machine;

/// <summary>How a processor meets the board.</summary>
public enum Contacts
{
    /// <summary>Pins under the processor, holes in the socket.</summary>
    Pins,
    /// <summary>Flat pads under the processor, springs in the socket, a frame that presses the two together.</summary>
    Pads,
    /// <summary>Soldered to the board: no socket.</summary>
    Balls,
}

/// <summary>The shape of the metal lid.</summary>
public enum LidShape
{
    /// <summary>A plain plate with round corners, nearly as large as the package.</summary>
    Plain,
    /// <summary>A raised plate with a lower edge at two sides, which the socket's frame presses on.</summary>
    Eared,
    /// <summary>Eight legs, with the small parts of the package open to the air between them.</summary>
    Legged,
    /// <summary>A large plate in two steps.</summary>
    Wide,
    /// <summary>None: the cooler sits on the silicon.</summary>
    Bare,
}

/// <summary>How the silicon under the lid is divided.</summary>
public enum Silicon
{
    /// <summary>One die.</summary>
    Single,
    /// <summary>One or two dies of cores beside a larger one for memory and connections.</summary>
    Chiplets,
    /// <summary>Dies of cores at both sides of a large one in the middle.</summary>
    Ring,
    /// <summary>Several equal dies, each with its own cores and memory.</summary>
    Quarters,
    /// <summary>Tiles edge to edge on a common base, one of them with the cores.</summary>
    Tiles,
}

/// <summary>One kind of processor: everything the drawing needs, in real measures.</summary>
/// <param name="Id">Short name, e.g. "am4".</param>
/// <param name="Name">What it is called in text.</param>
/// <param name="Socket">The socket, or "" when it is soldered or not known.</param>
/// <param name="Width">Millimetres, across the board.</param>
/// <param name="Depth">Millimetres, along the memory slots.</param>
public sealed record ProcessorModel(string Id, string Name, string Socket, double Width, double Depth, Contacts Contacts, LidShape Lid, Silicon Silicon)
{
    /// <summary>Groups of cores with a cache of their own in one die, which is how the dies are counted.</summary>
    public int Groups { get; init; } = 1;

    /// <summary>The memory slots stand at both sides of the socket.</summary>
    public bool BothSides { get; init; }
}

/// <summary>The processor of this PC.</summary>
/// <param name="Name">As Windows gives it.</param>
/// <param name="Threads">The place of every thread; empty when not known.</param>
public sealed record Processor(string Name, ProcessorModel Model, IReadOnlyList<ThreadPlace> Threads)
{
    /// <summary>Asks Windows. Never throws: what cannot be read is left open.</summary>
    public static Processor Read()
    {
        string name = "";
        IReadOnlyList<ThreadPlace> threads = [];
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            name = (key?.GetValue("ProcessorNameString") as string ?? "").Trim();
            threads = Native.MachineNative.ReadThreadPlaces();
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("the processor could not be read for the drawing: " + e.Message);
        }
        return new Processor(name, ProcessorCatalogue.Find(name), threads);
    }

    /// <summary>The dies that carry cores: for every thread, which of them it is on, and how many there are.</summary>
    /// <param name="threads">How many threads there are readings for.</param>
    public (IReadOnlyList<ThreadPlace> Places, int Dies) Dies(int threads)
    {
        bool several = Model.Silicon is Silicon.Chiplets or Silicon.Ring or Silicon.Quarters;
        var places = Threads.Count == threads ? Threads : ThreadPlace.Guess(threads, several ? 16 / Model.Groups : int.MaxValue);
        if (!several || places.Count == 0) return (places, 1);
        int most = Model.Silicon switch { Silicon.Chiplets => 2, Silicon.Quarters => 4, _ => 12 };
        // A die holds one or two caches. An odd one out has a die to itself.
        int dies = Math.Clamp((places.Max(p => p.Group) + Model.Groups) / Model.Groups, 1, most);
        return ([.. places.Select(p => p with { Group = Math.Min(p.Group / Model.Groups, dies - 1) })], dies);
    }
}

/// <summary>
/// What the processors of the last fifteen years are built like, and which of them a name stands for.
///
/// Processors of one socket look alike from outside but for the lettering on the lid, which is drawn from the
/// name itself. What differs inside, how many dies there are and which cores are on them, comes from Windows' own
/// list of cores and caches where it has one, so it is this very processor's.
///
/// The sizes of AM4, AM5, TR4 and its kin, LGA1151, 1700 and 1851 are published ones; those of the older sockets
/// and of the laptop chips are from memory, near enough to draw from and no more.
/// </summary>
public static class ProcessorCatalogue
{
    public static readonly ProcessorModel Unknown = new("processor", "Processor", "", 40, 40, Contacts.Pads, LidShape.Plain, Silicon.Single);

    public static readonly IReadOnlyList<ProcessorModel> All =
    [
        new("am3", "AMD, AM3 or FM2", "AM3/FM2", 40, 40, Contacts.Pins, LidShape.Plain, Silicon.Single),
        new("am4mono", "Ryzen, AM4, one die", "AM4", 40, 40, Contacts.Pins, LidShape.Plain, Silicon.Single),
        new("am4zen2", "Ryzen 3000, AM4", "AM4", 40, 40, Contacts.Pins, LidShape.Plain, Silicon.Chiplets) { Groups = 2 },
        new("am4zen3", "Ryzen 5000, AM4", "AM4", 40, 40, Contacts.Pins, LidShape.Plain, Silicon.Chiplets),
        new("am5", "Ryzen, AM5", "AM5", 40, 40, Contacts.Pads, LidShape.Legged, Silicon.Chiplets),
        new("am5mono", "Ryzen 8000, AM5", "AM5", 40, 40, Contacts.Pads, LidShape.Legged, Silicon.Single),
        new("tr4", "Threadripper, TR4", "TR4", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Quarters) { Groups = 2, BothSides = true },
        new("strx4", "Threadripper 3000", "sTRX4/sWRX8", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Ring) { Groups = 2, BothSides = true },
        new("swrx8", "Threadripper PRO 5000, sWRX8", "sWRX8", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Ring) { BothSides = true },
        new("str5", "Threadripper, sTR5", "sTR5", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Ring) { BothSides = true },
        new("epyc1", "EPYC 7001", "SP3", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Quarters) { Groups = 2, BothSides = true },
        new("epyc2", "EPYC 7002", "SP3", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Ring) { Groups = 2, BothSides = true },
        new("epyc", "EPYC", "SP3/SP5", 58.5, 75.4, Contacts.Pads, LidShape.Wide, Silicon.Ring) { BothSides = true },

        new("lga775", "Intel, LGA775", "LGA775", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1156", "Core, 1st generation", "LGA1156", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1155", "Core, 2nd and 3rd generation", "LGA1155", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1150", "Core, 4th and 5th generation", "LGA1150", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1151", "Core, 6th to 9th generation", "LGA1151", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1200", "Core, 10th and 11th generation", "LGA1200", 37.5, 37.5, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1700", "Core, 12th to 14th generation", "LGA1700", 37.5, 45, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga1851", "Core Ultra 200S", "LGA1851", 37.5, 45, Contacts.Pads, LidShape.Eared, Silicon.Tiles),
        new("lga1366", "Core i7 900", "LGA1366", 42.5, 45, Contacts.Pads, LidShape.Eared, Silicon.Single),
        new("lga2011", "Core i7 Extreme, Xeon E5", "LGA2011", 45, 52.5, Contacts.Pads, LidShape.Wide, Silicon.Single) { BothSides = true },
        new("lga2066", "Core X, Xeon W", "LGA2066", 45, 52.5, Contacts.Pads, LidShape.Wide, Silicon.Single) { BothSides = true },
        new("xeon", "Xeon Scalable", "LGA3647/4189/4677", 56.5, 76, Contacts.Pads, LidShape.Wide, Silicon.Single) { BothSides = true },

        new("laptopamd", "Ryzen, laptop", "", 25, 35, Contacts.Balls, LidShape.Bare, Silicon.Single),
        new("laptopamdchiplets", "Ryzen HX, laptop", "", 40, 40, Contacts.Balls, LidShape.Bare, Silicon.Chiplets),
        new("laptopintel", "Core, laptop", "", 25, 45, Contacts.Balls, LidShape.Bare, Silicon.Single),
        new("laptoptiles", "Core Ultra, laptop", "", 25, 50, Contacts.Balls, LidShape.Bare, Silicon.Tiles),
        new("laptoparm", "Snapdragon", "", 35, 45, Contacts.Balls, LidShape.Bare, Silicon.Single),
        Unknown,
    ];

    private static readonly Dictionary<string, ProcessorModel> ById = All.ToDictionary(m => m.Id, StringComparer.Ordinal);

    public static ProcessorModel? Get(string id) => ById.GetValueOrDefault(id);

    private static bool Has(string name, string pattern) => Regex.IsMatch(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The kind of processor a name stands for.</summary>
    public static ProcessorModel Find(string name)
    {
        name = Plain(name);
        return ById[Has(name, "Snapdragon|Qualcomm") ? "laptoparm" : Has(name, @"\bAMD\b|Ryzen|Athlon|EPYC|Phenom|Threadripper") ? Amd(name)
            : Has(name, @"Intel|\bCore\b|Xeon|Pentium|Celeron") ? Intel(name) : "processor"];
    }

    /// <summary>The name without trade marks and filler: "Intel(R) Core(TM) i7 CPU 920 @ 2.67GHz" becomes "Intel Core i7 920".</summary>
    private static string Plain(string name)
    {
        const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        name = Regex.Replace(name, @"\((R|TM|C)\)", " ", Loose);
        name = Regex.Replace(name, @"\bCPU\b|@.*|^\s*\d+th Gen\b", " ", Loose);
        return Regex.Replace(Regex.Replace(name, @"\s+", " "), @" -(?=\d)", "-").Trim(); // "FX(tm)-8350"
    }

    /// <summary>What a processor has on its lid: the maker, or "" when not known, and the model.</summary>
    public static (string Maker, string Model) Lettering(string name)
    {
        const RegexOptions Loose = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        string plain = Plain(name), maker = plain.Split(' ')[0];
        bool known = maker is "AMD" or "Intel";
        string model = known ? plain[maker.Length..] : plain;
        model = Regex.Replace(model, @"\s*(\d+-Core.*|(Six|Quad|Eight|Dual|Twelve)-Core.*|\bProcessor\b.*|\b(with|w/) Radeon.*)", "", Loose).Trim();
        return (known ? maker : "", model.Length > 0 ? model : plain);
    }

    private static (int Number, string Digits, string Suffix) Model(string name, string pattern)
    {
        var m = Regex.Match(name, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return m.Success ? (int.Parse(m.Groups[1].Value), m.Groups[1].Value, m.Groups[2].Value.ToUpperInvariant()) : (0, "", "");
    }

    private static string Amd(string name)
    {
        if (Has(name, "Threadripper"))
            return Model(name, @"\b(\d{4})(WX|X)?\b").Number switch { >= 7000 => "str5", >= 5000 => "swrx8", >= 3000 => "strx4", _ => "tr4" };
        if (Has(name, "EPYC")) return Has(name, @"\b4\d{2}[45]P?X?\b") ? "am5"
            : Has(name, @"\b7\w{2}1P?\b") ? "epyc1" : Has(name, @"\b7\w{2}2P?\b") ? "epyc2" : "epyc";
        if (Has(name, @"Ryzen AI MAX")) return "laptopamdchiplets";
        if (Has(name, @"Ryzen AI|Ryzen Z\d|Ryzen [3579] (PRO )?\d{3}\b")) return "laptopamd";
        if (Has(name, "Ryzen"))
        {
            var (number, _, suffix) = Model(name, @"\b(\d{4})([A-Z][A-Z0-9]*)?\b");
            if (number == 0) return "processor";
            if (suffix.StartsWith("HX", StringComparison.Ordinal)) return number >= 8000 || number / 1000 == 7 && number % 100 is (40 or 45) ? "laptopamdchiplets" : "laptopamd";
            if (suffix is "U" or "H" or "HS" or "C") return "laptopamd";
            bool graphics = suffix is "G" or "GE" or "GT";
            return (number / 1000) switch
            {
                1 or 2 => "am4mono",
                3 => graphics ? "am4mono" : "am4zen2",
                4 => "am4mono",
                // Three of the 5000s without a G are the graphics chips with theirs switched off.
                5 => graphics || suffix.Length == 0 && number is 5100 or 5500 or 5700 ? "am4mono" : "am4zen3",
                8 => "am5mono",
                >= 7 => "am5",
                _ => "processor",
            };
        }
        if (Has(name, @"Athlon (Silver|Gold) (PRO )?\d{4}GE?\b")) return "am4mono";
        if (Has(name, @"Athlon (Silver|Gold)|\b\d{4}[UeC]\b")) return "laptopamd";
        // From the A-series of 2016 on, the desktop ones are AM4.
        if (Has(name, @"Athlon (PRO )?(2\d\dGE|3\d\dGE|3000G)|\bA\d+-9\d00E?\b|Athlon X4 9[4-7]0")) return "am4mono";
        if (Has(name, @"\b(A\d+|FX)-\d{4}[MP]\b|\bA[46]-5[0-2]00\b|\bE[12]?-\d{3,4}\b|\bA[4-9]-9\d{3}[A-Z]?\b|Turion|Mobile|\bN\d{3}\b")) return "laptopamd";
        return Has(name, @"FX|Phenom|Athlon|Sempron|\bA\d+-") ? "am3" : "processor";
    }

    private static string Intel(string name)
    {
        if (Has(name, @"\bUltra\b"))
        {
            var (number, _, suffix) = Model(name, @"\b(\d{3})([A-Z]{1,2})?\b");
            return number is >= 200 and < 300 && suffix is "" or "K" or "KF" or "F" or "T" ? "lga1851" : "laptoptiles";
        }
        if (Has(name, "Xeon"))
            // What is not recognised stays plain: there have been too many kinds to guess at one.
            return Has(name, @"\b(W|E|E3)-\d{4,5}M\b|\bD-\d{4}") ? "laptopintel"
                : Has(name, @"\bE5-|\bE7-") ? "lga2011"
                : Has(name, @"\bW-?2[1-2]\d{2}") ? "lga2066"
                : Has(name, @"\b(Gold|Silver|Platinum|Bronze|Max)\b|\bw[3579]-|\bW-?3\d{3}") ? "xeon"
                : Has(name, @"\bE-24\d{2}") ? "lga1700" : Has(name, @"\bXeon 6\d{3}[A-Z]") ? "xeon"
                : Has(name, @"\bW-?1[23]\d{2}|\bE-23\d{2}") ? "lga1200"
                : Has(name, @"\bE-2[12]\d{2}|\bE3-.*v[56]") ? "lga1151"
                : Has(name, @"\bE3-.*v[34]") ? "lga1150" : Has(name, @"\bE3-") ? "lga1155"
                : Has(name, @"\b[XL]34\d{2}\b") ? "lga1156"
                : Has(name, @"\b[XELW][35][56]\d{2}\b") ? "lga1366" : Has(name, @"\b[XEL]?3[0-3]\d{2}\b|\b[XEL]?5[1-4]\d{2}\b") ? "lga775" : "processor";

        // The first generation wrote the letter first: "i7 Q 720" is a laptop's, "i7 X 980" and "i7 K 875" are not.
        if (Has(name, @"\bi7 X ?9[6-9]\d\b")) return "lga1366";
        if (Has(name, @"\bi[57] K ?\d{3}\b")) return "lga1156";
        if (Has(name, @"\bi[357] [A-Z]{1,2} ?\d{3}\b|\bi[357]-(\dY\d{2}|L\d{2}G\d)\b|\bi[57]-8\d09G\b")) return "laptopintel";
        // Laptop names without an i: "Core 7 150U", "Core 5 210H".
        if (Has(name, @"\bCore [3579] \d{3}[A-Z]")) return "laptopintel";
        if (Regex.Match(name, @"\bi[3579][- ](\d{3,5})(G\d|[A-Z]{0,3}\d?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) is { Success: true } core)
        {
            string digits = core.Groups[1].Value, suffix = core.Groups[2].Value.ToUpperInvariant();
            int number = int.Parse(digits);
            // "i5-1135G7" and "i7-1260P": four digits that begin with the generation's two.
            if (digits.Length == 4 && number is >= 1000 and < 1500 || suffix.StartsWith('G') && suffix.Length == 2) return "laptopintel";
            if (Regex.IsMatch(suffix, "^(U|H|HK|HQ|HX|HF|P|Y|M|MQ|MX|QM|XM|EQ|LM|UM|UE|HE|HL)$")) return "laptopintel";
            if (digits.Length == 3) return number is >= 900 ? "lga1366" : "lga1156";
            int generation = number >= 10000 ? number / 1000 : number / 100 / 10;
            if (suffix is "X" or "XE" || number is 3820 or 4820 or 5820 or 5930 or 4930 or 3930 or 6800 or 6850 or 6900 && suffix is "K" or "" or "X")
                return generation is >= 3 and <= 6 ? "lga2011" : "lga2066";
            return generation switch { 2 or 3 => "lga1155", 4 or 5 => "lga1150", >= 6 and <= 9 => "lga1151", 10 or 11 => "lga1200", >= 12 and <= 14 => "lga1700", _ => "processor" };
        }
        if (Has(name, @"Core ?2|Pentium (D|4|Dual)|Core Duo") && !Has(name, @"\b[TLPSU][LPU]?\d{4}\b")) return "lga775";
        if (Has(name, @"\b(Pentium|Celeron) Gold|\b(Pentium|Celeron).*\bG\d{3,4}"))
        {
            var (number, digits, _) = Model(name, @"\bG(\d{3,4})(T|E|TE)?\b");
            return digits.Length == 3 || number is >= 1600 and < 1800 or >= 2000 and < 3000 ? "lga1155" : number is 0 ? "laptopintel" : number switch { 6900 or >= 7000 => "lga1700", 6950 or 6951 or 6960 => "lga1156", >= 5900 => "lga1200", >= 3900 => "lga1151", _ => "lga1150" };
        }
        return Has(name, @"\bN\d{2,4}\b|\bJ\d{4}\b|Celeron|Pentium|Atom|Core ?2|\bCore (M|m\d)|Intel.*Processor|Intel \d{4}U") ? "laptopintel" : "processor";
    }
}
