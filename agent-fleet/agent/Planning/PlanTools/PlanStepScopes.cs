namespace AgentFleet;

/// <summary>Finds the project folder and the declared files of the plan step a conversation carries out.</summary>
internal sealed class PlanStepScopes
{
    private readonly FleetPlanStore _store;

    /// <summary>Creates the scope finder over the plan store.</summary>
    public PlanStepScopes(FleetPlanStore store)
    {
        _store = store;
    }

    /// <summary>
    /// The project folder of the plan step a conversation carries out, from the plan marker in the step's prompt.
    /// Measured: a worker ran the step's check with run_command and no folder, so it ran in the backend's own folder,
    /// could not find the project's tsx, and spent eight minutes trying to install it globally.
    /// </summary>
    public string? StepWorkingDirectory(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages)
    {
        foreach (Microsoft.Extensions.AI.ChatMessage message in messages)
        {
            if (message.Role == Microsoft.Extensions.AI.ChatRole.User && PlanMarker.FindMarkerId(message.Text) is { } id)
            {
                return _store.Get(id)?.WorkingDirectory is { } folder && Directory.Exists(folder) ? folder : null;
            }
        }

        return null;
    }

    /// <summary>
    /// The project folder and the files named by the plan step a conversation carries out (the running steps of the plan its prompt
    /// names; every step when none is marked running), for the file guard. Null when the conversation carries no plan marker.
    /// </summary>
    public (string? WorkingDirectory, IReadOnlyList<string> DeclaredPaths)? RunningStepScope(IEnumerable<Microsoft.Extensions.AI.ChatMessage> messages)
    {
        foreach (Microsoft.Extensions.AI.ChatMessage message in messages)
        {
            if (message.Role == Microsoft.Extensions.AI.ChatRole.User && PlanMarker.FindMarkerId(message.Text) is { } id)
            {
                if (_store.Get(id) is not { } plan)
                {
                    return null;
                }

                PlanStep[] running = [.. plan.Steps.Where(step => step.Status == StepStatus.Running)];
                IEnumerable<PlanStep> scope = running.Length > 0 ? running : plan.Steps;
                return (plan.WorkingDirectory, scope.SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step)).Distinct().ToArray());
            }
        }

        return null;
    }
}
