namespace AgentFleet;

/// <summary>
/// The steps whose check was killed at the time limit, by plan, step and command. Later rounds of the same run of the step run
/// that check with a per-test limit. A step that starts again (the user's retry, a fresh attempt group) starts without the mark.
/// </summary>
internal sealed class HungChecks
{
    private readonly object _gate = new();
    private readonly HashSet<string> _marked = new(StringComparer.Ordinal);

    private static string StepPrefix(string planId, int stepId) => $"{planId}\n{stepId}\n";

    private static string KeyOf(PlanRecord plan, PlanStep step) => StepPrefix(plan.Id, step.Id) + step.Verify;

    /// <summary>Whether the step's check was marked as hung since the step last started.</summary>
    public bool Has(PlanRecord plan, PlanStep step)
    {
        lock (_gate)
        {
            return _marked.Contains(KeyOf(plan, step));
        }
    }

    /// <summary>Marks the step's check as hung. False when it was already marked.</summary>
    public bool Mark(PlanRecord plan, PlanStep step)
    {
        lock (_gate)
        {
            return _marked.Add(KeyOf(plan, step));
        }
    }

    /// <summary>Drops the marks of a step: the step starts again.</summary>
    public void ForgetStep(string planId, int stepId)
    {
        lock (_gate)
        {
            string prefix = StepPrefix(planId, stepId);
            _marked.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
    }

    /// <summary>Drops every mark of a plan.</summary>
    public void ForgetPlan(string planId)
    {
        lock (_gate)
        {
            string prefix = planId + "\n";
            _marked.RemoveWhere(key => key.StartsWith(prefix, StringComparison.Ordinal));
        }
    }
}
