namespace AgentFleet;

/// <summary>
/// Builders for the run-log events the runner writes. Each takes the fields every event of its kind has; a rare field is set by the
/// caller with `with`, so no builder needs a long parameter list. The store stamps the time and applies the bounds when it appends.
/// </summary>
internal static class RunEvents
{
    /// <summary>
    /// An event that belongs to no step: the plan's own start, stop, finish and notices.
    /// </summary>
    public static PlanRunEvent ForPlan(string kind, string detail) => new(default, null, null, kind, null, null, detail);

    /// <summary>
    /// An event of one step and its attempt, in the step's tier. The machines and the other fields are set by the caller.
    /// </summary>
    public static PlanRunEvent ForStep(int? stepId, int? attempt, string? tier, string kind, string detail) =>
        new(default, stepId, attempt, kind, tier, null, detail);

    /// <summary>
    /// The failure class the log writes on a step-parked event. It is a word for the parking, not a failure class of the check;
    /// readers of the log look for it, so the value stays as it is.
    /// </summary>
    public const string ParkedFailureClass = "Parked";

    /// <summary>
    /// A step parked for a cause: the machine that held the step's workspace, and the cause's text as the failure signature.
    /// </summary>
    public static PlanRunEvent ParkedStep(PlanStep step, string reason, string causeText) =>
        ForStep(step.Id, null, step.Tier, RunEventKind.StepParked, reason)
            with { WorkspaceNode = step.Machine, FailureClass = ParkedFailureClass, FailureSignature = causeText };

    /// <summary>
    /// A retry the plan's own automatic pass made, not one the user asked for: the failure class marks it as the runner's (see AutoRetryClass).
    /// </summary>
    public static PlanRunEvent AutomaticRetry(int stepId, string detail) =>
        ForStep(stepId, null, null, RunEventKind.StepRetried, detail) with { FailureClass = FleetPlanStore.AutoRetryClass };

    /// <summary>
    /// The fresh start of a step because the fixed tests turned out to be wrong (see TestsReopenedClass).
    /// </summary>
    public static PlanRunEvent TestsReopened(int stepId, string detail) =>
        ForStep(stepId, null, null, RunEventKind.StepRetried, detail) with { FailureClass = FleetPlanStore.TestsReopenedClass };

    /// <summary>
    /// The start of the hub's one last try at a step whose workers have used up their tries (see HubLastTryClass).
    /// </summary>
    public static PlanRunEvent HubLastTry(int stepId, string hub, string detail) =>
        ForStep(stepId, null, null, RunEventKind.StepRetried, detail) with { FailureClass = FleetPlanStore.HubLastTryClass, Node = hub };
}
