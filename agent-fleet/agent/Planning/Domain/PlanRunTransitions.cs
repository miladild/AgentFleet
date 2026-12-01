namespace AgentFleet;

/// <summary>
/// The rules that move a plan and its steps while a run works through them: a step starts, completes, is parked or fails,
/// a plan is blocked or resumed. This is the one place that answers how a plan or a step becomes each of its states. Each
/// method takes the plan as it is and returns the plan as it should be; the runner saves the result inside
/// FleetPlanStore.Update at the moment it used to write the change by hand. Times are passed in, never read here.
/// </summary>
internal static class PlanRunTransitions
{
    // The step's check is about to run: the plan runs and the step runs, and the step keeps the time of its first start.
    public static PlanRecord StartCheckedStep(PlanRecord plan, int stepId, DateTimeOffset now) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Running,
            StartedUtc = s.StartedUtc ?? now
        }) with { Status = PlanStatus.Running };

    // A model attempt begins on the step: it runs, and its attempt count is at least this attempt. The plan's status is left alone.
    public static PlanRecord StartStepAttempt(PlanRecord plan, int stepId, int attempt, DateTimeOffset now) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Running,
            Attempts = Math.Max(s.Attempts, attempt),
            StartedUtc = s.StartedUtc ?? now
        });

    // The check passed and the step is done. A blank note keeps the step's own note.
    public static PlanRecord CompleteStep(PlanRecord plan, int stepId, string? note, DateTimeOffset now) =>
        FinishStep(plan, stepId, s => string.IsNullOrWhiteSpace(note) ? s.Note : note.Trim(), now);

    // The user's call on a stopped or blocked step: it counts as done without its check (its work was done by hand, or its
    // check is what is wrong).
    public static PlanRecord MarkStepSkipped(PlanRecord plan, int stepId, DateTimeOffset now) =>
        FinishStep(plan, stepId, _ => "Skipped by the user: its check was not run.", now);

    // The check passed but the files the step was meant to create are still missing: the step fails. The shown list is the
    // missing paths as the user reads them.
    public static PlanRecord FailStepMissingFiles(PlanRecord plan, int stepId, string shownMissingFiles) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = $"Attempt {s.Attempts} did not create {shownMissingFiles}."
        });

    // The step's verify command failed: the step fails and the note says which attempt it was.
    public static PlanRecord FailStepFailedCheck(PlanRecord plan, int stepId) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = $"Verification failed on attempt {s.Attempts}."
        });

    // The runner parks the step: it keeps its reason and the plan goes on, so only the steps that depend on it wait.
    public static PlanRecord ParkStep(PlanRecord plan, int stepId, string note) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Parked,
            Note = note
        }) with { Status = PlanStatus.Running };

    // The run deadline passed while the step was in progress: the step fails with the reason. The plan is blocked, unless
    // deferPlanBlock leaves it running for the caller to decide how it ends.
    public static PlanRecord FailStepAtDeadline(PlanRecord plan, int stepId, string reason, bool deferPlanBlock) =>
        FailStepWithNote(plan, stepId, reason) with { Status = deferPlanBlock ? PlanStatus.Running : PlanStatus.Blocked };

    // A step that cannot be replayed safely failed when the backend restarted: the step fails and the plan is blocked.
    public static PlanRecord FailStepAndBlockPlan(PlanRecord plan, int stepId, string reason) =>
        FailStepWithNote(plan, stepId, reason) with { Status = PlanStatus.Blocked };

    // Recovery after a restart puts an interrupted step back to waiting, with its attempt count set.
    public static PlanRecord RequeueStep(PlanRecord plan, int stepId, int attempts) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Pending,
            Attempts = attempts
        });

    // As RequeueStep, and the step's note says why it is waiting again.
    public static PlanRecord RequeueStepWithNote(PlanRecord plan, int stepId, int attempts, string note) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Pending,
            Attempts = attempts,
            Note = note
        });

    // The user stopped the run: its running steps wait again and say so, and the plan is blocked until the user decides.
    public static PlanRecord StopByUser(PlanRecord plan) =>
        plan with
        {
            Status = PlanStatus.Blocked,
            Steps = plan.Steps
                .Select(step => step.Status == StepStatus.Running
                    ? step with { Status = StepStatus.Pending, Note = "Stopped by the user." }
                    : step)
                .ToList()
        };

    // The run failed outside its own handling: the running steps fail and the plan is blocked. A plan that is already done
    // stays done.
    public static PlanRecord BlockAfterUnexpectedStop(PlanRecord plan) =>
        plan.Status is PlanStatus.Done
            ? plan
            : plan with
            {
                Status = PlanStatus.Blocked,
                Steps = plan.Steps.Select(step => step.Status == StepStatus.Running
                    ? step with { Status = StepStatus.Failed, Note = "The runner stopped unexpectedly; inspect the run log and worker workspace before retrying." }
                    : step).ToList()
            };

    // Blocks the plan and leaves its steps as they are: a queued plan stopped before it starts, or a parallel group that
    // ended with a failed step.
    public static PlanRecord BlockPlan(PlanRecord plan) => plan with { Status = PlanStatus.Blocked };

    // A run begins or resumes: the steps that were running or failed wait again, and the plan is done when every step already is,
    // otherwise it runs.
    public static PlanRecord ResetForResume(PlanRecord plan) =>
        WithDoneIfAllStepsDone(plan with
        {
            Status = PlanStatus.Running,
            Steps = plan.Steps
                .Select(step => step.Status is StepStatus.Running or StepStatus.Failed ? step with { Status = StepStatus.Pending } : step)
                .ToList()
        });

    // Nothing more can run now. An open plan with no step that is ready is blocked. The second value says that nothing is ready,
    // whether or not the plan was blocked.
    public static (PlanRecord Plan, bool NothingReady) BlockIfNothingReady(PlanRecord plan)
    {
        bool nothingReady = !plan.Steps.Any(candidate => candidate.Status == StepStatus.Pending && PlanGraph.IsReady(plan, candidate));
        bool open = plan.Steps.Any(candidate => !candidate.IsDone);
        return (nothingReady && open ? plan with { Status = PlanStatus.Blocked } : plan, nothingReady);
    }

    // The one rule that a finished step can finish the plan: when every step is done, the plan is done.
    private static PlanRecord WithDoneIfAllStepsDone(PlanRecord plan) =>
        plan.Steps.All(step => step.IsDone) ? plan with { Status = PlanStatus.Done } : plan;

    private static PlanRecord FinishStep(PlanRecord plan, int stepId, Func<PlanStep, string?> noteFor, DateTimeOffset now) =>
        WithDoneIfAllStepsDone(plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Done,
            Note = noteFor(s),
            CompletedUtc = now
        }));

    private static PlanRecord FailStepWithNote(PlanRecord plan, int stepId, string note) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = note
        });
}
