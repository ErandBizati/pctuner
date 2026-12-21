namespace PcTuner.Core.Machine;

// What the probe reads, before anyone has judged it. Kept apart from the wire types so MachineJudge can be
// tested with made-up values, on a PC that has none of the hardware.

/// <summary>One memory slot as the firmware describes it (SMBIOS type 17). Speeds are 0 when not stated.</summary>
/// <param name="Form">"DIMM", "SODIMM", "Soldered", or "" when not stated.</param>
public sealed record MemoryModule(string Slot, long SizeBytes, int RatedMhz, int ConfiguredMhz, string Type, string Form = "");

/// <summary>The NVMe health log (log page 2), the fields a person can act on.</summary>
public sealed record NvmeHealth(
    int CriticalWarning, double TemperatureC, int SparePercent, int SpareThresholdPercent, int PercentUsed,
    long PowerOnHours, long MediaErrors);

/// <summary>How the processor is laid out, from the logical-processor and CPU-set queries.</summary>
public sealed record CpuLayout(
    int Cores, int Threads, bool Smt, IReadOnlyList<int> CoresPerEfficiencyClass, int CacheGroups, int ParkedThreads);

/// <summary>A display adapter that is really present, with what its driver key says.</summary>
public sealed record DisplayAdapter(
    string Name, string Provider, string DriverVersion, DateTime? DriverDate, bool IsPci,
    int? LinkSpeed, int? LinkSpeedMax, int? LinkWidth, int? LinkWidthMax);

/// <summary>Capacities in the battery's own unit (mWh unless it reports relative values); only their ratio is used.</summary>
public sealed record BatteryWear(long DesignedCapacity, long FullChargedCapacity, int CycleCount);
