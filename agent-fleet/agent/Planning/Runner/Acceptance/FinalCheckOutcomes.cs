namespace AgentFleet;

/// <summary>
/// What the whole-project check showed after each step of each plan in this process, used as the baseline for "this step broke a
/// check that was green". A step's outcome is first noted as pending while the step runs, and only becomes a baseline when the
/// step is accepted, so a step that was sent back, parked or retried never leaves a baseline behind. A step's baseline is the
/// latest accepted outcome among the steps it depends on, so a sibling in a parallel group (which worked in its own workspace)
/// is not mistaken for the state this step started from. The outcomes are kept in memory only: after a restart there is no
/// baseline and a failure is treated as already there.
/// </summary>
internal sealed class FinalCheckOutcomes
{
    private readonly object _gate = new();
    private readonly Dictionary<(string PlanId, int StepId), bool> _pending = [];
    private readonly Dictionary<(string PlanId, int StepId), (bool Passed, long Order)> _accepted = [];
    private long _order;

    /// <summary>Notes what the whole-project check showed in the step's latest round (true: it passed). It is not a baseline yet.</summary>
    public void NoteRun(string planId, int stepId, bool passed)
    {
        lock (_gate)
        {
            _pending[(planId, stepId)] = passed;
        }
    }

    /// <summary>Makes the step's noted outcome a baseline for the steps that depend on it, because the step was accepted.</summary>
    public void Accept(string planId, int stepId)
    {
        lock (_gate)
        {
            if (_pending.Remove((planId, stepId), out bool passed))
            {
                _accepted[(planId, stepId)] = (passed, ++_order);
            }
        }
    }

    /// <summary>
    /// The whole-project check outcome the step started from: the latest accepted outcome among the steps it depends on (the step
    /// before it in the plan when no dependencies are recorded). Null when none of them has an accepted outcome in memory.
    /// </summary>
    public bool? BaselineFor(PlanRecord plan, PlanStep step)
    {
        IEnumerable<int> predecessors = PlanGraph.DependenciesOf(plan.Steps, step);
        if (!predecessors.Any())
        {
            predecessors = plan.Steps.Where(candidate => candidate.Id < step.Id).Select(candidate => candidate.Id);
        }

        lock (_gate)
        {
            (bool Passed, long Order)? latest = null;
            foreach (int id in predecessors)
            {
                if (_accepted.TryGetValue((plan.Id, id), out (bool Passed, long Order) outcome) && (latest is null || outcome.Order > latest.Value.Order))
                {
                    latest = outcome;
                }
            }

            return latest?.Passed;
        }
    }

    /// <summary>Drops a step's own outcomes, noted and accepted: the step starts again.</summary>
    public void ForgetStep(string planId, int stepId)
    {
        lock (_gate)
        {
            _pending.Remove((planId, stepId));
            _accepted.Remove((planId, stepId));
        }
    }

    /// <summary>Drops every outcome of a plan.</summary>
    public void ForgetPlan(string planId)
    {
        lock (_gate)
        {
            foreach ((string PlanId, int StepId) key in _pending.Keys.Where(key => key.PlanId == planId).ToArray())
            {
                _pending.Remove(key);
            }

            foreach ((string PlanId, int StepId) key in _accepted.Keys.Where(key => key.PlanId == planId).ToArray())
            {
                _accepted.Remove(key);
            }
        }
    }
}
