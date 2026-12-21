namespace PcTuner.Core.Analysis;

/// <summary>
/// Runs the rules and keeps findings steady. A rule's condition has to hold for a few samples in a row before
/// its finding appears, and has to stay gone for a few before it clears. Without that, a value hovering at a
/// threshold would make a finding blink on and off every second.
/// </summary>
public sealed class RuleEngine(RuleSettings settings)
{
    private sealed class State
    {
        public int Hits;
        public int Misses;
        public Finding? Active;
    }

    private readonly Dictionary<string, State> _states = Rules.All.ToDictionary(r => r.Id, _ => new State());

    public List<Finding> Evaluate(RuleContext context)
    {
        var active = new List<Finding>();
        foreach (var (id, evaluate) in Rules.All)
        {
            var state = _states[id];
            var finding = evaluate(context);

            if (finding is not null)
            {
                finding.Id = id;
                state.Misses = 0;
                // Once raised, each new evaluation refreshes the evidence text.
                if (state.Active is not null || ++state.Hits >= settings.RaiseAfterSamples) state.Active = finding;
            }
            else
            {
                state.Hits = 0;
                if (state.Active is not null && ++state.Misses >= settings.ClearAfterSamples)
                {
                    state.Active = null;
                    state.Misses = 0;
                }
            }

            if (state.Active is not null) active.Add(state.Active);
        }

        // Stable sort: within a severity, findings keep the fixed order of the rule list.
        return [.. active.OrderByDescending(f => f.Severity)];
    }
}
