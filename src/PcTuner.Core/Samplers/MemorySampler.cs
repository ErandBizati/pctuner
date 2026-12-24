using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using PcTuner.Core.Native;

namespace PcTuner.Core.Samplers;

/// <summary>Physical memory and commit charge. Commit against its limit is the real "out of memory" signal on Windows.</summary>
public sealed class MemorySampler : ISampler
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInformation
    {
        public uint Size;
        public nuint CommitTotal, CommitLimit, CommitPeak;
        public nuint PhysicalTotal, PhysicalAvailable, SystemCache;
        public nuint KernelTotal, KernelPaged, KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    [DllImport("kernel32.dll", EntryPoint = "K32GetPerformanceInfo", SetLastError = true)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation info, uint size);

    public void Sample(Snapshot snapshot, double elapsedSeconds)
    {
        if (!GetPerformanceInfo(out var info, (uint)Marshal.SizeOf<PerformanceInformation>())) return;

        long page = (long)info.PageSize;
        snapshot.Memory.TotalBytes = (long)info.PhysicalTotal * page;
        snapshot.Memory.AvailableBytes = (long)info.PhysicalAvailable * page;
        snapshot.Memory.CommitBytes = (long)info.CommitTotal * page;
        snapshot.Memory.CommitLimitBytes = (long)info.CommitLimit * page;
        snapshot.Memory.CommitPeakBytes = (long)info.CommitPeak * page;
        snapshot.Memory.KernelBytes = (long)(info.KernelPaged + info.KernelNonpaged) * page;
        SamplePageFiles(snapshot.Memory, page);

        // The setting only takes effect at a restart, so reading it once a minute is plenty.
        if (_untilSettingRead-- <= 0)
        {
            _managed = ReadManaged();
            _untilSettingRead = 60;
        }
        snapshot.Memory.PageFileManaged = _managed;

        // The page lists move slowly and nothing is decided on them, so they are read every few samples.
        if (_lists is not null && _untilListsRead-- <= 0)
        {
            _lists.Sample(snapshot, elapsedSeconds);
            _free = _lists.Read(_freeCounter, allowAbove100: true);
            _modified = _lists.Read(_modifiedCounter, allowAbove100: true);
            _untilListsRead = ListsEverySamples - 1;
        }
        if (_free is { } free) snapshot.Memory.FreeBytes = Math.Min((long)free, snapshot.Memory.AvailableBytes);
        if (_modified is { } modified) snapshot.Memory.ModifiedBytes = (long)modified;
    }

    /// <summary>How often the free and modified page lists are read, in samples.</summary>
    public const int ListsEverySamples = 5;
    // A query of its own, so that it is collected on its own cadence and not with the collector's every second.
    private readonly Native.PdhQuery? _lists;
    private readonly IntPtr? _freeCounter, _modifiedCounter;
    private int _untilListsRead;
    private double? _free, _modified;

    /// <param name="pageLists">
    /// Also read how much memory is free and how much is waiting to be written out, from Windows' counters.
    /// What is available and not free is standby (cached). Off for callers that only want the basics.
    /// </param>
    public MemorySampler(bool pageLists = true)
    {
        if (!pageLists) return;
        try
        {
            _lists = new Native.PdhQuery();
            _freeCounter = _lists.TryAdd(@"\Memory\Free & Zero Page List Bytes");
            _modifiedCounter = _lists.TryAdd(@"\Memory\Modified Page List Bytes");
        }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
        {
            _lists = null;
        }
    }

    private const int SystemPageFileInformation = 18;
    private readonly byte[] _pageFiles = new byte[8192];
    private int _untilSettingRead;
    private bool? _managed;

    /// <summary>Adds up the page files' sizes. Each entry: offset of the next, pages in total, pages in use.</summary>
    private void SamplePageFiles(MemoryInfo memory, long page)
    {
        var handle = GCHandle.Alloc(_pageFiles, GCHandleType.Pinned);
        try
        {
            IntPtr entry = handle.AddrOfPinnedObject();
            if (Ntdll.NtQuerySystemInformation(SystemPageFileInformation, entry, _pageFiles.Length, out int length) != 0 || length < 16) return;

            while (true)
            {
                memory.PageFileBytes += (uint)Marshal.ReadInt32(entry, 4) * page;
                memory.PageFileUsedBytes += (uint)Marshal.ReadInt32(entry, 8) * page;
                int next = Marshal.ReadInt32(entry, 0);
                if (next == 0) return;
                entry += next;
            }
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>
    /// A page file setting is "path initial maximum" in megabytes. Windows sizes the file itself when the
    /// numbers are missing or 0, and when the path starts with "?" (automatic for all drives).
    /// </summary>
    public static bool? IsManaged(string[]? entries)
    {
        var set = entries?.Where(e => !string.IsNullOrWhiteSpace(e)).ToList();
        if (set is null) return null;

        return set.Exists(e =>
        {
            string[] parts = e.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return e.StartsWith('?') || parts.Length < 3 || (parts[^1] == "0" && parts[^2] == "0");
        });
    }

    private static bool? ReadManaged()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management");
            return IsManaged(key?.GetValue("PagingFiles") as string[]);
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public void Dispose() => _lists?.Dispose();
}
