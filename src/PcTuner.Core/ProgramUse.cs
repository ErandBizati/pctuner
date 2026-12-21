namespace PcTuner.Core;

/// <summary>
/// What one program holds and is doing, added up over all its processes. A browser or an editor is dozens of
/// processes, so the process list alone cannot say what "Chrome" costs.
/// </summary>
public sealed class ProgramUse
{
    public string Name { get; set; } = "";
    public int Processes { get; set; }
    /// <summary>
    /// Private commit: memory Windows has promised to this program alone, whether or not it is in RAM. This is
    /// what counts against the commit limit.
    /// </summary>
    public long PrivateBytes { get; set; }
    /// <summary>
    /// What is in RAM now, summed over its processes. Pages shared between them are counted once for each, so
    /// for a program with many processes this can exceed its commit.
    /// </summary>
    public long WorkingSetBytes { get; set; }
    public int Handles { get; set; }
    public long VramBytes { get; set; }

    // Smoothed over several seconds, so they can be read; see ProgramTracker.
    public double CpuPercent { get; set; }
    public double GpuPercent { get; set; }
    public double ReadBytesPerSec { get; set; }
    public double WriteBytesPerSec { get; set; }

    /// <summary>How much its commit changed over the last <see cref="ChangeMinutes"/>; zero until there is a minute of history.</summary>
    public long ChangeBytes { get; set; }
    public double ChangeMinutes { get; set; }

    /// <summary>Its largest processes by commit.</summary>
    public List<ProcessPart> Largest { get; set; } = [];
}

/// <summary>One of a program's processes, for the breakdown shown when a program is opened.</summary>
public sealed class ProcessPart
{
    public int Pid { get; set; }
    public long PrivateBytes { get; set; }
    public long WorkingSetBytes { get; set; }
    public double CpuPercent { get; set; }
    public int Handles { get; set; }
}

/// <summary>Puts a program's readings into words, the way the memory view shows them.</summary>
public static class ProgramActivity
{
    public const double CpuMin = 0.5;          // percent of the whole CPU
    public const double GpuMin = 1;            // percent of one engine
    public const double RateMin = 100 * 1024;  // bytes per second
    public const long ChangeMin = 64L << 20;   // commit gained or given back over the window
    public const double ChangeMinMinutes = 3;  // anything shorter is a program settling down

    /// <summary>Whatever it is doing that is worth reporting, or "idle".</summary>
    public static string Describe(ProgramUse use)
    {
        var parts = new List<string>();
        if (use.ChangeMinutes >= ChangeMinMinutes && Math.Abs(use.ChangeBytes) >= ChangeMin)
            parts.Add(use.ChangeBytes > 0 ? "growing" : "releasing");
        if (use.CpuPercent >= CpuMin) parts.Add($"CPU {use.CpuPercent:0.#}%");
        if (use.GpuPercent >= GpuMin) parts.Add($"GPU {use.GpuPercent:0}%");
        double io = use.ReadBytesPerSec + use.WriteBytesPerSec;
        if (io >= RateMin) parts.Add($"{(use.WriteBytesPerSec >= use.ReadBytesPerSec ? "writing" : "reading")} {Rate(io)}");
        return parts.Count == 0 ? "idle" : string.Join(", ", parts);
    }

    private static string Rate(double bytes) => bytes >= 1 << 20 ? $"{bytes / (1 << 20):0.0} MB/s" : $"{bytes / 1024:0} KB/s";
}
