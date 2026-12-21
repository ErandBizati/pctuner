using PcTuner.Core;

namespace PcTuner.App;

/// <summary>
/// Decides the order of the process table. Raw CPU figures jitter every second, and a table that re-sorted on
/// them would have rows swapping places constantly; animating that would turn noise into motion. So the order
/// follows a smoothed figure, and a row only overtakes the one above it once it is clearly ahead.
/// </summary>
public sealed class ProcessRanker
{
    private const double Smoothing = 0.35;    // weight of the newest sample in the running average
    private const double OvertakeRatio = 1.2; // must exceed the row above by 20%...
    private const double OvertakeMargin = 0.3; // ...and by this many percentage points

    private readonly Dictionary<int, double> _smoothed = [];
    private readonly List<int> _order = [];

    /// <summary>Returns the processes in display order.</summary>
    public List<ProcessInfo> Rank(List<ProcessInfo> processes)
    {
        var byPid = new Dictionary<int, ProcessInfo>(processes.Count);
        foreach (var process in processes) byPid[process.Pid] = process;

        _order.RemoveAll(pid => !byPid.ContainsKey(pid));
        foreach (var gone in _smoothed.Keys.Where(pid => !byPid.ContainsKey(pid)).ToList()) _smoothed.Remove(gone);

        // Newcomers start at their current reading and join in that order, below everything already ranked.
        foreach (var process in processes.OrderByDescending(p => p.CpuPercent))
        {
            if (_smoothed.TryGetValue(process.Pid, out double previous))
            {
                _smoothed[process.Pid] = previous + Smoothing * (process.CpuPercent - previous);
            }
            else
            {
                _smoothed[process.Pid] = process.CpuPercent;
                _order.Add(process.Pid);
            }
        }

        for (int i = 1; i < _order.Count; i++)
        {
            for (int j = i; j > 0 && Overtakes(_order[j], _order[j - 1]); j--)
                (_order[j], _order[j - 1]) = (_order[j - 1], _order[j]);
        }

        return _order.ConvertAll(pid => byPid[pid]);
    }

    private bool Overtakes(int lower, int upper) =>
        _smoothed[lower] > _smoothed[upper] * OvertakeRatio + OvertakeMargin;
}
