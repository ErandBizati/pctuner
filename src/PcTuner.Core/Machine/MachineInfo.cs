using System.Globalization;

namespace PcTuner.Core.Machine;

// How the PC is set up: facts that change rarely, read without administrator rights and without changing
// anything. Wire types: fields are only ever added.

public enum FactState
{
    /// <summary>As it should be for what this PC is used for.</summary>
    Good,
    /// <summary>Worth knowing; nothing to do.</summary>
    Note,
    /// <summary>Costing performance, or a sign of wear or risk. Carries advice.</summary>
    Attention,
    /// <summary>Could not be read on this PC.</summary>
    Unknown,
}

/// <summary>One thing about the setup, worded for a person.</summary>
public sealed class MachineFact
{
    /// <summary>Stable id, e.g. "power-plan", "memory-integrity", "ram-speed".</summary>
    public string Id { get; set; } = "";
    /// <summary>"Windows", "Processor", "Memory", "Graphics", "Display", "Storage", "Power", "Start-up" ...</summary>
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public FactState State { get; set; }
    /// <summary>What it means, and what was measured or read. Empty when the value says it all.</summary>
    public string Detail { get; set; } = "";
    /// <summary>What to do about it. Only for <see cref="FactState.Attention"/>.</summary>
    public string Advice { get; set; } = "";
    /// <summary>Where it was read from ("registry", "Storage WMI", ...), so it can be checked by hand.</summary>
    public string Source { get; set; } = "";
}

public sealed class DriveHealth
{
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>"NVMe", "SATA", "USB" ...</summary>
    public string Bus { get; set; } = "";
    /// <summary>"SSD" or "HDD"; empty when Windows does not say.</summary>
    public string Media { get; set; } = "";
    public long SizeBytes { get; set; }
    /// <summary>Percent of rated life used, as the drive reports it. Null when not reported.</summary>
    public double? WearPercent { get; set; }
    public double? TemperatureC { get; set; }
    /// <summary>Windows' verdict: "Healthy", "Warning", "Unhealthy".</summary>
    public string Health { get; set; } = "";
    public long? ReadErrors { get; set; }
    public long? PowerOnHours { get; set; }
}

public sealed class VolumeInfo
{
    public string Letter { get; set; } = "";
    public string Label { get; set; } = "";
    public long SizeBytes { get; set; }
    public long FreeBytes { get; set; }
}

public sealed class StartupItem
{
    public string Name { get; set; } = "";
    /// <summary>Where it is registered: "Run (user)", "Run (all users)", "Startup folder", "Scheduled task".</summary>
    public string Where { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class MemorySlot
{
    /// <summary>As the firmware names it, e.g. "P0 CHANNEL A DIMM 1".</summary>
    public string Name { get; set; } = "";
    /// <summary>0 when the slot is empty, or the firmware does not know the size.</summary>
    public long SizeBytes { get; set; }
    /// <summary>"DDR4", "DDR5" ...</summary>
    public string Type { get; set; } = "";
    /// <summary>"DIMM", "SODIMM", "Soldered", or "" when not stated.</summary>
    public string Form { get; set; } = "";

    /// <summary>What is fitted, in words: how much, and where it is. "4 × 8 GB" and "all 4 slots"; "2 × 16 GB" and "slots 2 and 4 of 4".</summary>
    public static (string Sizes, string Places) Describe(IReadOnlyList<MemorySlot> slots)
    {
        static string Sizes(IEnumerable<MemorySlot> filled) => string.Join(" + ", filled.GroupBy(s => s.SizeBytes)
            .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Count()} × {g.Key / (double)(1L << 30):0.#} GB")));

        var chips = slots.Where(s => s.Form == "Soldered" && s.SizeBytes > 0).ToList();
        var real = slots.Where(s => s.Form != "Soldered").ToList();
        var filled = real.Index().Where(s => s.Item.SizeBytes > 0).ToList();
        if (chips.Count == 0 && filled.Count == 0) return ("", "");
        if (real.Count == 0) return (Sizes(chips), "soldered");

        string where;
        if (filled.Count == 0) where = real.Count == 1 ? "1 free slot" : $"{real.Count} free slots";
        else if (filled.Count == real.Count) where = real.Count switch { 1 => "the only slot", 2 => "both slots", _ => $"all {real.Count} slots" };
        else
        {
            string list = string.Join(", ", filled.Select(s => s.Index + 1));
            int last = list.LastIndexOf(", ", StringComparison.Ordinal);
            if (last > 0) list = list[..last] + " and" + list[(last + 1)..];
            where = $"slot{(filled.Count > 1 ? "s" : "")} {list} of {real.Count}";
        }
        return chips.Count == 0 ? (Sizes(filled.Select(s => s.Item)), where)
            : (string.Join(" + ", new[] { Sizes(chips) + " soldered", Sizes(filled.Select(s => s.Item)) }.Where(s => s.Length > 0)), where);
    }
}

/// <summary>Sent when it changes and every so often, like the health list.</summary>
public sealed class MachineInfo
{
    public DateTimeOffset ReadAt { get; set; }
    public string Windows { get; set; } = "";
    public double UptimeHours { get; set; }
    /// <summary>Memory modules fitted, and slots on the board, as the firmware lists them. 0 when it does not say.</summary>
    public int MemoryModules { get; set; }
    public int MemorySlots { get; set; }
    /// <summary>Every slot with what is in it, outwards from the processor as far as the names or the order of the firmware's list tell. Empty when there is no list.</summary>
    public List<MemorySlot> Slots { get; set; } = [];
    public List<MachineFact> Facts { get; set; } = [];
    public List<DriveHealth> Drives { get; set; } = [];
    public List<VolumeInfo> Volumes { get; set; } = [];
    public List<StartupItem> Startup { get; set; } = [];
}
