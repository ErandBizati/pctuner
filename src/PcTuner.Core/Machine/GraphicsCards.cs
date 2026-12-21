using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace PcTuner.Core.Machine;

/// <summary>One graphics adapter Windows is using.</summary>
/// <param name="Name">As its driver names it.</param>
/// <param name="Maker">Who built the board, or "" when the number it carries is not one known here.</param>
/// <param name="Model">What such a card is built like, after the one its chip's maker designed.</param>
public sealed record GraphicsCard(string Name, string Maker, CardModel Model);

/// <summary>
/// Finds the graphics adapters and works out what they are likely to look like.
///
/// Windows knows the chip's name and, from the card's PCI address, who built the board. It does not know the
/// cooler. So a card is drawn as the one its chip's maker designed for that model, and the user can give it the
/// fans it really has. It is used for the drawing and for nothing else.
/// </summary>
public static partial class GraphicsCards
{
    // Subsystem vendor numbers, from the public PCI ID list (pci-ids.ucw.cz).
    private static readonly Dictionary<string, string> Makers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["10DE"] = "NVIDIA", ["1002"] = "AMD", ["8086"] = "Intel",
        ["1043"] = "ASUS", ["1458"] = "Gigabyte", ["1462"] = "MSI", ["3842"] = "EVGA", ["19DA"] = "ZOTAC", ["196E"] = "PNY",
        ["1569"] = "Palit", ["10B0"] = "Gainward", ["1B4C"] = "GALAX", ["7377"] = "Colorful", ["1771"] = "Inno3D",
        ["174B"] = "Sapphire", ["1DA2"] = "Sapphire", ["148C"] = "PowerColor", ["1682"] = "XFX", ["1EAE"] = "XFX", ["1849"] = "ASRock", ["1ED3"] = "Yeston",
        ["1028"] = "Dell", ["103C"] = "HP", ["17AA"] = "Lenovo", ["1025"] = "Acer",
    };

    /// <summary>The adapters in use: cards before graphics in a processor, and those known by name before those that are not. Empty when Windows does not say; never throws.</summary>
    public static IReadOnlyList<GraphicsCard> Read()
    {
        var found = new List<(string Name, string Id)>();
        try
        {
            for (uint i = 0; i < 64; i++)
            {
                var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(null, i, ref device, 0)) break;
                // One line for every output of an adapter, so each comes several times.
                found.Add((device.Description ?? "", device.Id ?? ""));
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("the graphics adapters could not be listed: " + e.Message);
        }
        return From(found);
    }

    /// <summary>The same from a list of names and addresses. What is not on the PCI bus, such as a virtual display, is left out.</summary>
    public static IReadOnlyList<GraphicsCard> From(IEnumerable<(string Name, string Id)> devices) =>
        [.. devices.Where(d => d.Id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)).DistinctBy(d => (d.Name, d.Id.ToUpperInvariant()))
            .Select(d => Describe(d.Name, d.Id)).OrderBy(c => c.Model.Design == CardDesign.Integrated ? 2 : c.Model == CardCatalogue.Unknown ? 1 : 0)];

    /// <summary>What an adapter is, from its name and its PCI address ("PCI\VEN_10DE&amp;DEV_1E84&amp;SUBSYS_32773842&amp;REV_A1").</summary>
    public static GraphicsCard Describe(string name, string id)
    {
        // The subsystem is eight digits: the board's own number, then its maker's.
        string maker = Subsystem().Match(id) is { Success: true } m && Makers.TryGetValue(m.Groups[1].Value, out string? known) ? known : "";
        string clean = Spaces().Replace(Marks().Replace(name, ""), " ").Trim();
        return new GraphicsCard(clean, maker, CardCatalogue.Find(clean));
    }

    [GeneratedRegex(@"SUBSYS_[0-9A-F]{4}([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex Subsystem();

    [GeneratedRegex(@"\((R|TM|C)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Marks();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Output;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Description;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string? Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplayDevicesW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice found, uint flags);
}
