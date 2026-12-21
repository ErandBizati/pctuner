using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace PcTuner.Core.Metrics;

/// <summary>
/// Every figure that can be looked up, and the only place an id is turned into something that reads a
/// snapshot. Ids arrive from another process (the dashboard, a saved watch, a file on disk), so nothing here
/// trusts them: <see cref="TryParse"/> accepts the exact spellings below and refuses everything else.
///
///   system    cpu.total  cpu.core.N  cpu.clock  cpu.dpc  cpu.switches  cpu.limit  cpu.queue  cpu.temp
///             mem.used  mem.available  mem.commit  mem.limit  mem.private  mem.kernel  mem.shared
///             mem.pagefile  mem.faults
///             gpu.N.util  .vram  .temp  .power  .fan  .encode  .decode  .clock
///             disk.X.busy  .read  .write  .queue      X is the drive letter, or the disk's number when it has none
///             net.recv  net.send
///             frames.fps  .low  .p99  .median  .worst  .stutters
///             self.cpu  self.memory  self.sample
///   program   app:&lt;file name&gt;:&lt;what&gt;, what being one of <see cref="ProgramMeasure"/> in lower case
///
/// System ids are case-sensitive and have one spelling each. A program's file name is matched without regard
/// to case, as Windows does.
/// </summary>
public static class MetricCatalog
{
    /// <summary>Longest id accepted. Longer text is refused before it is looked at.</summary>
    public const int MaxIdLength = 96;
    /// <summary>Logical processors that get a series each. Processors past this are in cpu.total only.</summary>
    public const int MaxCores = 64;
    public const int MaxGpus = 4;
    /// <summary>Disks of one PC that get series. A ninth disk is not recorded.</summary>
    public const int MaxDisks = 8;
    /// <summary>A disk without a drive letter is named by its number, which must be below this.</summary>
    public const int MaxDiskIndex = 32;

    public const string ProgramPrefix = "app:";
    public const int MeasureCount = 10;
    /// <summary>What is left of <see cref="MaxIdLength"/> for the file name once "app:" and the longest ":what" are taken off.</summary>
    public const int MaxProgramNameLength = MaxIdLength - 4 - 1 - 10;

    public const string Processor = "Processor", Memory = "Memory", Graphics = "Graphics", Disks = "Disks",
        Network = "Network", Frames = "Frames", Programs = "Programs", Self = "PcTuner";

    private const int GpuParts = 8, DiskParts = 4;

    // Punctuation a file name may carry besides letters and digits. Everything Windows forbids in a name
    // (\ / : * ? " < > |) is absent, and so is everything outside ASCII that is not a letter, digit or accent.
    private const string NamePunctuation = " ._-+()[]{}@#$%&',;=!~^`";

    private static readonly MetricDefinition[] First, Middle, Last;
    private static readonly Dictionary<string, MetricDefinition> Fixed = new(StringComparer.Ordinal);

    /// <summary>The most system metrics one PC can have: the fixed ones, the cores, and the parts of each card and disk.</summary>
    public static int MaxSystemMetrics { get; }

