using PcTuner.Core.Why;
using static PcTuner.Core.Analysis.RuleContext;

namespace PcTuner.Core.Analysis;

/// <summary>
/// Findings for a part that is busy while nothing demanding is running. They name who is using it, with
/// each one's share and what the shares add up to, and leave the judging to the person: every program named
/// is doing something, and whether that is wanted is theirs to say. The Cockpit's inspector has the detail.
/// </summary>
public static class IdleRules
{
    public const string GraphicsId = "gpu-busy-idle", ProcessorId = "cpu-busy-idle", MemoryId = "memory-high-idle";

    private const int Named = 3;

    public static Finding? GraphicsBusy(RuleContext c)
    {
        if (!c.Idle.Graphics || c.Latest.Use is not { } use) return null;
        var card = IdleUse.OfGraphics(use);
        if (card.Kind < 0) return null;

        var users = IdleUse.OnEngine(use, card.Kind).Take(Named).ToList();
        string engine = GpuEngines.Words((GpuEngineKind)card.Kind);
        string who = users.Count == 0
            ? "No single program stands out."
            : $"Using it now: {string.Join(", ", users.Select(u => $"{Name(u.Program.Name)} {u.Percent:0}%"))}: {Math.Min(card.Total, users.Sum(u => u.Percent)):0} of {card.Total:0}%.";
        string front = IdleUse.Front(use) is { } f && card.Front >= 1 ? $" {Name(f.Name)} is the window in front; the other {card.Background:0}% is in the background."
            : IdleUse.OwnInFront(use) ? OwnShare(GpuEngines.At(use.Programs.Find(p => p.Name.Equals(IdleUse.Own, StringComparison.OrdinalIgnoreCase))?.Engines, card.Kind)) : "";
        string driver = MainGpu(c.Latest) is { } gpu && Math.Abs(gpu.UtilPercent - card.Total) >= 5
            ? $" The graphics driver's own load figure is {gpu.UtilPercent:0}%; it is counted differently and need not agree."
            : "";
        return new Finding
        {
            Severity = Severity.Info,
            Title = "The graphics card is busy with nothing demanding running",
            Evidence = $"For {Lasting(c.Idle.GraphicsSeconds)} Windows has counted about {card.Total:0}% of the card's {engine} in use, and PcTuner has detected no game or other heavy graphics program. {who}{front}{driver}",
            Advice = "This is not a fault: each of these is using the card for something, and a video call, a video playing or a recording counts. If it is something you are using, this is expected. Click the graphics card in the Cockpit to see what each one is doing and what can be changed.",
        };
    }

    public static Finding? ProcessorBusy(RuleContext c)
    {
        if (!c.Idle.Processor || c.Latest.Use is not { } use) return null;
        var (total, background) = IdleUse.OfProcessor(use);

        // The program in front is the person's own doing, so it is left out of the list.
        var users = IdleUse.OnProcessor(use).Where(p => !IdleUse.IsFront(use, p.Name)).Take(Named).ToList();
        string who = users.Count == 0
            ? "It is spread over many programs, none of them large."
            : $"Using the most: {string.Join(", ", users.Select(u => $"{Name(u.Name)} {u.Cpu:0}%{(u.Processes > 1 ? $" ({u.Processes} processes)" : "")}"))}: {Math.Min(background, users.Sum(u => u.Cpu)):0} of {background:0}%.";
        return new Finding
        {
            Severity = Severity.Info,
            Title = "The processor is busy in the background",
            Evidence = IdleUse.Front(use) is null
                ? $"For {Lasting(c.Idle.ProcessorSeconds)} programs have used about {background:0}% of the processor, with no game detected. {who}"
                : $"For {Lasting(c.Idle.ProcessorSeconds)} programs other than the window in front have used about {background:0}% of the processor ({total:0}% with it), with no game detected. {who}",
            Advice = "If one of them is doing something you asked for, this is expected. Click the processor in the Cockpit to see what each one is and what can be changed.",
        };
    }

    public static Finding? MemoryHigh(RuleContext c)
    {
        if (!c.Idle.Memory) return null;
        var memory = c.Latest.Memory;
        if (memory.TotalBytes <= 0) return null;
        long used = memory.TotalBytes - memory.AvailableBytes;

        var holders = c.Latest.Programs.OrderByDescending(p => p.WorkingSetBytes).Take(Named).Where(p => p.WorkingSetBytes >= 256L << 20).ToList();
        string who = holders.Count == 0
            ? "No single program stands out."
            : $"In RAM now: {string.Join(", ", holders.Select(p => $"{Name(p.Name)} {Gb(p.WorkingSetBytes)} GB{(p.Processes > 1 ? $" ({p.Processes} processes)" : "")}"))}.";
        return new Finding
        {
            Severity = Severity.Info,
            Title = "Memory is mostly in use with no game detected",
            Evidence = $"{Gb(used)} of {Gb(memory.TotalBytes)} GB of RAM is in use ({100.0 * used / memory.TotalBytes:0}%), and has been for {Lasting(c.Idle.MemorySeconds)}. {who}",
            Advice = "Windows moves what is not being used to the page file when a program needs room, which costs time. Click a memory module in the Cockpit to see what holds it and what can be freed.",
        };
    }

    /// <summary>
    /// Said when PcTuner's own window is the one in front: its share is in the total, and how much that is.
    /// With the Cockpit at its default pace that is two or three percent, so the figure is given, not implied.
    /// </summary>
    private static string OwnShare(double percent) => percent >= 1
        ? $" PcTuner is the window in front; its own {percent:0}% is counted with the rest."
        : " PcTuner is the window in front; its own share, under 1%, is counted with the rest.";

    private static string Name(string fileName) => WhyCatalog.Default.ShortLabel(fileName);

    private static string Gb(double bytes) => (bytes / (1L << 30)).ToString("0.0");

    /// <summary>"the last minute", "the last 4 minutes".</summary>
    private static string Lasting(double seconds) => seconds < 90 ? "the last minute" : $"the last {Math.Round(seconds / 60):0} minutes";
}
