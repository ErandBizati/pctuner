using PcTuner.Core;

namespace PcTuner.App;

/// <summary>
/// The order of the memory view's list: most commit first, with a program overtaking the one above only when
/// clearly ahead, so near-equals do not swap places as they wobble. The same idea as <see cref="ProcessRanker"/>.
/// </summary>
public sealed class MemoryRanker
{
    private const double OvertakeRatio = 1.04;       // must exceed the row above by 4%...
    private const long OvertakeMargin = 24L << 20;   // ...and by 24 MB

    private readonly List<string> _order = [];

    public List<ProgramUse> Rank(List<ProgramUse> programs)
    {
        var byName = new Dictionary<string, ProgramUse>(StringComparer.OrdinalIgnoreCase);
        foreach (var use in programs) byName[use.Name] = use;

        _order.RemoveAll(name => !byName.ContainsKey(name));
        foreach (var use in programs.OrderByDescending(u => u.PrivateBytes))
            if (!_order.Contains(use.Name, StringComparer.OrdinalIgnoreCase)) _order.Add(use.Name);

        for (int i = 1; i < _order.Count; i++)
        {
            for (int j = i; j > 0 && Overtakes(byName[_order[j]], byName[_order[j - 1]]); j--)
                (_order[j], _order[j - 1]) = (_order[j - 1], _order[j]);
        }
        return _order.ConvertAll(name => byName[name]);
    }

    private static bool Overtakes(ProgramUse lower, ProgramUse upper) =>
        lower.PrivateBytes > upper.PrivateBytes * OvertakeRatio + OvertakeMargin;
}

/// <summary>
/// Gives the largest programs a colour each and lets them keep it: the colour follows the program, not its
/// place in the list, or two programs trading places would swap colours. A program that drops out frees its
/// colour for the next.
/// </summary>
public sealed class ColorSlots(int count)
{
    private readonly string?[] _holders = new string?[count];

    /// <summary>Returns the slot for each of the given names, which must not be more than there are slots.</summary>
    public Dictionary<string, int> Assign(IReadOnlyList<string> names)
    {
        for (int i = 0; i < _holders.Length; i++)
            if (_holders[i] is { } held && !names.Contains(held, StringComparer.OrdinalIgnoreCase)) _holders[i] = null;

        foreach (var name in names)
        {
            if (Array.Exists(_holders, h => string.Equals(h, name, StringComparison.OrdinalIgnoreCase))) continue;
            int free = Array.IndexOf(_holders, null);
            if (free >= 0) _holders[free] = name;
        }

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _holders.Length; i++)
            if (_holders[i] is { } name) result[name] = i;
        return result;
    }
}
