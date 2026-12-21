using System.Runtime.InteropServices;

namespace PcTuner.Core.Native;

// Windows' Core Audio interfaces, declared by hand so that no package is needed. Only what is read is
// declared by name: the methods that would change something (a volume, a mute, a name) are placeholders
// that hold their place in the interface and are never called.

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
internal class MMDeviceEnumerator;

[StructLayout(LayoutKind.Sequential)]
internal struct PropertyKey
{
    public Guid Format;
    public int Id;

    public static PropertyKey FriendlyName => new() { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
    public static PropertyKey Enumerator => new() { Format = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 24 };
    public static PropertyKey FormFactor => new() { Format = new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), Id = 0 };
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public ushort Type;
    private readonly ushort _r1, _r2, _r3;
    public IntPtr Value;
    private readonly IntPtr _more;
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice? device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice? device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int context, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? instance);
    [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore? store);
    [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetState(out int state);
}

[ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetAt(int index, out PropertyKey key);
    [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
}

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMNotificationClient
{
    void OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
    void OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    void OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    void OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    void OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
}

[ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioMeterInformation
{
    [PreserveSig] int GetPeakValue(out float peak);
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioEndpointVolume
{
    [PreserveSig] int Unused0(IntPtr a);
    [PreserveSig] int Unused1(IntPtr a);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int Unused3(float a, IntPtr b); // sets the volume: never called
    [PreserveSig] int Unused4(float a, IntPtr b); // sets the volume: never called
    [PreserveSig] int GetMasterVolumeLevel(out float decibels);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int Unused7(uint a, float b, IntPtr c); // sets a channel's volume: never called
    [PreserveSig] int Unused8(uint a, float b, IntPtr c); // sets a channel's volume: never called
    [PreserveSig] int GetChannelVolumeLevel(uint channel, out float decibels);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
    [PreserveSig] int Unused11(int a, IntPtr b); // mutes: never called
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig] int Unused0(IntPtr a, int b, out IntPtr c);
    [PreserveSig] int Unused1(IntPtr a, int b, out IntPtr c);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, out IAudioSessionControl2? control);
}

/// <summary>IAudioSessionControl2, with the methods of IAudioSessionControl it extends in front.</summary>
[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int Unused1(out IntPtr a);
    [PreserveSig] int Unused2(IntPtr a, IntPtr b); // sets the session's name: never called
    [PreserveSig] int Unused3(out IntPtr a);
    [PreserveSig] int Unused4(IntPtr a, IntPtr b); // sets the session's icon: never called
    [PreserveSig] int Unused5(out Guid a);
    [PreserveSig] int Unused6(IntPtr a, IntPtr b); // sets the session's group: never called
    [PreserveSig] int Unused7(IntPtr a);
    [PreserveSig] int Unused8(IntPtr a);
    [PreserveSig] int Unused9(out IntPtr a);
    [PreserveSig] int Unused10(out IntPtr a);
    [PreserveSig] int GetProcessId(out uint pid);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long periodicity, IntPtr format, IntPtr session);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long standard, out long minimum);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? service);
}

[ComImport, Guid("CD63314F-3FBA-4a1b-812C-EF96358728E7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClock
{
    [PreserveSig] int GetFrequency(out ulong frequency);
    [PreserveSig] int GetPosition(out ulong position, out ulong counter);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
    [PreserveSig] int ReleaseBuffer(uint frames, int flags);
}

internal static class CoreAudioNative
{
    public const int Render = 0, Capture = 1, Console = 0;
    public const int StateActive = 1;
    public const int All = 0x17; // CLSCTX_ALL
    public const int NotFound = unchecked((int)0x80070490);
    public const int DeviceInUse = unchecked((int)0x8889000A);
    public const int BufferSilent = 2;

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PropVariant value);

    // --- services, read only ---

    public const int ScManagerConnect = 1, ServiceQueryStatus = 4, ServiceRunning = 4;

    [StructLayout(LayoutKind.Sequential)]
    public struct ServiceStatus
    {
        public int Type, State, Controls, ExitCode, OwnExitCode, CheckPoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr OpenSCManager(string? machine, string? database, int access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr OpenService(IntPtr manager, string name, int access);
    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool QueryServiceStatus(IntPtr service, ref ServiceStatus status);
    [DllImport("advapi32.dll")]
    public static extern bool CloseServiceHandle(IntPtr handle);

    // --- devices arriving and leaving ---

    [StructLayout(LayoutKind.Sequential)]
    public unsafe struct NotifyFilter
    {
        public int Size, Flags, FilterType, Reserved;
        public Guid ClassGuid;
        public fixed byte Rest[384];
    }

    public static readonly Guid UsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");
    public const int InterfaceArrival = 0, InterfaceRemoval = 1;

    public delegate int NotifyCallback(IntPtr handle, IntPtr context, int action, IntPtr data, int size);

    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Register_Notification(ref NotifyFilter filter, IntPtr context, NotifyCallback callback, out IntPtr handle);
    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Unregister_Notification(IntPtr handle);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Locate_DevNode(out int node, string id, int flags);
    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_Child(out int child, int node, int flags);
    [DllImport("cfgmgr32.dll")]
    public static extern int CM_Get_Sibling(out int sibling, int node, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_DevNode_Registry_Property(int node, int property, IntPtr type, char[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_DevNode_Property(int node, ref PropertyKey key, out int type, char[] buffer, ref int size, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_Device_ID_List_Size(out int length, string? filter, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    public static extern int CM_Get_Device_ID_List(string? filter, char[] buffer, int length, int flags);

    // --- sleep, wake and the display ---

    [StructLayout(LayoutKind.Sequential)]
    public struct NotifySubscribe
    {
        public IntPtr Callback, Context;
    }

    public static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    public const int NotifyCallbackFlag = 2, PowerSettingChange = 0x8013, Suspend = 4, ResumeSuspend = 7, ResumeAutomatic = 0x12;

    public delegate int PowerCallback(IntPtr context, int type, IntPtr setting);

    [DllImport("powrprof.dll")]
    public static extern int PowerSettingRegisterNotification(ref Guid setting, int flags, ref NotifySubscribe recipient, out IntPtr handle);
    [DllImport("powrprof.dll")]
    public static extern int PowerSettingUnregisterNotification(IntPtr handle);
    [DllImport("powrprof.dll")]
    public static extern int PowerRegisterSuspendResumeNotification(int flags, ref NotifySubscribe recipient, out IntPtr handle);
    [DllImport("powrprof.dll")]
    public static extern int PowerUnregisterSuspendResumeNotification(IntPtr handle);
}