    static MetricCatalog()
    {
        First =
        [
            Metric("cpu.total", "CPU, all threads", "%", Processor,
                "Share of time all logical processors were busy, as Task Manager shows it; one pegged thread barely moves it, so look at the cores too.",
                "processor usage load busy utilisation utilization", s => s.Cpu?.TotalPercent),
        ];
        Middle =
        [
            Metric("cpu.clock", "CPU clock", "MHz", Processor,
                "Average clock the cores are actually running at; it is not the rated speed, and it falls when the processor is idle as well as when it is held back.",
                "processor frequency speed mhz ghz throttle", s => s.Cpu?.EffectiveMhz),
            Metric("cpu.dpc", "CPU in drivers (DPC and interrupts)", "%", Processor,
                "Share of processor time spent in deferred procedure calls and interrupts, which is drivers' work no program owns; it does not say which driver.",
                "processor dpc interrupt driver latency isr", s => Sum(s.Cpu?.DpcPercent, s.Cpu?.InterruptPercent)),
            Metric("cpu.switches", "Context switches", "/s", Processor,
                "How many times a second the processors moved from one thread to another; a busy PC does this a lot, so a high number alone is not a fault.",
                "processor context switch threads scheduler", s => s.Cpu?.ContextSwitchesPerSec),
            Metric("cpu.limit", "CPU speed limit", "%", Processor,
                "The ceiling the firmware or Windows puts on processor speed, where 100 means none; it does not say whether heat, a power limit or the power plan set it.",
                "processor throttle throttling performance limit cap power plan", s => s.Cpu?.PerformanceLimitPercent),
            Metric("cpu.queue", "Threads waiting for a processor", "count", Processor,
                "Threads ready to run and waiting for a processor at the moment of the sample; only a sustained queue longer than the thread count means contention.",
                "processor queue length waiting contention", s => s.Cpu?.QueueLength),
            Metric("cpu.temp", "CPU temperature", "°C", Processor,
                "Processor temperature where a sensor can be read; PcTuner loads no kernel driver, so on most PCs this has no value at all.",
                "processor temperature heat thermal", s => s.Cpu?.TemperatureC),

            Metric("mem.used", "Memory (RAM) in use", "bytes", Memory,
                "Physical memory in use (total minus available); it includes memory Windows would give back at once, so it is not the same as being short of memory.",
                "ram physical memory used usage", s => s.Memory is { TotalBytes: > 0 } m ? m.TotalBytes - m.AvailableBytes : null),
            Metric("mem.available", "Memory (RAM) available", "bytes", Memory,
                "Physical memory Windows can hand out at once, standby cache included; it is not \"free\" memory, which is normally close to zero.",
                "ram physical memory free available standby", s => s.Memory is { TotalBytes: > 0 } m ? m.AvailableBytes : null),
            Metric("mem.commit", "Commit charge", "bytes", Memory,
                "Memory Windows has promised to programs and to itself, backed by RAM plus the page file; it is not memory in use, and running out of it is what makes programs fail.",
                "committed commit charge virtual memory page file pagefile ram", s => s.Memory is { CommitLimitBytes: > 0 } m ? m.CommitBytes : null),
            Metric("mem.limit", "Commit limit", "bytes", Memory,
                "The most Windows can promise: RAM plus the page file; it moves when Windows resizes the page file, and it is not the amount of RAM.",
                "commit limit page file pagefile virtual memory", s => s.Memory is { CommitLimitBytes: > 0 } m ? m.CommitLimitBytes : null),
            Metric("mem.private", "Memory promised to programs", "bytes", Memory,
                "Commit belonging to programs: every process's private memory added up; the kernel and shared memory are left out.",
                "private bytes commit programs ram", s => s.Memory is { PrivateBytes: > 0 } m ? m.PrivateBytes : null),
            Metric("mem.kernel", "Kernel memory", "bytes", Memory,
                "The kernel's own memory pools; a steady climb points at a driver, but this does not say which one.",
                "kernel pool paged nonpaged driver leak", s => s.Memory is { KernelBytes: > 0 } m ? m.KernelBytes : null),
            Metric("mem.shared", "Shared and unattributed commit", "bytes", Memory,
                "Commit that no program or kernel pool accounts for (shared memory, some of it graphics memory); Windows does not say whose it is.",
                "shared commit unattributed", s => s.Memory is { CommitBytes: > 0, PrivateBytes: > 0 } m ? m.SharedBytes : null),
            Metric("mem.pagefile", "Page file in use", "bytes", Memory,
                "How much of the page file is filled; it is not how hard the disk is being hit by paging, for which see hard faults.",
                "page file pagefile swap paging virtual memory", s => s.Memory is { PageFileBytes: > 0 } m ? m.PageFileUsedBytes : null),
            Metric("mem.faults", "Hard faults", "/s", Memory,
                "Hard faults a second over every process; reads of memory-mapped files count too (a game streaming assets), so alone it does not prove a memory shortage.",
                "hard page faults paging swap thrash", s => s.Memory?.HardFaultsPerSec),
        ];
        Last =
        [
            Metric("net.recv", "Network received", "bytes/s", Network,
                "Bytes a second received on the busiest network adapter; it is that one adapter, not all of them added up, and not any one program's traffic.",
                "network download receive internet ethernet wifi traffic", s => s.Network is { Adapter.Length: > 0 } n ? n.ReceiveBytesPerSec : null),
            Metric("net.send", "Network sent", "bytes/s", Network,
                "Bytes a second sent on the busiest network adapter; it is that one adapter, not all of them added up, and not any one program's traffic.",
                "network upload send internet ethernet wifi traffic", s => s.Network is { Adapter.Length: > 0 } n ? n.SendBytesPerSec : null),

            Metric("frames.fps", "Frame rate", "fps", Frames,
                "Frames a second the primary app presented, averaged over the last few seconds; only while frame capture runs, and only for that one app.",
                "fps frame rate frames per second game", s => s.Frames?.Fps),
            Metric("frames.low", "Frame rate, 1% low", "fps", Frames,
                "The frame rate of the slowest hundredth of frames in the window; it is not the single worst frame.",
                "fps 1% low one percent lows frame rate stutter", s => s.Frames?.LowFps),
            Metric("frames.p99", "Frame time, 99th percentile", "ms", Frames,
                "The frame time that 99 frames in 100 beat; it is not the worst frame.",
                "frame time frametime p99 percentile pacing", s => s.Frames?.FrameMsP99),
            Metric("frames.median", "Frame time, median", "ms", Frames,
                "The frame time half the frames beat; it says nothing about the slow frames that are felt as stutter.",
                "frame time frametime median pacing", s => s.Frames?.FrameMsMedian),
            Metric("frames.worst", "Frame time, worst", "ms", Frames,
                "The single slowest frame in the window; one long frame (a loading hitch) sets it, so it is not typical pacing.",
                "frame time frametime worst max hitch spike", s => s.Frames?.FrameMsWorst),
            Metric("frames.stutters", "Stutters", "count", Frames,
                "Frames in the window that took more than twice the median plus a millisecond; a count over the window, not a rate per second.",
                "stutter hitch hitches frame pacing", s => s.Frames?.Stutters),

            Metric("self.cpu", "PcTuner collector: CPU", "%", Self,
                "What PcTuner's own collector costs in processor time; the dashboard window is not included.",
                "pctuner overhead collector own cost", s => s.Self?.CpuPercent),
            Metric("self.memory", "PcTuner collector: working set", "bytes", Self,
                "Memory the collector holds in RAM (its working set); the dashboard's is not included.",
                "pctuner overhead collector own cost ram working set", s => s.Self is { WorkingSetBytes: > 0 } self ? self.WorkingSetBytes : null),
            Metric("self.sample", "PcTuner collector: time per sample", "ms", Self,
                "How long the collector took to take the last sample; it is not how often it samples.",
                "pctuner overhead collector own cost sample time", s => s.Self?.SampleMilliseconds),
        ];

        foreach (var metric in First.Concat(Middle).Concat(Last)) Fixed.Add(metric.Id, metric);
        MaxSystemMetrics = Fixed.Count + MaxCores + MaxGpus * GpuParts + MaxDisks * DiskParts;
    }

