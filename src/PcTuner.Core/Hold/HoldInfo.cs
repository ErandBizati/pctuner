namespace PcTuner.Core.Hold;

// Wire types for holding a program: every process of it is suspended and its memory handed back to
// Windows, until it is released. PcTuner never ends a process; a held one resumes exactly where it was.

public enum HoldState { Held, Releasing, Released, Failed }

/// <summary>One program on hold.</summary>
public sealed class HoldRecord
{
    public string Id { get; set; } = "";
    public string Program { get; set; } = "";
    public DateTimeOffset Since { get; set; }
    public HoldState State { get; set; }
    public int Processes { get; set; }
    /// <summary>What its processes held in RAM just before, and what they hold now.</summary>
    public long WorkingSetBeforeBytes { get; set; }
    public long WorkingSetNowBytes { get; set; }
    /// <summary>Its commit, which a hold does not give back: Windows keeps the promise until the program ends.</summary>
    public long PrivateBytes { get; set; }
    /// <summary>When it will be released by itself, if a limit was set.</summary>
    public DateTimeOffset? Until { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>Whether a program may be held, asked before the button is offered.</summary>
public sealed class HoldCheck
{
    public string Program { get; set; } = "";
    public bool Allowed { get; set; }
    /// <summary>Why not, in a sentence; or, when allowed, what the user must know first.</summary>
    public string Reason { get; set; } = "";
    public int Processes { get; set; }
    public long WorkingSetBytes { get; set; }
    public long PrivateBytes { get; set; }
}

/// <summary>Sent when it changes and now and then.</summary>
public sealed class HoldInfo
{
    public List<HoldRecord> Held { get; set; } = [];
    /// <summary>Recently released, newest first, so the screen can say what came back.</summary>
    public List<HoldRecord> Recent { get; set; } = [];
}
