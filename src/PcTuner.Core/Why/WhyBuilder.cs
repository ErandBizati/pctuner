using System.Globalization;
using PcTuner.Core.Analysis;

namespace PcTuner.Core.Why;

/// <summary>
/// Makes the report for one part from one sample: who is using it, in what order, what each one is, and
/// what can be done. A pure function of the sample, the catalog and a few facts; it asks nothing of Windows,
/// so the dashboard can call it once a sample for the part that is open and not at all otherwise.
///
/// Every sentence here says what was counted and by whom. Nothing is a verdict on a program.
/// </summary>
public static class WhyBuilder
{
    public const int UsersShown = 6;
    public const int WhyShown = 4;
    public const int SuggestionsShown = 4;

    private const long Gb = 1L << 30, Mb = 1L << 20;
    private const string Known = "from PcTuner's list of known programs";

    /// <summary>
    /// The part a place on the drawing stands for: the processor and its tiles, the card's load, cooler and
    /// memory, the memory modules and the commit scale. Null for anything else (a drive, the network, a figure
    /// that has no users).
    /// </summary>
    public static WhyPart? PartOf(string tag, out int index)
    {
        index = -1;
        string[] parts = tag.Split('.');
        switch (parts)
        {
            case ["cpu", "total"]: return WhyPart.Processor;
            case ["cpu", "core", var n] when int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out index): return WhyPart.Processor;
            case ["gpu", var c, "util" or "temp"] when int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out index): return WhyPart.Graphics;
            case ["gpu", var c, "vram"] when int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out index): return WhyPart.GraphicsMemory;
            case ["mem", "used"]: return WhyPart.Memory;
            case ["mem", "commit"]: return WhyPart.Commit;
            default: return null;
        }
    }

    public static WhyReport Build(WhyPart part, Snapshot s, WhyContext context) => part switch
    {
        WhyPart.Graphics => Graphics(s, context),
        WhyPart.GraphicsMemory => GraphicsMemory(s, context),
        WhyPart.Processor => Processor(s, context),
        WhyPart.Memory => Memory(s, context, commit: false),
        _ => Memory(s, context, commit: true),
    };

    // --- the graphics card ---

    /// <summary>The card whose driver figures are quoted: the one that was clicked, else the main one.</summary>
    private static GpuInfo? Card(Snapshot s, WhyContext context) =>
        context.Card >= 0 && context.Card < s.Gpus.Count ? s.Gpus[context.Card] : RuleContext.MainGpu(s);

    private static WhyReport Graphics(Snapshot s, WhyContext context)
    {
        var gpu = Card(s, context);
        if (s.Use is not { } use)
            return new WhyReport { Part = WhyPart.Graphics, Headline = gpu is null ? "" : $"The graphics driver reports {N(gpu.UtilPercent)}% load.", Missing = NoUse };

        var card = IdleUse.OfGraphics(use);
        var facts = new List<string>();
        string headline;
        if (card.Kind < 0)
        {
            headline = "Windows counts no program using the graphics card right now.";
        }
        else
        {
            headline = $"Windows counts {N(card.Total)}% of the card's {GpuEngines.Words((GpuEngineKind)card.Kind)} in use.";
            var others = Enumerable.Range(0, Math.Min(use.GpuEngines.Length, GpuEngines.Kinds))
                .Where(k => k != card.Kind && use.GpuEngines[k] >= 1)
                .OrderByDescending(k => use.GpuEngines[k])
                .Select(k => $"{GpuEngines.Short((GpuEngineKind)k)} {N(use.GpuEngines[k])}%").ToList();
            if (others.Count > 0) facts.Add($"Its other engines: {string.Join(", ", others)}. Each engine is a separate queue on the card with its own percentage.");
            if (Minute(use) && GpuEngines.At(use.GpuEnginesMinute, card.Kind) is var minute && Math.Abs(minute - card.Total) >= 3)
                facts.Add($"Over about the last minute the {GpuEngines.Short((GpuEngineKind)card.Kind)} engine averaged {N(minute)}%.");
        }
        if (gpu is not null)
            facts.Add($"The graphics driver's own figure is {N(gpu.UtilPercent)}%: the share of time the card was doing anything. Windows adds up each program's time on an engine, so the two need not agree.");
        if (s.Gpus.Count > 1)
            facts.Add("This PC has more than one graphics adapter. Windows' figures by program are for all of them together.");

        var ranked = use.Programs.Where(p => p.Gpu >= 0.6).OrderByDescending(p => p.Gpu).Take(UsersShown).ToList();
        double scale = Math.Max(1, Math.Max(card.Total, ranked.Count > 0 ? ranked[0].Gpu : 0));
        var users = ranked.ConvertAll(p =>
        {
            var (kind, percent) = GpuEngines.Busiest(p.Engines);
            var detail = new List<string> { GpuEngines.Short((GpuEngineKind)kind) };
            for (int k = 0; k < GpuEngines.Kinds; k++)
                if (k != kind && GpuEngines.At(p.Engines, k) >= 1) detail.Add($"{GpuEngines.Short((GpuEngineKind)k)} {N(p.Engines![k])}%");
            if (p.Processes > 1) detail.Add(Several(p, context, own => own.GpuPercent));
            if (Minute(use) && Math.Abs(p.GpuMinute - percent) >= 2) detail.Add($"last minute {N(p.GpuMinute)}%");
            if (p.VramBytes >= 64 * Mb) detail.Add($"{Bytes(p.VramBytes)} of the card's memory");
            return new WhyUser(p.Name, context.Catalog.Label(p.Name), percent, percent / scale, $"{N(percent)}%", string.Join("  ·  ", detail), Tags(p.Name, s, use, context));
        });

        string remainder = "";
        if (card.Kind >= 0 && users.Count > 0)
        {
            // Each figure is steadied by itself, so for a moment after a program starts they can add up to a little more than the total.
            double listed = Math.Min(card.Total, ranked.Sum(p => GpuEngines.At(p.Engines, card.Kind)));
            string engine = GpuEngines.Short((GpuEngineKind)card.Kind);
            remainder = $"Each figure is the program's busiest engine, as Task Manager shows it. On the {engine} engine the programs listed add up to {N(listed)} of {N(card.Total)}%"
                        + (card.Total - listed >= 1 ? $"; other programs use the other {N(card.Total - listed)}%." : ".");
            if (gpu is not null && gpu.UtilPercent - use.GpuEngines.Max() >= 5)
                remainder += $" The driver's figure is {N(gpu.UtilPercent - use.GpuEngines.Max())} points higher than any engine's total: that part is not attributed to a program by Windows.";
        }

        var lines = new List<WhyLine>();
        var suggestions = new List<WhySuggestion>();
        foreach (var p in ranked)
        {
            var (kind, percent) = GpuEngines.Busiest(p.Engines);
            if (percent < 1) continue;
            var subject = new Subject(p.Name, context.Catalog.Find(p.Name), Focus(p.Name, s, use), p.Engines, kind, percent, p.Processes, p.VramBytes, context);
            if (lines.Count < WhyShown) lines.AddRange(Explain("gpu", subject));
            Suggest("gpu", subject, suggestions);
        }
        return new WhyReport
        {
            Part = WhyPart.Graphics, Headline = headline, Facts = facts, Users = users, Remainder = remainder, Why = lines,
            Suggestions = Ranked(suggestions, context),
        };
    }

    private static WhyReport GraphicsMemory(Snapshot s, WhyContext context)
    {
        var gpu = Card(s, context);
        string headline = gpu is { VramTotalBytes: > 0 }
            ? $"{Bytes(gpu.VramUsedBytes)} of the card's {Bytes(gpu.VramTotalBytes)} of memory is in use ({N(100.0 * gpu.VramUsedBytes / gpu.VramTotalBytes)}%)."
            : "";
        if (s.Use is not { } use) return new WhyReport { Part = WhyPart.GraphicsMemory, Headline = headline, Missing = NoUse };

        var ranked = use.Programs.Where(p => p.VramBytes >= 16 * Mb).OrderByDescending(p => p.VramBytes).Take(UsersShown).ToList();
        long listed = ranked.Sum(p => p.VramBytes);
        double scale = Math.Max(1, Math.Max(gpu?.VramUsedBytes ?? 0, listed));
        var users = ranked.ConvertAll(p => new WhyUser(p.Name, context.Catalog.Label(p.Name), p.VramBytes, p.VramBytes / scale, Bytes(p.VramBytes),
            p.Gpu >= 1 ? $"using {N(p.Gpu)}% of the {GpuEngines.Short((GpuEngineKind)GpuEngines.Busiest(p.Engines).Kind)} engine" : "holding it without drawing right now",
            Tags(p.Name, s, use, context)));

        string remainder = users.Count == 0 ? "" : $"Dedicated memory by program, as Windows reports it. The programs listed hold {Bytes(listed)}"
            + (gpu is not null && gpu.VramUsedBytes - listed >= 128 * Mb
                ? $"; the other {Bytes(gpu.VramUsedBytes - listed)} is held by other programs, by Windows and by the driver itself, which Windows does not split up."
                : ".");
        var lines = new List<WhyLine>();
        foreach (var p in ranked.Take(WhyShown))
            lines.AddRange(Explain("vram", new Subject(p.Name, context.Catalog.Find(p.Name), Focus(p.Name, s, use), p.Engines, GpuEngines.Busiest(p.Engines).Kind, 0, p.Processes, p.VramBytes, context)));

        var suggestions = new List<WhySuggestion>();
        if (gpu is { VramTotalBytes: > 0 } && 100.0 * gpu.VramUsedBytes / gpu.VramTotalBytes >= 85 && ranked.Count > 0)
            suggestions.Add(new WhySuggestion
            {
                Id = "vram-nearly-full", Weight = 50,
                Text = $"The card's memory is nearly full. Closing a program that holds a lot of it and is not needed right now ({context.Catalog.ShortLabel(ranked[0].Name)} holds the most) leaves more for the rest; in a game, texture quality is the setting that uses it.",
                Effect = "When it runs out, pictures spill into ordinary memory and frames hitch.",
            });
        return new WhyReport { Part = WhyPart.GraphicsMemory, Headline = headline, Users = users, Remainder = remainder, Why = lines, Suggestions = Ranked(suggestions, context) };
    }

    // --- the processor ---

    private static WhyReport Processor(Snapshot s, WhyContext context)
    {
        var cpu = s.Cpu;
        var facts = new List<string>();
        double busiest = cpu.CorePercent.Length > 0 ? cpu.CorePercent.Max() : 0;
        int busy = cpu.CorePercent.Count(c => c >= 50);
        bool pinned = busiest >= 90 && cpu.TotalPercent < 50 && cpu.CorePercent.Count(c => c >= 80) <= Math.Max(2, cpu.CorePercent.Length / 8);
        if (context.Core >= 0 && context.Core < cpu.CorePercent.Length)
            facts.Add($"Logical processor {context.Core} is at {N(cpu.CorePercent[context.Core])}%. Windows does not say which program runs on which one, so the list below is for the processor as a whole.");
        if (cpu.CorePercent.Length > 0)
        {
            string cores = busy == 0
                ? $"None of its {cpu.CorePercent.Length} logical processors is above half busy; the busiest is at {N(busiest)}%."
                : $"{busy} of its {cpu.CorePercent.Length} logical processors {(busy == 1 ? "is" : "are")} above half busy; the busiest is at {N(busiest)}%.";
            if (pinned) cores += " That is the shape of one busy thread, not of a full processor.";
            else if (busy >= cpu.CorePercent.Length * 0.8) cores += " The load is spread over all of them.";
            facts.Add(cores);
        }
        double drivers = (cpu.DpcPercent ?? 0) + (cpu.InterruptPercent ?? 0);
        if (cpu.DpcPercent is not null || cpu.InterruptPercent is not null)
            facts.Add($"Drivers (DPC and interrupts) take {N1(drivers)}% of it. No program owns that time.");

        string headline = $"The processor is {N(cpu.TotalPercent)}% busy.";
        if (s.Use is not { } use) return new WhyReport { Part = WhyPart.Processor, Headline = headline, Facts = facts, Missing = NoUse };
        if (Minute(use) && Math.Abs(use.CpuMinute - cpu.TotalPercent) >= 3) facts.Add($"Over about the last minute it averaged {N(use.CpuMinute)}%.");

        var ranked = use.Programs.Where(p => p.Cpu >= 0.1).OrderByDescending(p => p.Cpu).Take(UsersShown).ToList();
        double scale = Math.Max(1, Math.Max(use.CpuPrograms, ranked.Count > 0 ? ranked[0].Cpu : 0));
        var users = ranked.ConvertAll(p =>
        {
            var detail = new List<string>();
            if (p.Processes > 1) detail.Add(Several(p, context, own => own.CpuPercent));
            if (Minute(use) && Math.Abs(p.CpuMinute - p.Cpu) >= 1) detail.Add($"last minute {N1(p.CpuMinute)}%");
            return new WhyUser(p.Name, context.Catalog.Label(p.Name), p.Cpu, p.Cpu / scale, $"{N1(p.Cpu)}%", string.Join("  ·  ", detail), Tags(p.Name, s, use, context));
        });

        string remainder = "";
        if (users.Count > 0)
        {
            double listed = ranked.Sum(p => p.Cpu), programs = Math.Max(listed, use.CpuPrograms);
            remainder = $"Share of the whole processor, each program's processes added up. The programs listed add up to {N1(listed)} of the {N1(programs)}% that programs account for"
                        + (programs - listed >= 1 ? $"; other programs use the other {N1(programs - listed)}%." : ".");
            if (cpu.TotalPercent - programs >= 2)
                remainder += $" The processor reads {N(cpu.TotalPercent)}% in all: the other {N1(cpu.TotalPercent - programs)}% is not attributed to a program by Windows (driver time, and work that started and ended between two readings).";
        }

        var lines = new List<WhyLine>();
        var suggestions = new List<WhySuggestion>();
        foreach (var p in ranked)
        {
            if (p.Cpu < 1) continue;
            var subject = new Subject(p.Name, context.Catalog.Find(p.Name), Focus(p.Name, s, use), null, -1, p.Cpu, p.Processes, 0, context);
            if (lines.Count < WhyShown) lines.AddRange(Explain("cpu", subject));
            Suggest("cpu", subject, suggestions);

            if (subject.Focus != "background" || subject.Known?.Family is "windows" or "pctuner") continue;
            if (context.OnRecord.TryGetValue(p.Name, out string? record) && p.Cpu >= 3)
                suggestions.Add(new WhySuggestion
                {
                    Id = "on-record:" + p.Name, Weight = p.Cpu * 0.9, View = "record",
                    Text = $"{subject.Label} is on record on this PC: {record} The Record view has the history.",
                    Effect = "A program that keeps doing this is worth a look at its own settings, or an update.",
                });
            else if (p.Cpu >= 10)
                suggestions.Add(new WhySuggestion
                {
                    Id = "background-program:" + p.Name, Weight = p.Cpu * 0.6, Open = "startup-apps",
                    Fix = context.Fixes.Find("processor-busy-in-background") is null ? "" : "processor-busy-in-background",
                    Text = $"{subject.Label} is using {N(p.Cpu)}% of the processor while it is not the window in front. If it is not doing something you asked for, close it from its own window or its icon by the clock. If it starts with Windows and you do not need it at once, Startup apps can switch that off.",
                    Effect = $"Its share ({N(p.Cpu)}%) is free again once it stops.",
                });
        }
        if (pinned)
            suggestions.Add(new WhySuggestion
            {
                Id = "one-thread", Note = true, Weight = 30,
                Text = $"One logical processor is at {N(busiest)}% while the processor as a whole is at {N(cpu.TotalPercent)}%: one thread of one program is doing the work. More cores would not make that faster; a higher clock speed would.",
            });
        if (drivers >= 5)
            suggestions.Add(new WhySuggestion
            {
                Id = "driver-time", Weight = drivers * 3, View = "setup",
                Text = $"Drivers are taking {N1(drivers)}% of the processor. That time belongs to no program: it comes from devices (network, storage, sound, USB, graphics). The Setup view lists driver and device settings worth checking.",
                Effect = "A driver update, or unplugging the device that causes it, is what usually changes this.",
            });
        return new WhyReport
        {
            Part = WhyPart.Processor, Headline = headline, Facts = facts, Users = users, Remainder = remainder, Why = lines,
            Suggestions = Ranked(suggestions, context),
        };
    }

    // --- memory ---

    private static WhyReport Memory(Snapshot s, WhyContext context, bool commit)
    {
        var m = s.Memory;
        long used = Math.Max(0, m.TotalBytes - m.AvailableBytes);
        var facts = new List<string>();
        string inUse = m.TotalBytes > 0 ? $"{Bytes(used)} of {Bytes(m.TotalBytes)} of RAM is in use ({N(100.0 * used / m.TotalBytes)}%)." : "";
        string promised = m.CommitLimitBytes > 0
            ? $"{Bytes(m.CommitBytes)} of {Bytes(m.CommitLimitBytes)} is promised to programs (commit), {N(100.0 * m.CommitBytes / m.CommitLimitBytes)}% of the limit."
            : "";
        if (commit && inUse.Length > 0) facts.Add(inUse);
        if (!commit)
        {
            if (m.CompressedBytes is { } compressed && compressed >= 64 * Mb)
                facts.Add($"{Bytes(compressed)} of that is compressed memory: what programs are not using right now, squeezed by Windows to make room.");
            if (m.FreeBytes is { } free)
                facts.Add($"{Bytes(Math.Max(0, m.AvailableBytes - free))} is cached (standby): files and data Windows keeps in case they are wanted again, and hands over the moment a program asks. {Bytes(free)} is free.");
            else
                facts.Add($"{Bytes(m.AvailableBytes)} is available: free, or cached and handed over the moment a program asks.");
            if (m.ModifiedBytes is { } modified && modified >= 256 * Mb)
                facts.Add($"{Bytes(modified)} is waiting to be written to disk before it can be reused.");
            if (promised.Length > 0) facts.Add(promised);
        }
        if (m.PageFileBytes > 0)
            facts.Add($"The page file holds {Bytes(m.PageFileUsedBytes)} of its {Bytes(m.PageFileBytes)}{(commit ? "; commit counts against RAM and page file together" : "")}.");

        long Of(ProgramUse p) => commit ? p.PrivateBytes : p.WorkingSetBytes;
        var ranked = s.Programs.Where(p => Of(p) >= 32 * Mb).OrderByDescending(Of).Take(UsersShown).ToList();
        long listed = ranked.Sum(Of);
        double scale = Math.Max(1, Math.Max(commit ? m.CommitBytes : used, ranked.Count > 0 ? Of(ranked[0]) : 0));
        var users = ranked.ConvertAll(p =>
        {
            var detail = new List<string>();
            if (p.Processes > 1) detail.Add($"{p.Processes} processes");
            detail.Add(commit ? $"{Bytes(p.WorkingSetBytes)} in RAM now" : $"{Bytes(p.PrivateBytes)} promised");
            if (p.ChangeMinutes >= ProgramActivity.ChangeMinMinutes && Math.Abs(p.ChangeBytes) >= ProgramActivity.ChangeMin)
                detail.Add($"{(p.ChangeBytes > 0 ? "grew" : "gave back")} {Bytes(Math.Abs(p.ChangeBytes))} in {N(p.ChangeMinutes)} min");
            return new WhyUser(p.Name, context.Catalog.Label(p.Name), Of(p), Of(p) / scale, Bytes(Of(p)), string.Join("  ·  ", detail), Tags(p.Name, s, s.Use, context));
        });

        string remainder = users.Count == 0 ? "" : commit
            ? $"Commit by program: what Windows has promised each, in RAM or not. The programs listed hold {Bytes(listed)} of the {Bytes(m.PrivateBytes)} that programs hold; the kernel holds {Bytes(m.KernelBytes)}"
              + (m.SharedBytes >= 256 * Mb ? $", and {Bytes(m.SharedBytes)} is shared or not attributed to a program by Windows (some graphics memory is in it)." : ".")
            : $"What each program has in RAM now, its processes added up. Memory that a program's processes share is counted once for each, so a program of many processes reads high. The programs listed come to {Bytes(listed)}; the kernel holds {Bytes(m.KernelBytes)}.";

        var lines = new List<WhyLine>();
        var suggestions = new List<WhySuggestion>();
        foreach (var p in ranked)
        {
            double share = scale > 0 ? 100.0 * Of(p) / scale : 0;
            var subject = new Subject(p.Name, context.Catalog.Find(p.Name), Focus(p.Name, s, s.Use), null, -1, share, p.Processes, Of(p), context);
            if (lines.Count < WhyShown) lines.AddRange(Explain("memory", subject));
            Suggest("memory", subject, suggestions);
            if (p.ChangeMinutes >= ProgramActivity.ChangeMinMinutes && p.ChangeBytes >= 512 * Mb)
                suggestions.Add(new WhySuggestion
                {
                    Id = "growing:" + p.Name, Weight = share + 10, View = "memory",
                    Text = $"{subject.Label} grew {Bytes(p.ChangeBytes)} in {N(p.ChangeMinutes)} min. If you are not doing more in it, and it keeps growing, restarting it gives the memory back.",
                    Effect = "Growth that never levels off is how a memory leak looks; growth while you load something is ordinary.",
                });
        }
        if (m.CommitLimitBytes > 0 && 100.0 * m.CommitBytes / m.CommitLimitBytes >= 80)
            suggestions.Add(new WhySuggestion
            {
                Id = "commit-high", Weight = 60, View = "memory",
                Text = $"Commit is at {N(100.0 * m.CommitBytes / m.CommitLimitBytes)}% of its limit. At the limit Windows refuses new memory and programs fail. Closing the programs that hold the most is what brings it down; the Memory view lists them process by process.",
                Effect = "A program's commit is released when it closes.",
            });
        if (!commit && m.FreeBytes is { } idle && m.TotalBytes > 0 && m.AvailableBytes - idle >= m.TotalBytes / 5)
            suggestions.Add(new WhySuggestion
            {
                Id = "standby-is-not-in-use", Note = true, Weight = 6,
                Text = $"{Bytes(m.AvailableBytes - idle)} of memory is cached, not in use. Windows fills spare memory with files it has read, because unused memory does nothing, and gives it up at once when a program asks. It does not need clearing.",
            });
        suggestions.Add(new WhySuggestion
        {
            Id = "memory-view", Note = true, Weight = 2, View = "memory",
            Text = "The Memory view lists every program with its processes, what each one is for, and which are growing.",
        });
        return new WhyReport
        {
            Part = commit ? WhyPart.Commit : WhyPart.Memory, Headline = commit ? promised : inUse, Facts = facts, Users = users, Remainder = remainder, Why = lines,
            Suggestions = Ranked(suggestions, context),
        };
    }

    /// <summary>
    /// "34 processes"; for PcTuner's own windows, when more than one is open, how many and how much of the
    /// figure is the one being looked at, which is what its footer shows.
    /// </summary>
    private static string Several(ProgramShare p, WhyContext context, Func<OwnWindow, double> figure) =>
        context.Own is { } own && p.Name.Equals(SelfInfo.DashboardName, StringComparison.OrdinalIgnoreCase)
            ? $"{p.Processes} PcTuner windows added up; this one is {N1(figure(own))}%"
            : $"{p.Processes} processes";

    // --- words from the catalog ---

    /// <summary>One program as the catalog sees it: what it is, where it stands, and the measurement a line may quote.</summary>
    private sealed record Subject(
        string Name, KnownProgram? Known, string Focus, double[]? Engines, int Kind, double Share, int Processes, long Bytes, WhyContext Context)
    {
        public string Label => Context.Catalog.Label(Name);
    }

    /// <summary>
    /// The lines for one program: its own line from the catalog when it is known, the best-fitting line from
    /// evidence when it is not, and after either any evidence line marked as adding to it.
    /// </summary>
    private static List<WhyLine> Explain(string part, Subject subject)
    {
        var lines = new List<WhyLine>();
        string own = subject.Known?.For(part) ?? "";
        var fitting = subject.Context.Catalog.Evidence.Where(e => e.Part == part && Fits(e.Engine, e.Family, e.Focus, subject, e.Adds)).ToList();
        if (own.Length > 0) lines.Add(new WhyLine(subject.Label, Fill(own, subject, subject.Kind), Known));
        else if (fitting.Where(e => !e.Adds).MaxBy(Specific) is { } general)
            lines.Add(new WhyLine(subject.Label, Fill(general.Why, subject, EngineOf(general.Engine, subject)), general.Basis));
        foreach (var extra in fitting.Where(e => e.Adds))
            lines.Add(new WhyLine(subject.Label, Fill(extra.Why, subject, EngineOf(extra.Engine, subject)), extra.Basis));
        // A catalog that could not be read has no line for anyone: the measurement is still said, in plain words.
        if (lines.Count == 0 && Plain(part) is { } plain) lines.Add(new WhyLine(subject.Label, Fill(plain, subject, subject.Kind), "by measurement"));
        return lines;

        static int Specific(EvidenceLine e) => (e.Engine.Length > 0 ? 2 : 0) + (e.Family.Length > 0 ? 2 : 0) + (e.Focus.Length > 0 ? 1 : 0);
    }

    /// <summary>What is said of a program when the catalog has nothing at all for the part.</summary>
    private static string? Plain(string part) => part switch
    {
        "gpu" => "{label} is using the {engine} ({share}). PcTuner has no description of this program.",
        "vram" => "{label} holds {memory} of the card's memory. PcTuner has no description of this program.",
        "cpu" => "{label} is using {share} of the processor. PcTuner has no description of this program.",
        "memory" => "{label} holds {memory}. PcTuner has no description of this program.",
        _ => null,
    };

    private static void Suggest(string part, Subject subject, List<WhySuggestion> into)
    {
        foreach (var entry in subject.Context.Catalog.Suggestions)
        {
            if (entry.Part != part || !Fits(entry.Engine, entry.Family, entry.Focus, subject, anyEngine: true)) continue;
            if (entry.Program.Length > 0 && subject.Known?.Id != entry.Program) continue;
            int kind = EngineOf(entry.Engine, subject);
            double share = entry.Engine.Length > 0 ? GpuEngines.At(subject.Engines, kind) : subject.Share;
            if (share < entry.MinShare) continue;
            double weight = share * (entry.Note ? 0.3 : 1) + (entry.Fix.Length + entry.Open.Length > 0 && !entry.Note ? 2 : 0);
            // One of each: when two programs fit the same entry, the larger share speaks.
            int same = into.FindIndex(x => x.Id == entry.Id);
            if (same >= 0 && into[same].Weight >= weight) continue;
            if (same >= 0) into.RemoveAt(same);
            into.Add(new WhySuggestion
            {
                Id = entry.Id, Text = Fill(entry.Text, subject, kind, share), Effect = Fill(entry.Effect, subject, kind, share), Note = entry.Note, Weight = weight,
                Fix = subject.Context.Fixes.Find(entry.Fix) is null ? "" : entry.Fix, Open = entry.Open,
            });
        }
    }

    /// <summary>The most useful first: what can be done before what only explains, larger shares before smaller.</summary>
    public static List<WhySuggestion> Ranked(IEnumerable<WhySuggestion> suggestions, WhyContext context) =>
        [.. suggestions.OrderBy(x => x.Note).ThenByDescending(x => x.Weight).ThenBy(x => x.Id, StringComparer.Ordinal).Take(SuggestionsShown)];

    /// <param name="anyEngine">
    /// True when an engine named by the entry only has to be in use (at least one percent); false when it has
    /// to be the program's busiest, which is what a line describing the program's use as a whole needs.
    /// </param>
    private static bool Fits(string engine, string family, string focus, Subject subject, bool anyEngine)
    {
        if (family.Length > 0 && subject.Known?.Family != family) return false;
        if (focus.Length > 0 && subject.Focus != focus) return false;
        if (engine.Length == 0) return true;
        int kind = Array.IndexOf(GpuEngines.Keys, engine);
        return anyEngine ? GpuEngines.At(subject.Engines, kind) >= 1 : kind == subject.Kind;
    }

    private static int EngineOf(string engine, Subject subject) => engine.Length > 0 ? Array.IndexOf(GpuEngines.Keys, engine) : subject.Kind;

    private static string Fill(string text, Subject subject, int kind, double? share = null)
    {
        if (!text.Contains('{')) return text;
        double figure = share ?? (kind >= 0 && subject.Engines is not null ? GpuEngines.At(subject.Engines, kind) : subject.Share);
        return text
            .Replace("{label}", subject.Label)
            .Replace("{share}", $"{(figure < 10 ? N1(figure) : N(figure))}%")
            .Replace("{processes}", subject.Processes == 1 ? "1 process" : $"{subject.Processes} processes")
            .Replace("{count}", subject.Processes.ToString(CultureInfo.InvariantCulture))
            .Replace("{memory}", Bytes(subject.Bytes))
            .Replace("{engine}", kind >= 0 ? GpuEngines.Words((GpuEngineKind)kind) : "graphics card")
            .Replace("{displays}", Displays(subject.Context.Displays));
    }

    /// <summary>" (3 here: 144, 60 and 60 Hz)", " (one here, at 144 Hz)", or nothing when the monitors could not be read.</summary>
    public static string Displays(IReadOnlyList<DisplayMode>? displays)
    {
        if (displays is not { Count: > 0 }) return "";
        if (displays.Count == 1) return $" (one here, at {displays[0].CurrentHz} Hz)";
        var rates = displays.OrderByDescending(d => d.CurrentHz).Select(d => d.CurrentHz.ToString(CultureInfo.InvariantCulture)).ToList();
        return $" ({displays.Count} here: {string.Join(", ", rates.Take(rates.Count - 1))} and {rates[^1]} Hz)";
    }

    // --- who is where ---

    /// <summary>"primary" for the app the analysis is centred on, "front" for the window in front, else "background".</summary>
    private static string Focus(string name, Snapshot s, UseInfo? use)
    {
        if (s.Workload.PrimaryPid != 0 && name.Equals(s.Workload.PrimaryName, StringComparison.OrdinalIgnoreCase)) return "primary";
        if (use is { Foreground.Length: > 0 } && name.Equals(use.Foreground, StringComparison.OrdinalIgnoreCase)) return "front";
        return "background";
    }

    private static List<string> Tags(string name, Snapshot s, UseInfo? use, WhyContext context)
    {
        var tags = new List<string>();
        // "in focus" is what the list of programs beside the drawing calls the app the analysis is centred on.
        // Without the collector's word on which window is in front, nothing is called background.
        string focus = Focus(name, s, use);
        if (focus == "primary") tags.Add("in focus");
        else if (focus == "front") tags.Add("in front");
        else if (use is { Foreground.Length: > 0 }) tags.Add("background");
        if (context.OnRecord.ContainsKey(name)) tags.Add("on record");
        return tags;
    }

    // --- figures ---

    private const string NoUse = "This collector does not send the totals by program, so PcTuner cannot say who is using it. Restart PcTuner so that the collector is the same version as this window.";

    /// <summary>Whether the minute averages have enough behind them to be worth quoting.</summary>
    private static bool Minute(UseInfo use) => use.MinuteSeconds >= 30;

    private static string N(double value) => Math.Round(value).ToString("0", CultureInfo.InvariantCulture);

    private static string N1(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    public static string Bytes(double bytes) => bytes >= Gb
        ? (bytes / Gb).ToString(bytes >= 100.0 * Gb ? "0" : "0.0", CultureInfo.InvariantCulture) + " GB"
        : Math.Round(bytes / Mb).ToString("0", CultureInfo.InvariantCulture) + " MB";
}
