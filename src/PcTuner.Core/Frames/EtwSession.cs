using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static PcTuner.Core.Frames.EtwNative;

namespace PcTuner.Core.Frames;

/// <summary>
/// A real-time trace session that reports each Present call made through DXGI or Direct3D 9, as (process id,
/// QueryPerformanceCounter ticks, swap chain address). It only listens to events Windows' own graphics libraries write: it never
/// opens, reads or loads anything into the process being watched.
///
/// Checked against Intel PresentMon (PresentData/ETW/Microsoft_Windows_DXGI.h, Microsoft_Windows_D3D9.h,
/// PresentMonTraceSession.cpp and PresentMonTraceConsumer.cpp, main branch, December 2026):
/// - the provider ids, keyword mask and level below are the ones it uses;
/// - DXGI has two "present started" events, Present (42) and PresentMultiplaneOverlay (55), and both count;
/// - a DXGI present made with the DXGI_PRESENT_TEST flag shows nothing (apps use it to ask whether they are
///   visible) and is ignored. That flag is in the event's data, so the header alone is not quite enough;
/// - the data also starts with the swap chain's address, which PresentMon keeps presents apart by, as here.
///
/// Not done here: PresentMon's GPU-busy time, display latency, dropped and generated frames. Those need the
/// graphics kernel's events (Microsoft-Windows-DxgKrnl) and its state tracking, which is most of PresentMon.
/// Games that reach the screen without DXGI or Direct3D 9 (Vulkan and OpenGL without a DXGI swap chain) write
/// none of these events, and some protected games block tracing; both simply show as "no frames".
/// </summary>
internal sealed unsafe class EtwSession : IDisposable
{
    /// <summary>Fixed, so that a session left behind by a collector that was killed can be found and replaced.</summary>
    public const string DefaultName = "PcTuner.Frames";

    /// <summary>Passed to <see cref="SetTarget"/> to hear from every process; for diagnosis only.</summary>
    public const int EveryProcess = -1;

    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const ushort DxgiPresentStart = 42;
    private const ushort DxgiPresentMultiplaneOverlayStart = 55;
    private const ushort D3D9PresentStart = 1;
    private static readonly ushort[] DxgiEvents = [DxgiPresentStart, DxgiPresentMultiplaneOverlayStart];
    private static readonly ushort[] D3D9Events = [D3D9PresentStart];

    // Both providers mark their present events "analytic channel" + "events". Asking for exactly those bits and
    // then filtering by event id is what keeps the Stop events and everything else from being written at all.
    private const ulong PresentKeywords = 0x8000000000000002;
    private const uint DxgiPresentTest = 1;

    // 64 KB buffers flushed once a second: a 1000 fps game writes about 100 KB of these events a second, and
    // the collector only looks once a second anyway. PresentMon uses the same buffer size with far more of them.
    private const uint BufferKb = 64;
    private const uint MinBuffers = 4;
    private const uint MaxBuffers = 16;

    private readonly object _gate = new();
    private readonly string _name;
    private readonly Action<int, long, ulong> _onPresent;
    private readonly ulong _session;
    private readonly Guid _sessionId;
    private ulong _consumer = InvalidTraceHandle;
    private GCHandle _self;
    private Thread? _thread;
    private int _target; // 0: providers off
    private volatile bool _disposed;

    // What the callback has seen, for checking that the filters do their work. Written by the tracing thread
    // only; a reader on another thread may be an event or two behind, which does not matter for a count.
    private long _delivered, _otherProcess, _unwanted, _testPresents, _shortData;

    /// <summary>Counts since the start, in words, for a log line or a diagnostic print.</summary>
    public string Describe() =>
        $"{_delivered} events delivered: {_delivered - _otherProcess - _unwanted - _testPresents} presents, " +
        $"{_otherProcess} from other processes, {_unwanted} of other kinds, {_testPresents} test presents, " +
        $"{_shortData} with less data than expected";

    /// <summary>Why the session stopped by itself, in plain words; null while it runs or after Dispose.</summary>
    public string? Failure { get; private set; }

    private EtwSession(string name, ulong session, Guid sessionId, Action<int, long, ulong> onPresent)
    {
        _name = name;
        _session = session;
        _sessionId = sessionId;
        _onPresent = onPresent;
    }

    /// <summary>
    /// Starts the session with no provider switched on yet. Returns null with the reason when Windows refuses.
    /// </summary>
    /// <param name="onPresent">Called on the session's own thread for each present: process id, QPC ticks, swap chain address (0 if unreadable).</param>
    public static EtwSession? TryStart(Action<int, long, ulong> onPresent, out string? failure, string name = DefaultName)
    {
        failure = null;
        if (IntPtr.Size != 8)
        {
            failure = "Frame capture needs a 64-bit PcTuner.";
            return null;
        }

        try
        {
            uint status = Start(name, out ulong session, out Guid sessionId);
            if (status == AlreadyExists)
            {
                // A collector that was ended from Task Manager leaves its session running; Windows keeps a
                // session until someone stops it. It is ours by name, so stop it and start once more.
                Stop(name);
                status = Start(name, out session, out sessionId);
            }
            if (status != Success)
            {
                failure = Explain(status);
                return null;
            }

            var etw = new EtwSession(name, session, sessionId, onPresent);
            if (etw.Listen() is { } listenFailure)
            {
                Stop(name);
                failure = listenFailure;
                return null;
            }
            return etw;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            failure = "This version of Windows does not have the tracing functions frame capture uses.";
            return null;
        }
    }

