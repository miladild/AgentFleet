namespace AgentFleet;

/// <summary>How a step's check is completed (see PlanStepCompletion.TryCompleteStepAsync).</summary>
/// <param name="RequiredFiles">The paths the step was meant to create; they must exist once the check passes.</param>
/// <param name="DeferCommit">Leaves a passing step not yet marked done, for the worker sync to mark it.</param>
/// <param name="FullCheckOutput">Keeps the check's whole output rather than its shortened form.</param>
/// <param name="BoundedRunner">Runs a plain node test command with a short per-test limit (see ForcedExitCrash.BoundedCommand), after the check hung.</param>
internal sealed record StepCompletionOptions(
    IReadOnlyCollection<string>? RequiredFiles = null,
    bool DeferCommit = false,
    bool FullCheckOutput = false,
    bool BoundedRunner = false);
