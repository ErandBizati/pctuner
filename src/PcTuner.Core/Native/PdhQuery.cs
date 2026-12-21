using System.Runtime.InteropServices;

namespace PcTuner.Core.Native;

public delegate void CounterInstance(ReadOnlySpan<char> instance, double value);

/// <summary>
/// A set of Windows performance counters read together. Counters are added by their English names,
/// so paths work on any display language. Registered as the first sampler so one collection per tick
/// refreshes every counter the other samplers read.
/// </summary>
public sealed unsafe class PdhQuery : ISampler
{
    private const uint FormatDouble = 0x00000200;
    private const uint FormatNoCap100 = 0x00008000;
    private const uint MoreData = 0x800007D2;

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue
    {
        public uint Status;
        public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValueItem
    {
        public char* Name;
        public CounterValue Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);

    private readonly IntPtr _query;
    private IntPtr _buffer;
    private uint _bufferSize;

    public PdhQuery()
    {
        uint status = PdhOpenQueryW(null, IntPtr.Zero, out _query);
        if (status != 0) throw new InvalidOperationException($"PdhOpenQuery failed: 0x{status:X8}");
    }

    /// <summary>Adds a counter such as <c>\Memory\Pages Input/sec</c>. Returns null if this machine does not have it.</summary>
    public IntPtr? TryAdd(string englishPath) =>
        PdhAddEnglishCounterW(_query, englishPath, IntPtr.Zero, out IntPtr counter) == 0 ? counter : null;

    public void Sample(Snapshot snapshot, double elapsedSeconds) => PdhCollectQueryData(_query);

    /// <summary>Reads a single-instance counter. Null until rate counters have two samples.</summary>
    public double? Read(IntPtr? counter, bool allowAbove100 = false)
    {
        if (counter is not { } handle) return null;
        uint format = FormatDouble | (allowAbove100 ? FormatNoCap100 : 0);
        return PdhGetFormattedCounterValue(handle, format, IntPtr.Zero, out var value) == 0 && value.Status <= 1
            ? value.Value
            : null;
    }

    /// <summary>Reads every current instance of a wildcard counter such as <c>\PhysicalDisk(*)\% Idle Time</c>.</summary>
    public void ReadAll(IntPtr? counter, CounterInstance onInstance)
    {
        if (counter is not { } handle) return;

        uint size = _bufferSize;
        uint status = PdhGetFormattedCounterArrayW(handle, FormatDouble, ref size, out uint count, _buffer);
        if (status == MoreData)
        {
            // Instances come and go (one per process for GPU counters), so grow with headroom.
            _bufferSize = size + size / 4;
            _buffer = Marshal.ReAllocHGlobal(_buffer, (nint)_bufferSize);
            size = _bufferSize;
            status = PdhGetFormattedCounterArrayW(handle, FormatDouble, ref size, out count, _buffer);
        }
        if (status != 0) return;

        var items = (CounterValueItem*)_buffer;
        for (uint i = 0; i < count; i++)
        {
            if (items[i].Value.Status > 1) continue;
            onInstance(MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].Name), items[i].Value.Value);
        }
    }

    public void Dispose()
    {
        PdhCloseQuery(_query);
        Marshal.FreeHGlobal(_buffer);
    }
}
