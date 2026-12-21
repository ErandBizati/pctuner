using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PcTuner.Core.Machine;

namespace PcTuner.Core.Native;

/// <summary>
/// The Windows calls behind the setup audit that are not storage: the device tree, processor layout, firmware
/// tables, power and code integrity. Every one is a documented read that a standard user may make; none takes
/// a handle with write access or changes anything.
/// </summary>
internal static class MachineNative
{
    // --- display adapters, from the device tree ---

    private const string DisplayClass = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    private const int FilterClass = 0x200, FilterPresent = 0x100, DriverKeyProperty = 0xA, DescriptionProperty = 1;
    private static readonly Guid PciDevice = new("3ab22e31-8264-4b4e-9af5-a8d2d8e33e62");

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid Category;
        public uint Id;
    }

    /// <summary>
    /// Display adapters that are present now. Asking the device tree, not listing the driver keys, leaves out
    /// cards that were removed and whose keys Windows keeps. Virtual display drivers are still listed (they
    /// are present) and marked as not being on the PCI bus, so a caller can tell them from a real card.
    /// </summary>
    public static List<DisplayAdapter> DisplayAdapters()
    {
        var adapters = new List<DisplayAdapter>();
        const int flags = FilterClass | FilterPresent;
        if (CM_Get_Device_ID_List_SizeW(out int length, DisplayClass, flags) != 0 || length <= 1) return adapters;
        var ids = new char[length];
        if (CM_Get_Device_ID_ListW(DisplayClass, ids, length, flags) != 0) return adapters;

        foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNodeW(out int node, id, 0) != 0) continue;
            if (Property(node, DriverKeyProperty) is not { Length: > 0 } driverKey) continue;

            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Control\Class\{driverKey}");
            string name = key?.GetValue("DriverDesc") as string ?? Property(node, DescriptionProperty) ?? "Display adapter";
            bool pci = id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase);
            adapters.Add(new DisplayAdapter(
                name,
                key?.GetValue("ProviderName") as string ?? "",
                key?.GetValue("DriverVersion") as string ?? "",
                // Stored as month-day-year whatever the display language.
                DateTime.TryParseExact(key?.GetValue("DriverDate") as string, "M-d-yyyy", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ? date : null,
                pci,
                pci ? Link(node, 9) : null, pci ? Link(node, 11) : null,    // current and maximum link speed
                pci ? Link(node, 10) : null, pci ? Link(node, 12) : null)); // current and maximum link width
        }
        return adapters;
    }

    private static int? Link(int node, uint id)
    {
        var key = new PropertyKey { Category = PciDevice, Id = id };
        byte[] value = new byte[8];
        int size = value.Length;
        return CM_Get_DevNode_PropertyW(node, ref key, out _, value, ref size, 0) == 0 && size >= 4
            ? BinaryPrimitives.ReadInt32LittleEndian(value)
            : null;
    }

    private static string? Property(int node, int property)
    {
        var text = new char[512];
        int size = text.Length * 2;
        return CM_Get_DevNode_Registry_PropertyW(node, property, IntPtr.Zero, text, ref size, 0) == 0
            ? new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')))
            : null;
    }

    // --- battery ---

    private static readonly Guid BatteryInterface = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
    private const uint GenericRead = 0x80000000, ShareReadWrite = 3, OpenExisting = 3;
    private const uint BatteryQueryTag = 0x00294040, BatteryQueryInformation = 0x00294044;

    /// <summary>AC line status and battery flag as Windows reports them. Null when the call fails.</summary>
    public static (bool OnBattery, bool HasBattery, int? Percent)? PowerStatus()
    {
        byte[] status = new byte[12]; // SYSTEM_POWER_STATUS: AC line, battery flag, percent, saver flag, two lifetimes
        if (!GetSystemPowerStatus(status)) return null;
        bool hasBattery = (status[1] & 128) == 0 && status[1] != 255; // 128: no system battery; 255: unknown
        return (status[0] == 0, hasBattery, status[2] <= 100 ? status[2] : null);
    }

    /// <summary>
    /// Design and full-charge capacity of the first battery. Unlike everything else here this needs a handle
    /// with read access to the battery device; whether a plain standard user gets one is not documented, and
    /// the development PC has no battery to try it on. Null when it cannot be read.
    /// </summary>
    public static BatteryWear? Battery()
    {
        Guid guid = BatteryInterface;
        if (CM_Get_Device_Interface_List_SizeW(out int length, ref guid, null, 0) != 0 || length <= 1) return null;
        var paths = new char[length];
        if (CM_Get_Device_Interface_ListW(ref guid, null, paths, length, 0) != 0) return null;

        foreach (string path in new string(paths).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            IntPtr handle = CreateFileW(path, GenericRead, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
            if (handle == new IntPtr(-1)) continue;
            try
            {
                byte[] wait = new byte[4], tag = new byte[4];
                if (!DeviceIoControl(handle, BatteryQueryTag, wait, 4, tag, 4, out _, IntPtr.Zero)) continue;

                byte[] query = new byte[12]; // BATTERY_QUERY_INFORMATION: tag, level 0 (BatteryInformation), rate
                tag.CopyTo(query, 0);
                byte[] info = new byte[36];  // BATTERY_INFORMATION: designed capacity at 12, full charge at 16, cycles at 32
                if (!DeviceIoControl(handle, BatteryQueryInformation, query, 12, info, 36, out uint got, IntPtr.Zero) || got < 36) continue;

                return new BatteryWear(
                    BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(12)),
                    BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(16)),
                    BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(32)));
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        return null;
    }

    // --- power plan ---

    public static (Guid Id, string Name)? ActivePowerPlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr pointer) != 0) return null;
        try
        {
            Guid id = Marshal.PtrToStructure<Guid>(pointer);
            byte[] name = new byte[512];
            uint size = (uint)name.Length;
            string text = PowerReadFriendlyName(IntPtr.Zero, ref id, IntPtr.Zero, IntPtr.Zero, name, ref size) == 0 && size >= 2
                ? System.Text.Encoding.Unicode.GetString(name, 0, (int)size).TrimEnd('\0')
                : "";
            return (id, text);
        }
        finally
        {
            LocalFree(pointer);
        }
    }

    // --- processor layout ---

    /// <summary>Cores, threads, SMT, efficiency classes, last-level cache groups and the threads parked right now.</summary>
    public static CpuLayout? ReadCpuLayout()
    {
        const int RelationProcessorCore = 0, RelationCache = 2, RelationAll = 0xFFFF;
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationAll, null, ref length);
        if (length == 0) return null;
        byte[] buffer = new byte[length];
        if (!GetLogicalProcessorInformationEx(RelationAll, buffer, ref length)) return null;

        int cores = 0, threads = 0, cacheGroups = 0;
        bool smt = false;
        var perClass = new SortedDictionary<int, int>();
        for (int at = 0; at + 8 <= length;)
        {
            int relation = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at));
            int size = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at + 4));
            if (size <= 0) break;

            if (relation == RelationProcessorCore)
            {
                // PROCESSOR_RELATIONSHIP after the 8-byte header: flags, efficiency class, 20 reserved bytes,
                // the group count, then one 16-byte GROUP_AFFINITY per group whose first 8 bytes are the mask.
                cores++;
                smt |= (buffer[at + 8] & 1) != 0;
                int efficiency = buffer[at + 9];
                perClass[efficiency] = perClass.GetValueOrDefault(efficiency) + 1;
                int groups = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at + 30));
                for (int g = 0; g < groups; g++)
                    threads += BitOperations.PopCount(BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at + 32 + g * 16)));
            }
            else if (relation == RelationCache && buffer[at + 8] == 3)
            {
                cacheGroups++; // one record per level-3 cache: two on a processor built from two core clusters
            }
            at += size;
        }
        if (cores == 0) return null;

        // Efficiency class 0 is the least capable; list the most capable cores first.
        return new CpuLayout(cores, threads, smt, [.. perClass.Reverse().Select(c => c.Value)], cacheGroups, ParkedThreads());
    }

    /// <summary>Which core, level-3 cache and efficiency class each logical processor belongs to. Empty with more than one processor group.</summary>
    public static IReadOnlyList<ThreadPlace> ReadThreadPlaces()
    {
        const int RelationProcessorCore = 0, RelationCache = 2, RelationAll = 0xFFFF;
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationAll, null, ref length);
        if (length == 0) return [];
        byte[] buffer = new byte[length];
        if (!GetLogicalProcessorInformationEx(RelationAll, buffer, ref length)) return [];

        var cores = new List<(ulong Mask, int Class)>();
        var caches = new List<ulong>();
        for (int at = 0; at + 48 <= length;)
        {
            int relation = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at)), size = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at + 4));
            if (size <= 0) break;
            if (relation == RelationProcessorCore)
            {
                if (BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at + 40)) != 0) return []; // in a second group, whose masks start again at 0
                cores.Add((BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at + 32)), buffer[at + 9]));
            }
            // CACHE_RELATIONSHIP: level, associativity, line size, cache size, type, 18 reserved bytes, the group count, then the masks.
            else if (relation == RelationCache && buffer[at + 8] == 3) caches.Add(BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(at + 40)));
            at += size;
        }
        return ThreadPlace.From(cores, caches);
    }

    private static int ParkedThreads()
    {
        GetSystemCpuSetInformation(null, 0, out uint length, IntPtr.Zero, 0);
        if (length == 0) return 0;
        byte[] buffer = new byte[length];
        if (!GetSystemCpuSetInformation(buffer, length, out length, IntPtr.Zero, 0)) return 0;

        int parked = 0;
        for (int at = 0; at + 20 <= length;)
        {
            int size = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(at));
            if (size <= 0) break;
            if ((buffer[at + 19] & 1) != 0) parked++; // SYSTEM_CPU_SET_INFORMATION.CpuSet.AllFlags, bit 0: parked
            at += size;
        }
        return parked;
    }

    // --- firmware and code integrity ---

    /// <summary>The raw SMBIOS tables, as the firmware wrote them. Null when the firmware offers none.</summary>
    public static byte[]? SmbiosTables()
    {
        const uint Rsmb = 0x52534D42; // 'RSMB'
        uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
        if (size == 0) return null;
        byte[] buffer = new byte[size];
        return GetSystemFirmwareTable(Rsmb, 0, buffer, size) == size ? buffer : null;
    }

    /// <summary>
    /// Whether memory integrity is enforcing right now, from the kernel's own code-integrity options. The
    /// registry only says what is configured for the next start.
    /// </summary>
    public static bool? MemoryIntegrityRunning()
    {
        const int SystemCodeIntegrityInformation = 103, HvciEnabled = 0x400;
        IntPtr buffer = Marshal.AllocHGlobal(8);
        try
        {
            Marshal.WriteInt32(buffer, 0, 8); // the structure states its own length
            Marshal.WriteInt32(buffer, 4, 0);
            return Ntdll.NtQuerySystemInformation(SystemCodeIntegrityInformation, buffer, 8, out _) == 0
                ? (Marshal.ReadInt32(buffer, 4) & HvciEnabled) != 0
                : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_SizeW(out int length, string? filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_ListW(string? filter, char[] buffer, int length, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out int node, string id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(int node, int property, IntPtr type, char[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_PropertyW(int node, ref PropertyKey key, out uint type, byte[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid interfaceClass, string? device, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string? device, char[] buffer, int length, int flags);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(byte[] status);
    [DllImport("kernel32.dll")]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);
    [DllImport("kernel32.dll")]
    private static extern bool GetSystemCpuSetInformation(byte[]? buffer, uint length, out uint returned, IntPtr process, uint flags);
    [DllImport("kernel32.dll")]
    private static extern uint GetSystemFirmwareTable(uint provider, uint table, byte[]? buffer, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr rootKey, ref Guid scheme, IntPtr subGroup, IntPtr setting, byte[] buffer, ref uint size);
}
