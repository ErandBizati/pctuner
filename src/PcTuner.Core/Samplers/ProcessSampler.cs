using System.Runtime.InteropServices;
using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>
/// Every process's CPU time, memory and hard faults from a single kernel call. Unlike opening each process,
/// this works without elevation for protected and other users' processes, and costs one syscall per tick.
/// </summary>
public sealed class ProcessSampler : ISampler
{
    // Offsets into SYSTEM_PROCESS_INFORMATION on 64-bit Windows.
    private const int OffNextEntry = 0x00;
    private const int OffThreadCount = 0x04;
    private const int OffHardFaults = 0x10;
    private const int OffCreateTime = 0x20;
    private const int OffUserTime = 0x28;
    private const int OffKernelTime = 0x30;
    private const int OffNameLength = 0x38;
    private const int OffNameBuffer = 0x40;
    private const int OffPid = 0x50;
    private const int OffParentPid = 0x58; // InheritedFromUniqueProcessId
    private const int OffHandleCount = 0x60;
    private const int OffWorkingSet = 0x90;
    private const int OffPrivateBytes = 0xC8;
    private const int OffReadBytes = 0xE8;  // ReadTransferCount
    private const int OffWriteBytes = 0xF0; // WriteTransferCount

    // Each process entry is followed by one SYSTEM_THREAD_INFORMATION per thread.
    private const int ProcessHeaderSize = 0x100;
    private const int ThreadEntrySize = 0x50;
    private const int OffThreadKernelTime = 0x00;
    private const int OffThreadUserTime = 0x08;
    private const int OffThreadId = 0x30;

    private const string CompressionName = "Memory Compression";

    private readonly record struct Previous(long CreateTime, long CpuTime, uint HardFaults, long ReadBytes, long WriteBytes);

    private readonly int _processors = Environment.ProcessorCount;
    private Dictionary<int, Previous> _previous = [];
    private Dictionary<int, Previous> _current = [];
    private Dictionary<long, long> _threadTimes = [];
    private Dictionary<long, long> _threadTimesNext = [];
    private int _threadsOfPid;
    private IntPtr _buffer;
    private int _bufferSize = 1 << 20;

    /// <summary>
    /// The one process whose threads are tracked individually, or 0 for none. Tracking every thread on the
    /// machine each second would cost far more than the answer is worth; only the primary app's matter.
    /// </summary>
    public int ThreadPid { get; set; }

    public ProcessSampler()
    {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("PcTuner needs 64-bit Windows.");
        _buffer = Marshal.AllocHGlobal(_bufferSize);
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        int status;
        while ((status = Ntdll.NtQuerySystemInformation(
                   Ntdll.SystemProcessInformation, _buffer, _bufferSize, out int needed)) == Ntdll.StatusInfoLengthMismatch)
        {
            // The process list grew past the buffer; leave headroom so this stays rare.
            _bufferSize = Math.Max(needed, _bufferSize) + (256 << 10);
            _buffer = Marshal.ReAllocHGlobal(_buffer, _bufferSize);
        }
        if (status != 0) return;

        double cpuTicksAvailable = elapsedSeconds * TimeSpan.TicksPerSecond * _processors;
        _current.Clear();
        double hardFaultsPerSec = 0;
        long privateBytes = 0;

        IntPtr entry = _buffer;
        while (true)
        {
            int pid = (int)Marshal.ReadInt64(entry, OffPid);
            if (pid != 0) // pid 0 is the idle "process", which is not a consumer
            {
                long createTime = Marshal.ReadInt64(entry, OffCreateTime);
                long cpuTime = Marshal.ReadInt64(entry, OffUserTime) + Marshal.ReadInt64(entry, OffKernelTime);
                uint hardFaults = (uint)Marshal.ReadInt32(entry, OffHardFaults);
                long readBytes = Marshal.ReadInt64(entry, OffReadBytes);
                long writeBytes = Marshal.ReadInt64(entry, OffWriteBytes);
                _current[pid] = new Previous(createTime, cpuTime, hardFaults, readBytes, writeBytes);

                var info = new ProcessInfo
                {
                    Pid = pid,
                    Name = ReadName(entry),
                    WorkingSetBytes = Marshal.ReadInt64(entry, OffWorkingSet),
                    PrivateBytes = Marshal.ReadInt64(entry, OffPrivateBytes),
                    Handles = Marshal.ReadInt32(entry, OffHandleCount),
                    CreateTime = createTime,
                    ParentPid = (int)Marshal.ReadInt64(entry, OffParentPid),
                };

                // A matching create time rules out a recycled pid being read as the old process.
                if (cpuTicksAvailable > 0 && _previous.TryGetValue(pid, out var prev) && prev.CreateTime == createTime)
                {
                    info.CpuPercent = Math.Max(0, 100.0 * (cpuTime - prev.CpuTime) / cpuTicksAvailable);
                    info.HardFaultsPerSec = Math.Max(0, unchecked(hardFaults - prev.HardFaults) / elapsedSeconds);
                    info.ReadBytesPerSec = Math.Max(0, (readBytes - prev.ReadBytes) / elapsedSeconds);
                    info.WriteBytesPerSec = Math.Max(0, (writeBytes - prev.WriteBytes) / elapsedSeconds);
                    hardFaultsPerSec += info.HardFaultsPerSec;
                }
                if (pid == ThreadPid) info.BusiestThreadPercent = BusiestThread(entry, pid, elapsedSeconds);

                privateBytes += info.PrivateBytes;
                // Windows keeps compressed memory in the working set of a process of its own.
                if (info.Name == CompressionName) snapshot.Memory.CompressedBytes = info.WorkingSetBytes;
                snapshot.Processes.Add(info);
            }

            int next = Marshal.ReadInt32(entry, OffNextEntry);
            if (next == 0) break;
            entry += next;
        }

        // The system total is taken from the same per-process counts, before the list is trimmed,
        // so the headline number and the process column always add up.
        snapshot.Memory.HardFaultsPerSec = hardFaultsPerSec;
        snapshot.Memory.PrivateBytes = privateBytes;
        (_previous, _current) = (_current, _previous);
    }

    private double? BusiestThread(IntPtr entry, int pid, double elapsedSeconds)
    {
        if (pid != _threadsOfPid)
        {
            _threadTimes.Clear();
            _threadsOfPid = pid;
        }

        int count = Marshal.ReadInt32(entry, OffThreadCount);
        long busiest = -1;
        _threadTimesNext.Clear();
        for (int i = 0; i < count; i++)
        {
            IntPtr thread = entry + ProcessHeaderSize + i * ThreadEntrySize;
            long id = Marshal.ReadInt64(thread, OffThreadId);
            long time = Marshal.ReadInt64(thread, OffThreadKernelTime) + Marshal.ReadInt64(thread, OffThreadUserTime);
            _threadTimesNext[id] = time;
            if (_threadTimes.TryGetValue(id, out long previous)) busiest = Math.Max(busiest, time - previous);
        }
        (_threadTimes, _threadTimesNext) = (_threadTimesNext, _threadTimes);

        return busiest >= 0 && elapsedSeconds > 0
            ? Math.Min(100, 100.0 * busiest / (elapsedSeconds * TimeSpan.TicksPerSecond))
            : null;
    }

    private static string ReadName(IntPtr entry)
    {
        int bytes = (ushort)Marshal.ReadInt16(entry, OffNameLength);
        IntPtr text = Marshal.ReadIntPtr(entry, OffNameBuffer);
        return bytes > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, bytes / 2) : "System";
    }

    public void Dispose() => Marshal.FreeHGlobal(_buffer);
}
