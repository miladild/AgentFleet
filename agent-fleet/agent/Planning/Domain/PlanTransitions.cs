namespace AgentFleet;

/// <summary>
/// The outcome of a transition: the plan as it is after the call, and whether the call applied. A refused call
/// returns the plan unchanged with Changed false.
/// </summary>
internal sealed record PlanTransition(PlanRecord Plan, bool Changed);

/// <summary>The outcome of approving a plan; RetryingBlockedPlan is set when the plan was blocked and is being run again.</summary>
internal sealed record PlanApproval(PlanRecord Plan, bool Changed, bool RetryingBlockedPlan);

/// <summary>
/// The rules for the user's calls on a plan and its steps: approve, reject, skip a step and retry a step. Each rule takes
/// the plan as it is and returns the plan as it should be. The store saves the result, writes the run log and notifies
/// listeners; none of that happens here.
/// </summary>
internal static class PlanTransitions
{
    /// <summary>
    /// Approves a plan that is waiting, or a blocked plan that needs another go-ahead. A blocked plan's stopped steps get a
    /// fresh start unless the caller only goes on past a skipped step (retryStopped false). The run deadline is now plus
    /// <paramref name="runDuration"/>, or plus the built-in run time when none is given.
    /// </summary>
    public static PlanApproval Approve(
        PlanRecord plan,
        DateTimeOffset now,
        bool retryStopped,
        string? recoveryScope,
        string? healChecks,
        int? autoRetries,
        string? review,
        TimeSpan? runDuration = null)
    {
        if (plan.Status is not (PlanStatus.AwaitingApproval or PlanStatus.Blocked))
        {
            return new PlanApproval(plan, false, false);
        }

        bool retrying = plan.Status == PlanStatus.Blocked;
        IReadOnlyList<PlanStep> steps = retrying
            ? [.. plan.Steps.Select(step => step.Status switch
            {
                StepStatus.Parked when retryStopped => step with { Status = StepStatus.Pending, Attempts = 0 },
                StepStatus.Running or StepStatus.Failed => step with { Attempts = 0 },
                _ => step
            })]
            : plan.Steps;
        PlanRecord approved = plan with
        {
            Status = PlanStatus.Approved,
            ApprovedUtc = now,
            RunDeadlineUtc = now + (runDuration ?? PlanRunDeadline.DefaultDuration),
            RecoveryScope = PlanRecoveryScope.Normalize(recoveryScope) ?? PlanRecoveryScope.Normalize(plan.RecoveryScope) ?? PlanRecoveryScope.AllowHubRescue,
            HealChecks = PlanHealChecks.Normalize(healChecks) ?? PlanHealChecks.Normalize(plan.HealChecks) ?? PlanHealChecks.Auto,
            AutoRetries = Math.Clamp(autoRetries ?? plan.AutoRetries ?? PlanAutoRetry.Default, 0, PlanAutoRetry.Max),
            Review = PlanSecondOpinion.Normalize(review) ?? PlanSecondOpinion.Normalize(plan.Review) ?? PlanSecondOpinion.Off,
            Steps = steps
        };
        return new PlanApproval(approved, true, retrying);
    }

    /// <summary>
    /// The user's call on a stopped or blocked plan: the step counts as done without its check (its work was done by hand,
    /// or its check is what is wrong). When every step is then done, the plan is done too.
    /// </summary>
    public static PlanTransition SkipStep(PlanRecord plan, int stepId, DateTimeOffset now)
    {
        PlanStep? step = plan.Step(stepId);
        bool stoppedInRunningPlan = plan.Status == PlanStatus.Running && step is { Status: StepStatus.Parked };
        if ((plan.Status != PlanStatus.Blocked && !stoppedInRunningPlan) || step is null || step.IsDone)
        {
            return new PlanTransition(plan, false);
        }

        return new PlanTransition(PlanRunTransitions.MarkStepSkipped(plan, stepId, now), true);
    }

    /// <summary>
    /// The user's call on one stopped step. In a plan that is still running only a parked step counts: a failed one may be
    /// between two rounds. In a blocked plan any stopped step counts.
    /// </summary>
    public static PlanTransition RetryStep(PlanRecord plan, int stepId)
    {
        PlanStep? step = plan.Step(stepId);
        bool retryable = plan.Status == PlanStatus.Blocked
            ? step is not null && step.IsStopped
            : plan.Status == PlanStatus.Running && step is { Status: StepStatus.Parked };
        if (step is null || !retryable)
        {
            return new PlanTransition(plan, false);
        }

        return new PlanTransition(FreshStart(plan, stepId), true);
    }

    /// <summary>
    /// The runner's own retry of a step it was about to park: the same fresh start, whatever the plan's status.
    /// Changed is false only when the plan has no such step.
    /// </summary>
    public static PlanTransition RetryStepAutomatically(PlanRecord plan, int stepId) =>
        plan.Step(stepId) is null
            ? new PlanTransition(plan, false)
            : new PlanTransition(FreshStart(plan, stepId), true);

    /// <summary>
    /// Rejects a plan that waits for approval, or a blocked one the runner no longer holds (the route checks that). Any
    /// other plan is returned unchanged.
    /// </summary>
    public static PlanTransition Reject(PlanRecord plan) =>
        plan.Status is PlanStatus.AwaitingApproval or PlanStatus.Blocked
            ? new PlanTransition(plan with { Status = PlanStatus.Rejected }, true)
            : new PlanTransition(plan, false);

    // A step's attempts and its repair ladder begin again; its status becomes pending.
    private static PlanRecord FreshStart(PlanRecord plan, int stepId) =>
        plan.WithStep(stepId, s => s with { Status = StepStatus.Pending, Attempts = 0 });
}
