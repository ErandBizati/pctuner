using PcTuner.Core.Analysis;
using PcTuner.Core.Guided;

namespace PcTuner.Core.Why;

/// <summary>The parts of the PC that can be asked "what is using this, and why?".</summary>
public enum WhyPart
{
    /// <summary>The graphics card's engines: who is drawing, decoding and encoding.</summary>
    Graphics,
    /// <summary>The graphics card's own memory.</summary>
    GraphicsMemory,
    Processor,
    /// <summary>RAM in use.</summary>
    Memory,
    /// <summary>Commit: memory promised to programs, in RAM or not.</summary>
    Commit,
}

/// <summary>What the report may use besides the sample itself. All of it was read; none of it can change anything.</summary>
public sealed record WhyContext
{
    public WhyCatalog Catalog { get; init; } = WhyCatalog.Default;
    public GuidedCatalog Fixes { get; init; } = GuidedCatalog.Default;
    /// <summary>The monitors and their refresh rates, when they could be read; null otherwise.</summary>
    public IReadOnlyList<DisplayMode>? Displays { get; init; }
    /// <summary>Programs with something on record, by file name, with the record's one-line summary.</summary>
    public IReadOnlyDictionary<string, string> OnRecord { get; init; } = new Dictionary<string, string>();
    /// <summary>The logical processor that was clicked, or -1 for the processor as a whole.</summary>
    public int Core { get; init; } = -1;
    /// <summary>
    /// The dashboard window the report is made for, as the collector reports it (<see cref="SelfInfo.Windows"/>);
    /// null when it does not. With several PcTuner windows open their row is all of them added up, and this
    /// is what says how much of it is the one being looked at.
    /// </summary>
    public OwnWindow? Own { get; init; }
    /// <summary>The graphics card that was clicked, as its place in <see cref="Snapshot.Gpus"/>; -1 for the main one.</summary>
    public int Card { get; init; } = -1;
}

/// <summary>One program in "what is using it".</summary>
/// <param name="Name">The file name, as the rest of PcTuner knows the program.</param>
/// <param name="Label">What to call it.</param>
/// <param name="Value">Its figure as a number: percent, or bytes.</param>
/// <param name="Share">The length of its bar, 0 to 1: its part of everything in use.</param>
/// <param name="Figure">The figure as shown: "24%", "3.1 GB".</param>
/// <param name="Detail">The small print: which engine, how many processes, the last minute.</param>
/// <param name="Tags">"in focus", "in front", "background", "on record".</param>
public sealed record WhyUser(string Name, string Label, double Value, double Share, string Figure, string Detail, IReadOnlyList<string> Tags);

/// <summary>One line of "why": what the program is, or what the measurement says.</summary>
/// <param name="Basis">What the line rests on, in a few words.</param>
public sealed record WhyLine(string Program, string Text, string Basis);

/// <summary>Something that can be done about it. Words, and at most one button that opens something that already exists.</summary>
public sealed record WhySuggestion
{
    public string Id { get; init; } = "";
    public string Text { get; init; } = "";
    /// <summary>What to expect, stated modestly; "" when the text says it all.</summary>
    public string Effect { get; init; } = "";
    /// <summary>A step-by-step fix to offer, by id; "" for none.</summary>
    public string Fix { get; init; } = "";
    /// <summary>A Windows page from the fixed list to offer, by id; "" for none.</summary>
    public string Open { get; init; } = "";
    /// <summary>One of PcTuner's own views to offer: "memory", "record", "setup"; "" for none.</summary>
    public string View { get; init; } = "";
    /// <summary>Explains rather than asks for anything.</summary>
    public bool Note { get; init; }
    /// <summary>For the order: roughly how much of the part it is about.</summary>
    public double Weight { get; init; }
}

/// <summary>Everything the inspector shows for a part: the figure, who is using it, why, and what can be done.</summary>
public sealed record WhyReport
{
    public WhyPart Part { get; init; }
    /// <summary>The figure in one sentence, naming what was counted and by whom.</summary>
    public string Headline { get; init; } = "";
    public IReadOnlyList<string> Facts { get; init; } = [];
    public IReadOnlyList<WhyUser> Users { get; init; } = [];
    /// <summary>What the users' figures are and what they add up to, including what is left over.</summary>
    public string Remainder { get; init; } = "";
    public IReadOnlyList<WhyLine> Why { get; init; } = [];
    public IReadOnlyList<WhySuggestion> Suggestions { get; init; } = [];
    /// <summary>Said in place of the lists when the collector did not send what they are made from.</summary>
    public string Missing { get; init; } = "";
}
