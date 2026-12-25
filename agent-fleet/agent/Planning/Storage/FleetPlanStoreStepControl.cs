namespace AgentFleet;

/// <summary>
/// The calls on a plan and its steps: approve, reject, skip a step, and retry a step by hand or automatically. The rules
/// live in PlanTransitions; here the change is saved under the lock, the run log is written, and listeners are told.
/// </summary>
internal sealed partial class FleetPlanStore
{
    /// <summary>
    /// Approves a waiting or blocked plan. Null when there is no such plan; the plan unchanged when it is in any other status.
    /// </summary>
    /// <param name="id">The plan's id.</param>
    /// <param name="exportToProject">Whether to also write the approved plan into the project folder; the written path is kept on the plan.</param>
    /// <param name="recoveryScope">How far recovery may reach for this plan; null keeps the plan's own setting, or the default.</param>
    /// <param name="healChecks">How failing checks may be repaired; null keeps the plan's own setting, or the default.</param>
    /// <param name="retryStopped">
    /// Whether approving a blocked plan also gives every parked step a fresh start (the default: "approve and resume" means
    /// try again). False for a call that only goes on past one step the user skipped.
    /// </param>
    /// <param name="autoRetries">The budget of automatic retries for the plan's steps, clamped to the allowed range; null keeps the plan's own setting.</param>
    /// <param name="review">The second opinion on the plan's steps; null keeps the plan's own setting, or the default (off).</param>
    /// <exception cref="PlanStartRefusedException">The plan would start, but <see cref="StartRefusal"/> says no plan may start now.</exception>
    public PlanRecord? Approve(string id, bool exportToProject = false, string? recoveryScope = null, string? healChecks = null, bool retryStopped = true,
        int? autoRetries = null, string? review = null)
    {
        bool changed = false;
        bool retryingBlockedPlan = false;
        PlanRecord? approved = Update(id, plan =>
        {
            PlanApproval approval = PlanTransitions.Approve(plan, DateTimeOffset.UtcNow, retryStopped, recoveryScope, healChecks, autoRetries, review, RunDuration());
            changed = approval.Changed;
            retryingBlockedPlan = approval.RetryingBlockedPlan;
            if (!changed)
            {
                return approval.Plan;
            }

            // Thrown inside the change, so nothing is saved and no listener hears of an approval.
            if (StartRefusal() is { } refusal)
            {
                throw new PlanStartRefusedException(refusal);
            }

            PlanRecord result = approval.Plan;
            if (exportToProject)
            {
                string path = ExportToProject(result);
                result = result with { ExportedPlanPath = path };
            }

            return result;
        });

        // Outside the store's lock: a listener may call straight back into the store.
        if (changed && approved is not null)
        {
            if (retryingBlockedPlan)
            {
                // The explicit re-approval starts a fresh deadline. Durable prior waits remain in the report.
                AddEvent(id,
                    RunEvents.ForPlan(RunEventKind.RetryApproved, "The user approved another run; a fresh run deadline started."));
            }
            Approved?.Invoke(approved.Id);
        }

        return approved;
    }

    /// <summary>
    /// The user's call on a stopped or blocked plan: the step counts as done without its check (its work was done by
    /// hand, or its check is what is wrong), so approving the plan again carries on with the next step. Null when there
    /// is no such plan or step; the plan unchanged when it is not stopped or blocked, or the step is already done.
    /// </summary>
    public PlanRecord? SkipStep(string id, int stepId)
    {
        bool skipped = false;
        PlanRecord? result = Update(id, plan =>
        {
            PlanTransition transition = PlanTransitions.SkipStep(plan, stepId, DateTimeOffset.UtcNow);
            skipped = transition.Changed;
            return transition.Plan;
        });

        if (skipped)
        {
            result = AddEvent(id, RunEvents.ForStep(stepId, null, null, RunEventKind.StepSkipped, "Skipped by the user: its check was not run.")) ?? result;
        }

        return result is null || result.Step(stepId) is null ? null : result;
    }

