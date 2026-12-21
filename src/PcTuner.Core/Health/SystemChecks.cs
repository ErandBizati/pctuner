using System.Runtime.InteropServices;

namespace PcTuner.Core.Health;

public sealed record ServiceState(string Name, string DisplayName, bool Automatic, bool Running, int ExitCode, int OwnExitCode);

public sealed record DeviceState(string Id, string Name, int Problem);

/// <summary>Standing conditions, read straight from Windows without elevation: services that failed, devices with a problem, the display layout.</summary>
public static class SystemChecks
{
    // --- services ---

    private const int ScManagerEnumerate = 0x0004, ServiceWin32 = 0x30, ServiceStateAll = 3, MoreData = 234;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumServicesStatusEx(IntPtr manager, int level, int type, int state, IntPtr buffer, int size,
        out int needed, out int returned, ref int resume, string? group);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);

    public static List<ServiceState> Services()
    {
        var result = new List<ServiceState>();
        IntPtr manager = OpenSCManager(null, null, ScManagerEnumerate);
        if (manager == IntPtr.Zero) return result;

        const int size = 256 << 10;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            int resume = 0;
            while (true)
            {
                bool done = EnumServicesStatusEx(manager, 0, ServiceWin32, ServiceStateAll, buffer, size, out _, out int count, ref resume, null);
                if (!done && Marshal.GetLastWin32Error() != MoreData) return result;
                for (int i = 0; i < count; i++)
                {
                    // ENUM_SERVICE_STATUS_PROCESS: two names, then type, state, controls, exit code, own exit code...
                    IntPtr e = buffer + i * 56;
                    string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e)) ?? "";
                    string display = Marshal.PtrToStringUni(Marshal.ReadIntPtr(e, 8)) ?? name;
                    int state = Marshal.ReadInt32(e, 20), exit = Marshal.ReadInt32(e, 28), own = Marshal.ReadInt32(e, 32);
                    result.Add(new ServiceState(name, display, IsAutomatic(name), state == 4, exit, own));
                }
                if (done) return result;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
    }

    /// <summary>Set to start by itself with no trigger: a service that should be running whenever the PC is.</summary>
    private static bool IsAutomatic(string name)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{name}");
            return key?.GetValue("Start") is 2 && !key.GetSubKeyNames().Contains("TriggerInfo");
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    // --- devices ---

    private const int Present = 0x100;  // only devices that are there now
    private const int AllClasses = 0x4;
    private const int NoProblem = 0;
    private const int DisabledByUser = 22, NotConnected = 45;

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List_Size(out int length, string? filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_ID_List(string? filter, char[] buffer, int length, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out int node, string id, int flags);
    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out int status, out int problem, int node, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_Property(int node, int property, IntPtr type, char[] buffer, ref int size, int flags);

    /// <summary>Devices that are connected and that Windows could not get working. Ones the user switched off are left out.</summary>
    public static List<DeviceState> ProblemDevices()
    {
        var result = new List<DeviceState>();
        if (CM_Get_Device_ID_List_Size(out int length, null, AllClasses | Present) != 0) return result;
        var buffer = new char[length];
        if (CM_Get_Device_ID_List(null, buffer, length, AllClasses | Present) != 0) return result;

        foreach (string id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CM_Locate_DevNode(out int node, id, 0) != 0) continue;
            if (CM_Get_DevNode_Status(out _, out int problem, node, 0) != 0) continue;
            if (problem is NoProblem or DisabledByUser or NotConnected) continue;

            string name = Property(node, 0xD) ?? Property(node, 1) ?? id; // friendly name, or description
            result.Add(new DeviceState(id, name, problem));
        }
        return result;
    }

    /// <summary>A device's name as Device Manager shows it, from its instance id; null when it is not there now.</summary>
    public static string? DeviceName(string instanceId)
    {
        if (string.IsNullOrEmpty(instanceId) || CM_Locate_DevNode(out int node, instanceId, 0) != 0) return null;
        return Property(node, 0xD) is { Length: > 0 } friendly ? friendly : Property(node, 1) is { Length: > 0 } described ? described : null;
    }

    private static string? Property(int node, int property)
    {
        var text = new char[512];
        int size = text.Length * 2;
        return CM_Get_DevNode_Registry_Property(node, property, IntPtr.Zero, text, ref size, 0) == 0
            ? new string(text, 0, Math.Max(0, Array.IndexOf(text, '\0')))
            : null;
    }

    // --- displays ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, int index, ref DisplayDevice info, int flags);

    /// <summary>Which displays are switched on, and on which adapter, as one comparable text.</summary>
    public static string DisplayLayout()
    {
        var active = new List<string>();
        for (int i = 0; ; i++)
        {
            var d = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref d, 0)) break;
            const int Attached = 1;
            if ((d.Flags & Attached) != 0) active.Add(d.Text);
        }
        return string.Join(", ", active.GroupBy(a => a).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Count() > 1 ? $"{g.Count()} on {g.Key}" : $"1 on {g.Key}"));
    }

    // --- what they mean ---

    /// <summary>Services that are stopped with an error although they are set to run.</summary>
    public static IEnumerable<Sighting> Judge(IEnumerable<ServiceState> services, DateTimeOffset now) =>
        services.Where(s => s is { Running: false, Automatic: true } && s.ExitCode is not (0 or 1077 or 1058) && s.ExitCode != 50)
            .Select(s => new Sighting($"service-stopped:{s.Name}", Severity.Info, $"The service \"{s.DisplayName}\" is stopped with an error",
                $"It is set to start with Windows, and ended with error {(s.ExitCode == 1066 ? $"{s.OwnExitCode} of its own" : s.ExitCode)}.",
                "If something that belongs to it has stopped working, this is likely why. Update or reinstall that program.", "services", now, Count: 0));

    public static IEnumerable<Sighting> Judge(IEnumerable<DeviceState> devices, DateTimeOffset now) =>
        devices.Select(d => new Sighting($"device:{d.Id}", Severity.Warning, $"\"{d.Name}\" is not working",
            $"Windows gives problem code {d.Problem}: {Meaning(d.Problem)}.",
            "Open Device Manager and look at the device's status. Updating or reinstalling its driver is the usual fix.", "devices", now, Count: 0));

    internal static string Meaning(int problem) => problem switch
    {
        1 => "it is not set up correctly",
        10 => "it could not start",
        12 => "it cannot find the resources it needs",
        14 => "it needs a restart",
        18 => "its driver needs reinstalling",
        19 => "its settings in the registry are damaged",
        24 => "it is not there or not working properly",
        28 => "it has no driver",
        31 => "Windows could not load its driver",
        32 => "its driver is switched off",
        37 => "its driver failed to start",
        39 => "its driver is damaged or missing",
        43 => "it reported a fault and was stopped",
        48 => "its driver was blocked",
        52 => "its driver is not properly signed",
        _ => "see Device Manager for details",
    };
}
