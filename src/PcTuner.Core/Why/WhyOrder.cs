namespace PcTuner.Core.Why;

/// <summary>
/// Keeps a ranked list still. Figures wobble every second, and two programs that are nearly level would
/// trade places each time; here one overtakes the one above it only when it is clearly ahead. The same idea
/// as the dashboard's other lists.
/// </summary>
public static class WhyOrder
{
    /// <summary>A lower row must exceed the one above by this ratio, and by this part of the largest figure.</summary>
    public const double Ratio = 1.15, Margin = 0.02;

    /// <param name="previous">The names in the order they were last shown.</param>
    /// <param name="users">The users now, largest first.</param>
    public static List<WhyUser> Stable(IReadOnlyList<string> previous, IReadOnlyList<WhyUser> users)
    {
        var byName = new Dictionary<string, WhyUser>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in users) byName[user.Name] = user;

        var order = new List<WhyUser>();
        foreach (string name in previous)
            if (byName.Remove(name, out var kept)) order.Add(kept);
        foreach (var user in users)
            if (byName.ContainsKey(user.Name)) order.Add(user); // new to the list: below those already there, largest first

        double margin = users.Count > 0 ? users.Max(u => u.Value) * Margin : 0;
        for (int i = 1; i < order.Count; i++)
            for (int j = i; j > 0 && order[j].Value > order[j - 1].Value * Ratio + margin; j--)
                (order[j], order[j - 1]) = (order[j - 1], order[j]);
        return order;
    }
}
