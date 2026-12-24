namespace PcTuner.Core.Why;

/// <summary>
/// How much of a part is in use by programs other than the one in front. This is the figure behind "busy
/// while nothing demanding is in front": the window someone is looking at is theirs to use the PC with, and
/// what everything else takes is what they may not know about. Pure, so the rule, the step-by-step check
/// and the tests all read it the same way.
/// </summary>
public static class IdleUse
{
    /// <param name="Kind">The busiest kind of engine, as an index of <see cref="GpuEngineKind"/>; -1 when the card is not in use.</param>
    /// <param name="Total">Every program's load on that engine, added up.</param>
    /// <param name="Front">The part of it that belongs to the program in front.</param>
    public readonly record struct Graphics(int Kind, double Total, double Front)
    {
        public double Background => Math.Max(0, Total - Front);
    }

    public static Graphics OfGraphics(UseInfo use)
    {
        var (kind, total) = GpuEngines.Busiest(use.GpuEngines);
        if (kind < 0) return new Graphics(-1, 0, 0);
        return new Graphics(kind, total, Math.Min(total, GpuEngines.At(Front(use)?.Engines, kind)));
    }

    /// <summary>The processor time programs account for, and the part of it that is not the program in front.</summary>
    public static (double Total, double Background) OfProcessor(UseInfo use) =>
        (use.CpuPrograms, Math.Max(0, use.CpuPrograms - Math.Min(use.CpuPrograms, Front(use)?.Cpu ?? 0)));

    public static ProgramShare? Front(UseInfo use) =>
        use.Foreground.Length == 0 ? null : use.Programs.Find(p => p.Name.Equals(use.Foreground, StringComparison.OrdinalIgnoreCase));

    /// <summary>The programs using one kind of engine, most first, leaving out anything under half a percent.</summary>
    public static List<(ProgramShare Program, double Percent)> OnEngine(UseInfo use, int kind) =>
        [.. use.Programs.Select(p => (p, GpuEngines.At(p.Engines, kind))).Where(x => x.Item2 >= 0.5).OrderByDescending(x => x.Item2)];

    public static List<ProgramShare> OnProcessor(UseInfo use) => [.. use.Programs.Where(p => p.Cpu >= 0.5).OrderByDescending(p => p.Cpu)];
}
