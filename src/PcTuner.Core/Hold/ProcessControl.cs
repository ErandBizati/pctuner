using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PcTuner.Core.Hold;

/// <summary>One process, opened with just the rights a hold needs. Disposing it closes the handle and changes nothing.</summary>
public interface IHeldProcess : IDisposable
{
    int Pid { get; }
    /// <summary>When it started, in the kernel's units. With the pid this names one process for good.</summary>
    long CreateTime { get; }
    /// <summary>The Windows session it runs in. Session 0 is services.</summary>
    int SessionId { get; }
    long WorkingSetBytes { get; }
    /// <summary>The file name of what this handle really is, read from the handle itself; empty when it cannot be read.</summary>
    string ImageName { get; }
    /// <summary>True once it has ended, even if something still keeps its id alive.</summary>
    bool HasExited { get; }
    bool Suspend();
    bool Resume();
    /// <summary>Asks Windows to take its pages out of RAM. They stay its own and come back when it touches them.</summary>
    bool Trim();
}

/// <summary>What the hold engine may do to the machine. Behind an interface so the engine is tested without touching a process.</summary>
public interface IProcessControl
{
    int OwnPid { get; }
    int OwnSession { get; }
    /// <summary>Ids of every process whose file name is <paramref name="fileName"/>, now.</summary>
    IReadOnlyList<int> Find(string fileName);
    /// <summary>The file name of a process ("chrome.exe"), or null when it is gone or cannot be read.</summary>
    string? NameOf(int pid);
    /// <summary>False only when no process has this id. A process that cannot be opened still exists.</summary>
    bool Exists(int pid);
    /// <summary>Opens a process for holding, or null when Windows refuses (it is gone, elevated, or protected).</summary>
    IHeldProcess? Open(int pid);
}

/// <summary>
/// The real thing. A process is suspended with NtSuspendProcess, which stops every thread in it at once and
/// keeps a count, so a resume undoes exactly one suspend. Nothing here ends a process or writes to its
/// memory: the only rights asked for are to suspend and resume, to read basic facts, and to set its
/// working-set quota (which is what trimming needs).
/// </summary>
public sealed class WindowsProcessControl : IProcessControl
{
    private const uint SuspendResume = 0x0800, QueryLimited = 0x1000, SetQuota = 0x0100;

    public int OwnPid => Environment.ProcessId;
    public int OwnSession { get; } = ProcessIdToSessionId((uint)Environment.ProcessId, out uint s) ? (int)s : -1;

    public IReadOnlyList<int> Find(string fileName)
    {
        var found = new List<int>();
        using var snapshot = CreateToolhelp32Snapshot(2 /* processes */, 0);
        if (snapshot.IsInvalid) return found;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
        {
            if (string.Equals(entry.ExeFile, fileName, StringComparison.OrdinalIgnoreCase)) found.Add((int)entry.ProcessId);
        }
        return found;
    }

    public string? NameOf(int pid)
    {
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) return null;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        for (bool more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry))
        {
            if (entry.ProcessId == (uint)pid) return entry.ExeFile;
        }
        return null;
    }

    public bool Exists(int pid)
    {
        using var handle = OpenProcess(QueryLimited, false, (uint)pid);
        // "The parameter is incorrect" is what Windows says for an id nothing has; anything else is a refusal.
        return !handle.IsInvalid || Marshal.GetLastWin32Error() != 87;
    }

    public IHeldProcess? Open(int pid)
    {
        if (pid <= 4) return null; // the idle and System processes are never anyone's to hold
        var handle = OpenProcess(SuspendResume | QueryLimited | SetQuota, false, (uint)pid);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        if (!GetProcessTimes(handle, out long created, out _, out _, out _) || !ProcessIdToSessionId((uint)pid, out uint session))
        {
            handle.Dispose();
            return null;
        }
        return new Held(handle, pid, created, (int)session);
    }

    // The name comes from the handle, so it is the name of the very process that will be stopped, whatever
    // has happened to its id since it was listed. A short (8.3) path is widened first.
    private static string ImageNameOf(SafeProcessHandle handle)
    {
        var path = new char[1024];
        uint length = (uint)path.Length;
        if (!QueryFullProcessImageNameW(handle, 0, path, ref length) || length == 0) return "";
        string full = new(path, 0, (int)length);
        var wide = new char[1024];
        uint got = GetLongPathNameW(full, wide, (uint)wide.Length);
        if (got > 0 && got < wide.Length) full = new string(wide, 0, (int)got);
        int cut = full.LastIndexOfAny(['\\', '/']);
        return cut < 0 ? full : full[(cut + 1)..];
    }

    private sealed class Held(SafeProcessHandle handle, int pid, long createTime, int session) : IHeldProcess
    {
        // Read on first use: only a new hold needs it, and it can touch the disk.
        private string? _imageName;
        public string ImageName => _imageName ??= ImageNameOf(handle);
        public bool HasExited => GetExitCodeProcess(handle, out uint code) && code != 259; // 259: still running
        public int Pid => pid;
        public long CreateTime => createTime;
        public int SessionId => session;

        public long WorkingSetBytes
        {
            get
            {
                var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
                return K32GetProcessMemoryInfo(handle, ref counters, counters.Size) ? (long)counters.WorkingSetSize : 0;
            }
        }

        public bool Suspend() => NtSuspendProcess(handle) >= 0;
        public bool Resume() => NtResumeProcess(handle) >= 0;
        public bool Trim() => K32EmptyWorkingSet(handle);
        public void Dispose() => handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, [Out] char[] name, ref uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetLongPathNameW(string shortPath, [Out] char[] longPath, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);
    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")]
    private static extern bool K32EmptyWorkingSet(SafeProcessHandle process);
    [DllImport("kernel32.dll")]
    private static extern bool K32GetProcessMemoryInfo(SafeProcessHandle process, ref MemoryCounters counters, uint size);
    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(SafeProcessHandle process);
    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(SafeProcessHandle process);
}
