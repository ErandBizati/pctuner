namespace PcTuner.Core;

/// <summary>
/// One source of telemetry. Samplers are vendor- or API-specific; the snapshot they fill is not,
/// so supporting new hardware means adding a sampler, not changing consumers.
/// </summary>
public interface ISampler : IDisposable
{
    /// <summary>Fills this sampler's part of the snapshot. Called once per tick, in registration order.</summary>
    /// <param name="elapsedSeconds">Time since the previous call; 0 on the first call, when rates cannot be computed yet.</param>
    void Sample(Snapshot snapshot, double elapsedSeconds);
}
