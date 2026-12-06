namespace AgentFleet;

/// <summary>
/// The files the runner removed after a step's check runs and when the step passed, by plan and step, for the step-done note. A
/// file is listed once however many rounds removed it, and a step that starts again starts with an empty list.
/// </summary>
internal sealed class RemovedLeftovers
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly object _gate = new();
    private readonly Dictionary<string, List<string>> _byStep = new(StringComparer.Ordinal);

    private static string KeyOf(string planId, int stepId) => $"{planId}:{stepId}";

    /// <summary>Adds the removed files to the step's list, leaving out the ones it already holds.</summary>
    public void Add(string planId, int stepId, IEnumerable<string> removed)
    {
        lock (_gate)
        {
            if (!_byStep.TryGetValue(KeyOf(planId, stepId), out List<string>? known))
            {
                _byStep[KeyOf(planId, stepId)] = known = [];
            }

            foreach (string file in removed)
            {
                if (!known.Contains(file, PathComparer))
                {
                    known.Add(file);
                }
            }
        }
    }

    /// <summary>The files removed for the step so far, in the order they were first removed. Empty when there are none.</summary>
    public IReadOnlyList<string> Of(string planId, int stepId)
    {
        lock (_gate)
        {
            return _byStep.TryGetValue(KeyOf(planId, stepId), out List<string>? known) ? [.. known] : [];
        }
    }

    /// <summary>Drops a step's list: the step starts again.</summary>
    public void ForgetStep(string planId, int stepId)
    {
        lock (_gate)
        {
            _byStep.Remove(KeyOf(planId, stepId));
        }
    }

    /// <summary>Drops every list of a plan.</summary>
    public void ForgetPlan(string planId)
    {
        lock (_gate)
        {
            string prefix = planId + ":";
            foreach (string key in _byStep.Keys.Where(key => key.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            {
                _byStep.Remove(key);
            }
        }
    }
}