    // --- reading an id ---

    /// <summary>
    /// Turns an id into its metric, or returns false. Strict on purpose: only the spellings this class itself
    /// produces are accepted, so an id can be stored, sent and compared as plain text without being cleaned
    /// again anywhere else.
    /// </summary>
    public static bool TryParse(string? id, [NotNullWhen(true)] out MetricDefinition? metric)
    {
        metric = null;
        if (id is null || id.Length == 0 || id.Length > MaxIdLength) return false;

        if (id.StartsWith(ProgramPrefix, StringComparison.Ordinal))
        {
            if (!TryParseProgram(id, out string? program, out var measure)) return false;
            metric = Program(program, measure);
            return true;
        }

        if (Fixed.TryGetValue(id, out metric)) return true;

        // What is left has the shape family.x.part. Checked character by character first, so nothing odd
        // (a control character, a digit from another script) reaches the number parsing.
        foreach (char c in id)
            if (!(c == '.' || char.IsAsciiLetterOrDigit(c))) return false;
        string[] parts = id.Split('.');
        if (parts.Length != 3) return false;

        if (parts[0] == "cpu" && parts[1] == "core" && TryIndex(parts[2], MaxCores, out int core)) metric = Core(core);
        else if (parts[0] == "gpu" && TryIndex(parts[1], MaxGpus, out int card)) metric = Gpu(card, parts[2]);
        else if (parts[0] == "disk" && TryDiskCode(parts[1], out int disk)) metric = Disk(disk, parts[2]);
        return metric is not null;
    }

