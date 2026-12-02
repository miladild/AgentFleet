using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>
/// Rules that a plan and its steps answer for themselves. Every computed property here carries JsonIgnore: the
/// records are saved to disk and sent to the web API, and a property that is not stored must not appear in either.
/// </summary>
internal sealed partial record PlanRecord
{
    /// <summary>The step with this id, or null when the plan has no such step.</summary>
    public PlanStep? Step(int id) => Steps.FirstOrDefault(step => step.Id == id);

    /// <summary>The plan with the step of this id changed by <paramref name="change"/>; the other steps stay as they are.</summary>
    public PlanRecord WithStep(int id, Func<PlanStep, PlanStep> change) =>
        this with { Steps = Steps.Select(step => step.Id == id ? change(step) : step).ToList() };

    /// <summary>
    /// The run-log events of a step since its last retry by hand. A retry of another step leaves it alone (see RetryBoundary).
    /// </summary>
    public PlanRunEvent[] StepEventsSinceRetry(int stepId)
    {
        PlanRunEvent[] events = (Events ?? []).ToArray();
        return events.Skip(RetryBoundary(events, stepId) + 1).Where(runEvent => runEvent.StepId == stepId).ToArray();
    }

    /// <summary>
    /// The events that count for a step since it was last retried: the user's approval of the plan again (every step starts
    /// afresh) or a retry of this step alone (see FleetPlanStore.RetryStep). A retry of another step leaves it alone.
    /// </summary>
    private static int RetryBoundary(PlanRunEvent[] events, int stepId) =>
        Array.FindLastIndex(events, runEvent =>
            (runEvent.Kind == RunEventKind.RetryApproved && (runEvent.StepId is null || runEvent.StepId == stepId)) ||
            (runEvent.Kind == RunEventKind.StepRetried && runEvent.StepId == stepId));
}

internal sealed partial record PlanStep
{
    /// <summary>Whether the step is done.</summary>
    [JsonIgnore]
    public bool IsDone => Status == StepStatus.Done;

    /// <summary>Whether the step has stopped short of done: it failed or was parked.</summary>
    [JsonIgnore]
    public bool IsStopped => StepStatus.IsStopped(Status);
}