    /// <summary>
    /// Chooses whose presents to hear: one process id, 0 for nobody (the providers are switched off, so nothing
    /// is written anywhere and an idle desktop costs nothing), or <see cref="EveryProcess"/>.
    /// </summary>
    public void SetTarget(int pid)
    {
        lock (_gate)
        {
            if (_disposed || Failure is not null || pid == _target) return;
            _target = pid;
            if (pid == 0)
            {
                EnableTraceEx2(_session, Dxgi, ControlDisableProvider, 0, 0, 0, 0, null);
                EnableTraceEx2(_session, D3D9, ControlDisableProvider, 0, 0, 0, 0, null);
                return;
            }

            uint dxgi = Enable(Dxgi, DxgiEvents, pid);
            uint d3d9 = Enable(D3D9, D3D9Events, pid);
            if (dxgi != Success || d3d9 != Success)
                Log.Warn($"Frame capture could not switch on its event sources (DXGI: error {dxgi}, Direct3D 9: error {d3d9}); frame figures may be missing.");
        }
    }

    private uint Enable(Guid provider, ushort[] events, int pid)
    {
        // EVENT_FILTER_EVENT_ID: FilterIn (1 byte), Reserved (1 byte), Count (2 bytes), then the ids.
        ushort* ids = stackalloc ushort[2 + events.Length];
        ids[0] = 1; // FilterIn = TRUE, Reserved = 0
        ids[1] = (ushort)events.Length;
        for (int i = 0; i < events.Length; i++) ids[2 + i] = events[i];

        uint processId = (uint)pid;
        FilterDescriptor* filters = stackalloc FilterDescriptor[2];
        filters[0] = new FilterDescriptor { Ptr = (ulong)ids, Size = (uint)(sizeof(ushort) * (2 + events.Length)), Type = FilterTypeEventId };
        // With a process filter Windows switches the provider on inside that one process only, so every other
        // program that draws (browsers, the desktop's own apps) is not even asked to write events.
        filters[1] = new FilterDescriptor { Ptr = (ulong)&processId, Size = sizeof(uint), Type = FilterTypePid };

        var parameters = new EnableParameters
        {
            Version = EnableParametersVersion2,
            EnableProperty = IgnoreKeywordZero,
            SourceId = _sessionId,
            FilterDescriptors = filters,
            FilterDescriptorCount = pid > 0 ? 2u : 1u,
        };

        // Switched off first, so that the process filter of an earlier call cannot linger. Whether Windows would
        // replace it anyway was not tried; this way was, on the development PC, switching between two apps.
        EnableTraceEx2(_session, provider, ControlDisableProvider, 0, 0, 0, 0, null);
        uint status = EnableTraceEx2(_session, provider, ControlEnableProvider, 0, PresentKeywords, PresentKeywords, 0, &parameters);
        if (status != Success && pid > 0)
        {
            // The process filter is the optional part: without it every process's presents arrive and the
            // callback's own check on the process id throws the others away.
            parameters.FilterDescriptorCount = 1;
            status = EnableTraceEx2(_session, provider, ControlEnableProvider, 0, PresentKeywords, PresentKeywords, 0, &parameters);
        }
        return status;
    }

