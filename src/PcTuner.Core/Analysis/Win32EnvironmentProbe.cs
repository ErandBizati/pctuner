using System.Runtime.InteropServices;
using System.Text;

namespace PcTuner.Core.Analysis;

public sealed class Win32EnvironmentProbe : IEnvironmentProbe
{
    public int ForegroundPid
    {
        get
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero) return 0;
            // A window that stopped answering is covered by a stand-in that belongs to the desktop. The
            // window behind it is the one the user means (this is how clicking a held program is noticed).
            try
            {
                IntPtr behind = HungWindowFromGhostWindow(window);
                if (behind != IntPtr.Zero) window = behind;
            }
            catch (EntryPointNotFoundException)
            {
            }
            GetWindowThreadProcessId(window, out uint pid);
            return (int)pid;
        }
    }

    public IReadOnlyList<DisplayMode> GetDisplayModes()
    {
        // DISPLAY_DEVICEW and DEVMODEW are read as raw bytes at fixed offsets; only a few fields are needed.
        const int DeviceSize = 840, OffDeviceName = 4, OffStateFlags = 324, AttachedToDesktop = 1;
        const int ModeSize = 220, OffModeSize = 68, OffWidth = 172, OffHeight = 176, OffFrequency = 184;
        const int CurrentSettings = -1;

        var displays = new List<DisplayMode>();
        IntPtr device = Marshal.AllocHGlobal(DeviceSize);
        IntPtr mode = Marshal.AllocHGlobal(ModeSize);
        try
        {
            for (uint index = 0; ; index++)
            {
                Marshal.WriteInt32(device, 0, DeviceSize);
                if (!EnumDisplayDevicesW(null, index, device, 0)) break;
                if ((Marshal.ReadInt32(device, OffStateFlags) & AttachedToDesktop) == 0) continue;
                string name = Marshal.PtrToStringUni(device + OffDeviceName)!;

                if (!ReadMode(name, CurrentSettings)) continue;
                int width = Marshal.ReadInt32(mode, OffWidth);
                int height = Marshal.ReadInt32(mode, OffHeight);
                int current = Marshal.ReadInt32(mode, OffFrequency);

                // Only rates offered at the resolution already in use count: a higher rate that needs a
                // lower resolution is a trade-off, not a setting someone forgot.
                int max = current;
                for (int i = 0; ReadMode(name, i); i++)
                {
                    if (Marshal.ReadInt32(mode, OffWidth) == width && Marshal.ReadInt32(mode, OffHeight) == height)
                        max = Math.Max(max, Marshal.ReadInt32(mode, OffFrequency));
                }
                displays.Add(new DisplayMode(displays.Count + 1, width, height, current, max));
            }
            return displays;
        }
        finally
        {
            Marshal.FreeHGlobal(device);
            Marshal.FreeHGlobal(mode);
        }

        bool ReadMode(string deviceName, int number)
        {
            for (int i = 0; i < ModeSize; i += 4) Marshal.WriteInt32(mode, i, 0);
            Marshal.WriteInt16(mode, OffModeSize, ModeSize);
            return EnumDisplaySettingsW(deviceName, number, mode);
        }
    }

    public PowerPlan GetPowerPlan()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr schemePointer) != 0) return PowerPlan.Unknown;
        try
        {
            return Marshal.PtrToStructure<Guid>(schemePointer).ToString() switch
            {
                "a1841308-3541-4fab-bc81-f71556f20b4a" => PowerPlan.PowerSaver,
                "381b4222-f694-41f0-9685-ff5bb260df2e" => PowerPlan.Balanced,
                "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => PowerPlan.HighPerformance,
                "e9a42b02-d5df-448d-aa00-03f14749eb61" => PowerPlan.Ultimate,
                _ => PowerPlan.Unknown,
            };
        }
        finally
        {
            LocalFree(schemePointer);
        }
    }

    public bool? IsOnHardDisk(int pid)
    {
        const uint QueryLimitedInformation = 0x1000;
        IntPtr process = OpenProcess(QueryLimitedInformation, false, (uint)pid);
        if (process == IntPtr.Zero) return null; // protected processes (some anti-cheat) refuse even this

        string path;
        try
        {
            var buffer = new StringBuilder(1024);
            uint length = (uint)buffer.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, buffer, ref length)) return null;
            path = buffer.ToString(0, (int)length);
        }
        finally
        {
            CloseHandle(process);
        }

        return path.Length >= 2 && path[1] == ':' ? DriveIsHardDisk(path[..2]) : null;
    }

    /// <summary>
    /// Asks the storage stack whether seeks are slow on this volume's disk, which is how Windows tells HDD from SSD.
    /// </summary>
    /// <param name="drive">A drive letter with its colon, e.g. <c>C:</c>.</param>
    public static bool? DriveIsHardDisk(string drive)
    {
        const uint ShareReadWrite = 3, OpenExisting = 3, StorageQueryProperty = 0x002D1400;
        const int SeekPenaltyProperty = 7;

        // Zero access rights are enough for this query, so it needs no elevation.
        IntPtr volume = CreateFileW($@"\\.\{drive}", 0, ShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (volume == new IntPtr(-1)) return null;
        try
        {
            int[] query = [SeekPenaltyProperty, 0, 0]; // STORAGE_PROPERTY_QUERY: property, standard query
            byte[] result = new byte[12];              // DEVICE_SEEK_PENALTY_DESCRIPTOR: version, size, flag
            return DeviceIoControl(volume, StorageQueryProperty, query, 12, result, 12, out uint returned, IntPtr.Zero)
                   && returned >= 9
                ? result[8] != 0
                : null;
        }
        finally
        {
            CloseHandle(volume);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern IntPtr HungWindowFromGhostWindow(IntPtr ghost);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsW(string? device, int modeNumber, IntPtr mode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? device, uint index, IntPtr displayDevice, uint flags);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr scheme);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(IntPtr device, uint code, int[] input, uint inputSize, byte[] output, uint outputSize, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
