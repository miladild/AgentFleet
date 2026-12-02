namespace AgentFleet;

/// <summary>
/// The rules that move a plan and its steps while a run works through them: a step starts, completes, is parked or fails,
/// a plan is blocked or resumed. This is the one place that answers how a plan or a step becomes each of its states. Each
/// method takes the plan as it is and returns the plan as it should be; the runner saves the result inside
/// FleetPlanStore.Update, so every change is written in one place. Times are passed in, never read here.
/// </summary>
internal static class PlanRunTransitions
{
    /// <summary>
    /// The step's check is about to run: the plan and the step both become running, and the step keeps the time of
    /// its first start.
    /// </summary>
    public static PlanRecord StartCheckedStep(PlanRecord plan, int stepId, DateTimeOffset now) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Running,
            StartedUtc = s.StartedUtc ?? now
        }) with { Status = PlanStatus.Running };

    /// <summary>
    /// A model attempt begins on the step: it runs, and its attempt count is at least this attempt. The plan's status
    /// is left alone.
    /// </summary>
    public static PlanRecord StartStepAttempt(PlanRecord plan, int stepId, int attempt, DateTimeOffset now) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Running,
            Attempts = Math.Max(s.Attempts, attempt),
            StartedUtc = s.StartedUtc ?? now
        });

    /// <summary>The check passed and the step is done. A blank note keeps the step's own note.</summary>
    public static PlanRecord CompleteStep(PlanRecord plan, int stepId, string? note, DateTimeOffset now) =>
        FinishStep(plan, stepId, s => string.IsNullOrWhiteSpace(note) ? s.Note : note.Trim(), now);

    /// <summary>
    /// The user's call on a stopped or blocked step: it counts as done without its check, because its work was done
    /// by hand or its check is what is wrong.
    /// </summary>
    public static PlanRecord MarkStepSkipped(PlanRecord plan, int stepId, DateTimeOffset now) =>
        FinishStep(plan, stepId, _ => "Skipped by the user: its check was not run.", now);

    /// <summary>
    /// The check passed but the files the step was meant to create are still missing, so the step fails. The shown
    /// list is the missing paths as the user reads them.
    /// </summary>
    public static PlanRecord FailStepMissingFiles(PlanRecord plan, int stepId, string shownMissingFiles) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = $"Attempt {s.Attempts} did not create {shownMissingFiles}."
        });

    /// <summary>The step's verify command failed: the step fails and its note says which attempt it was.</summary>
    public static PlanRecord FailStepFailedCheck(PlanRecord plan, int stepId) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Failed,
            Note = $"Verification failed on attempt {s.Attempts}."
        });

    /// <summary>
    /// The runner parks the step: it keeps its reason and the plan goes on, so only the steps that depend on it wait.
    /// </summary>
    public static PlanRecord ParkStep(PlanRecord plan, int stepId, string note) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Parked,
            Note = note
        }) with { Status = PlanStatus.Running };

    /// <summary>
    /// The run deadline passed while the step was in progress: the step fails with the reason. The plan is blocked,
    /// unless deferPlanBlock leaves it running for the caller to decide how it ends.
    /// </summary>
    public static PlanRecord FailStepAtDeadline(PlanRecord plan, int stepId, string reason, bool deferPlanBlock) =>
        FailStepWithNote(plan, stepId, reason) with { Status = deferPlanBlock ? PlanStatus.Running : PlanStatus.Blocked };

    /// <summary>
    /// A step that cannot be replayed safely failed when the backend restarted: the step fails and the plan is
    /// blocked.
    /// </summary>
    public static PlanRecord FailStepAndBlockPlan(PlanRecord plan, int stepId, string reason) =>
        FailStepWithNote(plan, stepId, reason) with { Status = PlanStatus.Blocked };

    /// <summary>
    /// Recovery after a restart puts an interrupted step back to waiting, with its attempt count set.
    /// </summary>
    public static PlanRecord RequeueStep(PlanRecord plan, int stepId, int attempts) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Pending,
            Attempts = attempts
        });

    /// <summary>As RequeueStep, and the step's note says why it is waiting again.</summary>
    public static PlanRecord RequeueStepWithNote(PlanRecord plan, int stepId, int attempts, string note) =>
        plan.WithStep(stepId, s => s with
        {
            Status = StepStatus.Pending,
            Attempts = attempts,
            Note = note
        });

    /// <summary>
    /// The user stopped the run: its running steps wait again and say so, and the plan is blocked until the user
    /// decides.
    /// </summary>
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

    /// <summary>
    /// The run failed outside its own handling: the running steps fail and the plan is blocked. A plan that is
    /// already done stays done.
    /// </summary>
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

    /// <summary>
    /// Blocks the plan and leaves its steps as they are: a queued plan stopped before it starts, or a parallel group
    /// that ended with a failed step.
    /// </summary>
    public static PlanRecord BlockPlan(PlanRecord plan) => plan with { Status = PlanStatus.Blocked };

    /// <summary>
    /// A run begins or resumes: the steps that were running or failed wait again, and the plan is done when every
    /// step already is, otherwise it runs.
    /// </summary>
    public static PlanRecord ResetForResume(PlanRecord plan) =>
        WithDoneIfAllStepsDone(plan with
        {
            Status = PlanStatus.Running,
            Steps = plan.Steps
                .Select(step => step.Status is StepStatus.Running or StepStatus.Failed ? step with { Status = StepStatus.Pending } : step)
                .ToList()
        });

    /// <summary>
    /// Nothing more can run now. An open plan with no step that is ready is blocked. The second value says that
    /// nothing is ready, whether or not the plan was blocked.
    /// </summary>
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
