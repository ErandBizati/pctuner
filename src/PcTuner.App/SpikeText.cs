using System.Globalization;
using PcTuner.Core.Spikes;

namespace PcTuner.App;

/// <summary>Which spikes the history view lists.</summary>
public enum SpikeFilter { All, Processor, Core, Graphics }

/// <summary>
/// Spikes as the history view and the inspector write them. Only facts: what rose, how far, when, and whose
/// use rose with it; the collector's own sentence says the rest. Pure, so it is tested.
/// </summary>
public static class SpikeText
{
    private static string N(double value) => value.ToString("0", CultureInfo.InvariantCulture);

    /// <summary>The small label over a card: which kind of reading it was.</summary>
    public static string Kind(SpikeEntry e) => e.Signal switch
    {
        SpikeSignal.Core => "ONE LOGICAL PROCESSOR",
        SpikeSignal.Gpu => "GRAPHICS CARD",
        _ => "PROCESSOR",
    };

    /// <summary>
    /// What spiked, in a few words: "Processor 31% → 100%", "Logical processor 7 at 98%" (and how many others
    /// rose with it), "Graphics card 40% → 92%".
    /// </summary>
    public static string What(SpikeEntry e)
    {
        switch (e.Signal)
        {
            case SpikeSignal.Core:
                int others = e.Indexes.Count(i => i != e.Index);
                string more = others switch { 0 => "", 1 => " (and 1 other)", _ => $" (and {others} others)" };
                return $"Logical processor {e.Index} at {N(e.Peak)}%{more}";
            case SpikeSignal.Gpu:
                string card = e.Units > 1 ? $"Graphics card {Math.Max(0, e.Index)}" : "Graphics card";
                return $"{card} {N(e.Baseline)}% → {N(e.Peak)}%";
            default:
                return $"Processor {N(e.Baseline)}% → {N(e.Peak)}%";
        }
    }

    /// <summary>How long it lasted: "9 s", "about a second", "1 min 20 s".</summary>
    public static string Length(double seconds) => seconds switch
    {
        < 1.5 => "about a second",
        < 90 => $"{N(seconds)} s",
        _ => $"{(int)(seconds / 60)} min {N(seconds % 60)} s",
    };

    /// <summary>The line at the top right of a card: when, how long, and how many times when several were merged.</summary>
    public static string When(SpikeEntry e, DateTimeOffset now)
    {
        string when = HealthText.Moment(e.At, now);
        if (e.Times > 1)
        {
            string last = e.LastAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            if (last != e.At.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)) when += $" to {last}";
        }
        return $"{when}  ·  {Length(e.Seconds)}";
    }

    /// <summary>"×3" when the entry stands for several spikes of the same cause, else "".</summary>
    public static string Count(SpikeEntry e) => e.Times > 1 ? $"×{e.Times}" : "";

    /// <summary>
    /// A program's rise as the collector's sentence gives it: points of the processor or of a graphics engine,
    /// or for one logical processor its rise counted in one core's worth.
    /// </summary>
    public static string Rise(SpikeEntry e, SpikeProgram p) => e.Signal == SpikeSignal.Core
        ? $"+{N(p.Rise * Math.Max(1, e.Units))}% of one core"
        : $"+{N(p.Rise)} points";

    /// <summary>"in focus", "just started" or "background".</summary>
    public static string Tag(SpikeProgram p) => p.NewlyStarted ? "just started" : p.InFocus ? "in focus" : "background";

    /// <summary>The bar's length, 0 to 1.</summary>
    public static double Share(SpikeProgram p) => double.IsFinite(p.Share) ? Math.Clamp(p.Share, 0, 1) : 0;

    /// <summary>The drivers' line, only when their share rose: "Drivers 0.7% → 6.2% of the processor".</summary>
    public static string Drivers(SpikeEntry e) =>
        e.DriversRose && e.DriversPeak is { } peak
            ? string.Create(CultureInfo.InvariantCulture, $"Drivers (DPC and interrupts) {e.DriversBaseline ?? 0:0.#}% → {peak:0.#}% of the processor")
            : "";

    public static bool Matches(SpikeEntry e, SpikeFilter filter) => filter switch
    {
        SpikeFilter.Processor => e.Signal == SpikeSignal.Cpu,
        SpikeFilter.Core => e.Signal == SpikeSignal.Core,
        SpikeFilter.Graphics => e.Signal == SpikeSignal.Gpu,
        _ => true,
    };

    /// <summary>
    /// Identifies an entry across sends. A merged entry keeps its start, so this does not change when a repeat
    /// joins it; the index tells apart two cores that spiked in the same second.
    /// </summary>
    public static string Key(SpikeEntry e) => $"{e.Signal}|{e.Index}|{e.At.UtcTicks}";

    /// <summary>
    /// A short fingerprint of everything shown, so a resend of the same journal (every 30 samples) changes
    /// nothing on screen.
    /// </summary>
    public static string Signature(SpikeInfo info) =>
        $"{info.Kept}|" + string.Join(";", info.Spikes.Select(e => $"{Key(e)}|{e.LastAt.UtcTicks}|{e.Times}|{e.Peak}|{e.Seconds}|{e.Explanation?.Length ?? 0}"));

    /// <summary>
    /// The spikes that belong to a part of the drawing, newest first: the processor (cpu.total and its other
    /// figures) has every processor spike, a logical processor's tile (cpu.core.N) the ones it was among,
    /// a graphics card (gpu.N.*) its own. Null when the part has no spikes of its kind.
    /// </summary>
    public static IEnumerable<SpikeEntry>? ForPart(string tag, IEnumerable<SpikeEntry> spikes)
    {
        string[] parts = tag.Split('.');
        if (parts is ["cpu", "core", var n] && int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out int core))
            return spikes.Where(e => e.Signal == SpikeSignal.Core && (e.Index == core || e.Indexes.Contains(core)));
        if (parts is ["cpu", ..])
            return spikes.Where(e => e.Signal is SpikeSignal.Cpu or SpikeSignal.Core);
        if (parts is ["gpu", var c, ..] && int.TryParse(c, NumberStyles.None, CultureInfo.InvariantCulture, out int card))
            return spikes.Where(e => e.Signal == SpikeSignal.Gpu && (Math.Max(0, e.Index) == card || e.Indexes.Contains(card)));
        return null;
    }

    /// <summary>
    /// Whose use rose with it, in a few words, for the inspector. For one logical processor it says the program
    /// rose at the same moment, not that it ran there: Windows does not say which program ran on which core.
    /// </summary>
    public static string Who(SpikeEntry e)
    {
        // A journal from disk or the pipe may carry nulls where lists and text belong.
        if (e.Programs is not { Count: > 0 }) return "No program's use rose with it";
        var lead = e.Programs[0];
        string first = Core.Analysis.RuleContext.Short(lead.Name);
        if (e.Signal == SpikeSignal.Core)
            return e.Explained ? $"{first} rose at the same moment; not tied to the core" : "No program accounts for most of it";
        return e.Explained ? $"{first}, {Tag(lead)}, {Rise(e, lead)}" : "No program accounts for most of it";
    }
}
