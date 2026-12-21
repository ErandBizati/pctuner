using PcTuner.Core.Cleanup;

namespace PcTuner.App;

/// <summary>
/// Everything the Leftovers section and the drive map's "Move to Recycle Bin…" read or do, behind one switch:
/// the real PC (<see cref="RealLeftovers"/>) or the demo's pretend one (<see cref="DemoLeftovers"/>), so a demo run
/// can never fall through to a real file, registry value or Recycle Bin. Every call but <see cref="History"/> is
/// slow or may wait for Windows: call them off the UI thread.
/// </summary>
public interface ILeftoverSource
{
    bool Pretend { get; }

    /// <summary>Reads only. About 5 seconds on a real PC.</summary>
    LeftoverReport FindLeftovers(CancellationToken cancel);

    /// <summary>Reads only.</summary>
    LeftoverReport FindTraces(string programName, CancellationToken cancel);

    /// <summary>The first press: writes nothing.</summary>
    CleanupPreview Preview(Leftover item);

    /// <summary>The second press: re-reads everything (about 2 seconds) and acts.</summary>
    CleanupResult Remove(Leftover item);

    /// <summary>The first press for a path picked on the drive map. <paramref name="isFolder"/> and <paramref name="bytes"/> are what the map says; only the demo uses them.</summary>
    CleanupPreview PreviewPath(string path, bool isFolder, long bytes);

    /// <summary>The second press for a path picked on the drive map.</summary>
    CleanupResult RemovePath(string path);

    CleanupResult PutBack(string entryId);

    /// <summary>Every removal so far, newest first.</summary>
    IReadOnlyList<CleanupEntry> History { get; }
}

/// <summary>The real PC: Windows' sources, read only, and the engine with the real Recycle Bin and <c>cleanup.json</c>.</summary>
internal sealed class RealLeftovers(IntPtr ownerWindow) : ILeftoverSource
{
    // The engine reads cleanup.json when made: only when first needed, on whichever thread needs it.
    private readonly Lazy<CleanupEngine> _engine = new(() => new CleanupEngine(CleanupSources.Windows(), new Recycler(ownerWindow), new WindowsRunValues(), new CleanupJournal()));

    public bool Pretend => false;

    public LeftoverReport FindLeftovers(CancellationToken cancel) => new LeftoverFinder(CleanupSources.Windows()).FindLeftovers(cancel);

    public LeftoverReport FindTraces(string programName, CancellationToken cancel) => new LeftoverFinder(CleanupSources.Windows()).FindTraces(programName, cancel);

    public CleanupPreview Preview(Leftover item) => _engine.Value.Preview(item);

    public CleanupResult Remove(Leftover item) => _engine.Value.Remove(item);

    public CleanupPreview PreviewPath(string path, bool isFolder, long bytes) => _engine.Value.PreviewPath(path);

    public CleanupResult RemovePath(string path) => _engine.Value.RemovePath(path);

    public CleanupResult PutBack(string entryId) => _engine.Value.PutBack(entryId);

    public IReadOnlyList<CleanupEntry> History => _engine.Value.History;
}
