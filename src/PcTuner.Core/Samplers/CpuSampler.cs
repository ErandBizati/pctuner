using System.Runtime.InteropServices;
using Microsoft.Win32;
using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>
/// Per-core busy time from the kernel's own accounting. This is time-based ("was the core busy"),
/// which is what bottleneck detection needs; Task Manager's figure is scaled by clock speed and can differ.
/// </summary>
public sealed class CpuSampler : ISampler
{
    // SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION: Idle, Kernel (includes idle), User, Dpc, Interrupt (5 x int64) + count.
    private const int EntrySize = 48;

    private readonly int _capacity = Environment.ProcessorCount;
    private readonly IntPtr _buffer;
    private readonly long[] _prevIdle;
    private readonly long[] _prevTotal;
    private readonly string _name;
    private readonly int _baseMhz;
    private readonly PdhQuery _query;
    private readonly IntPtr? _performance;
    private bool _primed;

    public CpuSampler(PdhQuery query)
    {
        _query = query;
        // Clock actually delivered, as a percentage of the nominal speed; above 100 when boosting.
        _performance = query.TryAdd(@"\Processor Information(_Total)\% Processor Performance");

        _buffer = Marshal.AllocHGlobal(_capacity * EntrySize);
        _prevIdle = new long[_capacity];
        _prevTotal = new long[_capacity];

        using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        _name = (key?.GetValue("ProcessorNameString") as string ?? "CPU").Trim();
        _baseMhz = key?.GetValue("~MHz") as int? ?? 0;
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        snapshot.Cpu.Name = _name;
        snapshot.Cpu.BaseMhz = _baseMhz;
        if (_query.Read(_performance, allowAbove100: true) is { } performance)
            snapshot.Cpu.EffectiveMhz = _baseMhz * performance / 100;

        int status = Ntdll.NtQuerySystemInformation(
            Ntdll.SystemProcessorPerformanceInformation, _buffer, _capacity * EntrySize, out int returned);
        if (status != 0) return;

        int count = returned / EntrySize;
        var cores = new double[count];
        long idleSum = 0, totalSum = 0;

        for (int i = 0; i < count; i++)
        {
            IntPtr entry = _buffer + i * EntrySize;
            long idle = Marshal.ReadInt64(entry, 0);
            long total = Marshal.ReadInt64(entry, 8) + Marshal.ReadInt64(entry, 16);

            long idleDelta = idle - _prevIdle[i];
            long totalDelta = total - _prevTotal[i];
            _prevIdle[i] = idle;
            _prevTotal[i] = total;

            if (_primed && totalDelta > 0)
            {
                cores[i] = Math.Clamp(100.0 * (totalDelta - idleDelta) / totalDelta, 0, 100);
                idleSum += idleDelta;
                totalSum += totalDelta;
            }
        }

        snapshot.Cpu.CorePercent = cores;
        snapshot.Cpu.TotalPercent = totalSum > 0 ? 100.0 * (totalSum - idleSum) / totalSum : 0;
        _primed = true;
    }

    public void Dispose() => Marshal.FreeHGlobal(_buffer);
}
