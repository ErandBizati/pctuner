using System.Runtime.InteropServices;

namespace PcTuner.Core.Native;

/// <summary>NVIDIA Management Library, installed with the driver. User-mode and needs no elevation.</summary>
internal static class Nvml
{
    private const string Dll = "nvml.dll";

    public const int Success = 0;
    public const int TemperatureGpu = 0;
    public const int ClockGraphics = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct Utilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Memory
    {
        public ulong Total, Free, Used;
    }

    [DllImport(Dll, EntryPoint = "nvmlInit_v2")]
    public static extern int Init();

    [DllImport(Dll, EntryPoint = "nvmlShutdown")]
    public static extern int Shutdown();

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetCount_v2")]
    public static extern int DeviceGetCount(out uint count);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    public static extern int DeviceGetHandleByIndex(uint index, out IntPtr device);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetName")]
    public static extern int DeviceGetName(IntPtr device, byte[] name, uint length);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetUtilizationRates")]
    public static extern int DeviceGetUtilizationRates(IntPtr device, out Utilization utilization);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetMemoryInfo")]
    public static extern int DeviceGetMemoryInfo(IntPtr device, out Memory memory);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetTemperature")]
    public static extern int DeviceGetTemperature(IntPtr device, int sensor, out uint celsius);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetPowerUsage")]
    public static extern int DeviceGetPowerUsage(IntPtr device, out uint milliwatts);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetClockInfo")]
    public static extern int DeviceGetClockInfo(IntPtr device, int type, out uint mhz);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetFanSpeed")]
    public static extern int DeviceGetFanSpeed(IntPtr device, out uint percent);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetEncoderUtilization")]
    public static extern int DeviceGetEncoderUtilization(IntPtr device, out uint percent, out uint samplingPeriodUs);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetDecoderUtilization")]
    public static extern int DeviceGetDecoderUtilization(IntPtr device, out uint percent, out uint samplingPeriodUs);

    [DllImport(Dll, EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")]
    public static extern int DeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
}
