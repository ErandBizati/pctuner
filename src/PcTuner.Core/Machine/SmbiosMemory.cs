using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace PcTuner.Core.Machine;

/// <summary>
/// Reads the memory slots out of the firmware's SMBIOS tables (the "Memory Device" records, type 17). This is
/// the same data Windows shows as Win32_PhysicalMemory, read without WMI. It says what each module is rated
/// for and what it is running at; it does not say whether a faster profile (XMP, EXPO) exists, because that
/// lives on the module itself and needs a driver to read.
/// </summary>
public static class SmbiosMemory
{
    private const int MemoryArray = 16, MemoryDevice = 17, EndOfTable = 127;

    /// <param name="raw">What GetSystemFirmwareTable('RSMB') returns: an 8-byte header, then the tables.</param>
    /// <returns>The populated modules, and how many slots the firmware lists in all.</returns>
    public static (List<MemoryModule> Modules, int Slots) Parse(ReadOnlySpan<byte> raw)
    {
        var slots = ParseSlots(raw);
        return ([.. slots.Where(s => s.SizeBytes > 0)], slots.Count);
    }

    /// <summary>Every slot in the order the firmware lists them, an empty one with a size of 0.</summary>
    public static List<MemoryModule> ParseSlots(ReadOnlySpan<byte> raw)
    {
        var found = new List<(MemoryModule Module, int Array)>();
        var others = new HashSet<int>(); // arrays that say they are not the PC's main memory: video, flash, non-volatile, cache
        if (raw.Length < 8) return [];

        int end = Math.Min(raw.Length, 8 + BinaryPrimitives.ReadInt32LittleEndian(raw[4..]));
        for (int at = 8; at + 4 <= end;)
        {
            int type = raw[at], length = raw[at + 1];
            if (length < 4 || at + length > end) break;

            // The strings follow the fixed part, each ending in a zero, the set ending in a second zero.
            int strings = at + length, next = strings;
            while (next + 1 < end && (raw[next] != 0 || raw[next + 1] != 0)) next++;
            next += 2;

            if (type == MemoryArray && length >= 6 && raw[at + 5] is >= 4 and <= 7) others.Add(BinaryPrimitives.ReadUInt16LittleEndian(raw[(at + 2)..]));
            if (type == MemoryDevice && ReadSlot(raw.Slice(at, length), raw[strings..Math.Min(next, end)]) is { } slot)
                found.Add((slot, BinaryPrimitives.ReadUInt16LittleEndian(raw[(at + 4)..])));
            if (type == EndOfTable) break;
            at = next;
        }
        return [.. found.Where(f => !others.Contains(f.Array)).Select(f => f.Module)];
    }

    /// <summary>
    /// The slots in the order they stand on an ordinary board, outwards from the processor: A1, A2, B1, B2.
    /// That is nearly always the order of the firmware's list as well. Where every name says its channel and its
    /// place in it, the names decide; where one does not, or two say the same, the list does.
    /// </summary>
    public static IReadOnlyList<MemoryModule> Outwards(IReadOnlyList<MemoryModule> slots)
    {
        var places = slots.Select(s => Place(s.Slot)).ToList();
        return places.Contains(null) || places.Distinct().Count() < places.Count ? slots
            : [.. slots.Zip(places).OrderBy(p => p.Second!.Value).Select(p => p.First)];
    }

    /// <summary>Which controller, channel and slot a name stands for ("P0 CHANNEL A DIMM 1", "Controller1-ChannelB-DIMM0", "DIMM_A2").</summary>
    private static (int Controller, int Channel, int Slot)? Place(string name)
    {
        const RegexOptions Plain = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        var controller = Regex.Match(name, @"Controller ?(\d)", Plain);
        int unit = controller.Success ? int.Parse(controller.Groups[1].Value) : 0;
        var apart = Regex.Match(name, @"CHANNEL[ _-]?([A-H])\b.*DIMM[ _-]?(\d)\b", Plain);
        if (!apart.Success) apart = Regex.Match(name, @"CHANNEL([A-H])[ _-]DIMM[ _-]?(\d)\b", Plain);
        if (!apart.Success) apart = Regex.Match(name, @"DIMM[ _-]?([A-H])[ _-]?(\d)\b", Plain);
        return apart.Success ? (unit, char.ToUpperInvariant(apart.Groups[1].Value[0]), int.Parse(apart.Groups[2].Value)) : null;
    }

    private static MemoryModule? ReadSlot(ReadOnlySpan<byte> record, ReadOnlySpan<byte> strings)
    {
        if (record.Length < 0x17) return null;

        // Size: 0 is an empty slot and 0xFFFF unknown; 0x7FFF means the real size is in the extended field;
        // otherwise megabytes, or kilobytes when the top bit is set.
        int size = BinaryPrimitives.ReadUInt16LittleEndian(record[0x0C..]);
        long bytes = size is 0 or 0xFFFF ? 0 : size == 0x7FFF && record.Length >= 0x20
            ? (BinaryPrimitives.ReadUInt32LittleEndian(record[0x1C..]) & 0x7FFFFFFFL) << 20
            : (size & 0x8000) != 0 ? (size & 0x7FFFL) << 10 : (long)size << 20;

        // Firmware repeats locator names ("DIMM 0" in two banks), so a slot needs both to be told apart.
        string locator = Text(strings, record[0x10]), bank = Text(strings, record[0x11]);
        string slot = bank.Length > 0 && locator.Length > 0 ? $"{bank} {locator}" : bank + locator;

        return new MemoryModule(
            slot, bytes,
            RatedMhz: Speed(record, 0x15, 0x54),
            ConfiguredMhz: Speed(record, 0x20, 0x58),
            Type: record[0x12] switch { 0x18 => "DDR3", 0x1A => "DDR4", 0x22 => "DDR5", 0x1B or 0x1D => "LPDDR", 0x1E => "LPDDR4", 0x23 => "LPDDR5", _ => "" },
            Form: record[0x0E] switch { 0x09 => "DIMM", 0x0D => "SODIMM", 0x05 or 0x0B or 0x10 => "Soldered", _ => "" });
    }

    /// <summary>A speed field: 0 when absent or unknown, and 0xFFFF pointing at a wider field added later.</summary>
    private static int Speed(ReadOnlySpan<byte> record, int offset, int extendedOffset)
    {
        if (record.Length < offset + 2) return 0;
        int speed = BinaryPrimitives.ReadUInt16LittleEndian(record[offset..]);
        if (speed != 0xFFFF) return speed;
        return record.Length >= extendedOffset + 4 ? (int)(BinaryPrimitives.ReadUInt32LittleEndian(record[extendedOffset..]) & 0x7FFFFFFF) : 0;
    }

    private static string Text(ReadOnlySpan<byte> strings, int index)
    {
        if (index == 0) return "";
        for (int i = 1; strings.Length > 0; i++)
        {
            int end = strings.IndexOf((byte)0);
            if (end < 0) end = strings.Length;
            if (i == index) return Encoding.ASCII.GetString(strings[..end]).Trim();
            if (end + 1 > strings.Length) break;
            strings = strings[(end + 1)..];
        }
        return "";
    }
}
