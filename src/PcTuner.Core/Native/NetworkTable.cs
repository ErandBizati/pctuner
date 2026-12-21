using System.Runtime.InteropServices;

namespace PcTuner.Core.Native;

/// <summary>
/// Byte counters and link speed per network adapter, from the IP Helper interface table. The performance
/// counters carry the same figures ("Network Interface"), but collecting that counter set took about 3 ms a
/// time on the development PC, and so does reading this whole table (64 rows there, most of them filter
/// layers). Reading one adapter's row costs microseconds, so the table is only walked now and then to choose
/// the adapter, and that adapter's row is read each second.
/// </summary>
internal static class NetworkTable
{
    // MIB_IF_ROW2 on 64-bit Windows: 1352 bytes. Only these fields are used.
    private const int RowSize = 1352, OffLuid = 0, OffDescription = 542, OffFlags = 1152, OffOperStatus = 1156;
    private const int OffTransmitSpeed = 1192, OffInOctets = 1208, OffOutOctets = 1280;
    private const int HardwareInterface = 1, FilterInterface = 2, OperStatusUp = 1;

    public readonly record struct Row(ulong Luid, string Description, ulong ReceivedBytes, ulong SentBytes, ulong BitsPerSec);

    /// <summary>Real adapters with a link: no filter layers, tunnels, loopback or virtual switches.</summary>
    public static List<Row> Adapters()
    {
        var rows = new List<Row>();
        if (GetIfTable2(out IntPtr table) != 0) return rows;
        try
        {
            int count = Marshal.ReadInt32(table);
            for (int i = 0; i < count; i++)
            {
                IntPtr row = table + 8 + i * RowSize;
                int flags = Marshal.ReadByte(row, OffFlags);
                if ((flags & HardwareInterface) == 0 || (flags & FilterInterface) != 0) continue;
                if (Marshal.ReadInt32(row, OffOperStatus) != OperStatusUp) continue;
                rows.Add(Read(row, withDescription: true));
            }
        }
        finally
        {
            FreeMibTable(table);
        }
        return rows;
    }

    /// <summary>One adapter's counters, by the identifier <see cref="Adapters"/> gave. Null once it has gone.</summary>
    public static Row? Adapter(ulong luid, IntPtr scratch)
    {
        // The caller owns the buffer (at least RowSize bytes), so a read every second allocates nothing.
        for (int i = 0; i < RowSize; i += 8) Marshal.WriteInt64(scratch, i, 0);
        Marshal.WriteInt64(scratch, OffLuid, (long)luid);
        return GetIfEntry2(scratch) == 0 ? Read(scratch, withDescription: false) : null;
    }

    public const int ScratchSize = RowSize;

    private static Row Read(IntPtr row, bool withDescription) => new(
        (ulong)Marshal.ReadInt64(row, OffLuid),
        withDescription ? Marshal.PtrToStringUni(row + OffDescription) ?? "" : "",
        (ulong)Marshal.ReadInt64(row, OffInOctets),
        (ulong)Marshal.ReadInt64(row, OffOutOctets),
        (ulong)Marshal.ReadInt64(row, OffTransmitSpeed));

    [DllImport("iphlpapi.dll")]
    private static extern int GetIfTable2(out IntPtr table);
    [DllImport("iphlpapi.dll")]
    private static extern int GetIfEntry2(IntPtr row);
    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr table);
}
