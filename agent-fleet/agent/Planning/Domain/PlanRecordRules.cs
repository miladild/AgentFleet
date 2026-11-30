using System.Text.Json.Serialization;

namespace AgentFleet;

// Rules that a plan and its steps answer for themselves. Every computed property here carries JsonIgnore: the records are
// saved to disk and sent to the web API, and a property that is not stored must not appear in either.
internal sealed partial record PlanRecord
{
    /// <summary>The step with this id, or null when the plan has no such step.</summary>
    public PlanStep? Step(int id) => Steps.FirstOrDefault(step => step.Id == id);

    /// <summary>The plan with the step of this id changed by <paramref name="change"/>; the other steps stay as they are.</summary>
    public PlanRecord WithStep(int id, Func<PlanStep, PlanStep> change) =>
        this with { Steps = Steps.Select(step => step.Id == id ? change(step) : step).ToList() };
}

internal sealed partial record PlanStep
{
    [JsonIgnore]
    public bool IsDone => Status == StepStatus.Done;

    [JsonIgnore]
    public bool IsStopped => StepStatus.IsStopped(Status);
}
