using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>
/// Attributes GPU load and VRAM to processes using Windows' own GPU counters, which work for every vendor.
/// Must run after <see cref="ProcessSampler"/>, since it annotates the processes already in the snapshot.
/// </summary>
public sealed class GpuProcessSampler : ISampler
{
    private readonly PdhQuery _query;
    private readonly IntPtr? _engineUtilization;
    private readonly IntPtr? _dedicatedMemory;
    private readonly IntPtr? _adapterMemory;

    // Reused every tick. Load is summed per (process, engine type) first: a process's 3D and video-encode
    // engines are separate hardware queues, so its headline figure is the busiest type, not the sum of all.
    private readonly Dictionary<(int Pid, int EngineType), double> _byEngine = [];
    private readonly Dictionary<int, double> _load = [];
    private readonly Dictionary<int, double> _encode = [];
    private readonly Dictionary<int, long> _vram = [];
    // The same load again, kept apart by kind of engine and with video decode included, for the breakdown of
    // who is using the card. A new array for each process that used the card this tick: it leaves with the sample.
    private readonly Dictionary<int, double[]> _kinds = [];

    public GpuProcessSampler(PdhQuery query)
    {
        _query = query;
        _engineUtilization = query.TryAdd(@"\GPU Engine(*)\Utilization Percentage");
        _dedicatedMemory = query.TryAdd(@"\GPU Process Memory(*)\Dedicated Usage");
        _adapterMemory = query.TryAdd(@"\GPU Adapter Memory(*)\Dedicated Usage");
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        _byEngine.Clear();
        _load.Clear();
        _encode.Clear();
        _vram.Clear();
        _kinds.Clear();

        // Instance: pid_1234_luid_0x..._phys_0_eng_0_engtype_3D. Games render on "3D" or "Graphics_1"
        // depending on the API. The video engines are separate hardware: encoding is kept apart because a
        // stream's encoder is the workload itself, and decoding is left out so that playing a video does
        // not make a browser look like it is rendering.
        _query.ReadAll(_engineUtilization, (instance, value) =>
        {
            if (value <= 0 || !TryParsePid(instance, out int pid)) return;
            int marker = instance.LastIndexOf("engtype_");
            var type = marker < 0 ? default : instance[marker..];
            if (!_kinds.TryGetValue(pid, out double[]? kinds)) _kinds[pid] = kinds = new double[Why.GpuEngines.Kinds];
            kinds[(int)Why.GpuEngines.Parse(marker < 0 ? default : instance[(marker + 8)..])] += value;
            if (type.Equals("engtype_VideoEncode", StringComparison.OrdinalIgnoreCase))
            {
                _encode[pid] = _encode.GetValueOrDefault(pid) + value;
                return;
            }
            if (type.Equals("engtype_VideoDecode", StringComparison.OrdinalIgnoreCase)) return;
            var key = (pid, string.GetHashCode(type));
            _byEngine[key] = _byEngine.GetValueOrDefault(key) + value;
        });
        foreach (var (key, value) in _byEngine)
            _load[key.Pid] = Math.Max(_load.GetValueOrDefault(key.Pid), value);

        // Windows over-reports some processes: the desktop compositor (dwm.exe) is charged for surfaces other
        // processes share with it, and was seen at 14 GB on an 8 GB card. A process cannot hold more than its
        // whole adapter has in use, so anything above that is dropped rather than shown as fact.
        double adapterInUse = 0;
        _query.ReadAll(_adapterMemory, (_, value) => adapterInUse = Math.Max(adapterInUse, value));

        // Instance: pid_1234_luid_0x..._phys_0
        _query.ReadAll(_dedicatedMemory, (instance, value) =>
        {
            if (value > 0 && value <= adapterInUse && TryParsePid(instance, out int pid))
                _vram[pid] = _vram.GetValueOrDefault(pid) + (long)value;
        });

        foreach (var process in snapshot.Processes)
        {
            if (_load.TryGetValue(process.Pid, out double load)) process.GpuPercent = Math.Min(load, 100);
            if (_encode.TryGetValue(process.Pid, out double encode)) process.GpuEncodePercent = Math.Min(encode, 100);
            if (_vram.TryGetValue(process.Pid, out long vram)) process.VramBytes = vram;
            if (_kinds.TryGetValue(process.Pid, out double[]? kinds)) process.GpuEngines = kinds;
        }
    }

    private static bool TryParsePid(ReadOnlySpan<char> instance, out int pid)
    {
        pid = 0;
        if (!instance.StartsWith("pid_")) return false;
        var rest = instance[4..];
        int end = rest.IndexOf('_');
        return int.TryParse(end < 0 ? rest : rest[..end], out pid);
    }

    public void Dispose() { }
}
