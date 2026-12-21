namespace PcTuner.Core.Metrics;

// Wire types for "look up any figure and compare it with another". The collector records; the dashboard
// asks. Ids are stable text so they can be typed, saved and compared:
//
//   system metrics    "cpu.total", "cpu.core.3", "cpu.clock", "cpu.dpc", "cpu.switches",
//                     "mem.used", "mem.commit", "mem.faults", "gpu.0.util", "gpu.0.vram", "gpu.0.temp",
//                     "gpu.0.power", "disk.C.busy", "disk.C.read", "disk.C.write", "net.recv", "net.send",
//                     "frames.fps", "frames.low", "frames.p99"
//   program metrics   "app:<file name>:<what>", e.g. "app:chrome.exe:private". <what> is one of
//                     cpu, gpu, private, workingset, vram, handles, read, write, faults, processes.
//                     A program is every process with that file name, added up.

/// <summary>What a metric measures, for search and for labelling an axis.</summary>
public sealed class MetricInfo
{
    public string Id { get; set; } = "";
    /// <summary>"CPU, all threads", "chrome: private memory".</summary>
    public string Name { get; set; } = "";
    /// <summary>"%", "bytes", "bytes/s", "°C", "W", "fps", "ms", "count", "MHz", "/s".</summary>
    public string Unit { get; set; } = "";
    /// <summary>"Processor", "Memory", "Graphics", "Disks", "Network", "Frames", "Programs".</summary>
    public string Group { get; set; } = "";
    /// <summary>One sentence: what it is and what it is not. Shown under a search result.</summary>
    public string About { get; set; } = "";
    /// <summary>Extra words a search should match: "ram", "page file", "vram"...</summary>
    public string Keywords { get; set; } = "";
    /// <summary>The newest value, or null when there is none right now.</summary>
    public double? Latest { get; set; }
}

/// <summary>Everything that can be looked up right now. Sent now and then, like the other slow parts.</summary>
public sealed class CatalogInfo
{
    public List<MetricInfo> Metrics { get; set; } = [];
    /// <summary>How far back each tier goes: seconds kept at one point a second, minutes at one a minute.</summary>
    public int SecondsKept { get; set; }
    public int MinutesKept { get; set; }
}

/// <summary>One recorded metric over a stretch of time. NaN where nothing was recorded.</summary>
public sealed class Series
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public float[] Values { get; set; } = [];
    public double Min { get; set; }
    public double Max { get; set; }
    public double Mean { get; set; }
}

/// <summary>The answer to a query: the same time axis for every series asked for.</summary>
public sealed class SeriesSet
{
    public DateTimeOffset Start { get; set; }
    public double StepSeconds { get; set; }
    public List<Series> Series { get; set; } = [];
    /// <summary>Ids asked for that are not on record, so the screen can say so and not draw an empty line.</summary>
    public List<string> Unknown { get; set; } = [];
}