    /// <summary>
    /// The runner's own retry of a step it was about to park: the same fresh start as <see cref="RetryStep"/>, noted in the
    /// log as automatic (and counted against the plan's budget of automatic retries, see the runner's automatic retry).
    /// </summary>
    public PlanRecord? RetryStepAutomatically(string id, int stepId, string detail) =>
        StartAgain(id, stepId, RunEvents.AutomaticRetry(stepId, detail));

    /// <summary>
    /// The runner's own fresh start of a step for the hub's one last try, noted in the log as that, so the try is known to be used
    /// after a restart too.
    /// </summary>
    public PlanRecord? StartHubLastTry(string id, int stepId, string hub, string detail) =>
        StartAgain(id, stepId, RunEvents.HubLastTry(stepId, hub, detail));

    private PlanRecord? StartAgain(string id, int stepId, PlanRunEvent why)
    {
        PlanRecord? result = Update(id, plan => PlanTransitions.RetryStepAutomatically(plan, stepId).Plan);
        return result is null ? null : AddEvent(id, why) ?? result;
    }

    /// <summary>
    /// The user's call on one stopped step: it gets a fresh start (its attempts and its repair ladder begin again) while the
    /// rest of the plan is left alone. In a plan that is still running the runner picks it up by itself; for a blocked plan
    /// the caller approves the plan again. Null when there is no such plan or step; the plan unchanged when the step is not stopped.
    /// </summary>
    public PlanRecord? RetryStep(string id, int stepId)
    {
        bool retried = false;
        PlanRecord? result = Update(id, plan =>
        {
            PlanTransition transition = PlanTransitions.RetryStep(plan, stepId);
            retried = transition.Changed;
            return transition.Plan;
        });

        if (retried)
        {
            result = AddEvent(id, RunEvents.ForStep(stepId, null, null, RunEventKind.StepRetried, "The user asked for this step to be tried again with a fresh repair ladder.")) ?? result;
        }

        return result is null || result.Step(stepId) is null ? null : result;
    }

    /// <summary>Rejects the plan. Null when there is no such plan.</summary>
    public PlanRecord? Reject(string id) =>
        Update(id, plan => PlanTransitions.Reject(plan).Plan);

    /// <summary>The run-log events of a step since its last retry by hand, from the plan as it is stored now.</summary>
    public PlanRunEvent[] StepEventsSinceRetry(string planId, int stepId) => Get(planId)?.StepEventsSinceRetry(stepId) ?? [];

    /// <summary>How many of a step's rounds since its last retry by hand were classified as this failure class, from the plan as it is stored now.</summary>
    public int CountClassifiedRounds(string planId, int stepId, FailureClass failureClass) =>
        StepEventsSinceRetry(planId, stepId).Count(runEvent => runEvent.StepId == stepId &&
            runEvent.Kind == RunEventKind.RoundClassified &&
            string.Equals(runEvent.FailureClass, failureClass.ToString(), StringComparison.Ordinal));

    /// <summary>How many times a step waited since its last retry by hand, from the plan as it is stored now.</summary>
    public int CountWaitingEvents(string planId, int stepId) =>
        StepEventsSinceRetry(planId, stepId).Count(runEvent => runEvent.StepId == stepId && runEvent.Kind == RunEventKind.Waiting);

    /// <summary>
    /// Whether the one extra round of this kind already ran for the step in this attempt since the step's last fresh start, from the
    /// plan as it is stored now. An attempt number is only unique between fresh starts, so an earlier attempt with the same number does not count.
    /// </summary>
    public bool RoundWritten(string planId, int stepId, int attempt, string kind) =>
        StepEventsSinceRetry(planId, stepId).Any(runEvent => runEvent.Kind == kind && runEvent.Attempt == attempt);
}
