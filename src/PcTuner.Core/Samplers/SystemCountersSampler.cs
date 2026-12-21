using System.Runtime.InteropServices;
using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>
/// The whole-system figures the established tools show and the other samplers do not read: time spent in
/// drivers (deferred procedure calls and interrupts), the ceiling on processor speed, context switches,
/// threads waiting for a processor, and the network adapter carrying the most traffic.
///
/// The source of each was chosen by what it costs every second, measured on the development PC. The
/// processor counters come from the shared counter query, whose "Processor Information" set is already being
/// collected (about 0.2 ms more). Context switches and the network come from direct kernel and IP Helper
/// reads, because the counter sets that carry them ("System", "Network Interface") added about 5 ms and 3 ms
/// to every collection. The processor queue has no cheap source, so it is off unless asked for.
/// </summary>
public sealed class SystemCountersSampler : ISampler
{
    private const int SystemInterruptInformation = 23;
    // SYSTEM_INTERRUPT_INFORMATION, one per logical processor: context switches first, then five more counts.
    private const int InterruptEntrySize = 24;
    /// <summary>How often the adapter table is walked to see which adapter is busiest. In between, only that adapter is read.</summary>
    private const int RescanEverySamples = 30;

    private readonly PdhQuery _query;
    private readonly IntPtr? _dpc, _interrupt, _limit, _queue;

    private readonly int _processors = Environment.ProcessorCount;
    private readonly IntPtr _switchBuffer;
    private readonly uint[] _previousSwitches;
    private bool _switchesPrimed;

    private readonly IntPtr _row = Marshal.AllocHGlobal(NetworkTable.ScratchSize);
    private readonly Dictionary<ulong, ulong> _bytesAtScan = [];
    private int _untilRescan;
    private ulong _adapter, _previousReceived, _previousSent;
    private string _adapterName = "";
    private bool _adapterPrimed;

    /// <param name="query">The collector's shared query; counters are added by their English names.</param>
    /// <param name="readQueueLength">
    /// Also read <c>\System\Processor Queue Length</c>. Off by default because it is expensive: to count the
    /// waiting threads Windows walks every thread on the PC, which added about 5 ms to each collection on the
    /// development PC (6,800 threads). <see cref="CpuInfo.QueueLength"/> stays null without it.
    /// </param>
    public SystemCountersSampler(PdhQuery query, bool readQueueLength = false)
    {
        _query = query;
        // Each is added on its own: one this PC does not have leaves its field empty and the rest working.
        _dpc = query.TryAdd(@"\Processor Information(_Total)\% DPC Time");
        _interrupt = query.TryAdd(@"\Processor Information(_Total)\% Interrupt Time");
        // Undocumented by Microsoft, but it is the figure Windows itself keeps: 100 means no ceiling.
        _limit = query.TryAdd(@"\Processor Information(_Total)\% Performance Limit");
        _queue = readQueueLength ? query.TryAdd(@"\System\Processor Queue Length") : null;

        _switchBuffer = Marshal.AllocHGlobal(_processors * InterruptEntrySize);
        _previousSwitches = new uint[_processors];
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        var cpu = snapshot.Cpu;
        cpu.DpcPercent = _query.Read(_dpc);
        cpu.InterruptPercent = _query.Read(_interrupt);
        cpu.PerformanceLimitPercent = _query.Read(_limit);
        cpu.QueueLength = _query.Read(_queue);
        cpu.ContextSwitchesPerSec = ContextSwitches(elapsedSeconds);

        SampleNetwork(snapshot.Network, elapsedSeconds);
    }

    /// <summary>Context switches per second, from the kernel's count for each processor. Null until there are two readings.</summary>
    private double? ContextSwitches(double elapsedSeconds)
    {
        int size = _processors * InterruptEntrySize;
        if (Ntdll.NtQuerySystemInformation(SystemInterruptInformation, _switchBuffer, size, out int returned) != 0) return null;

        // Each count is 32 bits and wraps within hours on a busy PC; unsigned subtraction steps over the wrap.
        long delta = 0;
        int count = Math.Min(returned / InterruptEntrySize, _processors);
        for (int i = 0; i < count; i++)
        {
            uint now = (uint)Marshal.ReadInt32(_switchBuffer, i * InterruptEntrySize);
            delta += unchecked(now - _previousSwitches[i]);
            _previousSwitches[i] = now;
        }

        bool primed = _switchesPrimed;
        _switchesPrimed = true;
        return primed && elapsedSeconds > 0 ? delta / elapsedSeconds : null;
    }

    private void SampleNetwork(NetworkInfo network, double elapsedSeconds)
    {
        if (_untilRescan-- <= 0)
        {
            ChooseAdapter();
            _untilRescan = RescanEverySamples;
        }
        if (_adapter == 0) return;

        if (NetworkTable.Adapter(_adapter, _row) is not { } row)
        {
            // Unplugged or disabled since the last look: choose again next time.
            _adapter = 0;
            _untilRescan = 0;
            return;
        }

        network.Adapter = _adapterName;
        // Reported in bits per second; an adapter that does not know its speed gives 0 or all ones.
        network.LinkMbps = row.BitsPerSec is > 0 and < ulong.MaxValue ? row.BitsPerSec / 1_000_000.0 : null;
        if (_adapterPrimed && elapsedSeconds > 0 && row.ReceivedBytes >= _previousReceived && row.SentBytes >= _previousSent)
        {
            network.ReceiveBytesPerSec = (row.ReceivedBytes - _previousReceived) / elapsedSeconds;
            network.SendBytesPerSec = (row.SentBytes - _previousSent) / elapsedSeconds;
        }
        (_previousReceived, _previousSent, _adapterPrimed) = (row.ReceivedBytes, row.SentBytes, true);
    }

    /// <summary>
    /// Picks the adapter that moved the most bytes since the last look. With nothing moving it stays on the
    /// one already shown, so the name does not jump between two idle adapters; on the very first look, the
    /// one that has carried the most since Windows started is the likeliest to be the real connection.
    /// </summary>
    private void ChooseAdapter()
    {
        var rows = NetworkTable.Adapters();
        bool first = _bytesAtScan.Count == 0;
        NetworkTable.Row? best = null, current = null;
        ulong most = 0;
        foreach (var row in rows)
        {
            ulong total = row.ReceivedBytes + row.SentBytes;
            ulong moved = first ? total : _bytesAtScan.TryGetValue(row.Luid, out ulong before) && total >= before ? total - before : 0;
            if (row.Luid == _adapter) current = row;
            if (moved <= most) continue;
            most = moved;
            best = row;
        }
        // Nothing moved: keep the one shown. If that has gone too, any real adapter is better than a blank.
        best ??= current ?? (rows.Count > 0 ? rows[0] : null);

        _bytesAtScan.Clear();
        foreach (var row in rows) _bytesAtScan[row.Luid] = row.ReceivedBytes + row.SentBytes;

        if (best is not { } chosen)
        {
            _adapter = 0;
            return;
        }
        if (chosen.Luid != _adapter) _adapterPrimed = false; // rates restart from the new adapter's counters
        _adapter = chosen.Luid;
        _adapterName = chosen.Description;
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(_switchBuffer);
        Marshal.FreeHGlobal(_row);
    }
}
