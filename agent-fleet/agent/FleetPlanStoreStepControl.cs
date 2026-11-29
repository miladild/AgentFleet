namespace AgentFleet;

// The calls on a plan and its steps: approve, reject, skip a step, and retry a step by hand or automatically.
internal sealed partial class FleetPlanStore
{
    // Only a plan that is waiting (or blocked and needs another go-ahead) can be approved.
    /// <param name="retryStopped">
    /// Whether approving a blocked plan also gives every parked step a fresh start (the default: "approve and resume" means
    /// try again). False for a call that only goes on past one step the user skipped.
    /// </param>
    public PlanRecord? Approve(string id, bool exportToProject = false, string? recoveryScope = null, string? healChecks = null, bool retryStopped = true,
        int? autoRetries = null, string? review = null)
    {
        bool changed = false;
        bool retryingBlockedPlan = false;
        PlanRecord? approved = Update(id, plan =>
        {
            if (plan.Status is not (PlanStatus.AwaitingApproval or PlanStatus.Blocked))
            {
                return plan;
            }

            changed = true;
            DateTimeOffset approvedAt = DateTimeOffset.UtcNow;
            retryingBlockedPlan = plan.Status == PlanStatus.Blocked;
            IReadOnlyList<PlanStep> steps = retryingBlockedPlan
                ? plan.Steps.Select(step => step.Status switch
                {
                    StepStatus.Parked when retryStopped => step with { Status = StepStatus.Pending, Attempts = 0 },
                    StepStatus.Running or StepStatus.Failed => step with { Attempts = 0 },
                    _ => step
                }).ToList()
                : plan.Steps;
            PlanRecord approved = plan with
            {
                Status = PlanStatus.Approved,
                ApprovedUtc = approvedAt,
                RunDeadlineUtc = approvedAt + DefaultRunDuration,
                RecoveryScope = NormalizeRecoveryScope(recoveryScope) ?? NormalizeRecoveryScope(plan.RecoveryScope) ?? PlanRecoveryScope.AllowHubRescue,
                HealChecks = NormalizeHealChecks(healChecks) ?? NormalizeHealChecks(plan.HealChecks) ?? PlanHealChecks.Auto,
                AutoRetries = Math.Clamp(autoRetries ?? plan.AutoRetries ?? PlanAutoRetry.Default, 0, PlanAutoRetry.Max),
                Review = PlanSecondOpinion.Normalize(review) ?? PlanSecondOpinion.Normalize(plan.Review) ?? PlanSecondOpinion.Off,
                Steps = steps
            };
            if (exportToProject)
            {
                string path = ExportToProject(approved);
                approved = approved with { ExportedPlanPath = path };
            }

            return approved;
        });

        // Outside the store's lock: a listener may call straight back into the store.
        if (changed && approved is not null)
        {
            if (retryingBlockedPlan)
            {
                // The explicit re-approval starts a fresh deadline. Durable prior waits remain in the report.
                AddEvent(id, null, null, RunEventKind.RetryApproved,
                    detail: "The user approved another run; a fresh run deadline started.");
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
            PlanStep? step = plan.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
            bool stoppedInRunningPlan = plan.Status == PlanStatus.Running && step is { Status: StepStatus.Parked };
            if ((plan.Status != PlanStatus.Blocked && !stoppedInRunningPlan) || step is null || step.Status == StepStatus.Done)
            {
                return plan;
            }

            skipped = true;
            PlanRecord changed = FleetPlanStoreSteps.With(plan, stepId, s => s with
            {
                Status = StepStatus.Done,
                Note = "Skipped by the user: its check was not run.",
                CompletedUtc = DateTimeOffset.UtcNow
            });
            return changed.Steps.All(s => s.Status == StepStatus.Done) ? changed with { Status = PlanStatus.Done } : changed;
        });

        if (skipped)
        {
            result = AddEvent(id, stepId, null, RunEventKind.StepSkipped, detail: "Skipped by the user: its check was not run.") ?? result;
        }

        return result is null || result.Steps.All(step => step.Id != stepId) ? null : result;
    }

    /// <summary>
    /// The user's call on one stopped step: it gets a fresh start (its attempts and its repair ladder begin again) while the
    /// rest of the plan is left alone. In a plan that is still running the runner picks it up by itself; for a blocked plan
    /// the caller approves the plan again. Null when there is no such plan or step; the plan unchanged when the step is not stopped.
    /// </summary>
    /// <summary>
    /// The runner's own retry of a step it was about to park: the same fresh start as <see cref="RetryStep"/>, noted in the
    /// log as automatic (and counted against the plan's budget of automatic retries, see PlanRunner.TryRetryAutomatically).
    /// </summary>
    public PlanRecord? RetryStepAutomatically(string id, int stepId, string detail)
    {
        PlanRecord? result = Update(id, plan => plan.Steps.Any(step => step.Id == stepId)
            ? FleetPlanStoreSteps.With(plan, stepId, s => s with { Status = StepStatus.Pending, Attempts = 0 })
            : plan);
        return result is null ? null : AddEvent(id, stepId, null, RunEventKind.StepRetried, detail: detail, failureClass: AutoRetryClass) ?? result;
    }

    public PlanRecord? RetryStep(string id, int stepId)
    {
        bool retried = false;
        PlanRecord? result = Update(id, plan =>
        {
            PlanStep? step = plan.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
            // In a plan that is still running only a parked step is stopped for good: a failed one may be between two rounds.
            bool retryable = plan.Status == PlanStatus.Blocked
                ? step is not null && StepStatus.IsStopped(step.Status)
                : plan.Status == PlanStatus.Running && step is { Status: StepStatus.Parked };
            if (step is null || !retryable)
            {
                return plan;
            }

            retried = true;
            return FleetPlanStoreSteps.With(plan, stepId, s => s with { Status = StepStatus.Pending, Attempts = 0 });
        });

        if (retried)
        {
            result = AddEvent(id, stepId, null, RunEventKind.StepRetried, detail: "The user asked for this step to be tried again with a fresh repair ladder.") ?? result;
        }

        return result is null || result.Steps.All(step => step.Id != stepId) ? null : result;
    }

    public PlanRecord? Reject(string id) =>
        Update(id, plan => plan.Status is PlanStatus.Done
            ? plan
            : plan with { Status = PlanStatus.Rejected });
}
