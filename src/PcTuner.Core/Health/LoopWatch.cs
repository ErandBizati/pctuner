using System.Diagnostics;
using System.Runtime.InteropServices;
using PcTuner.Core.Native;

namespace PcTuner.Core.Health;

/// <summary>A process seen to start, as the loop watch records it.</summary>
public sealed record SeenStart(int Pid, string Name, string ParentName, string? Path, double LivedSeconds);

/// <summary>
/// Notices programs that are started over and over because they keep failing: a helper that dies within
/// milliseconds is never in a process list that is read once a second. Every few minutes it reads the
/// list quickly for a few seconds, which is cheap because it is rare.
/// </summary>
public sealed class LoopWatch
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(3);
    public const int BurstSeconds = 8;
    private const int PollMilliseconds = 40; // a failing helper was seen to live about 110 ms
    private const double ShortLived = 4; // seconds

    private const int WindowBursts = 5;   // a quarter of an hour
    private const int BurstsNeeded = 3;   // short-lived starts in at least this many of them
    private const int StartsNeeded = 4;

    // What legitimately starts in quick succession: shells, build tools, package managers, test runners and
    // Windows' own helpers. A loop among these is work being done, not a fault.
    private static readonly HashSet<string> BusyParents = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash.exe", "sh.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "wsl.exe", "claude.exe", "node.exe", "python.exe", "git.exe",
        "msbuild.exe", "dotnet.exe", "cargo.exe", "rustc.exe", "make.exe", "ninja.exe", "cmake.exe", "devenv.exe", "Code.exe",
        "npm.exe", "java.exe", "gradle.exe", "steam.exe", "msedge.exe", "chrome.exe", "firefox.exe", "explorer.exe", "svchost.exe",
        "services.exe", "com.docker.backend.exe", "docker.exe", "MsMpEng.exe", "TiWorker.exe", "msiexec.exe",
        "PcTuner.App.exe", "PcTuner.Service.exe",
    };
    private static readonly HashSet<string> BusyPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "conhost.exe", "cmd.exe", "git.exe", "bash.exe", "sh.exe", "svchost.exe", "dllhost.exe", "RuntimeBroker.exe", "WerFault.exe",
        "backgroundTaskHost.exe", "SearchProtocolHost.exe", "SearchFilterHost.exe", "WmiPrvSE.exe", "consent.exe", "smartscreen.exe",
    };

    private readonly List<List<SeenStart>> _bursts = [];

    /// <summary>Adds what one burst saw and returns the programs that look like they are failing over and over.</summary>
    /// <param name="seconds">How long the burst looked for.</param>
    public List<LoopFinding> Add(List<SeenStart> seen, double seconds)
    {
        _bursts.Add(seen);
        if (_bursts.Count > WindowBursts) _bursts.RemoveAt(0);

        var found = new List<LoopFinding>();
        var groups = _bursts.SelectMany((burst, i) => burst.Where(IsSuspect).Select(s => (Start: s, Burst: i)))
            .GroupBy(x => x.Start.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups)
        {
            var starts = g.Select(x => x.Start).ToList();
            int bursts = g.Select(x => x.Burst).Distinct().Count();
            // One parent throughout: a program many others use is ordinary traffic, one program's own helper
            // failing is a loop.
            var parents = starts.Select(s => s.ParentName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (bursts < BurstsNeeded || starts.Count < StartsNeeded || parents.Count != 1) continue;

            double perMinute = starts.Count / (_bursts.Count * seconds) * 60;
            found.Add(new LoopFinding(g.Key, parents[0], starts.Select(s => s.Path).FirstOrDefault(p => p is not null), perMinute,
                starts.Max(s => s.LivedSeconds)));
        }
        return found;
    }

    private static bool IsSuspect(SeenStart s) =>
        // Without a parent there is nobody to say it belongs to: usually a script's leftovers.
        s.LivedSeconds < ShortLived && s.ParentName.Length > 0 && !BusyParents.Contains(s.ParentName) && !BusyPrograms.Contains(s.Name);

    /// <summary>Reads the process list quickly for a few seconds and returns what started and ended within it.</summary>
    public static List<SeenStart> Burst(CancellationToken stop, int seconds = BurstSeconds)
    {
        var seen = new List<SeenStart>();
        var known = new Dictionary<(int Pid, long Created), (string Name, int Parent)>();
        var fresh = new Dictionary<(int Pid, long Created), (string Name, string Parent, string? Path, long FirstTicks)>();
        IntPtr buffer = Marshal.AllocHGlobal(4 << 20);
        try
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds && !stop.IsCancellationRequested)
            {
                long now = DateTime.UtcNow.ToFileTimeUtc();
                var current = Read(buffer, 4 << 20, known);
                if (current is null) break;

                if (known.Count == 0)
                {
                    foreach (var (key, value) in current) known[key] = value;
                }
                else
                {
                    foreach (var (key, value) in current)
                    {
                        if (known.ContainsKey(key)) continue;
                        known[key] = value;
                        string parent = current.Where(x => x.Key.Pid == value.Parent).Select(x => x.Value.Name).FirstOrDefault("");
                        // The path can only be asked for while it is still there, so it is asked for at once.
                        fresh[key] = (value.Name, parent, ImagePath(key.Pid), key.Created);
                    }
                    foreach (var key in fresh.Keys.Where(k => !current.ContainsKey(k)).ToList())
                    {
                        var f = fresh[key];
                        fresh.Remove(key);
                        seen.Add(new SeenStart(key.Pid, f.Name, f.Parent, f.Path, (now - f.FirstTicks) / 1e7));
                    }
                }
                Thread.Sleep(PollMilliseconds);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return seen;
    }

    private static Dictionary<(int Pid, long Created), (string Name, int Parent)>? Read(
        IntPtr buffer, int size, Dictionary<(int Pid, long Created), (string Name, int Parent)> known)
    {
        if (Ntdll.NtQuerySystemInformation(Ntdll.SystemProcessInformation, buffer, size, out _) != 0) return null;

        var result = new Dictionary<(int, long), (string, int)>(700);
        for (IntPtr entry = buffer; ;)
        {
            int pid = (int)Marshal.ReadInt64(entry, 0x50);
            if (pid != 0)
            {
                var key = (pid, Marshal.ReadInt64(entry, 0x20));
                if (!known.TryGetValue(key, out var value))
                {
                    int bytes = (ushort)Marshal.ReadInt16(entry, 0x38);
                    IntPtr text = Marshal.ReadIntPtr(entry, 0x40);
                    value = (bytes > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, bytes / 2) : "System", (int)Marshal.ReadInt64(entry, 0x58));
                }
                result[key] = value;
            }
            int next = Marshal.ReadInt32(entry, 0);
            if (next == 0) return result;
            entry += next;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessIdInformation
    {
        public IntPtr ProcessId;
        public ushort Length, MaximumLength;
        public IntPtr Buffer;
    }

    /// <summary>A process's file, asked of the system by id, which does not open the process.</summary>
    private static string? ImagePath(int pid)
    {
        const int SystemProcessIdInformation = 88;
        IntPtr text = Marshal.AllocHGlobal(1024);
        IntPtr info = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessIdInformation>());
        try
        {
            var request = new ProcessIdInformation { ProcessId = pid, Length = 0, MaximumLength = 1024, Buffer = text };
            Marshal.StructureToPtr(request, info, false);
            if (Ntdll.NtQuerySystemInformation(SystemProcessIdInformation, info, Marshal.SizeOf<ProcessIdInformation>(), out _) != 0) return null;
            var reply = Marshal.PtrToStructure<ProcessIdInformation>(info);
            return DosPath(Marshal.PtrToStringUni(text, reply.Length / 2));
        }
        finally
        {
            Marshal.FreeHGlobal(text);
            Marshal.FreeHGlobal(info);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDevice(string device, char[] target, int size);

    /// <summary>"\Device\HarddiskVolume3\..." to "C:\...".</summary>
    private static string? DosPath(string nt)
    {
        foreach (var drive in Environment.GetLogicalDrives())
        {
            var target = new char[512];
            if (QueryDosDevice(drive[..2], target, target.Length) == 0) continue;
            string device = new string(target, 0, Math.Max(0, Array.IndexOf(target, '\0')));
            if (device.Length > 0 && nt.StartsWith(device + "\\", StringComparison.OrdinalIgnoreCase)) return drive[..2] + nt[device.Length..];
        }
        return null;
    }
}

/// <summary>A program that keeps being started and keeps ending at once.</summary>
public sealed record LoopFinding(string Name, string Parent, string? Path, double PerMinute, double LongestSeconds);
