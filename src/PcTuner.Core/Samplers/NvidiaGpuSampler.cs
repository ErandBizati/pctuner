using System.Text;
using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>Load, VRAM, temperature, power, clocks and throttle state for NVIDIA GPUs, via the driver's own library.</summary>
public sealed class NvidiaGpuSampler : ISampler
{
    // Bits of nvmlClocksThrottleReasons that mean the card is being held back.
    // Idle (0x1) and user clock settings (0x2, 0x100) are left out: they are not faults.
    private static readonly (ulong Bit, string Label)[] ThrottleBits =
    [
        (0x04, "power cap"),
        (0x08, "hardware slowdown"),
        (0x20, "thermal"),
        (0x40, "thermal (hardware)"),
        (0x80, "power brake"),
    ];

    // The throttle query costs ~13 ms of CPU in the driver, against well under 1 ms for every other call here
    // (measured on an RTX 2070 SUPER under load), so it is refreshed on a slower cadence and cached in between.
    private const int ThrottlePollTicks = 5;

    private readonly (IntPtr Handle, string Name)[] _devices;
    private readonly List<string>[] _throttle;
    private int _tick;

    private NvidiaGpuSampler((IntPtr, string)[] devices)
    {
        _devices = devices;
        _throttle = [.. devices.Select(_ => new List<string>())];
    }

    /// <summary>Returns null when there is no NVIDIA driver or no NVIDIA GPU, so callers can fall through to another vendor.</summary>
    public static NvidiaGpuSampler? TryCreate()
    {
        try
        {
            if (Nvml.Init() != Nvml.Success) return null;
        }
        catch (DllNotFoundException)
        {
            return null;
        }

        Nvml.DeviceGetCount(out uint count);
        var devices = new List<(IntPtr, string)>();
        var nameBuffer = new byte[96];
        for (uint i = 0; i < count; i++)
        {
            if (Nvml.DeviceGetHandleByIndex(i, out IntPtr handle) != Nvml.Success) continue;
            string name = Nvml.DeviceGetName(handle, nameBuffer, (uint)nameBuffer.Length) == Nvml.Success
                ? Encoding.ASCII.GetString(nameBuffer, 0, Array.IndexOf(nameBuffer, (byte)0))
                : $"NVIDIA GPU {i}";
            devices.Add((handle, name));
        }

        if (devices.Count > 0) return new NvidiaGpuSampler([.. devices]);
        Nvml.Shutdown();
        return null;
    }

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        bool pollThrottle = _tick++ % ThrottlePollTicks == 0;

        for (int i = 0; i < _devices.Length; i++)
        {
            var (device, name) = _devices[i];
            var gpu = new GpuInfo { Name = name };

            if (Nvml.DeviceGetUtilizationRates(device, out var utilization) == Nvml.Success)
                gpu.UtilPercent = utilization.Gpu;

            // This call's "used" includes memory the driver reserves for itself (203 MiB on the test card), which
            // nvidia-smi leaves out of its figure. Reserved memory is not available to a game, so it belongs in
            // a "how full is the card" number; expect this to read that much higher than nvidia-smi.
            if (Nvml.DeviceGetMemoryInfo(device, out var memory) == Nvml.Success)
            {
                gpu.VramUsedBytes = (long)memory.Used;
                gpu.VramTotalBytes = (long)memory.Total;
            }

            // The rest are optional: laptops and older cards report "not supported" for some of them.
            if (Nvml.DeviceGetTemperature(device, Nvml.TemperatureGpu, out uint celsius) == Nvml.Success)
                gpu.TemperatureC = celsius;
            if (Nvml.DeviceGetPowerUsage(device, out uint milliwatts) == Nvml.Success)
                gpu.PowerWatts = milliwatts / 1000.0;
            if (Nvml.DeviceGetClockInfo(device, Nvml.ClockGraphics, out uint mhz) == Nvml.Success)
                gpu.CoreClockMhz = mhz;
            if (Nvml.DeviceGetFanSpeed(device, out uint fan) == Nvml.Success)
                gpu.FanPercent = fan;
            if (Nvml.DeviceGetEncoderUtilization(device, out uint encoder, out _) == Nvml.Success)
                gpu.EncoderPercent = encoder;
            if (Nvml.DeviceGetDecoderUtilization(device, out uint decoder, out _) == Nvml.Success)
                gpu.DecoderPercent = decoder;

            if (pollThrottle && Nvml.DeviceGetCurrentClocksThrottleReasons(device, out ulong reasons) == Nvml.Success)
            {
                _throttle[i].Clear();
                foreach (var (bit, label) in ThrottleBits)
                    if ((reasons & bit) != 0) _throttle[i].Add(label);
            }
            gpu.ThrottleReasons.AddRange(_throttle[i]);

            snapshot.Gpus.Add(gpu);
        }
    }

    public void Dispose() => Nvml.Shutdown();
}
