using System.Text.Json.Serialization;

namespace PcTuner.Core.Why;

// Wire types: a dashboard of another build must still read them, so fields are only ever added.

/// <summary>
/// Who is using the processor and the graphics card, added up by program over every process, with the totals
/// the shares belong to. Made by the collector once a sample from the whole process list, because the list
/// it sends is cut down to the busiest processes and a program of many small ones would be missing.
/// </summary>
public sealed class UseInfo
{
    /// <summary>The heaviest programs on the processor, on the graphics card and in its memory; no particular order.</summary>
    public List<ProgramShare> Programs { get; set; } = [];

    /// <summary>
    /// Load on each kind of graphics engine (indexed by <see cref="GpuEngineKind"/>), added up over every
    /// process and steadied over a few seconds. This is Windows' count, the one Task Manager shows; a driver's
    /// own "load" figure is counted differently and need not agree. Empty when no process used the card.
    /// </summary>
    public double[] GpuEngines { get; set; } = [];
    /// <summary>The same over about the last minute.</summary>
    public double[] GpuEnginesMinute { get; set; } = [];

    /// <summary>The processor time of every process added up, steadied over a few seconds: what programs account for.</summary>
    public double CpuPrograms { get; set; }
    public double CpuProgramsMinute { get; set; }
    /// <summary>The processor as a whole over about the last minute.</summary>
    public double CpuMinute { get; set; }

    /// <summary>The program whose window is in front, as a file name; "" when there is none or it is not known.</summary>
    public string Foreground { get; set; } = "";
    /// <summary>How many seconds the "last minute" figures have behind them: under 60 just after the collector started.</summary>
    public double MinuteSeconds { get; set; }
}

/// <summary>One program's use of the processor and the graphics card, over all its processes.</summary>
public sealed class ProgramShare
{
    public string Name { get; set; } = "";
    public int Processes { get; set; }
    /// <summary>Share of the whole processor, steadied over a few seconds.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double Cpu { get; set; }
    /// <summary>The same over about the last minute.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double CpuMinute { get; set; }
    /// <summary>
    /// Its load on each kind of graphics engine (indexed by <see cref="GpuEngineKind"/>), steadied over a few
    /// seconds. Null when it has not used the card lately.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double[]? Engines { get; set; }
    /// <summary>Its busiest engine over about the last minute.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public double GpuMinute { get; set; }
    /// <summary>Dedicated memory on the graphics card.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public long VramBytes { get; set; }

    /// <summary>Its busiest engine now: the figure Task Manager's GPU column shows.</summary>
    [JsonIgnore] public double Gpu => GpuEngines.Busiest(Engines).Percent;
}
