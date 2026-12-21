using System.Runtime.InteropServices;

namespace PcTuner.Core.Frames;

/// <summary>
/// The handful of Event Tracing for Windows calls and structures needed to run a small real-time session.
/// Layouts are the 64-bit ones from evntrace.h and evntcons.h, written out with explicit offsets so that only
/// the fields used here need naming; <see cref="EtwSession"/> refuses to start in a 32-bit process.
/// </summary>
internal static unsafe class EtwNative
{
    public const uint Success = 0;
    public const uint AccessDenied = 5;
    public const uint AlreadyExists = 183;
    public const uint NoSystemResources = 1450;
    public const uint WmiInstanceNotFound = 4201; // "no session of that name", the normal answer when stopping a leftover

    public const uint WnodeFlagTracedGuid = 0x00020000;
    public const uint ClockQpc = 1; // Wnode.ClientContext: timestamps are QueryPerformanceCounter ticks
    public const uint RealTimeMode = 0x00000100;
    public const uint ControlStop = 1;

    public const uint ProcessTraceRealTime = 0x00000100;
    public const uint ProcessTraceRawTimestamp = 0x00001000; // leave timestamps as ticks instead of converting to clock time
    public const uint ProcessTraceEventRecord = 0x10000000;

    public const uint ControlDisableProvider = 0;
    public const uint ControlEnableProvider = 1;
    public const uint EnableParametersVersion2 = 2;
    public const uint IgnoreKeywordZero = 0x00000010;
    public const uint FilterTypePid = 0x80000004;
    public const uint FilterTypeEventId = 0x80000200;

    public const ushort HeaderFlag32Bit = 0x0020; // the event came from a 32-bit process: pointers in it are 4 bytes

    public const ulong InvalidTraceHandle = ulong.MaxValue;

    /// <summary>EVENT_TRACE_PROPERTIES, followed in the same block by room for the session name.</summary>
    [StructLayout(LayoutKind.Explicit, Size = Size)]
    public struct TraceProperties
    {
        public const int Size = 120;
        [FieldOffset(0)] public uint WnodeBufferSize;
        [FieldOffset(24)] public Guid WnodeGuid;
        [FieldOffset(40)] public uint WnodeClientContext;
        [FieldOffset(44)] public uint WnodeFlags;
        [FieldOffset(48)] public uint BufferSizeKb;
        [FieldOffset(52)] public uint MinimumBuffers;
        [FieldOffset(56)] public uint MaximumBuffers;
        [FieldOffset(64)] public uint LogFileMode;
        [FieldOffset(68)] public uint FlushTimerSeconds;
        [FieldOffset(112)] public uint LogFileNameOffset;
        [FieldOffset(116)] public uint LoggerNameOffset;
    }

    /// <summary>EVENT_TRACE_LOGFILEW: what to open and where to deliver events.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 448)]
    public struct TraceLogfile
    {
        [FieldOffset(8)] public char* LoggerName;
        [FieldOffset(28)] public uint ProcessTraceMode;
        [FieldOffset(424)] public delegate* unmanaged<EventRecord*, void> EventRecordCallback;
        [FieldOffset(440)] public IntPtr Context;
    }

    /// <summary>EVENT_RECORD, with the EVENT_HEADER fields flattened into it.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 112)]
    public struct EventRecord
    {
        [FieldOffset(4)] public ushort Flags;
        [FieldOffset(12)] public uint ProcessId;
        [FieldOffset(16)] public long TimeStamp;
        [FieldOffset(24)] public Guid ProviderId;
        [FieldOffset(40)] public ushort EventId;
        [FieldOffset(86)] public ushort UserDataLength;
        [FieldOffset(96)] public byte* UserData;
        [FieldOffset(104)] public IntPtr UserContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct FilterDescriptor
    {
        public ulong Ptr;
        public uint Size;
        public uint Type;
    }

    /// <summary>ENABLE_TRACE_PARAMETERS, version 2.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct EnableParameters
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(4)] public uint EnableProperty;
        [FieldOffset(12)] public Guid SourceId;
        [FieldOffset(32)] public FilterDescriptor* FilterDescriptors;
        [FieldOffset(40)] public uint FilterDescriptorCount;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint StartTraceW(out ulong sessionHandle, string sessionName, TraceProperties* properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    public static extern uint ControlTraceW(ulong sessionHandle, string? sessionName, TraceProperties* properties, uint controlCode);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint EnableTraceEx2(
        ulong sessionHandle, in Guid provider, uint controlCode, byte level,
        ulong matchAnyKeyword, ulong matchAllKeyword, uint timeoutMs, EnableParameters* parameters);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    public static extern ulong OpenTraceW(TraceLogfile* logfile);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint ProcessTrace(ulong* handles, uint count, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    public static extern uint CloseTrace(ulong traceHandle);
}
