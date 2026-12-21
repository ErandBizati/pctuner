using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using PcTuner.Core.Machine;

namespace PcTuner.Core.Native;

/// <summary>
/// Questions for a physical drive, all asked through a handle opened with no access rights at all. That is
/// what lets them work without administrator rights: the storage stack answers property queries for anyone
/// who can name the device. The NVMe health read is the method smartmontools uses; it was checked unelevated
/// on the development PC (Windows' own NVMe driver). SATA SMART attributes need an administrator and are not
/// attempted: asking would also wake a sleeping hard disk every time the audit runs.
/// </summary>
internal static class StorageQuery
{
    private const uint ShareReadWrite = 3, OpenExisting = 3;
    private const uint QueryProperty = 0x002D1400, GetDeviceNumber = 0x002D1080, GetGeometryEx = 0x000700A0;
    private const int DeviceProperty = 0, SeekPenaltyProperty = 7, DeviceProtocolSpecificProperty = 50;
    private const int ProtocolNvme = 3, NvmeLogPage = 2, NvmeHealthLog = 2;
    public const int BusNvme = 17;

    public sealed record Drive(int Number, string Model, int BusType, bool? SeekPenalty, long SizeBytes, NvmeHealth? Nvme);

    /// <summary>Null when there is no drive with this number, or it refuses even a no-access handle.</summary>
    public static Drive? Read(int number)
    {
        IntPtr handle = CreateFileW($@"\\.\PhysicalDrive{number}", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1)) return null;
        try
        {
            string model = "";
            int bus = 0;
            byte[] descriptor = new byte[1024];
            if (Query(handle, PropertyQuery(DeviceProperty), descriptor) >= 36)
            {
                // STORAGE_DEVICE_DESCRIPTOR: offsets of the vendor and product strings at 12 and 16, bus type at 28.
                // The serial number (offset 24) is deliberately not read: it identifies the owner's hardware.
                string vendor = Text(descriptor, BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(12)));
                string product = Text(descriptor, BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(16)));
                model = $"{vendor} {product}".Trim();
                bus = BinaryPrimitives.ReadInt32LittleEndian(descriptor.AsSpan(28));
            }

            byte[] seek = new byte[12]; // DEVICE_SEEK_PENALTY_DESCRIPTOR: version, size, flag
            bool? seekPenalty = Query(handle, PropertyQuery(SeekPenaltyProperty), seek) >= 9 ? seek[8] != 0 : null;

            byte[] geometry = new byte[64]; // DISK_GEOMETRY_EX: 24 bytes of geometry, then the size in bytes
            long size = DeviceIoControl(handle, GetGeometryEx, null, 0, geometry, (uint)geometry.Length, out uint got, IntPtr.Zero) && got >= 32
                ? BinaryPrimitives.ReadInt64LittleEndian(geometry.AsSpan(24))
                : 0;

            return new Drive(number, model, bus, seekPenalty, size, bus == BusNvme ? ReadNvmeHealth(handle) : null);
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>The number of the physical drive a volume such as <c>C:</c> is on. Null for a volume spread over several.</summary>
    public static int? DriveNumberOf(string letterWithColon)
    {
        IntPtr handle = CreateFileW($@"\\.\{letterWithColon}", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1)) return null;
        try
        {
            byte[] number = new byte[12]; // STORAGE_DEVICE_NUMBER: device type, device number, partition number
            return DeviceIoControl(handle, GetDeviceNumber, null, 0, number, 12, out uint got, IntPtr.Zero) && got >= 8
                ? BinaryPrimitives.ReadInt32LittleEndian(number.AsSpan(4))
                : null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static NvmeHealth? ReadNvmeHealth(IntPtr handle)
    {
        // STORAGE_PROPERTY_QUERY (8 bytes) + STORAGE_PROTOCOL_SPECIFIC_DATA (40) + room for the 512-byte log.
        // The answer comes back in the same buffer: a descriptor header (8), the same 40 bytes, then the log.
        const int Header = 8, Specific = 40, Log = 512;
        byte[] buffer = new byte[Header + Specific + Log];
        var span = buffer.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, DeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], ProtocolNvme);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], NvmeLogPage);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], NvmeHealthLog);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], Specific); // where the log starts, counted from the 40 bytes
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], Log);

        if (!DeviceIoControl(handle, QueryProperty, buffer, (uint)buffer.Length, buffer, (uint)buffer.Length, out uint got, IntPtr.Zero)
            || got < Header + Specific + 176) return null;
        return ParseNvmeHealth(span[(Header + Specific)..]);
    }

    /// <summary>Reads the fields used from an NVMe SMART / health log page. Temperature arrives in kelvin.</summary>
    public static NvmeHealth ParseNvmeHealth(ReadOnlySpan<byte> log) => new(
        CriticalWarning: log[0],
        TemperatureC: BinaryPrimitives.ReadUInt16LittleEndian(log[1..]) - 273.15,
        SparePercent: log[3],
        SpareThresholdPercent: log[4],
        PercentUsed: log[5],
        // Both counters are 128-bit; the low 64 bits hold any value a real drive reaches.
        PowerOnHours: (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(log[128..]), long.MaxValue),
        MediaErrors: (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(log[160..]), long.MaxValue));

    private static byte[] PropertyQuery(int property)
    {
        byte[] query = new byte[12]; // STORAGE_PROPERTY_QUERY: property, standard query, one spare byte padded
        BinaryPrimitives.WriteInt32LittleEndian(query, property);
        return query;
    }

    private static uint Query(IntPtr handle, byte[] query, byte[] result) =>
        DeviceIoControl(handle, QueryProperty, query, (uint)query.Length, result, (uint)result.Length, out uint got, IntPtr.Zero) ? got : 0;

    private static string Text(byte[] buffer, int offset)
    {
        if (offset <= 0 || offset >= buffer.Length) return "";
        int end = Array.IndexOf(buffer, (byte)0, offset);
        return Encoding.ASCII.GetString(buffer, offset, (end < 0 ? buffer.Length : end) - offset).Trim();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(IntPtr device, uint code, byte[]? input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
