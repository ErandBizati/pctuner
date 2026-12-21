namespace PcTuner.Core.Guided;

public enum StepState
{
    /// <summary>Not reached yet.</summary>
    Waiting,
    /// <summary>The one to do now.</summary>
    Current,
    /// <summary>Done, and the check still found the problem.</summary>
    DidNotHelp,
    Skipped,
    /// <summary>The step after which the problem was gone.</summary>
    Fixed,
}

public enum GuidedOutcome
{
    InProgress,
    Fixed,
    /// <summary>Every step was tried or skipped and the problem is still there.</summary>
    NotFixed,
    /// <summary>Closed part-way.</summary>
    Abandoned,
}

/// <summary>
/// One walk through a guided fix: which step is current, what the check said, and how it ended. It is only
/// bookkeeping; it performs nothing and reads nothing itself. The caller runs the check and hands the result
/// in, which is what keeps this testable without a PC.
///
/// The order of events is: <see cref="Begin"/> with a first look; then for each step either
/// <see cref="Did"/> followed by one or more <see cref="Checked"/>, or <see cref="Skip"/>; at any time
/// <see cref="WorksNow"/> (the person says it is fixed) or <see cref="Close"/>.
/// </summary>
public sealed class GuidedSession
{
    private readonly StepState[] _states;
    private readonly List<string> _readings = [];

    public GuidedFix Fix { get; }
    /// <summary>The finding the walk was started from; "" when it was started by hand.</summary>
    public string FindingId { get; }
    public DateTimeOffset StartedAt { get; }
    public GuidedOutcome Outcome { get; private set; } = GuidedOutcome.InProgress;
    /// <summary>The index of the step to do now; equal to the number of steps when none is left.</summary>
    public int Current { get; private set; }
    /// <summary>When the person said they had done the current step; null until they do.</summary>
    public DateTimeOffset? StepAt { get; private set; }
    /// <summary>What the last check said; null before the first.</summary>
    public CheckResult? Last { get; private set; }
    /// <summary>When a check that could not tell yet is worth running again; null when no re-check is pending.</summary>
    public DateTimeOffset? RecheckAt { get; private set; }
    /// <summary>The index of the step that fixed it; -1 when it was not a step (it cleared by itself) or nothing did.</summary>
    public int FixedBy { get; private set; } = -1;
    /// <summary>The person said it works, as opposed to the check finding it fixed.</summary>
    public bool ConfirmedByUser { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }

    public IReadOnlyList<StepState> States => _states;
    /// <summary>What the checks read along the way, one line each, for the history. No device names.</summary>
    public IReadOnlyList<string> Readings => _readings;
    public bool Finished => Outcome != GuidedOutcome.InProgress;
    public GuidedStep? CurrentStep => !Finished && Current < Fix.Steps.Count ? Fix.Steps[Current] : null;

    public GuidedSession(GuidedFix fix, string findingId, DateTimeOffset now)
    {
        Fix = fix;
        FindingId = findingId;
        StartedAt = now;
        _states = new StepState[fix.Steps.Count];
        if (_states.Length > 0) _states[0] = StepState.Current;
        else Outcome = GuidedOutcome.NotFixed;
    }

    /// <summary>The look before any step. It never ends the walk: a problem that comes and goes may look fine right now.</summary>
    public void Begin(CheckResult first, string reading = "")
    {
        if (Finished || StepAt is not null || Current > 0) return;
        Last = first;
        Note("start", reading);
    }

    /// <summary>The person says they have done the current step. The caller runs the check next.</summary>
    public void Did(DateTimeOffset now)
    {
        if (Finished || CurrentStep is null) return;
        StepAt = now;
        RecheckAt = null;
    }

    /// <summary>The result of the check after the current step was done.</summary>
    public void Checked(CheckResult result, DateTimeOffset now, string reading = "")
    {
        if (Finished || CurrentStep is not { } step || StepAt is null) return;
        Last = result;
        Note(step.Id, reading);
        switch (result.Verdict)
        {
            case Verdict.Fixed:
                _states[Current] = StepState.Fixed;
                FixedBy = Current;
                End(GuidedOutcome.Fixed, now);
                break;
            case Verdict.StillHappening:
                _states[Current] = StepState.DidNotHelp;
                Advance(now);
                break;
            default:
                RecheckAt = result.WaitSeconds > 0 ? now.AddSeconds(result.WaitSeconds) : null;
                break;
        }
    }

    /// <summary>Move on without doing the current step (it does not apply, or cannot be done now).</summary>
    public void Skip(DateTimeOffset now)
    {
        if (Finished || CurrentStep is null) return;
        // A step that was done, and that the check could not settle, counts as tried: the person moved on because it had not helped.
        _states[Current] = StepAt is null ? StepState.Skipped : StepState.DidNotHelp;
        Advance(now);
    }

    /// <summary>
    /// The person says it works now. Credited to the current step if they had done it, otherwise to the last
    /// step they did, otherwise to nothing: it cleared by itself.
    /// </summary>
    public void WorksNow(DateTimeOffset now)
    {
        if (Finished) return;
        int by = StepAt is not null && Current < _states.Length ? Current : -1;
        if (by < 0)
            for (int i = Math.Min(Current, _states.Length) - 1; i >= 0 && by < 0; i--)
                if (_states[i] == StepState.DidNotHelp) by = i;
        if (by >= 0) _states[by] = StepState.Fixed;
        FixedBy = by;
        ConfirmedByUser = true;
        End(GuidedOutcome.Fixed, now);
    }

    /// <summary>Closed before it ended. A walk in which nothing was tried leaves nothing worth keeping.</summary>
    public void Close(DateTimeOffset now)
    {
        if (!Finished) End(GuidedOutcome.Abandoned, now);
    }

    /// <summary>Whether anything was tried, which is what makes a walk worth a line in the history.</summary>
    public bool Tried => StepAt is not null || _states.Any(s => s is StepState.DidNotHelp or StepState.Fixed) || ConfirmedByUser;

    private void Advance(DateTimeOffset now)
    {
        StepAt = null;
        RecheckAt = null;
        Current++;
        if (Current < _states.Length) _states[Current] = StepState.Current;
        else End(GuidedOutcome.NotFixed, now);
    }

    private void End(GuidedOutcome outcome, DateTimeOffset now)
    {
        Outcome = outcome;
        EndedAt = now;
        RecheckAt = null;
        for (int i = 0; i < _states.Length; i++)
            if (_states[i] == StepState.Current) _states[i] = StepState.Waiting;
    }

    private void Note(string at, string reading)
    {
        if (reading.Length > 0 && _readings.Count < 16) _readings.Add($"{at}: {reading}");
    }

    /// <summary>The walk as a line of history.</summary>
    public GuidedRecord ToRecord() => new()
    {
        At = EndedAt ?? StartedAt,
        Fix = Fix.Id,
        Finding = FindingId,
        Outcome = Outcome,
        Step = FixedBy >= 0 ? Fix.Steps[FixedBy].Id : "",
        ByUser = ConfirmedByUser,
        Tried = [.. Fix.Steps.Where((_, i) => _states[i] == StepState.DidNotHelp).Select(s => s.Id)],
        Readings = [.. _readings],
    };
}
