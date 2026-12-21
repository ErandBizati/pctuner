using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>Activity, queue depth and throughput per physical disk. A long queue on the game's drive explains load stutter.</summary>
public sealed class DiskSampler : ISampler
{
    private readonly PdhQuery _query;
    private readonly IntPtr? _idle, _queue, _read, _write;
    private readonly Dictionary<string, DiskInfo> _disks = [];

    public DiskSampler(PdhQuery query)
    {
        _query = query;
        _idle = query.TryAdd(@"\PhysicalDisk(*)\% Idle Time");
        _queue = query.TryAdd(@"\PhysicalDisk(*)\Current Disk Queue Length");
        _read = query.TryAdd(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
        _write = query.TryAdd(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        _disks.Clear();
        _query.ReadAll(_idle, (name, value) => Disk(name)?.ActivePercent = Math.Clamp(100 - value, 0, 100));
        _query.ReadAll(_queue, (name, value) => Disk(name)?.QueueLength = value);
        _query.ReadAll(_read, (name, value) => Disk(name)?.ReadBytesPerSec = value);
        _query.ReadAll(_write, (name, value) => Disk(name)?.WriteBytesPerSec = value);
        snapshot.Disks.AddRange(_disks.Values.OrderBy(d => d.Name, StringComparer.Ordinal));
    }

    private DiskInfo? Disk(ReadOnlySpan<char> instance)
    {
        if (instance is "_Total") return null;
        var lookup = _disks.GetAlternateLookup<ReadOnlySpan<char>>();
        if (!lookup.TryGetValue(instance, out var disk))
        {
            disk = new DiskInfo { Name = instance.ToString() }; // e.g. "0 C:"
            _disks[disk.Name] = disk;
        }
        return disk;
    }

    public void Dispose() { }
}
