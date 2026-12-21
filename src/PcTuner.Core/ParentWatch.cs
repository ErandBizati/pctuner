using System.ComponentModel;
using System.Diagnostics;

namespace PcTuner.Core;

/// <summary>
/// Lets the collector notice that the dashboard which started it is gone. The dashboard stops its collector
/// when its window closes, but not when it is ended from Task Manager or crashes, so the collector has to
/// look after itself or it would keep sampling with nobody watching.
/// </summary>
public static class ParentWatch
{
    /// <summary>The process id after <c>--parent</c>, or null for a collector started by hand, which runs until stopped.</summary>
    public static int? PidFrom(string[] args)
    {
        int at = Array.IndexOf(args, "--parent");
        return at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int pid) && pid > 0 ? pid : null;
    }

    /// <summary>
    /// Completes when the parent has exited: at once when it is already gone. Never completes when the
    /// process cannot be watched, because stopping a collector someone is using is the worse mistake.
    /// </summary>
    /// <param name="childStarted">
    /// When the child started. Process ids are reused, so a "parent" that is younger than its child is some
    /// other process that has been given the number since.
    /// </param>
    public static async Task ExitedAsync(int pid, DateTime childStarted, CancellationToken stop)
    {
        Process parent;
        try
        {
            parent = Process.GetProcessById(pid);
        }
        catch (ArgumentException)
        {
            return; // no such process
        }

        using (parent)
        {
            try
            {
                if (parent.StartTime > childStarted) return;
                await parent.WaitForExitAsync(stop);
            }
            catch (InvalidOperationException)
            {
                // It exited between being found and being asked.
            }
            catch (Win32Exception e)
            {
                Log.Warn($"cannot watch the dashboard (pid {pid}), so this collector will not stop with it: {e.Message}");
                await Task.Delay(Timeout.Infinite, stop);
            }
        }
    }
}