    /// <summary>The file name and measure of an "app:name:what" id. False for anything else.</summary>
    public static bool TryParseProgram(string? id, [NotNullWhen(true)] out string? program, out ProgramMeasure measure)
    {
        program = null;
        measure = default;
        if (id is null || id.Length > MaxIdLength || !id.StartsWith(ProgramPrefix, StringComparison.Ordinal)) return false;

        int split = id.LastIndexOf(':');
        if (split <= ProgramPrefix.Length) return false; // no ":what", or an empty name
        if (!TryMeasure(id.AsSpan(split + 1), out measure)) return false;

        string name = id[ProgramPrefix.Length..split];
        if (!IsProgramName(name)) return false; // also refuses a second colon inside the name
        program = name;
        return true;
    }

    /// <summary>
    /// Whether text is a bare file name that may stand in an id: no folder, no drive, no colon, not "." or
    /// "..", nothing invisible. Letters, digits and accents of any script are allowed, because programs are
    /// named in every language; of the punctuation only a fixed ASCII set is. So the look-alikes of a slash,
    /// a colon or a dot from elsewhere in Unicode are refused, and so are control and formatting characters.
    /// A look-alike LETTER (Cyrillic "а" for Latin "a") is still a letter and passes: the name is only ever
    /// compared with process names, never used as a path, so it simply matches no program.
    /// </summary>
    public static bool IsProgramName(string? name)
    {
        if (name is null || name.Length == 0 || name.Length > MaxProgramNameLength) return false;
        // Windows drops a trailing dot or space from a name, so one that has it names nothing real; this
        // also takes care of "." and "..".
        if (name[0] == ' ' || name[^1] == ' ' || name[^1] == '.') return false;

        foreach (char c in name)
        {
            if (c < 0x80)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || NamePunctuation.Contains(c))) return false;
                continue;
            }
            // char.IsLetterOrDigit is false for half of a surrogate pair, so names written in the rarest
            // scripts (and emoji) are refused. Such a program is simply not tracked.
            if (char.IsLetterOrDigit(c)) continue;
            var kind = char.GetUnicodeCategory(c);
            if (kind is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)) return false;
        }
        return true;
    }

    private static bool TryMeasure(ReadOnlySpan<char> text, out ProgramMeasure measure)
    {
        for (int i = 0; i < Measures.Length; i++)
        {
            if (!text.SequenceEqual(Measures[i].Text)) continue;
            measure = (ProgramMeasure)i;
            return true;
        }
        measure = default;
        return false;
    }

    /// <summary>A whole number below <paramref name="bound"/>, written in ASCII digits with no leading zero.</summary>
    private static bool TryIndex(string text, int bound, out int index)
    {
        index = 0;
        if (text.Length is 0 or > 3 || (text.Length > 1 && text[0] == '0')) return false;
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c)) return false;
            index = index * 10 + (c - '0');
        }
        return index < bound;
    }

    private static bool TryDiskCode(string text, out int code)
    {
        if (text.Length == 1 && char.IsAsciiLetterUpper(text[0]))
        {
            code = text[0];
            return true;
        }
        return TryIndex(text, MaxDiskIndex, out code);
    }

    // --- system metrics ---

    /// <summary>
    /// Every system metric this PC could have, going by one snapshot: one per core, card and disk that is in
    /// it. Whether each has a value (a sensor that does not exist reads null) is for the caller to find out.
    /// </summary>
    public static List<MetricDefinition> SystemMetrics(Snapshot snapshot)
    {
        var all = new List<MetricDefinition>(First.Length + Middle.Length + Last.Length + 32);
        all.AddRange(First);
        int cores = Math.Min(snapshot.Cpu?.CorePercent?.Length ?? 0, MaxCores);
        for (int i = 0; i < cores; i++) all.Add(Core(i));
        all.AddRange(Middle);

        int cards = Math.Min(snapshot.Gpus?.Count ?? 0, MaxGpus);
        for (int i = 0; i < cards; i++)
            foreach (var part in GpuTable) all.Add(Gpu(i, part.Text)!);

        // Two disks can come out with the same code only if Windows reports something odd; the first keeps it.
        Span<int> seen = stackalloc int[MaxDisks];
        int disks = 0;
        for (int i = 0; i < (snapshot.Disks?.Count ?? 0) && disks < MaxDisks; i++)
        {
            int code = DiskCode(snapshot.Disks![i]?.Name);
            if (code < 0 || seen[..disks].Contains(code)) continue;
            seen[disks++] = code;
            foreach (var part in DiskTable) all.Add(Disk(code, part.Text)!);
        }

        all.AddRange(Last);
        return all;
    }

    private static MetricDefinition Metric(string id, string name, string unit, string group, string about, string keywords, Func<Snapshot, double?> read) =>
        new() { Id = id, Name = name, Unit = unit, Group = group, About = about, Keywords = keywords, Read = read };

    private static double? Sum(double? a, double? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);

    private static MetricDefinition Core(int n) => Metric($"cpu.core.{n}", $"CPU thread {n}", "%", Processor,
        "Share of time this logical processor was busy; Windows moves a busy thread between processors, so it is not one program's thread.",
        "processor core thread logical per-core",
        s => s.Cpu?.CorePercent is { } cores && n < cores.Length ? cores[n] : null);

    private sealed record Piece<T>(string Text, string Label, string Unit, string About, string Keywords, Func<T, double?> Read);

    private static readonly Piece<GpuInfo>[] GpuTable =
    [
        new("util", "load", "%", "How busy this graphics card is by its own count; it is not a share of its video memory, nor any one program's use of it.",
            "graphics card video usage utilisation utilization busy", g => g.UtilPercent),
        new("vram", "video memory in use", "bytes", "Video memory in use on this card by every program together; it is what has been allocated, not what the current frame needs.",
            "graphics card video memory vram dedicated", g => g.VramTotalBytes > 0 ? g.VramUsedBytes : null),
        new("temp", "temperature", "°C", "Core temperature of this graphics card as its driver reports it; not the hot spot or the memory chips, which run hotter.",
            "graphics card temperature heat thermal", g => g.TemperatureC),
        new("power", "power draw", "W", "Power this graphics card reports drawing; the driver's own estimate, not a measurement at the wall.",
            "graphics card power watts draw", g => g.PowerWatts),
        new("fan", "fan speed", "%", "Fan speed of this card as a share of its maximum; not revolutions per minute, and zero is normal on a cool card.",
            "graphics card fan speed cooling noise", g => g.FanPercent),
        new("encode", "video encoder load", "%", "Load on this card's hardware video encoder (streaming or recording); it is counted apart from rendering load.",
            "graphics card encoder encode nvenc streaming recording capture", g => g.EncoderPercent),
        new("decode", "video decoder load", "%", "Load on this card's hardware video decoder (playing video); it is counted apart from rendering load.",
            "graphics card decoder decode video playback", g => g.DecoderPercent),
        new("clock", "core clock", "MHz", "Core clock of this graphics card; it falls when the card is idle as well as when the driver holds it back.",
            "graphics card clock frequency mhz throttle", g => g.CoreClockMhz),
    ];

    private static readonly Piece<DiskInfo>[] DiskTable =
    [
        new("busy", "active time", "%", "Share of time this disk had work in hand; 100% means it never rested, not that it is full.",
            "disk drive ssd hdd storage active busy usage", d => d.ActivePercent),
        new("read", "read rate", "bytes/s", "Bytes a second read from this physical disk; what programs asked for can be more, because Windows answers some of it from its cache.",
            "disk drive ssd hdd storage read throughput io", d => d.ReadBytesPerSec),
        new("write", "write rate", "bytes/s", "Bytes a second written to this physical disk; writes still waiting in Windows' cache are not in it yet.",
            "disk drive ssd hdd storage write throughput io", d => d.WriteBytesPerSec),
        new("queue", "queue length", "count", "Requests waiting on this disk at the moment of the sample; a single reading, not an average over the second.",
            "disk drive ssd hdd storage queue length waiting", d => d.QueueLength),
    ];

    private static MetricDefinition? Gpu(int card, string what)
    {
        var part = Array.Find(GpuTable, p => p.Text == what);
        if (part is null) return null;
        return Metric($"gpu.{card}.{what}", $"GPU {card}: {part.Label}", part.Unit, Graphics, part.About, part.Keywords,
            s => s.Gpus is { } cards && card < cards.Count && cards[card] is { } gpu ? part.Read(gpu) : null);
    }

    private static MetricDefinition? Disk(int code, string what)
    {
        var part = Array.Find(DiskTable, p => p.Text == what);
        if (part is null) return null;
        string label = DiskLabel(code);
        string name = code >= 'A' ? $"Disk {label}: {part.Label}" : $"Disk {label} (no drive letter): {part.Label}";
        return Metric($"disk.{label}.{what}", name, part.Unit, Disks, part.About, part.Keywords, s =>
        {
            if (s.Disks is not { } disks) return null;
            for (int i = 0; i < disks.Count; i++)
                if (disks[i] is { } disk && DiskCode(disk.Name) == code) return part.Read(disk);
            return null;
        });
    }

    private static string DiskLabel(int code) => code >= 'A' ? ((char)code).ToString() : code.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// What a disk is called in an id, from the name Windows gives it: "0 C:" is 'C', "2 D: E:" is 'D' (its
    /// first letter), and "1", a disk with no letter, is the number 1. Letters and numbers cannot collide:
    /// a letter is its character code (65 and up), a number is below <see cref="MaxDiskIndex"/>. -1 when the
    /// name is neither.
    /// </summary>
    internal static int DiskCode(string? name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        for (int i = 0; i + 1 < name.Length; i++)
            if (name[i + 1] == ':' && char.IsAsciiLetter(name[i]) && (i == 0 || name[i - 1] == ' ')) return char.ToUpperInvariant(name[i]);

        int index = 0, digits = 0;
        while (digits < name.Length && char.IsAsciiDigit(name[digits]))
        {
            if (digits >= 2) return -1;
            index = index * 10 + (name[digits++] - '0');
        }
        return digits > 0 && index < MaxDiskIndex ? index : -1;
    }

    // --- program metrics ---

    private sealed record Measured(string Text, string Label, string Unit, string About, string Keywords);

    // In the order of ProgramMeasure. The sentences say "this program" rather than its name, so that the
    // few hundred program metrics in a catalog share ten strings.
    private static readonly Measured[] Measures =
    [
        new("cpu", "CPU", "%", "This program's share of the whole processor, all its processes added up, as Task Manager counts it; it is not a share of one core.",
            "processor usage load"),
        new("gpu", "GPU", "%", "The busiest rendering or compute engine of each of this program's processes, added up; video encode and decode are left out, and over many processes the sum can overstate.",
            "graphics card video usage load"),
        new("private", "private memory", "bytes", "Memory Windows has promised to this program alone, over all its processes; this is what counts against the commit limit, not what is in RAM.",
            "memory ram commit private bytes leak"),
        new("workingset", "memory in RAM", "bytes", "What this program has in RAM now, summed over its processes; shared pages are counted once for each process, so it can exceed the program's real share.",
            "memory ram working set physical"),
        new("vram", "video memory", "bytes", "Video memory this program's processes hold, as Windows attributes it; some shared graphics memory is left out.",
            "graphics video memory vram dedicated"),
        new("handles", "handles", "count", "Open handles over all of this program's processes; a steady climb suggests a leak, a large steady number does not.",
            "handles handle leak objects"),
        new("read", "read rate", "bytes/s", "Bytes a second this program read through any handle; this is I/O, not disk activity: pipes, sockets and devices count too.",
            "disk io read input throughput"),
        new("write", "write rate", "bytes/s", "Bytes a second this program wrote through any handle; this is I/O, not disk activity, and includes file writes Windows has not flushed yet.",
            "disk io write output throughput writer"),
        new("faults", "hard faults", "/s", "Hard faults a second in this program; reads of memory-mapped files count too, so it is not proof the program is short of memory.",
            "hard page faults paging swap"),
        new("processes", "processes", "count", "How many processes with this file name are running; not threads, and not windows.",
            "process count instances"),
    ];

    /// <summary>The id text of a measure: "private", "workingset"...</summary>
    public static string MeasureText(ProgramMeasure measure) => Measures[(int)measure].Text;

    /// <summary>
    /// The metric for one measure of one program. The caller must have checked the name with
    /// <see cref="IsProgramName"/>; ids from outside come through <see cref="TryParse"/>, which does.
    /// </summary>
    public static MetricDefinition Program(string fileName, ProgramMeasure measure)
    {
        var m = Measures[(int)measure];
        string shown = fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fileName.Length > 4 ? fileName[..^4] : fileName;
        return new MetricDefinition
        {
            Id = $"{ProgramPrefix}{fileName}:{m.Text}", Name = $"{shown}: {m.Label}", Unit = m.Unit, Group = Programs,
            About = m.About, Keywords = m.Keywords, Program = fileName, Measure = measure,
            Read = s => ReadProgram(s, fileName, measure),
        };
    }

    /// <summary>One process's part in a program's total. Counts as 1 for <see cref="ProgramMeasure.Processes"/>.</summary>
    internal static double Part(ProcessInfo p, ProgramMeasure measure) => measure switch
    {
        ProgramMeasure.Cpu => p.CpuPercent,
        ProgramMeasure.Gpu => p.GpuPercent,
        ProgramMeasure.Private => p.PrivateBytes,
        ProgramMeasure.WorkingSet => p.WorkingSetBytes,
        ProgramMeasure.Vram => p.VramBytes,
        ProgramMeasure.Handles => p.Handles,
        ProgramMeasure.Read => p.ReadBytesPerSec,
        ProgramMeasure.Write => p.WriteBytesPerSec,
        ProgramMeasure.Faults => p.HardFaultsPerSec,
        _ => 1,
    };

    /// <summary>A program is every process with its file name, added up. Null when none is running: that is a gap, not a zero.</summary>
    private static double? ReadProgram(Snapshot s, string fileName, ProgramMeasure measure)
    {
        var processes = s.AllProcesses ?? s.Processes;
        if (processes is null) return null;
        double sum = 0;
        bool running = false;
        for (int i = 0; i < processes.Count; i++)
        {
            if (processes[i] is not { } p || !fileName.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) continue;
            running = true;
            double part = Part(p, measure);
            if (double.IsFinite(part)) sum += part;
        }
        return running ? sum : null;
    }

    // --- search ---

    /// <summary>See <see cref="MetricSearch.Search"/>.</summary>
    public static List<MetricInfo> Search(string? text, IEnumerable<MetricInfo>? all, int limit) => MetricSearch.Search(text, all, limit);
}
