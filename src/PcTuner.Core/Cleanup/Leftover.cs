using System.Security.Cryptography;
using System.Text;

namespace PcTuner.Core.Cleanup;

public enum LeftoverKind
{
    /// <summary>A folder no uninstall entry names.</summary>
    ProgramFolder,
    /// <summary>An uninstall entry whose uninstaller or install folder is missing.</summary>
    BrokenUninstallEntry,
    /// <summary>A service whose program file is missing.</summary>
    Service,
    /// <summary>A scheduled task whose program file is missing.</summary>
    ScheduledTask,
    /// <summary>A Run or RunOnce value, or a Startup folder item, whose target is missing.</summary>
    StartupEntry,
    /// <summary>A Start menu or desktop shortcut whose target is missing.</summary>
    Shortcut,
    /// <summary>A running process whose program file is gone.</summary>
    Process,
    /// <summary>Only from <see cref="LeftoverFinder.FindTraces"/>: an uninstall entry that is still fine.</summary>
    InstalledProgram,
    /// <summary>Never from the finder: a file or folder picked on the drive map (<see cref="CleanupEngine.PreviewPath"/>), as the removal log records it.</summary>
    DriveMapItem,
}

public enum Confidence
{
    /// <summary>Some fact points the other way, or the location is one where programs keep data without an uninstall entry.</summary>
    Weak,
    Strong,
}

public enum LeftoverAction
{
    /// <summary>PcTuner can move it to the Recycle Bin (two presses).</summary>
    Recycle,
    /// <summary>PcTuner can remove the HKCU Run or RunOnce value, keeping it in the removal log to put back.</summary>
    RemoveRunValue,
    /// <summary>Only a person can do it, by the steps in <see cref="Leftover.ManualStep"/>; usually as an administrator.</summary>
    ManualStep,
    /// <summary>Nothing to do here, or not yet (see the manual step text for why).</summary>
    Nothing,
}

/// <summary>
/// The heading an item is listed under, so the dashboard can show the groups apart and keep
/// <see cref="SavedData"/> folded by default: it is mostly saved games and settings of programs that are gone.
/// </summary>
public static class LeftoverGroup
{
    public const string ProgramFolders = "Program folders";
    public const string SavedData = "Saved data of programs no longer installed";
    public const string BrokenEntries = "Broken entries";
    public const string StartupAndShortcuts = "Start-up and shortcuts";
    public const string ServicesAndTasks = "Services and tasks";
    public const string RunningPrograms = "Running programs";
    public const string InstalledPrograms = "Installed programs";

    /// <summary>Every group, in the order the dashboard lists them.</summary>
    public static readonly IReadOnlyList<string> All = [ProgramFolders, BrokenEntries, StartupAndShortcuts, ServicesAndTasks, RunningPrograms, InstalledPrograms, SavedData];

    /// <summary>The groups that start folded.</summary>
    public static bool FoldedByDefault(string group) => group == SavedData;
}

/// <summary>One thing found, with the facts behind it and what can be done about it.</summary>
public sealed record Leftover
{
    /// <summary>The heading it belongs under: one of <see cref="LeftoverGroup"/>.</summary>
    public string Group { get; init; } = LeftoverGroup.ProgramFolders;

    /// <summary>Stable for the same kind and location, so a preview and a removal can be matched.</summary>
    public string Id => MakeId(Kind, Path ?? "", Registry ?? "", ValueName ?? "");

    public required LeftoverKind Kind { get; init; }
    public required string Title { get; init; }
    /// <summary>The file or folder, when the item is one.</summary>
    public string? Path { get; init; }
    /// <summary>The registry key, for uninstall entries and Run values; the service or task name for those.</summary>
    public string? Registry { get; init; }
    /// <summary>The Run value's name, for start-up entries in the registry.</summary>
    public string? ValueName { get; init; }
    /// <summary>The Run value's data (the command), for start-up entries in the registry.</summary>
    public string? ValueData { get; init; }
    public RunKey? RunKey { get; init; }

    public long? SizeBytes { get; init; }
    public int? FileCount { get; init; }
    /// <summary>The walk stopped at its time limit: the size is "at least".</summary>
    public bool SizeIsLowerBound { get; init; }
    /// <summary>The newest change found in it (UTC).</summary>
    public DateTime? LastChangeUtc { get; init; }

    public IReadOnlyList<string> Evidence { get; init; } = [];
    public Confidence Confidence { get; init; }
    public LeftoverAction Action { get; init; }
    /// <summary>Exact steps a person takes, for <see cref="LeftoverAction.ManualStep"/> (and why not, for Nothing).</summary>
    public string ManualStep { get; init; } = "";
    public bool NeedsAdministrator { get; init; }

    /// <summary>"at least 1.2 GB", "340 MB", or "" when not measured.</summary>
    public string SizeText => SizeBytes is { } b ? (SizeIsLowerBound ? "at least " : "") + Bytes(b) : "";

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };

    internal static string MakeId(LeftoverKind kind, string path, string registry, string value)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}|{path.ToUpperInvariant()}|{registry.ToUpperInvariant()}|{value}"));
        return Convert.ToHexString(hash, 0, 12);
    }
}

/// <summary>What a scan found, how long it took, and what it could not look at.</summary>
public sealed record LeftoverReport
{
    public IReadOnlyList<Leftover> Items { get; init; } = [];
    public TimeSpan Elapsed { get; init; }
    /// <summary>Sentences about sources that could not be read or a scan that stopped early.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
    public bool Cancelled { get; init; }
    public bool StoppedAtTimeLimit { get; init; }
    public int ProgramsSeen { get; init; }
    public int FoldersSeen { get; init; }
}
