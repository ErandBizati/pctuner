using System.Numerics;

namespace PcTuner.Core.Machine;

/// <summary>Where one thread of the processor runs.</summary>
/// <param name="Core">The core it shares with its sibling, if it has one; counted from 0.</param>
/// <param name="Group">The cores that share its level-3 cache; counted from 0.</param>
/// <param name="Class">How capable the core is, as Windows ranks them: 0 is the least.</param>
public sealed record ThreadPlace(int Core, int Group, int Class)
{
    /// <summary>The place of every thread, by the number Windows gives it, from a bit mask for every core and every level-3 cache.</summary>
    /// <returns>Empty when the threads are not numbered without gaps, since the list could then not be read by number.</returns>
    public static IReadOnlyList<ThreadPlace> From(IReadOnlyList<(ulong Mask, int Class)> cores, IReadOnlyList<ulong> caches)
    {
        var places = new SortedDictionary<int, ThreadPlace>();
        var groups = caches.OrderBy(BitOperations.TrailingZeroCount).ToList();
        int number = 0;
        foreach (var (mask, kind) in cores.OrderBy(c => BitOperations.TrailingZeroCount(c.Mask)))
        {
            // Cores outside every level-3 cache (the low-power ones of some laptop chips) make a group of their own.
            int group = groups.FindIndex(g => (g & mask) != 0);
            if (group < 0) group = groups.Count;
            for (ulong left = mask; left != 0; left &= left - 1) places[BitOperations.TrailingZeroCount(left)] = new ThreadPlace(number, group, kind);
            number++;
        }
        return places.Count > 0 && places.Keys.Last() == places.Count - 1 ? [.. places.Values] : [];
    }

    /// <summary>A stand-in for when Windows has not said: one kind of core, two threads to each where that comes out even.</summary>
    /// <param name="perGroup">How many threads share a level-3 cache.</param>
    public static IReadOnlyList<ThreadPlace> Guess(int threads, int perGroup = int.MaxValue) =>
        [.. Enumerable.Range(0, threads).Select(i => new ThreadPlace(threads % 2 == 0 && threads > 2 ? i / 2 : i, i / perGroup, 0))];

    /// <summary>
    /// The places of a pretend processor, for checking the drawing: a comma between caches, a plus between kinds
    /// of core, "x2" for two threads a core. "8x2,8x2" is a Ryzen 9, "8x2+16" a Core i9.
    /// </summary>
    public static IReadOnlyList<ThreadPlace> Parse(string layout)
    {
        var places = new List<ThreadPlace>();
        string[] groups = layout.Split(',');
        int core = 0;
        for (int group = 0; group < groups.Length; group++)
        {
            string[] kinds = groups[group].Split('+');
            for (int kind = 0; kind < kinds.Length; kind++)
            {
                string[] parts = kinds[kind].Split('x');
                for (int n = int.Parse(parts[0]); n > 0; n--, core++)
                    for (int t = parts.Length > 1 ? int.Parse(parts[1]) : 1; t > 0; t--) places.Add(new ThreadPlace(core, group, kinds.Length - 1 - kind));
            }
        }
        return places;
    }
}