    private string? Listen()
    {
        _self = GCHandle.Alloc(this);
        fixed (char* name = _name)
        {
            var logfile = new TraceLogfile
            {
                LoggerName = name,
                ProcessTraceMode = ProcessTraceRealTime | ProcessTraceEventRecord | ProcessTraceRawTimestamp,
                EventRecordCallback = &OnEvent,
                Context = GCHandle.ToIntPtr(_self),
            };
            _consumer = OpenTraceW(&logfile);
        }
        if (_consumer == InvalidTraceHandle)
        {
            int error = Marshal.GetLastWin32Error();
            _self.Free();
            return $"Windows started the trace session but would not let PcTuner read it ({Words(error)}).";
        }

        // Below normal: frame figures arriving a moment late matter less than taking time from a game.
        _thread = new Thread(Pump) { IsBackground = true, Name = "Frame capture", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
        return null;
    }

    private void Pump()
    {
        ulong handle = _consumer;
        uint status = ProcessTrace(&handle, 1, IntPtr.Zero, IntPtr.Zero); // returns when the session stops
        if (_disposed) return;

        // Nobody here asked for it to stop. The usual cause is a second collector starting: it takes the session
        // of the same name for itself. Starting again would have the two take it from each other for ever.
        Failure = status == Success
            ? "Frame capture was stopped from outside, most likely by a second PcTuner collector starting. It stays off until the collector is restarted."
            : $"Frame capture stopped unexpectedly ({Words((int)status)}). It stays off until the collector is restarted.";
        Log.Warn(Failure);
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* record)
    {
        // Called by Windows once per event; an exception must not travel back into it.
        try
        {
            if (GCHandle.FromIntPtr(record->UserContext).Target is not EtwSession session || session._disposed) return;

            session._delivered++;
            int target = session._target;
            int pid = (int)record->ProcessId;
            if (target == 0 || (target > 0 && pid != target))
            {
                session._otherProcess++;
                return;
            }

            // Both providers' present events start with the swap chain's address (4 bytes from a 32-bit program,
            // else 8). It is only a number to tell one swap chain's presents from another's; nothing is read
            // through it.
            ushort id = record->EventId;
            int pointer = (record->Flags & HeaderFlag32Bit) != 0 ? 4 : 8;
            ulong swapChain = record->UserDataLength < pointer ? 0
                : pointer == 4 ? Unsafe.ReadUnaligned<uint>(record->UserData) : Unsafe.ReadUnaligned<ulong>(record->UserData);
            if (record->ProviderId == Dxgi)
            {
                if (id is not (DxgiPresentStart or DxgiPresentMultiplaneOverlayStart))
                {
                    session._unwanted++;
                    return;
                }

                // After the address come the present flags.
                if (record->UserDataLength < pointer + sizeof(uint))
                {
                    session._shortData++; // counted as a present: better one too many than a missing frame
                }
                else if ((Unsafe.ReadUnaligned<uint>(record->UserData + pointer) & DxgiPresentTest) != 0)
                {
                    session._testPresents++;
                    return;
                }
            }
            else if (record->ProviderId != D3D9 || id != D3D9PresentStart)
            {
                session._unwanted++;
                return;
            }

            session._onPresent(pid, record->TimeStamp, swapChain);
        }
        catch (Exception)
        {
        }
    }

    private static uint Start(string name, out ulong session, out Guid sessionId)
    {
        var block = NewProperties(name);
        try
        {
            var properties = (TraceProperties*)block;
            properties->WnodeClientContext = ClockQpc;
            properties->BufferSizeKb = BufferKb;
            properties->MinimumBuffers = MinBuffers;
            properties->MaximumBuffers = MaxBuffers;
            properties->LogFileMode = RealTimeMode; // delivered to this process only; no file is written
            properties->FlushTimerSeconds = 1;
            uint status = StartTraceW(out session, name, properties);
            sessionId = properties->WnodeGuid;
            return status;
        }
        finally
        {
            NativeMemory.Free(block);
        }
    }

    private static uint Stop(string name)
    {
        var block = NewProperties(name);
        try
        {
            return ControlTraceW(0, name, (TraceProperties*)block, ControlStop);
        }
        finally
        {
            NativeMemory.Free(block);
        }
    }

    private static void* NewProperties(string name)
    {
        // Windows writes the session name (and a file name, unused here) after the structure.
        nuint size = (nuint)(TraceProperties.Size + 2 * sizeof(char) * (name.Length + 1) + 2 * sizeof(char) * 260);
        void* block = NativeMemory.AllocZeroed(size);
        var properties = (TraceProperties*)block;
        properties->WnodeBufferSize = (uint)size;
        properties->WnodeFlags = WnodeFlagTracedGuid;
        properties->LoggerNameOffset = TraceProperties.Size;
        properties->LogFileNameOffset = (uint)(TraceProperties.Size + sizeof(char) * (name.Length + 1));
        return block;
    }

    private static string Explain(uint status) => status switch
    {
        AccessDenied =>
            "Windows refused to start frame capture (access denied). It is allowed for administrators and for members " +
            "of the Performance Log Users group; after being added to the group, sign out and in again.",
        NoSystemResources =>
            "Windows has no trace session to spare for frame capture (it allows 64 at once and other tools hold them).",
        _ => $"Windows could not start frame capture ({Words((int)status)}).",
    };

    private static string Words(int error) => $"error {error}: {new Win32Exception(error).Message}";

    /// <summary>Stops the session and waits briefly for its thread. Never throws.</summary>
    public void Dispose()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
            }

            // Stopping the session is what makes ProcessTrace return; if it had already stopped by itself the
            // name may by now belong to another collector, whose session must be left alone.
            if (Failure is null) Stop(_name);
            if (_consumer != InvalidTraceHandle) CloseTrace(_consumer);

            // If the thread does not come back in time, the handle it may still use is left allocated: a few
            // bytes kept are better than a callback into freed memory.
            if (_thread is null || _thread.Join(TimeSpan.FromSeconds(3)))
            {
                if (_self.IsAllocated) _self.Free();
            }
            else
            {
                Log.Warn("Frame capture's thread did not stop within 3 s; it is left to end with the process.");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error("stopping frame capture failed", e);
        }
    }
}
